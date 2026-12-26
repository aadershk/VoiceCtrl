using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

/// <summary>Ticket 55: the layout every engine's text gets last, in code, so Online and Offline agree
/// and the speaker's words are never touched.</summary>
public class PasteLayoutTests
{
    private static readonly PromptContext Other = new("standard", null, null, null, EmailLayout: false);
    private static readonly PromptContext Email = Other with { EmailLayout = true, Kind = AppKind.Email };
    private static readonly PromptContext Chat = Other with { Chat = ChatLayout.OneParagraph, Kind = AppKind.PersonalChat, Style = Style.Casual };
    private static readonly PromptContext WorkChat = Other with { Chat = ChatLayout.Paragraphs, Kind = AppKind.WorkChat, Style = Style.Casual };

    /// <summary>The built-in word list's verdict, as the app passes it: names are not ordinary words.</summary>
    private static readonly Func<string, bool> Ordinary = word => word is not ("emma" or "sam" or "priya");
    private static readonly PromptContext Document = Other with { Kind = AppKind.Document, FormattingHint = FormattingHintMapper.For(AppKind.Document) };

    // ---- Every app

    [Fact]
    public void MarkdownHardBreaks_NeverReachThePastedText()
    {
        Assert.Equal("Hi Sarah,\nThanks for the deck.", PasteLayout.Finish("Hi Sarah,  \nThanks for the deck.  ", Other));
    }

    [Fact]
    public void AnEmailAddress_IsLowerCase()
    {
        Assert.Equal(
            "You can reach me on 0612345678 or email me at sara.jones@gmail.com.",
            PasteLayout.Finish("You can reach me on 0612345678 or email me at Sara.Jones@Gmail.com.", Other));
    }

    [Fact]
    public void MoreThanOneBlankLine_IsOneBlankLine()
    {
        Assert.Equal("One.\n\nTwo.", PasteLayout.Finish("One.\n\n\n\nTwo.", Other));
    }

    [Fact]
    public void AListsLeadIn_StartsItsOwnLine()
    {
        Assert.Equal(
            "Quick update. The build is done.\nBefore Friday, can you do two things:\n1. Update the page\n2. Send the report",
            PasteLayout.Finish("Quick update. The build is done. Before Friday, can you do two things:\n1. Update the page\n2. Send the report", Other));
    }

    [Fact]
    public void AShortLeadIn_StaysOnItsSentencesLine()
    {
        Assert.Equal(
            "I need you to refactor the user service. It should:\n- Use the repository pattern\n- Add tests",
            PasteLayout.Finish("I need you to refactor the user service. It should:\n- Use the repository pattern\n- Add tests", Other));
    }

    // 4.1 · 69: Flash-Lite bullets an ordinal list and keeps the ordinals.
    [Fact]
    public void BulletedOrdinalsWithTheirCommas_AreANumberedList()
    {
        Assert.Equal(
            "Can you do three things for me?\n1. Update the pricing page\n2. Fix the broken link\n3. Send the report",
            PasteLayout.Finish("Can you do three things for me?\n- First, update the pricing page.\n- Second, fix the broken link.\n- Third, send the report.", Other));
    }

    [Fact]
    public void SpokenBulletsWithOrdinalWords_StayBullets()
    {
        Assert.Equal("- First item\n- Second item", PasteLayout.Finish("- First item\n- Second item", Other));
    }

    [Theory]
    [InlineData("I need help.\nIt is late.", "I need help. It is late.")]
    [InlineData("A quick update.\n\nThe build is done.", "A quick update. The build is done.")]
    public void FlashLitesShortText_IsOneBlock(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.ShortTextAsOneBlock(text, text, Other, Ordinary));
    }

    [Fact]
    public void FlashLitesShortText_KeepsABreakTheSpeakerAskedFor_AndAChatsOwnLayout()
    {
        Assert.Equal("Milk.\nEggs.", PasteLayout.ShortTextAsOneBlock("Milk.\nEggs.", "Milk new line eggs", Other, Ordinary));
        Assert.Equal("Hi.\n\nThe build is done.", PasteLayout.ShortTextAsOneBlock("Hi.\n\nThe build is done.", "Hi. The build is done.", WorkChat, Ordinary));
        Assert.Equal("Hi.\n\nThe build is done.", PasteLayout.ShortTextAsOneBlock("Hi.\n\nThe build is done.", "Hi. The build is done.", Document, Ordinary));
    }

    [Fact]
    public void FlashLitesLongText_KeepsItsParagraphs()
    {
        string paragraph = string.Join(' ', Enumerable.Repeat("This is a long sentence of eight words.", 5));
        string text = paragraph + "\n\n" + paragraph;
        Assert.Equal(text, PasteLayout.ShortTextAsOneBlock(text, text, Other, Ordinary));
    }

    // ---- A list the speaker spelled out is a list, whichever engine ran and whatever it did

    [Theory]
    [InlineData(
        "Can you do three things for me. First update the pricing page, second fix the broken link, and third send the report to the client.",
        "Can you do three things for me:\n1. Update the pricing page\n2. Fix the broken link\n3. Send the report to the client")]
    [InlineData(
        "Hey Sam. Before Friday, can you do two things: first, update the pricing page, and second, send the report to the client. Thanks, Alex.",
        "Hey Sam.\nBefore Friday, can you do two things:\n1. Update the pricing page\n2. Send the report to the client\nThanks, Alex.")]
    [InlineData(
        "First open the file, then second check the log.",
        "1. Open the file\n2. Check the log")]
    [InlineData(
        "Can you do two things:\nfirst, update the pricing page\nsecond, send the report",
        "Can you do two things:\n1. Update the pricing page\n2. Send the report")]
    // Ticket 20: numbers set off by a comma, as people say them in a chat.
    [InlineData(
        "Three things to sort out: one, buy a cake. Two, pick up the flowers. Three, get there by noon.",
        "Three things to sort out:\n1. Buy a cake\n2. Pick up the flowers\n3. Get there by noon")]
    [InlineData(
        "Here's the agenda for Thursday. One, review the blockers. Two, assign the new tickets. Three, plan the demo.",
        "Here's the agenda for Thursday:\n1. Review the blockers\n2. Assign the new tickets\n3. Plan the demo")]
    [InlineData(
        "Two options for the offsite, one, Lisbon in May, two, Berlin in June.",
        "Two options for the offsite:\n1. Lisbon in May\n2. Berlin in June")]
    [InlineData(
        "Can you grab a few things on the way home? One, milk. Two, eggs. And three, some bread.",
        "Can you grab a few things on the way home?\n1. Milk\n2. Eggs\n3. Some bread")]
    [InlineData(
        "Here's the plan:\none, book the hotel\ntwo, renew my passport",
        "Here's the plan:\n1. Book the hotel\n2. Renew my passport")]
    [InlineData(
        "Three things for my trip, one book the hotel, two renew my passport, three buy a charger.",
        "Three things for my trip:\n1. Book the hotel\n2. Renew my passport\n3. Buy a charger")]
    // Gemini's digits, kept in the sentence.
    [InlineData(
        "Three things for the weekend: 1. Buy a cake. 2. Pick up the flowers. 3. Call Grandma",
        "Three things for the weekend:\n1. Buy a cake\n2. Pick up the flowers\n3. Call Grandma")]
    [InlineData(
        "Two options for the off-site: 1, Lisbon in May; 2, Berlin in June",
        "Two options for the off-site:\n1. Lisbon in May\n2. Berlin in June")]
    [InlineData(
        "Can you grab a few things on the way home? 1. Milk 2. Eggs 3. Some bread",
        "Can you grab a few things on the way home?\n1. Milk\n2. Eggs\n3. Some bread")]
    // 4.1 · 40: the speech model's digits, with no mark before the first.
    [InlineData(
        "Notes for the review 1. Check the budget numbers 2. Send the slides to Priya 3. Book the room for Friday.",
        "Notes for the review:\n1. Check the budget numbers\n2. Send the slides to Priya\n3. Book the room for Friday")]
    // 4.1 · 63: three in a row without their commas (owner: always a list), or "first" run on from the lead-in.
    [InlineData(
        "Here is the agenda for Monday: one budget review, two hiring plans, three the office move.",
        "Here is the agenda for Monday:\n1. Budget review\n2. Hiring plans\n3. The office move")]
    [InlineData(
        "We need one projector, two laptops and three chairs.",
        "We need:\n1. Projector\n2. Laptops\n3. Chairs")]
    [InlineData(
        "The next steps are first update the pricing page, second send the contract to legal and third book a demo with the Salesforce team.",
        "The next steps are:\n1. Update the pricing page\n2. Send the contract to legal\n3. Book a demo with the Salesforce team")]
    [InlineData(
        "I want to first check the logs, second restart the server and third call Sam.",
        "I want to:\n1. Check the logs\n2. Restart the server\n3. Call Sam")]
    public void ASpokenList_IsANumberedList(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Other));
    }

    [Theory]
    [InlineData("I did it first and then left.")]
    [InlineData("First come, first served.")]
    [InlineData("Revenue grew in the first and second quarter.")]
    [InlineData("First of all, the second draft is better.")]
    [InlineData("One, two, three, go! Race you to the car.")]
    [InlineData("Can you book a table for one, two if Sam comes along?")]
    [InlineData("We need two, maybe three more people on the queue.")]
    [InlineData("Only one, two at most, of the tests failed.")]
    [InlineData("Three things for my trip, one book the hotel, two renew my passport.")]
    [InlineData("I have two things to say, one is that the build failed and two is that nobody noticed.")]
    [InlineData("I bought one book and two pens.")]
    [InlineData("Read section 1. Then read section 2. Both are short.")]
    [InlineData("We came in at number 1. They came in at number 2. Nobody else finished.")]
    [InlineData("We land on December 1, 2026 at 10:30.")]
    [InlineData("The rooms are 1, 2 and 3.")]
    [InlineData("It costs $5. 2 people are coming.")]
    // 4.1 · 63: a "first" or "one" mid-clause needs two more, and none after "the", "at" or "in".
    [InlineData("At one point, two people walked in and three dogs barked.")]
    [InlineData("We met in one week, two days and three hours.")]
    [InlineData("Revenue grew in the first, second and third quarter.")]
    [InlineData("She finished first, second and third in the three races.")]
    [InlineData("We first met in May, second time was June.")]
    public void OrdinalsAndNumbersAsOrdinaryWords_AreLeftAlone(string text)
    {
        Assert.Equal(text, PasteLayout.Finish(text, Other));
    }

    // ---- "like" and "you know" as fillers go (ticket 20), except word for word and Light

    [Theory]
    [InlineData("Did you see the news? It's, like, so sad.", "Did you see the news? It's so sad.")]
    [InlineData("Like, I just tried the new ramen place.", "I just tried the new ramen place.")]
    [InlineData("The broth was amazing. Like, you have to come.", "The broth was amazing. You have to come.")]
    [InlineData("You know, I think we should push the launch.", "I think we should push the launch.")]
    [InlineData("Could you bring it on Friday, you know, when we meet for lunch?", "Could you bring it on Friday, when we meet for lunch?")]
    [InlineData("We land at 10pm so, like, pack light.", "We land at 10pm so pack light.")]
    [InlineData("The movie was, like, really good but, you know, way too long.", "The movie was really good but way too long.")]
    [InlineData("It was, like, you know, amazing.", "It was amazing.")]
    [InlineData("Hey Sam, like, what time are we starting?", "Hey Sam, what time are we starting?")]
    [InlineData("The thing is, you know, it's broken.", "The thing is, it's broken.")]
    [InlineData("The deploy went fine, you know. We just need to watch it.", "The deploy went fine. We just need to watch it.")]
    [InlineData("I'll be there in like five minutes.", "I'll be there in five minutes.")]
    [InlineData("It took like an hour to get through security.", "It took an hour to get through security.")]
    [InlineData("I waited for like 20 minutes.", "I waited for 20 minutes.")]
    [InlineData("So, like, we should probably call the vendor.", "We should probably call the vendor.")]
    [InlineData("It's like so sad they're closing it.", "It's so sad they're closing it.")]
    [InlineData("The contract is like almost ready.", "The contract is almost ready.")]
    [InlineData("We land at 10 PM, so like, pack light.", "We land at 10 PM, so pack light.")]
    [InlineData("I restarted it and you know, it worked.", "I restarted it and it worked.")]
    public void AFillerLikeOrYouKnow_IsDropped(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Other, Ordinary));
    }

    [Theory]
    [InlineData("I really like the new kitchen, it looks so clean.")]
    [InlineData("Bring some snacks, like chips and dip, for the drive.")]
    [InlineData("It looks like the build failed again.")]
    [InlineData("Do you know when the client call is?")]
    [InlineData("You know what, let's just order pizza.")]
    [InlineData("I'd like two coffees and a croissant.")]
    [InlineData("It feels like five years since we last met.")]
    [InlineData("Like I said, the build is fine.")]
    [InlineData("It's someone you know.")]
    [InlineData("Is it ready, you know?")]
    [InlineData("Likewise, the second draft is better.")]
    [InlineData("It's like so many other apps we tried.")]
    public void LikeAndYouKnowAsWords_StayPut(string text)
    {
        Assert.Equal(text, PasteLayout.Finish(text, Other, Ordinary));
    }

    [Theory]
    [InlineData(CleanupLevels.Verbatim)]
    [InlineData(CleanupLevels.Light)]
    public void WordForWordAndLight_KeepLikeAndYouKnow(string level)
    {
        const string text = "It's, like, so sad. I'll be there in like five minutes, you know.";
        Assert.Equal(text, PasteLayout.Finish(text, Other with { CleanupLevel = level }, Ordinary));
    }

    // ---- An opening filler goes, except word for word

    [Theory]
    [InlineData("So, quick update on the launch.", "Quick update on the launch.")]
    [InlineData("Okay so I need you to refactor the user service.", "I need you to refactor the user service.")]
    [InlineData("Well, the build is done.", "The build is done.")]
    [InlineData("So far the build is fine.", "So far the build is fine.")]
    [InlineData("Okay.", "Okay.")]
    public void AnOpeningFiller_IsDropped(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Other));
    }

    [Fact]
    public void WordForWord_KeepsAnOpeningFiller()
    {
        Assert.Equal("So, quick update on the launch.", PasteLayout.Finish("So, quick update on the launch.", Other with { CleanupLevel = "verbatim" }));
    }

    // ---- Email

    [Fact]
    public void AnEmailBodyInOneLineASentence_IsOneParagraph()
    {
        Assert.Equal(
            "Quick update on the launch. The build is done.\n\nI'm a bit worried about the timeline.",
            PasteLayout.Finish("Quick update on the launch.\nThe build is done.\n\nI'm a bit worried about the timeline.", Email));
    }

    [Fact]
    public void AnEmail_GetsItsGreetingAndSignOffOnTheirOwnLines()
    {
        Assert.Equal(
            "Hi Sarah,\n\nThanks for sending the deck over. Can we go through it tomorrow morning?\n\nThanks,\nAlex",
            PasteLayout.Finish("Hi Sarah, thanks for sending the deck over. Can we go through it tomorrow morning? Thanks, Alex.", Email));
    }

    [Theory]
    [InlineData("Dear Mr Lee, thank you for your time today.", "Dear Mr Lee,\n\nThank you for your time today.")]
    [InlineData("Hello team, the release is out.", "Hello team,\n\nThe release is out.")]
    [InlineData("Good morning Priya, the invoice is attached.", "Good morning Priya,\n\nThe invoice is attached.")]
    [InlineData("Hey Sam. The build is done.", "Hey Sam,\n\nThe build is done.")]
    public void EveryCommonGreeting_GetsItsOwnLine(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Email));
    }

    [Theory]
    [InlineData("Let me know. Best regards, Priya.", "Let me know.\n\nBest regards,\nPriya")]
    [InlineData("Let me know. Kind regards, Tom Baker", "Let me know.\n\nKind regards,\nTom Baker")]
    [InlineData("Let me know. Cheers, Jo!", "Let me know.\n\nCheers,\nJo")]
    [InlineData("Let me know. Thanks!", "Let me know.\n\nThanks!")]
    [InlineData("Let me know. Thank you.", "Let me know.\n\nThank you.")]
    public void EveryCommonSignOff_GetsItsOwnLine(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Email));
    }

    [Theory]
    [InlineData("Thank you for your time today.")]
    [InlineData("Hello world is the first program I wrote.")]
    [InlineData("Yeah, sounds good. I will be there in five minutes.")]
    [InlineData("Best of luck with the launch.")]
    public void AnEmailWithNoGreetingOrSignOff_IsLeftAsItIs(string text)
    {
        Assert.Equal(text, PasteLayout.Finish(text, Email));
    }

    [Fact]
    public void AnEmailAlreadyLaidOut_IsLeftAsItIs()
    {
        const string laidOut = "Hey Sam,\n\nQuick update on the launch.\n\nBefore Friday, can you do two things:\n1. Update the pricing page\n2. Send the report\n\nThanks,\nAlex";

        Assert.Equal(laidOut, PasteLayout.Finish(laidOut, Email));
    }

    [Fact]
    public void AListInAnEmail_IsSetOffByBlankLines()
    {
        Assert.Equal(
            "Hey Sam,\n\nThe build is done.\n\nBefore Friday, can you do two things:\n1. Update the page\n2. Send the report\n\nThanks,\nAlex",
            PasteLayout.Finish("Hey Sam, the build is done. Before Friday, can you do two things:\n1. Update the page\n2. Send the report\nThanks, Alex.", Email));
    }

    // ---- Chat

    // Ticket 59 (owner, 2026-10-20): a personal chat message is one paragraph, like a typed text; a
    // work chat message is short paragraphs by topic. Casual still drops the closing full stop.

    [Theory]
    [InlineData("Sounds good, see you at five.", "Sounds good, see you at five")]
    [InlineData("Sounds good. See you at five.", "Sounds good. See you at five")]
    [InlineData("Haha yeah that was so funny.\nAre you coming tonight or not?", "Haha yeah that was so funny. Are you coming tonight or not?")]
    [InlineData("First the flights.\n\nThen the hotel.", "First the flights. Then the hotel")]
    [InlineData("Wait...", "Wait...")]
    [InlineData("Ask about the plan etc.", "Ask about the plan etc.")]
    [InlineData("It costs 3.50.", "It costs 3.50")]
    public void APersonalChatMessage_IsOneParagraph(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Chat, Ordinary));
    }

    [Theory]
    [InlineData("Hey Emma\nThe hotel's booked.\nWe land Friday at 10pm.", "Hey Emma, the hotel's booked. We land Friday at 10pm")]
    [InlineData("Hey Emma,\nThe hotel's booked.", "Hey Emma, the hotel's booked")]
    [InlineData("Hi Sam\nEmma says hi.", "Hi Sam, Emma says hi")]
    [InlineData("Hey\nI booked it.", "Hey, I booked it")]
    [InlineData("All done\nSee you soon.", "All done. See you soon")]
    public void ALineTheModelBrokeOff_JoinsTheParagraph(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, Chat, Ordinary));
    }

    [Theory]
    [InlineData("The build is done.\nTesting starts Monday.\n\nAlso, the offsite moved to May.", "The build is done. Testing starts Monday\n\nAlso, the offsite moved to May")]
    [InlineData("I've pushed the fix. Can you take a look when you're free?", "I've pushed the fix. Can you take a look when you're free?")]
    public void AWorkChatMessage_IsShortParagraphs(string text, string expected)
    {
        Assert.Equal(expected, PasteLayout.Finish(text, WorkChat, Ordinary));
    }

    [Fact]
    public void AChatList_KeepsItsLines()
    {
        Assert.Equal(
            "Can you do two things:\n1. Update the page\n2. Send the report",
            PasteLayout.Finish("Can you do two things:\n1. Update the page.\n2. Send the report.", Chat));
        Assert.Equal(
            "The build is done. Before Friday, can you do two things:\n1. Update the page\n2. Send the report",
            PasteLayout.Finish("The build is done.\nBefore Friday, can you do two things:\n1. Update the page.\n2. Send the report.", Chat));

        // 4.1 · 40, the first-time walkthrough: a short work-chat list skips the model, so the speech
        // model's own digits are laid out in code.
        Assert.Equal(
            "Notes for the review:\n1. Check the budget numbers\n2. Send the slides to Priya\n3. Book the room for Friday",
            PasteLayout.Finish("Notes for the review 1. Check the budget numbers 2. Send the slides to Priya 3. Book the room for Friday.", WorkChat));

        // 4.1 · 86: a work chat's sign-off after a list is its own paragraph, whatever the model did.
        Assert.Equal(
            "Before Friday, can you do two things:\n1. Update the page\n2. Send the report\n\nThanks, Alex",
            PasteLayout.Finish("Before Friday, can you do two things:\n1. Update the page\n2. Send the report\nThanks, Alex", WorkChat));
    }

    // ---- Documents

    [Fact]
    public void AListInADocument_IsSetOffByBlankLines()
    {
        Assert.Equal(
            "The build is done.\n\nCan you do two things:\n1. Update the page\n2. Send the report\n\nThanks, Alex.",
            PasteLayout.Finish("The build is done. Can you do two things:\n1. Update the page\n2. Send the report\nThanks, Alex.", Document));
    }
}
