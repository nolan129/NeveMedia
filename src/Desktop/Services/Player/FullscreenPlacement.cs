using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NeveMedia.Desktop.Services.Player;

internal static class FullscreenPlacement
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    internal static void CoverOwnerMonitor(Window window, Window? owner)
    {
        nint target = new WindowInteropHelper(window).Handle;
        nint source = owner is null ? target : new WindowInteropHelper(owner).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(source, 2), ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        // Native monitor bounds are physical pixels, including monitors with negative origins.
        var bounds = info.Monitor;
        if (!SetWindowPos(target, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x0004))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
