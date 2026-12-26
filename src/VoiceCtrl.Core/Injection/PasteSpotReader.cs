using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Reads where a paste is about to land (ticket 18): a terminal or not, an app that pastes HTML as
/// rich text, and the text either side of the cursor through UI Automation. The read crosses into
/// the other app and can stall on a busy one, so it runs off the UI thread under a short deadline;
/// whatever can't be read is left unknown, which pastes the text as it is. Never throws.
/// </summary>
public static class PasteSpotReader
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(250);

    /// <summary>Enough of the line before the cursor to tell an opening quote from a closing one.</summary>
    private const int BeforeLength = 200;

    private const int AfterLength = 2;

    /// <summary>VS Code's, Cursor's and every xterm.js terminal's input box.</summary>
    private const string XtermInput = "xterm-helper-textarea";

    /// <summary>The apps whose paste turns HTML lists into real ones: every email app VoiceCtrl knows,
    /// and these documents. LibreOffice, Obsidian, WordPad and Scrivener keep plain text.</summary>
    private static readonly HashSet<string> RichTextDocuments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Word", "Google Docs", "OneNote", "Notion",
    };

    public static async Task<PasteSpot> ReadAsync()
    {
        try
        {
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            string? process = ForegroundAppDetector.ProcessNameOf(foreground);
            if (AppKinds.IsTerminal(process))
            {
                return new PasteSpot(Terminal: true, RichText: false, Before: null, After: null);
            }

            bool richText = TakesRichText(process, ForegroundAppDetector.TitleOf(foreground));
            try
            {
                (bool xterm, string? before, string? after) = await Task.Run(ReadFocused).WaitAsync(Deadline).ConfigureAwait(true);
                return xterm
                    ? new PasteSpot(Terminal: true, RichText: false, Before: null, After: null)
                    : new PasteSpot(Terminal: false, richText, before, after);
            }
            catch (TimeoutException)
            {
                return new PasteSpot(Terminal: false, richText, Before: null, After: null);
            }
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("PasteSpot", ex);
            return PasteSpot.Unknown;
        }
    }

    internal static bool TakesRichText(string? processName, string? windowTitle) =>
        processName is not null && AppKinds.AppOf(processName, windowTitle) is { } app
        && (app.Kind == AppKind.Email || RichTextDocuments.Contains(app.Name));

    /// <summary>True for a code editor's terminal (no text either side then: its line is the
    /// shell's); otherwise the text before and after the cursor, each null when unreadable.</summary>
    private static (bool Xterm, string? Before, string? After) ReadFocused()
    {
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                return (false, null, null);
            }

            if (focused.Current.ClassName?.Contains(XtermInput, StringComparison.Ordinal) == true)
            {
                return (true, null, null);
            }

            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out object? pattern) || pattern is not TextPattern text)
            {
                return (false, null, null);
            }

            TextPatternRange[] selection = text.GetSelection();
            if (selection.Length == 0)
            {
                return (false, null, null);
            }

            TextPatternRange before = selection[0].Clone();
            before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
            before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -BeforeLength);

            TextPatternRange after = selection[0].Clone();
            after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, selection[0], TextPatternRangeEndpoint.End);
            after.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, AfterLength);

            return (false, before.GetText(BeforeLength + 1), after.GetText(AfterLength + 1));
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
        {
            return (false, null, null);
        }
    }
}
