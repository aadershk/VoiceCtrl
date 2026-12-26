using System.Windows.Forms;
using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Rewrite;
using VoiceCtrl.Interop;

namespace VoiceCtrl.Input;

/// <summary>
/// The Saved rewrites' keys (4.1 · 19), each registered with Windows' <c>RegisterHotKey</c> on one
/// message-only window, as the Paste Again key is: a true global shortcut, and Windows says when
/// another app already owns one, which its Settings row shows. UI thread only.
/// <para>
/// A press acts only once the chord's modifiers are up: Win+Alt still held while the selection is
/// copied would turn the copy's Ctrl+C into Win+Alt+Ctrl+C.
/// </para>
/// </summary>
internal sealed class SavedRewriteHotkeys : NativeWindow, IDisposable
{
    /// <summary>Ids 1 to <see cref="SavedRewrite.MaxCount"/> are the rewrites by place; this one only
    /// ever tries a chord for the key capture's "taken by another app" hint.</summary>
    private const int ProbeId = 100;

    /// <summary>How long to wait for the chord's keys to come up before rewriting anyway.</summary>
    private const int ReleaseWaitMs = 1500;

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly int[] ModifierVks =
    [
        NativeMethods.VK_LCONTROL, NativeMethods.VK_RCONTROL, NativeMethods.VK_LSHIFT, NativeMethods.VK_RSHIFT,
        NativeMethods.VK_LMENU, NativeMethods.VK_RMENU, NativeMethods.VK_LWIN, NativeMethods.VK_RWIN,
    ];

    private readonly System.Windows.Forms.Timer _releaseWait = new() { Interval = 15 };
    private readonly Action<SavedRewrite> _pressed;
    private readonly HashSet<int> _taken = [];
    private IReadOnlyList<SavedRewrite> _rewrites = [];

    /// <summary>The chord registered under each id; only the ids Windows accepted.</summary>
    private readonly Dictionary<int, PasteAgainKey> _registered = [];
    private SavedRewrite? _waiting;
    private long _pressedAt;

    /// <param name="pressed">Called on the UI thread with the rewrite whose key was pressed, once
    /// the chord's keys are up.</param>
    public SavedRewriteHotkeys(IReadOnlyList<SavedRewrite> rewrites, Action<SavedRewrite> pressed)
    {
        _pressed = pressed;
        CreateHandle(new CreateParams { Parent = HwndMessage });
        _releaseWait.Tick += OnReleaseWaitTick;
        Apply(rewrites);
    }

    /// <summary>The places of the rewrites whose key Windows refused: another app owns it.</summary>
    public IReadOnlyCollection<int> Taken => _taken;

    /// <summary>Registers each rewrite's key, the saved ones. Called at start and whenever the
    /// dictation settings change; keys that did not change stay registered as they were.</summary>
    public void Apply(IReadOnlyList<SavedRewrite> rewrites)
    {
        _rewrites = rewrites;
        var wanted = new Dictionary<int, PasteAgainKey>();
        for (int i = 0; i < rewrites.Count && i < SavedRewrite.MaxCount; i++)
        {
            if (rewrites[i].Key is { } key)
            {
                wanted[IdFor(i)] = key;
            }
        }

        // Unchanged and all registered: nothing to do. A refused key is tried again on any change,
        // in case the app that owned it has let it go.
        bool unchanged = _taken.Count == 0 && wanted.Count == _registered.Count
            && wanted.All(pair => _registered.TryGetValue(pair.Key, out PasteAgainKey? held) && held.SameChord(pair.Value));
        if (unchanged)
        {
            return;
        }

        foreach (int id in _registered.Keys)
        {
            Win32.UnregisterHotKey(Handle, id);
        }

        _registered.Clear();
        _taken.Clear();
        foreach ((int id, PasteAgainKey key) in wanted)
        {
            if (Win32.RegisterHotKey(Handle, id, key.ModifierFlags | Win32.MOD_NOREPEAT, (uint)key.KeyVk))
            {
                _registered[id] = key;
            }
            else
            {
                _taken.Add(id - 1);
                SimpleFileLogger.LogInfo($"Saved rewrite: {string.Join("+", key.Chips)} is taken by another app");
            }
        }
    }

    /// <summary>For the key capture: whether Windows would let VoiceCtrl have <paramref name="key"/>.
    /// The rewrite at <paramref name="editing"/> already holding it counts as free.</summary>
    public bool IsFree(PasteAgainKey key, int? editing)
    {
        if (editing is { } index && _registered.TryGetValue(IdFor(index), out PasteAgainKey? held) && held.SameChord(key))
        {
            return true;
        }

        if (!Win32.RegisterHotKey(Handle, ProbeId, key.ModifierFlags | Win32.MOD_NOREPEAT, (uint)key.KeyVk))
        {
            return false;
        }

        Win32.UnregisterHotKey(Handle, ProbeId);
        return true;
    }

    private static int IdFor(int index) => index + 1;

    protected override void WndProc(ref Message m)
    {
        int index = (int)m.WParam - 1;
        if (m.Msg == Win32.WM_HOTKEY && _registered.ContainsKey((int)m.WParam) && index < _rewrites.Count)
        {
            _waiting = _rewrites[index];
            _pressedAt = Environment.TickCount64;
            _releaseWait.Start();
            return;
        }

        base.WndProc(ref m);
    }

    private void OnReleaseWaitTick(object? sender, EventArgs e)
    {
        bool held = ModifierVks.Any(vk => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0);
        if (held && Environment.TickCount64 - _pressedAt < ReleaseWaitMs)
        {
            return;
        }

        _releaseWait.Stop();
        if (_waiting is { } rewrite)
        {
            _waiting = null;
            _pressed(rewrite);
        }
    }

    public void Dispose()
    {
        _releaseWait.Dispose();
        foreach (int id in _registered.Keys)
        {
            Win32.UnregisterHotKey(Handle, id);
        }

        _registered.Clear();
        DestroyHandle();
    }
}
