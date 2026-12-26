using System.IO;
using System.Text;
using VoiceCtrl.Core.Personalization;
using Xunit;

namespace VoiceCtrl.Core.Tests.Personalization;

public class LearnedWordsTests : IDisposable
{
    private static readonly HashSet<string> Ordinary = new(StringComparer.OrdinalIgnoreCase)
    {
        "i", "will", "send", "it", "to", "tomorrow", "report", "the", "colour", "teh", "cuba",
    };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"VoiceCtrlTests_{Path.GetRandomFileName()}");
    private readonly PersonalizationLibrary _library;
    private readonly LearnedWords _learned;

    public LearnedWordsTests()
    {
        Directory.CreateDirectory(_directory);
        _library = new PersonalizationLibrary(Path.Combine(_directory, "dictionary.txt"), Path.Combine(_directory, "snippets.txt"));
        _learned = new LearnedWords(_library, Path.Combine(_directory, "learned-words.txt"), Ordinary.Contains);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    private PasteEditKind Fix(string heard, string typed) =>
        _learned.LearnFromEdit($"I will send it to {heard} tomorrow.", $"I will send it to {typed} tomorrow.");

    private DictionaryEntry Entry(string word) => _learned.Marked(_library.Dictionary()).Single(e => e.Word == word);

    [Fact]
    public void A_spelling_fix_adds_the_word_with_what_was_misheard_and_marks_it()
    {
        Assert.Equal(PasteEditKind.SpellingFix, Fix("Adarsh", "Aadersh"));

        DictionaryEntry entry = Entry("Aadersh");
        Assert.Equal(["Adarsh"], entry.AlsoHeardAs);
        Assert.Equal(LearnedSource.Fix, entry.Learned);
    }

    [Fact]
    public void A_misheard_form_made_of_ordinary_words_is_not_kept()
    {
        // "cuba netties" → Kubernetes is learned, but mapping ordinary words would rewrite them.
        _learned.LearnFromEdit("I will send it to the cuba report tomorrow.", "I will send it to the Cubaa report tomorrow.");

        Assert.Empty(Entry("Cubaa").AlsoHeardAs);
    }

    [Fact]
    public void An_own_edit_adds_nothing()
    {
        Assert.Equal(PasteEditKind.OwnEdit, Fix("Bob", "Robert"));

        Assert.Empty(_library.Dictionary());
    }

    [Fact]
    public void A_removed_learned_word_is_never_learned_again()
    {
        Fix("Adarsh", "Aadersh");
        _library.RemoveWord("Aadersh");

        Fix("Adarsh", "Aadersh");

        Assert.Empty(_library.Dictionary());
    }

    [Fact]
    public void Undo_of_a_remove_brings_the_mark_back()
    {
        Fix("Adarsh", "Aadersh");
        DictionaryEntry removed = _library.Dictionary()[0];
        int at = _library.RemoveWord("Aadersh");

        _library.RestoreWord(removed, at);

        Assert.Equal(LearnedSource.Fix, Entry("Aadersh").Learned);
    }

    [Fact]
    public void A_word_added_by_hand_after_removing_it_is_the_users()
    {
        Fix("Adarsh", "Aadersh");
        _library.RemoveWord("Aadersh");

        _library.SaveWord(null, "Aadersh", "");
        _learned.ClaimByUser("Aadersh");

        Assert.Null(Entry("Aadersh").Learned);
    }

    [Fact]
    public void The_users_own_words_are_left_alone()
    {
        _library.SaveWord(null, "Aadersh", "");

        Fix("Adarsh", "Aadersh");

        DictionaryEntry entry = Entry("Aadersh");
        Assert.Empty(entry.AlsoHeardAs);
        Assert.Null(entry.Learned);
    }

    [Fact]
    public void A_full_dictionary_learns_nothing_and_keeps_every_word()
    {
        for (int i = 0; i < CustomDictionary.MaxTerms; i++)
        {
            _library.SaveWord(null, $"Term{i}", "");
        }

        Fix("Adarsh", "Aadersh");

        Assert.Equal(CustomDictionary.MaxTerms, _library.Dictionary().Count);
        Assert.DoesNotContain(_library.Dictionary(), e => e.Word == "Aadersh");
    }

    [Fact]
    public void Spell_check_words_come_in_marked_without_ordinary_words_or_phrases()
    {
        int added = _learned.AddFromSpellCheck(["Aadersh", "colour", "teh", "two words", "Kubernetes", "aadersh"]);

        Assert.Equal(2, added);
        Assert.Equal(LearnedSource.SpellCheck, Entry("Aadersh").Learned);
        Assert.Equal(LearnedSource.SpellCheck, Entry("Kubernetes").Learned);
        Assert.Equal(2, _library.Dictionary().Count);
    }

    [Fact]
    public void Spell_check_words_are_taken_once_and_at_most_fifty_ever()
    {
        _learned.AddFromSpellCheck(Enumerable.Range(0, 60).Select(i => $"Name{i}"));
        Assert.Equal(LearnedWords.MaxFromSpellCheck, _library.Dictionary().Count);

        _library.RemoveWord("Name0");
        Assert.Equal(0, _learned.AddFromSpellCheck(["Name0", "Name55", "Fresh"]));
        Assert.Equal(LearnedWords.MaxFromSpellCheck - 1, _library.Dictionary().Count);
    }

    [Fact]
    public void The_dictionary_file_never_holds_the_mark()
    {
        Fix("Adarsh", "Aadersh");

        string file = File.ReadAllText(Path.Combine(_directory, "dictionary.txt"), Encoding.UTF8);
        Assert.Equal("Aadersh | Adarsh\n", file);
    }
}
