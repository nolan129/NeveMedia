using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Input;

namespace PoC2;

sealed class VideoHost : HwndHost
{
    public event Action? EscapePressed;
    public nint Child { get; private set; }
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        Child = Win32.CreateWindowExW(0, "static", "PoC2 video", 0x50000000 | 0x04000000, 0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (Child == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(this, Child);
    }
    protected override void DestroyWindowCore(HandleRef hwnd) { Win32.DestroyWindow(hwnd.Handle); Child = 0; }
    protected override bool TranslateAcceleratorCore(ref MSG msg, ModifierKeys modifiers)
    {
        if (msg.message == 0x100 && msg.wParam == 0x1b) { EscapePressed?.Invoke(); return true; }
        return base.TranslateAcceleratorCore(ref msg, modifiers);
    }
}
static class Win32
{
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint CreateWindowExW(int ex, string cls, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] internal static extern nint GetParent(nint window);
    [DllImport("user32.dll")] internal static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
}
