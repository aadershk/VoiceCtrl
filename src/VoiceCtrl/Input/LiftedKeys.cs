using System.Runtime.InteropServices;
using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Interop;

namespace VoiceCtrl.Input;

/// <summary>
/// The Rewrite hold's modifiers, lifted for Windows while the user still holds them (4.1 · 84), so
/// VoiceCtrl can select the last Dictation as they speak: Shift + Left sent while Win + Alt are
/// down would be Win + Alt + Shift + Left. Windows is told the keys came up once the hold began
/// (after the shortcut breaker, so no Start menu or menu bar); their own repeats and key-ups are
/// then swallowed, and the hook still counts them as held. Another key pressed meanwhile gets the
/// keys put back down first, so Win + Alt + P after the hold began still reaches Windows whole.
/// All on the hook's thread.
/// </summary>
internal sealed class LiftedKeys
{
    private readonly HashSet<int> _lifted = [];

    /// <summary>True while the user holds a key Windows was told is up.</summary>
    public bool Holds(int vk) => _lifted.Contains(vk);

    /// <summary>Tells Windows each modifier of <paramref name="vks"/> that is down came up.</summary>
    public void Lift(IEnumerable<int> vks, Func<int, bool> isDown)
    {
        int[] modifiers = [.. vks.Where(vk => KeyNames.IsModifier(vk) && !_lifted.Contains(vk) && isDown(vk))];
        if (modifiers.Length > 0 && Send(modifiers.Select(vk => Key(vk, up: true))))
        {
            _lifted.UnionWith(modifiers);
        }
    }

    /// <summary>True when this event of a lifted key must not reach Windows: a repeat, or the
    /// key-up, which ends the lift for that key.</summary>
    public bool Swallows(int vk, bool isDown, bool isUp) =>
        (isDown || isUp) && (isUp ? _lifted.Remove(vk) : _lifted.Contains(vk));

    /// <summary>Another key went down while keys are lifted: puts them back down, then that key,
    /// in order. True when it did, so the hook swallows the original key-down.</summary>
    public bool PutBackBefore(NativeMethods.KBDLLHOOKSTRUCT pressed)
    {
        if (_lifted.Count == 0)
        {
            return false;
        }

        var keys = _lifted.Select(vk => Key(vk, up: false)).ToList();
        _lifted.Clear();
        uint flags = (pressed.flags & NativeMethods.LLKHF_EXTENDED) != 0 ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0;
        keys.Add(new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = (ushort)pressed.vkCode, wScan = (ushort)pressed.scanCode, dwFlags = flags } },
        });
        return Send(keys);
    }

    // Right Alt, Right Ctrl and both Win keys are "extended": without the flag Windows reads the left ones.
    private static NativeMethods.INPUT Key(int vk, bool up) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = (ushort)vk,
                dwFlags = (up ? NativeMethods.KEYEVENTF_KEYUP : 0)
                    | (vk is NativeMethods.VK_RMENU or NativeMethods.VK_RCONTROL or NativeMethods.VK_LWIN or NativeMethods.VK_RWIN ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0),
            },
        },
    };

    /// <summary>False when Windows refused them (an elevated window in front): nothing is lifted then.</summary>
    private static bool Send(IEnumerable<NativeMethods.INPUT> keys)
    {
        NativeMethods.INPUT[] inputs = [.. keys];
        return NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) == inputs.Length;
    }
}
