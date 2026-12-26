using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public class SmartCleanupGuardTests
{
    private static readonly string[] NoTerms = [];

    private static bool Accepts(string raw, string output, string level = "standard", string[]? terms = null) =>
        SmartCleanupGuard.Check(raw, output, level, terms ?? NoTerms).Accepted;

    [Fact]
    public void UnchangedWords_AreAccepted_WhateverTheCaseAndPunctuation() =>
        Assert.True(Accepts("send the report to john tomorrow", "Send the report to John tomorrow."));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyOutput_IsRejected(string output) =>
        Assert.False(Accepts("send the report", output));

    [Theory]
    [InlineData("Here is the cleaned text: Send the report.")]
    [InlineData("Here's your text: Send the report.")]
    [InlineData("```Send the report.```")]
    public void PreambleAndFences_AreRejected(string output) =>
        Assert.False(Accepts("send the report", output));

    [Fact]
    public void Standard_AcceptsFillerAndRepeatRemoval() =>
        Assert.True(Accepts("so um we we need to uh ship it today", "So we need to ship it today."));

    // ---- Ticket 56: the Formal Style's word swaps, made by the model itself

    [Theory]
    [InlineData("Yeah sounds good, I'll be there in like five minutes.", "Yes, sounds good. I will be there in five minutes.")]
    [InlineData("It's a tight timeline, I'm gonna call them.", "It is a tight timeline. I am going to call them.")]
    [InlineData("Nope, we kinda need it.", "No, we kind of need it.")]
    public void FormalWordSwaps_AreNotInventedWords(string raw, string output) =>
        Assert.True(Accepts(raw, output));

    [Fact]
    public void AnInventedWord_IsStillRejected_InFormalWording() =>
        Assert.False(Accepts("yeah sounds good", "Yes, that sounds very good."));

    // ---- Ticket 55: the per-app layouts

    [Fact]
    public void TheAndBeforeAListsLastOrdinal_GoesWithTheLayout() =>
        Assert.True(Accepts(
            "Can you do three things for me. First update the page, second fix the link, and third send the report.",
            "Can you do three things for me:\n1. Update the page\n2. Fix the link\n3. Send the report"));

    [Fact]
    public void ASpokenHeadingCommand_GoesWithTheLayout() =>
        Assert.True(Accepts(
            "Heading project goals.\n\nOur main goal is to cut onboarding time.",
            "Project goals\n\nOur main goal is to cut onboarding time."));

    [Theory]
    [InlineData("Okay so I need you to refactor the user service.", "I need you to refactor the user service.")]
    [InlineData("Alright, the build is done.", "The build is done.")]
    public void AnOpeningOkay_IsAFiller(string raw, string output) =>
        Assert.True(Accepts(raw, output));

    [Fact]
    public void Standard_RejectsAnInventedContentWord() =>
        Assert.False(Accepts("we need to ship it today", "We urgently need to ship it today."));

    [Fact]
    public void Standard_RejectsDroppedContentWordsWithoutARetraction() =>
        Assert.False(Accepts("we need to ship the new billing page today", "We need to ship it today."));

    [Fact]
    public void Standard_AcceptsARetractedSpan() =>
        Assert.True(Accepts("send it to john actually no make that sarah", "Send it to Sarah."));

    [Fact]
    public void Standard_AcceptsAtMostTwoFunctionWordInsertions() =>
        Assert.True(Accepts("ship it today", "Ship it to the today."));

    [Fact]
    public void Standard_RejectsMoreThanTwoInsertions() =>
        Assert.False(Accepts("ship it today", "Ship it to the a today."));

    [Fact]
    public void Verbatim_RejectsFillerRemoval() =>
        Assert.False(Accepts("so um we need it", "So we need it.", "verbatim"));

    [Fact]
    public void Verbatim_AcceptsCaseAndPunctuationOnly() =>
        Assert.True(Accepts("so um we need it", "So, um, we need it.", "verbatim"));

    [Fact]
    public void Numerals_AreAcceptedWhenNumberWordsWereSpoken() =>
        Assert.True(Accepts("the meeting is at three thirty on the fifth", "The meeting is at 3:30 on the 5th.", "verbatim"));

    [Fact]
    public void Digits_AreRejectedWhenNothingNumericWasSpoken() =>
        Assert.False(Accepts("the meeting is tomorrow", "The meeting is at 3 tomorrow."));

    [Fact]
    public void ListMarkers_BecomeNumbering() =>
        Assert.True(Accepts(
            "first buy milk second call the bank third book flights",
            "1. Buy milk\n2. Call the bank\n3. Book flights"));

    [Fact]
    public void ADictionaryTerm_MayReplaceTheWordsItWasHeardAs() =>
        Assert.True(Accepts("open the blue peak dashboard", "Open the Bluepeak dashboard.", terms: ["Bluepeak"]));

    [Fact]
    public void ADictionaryTerm_IsNotAllowedToAppearFromNowhere() =>
        Assert.False(Accepts("open the dashboard", "Open the Bluepeak dashboard.", terms: ["Bluepeak"]));

    [Fact]
    public void AnsweringTheDictation_IsRejected() =>
        Assert.False(Accepts("what is the capital of france", "The capital of France is Paris."));

    [Fact]
    public void ADictatedQuestion_StaysAQuestion() =>
        Assert.True(Accepts("what is the capital of france", "What is the capital of France?"));

    [Fact]
    public void EmailLayout_CannotAddAGreetingNobodySaid() =>
        Assert.False(Accepts("can we move the call to friday thanks", "Hi,\n\nCan we move the call to Friday?\n\nThanks,\nAlex"));

    [Fact]
    public void EmailLayout_MayMoveSpokenWordsIntoShape() =>
        Assert.True(Accepts("hi sarah can we move the call to friday thanks", "Hi Sarah,\n\nCan we move the call to Friday?\n\nThanks"));

    [Fact]
    public void Aggressive_AcceptsTighteningWithinTheLengthRatio() =>
        Assert.True(Accepts(
            "so basically the report is pretty much done now",
            "The report is done now.",
            "aggressive"));

    [Fact]
    public void Aggressive_RejectsCollapsingMostOfTheText() =>
        Assert.False(Accepts(
            "i just wanted to let you know that the report is basically done and ready",
            "Done.",
            "aggressive"));

    [Fact]
    public void Aggressive_RejectsDroppingAName() =>
        Assert.False(Accepts(
            "I spoke with Priya about the budget and she agreed with the plan",
            "I spoke about the budget and she agreed with the plan.",
            "aggressive"));

    [Fact]
    public void Standard_AcceptsAFalseStartThatTheSpeakerRestarted() =>
        Assert.True(Accepts("most of it was m most of it made sense but not all", "Most of it made sense, but not all."));

    [Fact]
    public void Standard_AcceptsAListsAndBecomingAComma() =>
        Assert.True(Accepts("send it to ann and bob and carol today", "Send it to Ann, Bob, and Carol today."));

    [Fact]
    public void Standard_AcceptsWait_AsARetraction() =>
        Assert.True(Accepts("the meeting is at 3 wait 4 pm in the main room", "The meeting is at 4 PM in the main room."));

    [Fact]
    public void AContractionIsTheSameWordsSpelledShort() =>
        Assert.True(Accepts("i have restructured it and i will send it", "I've restructured it and I'll send it."));

    [Fact]
    public void Standard_AcceptsMendingAWordTheRecogniserGarbled() =>
        Assert.True(Accepts("then we run refuctation tests on it", "Then we run refutation tests on it."));

    [Fact]
    public void Verbatim_DoesNotMendAnything() =>
        Assert.False(Accepts("then we run refuctation tests on it", "Then we run refutation tests on it.", "verbatim"));

    [Fact]
    public void Standard_RejectsSwappingARealWordForAnother() =>
        Assert.False(Accepts("the budget is for the harbor project", "The budget is for the garden project."));

    [Fact]
    public void Standard_RejectsMoreThanThreeMendedWords() =>
        Assert.False(Accepts(
            "the refuctation of those hipotheses and the interprettation of convergense are pending",
            "The refutation of those hypotheses and the interpretation of convergence are pending."));

    [Fact]
    public void ADictionaryTerm_IsMatchedThroughItsAlsoHeardAs()
    {
        DictionaryEntry kubernetes = new("Kubernetes", ["cooper netties"]);

        GuardResult result = SmartCleanupGuard.Check(
            "check the cooper netties cluster for errors", "Check the Kubernetes cluster for errors.", "standard", [kubernetes]);

        Assert.True(result.Accepted, result.Reason);
    }

    [Fact]
    public void ADictionaryTerm_IsFoundInsideALongerDroppedSpan() =>
        Assert.True(Accepts("send the notes to adarsh by the end of the day actually by noon", "Send the notes to Aadersh by noon.", terms: ["Aadersh"]));

    [Fact]
    public void Standard_AcceptsANameSwapMadeByARetraction() =>
        Assert.True(Accepts(
            "tell daniel the invoice is paid actually tell elena she handles the accounts",
            "Tell Elena the invoice is paid, she handles the accounts."));

    [Fact]
    public void Standard_AcceptsKindOfAsAHedge() =>
        Assert.True(Accepts("i was kind of hoping that we could talk", "I was hoping that we could talk."));

    [Fact]
    public void Standard_StillRejectsADroppedWordFarFromAnyRetraction() =>
        Assert.False(Accepts(
            "send the signed contract to the lawyer today and then file the invoice tomorrow actually friday",
            "Send the contract to the lawyer today and then file the invoice Friday."));

    // ---- 4.1 · 62: right answers the owner's test lost to the guard (the 4B's real outputs)

    [Theory]
    [InlineData("standard")]
    [InlineData("aggressive")]
    public void AListThatOpensWithTheSpeakersOwnHereIs_IsNoPreamble(string level) =>
        Assert.True(Accepts(
            "Here is the agenda for Monday: one budget review, two hiring plans, three the office book.",
            "Here is the agenda for Monday:  \n1. Budget review  \n2. Hiring plans  \n3. The office book",
            level));

    [Fact]
    public void AListItemMayLetGoOfAnArticle() =>
        Assert.True(Accepts(
            "The next steps are first update the pricing page, second send the contract to Legal and third book a demo with the Salesforce.",
            "The next steps are:  \n1. Update the pricing page  \n2. Send the contract to Legal  \n3. Book a demo with Salesforce"));

    [Fact]
    public void AnAcronymTheRecogniserCutShort_MayBeCompleted() =>
        Assert.True(Accepts(
            "We use Python, SQ and Power BI to build the dashboard and the API now responds in under 200 million.",
            "We use Python, SQL, and Power BI to build the dashboard. The API now responds in under 200 million."));

    [Fact]
    public void ALeadInTurnedHeading_StillLosesAVerb() =>
        Assert.False(Accepts(
            "The next steps are first update the pricing page, second send the contract to legal and third book a demo with the Salesforce team.",
            "Next steps\n\nFirst, update the pricing page.  \nSecond, send the contract to legal.  \nThird, book a demo with the Salesforce team."));

    [Theory]
    [InlineData("the call is at 3 PM on Friday", "The call is at 3 p.m. on Friday.")]
    [InlineData("the call is at 3 p.m. on Friday", "The call is at 3 PM on Friday.")]
    [InlineData("we start at 9 a.m. sharp", "We start at 9 AM sharp.")]
    public void PmAndPDotMDot_AreOneWord(string raw, string output) =>
        Assert.True(Accepts(raw, output));

    [Fact]
    public void TwoWordsSaidAsOne_MayBeWrittenAsOne() =>
        Assert.True(Accepts("we rewrote the front end in type script last week", "We rewrote the front end in TypeScript last week."));

    /// <summary>Polished keeps every name and number said; one written with punctuation, kept exactly, is kept.</summary>
    [Theory]
    [InlineData("Yeah sounds good, I'll be there in like five minutes.", "Yeah, sounds good, I'll be there in like five minutes.")]
    [InlineData("So basically, I'm not sure the build is ready.", "I'm not sure the build is ready.")]
    [InlineData("Yeah sounds good, I’ll be there in five minutes.", "Yeah, sounds good, I’ll be there in five minutes.")]
    [InlineData("so the call moved to 3:30 on Friday", "The call moved to 3:30 on Friday.")]
    [InlineData("so the budget is $1,500 this month", "The budget is $1,500 this month.")]
    [InlineData("so the budget is $1,500 this month", "The budget is $1500 this month.")]
    [InlineData("so I spoke with Jean-Luc about it", "I spoke with Jean-Luc about it.")]
    public void Aggressive_KeepsANameOrNumberWrittenWithPunctuation(string raw, string output) =>
        Assert.True(Accepts(raw, output, "aggressive"));

    /// <summary>Inventions and lost content planted beside each rule 62 loosened: every one is still caught.</summary>
    [Theory]
    // Preamble: the speaker's own "Here is" never lets the model's own opening in.
    [InlineData("send the report to sarah", "Here is the cleaned text: Send the report to Sarah.", "standard")]
    [InlineData("send the report to sarah", "Sure! Send the report to Sarah.", "aggressive")]
    [InlineData("here is the agenda one budget two hiring", "Here is the cleaned text:\n1. Budget\n2. Hiring", "standard")]
    // Articles: one goes, a content word does not, and three in prose are too many.
    [InlineData("send the contract to legal today", "Send contract to legal.", "standard")]
    [InlineData("we do not need the new laptop", "We need the new laptop.", "standard")]
    [InlineData("send the contract to the team and the board after the call", "Send contract to team and board after call.", "standard")]
    [InlineData("send the contract to the team", "Send contract to team.", "verbatim")]
    // Acronyms: completed only at the end, in capitals, by a letter or two.
    [InlineData("the AI team ships today", "The API team ships today.", "standard")]
    [InlineData("we use sq for the dashboard", "We use SQL for the dashboard.", "standard")]
    [InlineData("we use SQ for the dashboard", "We use SQLite for the dashboard.", "standard")]
    [InlineData("we use SQ for the dashboard", "We use SQL for the dashboard.", "verbatim")]
    [InlineData("we use SQL for the dashboard", "We use SQL and AWS for the dashboard.", "standard")]
    // Joined words: only the words said, glued.
    [InlineData("we rewrote it in type script", "We rewrote it in JavaScript.", "standard")]
    [InlineData("the call is at 3 PM", "The call is at 3 PM sharp.", "standard")]
    // Polished's names and numbers: a changed or lost one is still caught.
    [InlineData("so the call moved to 3:30 on Friday", "The call moved to 4:30 on Friday.", "aggressive")]
    [InlineData("so the budget is $1,500 this month", "The budget is $15 this month.", "aggressive")]
    [InlineData("so I spoke with Jean-Luc about it and Priya agreed", "I spoke with Jean about it and Priya agreed.", "aggressive")]
    [InlineData("so I spoke with Jean-Luc about it and Priya agreed", "I spoke with Jean-Luc about it and she agreed.", "aggressive")]
    public void PlantedInventionsAndLosses_AreStillRejected(string raw, string output, string level) =>
        Assert.False(Accepts(raw, output, level));

    [Fact]
    public void ARejection_SaysWhy()
    {
        GuardResult result = SmartCleanupGuard.Check("ship it", "Ship it immediately", "standard", NoTerms);
        Assert.False(result.Accepted);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }
}
