using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Ticket 18: what one paste puts on the clipboard, given where the cursor is. Terminals
/// get pieces and nothing else; rich-text apps get a list as HTML when it starts its own line; every
/// other box gets the join's one space.</summary>
public class PastePlanTests
{
    private const string ListText = "Plan:\n- one\n- two";

    [Fact]
    public void Terminal_GetsPieces_NoHtml_NoJoin()
    {
        string text = string.Concat(Enumerable.Repeat("forecast the summer schedule ", 40)).TrimEnd();

        PastePlan plan = PastePlan.For(text, new PasteSpot(Terminal: true, RichText: false, Before: "abc", After: null));

        Assert.True(plan.Pieces.Count > 1);
        Assert.Equal(text, string.Concat(plan.Pieces));
        Assert.Null(plan.Html);
    }

    [Fact]
    public void Terminal_NeverSplitsAWindowsLineEnd()
    {
        string text = string.Join("\r\n", Enumerable.Range(1, 9).Select(i => $"line {i}"));

        PastePlan plan = PastePlan.For(text, new PasteSpot(Terminal: true, RichText: false, Before: null, After: null));

        Assert.Equal(text.Replace("\r\n", "\n"), plan.Text);
        Assert.DoesNotContain(plan.Pieces, piece => piece.Contains('\r'));
    }

    [Fact]
    public void RichTextApp_AtTheStartOfALine_GetsTheListAsHtml()
    {
        PastePlan plan = PastePlan.For(ListText, new PasteSpot(Terminal: false, RichText: true, Before: "Hi,\n", After: null));

        Assert.Equal([ListText], plan.Pieces);
        Assert.NotNull(plan.Html);
        Assert.Contains("<ul", plan.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void RichTextApp_WhereTheBoxCantBeRead_StillGetsHtml()
    {
        PastePlan plan = PastePlan.For(ListText, new PasteSpot(Terminal: false, RichText: true, Before: null, After: null));

        Assert.NotNull(plan.Html);
    }

    [Fact]
    public void RichTextApp_MidLine_PastesPlainWithTheJoin()
    {
        PastePlan plan = PastePlan.For(ListText, new PasteSpot(Terminal: false, RichText: true, Before: "We agreed.", After: null));

        Assert.Null(plan.Html);
        Assert.Equal([" " + ListText], plan.Pieces);
    }

    [Fact]
    public void OtherApp_ListStaysPlain_WithTheJoin()
    {
        PastePlan plan = PastePlan.For("Next step.", new PasteSpot(Terminal: false, RichText: false, Before: "today.", After: null));

        Assert.Null(plan.Html);
        Assert.Equal([" Next step."], plan.Pieces);
        Assert.Equal(" Next step.", plan.Text);
    }

    [Fact]
    public void Describe_NamesWhatChanged_WithoutTheText()
    {
        PastePlan plan = PastePlan.For("Next step.", new PasteSpot(Terminal: false, RichText: false, Before: "today.", After: null));

        Assert.Equal("space added before", plan.Describe());
        Assert.DoesNotContain("Next", plan.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_IsNull_WhenNothingChanged() =>
        Assert.Null(PastePlan.For("Hi.", new PasteSpot(Terminal: false, RichText: false, Before: "", After: "")).Describe());

    /// <summary>4.1 · 84: Chromium reads an empty box's end as U+FFFC. Taken for a word, it put a
    /// space after every Dictation in WhatsApp, and a Rewrite then missed it by one character.</summary>
    [Fact]
    public void AnEmbeddedObjectMark_IsNoText_SoNoSpaceGoesAfter()
    {
        PastePlan plan = PastePlan.For("Hello there.", new PasteSpot(Terminal: false, RichText: false, Before: "", After: "\uFFFC"));

        Assert.Equal("Hello there.", plan.Text);
        Assert.False(plan.SpaceAfter);
    }

    [Fact]
    public void Shown_LeavesOutTheJoinsSpaceInFront_AndKeepsTheOneAfter()
    {
        PastePlan plan = PastePlan.For("inserted words", new PasteSpot(Terminal: false, RichText: false, Before: "Before", After: "after"));

        Assert.Equal(" inserted words ", plan.Text);
        Assert.Equal("inserted words ", plan.Shown);
    }

    [Fact]
    public void Shown_ForAListAsRichText_HasNoMarkers()
    {
        PastePlan plan = PastePlan.For(ListText, new PasteSpot(Terminal: false, RichText: true, Before: "", After: null));

        Assert.Equal("Plan:\none\ntwo", plan.Shown);
    }
}
