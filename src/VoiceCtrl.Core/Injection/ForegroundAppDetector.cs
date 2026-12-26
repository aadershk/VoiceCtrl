using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// The app a Dictation is for, as per-app formatting reads it (App kind, Style, the email check).
/// That is the window the Dictation started in (ticket 28): <see cref="PinStartWindow"/> is called at
/// each start, so a user who moves on while the text is processed still gets the start app's
/// formatting. Before any Dictation, or once the start window is closed, it is the foreground window.
/// </summary>
public static class ForegroundAppDetector
{
    /// <summary>Chromium's window for a page's content.</summary>
    private const string PageViewClass = "Chrome_RenderWidgetHostHWND";

    /// <summary>How long a title read waits for a page's title; it takes about 15 ms in Dia.</summary>
    private static readonly TimeSpan PageTitleWait = TimeSpan.FromMilliseconds(100);

    private static IntPtr s_startWindow;
    private static PageTitleRead? s_pageTitle;

    /// <summary>Makes the reads below use <paramref name="window"/> until the next pin.</summary>
    public static void PinStartWindow(IntPtr window) => Interlocked.Exchange(ref s_startWindow, window);

    public static string? GetForegroundProcessName() => ProcessNameOf(DictationWindow());

    /// <summary>The window's title, which names a browser's site ("Inbox - Gmail"). It can hold an
    /// email's subject or a document's name, so it is only ever matched against, never logged.</summary>
    public static string? GetForegroundWindowTitle() => TitleOf(DictationWindow());

    /// <summary>The process name behind <paramref name="window"/> ("slack"), or null.</summary>
    public static string? ProcessNameOf(IntPtr window)
    {
        try
        {
            if (window == IntPtr.Zero)
            {
                return null;
            }

            NativeMethods.GetWindowThreadProcessId(window, out uint processId);
            if (processId == 0)
            {
                return null;
            }

            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The title that names <paramref name="window"/>'s site: the window's own, or for a
    /// browser whose window title can't (Dia), the page's (4.1 · 67).</summary>
    public static string? TitleOf(IntPtr window)
    {
        string? title = WindowTitleOf(window);
        return title is not null && AppKinds.ReadsPageTitle(ProcessNameOf(window)) ? PageTitleOf(window, title) ?? title : title;
    }

    /// <summary>The text in the window's title bar.</summary>
    internal static string? WindowTitleOf(IntPtr window)
    {
        try
        {
            if (window == IntPtr.Zero)
            {
                return null;
            }

            var title = new StringBuilder(512);
            return NativeMethods.GetWindowText(window, title, title.Capacity) > 0 ? title.ToString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IntPtr DictationWindow()
    {
        IntPtr pinned = Interlocked.CompareExchange(ref s_startWindow, IntPtr.Zero, IntPtr.Zero);
        return pinned != IntPtr.Zero && PasteNativeMethods.IsWindow(pinned) ? pinned : NativeMethods.GetForegroundWindow();
    }

    /// <summary>
    /// The page's title, asked of the browser once while its window's title stays the same: a Dictation
    /// reads it at its start, for the prime and at the end. UI Automation crosses into the browser, so
    /// the read runs on the thread pool and is waited for briefly; a slow one is left for the next call.
    /// </summary>
    private static string? PageTitleOf(IntPtr window, string windowTitle)
    {
        PageTitleRead? read = Volatile.Read(ref s_pageTitle);
        if (read is null || read.Window != window || read.WindowTitle != windowTitle || read.Title is { IsCompleted: true, Result: null })
        {
            read = new PageTitleRead(window, windowTitle, Task.Run(() => ReadPageTitle(window)));
            Volatile.Write(ref s_pageTitle, read);
        }

        return read.Title.Wait(PageTitleWait) ? read.Title.Result : null;
    }

    /// <summary>Chromium's page view holds the page as its first child, named with the page's whole
    /// title. UI Automation's FindFirst doesn't reach it there; the raw walker does (checked in Dia).</summary>
    private static string? ReadPageTitle(IntPtr window)
    {
        try
        {
            // shortcut: the first page view shown; with two pages side by side it may be the other one.
            IntPtr view = IntPtr.Zero;
            EnumChildWindows(window, (child, _) =>
            {
                var name = new StringBuilder(64);
                if (IsWindowVisible(child) && GetClassName(child, name, name.Capacity) > 0 && name.ToString() == PageViewClass)
                {
                    view = child;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            AutomationElement? page = view == IntPtr.Zero ? null : TreeWalker.RawViewWalker.GetFirstChild(AutomationElement.FromHandle(view));
            return page is not null && page.Current.ControlType == ControlType.Document && page.Current.Name is { Length: > 0 } title ? title : null;
        }
        catch (Exception)
        {
            // The page went away, or the browser didn't answer: its window's title is used.
            return null;
        }
    }

    private sealed record PageTitleRead(IntPtr Window, string WindowTitle, Task<string?> Title);

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
