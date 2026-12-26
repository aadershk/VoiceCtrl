using VoiceCtrl.Core.Personalization;
using Xunit;

namespace VoiceCtrl.Core.Tests.Personalization;

/// <summary>Learned words (4.1 · 22): only a one-word spelling fix of a name or term is learned;
/// rewording, rewrites and fixes to ordinary words never are (owner).</summary>
public class SpellingFixTests
{
    private static readonly HashSet<string> Ordinary = new(StringComparer.OrdinalIgnoreCase)
    {
        "i", "will", "send", "it", "to", "tomorrow", "the", "report", "is", "ready", "for", "review", "meeting",
        "call", "at", "three", "bob", "robert", "their", "there", "apple", "a", "we", "met", "and", "talked",
        "about", "plan", "cuba", "please", "ask", "deploy", "on", "new", "cluster", "today", "say", "hi",
    };

    private static PasteEdit Find(string pasted, string box) => SpellingFix.Find(pasted, box, Ordinary.Contains);

    [Fact]
    public void A_misheard_name_fixed_by_hand_is_a_spelling_fix()
    {
        PasteEdit edit = Find("I will send it to Adarsh tomorrow.", "I will send it to Aadersh tomorrow.");

        Assert.Equal(PasteEditKind.SpellingFix, edit.Kind);
        Assert.Equal("Adarsh", edit.Heard);
        Assert.Equal("Aadersh", edit.Fixed);
    }

    [Fact]
    public void The_paste_is_found_among_other_text_in_the_box()
    {
        PasteEdit edit = Find(
            "I will send it to Adarsh tomorrow.",
            "Hi team, quick note. I will send it to Aadersh tomorrow. And then I kept typing more words here.");

        Assert.Equal(PasteEditKind.SpellingFix, edit.Kind);
        Assert.Equal("Aadersh", edit.Fixed);
    }

    [Fact]
    public void A_name_split_into_words_by_the_recogniser_counts_as_one_fix()
    {
        PasteEdit edit = Find("Please deploy it on the cuba netties cluster today.", "Please deploy it on the Kubernetes cluster today.");

        Assert.Equal(PasteEditKind.SpellingFix, edit.Kind);
        Assert.Equal("cuba netties", edit.Heard);
        Assert.Equal("Kubernetes", edit.Fixed);
    }

    [Fact]
    public void A_box_left_as_pasted_is_unchanged()
    {
        Assert.Equal(PasteEditKind.Unchanged, Find("The report is ready for review.", "The report is ready for review.").Kind);
    }

    [Fact]
    public void Punctuation_and_list_markers_are_not_edits()
    {
        Assert.Equal(PasteEditKind.Unchanged, Find("The report is ready, for review", "The report is ready for review!").Kind);
        Assert.Equal(PasteEditKind.Unchanged, Find("1. The report is ready for review", "The report is ready for review").Kind);
    }

    [Fact]
    public void Rewording_is_the_users_own_edit()
    {
        // "Bob" and "Robert" neither look nor sound alike: a change of mind, not a spelling fix.
        Assert.Equal(PasteEditKind.OwnEdit, Find("I will send it to Bob tomorrow.", "I will send it to Robert tomorrow.").Kind);
        Assert.Equal(PasteEditKind.OwnEdit, Find("The meeting is at three.", "The call is at three.").Kind);
        Assert.Equal(PasteEditKind.OwnEdit, Find("I will send it to Sam tomorrow.", "I will send it to Samantha tomorrow.").Kind);
    }

    [Theory]
    [InlineData("Skippel", "Schiphol")]
    [InlineData("Jeminy", "Gemini")]
    [InlineData("Vedart", "Vedarth")]
    [InlineData("adarsh", "Adarsh")]
    public void Close_spellings_and_sound_alikes_are_spelling_fixes(string heard, string typed)
    {
        PasteEdit edit = Find($"I will send it to {heard} tomorrow.", $"I will send it to {typed} tomorrow.");

        Assert.Equal(PasteEditKind.SpellingFix, edit.Kind);
        Assert.Equal(typed, edit.Fixed);
    }

    [Fact]
    public void A_fix_to_an_ordinary_word_is_never_learned()
    {
        Assert.Equal(PasteEditKind.OwnEdit, Find("I will send it to their report.", "I will send it to there report.").Kind);
        Assert.Equal(PasteEditKind.OwnEdit, Find("I will send it to apple tomorrow.", "I will send it to Apple tomorrow.").Kind);
    }

    [Fact]
    public void Two_changes_are_the_users_own_edit()
    {
        PasteEdit edit = Find(
            "We met Adarsh and talked about the plan.",
            "We met Aadersh and talked about the new plan.");

        Assert.Equal(PasteEditKind.OwnEdit, edit.Kind);
    }

    [Fact]
    public void Two_words_typed_for_one_are_the_users_own_edit()
    {
        // Only a single word is learned (owner): "Maya Ortiz" for "Maia" is a rewrite.
        Assert.Equal(PasteEditKind.OwnEdit, Find("I will send it to Maia tomorrow.", "I will send it to Maya Ortiz tomorrow.").Kind);
    }

    [Fact]
    public void A_sent_or_cleared_box_no_longer_holds_the_paste()
    {
        Assert.Equal(PasteEditKind.NotFound, Find("I will send it to Adarsh tomorrow.", "").Kind);
        Assert.Equal(PasteEditKind.NotFound, Find("I will send it to Adarsh tomorrow.", "Say hi").Kind);
    }

    [Fact]
    public void A_paste_replaced_with_other_writing_is_the_users_own_edit()
    {
        PasteEdit edit = Find(
            "I will send it to Adarsh tomorrow.",
            "Completely different words were written here instead by the person at the keyboard today.");

        Assert.Equal(PasteEditKind.OwnEdit, edit.Kind);
    }

    [Fact]
    public void Too_short_a_paste_tells_nothing()
    {
        Assert.Equal(PasteEditKind.NotFound, Find("Adarsh", "Aadersh").Kind);
    }

    [Fact]
    public void A_possessive_learns_the_name_itself()
    {
        PasteEdit edit = Find("I will send it to Adarsh's report.", "I will send it to Aadersh's report.");

        Assert.Equal(PasteEditKind.SpellingFix, edit.Kind);
        Assert.Equal("Adarsh", edit.Heard);
        Assert.Equal("Aadersh", edit.Fixed);
    }

    [Fact]
    public void An_address_or_number_is_never_a_word_to_learn()
    {
        Assert.Equal(PasteEditKind.OwnEdit, Find("I will send it to adarsh tomorrow.", "I will send it to adarsh@mail.com tomorrow.").Kind);
        Assert.Equal(PasteEditKind.OwnEdit, Find("The report is 1200 for review.", "The report is 1300 for review.").Kind);
    }

    [Fact]
    public void Curly_and_straight_apostrophes_match()
    {
        Assert.Equal(PasteEditKind.Unchanged, Find("I will send Adarsh's report.", "I will send Adarsh’s report.").Kind);
    }
}
