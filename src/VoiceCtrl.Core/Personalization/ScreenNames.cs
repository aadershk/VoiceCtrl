using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Personalization;

/// <summary>
/// Names from screen (4.1 · 21; CONTEXT: Names from screen): picks the names and terms out of the
/// text a window shows, for one Dictation to spell like Dictionary words. Everything else is dropped
/// here, so only these few words are ever kept or sent with an Online recording (owner).
///
/// A name is a word the speech model is likely to misspell: capitalised or with capitals inside
/// ("Raghunathan", "PasteSpotReader", "KLM"), and not ordinary English. Lowercase words, numbers,
/// and anything holding a digit (keys, codes, IDs) are never names.
/// </summary>
public static partial class ScreenNames
{
    /// <summary>A crowded window (a chat list, an inbox) shows hundreds, and each extra name is one
    /// more chance for the corrector to rewrite a word that was said as it is.</summary>
    public const int Max = 60;

    private const int MinLength = 3;
    private const int MaxLength = 30;
    private const int MaxAcronymLength = 8;

    /// <summary>Days and months: English the speech model always writes right, shown on every inbox
    /// and calendar, so as names they only take other words; an inbox's "Friday" took a spoken
    /// "Virat" by sound (4.1 · 64).</summary>
    private static readonly HashSet<string> Calendar = new(StringComparer.OrdinalIgnoreCase)
    {
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday",
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
    };

    /// <summary>
    /// The names in the <paramref name="box"/> being typed in, then those in the <paramref name="window"/>
    /// texts, which come nearest the box first: an email's To line, a chat's latest messages. Each name
    /// once, first casing kept; at most <see cref="Max"/>. Not by how often a name is shown: apps repeat
    /// a list row's text in its parts, so a long inbox would outnumber the To line.
    /// </summary>
    public static IReadOnlyList<string> Pick(string? box, IEnumerable<string> window, Func<string, bool> isOrdinaryWord) =>
        (from text in (box is null ? window : window.Prepend(box))
         from Match token in Token().Matches(text)
         let word = Possessive().Replace(token.Value, string.Empty).Trim('\'', '’')
         where IsName(word, isOrdinaryWord)
         select word)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(Max)
        .ToList();

    private static bool IsName(string word, Func<string, bool> isOrdinaryWord)
    {
        if (word.Length < MinLength || word.Length > MaxLength || word.Any(c => char.IsDigit(c) || c == '_'))
        {
            return false;
        }

        bool anyUpper = word.Any(char.IsUpper);
        bool anyLower = word.Any(char.IsLower);
        if (!anyUpper || isOrdinaryWord(word) || Calendar.Contains(word))
        {
            return false;
        }

        if (!anyLower)
        {
            return word.Length <= MaxAcronymLength;
        }

        // Capitals inside: a code name is made of word-like parts ("Paste|Spot|Reader", "Light|GBM",
        // "Voice|Ctrl"); a key or code without digits is not ("x|Qz|Pf|Lm|Kw").
        string[] parts = CaseParts().Split(word);
        return parts.Length <= 5 && parts.Count(part => !WordLike(part)) <= 1;
    }

    /// <summary>An acronym, or letters with a vowel in them. Letters beyond English count as word-like.</summary>
    private static bool WordLike(string part) =>
        part.All(char.IsUpper) || part.Any(c => "aeiouyAEIOUY".Contains(c) || c > '\u007F');

    [GeneratedRegex(@"[\p{L}\p{M}\p{Nd}_'’]+")]
    private static partial Regex Token();

    [GeneratedRegex(@"['’][sS]$")]
    private static partial Regex Possessive();

    /// <summary>Between a lowercase and a capital ("Paste|Spot"), and before the last capital of a
    /// run that starts a word ("GBM|Model").</summary>
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})|(?<=\p{Lu})(?=\p{Lu}\p{Ll})")]
    private static partial Regex CaseParts();
}
