using System.Runtime.InteropServices;
using System.Text;
using VoiceCtrl.Core.Interop;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// A classic Windows text box: the system Edit or RichEdit box, or a framework's copy of one
/// (WinForms, Delphi). On Ctrl+V or Ctrl+C it opens the clipboard once and does nothing at all if
/// another program has it open at that moment; a browser's box tries again (4.1 · 47).
/// </summary>
internal static class ClassicBox
{
    /// <summary>The window with the keyboard focus when it is a classic box; zero otherwise.</summary>
    public static IntPtr Focused()
    {
        uint thread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.Focus == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var name = new StringBuilder(256);
        return GetClassName(info.Focus, name, name.Capacity) > 0 && IsClassName(name.ToString()) ? info.Focus : IntPtr.Zero;
    }

    /// <summary>Edit, RichEdit20W, RICHEDIT50W, RichEditD2DPT (Notepad), WindowsForms10.EDIT…, TEdit.</summary>
    internal static bool IsClassName(string className) => className.Contains("Edit", StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
