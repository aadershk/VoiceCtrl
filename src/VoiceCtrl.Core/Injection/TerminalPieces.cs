namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Gap B1 (ticket 18): command-line AI tools fold a long paste into a placeholder. Claude Code shows
/// "[Pasted text #1]" for a paste over 800 characters or with more than 2 line breaks, and Codex
/// "[Pasted Content]" for one over 1,000 characters. So a terminal gets a long Dictation as several
/// pastes, each under both limits (Wispr Flow's numbers, checked against Claude Code 2.1.325). Each
/// piece is a paste of its own, so the tool sees short pastes and shows the words. Codex on Windows
/// needs a key between pieces to keep them apart, and then must not see a piece start with a line
/// break (4.1 · 52, see <see cref="ClipboardPasteInjector"/>).
/// </summary>
internal static class TerminalPieces
{
    public const int MaxCharacters = 600;
    public const int MaxLineBreaks = 2;

    /// <summary>The pieces, in order; put together they are <paramref name="text"/> exactly. A piece
    /// ends after a space, and only a line with no space to cut at is cut inside a word. No piece
    /// starts or ends with a line break.</summary>
    public static IReadOnlyList<string> Split(string text)
    {
        var pieces = new List<string>();
        int start = 0;
        while (start < text.Length)
        {
            int end = FurthestEnd(text, start);
            if (end < text.Length)
            {
                end = BestCut(text, start, end);
            }

            pieces.Add(text[start..end]);
            start = end;
        }

        return pieces;
    }

    /// <summary>Where a piece from <paramref name="start"/> must end at the latest: the character
    /// limit, or the line break that would be one too many.</summary>
    private static int FurthestEnd(string text, int start)
    {
        int limit = Math.Min(text.Length, start + MaxCharacters);
        int breaks = 0;
        for (int i = start; i < limit; i++)
        {
            if (text[i] == '\n' && ++breaks > MaxLineBreaks)
            {
                return i;
            }
        }

        return limit;
    }

    /// <summary>The last place up to <paramref name="end"/> to cut: after a space, else inside a word,
    /// and never right before or after a line break. Codex reads a line break that starts a piece
    /// as Enter and sends the message half-written (4.1 · 52), and Wispr Flow keeps them off a
    /// piece's end for Claude Code.</summary>
    private static int BestCut(string text, int start, int end)
    {
        int insideAWord = -1;
        for (int cut = end; cut > start; cut--)
        {
            if (text[cut - 1] == '\n' || text[cut] == '\n')
            {
                continue;
            }

            if (text[cut - 1] == ' ')
            {
                return cut;
            }

            if (insideAWord < 0)
            {
                insideAWord = cut;
            }
        }

        // shortcut: only one-character lines or 3+ line breaks in a row leave no such cut; the next
        // piece then starts with its line break, as before 4.1 · 52. Upgrade if Dictations ever have them.
        return insideAWord > 0 ? insideAWord : end;
    }
}
