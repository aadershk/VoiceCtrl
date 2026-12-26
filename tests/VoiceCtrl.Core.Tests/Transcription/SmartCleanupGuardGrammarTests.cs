using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

/// <summary>4.1 · 86: Clean and Polished fix grammar. The pairs are the Standard model's own answers
/// from the bench (`.scratch/v4-ship/smart-cleanup/41-86`).</summary>
public class SmartCleanupGuardGrammarTests
{
    private static readonly string[] NoTerms = [];

    private static bool Accepts(string raw, string output, string level = "standard") =>
        SmartCleanupGuard.Check(raw, output, level, NoTerms).Accepted;

    [Theory]
    [InlineData("The reports from last week is still not ready so we needs more time.", "The reports from last week are still not ready, so we need more time.")]
    [InlineData("Yesterday I go to the client office and we discuss the new contract.", "Yesterday I went to the client office and we discussed the new contract.")]
    [InlineData("Me and Sarah are going to finish the slides tonight.", "Sarah and I are going to finish the slides tonight.")]
    [InlineData("She don't want to change the design because it work fine already.", "She doesn't want to change the design because it works fine already.")]
    [InlineData("I have send the invoice last Monday but they didn't paid it yet.", "I sent the invoice last Monday, but they didn't pay it yet.")]
    [InlineData("There is three things we need to decide before Friday.", "There are three things we need to decide before Friday.")]
    [InlineData("I going to call the bank after lunch.", "I am going to call the bank after lunch.")]
    [InlineData("Him and his brother was at the party on Saturday.", "He and his brother were at the party on Saturday.")]
    [InlineData("This version is more faster than the old one and more easier to use.", "This version is faster than the old one and easier to use.")]
    [InlineData("Did you finished the review or you need more time?", "Did you finish the review or do you need more time?")]
    [InlineData("We bought two new chair and three desk for the office.", "We bought two new chairs and three desks for the office.")]
    [InlineData("If I would have known earlier I would have told you.", "If I had known earlier, I would have told you.")]
    [InlineData("I don't need no help with the setup, it's fine.", "I don't need any help with the setup, it's fine.")]
    [InlineData("I am waiting for your answer since two weeks.", "I have been waiting for your answer for two weeks.")]
    [InlineData("Can you, could you check if the, if the server is up?", "Can you check if the server is up?")]
    [InlineData("We should, the thing is we should move the launch to next week.", "We should move the launch to next week.")]
    [InlineData("Please let me know if is possible to move the call.", "Please let me know if it is possible to move the call.")]
    [InlineData("Why you didn't tell me the flight was cancelled?", "Why didn't you tell me the flight was cancelled?")]
    [InlineData("Us developers need better tools for testing.", "We developers need better tools for testing.")]
    [InlineData("Have you saw the email from the landlord about the rent?", "Have you seen the email from the landlord about the rent?")]
    [InlineData("The team is gonna finish the review and we ain't got any blockers.", "The team is going to finish the review and we don't have any blockers.")]
    public void AGrammarFix_IsAccepted_AtCleanAndPolished(string raw, string output)
    {
        Assert.True(Accepts(raw, output));
        Assert.True(Accepts(raw, output, "aggressive"));
    }

    [Theory]
    [InlineData("Yesterday I go to the client office and we discuss the new contract.", "Yesterday I went to the client office and we discussed the new contract.")]
    [InlineData("Me and Sarah are going to finish the slides tonight.", "Sarah and I are going to finish the slides tonight.")]
    public void Light_StillKeepsTheWordsAsSaid(string raw, string output) =>
        Assert.False(Accepts(raw, output, "light"));

    /// <summary>What a grammar fix never covers: the sentence's sense, person, negation or content.</summary>
    [Theory]
    [InlineData("We need the new laptop by Friday.", "We don't need the new laptop by Friday.")]
    [InlineData("We do not need the new laptop by Friday.", "We need the new laptop by Friday.")]
    [InlineData("He was at the party on Saturday.", "She was at the party on Saturday.")]
    [InlineData("You check the file before the call.", "You must check the file before the call.")]
    [InlineData("Yesterday I go to the client office.", "Yesterday I drove to the client office.")]
    [InlineData("We bought two new chair for the office.", "We bought two new tables for the office.")]
    [InlineData("I sent the invoice to the client.", "I sent the invoice to the client and the bank.")]
    [InlineData("The dog bit the man near the station.", "The man bit the dog near the station.")]
    [InlineData("In do I, I first write down the causal graph.", "I first write down the causal graph.")]
    [InlineData("Available seat kilometres give the passenger load factor.", "Available seat kilometers give the passenger load factor.")]
    public void ChangesBeyondGrammar_AreStillRejected(string raw, string output) =>
        Assert.False(Accepts(raw, output));

    [Theory]
    [InlineData("need", "needs")]
    [InlineData("discuss", "discussed")]
    [InlineData("go", "went")]
    [InlineData("stop", "stopped")]
    [InlineData("study", "studies")]
    [InlineData("make", "making")]
    [InlineData("person", "people")]
    public void SameWordForm_KnowsAWordsForms(string a, string b)
    {
        Assert.True(SmartCleanupGuard.SameWordForm(a, b));
        Assert.True(SmartCleanupGuard.SameWordForm(b, a));
    }

    [Theory]
    [InlineData("go", "drove")]
    [InlineData("chair", "table")]
    [InlineData("send", "spend")]
    public void SameWordForm_TellsDifferentWordsApart(string a, string b) =>
        Assert.False(SmartCleanupGuard.SameWordForm(a, b));

    [Theory]
    [InlineData("kilometres", "kilometers")]
    [InlineData("colour", "color")]
    [InlineData("organise", "organize")]
    [InlineData("analysed", "analyzed")]
    [InlineData("travelled", "traveled")]
    [InlineData("catalogue", "catalog")]
    [InlineData("licence", "license")]
    public void IsSpellingVariant_KnowsBritishAndAmericanSpelling(string british, string american) =>
        Assert.True(SmartCleanupGuard.IsSpellingVariant(british, american));

    [Theory]
    [InlineData("refuctation", "refutation")]
    [InlineData("rebrace", "rebase")]
    [InlineData("hour", "her")]
    public void IsSpellingVariant_LeavesOtherRepairsAlone(string said, string written) =>
        Assert.False(SmartCleanupGuard.IsSpellingVariant(said, written));

    [Theory]
    [InlineData("I mean, the colours are a bit, like, too loud.", "The colors are a bit too loud.", "The colours are a bit too loud.")]
    [InlineData("Summarise the following paragraph, thank you.", "Summarize the following paragraph, thank you.", "Summarise the following paragraph, thank you.")]
    [InlineData("Available seat kilometres give the load factor.", "Available seat kilometers give the load factor.", "Available seat kilometres give the load factor.")]
    [InlineData("We went to the theater.", "We went to the theater.", "We went to the theater.")]
    public void KeepSpelling_PutsTheSpeakersSpellingBack(string raw, string output, string expected) =>
        Assert.Equal(expected, SmartCleanupGuard.KeepSpelling(raw, output));
}
