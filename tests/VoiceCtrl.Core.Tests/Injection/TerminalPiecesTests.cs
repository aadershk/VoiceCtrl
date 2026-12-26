using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Gap B1 (ticket 18): a long Dictation reaches a terminal in pieces small enough that
/// Claude Code (over 800 characters or 2 line breaks) and Codex (over 1,000 characters) show the
/// words instead of folding them into "[Pasted text #1]". The pieces put together are the text.</summary>
public class TerminalPiecesTests
{
    private const string Sentence =
        "The quarterly review went well overall and the team hit most of its targets for the period. " +
        "We still need to tighten the forecast for the summer schedule because demand moved earlier than expected. ";

    [Theory]
    [InlineData("Fix the login bug.")]
    [InlineData("line one\nline two\nline three")]
    public void ShortText_IsOnePiece(string text) => Assert.Equal([text], TerminalPieces.Split(text));

    [Fact]
    public void LongLine_IsCutAfterASpace_IntoPiecesUnderTheLimit()
    {
        string text = string.Concat(Enumerable.Repeat(Sentence, 6)).TrimEnd();

        IReadOnlyList<string> pieces = TerminalPieces.Split(text);

        Assert.True(pieces.Count >= 2);
        AssertWithinLimits(pieces);
        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces.SkipLast(1), piece => Assert.EndsWith(" ", piece));
    }

    [Fact]
    public void ManyLines_HoldAtMostTwoBreaksEach_AndNoPieceStartsOrEndsWithABreak()
    {
        string text = "Here is the plan for tomorrow:\n- check the fleet schedule\n- send the crew roster\n" +
                      "- update the forecast sheet\n- call the airport about slots\n- book the review meeting\nThanks.";

        IReadOnlyList<string> pieces = TerminalPieces.Split(text);

        Assert.Equal(["Here is the plan for tomorrow:\n- check the fleet schedule\n- send the crew ",
                      "roster\n- update the forecast sheet\n- call the airport about ",
                      "slots\n- book the review meeting\nThanks."], pieces);
        AssertWithinLimits(pieces);
    }

    [Fact]
    public void ALineWithNoSpaces_IsCutInsideAWord_NotAtItsLineBreak()
    {
        string path = new('x', 590);
        string text = $"see\n{path}\nand\nmore";

        IReadOnlyList<string> pieces = TerminalPieces.Split(text);

        AssertWithinLimits(pieces);
        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces, piece => Assert.False(piece.StartsWith('\n') || piece.EndsWith('\n'), "a piece starts or ends with a break"));
    }

    [Fact]
    public void ParagraphsWithBlankLines_StayWhole()
    {
        string text = "First paragraph.\n\nSecond paragraph.\n\nThird paragraph.\n\nFourth.";

        IReadOnlyList<string> pieces = TerminalPieces.Split(text);

        AssertWithinLimits(pieces);
        Assert.Equal(text, string.Concat(pieces));
    }

    [Fact]
    public void AWordLongerThanAPiece_IsCutWhereItMust()
    {
        string text = new('x', 1500);

        IReadOnlyList<string> pieces = TerminalPieces.Split(text);

        AssertWithinLimits(pieces);
        Assert.Equal(text, string.Concat(pieces));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(42)]
    public void AnyText_PutsBackTogetherExactly(int seed)
    {
        var random = new Random(seed);
        string[] parts = ["word", "longerword", " ", " ", " ", "\n", "\n\n", ".", "- item"];
        string text = string.Concat(Enumerable.Range(0, 900).Select(_ => parts[random.Next(parts.Length)]));

        IReadOnlyList<string> pieces = TerminalPieces.Split(text);

        AssertWithinLimits(pieces);
        Assert.Equal(text, string.Concat(pieces));
    }

    private static void AssertWithinLimits(IReadOnlyList<string> pieces) =>
        Assert.All(pieces, piece =>
        {
            Assert.NotEmpty(piece);
            Assert.True(piece.Length <= TerminalPieces.MaxCharacters, $"{piece.Length} characters");
            Assert.True(piece.Count(c => c == '\n') <= TerminalPieces.MaxLineBreaks, "too many line breaks");
        });
}
