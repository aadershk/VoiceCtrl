using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Gap B3 (ticket 18): a Dictation joins the text around the cursor with exactly one space,
/// so a second Dictation never glues on ("today.Next") or doubles a space.</summary>
public class PasteJoinTests
{
    [Theory]
    [InlineData("I sent it today.", "I sent it today. Next step.")]
    [InlineData("Thanks", "Thanks Next step.")]
    [InlineData("Done!", "Done! Next step.")]
    [InlineData("He said \"yes\"", "He said \"yes\" Next step.")]
    public void AfterAWord_OneSpaceIsAdded(string before, string expected) =>
        Assert.Equal(expected, before + PasteJoin.Fit("Next step.", before, after: null));

    [Theory]
    [InlineData("I sent it today. ")]
    [InlineData("Line one\n")]
    [InlineData("Line one\r\n")]
    [InlineData("Tab\t")]
    [InlineData("")]
    public void AfterASpaceALineBreakOrNothing_NoSpaceIsAdded(string before) =>
        Assert.Equal("Next step.", PasteJoin.Fit("Next step.", before, after: null));

    [Fact]
    public void ALeadingSpace_IsNotDoubled() =>
        Assert.Equal("Next step.", PasteJoin.Fit("  Next step.", "today. ", after: null));

    [Theory]
    [InlineData("Call (")]
    [InlineData("say \"")]
    [InlineData("say “")]
    [InlineData("src/")]
    [InlineData("email me @")]
    public void AfterAnOpeningMark_NoSpaceIsAdded(string before) =>
        Assert.Equal("next", PasteJoin.Fit("next", before, after: null));

    [Theory]
    [InlineData(",")]
    [InlineData(".")]
    [InlineData(")")]
    public void BeforePunctuation_InTheDictation_NoSpaceIsAdded(string start) =>
        Assert.Equal(start + " then", PasteJoin.Fit(start + " then", "done", after: null));

    [Fact]
    public void BeforeAWord_OneSpaceFollows() =>
        Assert.Equal("red ", PasteJoin.Fit("red", "I like ", "apples"));

    [Theory]
    [InlineData(" apples")]
    [InlineData("\napples")]
    [InlineData("")]
    public void BeforeASpaceOrTheEnd_NoSpaceFollows(string after) =>
        Assert.Equal("red", PasteJoin.Fit("red ", "I like ", after));

    [Fact]
    public void BeforeTheBoxsOwnFullStop_TheDictationsFullStopGoes() =>
        Assert.Equal("and slept", PasteJoin.Fit("and slept.", "I went home ", "."));

    [Fact]
    public void AnEllipsis_StaysBeforeTheBoxsPunctuation() =>
        Assert.Equal("and then...", PasteJoin.Fit("and then...", "I went home ", "!"));

    [Fact]
    public void WhereTheBoxCantBeRead_TheTextIsUnchanged() =>
        Assert.Equal(" Next step. ", PasteJoin.Fit(" Next step. ", before: null, after: null));

    [Fact]
    public void EmptyText_StaysEmpty() => Assert.Equal(string.Empty, PasteJoin.Fit(string.Empty, "today.", "next"));
}
