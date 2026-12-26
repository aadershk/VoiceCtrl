using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Joins the speech model's text for the pieces of one Dictation (4.1 · 16). Each piece was heard
/// on its own, so the model ends it like a sentence and starts the next with a capital, even where
/// the person only paused mid-sentence ("We need the budget and. The room"). A full stop after a
/// word no sentence ends on is taken back, and so is the capital after a comma or no mark at all;
/// a name and "I" keep theirs. Anything else is joined as heard: people mostly pause where a
/// sentence ends, and the cuts are made at pauses.
/// </summary>
internal static partial class PieceJoiner
{
    /// <summary>Words a spoken sentence does not end on: articles, joining words, "my" and the like.
    /// Kept short on purpose; "to", "that" and "for" can end one ("I'd love to.").</summary>
    private static readonly HashSet<string> NeverLast = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "but", "because", "if", "although", "though", "unless", "whereas", "whether",
        "my", "your", "our", "their", "its", "of", "with", "from", "into", "onto", "than",
    };

    /// <param name="isOrdinaryWord">Whether a word is ordinary English rather than a name, so it may
    /// go on in lower case. Null keeps every capital.</param>
    public static string Join(IEnumerable<string> pieces, Func<string, bool>? isOrdinaryWord)
    {
        string joined = string.Empty;
        foreach (string text in pieces)
        {
            string piece = text.Trim();
            if (piece.Length == 0)
            {
                continue;
            }

            joined = joined.Length == 0 ? piece : Glue(joined, piece, isOrdinaryWord);
        }

        return joined;
    }

    /// <summary>False when the next piece, glued on, would take back <paramref name="text"/>'s final
    /// full stop: one after a word no sentence ends on. Every other ending is kept as heard.</summary>
    public static bool KeepsEnd(string text) => !EndsWithStrayFullStop(text);

    private static bool EndsWithStrayFullStop(string text) =>
        text.EndsWith('.') && !text.EndsWith("..", StringComparison.Ordinal) &&
        LastWord().Match(text) is { Success: true } word && NeverLast.Contains(word.Value);

    private static string Glue(string before, string after, Func<string, bool>? isOrdinaryWord)
    {
        char last = before[^1];
        if (EndsWithStrayFullStop(before))
        {
            return before[..^1] + " " + Continuing(after, isOrdinaryWord);
        }

        return char.IsLetterOrDigit(last) || last == ','
            ? before + " " + Continuing(after, isOrdinaryWord)
            : before + " " + after;
    }

    /// <summary>The piece's first word in lower case when it is an ordinary word; "I" and names keep
    /// their capitals, as when a chat's lines are joined (PasteLayout).</summary>
    private static string Continuing(string next, Func<string, bool>? isOrdinaryWord)
    {
        string word = FirstWord().Match(next).Value;
        bool keep = isOrdinaryWord is null || word.Length == 0 || word == "I" || word.StartsWith("I'", StringComparison.Ordinal) ||
                    word.Skip(1).Any(char.IsUpper) || !isOrdinaryWord(word.ToLowerInvariant());
        return keep ? next : char.ToLowerInvariant(next[0]) + next[1..];
    }

    [GeneratedRegex(@"^[\p{L}']+")]
    private static partial Regex FirstWord();

    [GeneratedRegex(@"[\p{L}']+(?=\.$)")]
    private static partial Regex LastWord();
}
