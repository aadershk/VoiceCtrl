using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Deliberately all-await, never ConfigureAwait(false): the WPF SynchronizationContext is what
/// brings execution back to the STA UI thread after each await, which System.Windows.Clipboard
/// and SendInput both require. Must be called from the UI thread.
/// </summary>
public sealed class ClipboardPasteInjector : ITextInjector
{
    private const int MaxClipboardAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(75);
    private static readonly TimeSpan PostPasteSettleDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// How long after Ctrl+V the user's clipboard is put back. A busy app can read the clipboard
    /// well after 100 ms, and then pasted the old clipboard instead of the Dictation (research 02).
    /// The restore runs in the background, so the pill doesn't wait for it.
    /// </summary>
    private static readonly TimeSpan RestoreDelay = TimeSpan.FromMilliseconds(750);

    /// <summary>Between two pieces of a terminal paste (ticket 18). Windows Terminal reads the
    /// clipboard a moment after Ctrl+V: pieces 40 ms apart all arrived in Claude Code, 0 ms apart
    /// they were lost (measured 2026-11-26); 150 ms leaves room for a slower PC.</summary>
    private static readonly TimeSpan PieceGap = TimeSpan.FromMilliseconds(150);

    /// <summary>After each write, File Explorer (with a window open) reads the clipboard in two
    /// bursts, the last about 50 ms later; a classic box's Ctrl+C or Ctrl+V meanwhile does nothing
    /// (4.1 · 47).</summary>
    private static readonly TimeSpan WatchersReading = TimeSpan.FromMilliseconds(100);

    private static Task s_pendingRestore = Task.CompletedTask;

    /// <summary>The clipboard restore still to come after the last paste, and the moment the
    /// clipboard's watchers take to read it. Anything that saves the clipboard (the next paste, a
    /// rewrite's copy) waits for it, or it would save the Dictation as if it were the user's
    /// clipboard.</summary>
    internal static Task PendingRestore => s_pendingRestore;

    /// <summary>What the last paste put where, so a Rewrite can select exactly that (4.1 · 84).</summary>
    internal static PasteLanded? LastLanding { get; private set; }

    public async Task<InjectionResult> InjectAsync(string text)
    {
        try
        {
            await s_pendingRestore.ConfigureAwait(true);

            if (ElevationChecker.IsForegroundWindowElevated())
            {
                await SetClipboardTextWithRetryAsync(text).ConfigureAwait(true);
                return InjectionResult.ClipboardOnlyElevatedTarget;
            }

            if (await FocusInspector.InspectAsync().ConfigureAwait(true) == FocusKind.NotTextInput)
            {
                await SetClipboardTextWithRetryAsync(text).ConfigureAwait(true);
                return InjectionResult.ClipboardOnlyNoTextBox;
            }

            // A held Shift, Alt or Win would turn Ctrl+V into another shortcut. Still held after the
            // wait: the text goes on the clipboard and the pill says to paste again.
            if (!await HeldModifiers.WaitForReleaseAsync(HeldModifiers.DefaultWait).ConfigureAwait(true))
            {
                await SetClipboardTextWithRetryAsync(text).ConfigureAwait(true);
                return InjectionResult.Failed;
            }

            // Ticket 18: pieces for a terminal, one space where the text joins, a list as rich text.
            PasteSpot spot = await PasteSpotReader.ReadAsync().ConfigureAwait(true);
            PastePlan plan = PastePlan.For(text, spot);
            IntPtr window = NativeMethods.GetForegroundWindow();
            if (plan.Describe() is { } changes)
            {
                SimpleFileLogger.LogInfo($"Paste: {changes}");
            }

            IDataObject? saved = TryGetClipboardSnapshot();
            uint ours = 0;
            for (int piece = 0; piece < plan.Pieces.Count; piece++)
            {
                if (piece > 0)
                {
                    // The terminal must have read the last piece before the clipboard changes.
                    await Task.Delay(PieceGap).ConfigureAwait(true);
                    EndPiece();
                }

                await SetClipboardTextWithRetryAsync(plan.Pieces[piece], piece == 0 ? plan.Html : null).ConfigureAwait(true);
                ours = PasteNativeMethods.GetClipboardSequenceNumber();
                SendInputHelper.SendCtrlV();
            }

            IntPtr classicBox = ClassicBox.Focused();

            // Give the target app a moment to read the clipboard; Press Enter follows this.
            await Task.Delay(PostPasteSettleDelay).ConfigureAwait(true);

            // The text never showed up: it stays on the clipboard, and no Enter follows. A terminal's
            // line is the program's, so its read-back proves nothing. Nor does a rich-text list's:
            // Google Docs then reports its caret in the side panel (4.1 · 84).
            if (!spot.Terminal && plan.Html is null && await PasteLanding.CheckAsync(plan.Text).ConfigureAwait(true) == false
                && !await PastedOnSecondTryAsync(plan.Text, classicBox, ours).ConfigureAwait(true))
            {
                return InjectionResult.NotLanded;
            }

            s_pendingRestore = RestoreLaterAsync(saved, ours);
            LastLanding = new PasteLanded(text, plan.Shown, window, spot.Terminal);
            return InjectionResult.Injected;
        }
        catch (COMException ex)
        {
            // Every retry against the clipboard has already been exhausted by this point. The user
            // has spoken words they cannot get back by repeating the gesture, so this returns a
            // result the caller can act on rather than throwing into the generic handler.
            SimpleFileLogger.LogError("Injection", ex);
            return InjectionResult.Failed;
        }
    }

    /// <summary>
    /// Codex on Windows gets a paste as fast keystrokes and may join the next paste into it: pieces
    /// 150 ms to 1 s apart showed as "[Pasted Content 1100 chars]" (4.1 · 52). A key that types
    /// nothing always ends its paste, whatever the timing. Left then Right ends the piece and leaves
    /// the cursor where it was, in Codex and in any other command line. Not while the user holds
    /// Shift, Ctrl, Alt or Win, which would make them a selection or a jump; Codex may then join, as before.
    /// </summary>
    private static void EndPiece()
    {
        if (!HeldModifiers.AnyHeld())
        {
            SendInputHelper.SendKey(NativeMethods.VK_LEFT);
            SendInputHelper.SendKey(NativeMethods.VK_RIGHT);
        }
    }

    // InjectAsync has already waited PostPasteSettleDelay after Ctrl+V, so the target has read
    // the clipboard and the text is in place before Enter arrives.
    public void PressEnter() => SendInputHelper.SendKey(NativeMethods.VK_RETURN);

    /// <summary>
    /// A classic box missed Ctrl+V because File Explorer was reading our write that moment: about
    /// 1 paste in 10 with an Explorer window open (4.1 · 47). Ctrl+V again lands, since nothing new
    /// was written and nobody reads the clipboard now. Only in a classic box, the same one, with our
    /// text still on the clipboard: its window thread answered the landing check meanwhile, so the
    /// first Ctrl+V can't still be on its way and paste twice, which a browser's box can't promise.
    /// </summary>
    private static async Task<bool> PastedOnSecondTryAsync(string text, IntPtr classicBox, uint ours)
    {
        if (classicBox == IntPtr.Zero || ClassicBox.Focused() != classicBox
            || PasteNativeMethods.GetClipboardSequenceNumber() != ours || HeldModifiers.AnyHeld())
        {
            return false;
        }

        SendInputHelper.SendCtrlV();
        await Task.Delay(PostPasteSettleDelay).ConfigureAwait(true);
        bool landed = await PasteLanding.CheckAsync(text).ConfigureAwait(true) != false;
        SimpleFileLogger.LogInfo($"Paste: the box missed Ctrl+V; a second Ctrl+V {(landed ? "landed" : "missed too")}");
        return landed;
    }

    /// <summary>Puts the user's clipboard back once the target has surely read the paste, unless
    /// the user copied something meanwhile: that newer copy is theirs and stays.</summary>
    private static async Task RestoreLaterAsync(IDataObject? saved, uint sequenceAfterOurs)
    {
        try
        {
            await Task.Delay(RestoreDelay).ConfigureAwait(true);
            if (PasteNativeMethods.GetClipboardSequenceNumber() == sequenceAfterOurs)
            {
                await RestoreClipboardWithRetryAsync(saved).ConfigureAwait(true);
                await Task.Delay(WatchersReading).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            // A failed restore is low-severity and must never surface as an in-bar error.
            SimpleFileLogger.LogError("ClipboardRestore", ex);
        }
    }

    internal static IDataObject? TryGetClipboardSnapshot()
    {
        try
        {
            // Clipboard.GetDataObject() returns a lazy proxy backed by the live OLE clipboard, not
            // a copy, and its GetData() calls reach through to the *current* clipboard owner. Since we
            // immediately overwrite the clipboard with the paste text, that proxy would be reading
            // through to already-stale content by the time we restore, producing CLIPBRD_E_BAD_DATA
            // (measured directly: SetDataObject(saved, copy: true) at restore time did not throw,
            // but a subsequent GetText() on the "restored" clipboard did). Eagerly materializing
            // every format into a plain in-process DataObject now, while the real owner is still
            // alive, makes the later restore self-contained.
            IDataObject live = Clipboard.GetDataObject();
            var snapshot = new DataObject();
            foreach (string format in live.GetFormats())
            {
                try
                {
                    object? data = live.GetData(format);
                    if (data is not null)
                    {
                        snapshot.SetData(format, data, autoConvert: false);
                    }
                }
                catch (COMException)
                {
                    // One format failed to materialize (e.g. a delayed-rendered bitmap variant).
                    // skip just that format rather than losing the whole snapshot.
                }
            }

            return snapshot;
        }
        catch (COMException)
        {
            // Another process has the clipboard open right now, so nothing to restore later, but
            // that's strictly better than blocking the dictation flow on it.
            return null;
        }
    }

    internal static Task SetClipboardTextWithRetryAsync(string text, string? html = null) =>
        RunWithRetryAsync(() => Clipboard.SetDataObject(PrivateText(text, html), copy: true));

    /// <summary>
    /// The Dictation as clipboard text that Windows is asked to keep out of clipboard history
    /// (Win+V), cloud clipboard sync and clipboard-monitoring tools. What someone says aloud into
    /// an email is not meant to outlive the paste (VED-49 security review). The three formats are
    /// the documented opt-outs, each a DWORD. <paramref name="html"/> ("HTML Format", ticket 18) sits
    /// beside the plain text for apps that paste rich text.
    /// </summary>
    internal static DataObject PrivateText(string text, string? html = null)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        if (html is not null)
        {
            data.SetData(DataFormats.Html, html);
        }

        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(BitConverter.GetBytes(1)));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        return data;
    }

    internal static async Task RestoreClipboardWithRetryAsync(IDataObject? saved)
    {
        if (saved is null)
        {
            return;
        }

        try
        {
            await RunWithRetryAsync(() => Clipboard.SetDataObject(saved, copy: true)).ConfigureAwait(true);
        }
        catch (COMException)
        {
            // Paste already succeeded, and a failed restore is low-severity and must never surface
            // as an in-bar error.
        }
    }

    private static async Task RunWithRetryAsync(Action action)
    {
        for (int attempt = 1; attempt <= MaxClipboardAttempts; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (COMException) when (attempt < MaxClipboardAttempts)
            {
                await Task.Delay(RetryDelay).ConfigureAwait(true);
            }
        }
    }
}
