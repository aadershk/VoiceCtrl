using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Injection;

/// <summary>What <see cref="ClipboardSelectionAccess"/> needs from Windows: the clipboard, the
/// keyboard, the real key state and what the last paste put where. A seam so the rules are tested
/// without touching either.</summary>
internal interface ISelectionOs
{
    /// <summary>True when the focused window runs elevated, so synthetic keys can't reach it.</summary>
    bool IsTargetElevated();

    /// <summary>Waits until Ctrl, Shift, Alt and Win are all physically up. False if one stays down.</summary>
    Task<bool> WaitForModifiersReleasedAsync(CancellationToken cancellationToken);

    /// <summary>Everything on the clipboard now, to be put back by <see cref="RestoreClipboardAsync"/>.</summary>
    object? SaveClipboard();

    Task RestoreClipboardAsync(object? saved);

    string? ReadClipboardText();

    /// <summary>Changes on every clipboard write by any process; reading it never opens the clipboard.</summary>
    uint ClipboardSequence();

    void SendCopy();

    /// <summary>Shift + Left, <paramref name="count"/> times: selects that many characters before the caret.</summary>
    void SendSelectLeft(int count);

    /// <summary>Ctrl + Shift + Left, <paramref name="count"/> times: selects that many words before the caret.</summary>
    void SendSelectWordLeft(int count);

    /// <summary>Shift + Right, <paramref name="count"/> times: a selection made leftwards gives back
    /// that many characters at its left end.</summary>
    void SendSelectRight(int count);

    /// <summary>One Right arrow: ends a selection at its right edge, i.e. where the caret began.</summary>
    void SendCollapseToRight();

    void SendBackspace(int count);

    /// <summary>What the last paste put where; null before the first.</summary>
    PasteLanded? LastLanding { get; }

    /// <summary>The top-level window in front.</summary>
    IntPtr ForegroundWindow();

    /// <summary>True when a command line has the focus, where Ctrl+C with nothing selected
    /// interrupts the program instead of copying.</summary>
    bool IsTerminalInFront();

    /// <summary>A command line's own selection (made with the mouse), so Ctrl+C copies it.</summary>
    bool TerminalHasSelection();

    /// <summary>A command line's text before its cursor as the screen shows it; null when unreadable.</summary>
    string? ReadTerminalBeforeCursor(int length);
}

/// <summary>
/// Reads and re-makes the focused app's selection the one way every app allows: Ctrl+C and the
/// arrow keys, with the clipboard put back afterwards. Copying is detected by the clipboard's change
/// count: if Ctrl+C didn't change it, nothing was selected.
/// </summary>
internal sealed partial class ClipboardSelectionAccess(ISelectionOs os, TimeSpan? copyTimeout = null, TimeSpan? pollInterval = null) : ISelectionAccess
{
    /// <summary>A Dictation longer than this many characters can't be walked back.</summary>
    private const int MaxSelectSteps = 4000;

    /// <summary>Longer than this, the walk goes by words first: Chromium apps take about 3 ms per
    /// key, so a one-minute Dictation walked by characters took 4–5 s (4.1 · 84).</summary>
    private const int WordWalkFrom = 60;

    /// <summary>Words left for the character walk, in case an app stops at fewer places than there
    /// are words (a hyphen, a full stop).</summary>
    private const int WordsHeldBack = 3;

    /// <summary>Copy, compare and correct this many times at most.</summary>
    private const int MaxRounds = 5;

    /// <summary>How long one key of the walk may take the app; the copy waits for all of them.</summary>
    private static readonly TimeSpan PerKey = TimeSpan.FromMilliseconds(4);

    private static readonly TimeSpan MaxCopyWait = TimeSpan.FromSeconds(6);

    /// <summary>A Rewrite hold longer than this is a stuck key, not an instruction.</summary>
    private static readonly TimeSpan MaxKeysDownWait = TimeSpan.FromMinutes(2);

    private readonly TimeSpan _copyTimeout = copyTimeout ?? TimeSpan.FromMilliseconds(500);
    private readonly TimeSpan _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(20);

    /// <summary>The last Dictation as found by <see cref="SelectPrecedingAsync"/>: as it shows, and where.</summary>
    private (string Shown, IntPtr Window, PrecedingText Kind)? _found;

    public async Task<string?> CopySelectionAsync(CancellationToken cancellationToken)
    {
        if (os.IsTargetElevated() || !await os.WaitForModifiersReleasedAsync(cancellationToken).ConfigureAwait(true))
        {
            return null;
        }

        // Ctrl+C in a command line with nothing selected stops the program or clears its line.
        if (os.IsTerminalInFront() && !os.TerminalHasSelection())
        {
            return null;
        }

        return await CopyAsync(_copyTimeout, cancellationToken).ConfigureAwait(true);
    }

    public async Task<bool> WaitForKeysUpAsync(CancellationToken cancellationToken)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (!await os.WaitForModifiersReleasedAsync(cancellationToken).ConfigureAwait(true))
        {
            if (waited.Elapsed > MaxKeysDownWait)
            {
                return false;
            }
        }

        return true;
    }

    public async Task<PrecedingText> SelectPrecedingAsync(string text, CancellationToken cancellationToken)
    {
        _found = null;
        IntPtr window = os.ForegroundWindow();
        string shown = text;
        bool terminal;
        if (os.LastLanding is { } landing && landing.Source == text)
        {
            // Only where it was pasted: anywhere else, keys would edit text that isn't the Dictation.
            if (landing.Window != window)
            {
                SimpleFileLogger.LogInfo("Rewrite: the last Dictation was pasted into another window");
                return PrecedingText.NotThere;
            }

            shown = landing.Shown;
            terminal = landing.Terminal;
        }
        else
        {
            terminal = os.IsTerminalInFront();
        }

        int steps = Steps(shown);
        if (steps is 0 or > MaxSelectSteps || os.IsTargetElevated())
        {
            return PrecedingText.NotThere;
        }

        if (terminal)
        {
            return EndsWithShown(os.ReadTerminalBeforeCursor(shown.Length + TerminalSlack), shown) is true
                ? Found(shown, window, PrecedingText.InTerminal)
                : NotThere("the command line doesn't show it before the cursor");
        }

        if (!await os.WaitForModifiersReleasedAsync(cancellationToken).ConfigureAwait(true))
        {
            return PrecedingText.NotThere;
        }

        Stopwatch took = Stopwatch.StartNew();
        (bool selected, int rounds) = await WalkBackAsync(shown, steps, cancellationToken).ConfigureAwait(true);
        if (!selected)
        {
            // The text isn't there (the caret moved, or the app edited it): put the caret back.
            os.SendCollapseToRight();
            return NotThere($"not found before the caret ({rounds} copies)");
        }

        SimpleFileLogger.LogInfo($"Rewrite: selected the last Dictation in {took.ElapsedMilliseconds} ms ({rounds} copies)");
        return Found(shown, window, PrecedingText.Selected);
    }

    public async Task<bool> IsStillSelectedAsync(CancellationToken cancellationToken)
    {
        if (_found is not { Kind: PrecedingText.Selected } found || os.ForegroundWindow() != found.Window
            || !await os.WaitForModifiersReleasedAsync(cancellationToken).ConfigureAwait(true))
        {
            return false;
        }

        return await CopyAsync(_copyTimeout, cancellationToken).ConfigureAwait(true) is { } copied
            && Normalize(copied) == Normalize(found.Shown);
    }

    public async Task<bool> EraseInTerminalAsync(CancellationToken cancellationToken)
    {
        if (_found is not { Kind: PrecedingText.InTerminal } found || os.ForegroundWindow() != found.Window
            || EndsWithShown(os.ReadTerminalBeforeCursor(found.Shown.Length + TerminalSlack), found.Shown) is not true
            || !await os.WaitForModifiersReleasedAsync(cancellationToken).ConfigureAwait(true))
        {
            return false;
        }

        _found = null;
        os.SendBackspace(Steps(found.Shown.Replace("\r\n", "\n", StringComparison.Ordinal)));
        return true;
    }

    public async Task UnselectAsync()
    {
        try
        {
            if (_found is { Kind: PrecedingText.Selected } found && os.ForegroundWindow() == found.Window
                && await os.WaitForModifiersReleasedAsync(CancellationToken.None).ConfigureAwait(true))
            {
                os.SendCollapseToRight();
            }
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("RewriteUnselect", ex);
        }
        finally
        {
            _found = null;
        }
    }

    /// <summary>
    /// Selects <paramref name="shown"/> leftwards from the caret: by words first when it is long, then
    /// by characters, copying after each walk and correcting by the difference (an app may count a
    /// line break or a list marker differently), until the copy is exactly the text.
    /// </summary>
    private async Task<(bool Selected, int Rounds)> WalkBackAsync(string shown, int steps, CancellationToken cancellationToken)
    {
        string expected = Normalize(shown);
        int words = steps > WordWalkFrom ? Words(shown) - WordsHeldBack : 0;
        int keys;
        if (words > 0)
        {
            os.SendSelectWordLeft(words);
            keys = words;
        }
        else
        {
            os.SendSelectLeft(steps);
            keys = steps;
        }

        for (int round = 1; round <= MaxRounds; round++)
        {
            string? copied = await CopyAsync(CopyWait(keys), cancellationToken).ConfigureAwait(true);
            if (copied is null)
            {
                if (round == 1 && words > 0)
                {
                    // The app has no word walk: walk by characters instead.
                    words = 0;
                    os.SendSelectLeft(steps);
                    keys = steps;
                    continue;
                }

                return (false, round);
            }

            string got = Normalize(copied);
            if (got == expected)
            {
                return (true, round);
            }

            if (expected.EndsWith(got, StringComparison.Ordinal) && Uncovered(shown, got) is > 0 and var more)
            {
                os.SendSelectLeft(more);
                keys = more;
            }
            else if (got.EndsWith(expected, StringComparison.Ordinal) && Uncovered(copied, expected) is > 0 and var less)
            {
                os.SendSelectRight(less);
                keys = less;
            }
            else
            {
                return (false, round);
            }
        }

        return (false, MaxRounds);
    }

    /// <summary>Ctrl+C, and what it put on the clipboard; null when nothing was copied.</summary>
    private async Task<string?> CopyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        // Nothing is written before Ctrl+C. Every write makes File Explorer read the clipboard a few ms
        // later, just as a classic box opens it to copy, and that box then copies nothing: 2
        // Rewrites in 20 found no selection (4.1 · 47).
        object? saved = os.SaveClipboard();
        uint beforeCopy = os.ClipboardSequence();
        try
        {
            os.SendCopy();

            // Timed, not counted: a 20 ms delay sleeps about 34 ms on Windows' timer, so 25 counted
            // polls took 0.85 s, not 0.5 s (4.1 · 38).
            Stopwatch waited = Stopwatch.StartNew();
            while (true)
            {
                // Read only once the copy has landed: a read made while the copying app still holds
                // the clipboard retried for about a second (4.1 · 46).
                if (os.ClipboardSequence() != beforeCopy && os.ReadClipboardText() is { Length: > 0 } text)
                {
                    return text;
                }

                if (waited.Elapsed >= timeout)
                {
                    return null;
                }

                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(true);
            }
        }
        finally
        {
            // Unchanged, it still holds the user's own; a copy, or an app emptying it, changed it.
            if (os.ClipboardSequence() != beforeCopy)
            {
                await os.RestoreClipboardAsync(saved).ConfigureAwait(true);
            }
        }
    }

    /// <summary>The app handles the keys before the Ctrl+C sent after them, so the copy waits for all.</summary>
    private TimeSpan CopyWait(int keys)
    {
        TimeSpan wait = _copyTimeout + (PerKey * keys);
        return wait < MaxCopyWait ? wait : MaxCopyWait;
    }

    private PrecedingText Found(string shown, IntPtr window, PrecedingText kind)
    {
        _found = (shown, window, kind);
        return kind;
    }

    private static PrecedingText NotThere(string why)
    {
        SimpleFileLogger.LogInfo($"Rewrite: the last Dictation is {why}");
        return PrecedingText.NotThere;
    }

    /// <summary>One arrow key per character as the user sees it: an emoji or a line break is one.</summary>
    private static int Steps(string text) => new StringInfo(text).LengthInTextElements;

    /// <summary>The words an app's Ctrl + Left stops at least once in: runs holding a letter or digit.</summary>
    private static int Words(string text) =>
        WordPattern().Matches(text).Count(match => match.Value.Any(char.IsLetterOrDigit));

    /// <summary>How many characters of <paramref name="raw"/> lie before its end part that reads as
    /// <paramref name="end"/>: the latest such start, which is where a walk stopped at a word.</summary>
    internal static int Uncovered(string raw, string end)
    {
        for (int start = raw.Length - 1; start >= 0; start--)
        {
            if (Normalize(raw[start..]) == end)
            {
                return Steps(raw[..start]);
            }
        }

        return 0;
    }

    /// <summary>Apps differ in line endings, spaces and how a list's markers copy, never in the words.
    /// An embedded object (U+FFFC) is no text.</summary>
    internal static string Normalize(string text) =>
        WhitespacePattern().Replace(ListMarkerPattern().Replace(text.Replace("￼", "", StringComparison.Ordinal), string.Empty), " ").Trim();

    // ---- Command lines -----------------------------------------------------------------------

    /// <summary>A command line's screen has the prompt, borders and wrapped lines around the text.</summary>
    private const int TerminalSlack = 400;

    /// <summary>True when the screen's text before the cursor ends with <paramref name="shown"/>,
    /// letters and digits alone compared: borders, wrapping and spaces differ, the words don't.
    /// Null when unreadable.</summary>
    internal static bool? EndsWithShown(string? screen, string shown)
    {
        if (screen is null)
        {
            return null;
        }

        string wanted = LettersAndDigits(shown);
        return wanted.Length > 0 && LettersAndDigits(screen).EndsWith(wanted, StringComparison.Ordinal);
    }

    private static string LettersAndDigits(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespacePattern();

    [GeneratedRegex(@"\S+")]
    private static partial Regex WordPattern();

    /// <summary>A list line's marker as the layout writes it or an app copies it ("- ", "• ", "1. ", "1)\t").</summary>
    [GeneratedRegex(@"(?m)^[ \t]*(?:[-*•◦▪·]|\d+[.)])[ \t]+")]
    private static partial Regex ListMarkerPattern();
}
