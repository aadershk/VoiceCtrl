using System.Diagnostics;
using VoiceCtrl.Core.Interop;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Shift, Ctrl, Alt and Win as the keyboard has them right now. A synthetic Ctrl+V or Ctrl+C sent
/// while one is held turns into another shortcut (Ctrl+Shift+V, Ctrl+Alt+V = AltGr+V, a Windows
/// shortcut), so every synthetic shortcut waits for them to be let go first.
/// </summary>
public static class HeldModifiers
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(15);

    /// <summary>Long enough for the user to finish letting go of the keys that ended a Dictation
    /// or an Alt+Tab back to the box; short enough not to feel stuck.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromMilliseconds(1500);

    private static readonly int[] Keys =
    [
        NativeMethods.VK_LCONTROL, NativeMethods.VK_RCONTROL, NativeMethods.VK_LSHIFT, NativeMethods.VK_RSHIFT,
        NativeMethods.VK_LMENU, NativeMethods.VK_RMENU, NativeMethods.VK_LWIN, NativeMethods.VK_RWIN,
    ];

    public static bool AnyHeld() => Keys.Any(vk => (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0);

    /// <summary>True once none is held; false if one still is after <paramref name="maxWait"/>.</summary>
    public static async Task<bool> WaitForReleaseAsync(TimeSpan maxWait, CancellationToken cancellationToken = default)
    {
        // Timed, not counted: a 15 ms delay sleeps about 16-31 ms on Windows' timer (4.1 · 46).
        Stopwatch waited = Stopwatch.StartNew();
        while (waited.Elapsed < maxWait)
        {
            if (!AnyHeld())
            {
                return true;
            }

            await Task.Delay(Poll, cancellationToken).ConfigureAwait(true);
        }

        return !AnyHeld();
    }
}
