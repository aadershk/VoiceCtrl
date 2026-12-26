using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Personalization;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Names from screen on Windows (4.1 · 21; CONTEXT: Names from screen). When a Dictation starts,
/// the window in front is read through UI Automation while the user talks: first the focused box,
/// then what the window shows (an email's recipients, the chat's name and messages, a code editor's
/// file names). <see cref="ScreenNames.Pick"/> keeps only the names; the text itself is dropped at
/// once and never logged. Password boxes and private browser windows are never read (owner).
///
/// UI Automation reaches into the other app and can be slow on a big page, so each read runs off
/// the UI thread, only one at a time, and the box's names are handed over before the window walk.
/// </summary>
public sealed class WindowsScreenNames(PersonalizationStore store, Func<bool> isOn, Func<string, bool> isOrdinaryWord) : IScreenNames
{
    /// <summary>A Chromium page or a long chat shows thousands of elements; past these the walk stops.</summary>
    private const int MaxElements = 4000;

    private const int MaxCharacters = 60_000;

    /// <summary>A box or terminal holding more than this is read only where it is shown.</summary>
    private const int MaxBoxCharacters = 8000;

    /// <summary>Window titles of private browser windows: Edge's "[InPrivate]", Firefox's "Private Browsing".</summary>
    private static readonly string[] PrivateTitles = ["InPrivate", "Incognito", "Private Browsing"];

    /// <summary>Chromium browsers mark a private window in the toolbar, with the profile button: Chrome's
    /// says "Incognito" and its title has no marker (checked 2026-12-09); Brave's and Opera's say "Private".
    /// Dia's is a text saying "Incognito" by its main menu, and its title is the page's ("New Tab",
    /// checked 2026-12-10). A page button with one of these names, or a page text saying just
    /// "Incognito", also matches, which only skips that window.</summary>
    private static readonly Condition PrivateMarker = new OrCondition(
        new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new OrCondition(
                new PropertyCondition(AutomationElement.NameProperty, "Incognito", PropertyConditionFlags.IgnoreCase),
                new PropertyCondition(AutomationElement.NameProperty, "InPrivate", PropertyConditionFlags.IgnoreCase),
                new PropertyCondition(AutomationElement.NameProperty, "Private", PropertyConditionFlags.IgnoreCase))),
        new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.NameProperty, "Incognito", PropertyConditionFlags.IgnoreCase)));

    /// <summary>Chromium and WebView2 (browsers, Slack, Teams, VS Code, new Outlook) build a page's
    /// tree only after being asked a few times, so the first walks may see just the frame. The user is
    /// still talking meanwhile; this is the same window Paste where I started gives the box.</summary>
    private static readonly TimeSpan PageWait = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan PageRetry = TimeSpan.FromMilliseconds(250);

    /// <summary>Chromium's window classes ("Chrome_WidgetWin_1", "Chrome_RenderWidgetHostHWND"): on the
    /// window itself, or a child of a WebView2 app's (WhatsApp, new Outlook).</summary>
    private const string ChromiumClass = "Chrome_";

    private int _generation;
    private int _reading;

    public Task ReadAsync()
    {
        int generation = Interlocked.Increment(ref _generation);
        store.UseScreenNames([]);
        if (!isOn())
        {
            return Task.CompletedTask;
        }

        IntPtr window = NativeMethods.GetForegroundWindow();

        // A hung app can hold a read for a long time; a second one into the same app would only queue
        // behind it.
        if (window == IntPtr.Zero || Interlocked.CompareExchange(ref _reading, 1, 0) != 0)
        {
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            try
            {
                Read(window, generation);
            }
            finally
            {
                Volatile.Write(ref _reading, 0);
            }
        });
    }

    /// <summary>A private browser window, by its title or its toolbar. Never read for names or watched for
    /// Learned words. UI Automation: call it off the UI thread.</summary>
    internal static bool IsPrivateWindow(IntPtr window) =>
        ForegroundAppDetector.WindowTitleOf(window) is { } title && PrivateTitles.Any(marker => title.Contains(marker, StringComparison.OrdinalIgnoreCase))
        || ((IsChromium(window) || IsDia(window)) && AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, PrivateMarker) is not null);

    /// <summary>Dia's own pages, such as a new tab, have no Chromium window to tell it by.</summary>
    private static bool IsDia(IntPtr window) =>
        string.Equals(ForegroundAppDetector.ProcessNameOf(window), "Dia", StringComparison.OrdinalIgnoreCase);

    private void Read(IntPtr window, int generation)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            if (IsPrivateWindow(window))
            {
                SimpleFileLogger.LogInfo("Names from screen: skipped a private window");
                return;
            }

            bool chromium = IsChromium(window);
            string? box = null;
            int boxNames = 0;
            int elements;
            int names;
            int walks = 0;
            while (true)
            {
                walks++;
                if (box is null && BoxText() is { } read)
                {
                    box = read;
                    boxNames = Use(box, [], generation);
                }

                var texts = new List<string>();
                elements = AddWindowTexts(window, texts);
                names = Use(box, texts, generation);

                // A Chromium page is an empty shell until its tree is built: look again until the window
                // adds a name of its own.
                if (!chromium || names > boxNames || clock.Elapsed >= PageWait || NativeMethods.GetForegroundWindow() != window
                    || Volatile.Read(ref _generation) != generation)
                {
                    break;
                }

                Thread.Sleep(PageRetry);
            }

            // Counts only: names and text never reach the log.
            SimpleFileLogger.LogInfo($"Names from screen: {names} name(s) from {elements} element(s), {walks} walk(s), {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
        {
            SimpleFileLogger.LogInfo($"Names from screen: the window stopped answering ({ex.GetType().Name}) after {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("NamesFromScreen", ex);
        }
    }

    /// <summary>Hands the names over unless a newer Dictation has started since.</summary>
    private int Use(string? box, IReadOnlyList<string> window, int generation)
    {
        IReadOnlyList<string> names = ScreenNames.Pick(box, window, isOrdinaryWord);
        if (Volatile.Read(ref _generation) == generation)
        {
            store.UseScreenNames(names);
        }

        return names.Count;
    }

    /// <summary>The focused box's text where it is shown, or an edit box's value; null for a
    /// password box or nothing readable.</summary>
    private static string? BoxText()
    {
        AutomationElement? focused = AutomationElement.FocusedElement;
        if (focused is null || focused.Current.IsPassword)
        {
            return null;
        }

        if (focused.TryGetCurrentPattern(TextPattern.Pattern, out object? textPattern) && textPattern is TextPattern text)
        {
            // Visible ranges, not the document: a terminal's whole scrollback or a long Word file is
            // not what the user is looking at.
            TextPatternRange[] shown = text.GetVisibleRanges();
            string visible = string.Concat(shown.Select(range => range.GetText(MaxBoxCharacters)));
            return visible.Length > MaxBoxCharacters ? visible[..MaxBoxCharacters] : visible;
        }

        return focused.Current.ControlType == ControlType.Edit
            && focused.TryGetCurrentPattern(ValuePattern.Pattern, out object? valuePattern) && valuePattern is ValuePattern value
            ? value.Current.Value
            : null;
    }

    /// <summary>
    /// Adds what the window shows, from one cached UI Automation call: element names, and edit boxes'
    /// values (a classic email's To line). A window holding a page (a browser, Slack, Teams, VS Code)
    /// gives names from the page only: its frame's buttons ("Minimise", "Favourites (Ctrl+Shift+O)")
    /// are no one's names, and listed as spellings they could turn "control" into "Ctrl" Online.
    /// Texts nearest the focused box come first: an email's To line sits by its body, while the inbox
    /// list before it can hold more names than are kept. Returns how many elements were looked at.
    /// </summary>
    private static int AddWindowTexts(IntPtr window, List<string> texts)
    {
        var onScreen = new PropertyCondition(AutomationElement.IsOffscreenProperty, false);

        // The window stays a live element to start from; the shown tree under it arrives cached.
        AutomationElement root = AutomationElement.FromHandle(window);
        var shown = new List<(AutomationElement Element, bool InPage)>();
        try
        {
            Collect(root.GetUpdatedCache(Cache(TreeScope.Element | TreeScope.Descendants, onScreen)), inPage: false);
        }
        catch (IndexOutOfRangeException)
        {
            // .NET's UI Automation client can't take some apps' trees whole (the Dia browser): read
            // those flat, frame and page alike.
            shown.Clear();
            using (Cache(TreeScope.Element, Automation.ControlViewCondition).Activate())
            {
                foreach (AutomationElement element in root.FindAll(TreeScope.Descendants, onScreen))
                {
                    if (shown.Count >= MaxElements)
                    {
                        break;
                    }

                    shown.Add((element, false));
                }
            }
        }

        bool hasPage = shown.Any(item => item.InPage);
        int[]? focusId = AutomationElement.FocusedElement?.GetRuntimeId();
        int focus = focusId is null ? -1 : shown.FindIndex(item => item.Element.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) is int[] id && id.AsSpan().SequenceEqual(focusId));

        int characters = texts.Sum(text => text.Length);
        foreach ((AutomationElement element, bool inPage) in focus < 0 ? shown : shown.Select((item, index) => (item, index)).OrderBy(pair => Math.Abs(pair.index - focus)).Select(pair => pair.item))
        {
            if (characters > MaxCharacters)
            {
                break;
            }

            if (element.GetCachedPropertyValue(AutomationElement.IsPasswordProperty) is true)
            {
                continue;
            }

            if (inPage || !hasPage)
            {
                Add(element.GetCachedPropertyValue(AutomationElement.NameProperty));
            }

            // Only an edit box's value is text it shows (a page's Document holds its address), and an
            // address bar's is not a name.
            if (Kind(element) is { } kind && (kind == ControlType.Edit || kind == ControlType.ComboBox)
                && element.GetCachedPropertyValue(ValuePattern.ValueProperty) is string value && !IsAddress(value))
            {
                Add(value);
            }
        }

        return shown.Count;

        void Collect(AutomationElement element, bool inPage)
        {
            if (shown.Count >= MaxElements)
            {
                return;
            }

            inPage |= Kind(element) == ControlType.Document;
            shown.Add((element, inPage));
            foreach (AutomationElement child in element.CachedChildren)
            {
                Collect(child, inPage);
            }
        }

        void Add(object value)
        {
            if (value is string { Length: > 0 } text)
            {
                texts.Add(text);
                characters += text.Length;
            }
        }
    }

    /// <summary>Asks for only what the walk reads; the elements come back cached, not live.</summary>
    private static CacheRequest Cache(TreeScope scope, Condition filter)
    {
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = scope, TreeFilter = filter };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(ValuePattern.ValueProperty);
        cache.Add(AutomationElement.RuntimeIdProperty);
        return cache;
    }

    private static ControlType? Kind(AutomationElement element) =>
        element.GetCachedPropertyValue(AutomationElement.ControlTypeProperty) as ControlType;

    private static bool IsChromium(IntPtr window)
    {
        bool chromium = IsChromiumClass(window);
        if (!chromium)
        {
            EnumChildWindows(window, (child, _) => !(chromium = IsChromiumClass(child)), IntPtr.Zero);
        }

        return chromium;
    }

    private static bool IsChromiumClass(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        return GetClassName(hwnd, name, name.Capacity) > 0 && name.ToString().StartsWith(ChromiumClass, StringComparison.Ordinal);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    /// <summary>A web address or a file path: one run of characters with a slash in it.</summary>
    private static bool IsAddress(string value) => !value.Contains(' ') && (value.Contains('/') || value.Contains('\\'));
}
