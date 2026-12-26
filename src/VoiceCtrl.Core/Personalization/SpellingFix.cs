using System.Text.RegularExpressions;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Personalization;

/// <summary>What the user did to a pasted Dictation, judged from the box's text afterwards.</summary>
public enum PasteEditKind
{
    /// <summary>The paste can't be found in the box any more: sent, cleared, or too short to tell.</summary>
    NotFound,

    /// <summary>Still there as pasted (punctuation aside).</summary>
    Unchanged,

    /// <summary>One misheard name or term was fixed by hand: <see cref="PasteEdit.Fixed"/> is the word to learn.</summary>
    SpellingFix,

    /// <summary>Anything else the user changed: rewording, more than one change, an ordinary word.</summary>
    OwnEdit,
}

/// <param name="Heard">What the recogniser wrote (one to three words), for a spelling fix.</param>
/// <param name="Fixed">The single word the user typed in its place, for a spelling fix.</param>
public sealed record PasteEdit(PasteEditKind Kind, string? Heard = null, string? Fixed = null);

/// <summary>
/// Learned words (4.1 · 22): tells a spelling fix from the user's own edit. The pasted text is
/// lined up word by word against the box (the paste may sit among other text), and only one
/// change is accepted: one to three words the recogniser wrote, replaced by one word that looks or
/// sounds like them and is not ordinary English ("Adarsh" → "Aadersh", "cuba netties" →
/// "Kubernetes"). Owner: "Only single spelling corrections for stuff like proper nouns should be
/// learnt." Punctuation is ignored, so adding a comma is no edit at all.
/// </summary>
public static partial class SpellingFix
{
    /// <summary>Fewer words than this can't be told apart from other text in the box.</summary>
    internal const int MinPastedWords = 3;

    /// <summary>The recogniser may split one name into this many words ("kuber net ease").</summary>
    private const int MaxHeardWords = 3;

    /// <summary>Lining up costs words × words; past this the box is a long document and the
    /// paste is not looked for.</summary>
    private const long MaxAlignmentCells = 2_000_000;

    public static PasteEdit Find(string pasted, string box, Func<string, bool> isOrdinaryWord)
    {
        string[] dictated = Words(pasted);
        string[] typed = Words(box);
        if (dictated.Length < MinPastedWords || (long)dictated.Length * typed.Length > MaxAlignmentCells)
        {
            return new PasteEdit(PasteEditKind.NotFound);
        }

        List<Step> steps = Align(dictated, typed);
        int kept = steps.Count(s => s.Kind == StepKind.Same);

        // Most of the paste must still be there to call anything a fix. A box with little left is a
        // sent or cleared one; a full box that lost the paste was rewritten.
        if (kept * 3 < dictated.Length * 2)
        {
            return new PasteEdit(typed.Length * 2 < dictated.Length ? PasteEditKind.NotFound : PasteEditKind.OwnEdit);
        }

        List<(List<string> Heard, List<string> Fixed)> changes = Changes(steps);
        if (changes.Count == 0)
        {
            return new PasteEdit(PasteEditKind.Unchanged);
        }

        if (changes.Count > 1 || changes[0].Heard.Count is 0 or > MaxHeardWords || changes[0].Fixed.Count != 1)
        {
            return new PasteEdit(PasteEditKind.OwnEdit);
        }

        string heard = string.Join(' ', changes[0].Heard);
        string fixedWord = changes[0].Fixed[0];

        // "Adarsh's" → "Aadersh's" teaches the name, not its possessive.
        if (fixedWord.EndsWith("'s", StringComparison.OrdinalIgnoreCase) && heard.EndsWith("'s", StringComparison.OrdinalIgnoreCase))
        {
            fixedWord = fixedWord[..^2];
            heard = heard[..^2];
        }

        return IsWordToLearn(fixedWord, isOrdinaryWord) && LooksOrSoundsAlike(heard, fixedWord)
            ? new PasteEdit(PasteEditKind.SpellingFix, heard, fixedWord)
            : new PasteEdit(PasteEditKind.OwnEdit);
    }

    /// <summary>A name or term: has a letter, is not ordinary English, and is not an address.</summary>
    internal static bool IsWordToLearn(string word, Func<string, bool> isOrdinaryWord) =>
        word.Length is >= 2 and <= CustomDictionary.MaxTermLength
        && word.Any(char.IsLetter)
        && !word.Contains('@') && !word.Contains("://", StringComparison.Ordinal)
        && !isOrdinaryWord(word);

    /// <summary>
    /// A fix of what was heard, not a new word: the same sound skeleton, a skeleton one sound off
    /// ("cuba netties" → "Kubernetes", "Skippel" → "Schiphol"), or a spelling at most a third
    /// different ("Jeminy" → "Gemini"). Rewording stays out: "Bob" → "Robert", "Sam" → "Samantha",
    /// "dad" → "David" are all further apart than that.
    /// </summary>
    private static bool LooksOrSoundsAlike(string heard, string fixedWord)
    {
        string joined = heard.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        string target = fixedWord.ToLowerInvariant();
        string heardKey = PhoneticKey.Encode(joined);
        string fixedKey = PhoneticKey.Encode(target);
        if (heardKey == fixedKey)
        {
            return true;
        }

        // Short skeletons one sound apart are too many words to mean anything.
        if (Math.Min(heardKey.Length, fixedKey.Length) >= 3 && SmartCleanupGuard.EditDistance(heardKey, fixedKey) <= 1)
        {
            return true;
        }

        return SmartCleanupGuard.EditDistance(joined, target) <= Math.Max(1, Math.Max(joined.Length, target.Length) / 3);
    }

    /// <summary>The runs of steps between unchanged words: what was there, and what replaced it.</summary>
    private static List<(List<string> Heard, List<string> Fixed)> Changes(List<Step> steps)
    {
        var changes = new List<(List<string> Heard, List<string> Fixed)>();
        (List<string> Heard, List<string> Fixed)? open = null;
        foreach (Step step in steps)
        {
            if (step.Kind == StepKind.Same)
            {
                open = null;
                continue;
            }

            if (open is null)
            {
                open = ([], []);
                changes.Add(open.Value);
            }

            if (step.Dictated is { } heard)
            {
                open.Value.Heard.Add(heard);
            }

            if (step.Typed is { } typed)
            {
                open.Value.Fixed.Add(typed);
            }
        }

        return changes;
    }

    private enum StepKind
    {
        Same,
        Changed,
    }

    private readonly record struct Step(StepKind Kind, string? Dictated, string? Typed);

    /// <summary>
    /// Lines the dictated words up against the box's words, edit-distance style, with the box's
    /// text before and after the paste free: the paste may sit anywhere in a longer document.
    /// </summary>
    private static List<Step> Align(string[] dictated, string[] typed)
    {
        int n = dictated.Length;
        int m = typed.Length;
        var cost = new int[n + 1, m + 1];
        for (int i = 1; i <= n; i++)
        {
            cost[i, 0] = i;
        }

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int diagonal = cost[i - 1, j - 1] + (dictated[i - 1] == typed[j - 1] ? 0 : 1);
                cost[i, j] = Math.Min(diagonal, Math.Min(cost[i - 1, j], cost[i, j - 1]) + 1);
            }
        }

        int end = 0;
        for (int j = 1; j <= m; j++)
        {
            if (cost[n, j] < cost[n, end])
            {
                end = j;
            }
        }

        var steps = new List<Step>();
        int row = n;
        int column = end;
        while (row > 0)
        {
            if (column > 0 && cost[row, column] == cost[row - 1, column - 1] + (dictated[row - 1] == typed[column - 1] ? 0 : 1))
            {
                bool same = dictated[row - 1] == typed[column - 1];
                steps.Add(new Step(same ? StepKind.Same : StepKind.Changed, dictated[row - 1], typed[column - 1]));
                row--;
                column--;
            }
            else if (cost[row, column] == cost[row - 1, column] + 1)
            {
                steps.Add(new Step(StepKind.Changed, dictated[row - 1], null));
                row--;
            }
            else
            {
                steps.Add(new Step(StepKind.Changed, null, typed[column - 1]));
                column--;
            }
        }

        steps.Reverse();
        return steps;
    }

    /// <summary>The words, without the punctuation around them, curly apostrophes made straight,
    /// and list markers ("1.", "2)") dropped: apps add and remove those on paste.</summary>
    internal static string[] Words(string text) =>
        TokenPattern().Matches(text.Replace('’', '\'').Replace('‘', '\''))
            .Select(m => m.Value)
            .Where(token => !ListMarkerPattern().IsMatch(token))
            .Select(token => token.Trim().TrimStart(EdgePunctuation).TrimEnd(EdgePunctuation))
            .Where(word => word.Length > 0)
            .ToArray();

    private static readonly char[] EdgePunctuation =
        [.. Enumerable.Range(0x20, 0x60).Select(c => (char)c).Where(c => !char.IsLetterOrDigit(c)), '•', '“', '”', '–', '—', '…'];

    [GeneratedRegex(@"\S+")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^\d{1,2}[.)]$")]
    private static partial Regex ListMarkerPattern();
}
