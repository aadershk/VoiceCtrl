using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Paste where I started on Windows (research 02 §8, minus the jump to the window: VoiceCtrl never
/// changes the user's window). At a Dictation's start the focused element is recorded through UI
/// Automation, and later compared by its RuntimeId, which stays the same while the element exists.
///
/// Apps show other programs very different amounts. A classic or WPF box, Word and a browser field
/// are text boxes VoiceCtrl can tell apart. WhatsApp (a WinUI app around a web view) shows only a
/// pane for its whole web content, so there the evidence is "that pane has the focus again". Each
/// check uses the best evidence the start recorded and logs why it decided, with control types and
/// "title same/changed" only: never names, titles or text.
///
/// UI Automation calls cross into the other app and can stall on a busy one, so each runs off the UI
/// thread under a short deadline.
/// </summary>
public sealed partial class WindowsPasteTargets(Func<IntPtr, string?> appName) : IPasteTargets
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(250);

    /// <summary>How long the start keeps looking for a text box. Chromium-based apps (browsers,
    /// Slack, Teams, Discord) build their accessibility tree only once something asks, so the first
    /// reads can land on the page or the frame. The user is still talking meanwhile.</summary>
    private static readonly TimeSpan StartReadWindow = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan StartReadInterval = TimeSpan.FromMilliseconds(150);

    /// <summary>How often a box the user is away from is checked for still existing: each check
    /// reaches into the other app, and a closed box can wait a moment to be noticed.</summary>
    private static readonly TimeSpan AliveCheckInterval = TimeSpan.FromSeconds(2);

    public PasteTarget Capture(bool recordBox)
    {
        IntPtr window = NativeMethods.GetForegroundWindow();
        ForegroundAppDetector.PinStartWindow(window);
        if (!recordBox || window == IntPtr.Zero)
        {
            return new PasteTarget { AppName = SafeAppName(window), Record = null };
        }

        string? process = ForegroundAppDetector.ProcessNameOf(window);
        string? title = ForegroundAppDetector.TitleOf(window);
        bool isChat = process is not null && AppKinds.AppOf(process, title)?.Kind.IsChat() == true;
        var start = new Start(window, isChat, ChatTitle(title));
        start.BoxRead = Task.Run(() => ReadStartBox(start));
        return new PasteTarget { AppName = SafeAppName(window), Record = start };
    }

    public async Task<PasteTargetCheck> CheckAsync(PasteTarget target, bool exactBox = false)
    {
        if (target.Record is not Start start)
        {
            return PasteTargetCheck.Elsewhere;
        }

        Box? box = await BoxOf(start).ConfigureAwait(true);
        try
        {
            (PasteTargetCheck result, string reason) = await Task.Run(() => Check(start, box, exactBox)).WaitAsync(Deadline).ConfigureAwait(true);
            start.Note(result, reason);
            return result;
        }
        catch (TimeoutException)
        {
            start.Note(PasteTargetCheck.Elsewhere, "the app was too slow to answer");
            return PasteTargetCheck.Elsewhere;
        }
    }

    public async Task<bool> TryInsertInBackgroundAsync(PasteTarget target, string text)
    {
        if (target.Record is not Start start || await BoxOf(start).ConfigureAwait(true) is not { IsTextEntry: true, Handle: var edit } || edit == IntPtr.Zero)
        {
            return false;
        }

        bool inserted = await Task.Run(() => ClassicEdit.TryInsert(start.Window, edit, text)).ConfigureAwait(true);
        SimpleFileLogger.LogInfo($"Paste where I started: background insert {(inserted ? "done" : "not possible here")}");
        return inserted;
    }

    private string? SafeAppName(IntPtr window)
    {
        try
        {
            return appName(window);
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("PasteTargetAppName", ex);
            return null;
        }
    }

    /// <summary>The start's evidence: the finished read, or the best one so far while the start is
    /// still looking (a short Dictation can end before it is done).</summary>
    private static async Task<Box?> BoxOf(Start start)
    {
        if (start.BoxRead is null)
        {
            return null;
        }

        try
        {
            return await start.BoxRead.WaitAsync(Deadline).ConfigureAwait(true);
        }
        catch (Exception)
        {
            return start.BestSoFar;
        }
    }

    /// <summary>
    /// Where the cursor is, and why, for the log. In a chat app the chat in the window title must be
    /// the one the Dictation began in (owner, ticket 28); a chat app that never names its chat
    /// (WhatsApp) can't be told apart there. <paramref name="exactBox"/> (a rewrite) also leaves out
    /// "the same kind of box, re-made for another chat".
    /// </summary>
    private static (PasteTargetCheck, string) Check(Start start, Box? box, bool exactBox)
    {
        if (!PasteNativeMethods.IsWindow(start.Window))
        {
            return (PasteTargetCheck.Gone, "start window closed");
        }

        bool mayBeGone = box is { IsTextEntry: true } && !start.IsChat;
        if (NativeMethods.GetForegroundWindow() != start.Window)
        {
            return mayBeGone && start.TimeForAliveCheck() && !IsAlive(box!)
                ? (PasteTargetCheck.Gone, "start box removed")
                : (PasteTargetCheck.Elsewhere, "another window in front");
        }

        if (start.IsChat && ChatTitle(ForegroundAppDetector.TitleOf(start.Window)) != start.ChatTitle)
        {
            return (PasteTargetCheck.Elsewhere, "chat app, another chat open (title changed)");
        }

        Box? focused = ReadFocused();
        string now = focused?.ControlType ?? "unreadable";

        // Nothing could be read at the start (elevated, Java, a frozen app): the start window in
        // front is all that is known, as before the switch existed.
        if (box is null)
        {
            return (PasteTargetCheck.InTheBox, $"start unreadable, start window in front, focus {now}");
        }

        if (focused is not null && focused.RuntimeId.SequenceEqual(box.RuntimeId))
        {
            return (PasteTargetCheck.InTheBox, $"same element ({box.ControlType})");
        }

        if (!box.IsTextEntry)
        {
            // The app showed no text box at the start (WhatsApp shows only panes for its whole web
            // view; a browser page whose fields weren't ready yet). Back in the start window, a text
            // box or another bare container counts; a button, a list item or a link doesn't.
            return focused is { IsTextEntry: true } || focused?.ControlType is "ControlType.Pane" or "ControlType.Document" or "ControlType.Window" or "ControlType.Group" or "ControlType.Custom"
                ? (PasteTargetCheck.InTheBox, $"start had no readable box ({box.ControlType}), now {now}")
                : (PasteTargetCheck.Elsewhere, $"start had no readable box ({box.ControlType}), focus on {now}");
        }

        if (start.IsChat && !exactBox && focused is not null && focused.IsSameKindAs(box))
        {
            return (PasteTargetCheck.InTheBox, $"chat box re-made ({box.ControlType})");
        }

        return mayBeGone && !IsAlive(box)
            ? (PasteTargetCheck.Gone, "start box removed")
            : (PasteTargetCheck.Elsewhere, $"same window, another element: {now} (start box {box.ControlType})");
    }

    /// <summary>
    /// The start's evidence. Reads the focused element until it is a text box or
    /// <see cref="StartReadWindow"/> runs out, keeping the latest read otherwise; stops once the user
    /// leaves the start window, as whatever has the focus then is not the start box.
    /// </summary>
    private static Box? ReadStartBox(Start start)
    {
        var clock = Stopwatch.StartNew();
        int reads = 0;
        while (clock.Elapsed < StartReadWindow && NativeMethods.GetForegroundWindow() == start.Window)
        {
            reads++;
            if (ReadFocused() is { } box)
            {
                start.BestSoFar = box;
                if (box.IsTextEntry)
                {
                    break;
                }
            }

            Thread.Sleep(StartReadInterval);
        }

        Box? best = start.BestSoFar;
        SimpleFileLogger.LogInfo(best is null
            ? $"Paste where I started: start unreadable after {reads} reads, start window only, chat app: {start.IsChat}"
            : $"Paste where I started: start {(best.IsTextEntry ? "text box" : "element, not a text box")} {best.ControlType} ({best.ClassName}), read {reads}, {clock.ElapsedMilliseconds} ms, chat app: {start.IsChat}");
        return best;
    }

    private static Box? ReadFocused()
    {
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                return null;
            }

            AutomationElement.AutomationElementInformation info = focused.Current;
            string type = info.ControlType.ProgrammaticName;
            return new Box(
                focused,
                focused.GetRuntimeId(),
                type,
                info.ClassName,
                info.AutomationId,
                new IntPtr(info.NativeWindowHandle),
                IsTextEntry(focused, type));
        }
        catch (Exception ex) when (IsUiaGone(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// A box the user types into: an Edit that isn't read-only, an editable ComboBox (a search box
    /// with suggestions, like Google's), or a Document that takes typing (Word, a web
    /// contenteditable). A web page's own Document is read-only, its ValuePattern holding the
    /// address, and is not a text box.
    /// </summary>
    private static bool IsTextEntry(AutomationElement element, string type)
    {
        bool? readOnly = element.TryGetCurrentPattern(ValuePattern.Pattern, out object? pattern) && pattern is ValuePattern value
            ? value.Current.IsReadOnly
            : null;
        return type switch
        {
            "ControlType.Edit" => readOnly != true,
            "ControlType.ComboBox" => readOnly == false,
            "ControlType.Document" => readOnly == false || (readOnly is null && element.TryGetCurrentPattern(TextPattern.Pattern, out _)),
            _ => false,
        };
    }

    private static bool IsAlive(Box box)
    {
        try
        {
            // Some frameworks keep answering for a removed box (WPF: offscreen, empty, parent kept),
            // which looks the same as a box in a hidden tab or a minimised window. Those keep
            // waiting until Esc or ✕; only a box the app reports as gone is gone.
            _ = box.Element.Current.ProcessId;
            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        catch (Exception ex) when (IsUiaGone(ex))
        {
            // Can't tell: keep waiting rather than drop the text.
            return true;
        }
    }

    /// <summary>A chat app's title with unread counters taken out ("(3) WhatsApp", "* Slack | …"),
    /// so a new message doesn't read as another chat.</summary>
    internal static string? ChatTitle(string? title) =>
        title is null ? null : UnreadMarks().Replace(title, "").Trim();

    [GeneratedRegex(@"\(\d+\+?\)|\[\d+\+?\]|^[\s*!•]+")]
    private static partial Regex UnreadMarks();

    private static bool IsUiaGone(Exception ex) =>
        ex is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException;

    private sealed record Box(
        AutomationElement Element, int[] RuntimeId, string ControlType, string ClassName, string AutomationId, IntPtr Handle, bool IsTextEntry)
    {
        /// <summary>A chat app's one message box, re-made: the same kind of text box, with the same names.</summary>
        public bool IsSameKindAs(Box other) =>
            IsTextEntry && ControlType == other.ControlType && ClassName == other.ClassName && AutomationId == other.AutomationId;
    }

    private sealed class Start(IntPtr window, bool isChat, string? chatTitle)
    {
        private long _lastAliveCheckTicks;
        private string? _lastNote;
        private volatile Box? _bestSoFar;

        public IntPtr Window { get; } = window;

        /// <summary>The background read of the start's evidence.</summary>
        public Task<Box?>? BoxRead { get; set; }

        /// <summary>The latest evidence while <see cref="BoxRead"/> is still looking.</summary>
        public Box? BestSoFar
        {
            get => _bestSoFar;
            set => _bestSoFar = value;
        }

        public bool IsChat { get; } = isChat;

        /// <summary>The chat app's title at the start, compared only, never logged.</summary>
        public string? ChatTitle { get; } = chatTitle;

        /// <summary>Logs a check's outcome when it differs from the last one, so a waiting paste
        /// doesn't write a line every 300 ms.</summary>
        public void Note(PasteTargetCheck result, string reason)
        {
            string note = $"{result}: {reason}";
            if (note != _lastNote)
            {
                _lastNote = note;
                SimpleFileLogger.LogInfo($"Paste where I started: {note}");
            }
        }

        /// <summary>True at most once per <see cref="AliveCheckInterval"/>.</summary>
        public bool TimeForAliveCheck()
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref _lastAliveCheckTicks);
            if (now - last < AliveCheckInterval.TotalMilliseconds)
            {
                return false;
            }

            Interlocked.Exchange(ref _lastAliveCheckTicks, now);
            return true;
        }
    }

    /// <summary>
    /// The quiet path for old-style plain text boxes (research 02 §2, tested): EM_REPLACESEL puts the
    /// text at the box's own caret without the window coming forward, as one undo step. Only for
    /// the system Edit box and WinForms' copy of it; any other box needs its window in front.
    /// </summary>
    private static class ClassicEdit
    {
        public static bool TryInsert(IntPtr window, IntPtr edit, string text)
        {
            try
            {
                if (!PasteNativeMethods.IsWindow(edit) || !IsPlainEdit(edit)
                    || (NativeMethods.GetWindowLong(edit, PasteNativeMethods.GWL_STYLE) & PasteNativeMethods.ES_READONLY) != 0
                    || ElevationChecker.IsWindowElevated(window))
                {
                    return false;
                }

                (string? before, string? after) = AroundSelection(edit);
                IntPtr sent = PasteNativeMethods.SendMessageTimeout(
                    edit, PasteNativeMethods.EM_REPLACESEL, new IntPtr(1), PasteJoin.Fit(text, before, after),
                    PasteNativeMethods.SMTO_ABORTIFHUNG, 1000, out _);
                return sent != IntPtr.Zero;
            }
            catch (Exception ex)
            {
                SimpleFileLogger.LogError("PasteInBackground", ex);
                return false;
            }
        }

        /// <summary>The box's text before and after its selection, for the join's one space (ticket
        /// 18); nulls when it can't be read, which inserts the text as it is.</summary>
        private static (string? Before, string? After) AroundSelection(IntPtr edit)
        {
            const uint Timeout = 500;
            if (PasteNativeMethods.SendMessageTimeout(edit, PasteNativeMethods.WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero,
                    PasteNativeMethods.SMTO_ABORTIFHUNG, Timeout, out IntPtr length) == IntPtr.Zero
                || PasteNativeMethods.SendMessageTimeout(edit, PasteNativeMethods.EM_GETSEL, IntPtr.Zero, IntPtr.Zero,
                    PasteNativeMethods.SMTO_ABORTIFHUNG, Timeout, out IntPtr selection) == IntPtr.Zero
                || length.ToInt64() > ushort.MaxValue || selection.ToInt64() == -1)
            {
                return (null, null);
            }

            var text = new StringBuilder((int)length + 1);
            if (PasteNativeMethods.SendMessageTimeout(edit, PasteNativeMethods.WM_GETTEXT, new IntPtr(text.Capacity), text,
                    PasteNativeMethods.SMTO_ABORTIFHUNG, Timeout, out _) == IntPtr.Zero)
            {
                return (null, null);
            }

            string whole = text.ToString();
            long packed = selection.ToInt64();
            int start = Math.Min((int)(packed & 0xFFFF), whole.Length);
            int end = Math.Clamp((int)((packed >> 16) & 0xFFFF), start, whole.Length);
            return (whole[..start], whole[end..]);
        }

        private static bool IsPlainEdit(IntPtr hwnd)
        {
            var name = new StringBuilder(256);
            if (GetClassName(hwnd, name, name.Capacity) == 0)
            {
                return false;
            }

            string className = name.ToString();
            return className.Equals("Edit", StringComparison.OrdinalIgnoreCase)
                || (className.StartsWith("WindowsForms", StringComparison.OrdinalIgnoreCase) && className.Contains(".EDIT.", StringComparison.OrdinalIgnoreCase));
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    }
}
