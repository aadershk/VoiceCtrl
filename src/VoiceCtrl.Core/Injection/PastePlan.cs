namespace VoiceCtrl.Core.Injection;

/// <summary>What is known about the cursor just before a paste (ticket 18).</summary>
/// <param name="Terminal">A command line has the focus: a terminal app, or a code editor's terminal.</param>
/// <param name="RichText">The app pastes HTML as rich text (Word, Outlook, Gmail, Docs...).</param>
/// <param name="Before">The text before the cursor or selection; "" at the box's start; null unread.</param>
/// <param name="After">The text after it; null unread.</param>
public sealed record PasteSpot(bool Terminal, bool RichText, string? Before, string? After)
{
    /// <summary>Nothing known: the text pastes as it is, in one piece, as before ticket 18.</summary>
    public static PasteSpot Unknown { get; } = new(Terminal: false, RichText: false, Before: null, After: null);
}

/// <summary>
/// How one Dictation goes in (ticket 18): the pieces to paste one after another and, for a list in a
/// rich-text app, the HTML beside the first. A terminal gets pieces (B1) and nothing else, since its
/// line is the program's and its paste has no formatting. Any other box gets the join's one space
/// (B3) and, when the list starts its own line in a rich-text app, real bullets (B2); in the middle
/// of a line the list stays plain, where its first line belongs to the text already there.
/// </summary>
public sealed record PastePlan(IReadOnlyList<string> Pieces, string? Html, bool SpaceBefore, bool SpaceAfter)
{
    private const string ObjectMark = "￼";

    /// <summary>The whole text as it will appear (the pieces together).</summary>
    public string Text => string.Concat(Pieces);

    /// <summary>The text as the app shows it after the paste, which is what a Rewrite selects
    /// (4.1 · 84): without the join's space in front, and a rich-text list without its markers.</summary>
    public string Shown
    {
        get
        {
            string body = SpaceBefore ? Text[1..] : Text;
            return Html is not null ? ListHtml.Shown(body) : body;
        }
    }

    public static PastePlan For(string text, PasteSpot spot)
    {
        // Chromium (WhatsApp, Teams, Gmail...) reads an empty box's end as U+FFFC, an embedded
        // object: taken for a word, it put a space after every Dictation there (4.1 · 84).
        spot = spot with { Before = spot.Before?.Replace(ObjectMark, "", StringComparison.Ordinal), After = spot.After?.Replace(ObjectMark, "", StringComparison.Ordinal) };
        if (spot.Terminal)
        {
            // A piece boundary must never fall inside "\r\n", or the terminal sees two line breaks.
            string lines = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            return new PastePlan(TerminalPieces.Split(lines), Html: null, SpaceBefore: false, SpaceAfter: false);
        }

        string fitted = PasteJoin.Fit(text, spot.Before, spot.After);
        bool startsALine = spot.Before is null || spot.Before.Length == 0 || spot.Before[^1] is '\n' or '\r';
        string? html = spot.RichText && startsALine && ListHtml.Fragment(fitted) is { } fragment
            ? ListHtml.ClipboardFormat(fragment)
            : null;

        return new PastePlan([fitted], html,
            SpaceBefore: fitted.StartsWith(' ') && !text.StartsWith(' '),
            SpaceAfter: fitted.EndsWith(' ') && !text.EndsWith(' '));
    }

    /// <summary>What the plan changed, for the log (never any of the text); null when nothing did.</summary>
    public string? Describe()
    {
        var changes = new List<string>();
        if (Pieces.Count > 1)
        {
            changes.Add($"terminal, {Pieces.Count} pieces");
        }

        if (Html is not null)
        {
            changes.Add("list as rich text");
        }

        if (SpaceBefore)
        {
            changes.Add("space added before");
        }

        if (SpaceAfter)
        {
            changes.Add("space added after");
        }

        return changes.Count == 0 ? null : string.Join(", ", changes);
    }
}

/// <summary>What a paste put where (4.1 · 84): <paramref name="Source"/> as it was handed in,
/// <paramref name="Shown"/> as the app shows it (<see cref="PastePlan.Shown"/>), in the top-level
/// <paramref name="Window"/>, and whether that was a command line.</summary>
internal sealed record PasteLanded(string Source, string Shown, IntPtr Window, bool Terminal);
