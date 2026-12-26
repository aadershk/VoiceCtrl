using System.IO;
using System.Text;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Personalization;

/// <summary>Why a Learned word is in the Dictionary (CONTEXT: Learned word).</summary>
public enum LearnedSource
{
    /// <summary>The user fixed its spelling by hand right after it was pasted.</summary>
    Fix,

    /// <summary>The user had added it to spell-check in Windows, Word, Chrome or Edge.</summary>
    SpellCheck,
}

/// <summary>
/// Learned words (4.1 · 22; CONTEXT: Learned word): Dictionary words VoiceCtrl adds on its own,
/// without asking. The words themselves go into <c>dictionary.txt</c> like any other;
/// <c>learned-words.txt</c> remembers which ones were learned and how, which is what the Hub's mark
/// shows. Every word ever learned stays in that file, so one the user removed is never learned
/// again (owner). A word the user adds by hand after that is theirs and loses the mark.
/// Nothing is ever logged but counts and kinds: a learned word is often a person's name.
/// </summary>
public sealed class LearnedWords(PersonalizationLibrary library, string path, Func<string, bool> isOrdinaryWord)
{
    /// <summary>The most words taken from spell-check, ever, so a long list can't fill the
    /// Dictionary (owner: at most 50).</summary>
    public const int MaxFromSpellCheck = 50;

    private const string FixState = "fix";
    private const string SpellCheckState = "spell-check";
    private const string UsersState = "yours";

    private const string Header = """
        # Words VoiceCtrl added to your Dictionary on its own.
        # fix: you fixed its spelling right after it was pasted.
        # spell-check: it was in your Windows, Word, Chrome or Edge spell-check.
        # yours: you added it again by hand after removing it.
        # A word listed here is never learned again, even after you remove it from the Dictionary.
        """;

    private readonly object _gate = new();

    /// <summary>
    /// A watch on a pasted Dictation ended with the box reading <paramref name="box"/>. If the only
    /// change was a spelling fix of one name or term, that word goes into the Dictionary, with what
    /// was misheard as its "also heard as" unless that was ordinary English (it would rewrite
    /// everyday words). Returns what the edit was, for the log.
    /// </summary>
    public PasteEditKind LearnFromEdit(string pasted, string box)
    {
        PasteEdit edit = SpellingFix.Find(pasted, box, isOrdinaryWord);
        if (edit is not { Kind: PasteEditKind.SpellingFix, Fixed: { } word, Heard: { } heard })
        {
            SimpleFileLogger.LogInfo($"Learned words: nothing learned ({edit.Kind})");
            return edit.Kind;
        }

        bool heardIsOrdinary = heard.Split(' ').All(isOrdinaryWord);
        lock (_gate)
        {
            Dictionary<string, string> states = ReadStates();
            if (states.ContainsKey(word))
            {
                SimpleFileLogger.LogInfo("Learned words: that word was learned before, so it isn't learned again");
                return edit.Kind;
            }

            DictionaryEditError error = library.SaveWord(null, word, heardIsOrdinary ? string.Empty : heard);
            if (error is DictionaryEditError.HeardAsTooLong or DictionaryEditError.HeardAsBadCharacter or DictionaryEditError.HeardAsTooMany)
            {
                error = library.SaveWord(null, word, string.Empty);
            }

            if (error != DictionaryEditError.None)
            {
                SimpleFileLogger.LogInfo($"Learned words: a spelling fix wasn't added ({error})");
                return edit.Kind;
            }

            states[word] = FixState;
            WriteStates(states);
        }

        SimpleFileLogger.LogInfo("Learned words: learned a word from a spelling fix");
        return edit.Kind;
    }

    /// <summary>
    /// Adds the user's spell-check words (<see cref="SpellCheckWords"/>) that are names or terms and
    /// not in the Dictionary or this list already, up to <see cref="MaxFromSpellCheck"/> ever.
    /// Returns how many were added.
    /// </summary>
    public int AddFromSpellCheck(IEnumerable<string> words)
    {
        int added = 0;
        lock (_gate)
        {
            Dictionary<string, string> states = ReadStates();
            int taken = states.Values.Count(state => state == SpellCheckState);
            var inDictionary = new HashSet<string>(library.Dictionary().Select(e => e.Word), StringComparer.OrdinalIgnoreCase);
            foreach (string raw in words)
            {
                string word = raw.Trim();
                if (taken >= MaxFromSpellCheck)
                {
                    break;
                }

                if (word.Any(char.IsWhiteSpace) || !SpellingFix.IsWordToLearn(word, isOrdinaryWord)
                    || states.ContainsKey(word) || inDictionary.Contains(word))
                {
                    continue;
                }

                DictionaryEditError error = library.SaveWord(null, word, string.Empty);
                if (error == DictionaryEditError.Full)
                {
                    break;
                }

                if (error == DictionaryEditError.None)
                {
                    states[word] = SpellCheckState;
                    inDictionary.Add(word);
                    taken++;
                    added++;
                }
            }

            if (added > 0)
            {
                WriteStates(states);
            }
        }

        if (added > 0)
        {
            SimpleFileLogger.LogInfo($"Learned words: added {added} word(s) from spell-check");
        }

        return added;
    }

    /// <summary><paramref name="entries"/> with the mark set on each word that was learned.</summary>
    public IReadOnlyList<DictionaryEntry> Marked(IReadOnlyList<DictionaryEntry> entries)
    {
        Dictionary<string, string> states;
        lock (_gate)
        {
            states = ReadStates();
        }

        return entries
            .Select(entry => states.TryGetValue(entry.Word, out string? state) && SourceOf(state) is { } source
                ? entry with { Learned = source }
                : entry)
            .ToList();
    }

    /// <summary>The user added <paramref name="word"/> by hand: if it was learned once, it is theirs
    /// now and shows no mark. It still never comes back by itself.</summary>
    public void ClaimByUser(string word)
    {
        lock (_gate)
        {
            Dictionary<string, string> states = ReadStates();
            if (states.TryGetValue(word.Trim(), out string? state) && state != UsersState)
            {
                states[word.Trim()] = UsersState;
                WriteStates(states);
            }
        }
    }

    private static LearnedSource? SourceOf(string state) => state switch
    {
        FixState => LearnedSource.Fix,
        SpellCheckState => LearnedSource.SpellCheck,
        _ => null,
    };

    /// <summary>Word → state, ignoring case. Unreadable lines are skipped, and an unreadable file
    /// reads as empty: the worst case is a missing mark, never a lost Dictionary word.</summary>
    private Dictionary<string, string> ReadStates()
    {
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path))
            {
                return states;
            }

            foreach (string line in File.ReadLines(path))
            {
                int tab = line.IndexOf('\t');
                if (line.StartsWith('#') || tab <= 0)
                {
                    continue;
                }

                string word = line[(tab + 1)..].Trim();
                if (word.Length > 0)
                {
                    states[word] = line[..tab].Trim();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SimpleFileLogger.LogInfo($"Learned words: couldn't read the list ({ex.GetType().Name})");
        }

        return states;
    }

    private void WriteStates(Dictionary<string, string> states)
    {
        var text = new StringBuilder(Header);
        text.Append('\n');
        foreach ((string word, string state) in states)
        {
            text.Append(state).Append('\t').Append(word).Append('\n');
        }

        try
        {
            AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(text.ToString()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The word is in the Dictionary either way; only its mark is lost.
            SimpleFileLogger.LogInfo($"Learned words: couldn't save the list ({ex.GetType().Name})");
        }
    }
}
