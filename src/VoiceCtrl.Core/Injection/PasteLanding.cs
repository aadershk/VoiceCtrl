using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Did the paste land (gap B4)? After Ctrl+V the focused box is read back through UI Automation:
/// the text just before the caret, or the box's whole value for a single-line box, must end in the
/// pasted text. Apps reshape a paste (a chat turns "- " into a bullet, Word curls quotes and numbers a
/// list itself, leaving "1." out of its text), so only the last letters are compared. A box that can't be read says nothing, and the paste
/// counts as landed, as it always did.
/// </summary>
public static class PasteLanding
{
    /// <summary>How many of the paste's last letters must show up.</summary>
    internal const int TailLength = 16;

    /// <summary>Fewer letters than this (a lone "/" or "ok") can't be told apart from
    /// what was already there, so they are not checked.</summary>
    internal const int MinimumTail = 3;

    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromMilliseconds(250);

    /// <summary>The letters the box must show, lowercased; null when the paste has too
    /// few to check.</summary>
    internal static string? TailOf(string pasted)
    {
        string letters = Letters(pasted);
        if (letters.Length < MinimumTail)
        {
            return null;
        }

        return letters.Length <= TailLength ? letters : letters[^TailLength..];
    }

    /// <summary>True when <paramref name="readBack"/> (the text before the caret, or the box's
    /// value) shows the paste.</summary>
    internal static bool Shows(string tail, string readBack) => Letters(readBack).Contains(tail, StringComparison.Ordinal);

    private static string Letters(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (char.IsLetter(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Reads the focused box until it shows <paramref name="pasted"/> or the window runs out. True:
    /// landed. False: the box was readable the whole time and never showed it. Null: can't tell (no
    /// readable box, a terminal, too short to check). Never throws.
    /// </summary>
    public static async Task<bool?> CheckAsync(string pasted)
    {
        // A terminal folds long pastes ("[Pasted text #1]") and its caret is the program's, not the
        // paste's: its read-back proves nothing either way.
        if (TailOf(pasted) is not { } tail || AppKinds.IsTerminal(ForegroundAppDetector.ProcessNameOf(NativeMethods.GetForegroundWindow())))
        {
            return null;
        }

        bool sawReadable = false;
        for (TimeSpan waited = TimeSpan.Zero; waited <= Window; waited += Poll)
        {
            string? readBack = await ReadAsync(pasted.Length + TailLength).ConfigureAwait(true);
            if (readBack is not null)
            {
                if (Shows(tail, readBack))
                {
                    return true;
                }

                sawReadable = true;
            }

            await Task.Delay(Poll).ConfigureAwait(true);
        }

        return sawReadable ? false : null;
    }

    private static async Task<string?> ReadAsync(int charactersBeforeCaret)
    {
        try
        {
            return await Task.Run(() => Read(charactersBeforeCaret)).WaitAsync(ReadDeadline).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("PasteLanding", ex);
            return null;
        }
    }

    private static string? Read(int charactersBeforeCaret)
    {
        try
        {
            // A password box shows dots, never the text: whether it landed can't be told.
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null || focused.Current.IsPassword)
            {
                return null;
            }

            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? textPattern) && textPattern is TextPattern text)
            {
                TextPatternRange[] selection = text.GetSelection();
                if (selection.Length == 0)
                {
                    return null;
                }

                TextPatternRange beforeCaret = selection[0].Clone();
                beforeCaret.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
                beforeCaret.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -charactersBeforeCaret);
                // No cap: a line end is one step back but can be two characters, and a cap cuts the
                // text's end, so a list never looked landed (4.1 · 84).
                return beforeCaret.GetText(-1);
            }

            // Only a text box's value is its text: a browser page's Document has a ValuePattern too,
            // holding the address.
            if (focused.Current.ControlType == ControlType.Edit
                && focused.TryGetCurrentPattern(ValuePattern.Pattern, out object? valuePattern) && valuePattern is ValuePattern value)
            {
                return value.Current.Value;
            }

            return null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
