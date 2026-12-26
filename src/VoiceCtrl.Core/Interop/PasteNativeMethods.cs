using System.Runtime.InteropServices;

namespace VoiceCtrl.Core.Interop;

/// <summary>The Win32 calls Paste where I started and the paste checks need (ticket 28).</summary>
internal static class PasteNativeMethods
{
    public const int GWL_STYLE = -16;

    /// <summary>An edit control's read-only style bit.</summary>
    public const int ES_READONLY = 0x0800;

    /// <summary>Replaces an edit control's selection (an empty one: inserts at the caret). Below
    /// WM_USER, so Windows copies the string across processes for the system Edit class.</summary>
    public const uint EM_REPLACESEL = 0x00C2;

    /// <summary>An edit control's selection, start and end packed in the result's two low words
    /// (-1 past 65,535 characters). Sent with no buffers, so it works across processes.</summary>
    public const uint EM_GETSEL = 0x00B0;

    public const uint WM_GETTEXT = 0x000D;

    public const uint WM_GETTEXTLENGTH = 0x000E;

    public const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    /// <summary>Changes on every clipboard write, by any process: tells whether the user copied
    /// something after VoiceCtrl put its text there.</summary>
    [DllImport("user32.dll")]
    public static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeoutMs, out IntPtr result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

    /// <summary>WM_GETTEXT: Windows copies the text across processes into <paramref name="lParam"/>.</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, System.Text.StringBuilder lParam, uint flags, uint timeoutMs, out IntPtr result);
}
