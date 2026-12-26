using VoiceCtrl.Core.Personalization;
using Xunit;

namespace VoiceCtrl.Core.Tests.Personalization;

/// <summary>Names from screen (4.1 · 21): of everything the window shows, only names and terms are
/// kept, never ordinary words, numbers, keys or codes (owner).</summary>
public class ScreenNamesTests
{
    private static readonly HashSet<string> Ordinary = new(StringComparer.OrdinalIgnoreCase)
    {
        "to", "subject", "meeting", "on", "friday", "inbox", "mark", "hi", "can", "you", "send", "the", "draft",
        "new", "message", "phone", "reader", "paste", "spot", "reply", "all", "university", "of",
    };

    private static IReadOnlyList<string> Pick(params string[] window) => ScreenNames.Pick(null, window, Ordinary.Contains);

    [Fact]
    public void Names_in_an_email_header_are_kept_and_ordinary_words_dropped()
    {
        IReadOnlyList<string> names = Pick("To: Priya Raghunathan <priya.r@uva.nl>", "Subject: Meeting on Friday");

        Assert.Equal(["Priya", "Raghunathan"], names);
    }

    [Fact]
    public void A_capitalised_ordinary_word_is_not_a_name()
    {
        Assert.Empty(Pick("Inbox", "Mark all as read", "New message"));
    }

    [Fact]
    public void Days_and_months_are_not_names()
    {
        // 4.1 · 64: an inbox's "Friday" turned a spoken "Virat" into "Friday".
        Assert.Equal(["Rabobank"], Pick("Rabobank December", "Friday", "Thursday"));
    }

    [Fact]
    public void Lowercase_words_are_left_out()
    {
        // An email address's pieces and a word in lowercase: whatever they are, they are not shown as a name.
        Assert.Empty(Pick("priya.r@uva.nl", "run conda activate"));
    }

    [Fact]
    public void Code_names_with_capitals_inside_are_kept()
    {
        Assert.Equal(["PasteSpotReader", "iPhone", "easyJet", "LightGBM"], Pick("PasteSpotReader.cs iPhone easyJet LightGBM"));
    }

    [Fact]
    public void Words_with_digits_and_key_like_strings_are_never_kept()
    {
        Assert.Empty(Pick("AIzaSyD4kq9 sk-proj-abc123 A320 Q3", "xQzPfLmKw"));
    }

    [Fact]
    public void A_possessive_keeps_the_name()
    {
        Assert.Equal(["Vedarth"], Pick("Vedarth's draft"));
    }

    [Fact]
    public void Letters_beyond_English_are_names_too()
    {
        Assert.Equal(["Katarzyna", "Wiśniewski"], Pick("Katarzyna Wiśniewski"));
    }

    [Fact]
    public void Each_name_is_kept_once_in_the_order_given()
    {
        Assert.Equal(["Jansen", "Verhoeven"], Pick("Jansen", "Verhoeven, Jansen", "JANSEN"));
    }

    [Fact]
    public void Short_capitals_are_kept_but_single_letters_and_pairs_are_not()
    {
        Assert.Equal(["KLM"], Pick("KLM OK", "X Y"));
    }

    [Fact]
    public void A_crowded_window_keeps_the_box_names_then_those_nearest_it()
    {
        string inbox = string.Join(' ', Enumerable.Range(0, ScreenNames.Max + 20).Select(Name));

        // The reader hands the window over nearest the box first: the To line, then the inbox list.
        IReadOnlyList<string> names = ScreenNames.Pick("Hi Priya,", ["Oluwaseun Adeyemi", inbox], Ordinary.Contains);

        Assert.Equal(ScreenNames.Max, names.Count);
        Assert.Equal(["Priya", "Oluwaseun", "Adeyemi", Name(0)], names.Take(4));
    }

    [Fact]
    public void An_overlong_word_is_not_a_name()
    {
        Assert.Empty(Pick(new string('A', 1) + new string('b', 40)));
    }

    /// <summary>A distinct made-up name per number: Zoaara, Zoabra, ... (letters only).</summary>
    private static string Name(int number) => "Zo" + (char)('a' + number / 26) + (char)('a' + number % 26) + "ra";
}
