using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Rewrite;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// The real clipboard and keyboard for <see cref="ClipboardSelectionAccess"/>. Like
/// <see cref="ClipboardPasteInjector"/>, every await stays on the UI thread (the clipboard and
/// SendInput both need it), and the clipboard is saved and restored the same way.
/// </summary>
internal sealed class WindowsSelectionOs : ISelectionOs
{
    public bool IsTargetElevated() => ElevationChecker.IsForegroundWindowElevated();

    public async Task<bool> WaitForModifiersReleasedAsync(CancellationToken cancellationToken)
    {
        // The last paste's clipboard restore comes first: the rewrite saves the clipboard next, and
        // must save the user's, not the Dictation still sitting there.
        await ClipboardPasteInjector.PendingRestore.ConfigureAwait(true);

        // Ctrl + Shift still down would turn the synthetic Ctrl+C into Ctrl+Shift+C (the browser's
        // inspector, say). Letting go of the Rewrite key is moments away, so this is a short wait.
        return await HeldModifiers.WaitForReleaseAsync(HeldModifiers.DefaultWait, cancellationToken).ConfigureAwait(true);
    }

    public object? SaveClipboard() => ClipboardPasteInjector.TryGetClipboardSnapshot();

    public Task RestoreClipboardAsync(object? saved) => ClipboardPasteInjector.RestoreClipboardWithRetryAsync(saved as IDataObject);

    public string? ReadClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (COMException)
        {
            // Another process has the clipboard open for a moment; the caller polls again.
            return null;
        }
    }

    public uint ClipboardSequence() => PasteNativeMethods.GetClipboardSequenceNumber();

    public void SendCopy() => Send(SendInputHelper.SendCtrlC, "Ctrl+C");

    public void SendSelectLeft(int count) => Send(() => SendInputHelper.SendShiftLeft(count), "Shift+Left");

    public void SendSelectWordLeft(int count) => Send(() => SendInputHelper.SendCtrlShiftLeft(count), "Ctrl+Shift+Left");

    public void SendSelectRight(int count) => Send(() => SendInputHelper.SendShiftRight(count), "Shift+Right");

    public void SendCollapseToRight() => Send(() => SendInputHelper.SendKey(NativeMethods.VK_RIGHT), "Right");

    public void SendBackspace(int count) => Send(() => SendInputHelper.SendBackspace(count), "Backspace");

    public PasteLanded? LastLanding => ClipboardPasteInjector.LastLanding;

    public IntPtr ForegroundWindow() => NativeMethods.GetForegroundWindow();

    public bool IsTerminalInFront() =>
        AppKinds.IsTerminal(ForegroundAppDetector.ProcessNameOf(NativeMethods.GetForegroundWindow()))
        || ReadFocused(focused => focused.Current.ClassName?.Contains(XtermInput, StringComparison.Ordinal) == true);

    public bool TerminalHasSelection() =>
        ReadFocused(focused => TextOf(focused) is { } text && text.GetSelection() is [{ } selection, ..] && selection.GetText(1).Length > 0);

    public string? ReadTerminalBeforeCursor(int length)
    {
        string? before = null;
        ReadFocused(focused =>
        {
            if (TextOf(focused) is not { } text || text.GetSelection() is not [{ } cursor, ..])
            {
                return false;
            }

            TextPatternRange range = cursor.Clone();
            range.MoveEndpointByRange(TextPatternRangeEndpoint.End, cursor, TextPatternRangeEndpoint.Start);
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -length);
            // No cap: a line end is one step back but two characters, and a cap cuts the text's end.
            before = range.GetText(-1);
            return true;
        });
        return before;
    }

    /// <summary>VS Code's, Cursor's and every xterm.js terminal's input box.</summary>
    private const string XtermInput = "xterm-helper-textarea";

    /// <summary>UI Automation can hang on a busy app; past this the answer is "can't tell".</summary>
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromMilliseconds(300);

    private static TextPattern? TextOf(AutomationElement focused) =>
        focused.TryGetCurrentPattern(TextPattern.Pattern, out object? pattern) ? pattern as TextPattern : null;

    /// <summary><paramref name="read"/> on the focused element, off this thread and within the
    /// deadline; false when it fails, times out or nothing has the focus.</summary>
    private static bool ReadFocused(Func<AutomationElement, bool> read)
    {
        try
        {
            Task<bool> reading = Task.Run(() => AutomationElement.FocusedElement is { } focused && read(focused));
            return reading.Wait(ReadDeadline) && reading.Result;
        }
        catch (AggregateException ex) when (ex.InnerException is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    // SendInput is refused when the focused window runs elevated or the desktop is locked; the
    // selection then reads as empty, which the rewrite reports as nothing to rewrite.
    private static void Send(Action send, string what)
    {
        try
        {
            send();
        }
        catch (InvalidOperationException ex)
        {
            SimpleFileLogger.LogError($"Selection {what}", ex);
        }
    }
}

/// <summary>The selection reader for the real Windows clipboard and keyboard.</summary>
public static class WindowsSelection
{
    public static ISelectionAccess Create() => new ClipboardSelectionAccess(new WindowsSelectionOs());
}
