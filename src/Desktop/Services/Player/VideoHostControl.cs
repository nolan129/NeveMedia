using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Input;

namespace NeveMedia.Desktop.Services.Player;

public sealed class VideoHostControl : HwndHost
{
    public nint Child { get; private set; }
    public event Action? EscapePressed;
    public event Action? PointerMoved;
    public event Action? BeforeDestroy;
    public event Action<bool>? SelectionMarkPressed;
    public event Func<Key, ModifierKeys, bool>? KeyPressed;
    public event Action? DoubleClicked;
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        Child = CreateWindowExW(0, "static", "NeveMedia video", 0x50000000 | 0x04000000, 0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (Child == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(this, Child);
    }
    protected override void DestroyWindowCore(HandleRef hwnd) { BeforeDestroy?.Invoke(); DestroyWindow(hwnd.Handle); Child = 0; }
    protected override bool TranslateAcceleratorCore(ref MSG msg, ModifierKeys modifiers)
    {
        if (msg.message == 0x100 && KeyPressed?.Invoke(KeyInterop.KeyFromVirtualKey((int)msg.wParam), modifiers) == true) return true;
        if (msg.message == 0x100 && msg.wParam == 0x1b) { EscapePressed?.Invoke(); return true; }
        if (msg.message == 0x100 && modifiers == ModifierKeys.None && (msg.wParam == 0x49 || msg.wParam == 0x4f))
        { SelectionMarkPressed?.Invoke(msg.wParam == 0x49); return true; }
        return base.TranslateAcceleratorCore(ref msg, modifiers);
    }
    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x200) PointerMoved?.Invoke();
        if (msg == 0x203) { DoubleClicked?.Invoke(); handled = true; return 0; }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(int ex, string cls, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
}
