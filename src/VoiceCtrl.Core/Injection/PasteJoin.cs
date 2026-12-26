namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Gap B3 (ticket 18): a Dictation meets the text around the cursor with exactly one space. After a
/// word or a full stop it gets a space in front ("today. Next", not "today.Next"); after a space, a
/// line break or an empty box it gets none (no double spaces); before a word it gets one after, and
/// before the box's own full stop its own goes ("home and slept.", not "slept.."). Only spaces and a
/// closing mark change: the words and their capitals are the Dictation's.
/// </summary>
internal static class PasteJoin
{
    /// <summary>Marks that open what follows, so no space goes after them.</summary>
    private const string Openers = "([{<“‘«/\\@#$€£¿¡";

    /// <summary>Marks that attach to the word before them, so no space goes in front of them.</summary>
    private const string Closers = ".,;:!?)]}%”’»…";

    /// <param name="before">The text before the cursor (or the selection) on its line or further
    /// back; "" at the start of the box; null when the box can't be read, which leaves the front.</param>
    /// <param name="after">The text after it; null when unknown, which leaves the end.</param>
    public static string Fit(string text, string? before, string? after)
    {
        if (text.Length == 0)
        {
            return text;
        }

        string fitted = text;
        if (before is not null)
        {
            string body = fitted.TrimStart(' ', ' ');
            fitted = NeedsSpaceBefore(before, body) ? " " + body : body;
        }

        if (after is not null)
        {
            string body = fitted.TrimEnd(' ', ' ');
            if (after.Length > 0 && ".!?,;:".Contains(after[0]) && EndsWithOneClosingMark(body))
            {
                body = body[..^1];
            }

            fitted = NeedsSpaceAfter(body, after) ? body + " " : body;
        }

        return fitted;
    }

    private static bool NeedsSpaceBefore(string before, string body)
    {
        if (before.Length == 0 || body.Length == 0 || char.IsWhiteSpace(before[^1]) || char.IsWhiteSpace(body[0]))
        {
            return false;
        }

        char last = before[^1];
        return !Openers.Contains(last) && !Closers.Contains(body[0]) && !(IsStraightQuote(last) && OpensAQuote(before));
    }

    private static bool NeedsSpaceAfter(string body, string after) =>
        after.Length > 0 && body.Length > 0 && !char.IsWhiteSpace(after[0]) && !char.IsWhiteSpace(body[^1])
        && !Closers.Contains(after[0]) && !Openers.Contains(body[^1]);

    /// <summary>One full stop, question or exclamation mark at the end; "..." or "?!" stay.</summary>
    private static bool EndsWithOneClosingMark(string body) =>
        body.Length >= 2 && ".!?".Contains(body[^1]) && !".!?".Contains(body[^2]);

    private static bool IsStraightQuote(char c) => c is '"' or '\'';

    /// <summary>A straight quote opens when its line holds an odd number of them ("say \"" opens,
    /// "said \"yes\"" closes). An apostrophe inside a word ("it's") is not a quote.</summary>
    private static bool OpensAQuote(string before)
    {
        char quote = before[^1];
        string line = before[(before.LastIndexOf('\n') + 1)..];
        int count = 0;
        for (int i = 0; i < line.Length; i++)
        {
            bool inWord = quote == '\'' && i > 0 && i + 1 < line.Length && char.IsLetter(line[i - 1]) && char.IsLetter(line[i + 1]);
            if (line[i] == quote && !inWord)
            {
                count++;
            }
        }

        return count % 2 == 1;
    }
}
