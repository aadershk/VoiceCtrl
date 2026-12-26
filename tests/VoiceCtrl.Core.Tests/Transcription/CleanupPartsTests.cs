using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public class CleanupPartsTests
{
    /// <summary>A sentence of <paramref name="words"/> plain words.</summary>
    private static string Sentence(int words) => "We " + string.Join(" ", Enumerable.Repeat("talked", words - 1)) + ".";

    private static string PartOf(string text) => text[..CleanupParts.NextCut(text, minWords: 30)];

    [Fact]
    public void ALongEnoughStart_IsCutAtTheEndOfItsSentence()
    {
        string first = Sentence(32);
        string text = first + " The next one is still going";

        Assert.Equal(first, PartOf(text));
    }

    [Fact]
    public void TooFewWords_OrNothingAfterTheSentence_IsNotCut()
    {
        Assert.Equal(0, CleanupParts.NextCut(Sentence(20) + " More words here.", minWords: 30));
        Assert.Equal(0, CleanupParts.NextCut(Sentence(40), minWords: 30));
    }

    [Fact]
    public void ShortSentences_AreGatheredUntilThereAreEnoughWords()
    {
        string text = Sentence(12) + " " + Sentence(12) + " " + Sentence(12) + " And more.";

        Assert.Equal(Sentence(12) + " " + Sentence(12) + " " + Sentence(12), PartOf(text));
    }

    [Fact]
    public void ASpokenCorrection_StaysWithTheSentenceItCorrects()
    {
        string text = Sentence(32) + " Actually, make that Friday. " + Sentence(10) + " Then more.";

        Assert.Equal(Sentence(32) + " Actually, make that Friday.", PartOf(text));
    }

    [Fact]
    public void ASpokenList_IsNeverSplit()
    {
        string list = "First, the budget. Second, the room. Third, the caterer.";
        string text = Sentence(30) + " I need three things. " + list + " That is all. Thanks.";

        Assert.Equal(Sentence(30) + " I need three things. " + list + " That is all.", PartOf(text));
    }

    [Fact]
    public void ATitleBeforeAName_IsNotASentenceEnd()
    {
        string text = Sentence(29) + " Ask Dr. Smith about it. Later on we go.";

        Assert.Equal(Sentence(29) + " Ask Dr. Smith about it.", PartOf(text));
    }

    // 38's one-minute clip: "the first part of the lecture" held the first cut back ~25 s (4.1 · 46).
    [Theory]
    [InlineData("I missed the first part of the lecture.")]
    [InlineData("It was my second day there.")]
    [InlineData("Give me a second to check.")]
    public void AnOrdinalAfterTheOrMy_IsNotAList(string sentence)
    {
        string text = Sentence(32) + " " + sentence + " " + Sentence(10);

        Assert.Equal(Sentence(32), PartOf(text));
    }

    [Theory]
    [InlineData("The first thing is the budget.")]
    [InlineData("First, the budget.")]
    public void AnOrdinalOpeningAListItem_IsStillAList(string sentence)
    {
        string text = Sentence(32) + " " + sentence + " " + Sentence(10);

        Assert.NotEqual(Sentence(32), PartOf(text));
    }

    [Fact]
    public void TextEndingASentence_MayBeCleanedWhole_BeforeMoreIsHeard()
    {
        string text = Sentence(20) + " " + Sentence(15);

        Assert.Equal(text.Length, CleanupParts.EndCut(text, minWords: 30));
        Assert.Equal(text.Length, CleanupParts.EndCut(text + " ", minWords: 30));
    }

    [Theory]
    [InlineData(" We talked")]                       // still going: no sentence end yet
    [InlineData(" Then we went to the.")]            // the next piece takes that full stop back
    [InlineData(" Ask Dr.")]                         // a title, not an end
    [InlineData(" There are three things.")]         // a list's lead-in: the list follows
    [InlineData(" Second, the room.")]               // a list going on
    public void TextThatMayStillGoOn_IsNotCleanedWhole(string ending)
    {
        Assert.Equal(0, CleanupParts.EndCut(Sentence(32) + ending, minWords: 30));
    }

    [Fact]
    public void TooFewWords_AreNotCleanedWhole()
    {
        Assert.Equal(0, CleanupParts.EndCut(Sentence(20), minWords: 30));
    }

    [Theory]
    [InlineData(" We went home after that.", true)]
    [InlineData(" and then", true)]
    [InlineData(" Actually, make that Friday.", false)]
    [InlineData(" Second, the room.", false)]
    public void ACutWhereTheTextEnded_StandsUnlessTheNextSentenceTakesItBackOrGoesOnWithAList(string after, bool stands)
    {
        Assert.Equal(stands, CleanupParts.KeepsCutBefore(after));
    }

    [Theory]
    [InlineData("standard", false, null, CleanupParts.SentenceWords)]
    [InlineData("aggressive", false, null, CleanupParts.SentenceWords)]
    [InlineData("light", false, null, CleanupParts.MinWords)]
    [InlineData("standard", true, null, CleanupParts.MinWords)]
    [InlineData("standard", false, "paragraphs", CleanupParts.MinWords)]
    public void CleanAndPolished_CleanASentenceAtATime_ExceptWhereSentencesAreGrouped(string level, bool email, string? chat, int expected)
    {
        var context = new PromptContext(level, null, null, null, email) { Chat = chat is null ? ChatLayout.None : ChatLayout.Paragraphs };
        Assert.Equal(expected, CleanupParts.MinWordsFor(context));
    }

    [Fact]
    public void ASentenceOfTenWords_IsAPartOnItsOwn()
    {
        const string text = "Yesterday we discuss the new contract with the whole team. Then we went home.";
        Assert.Equal(text.IndexOf(" Then", StringComparison.Ordinal), CleanupParts.NextCut(text, CleanupParts.SentenceWords));
    }
}
