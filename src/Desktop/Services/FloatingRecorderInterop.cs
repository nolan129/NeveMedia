using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NeveMedia.Desktop.Views;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services;

internal static class FloatingRecorderInterop
{
    public static void Attach(FloatingRecorderWindow floating, Window main, Action<string> report)
    {
        floating.SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(floating).Handle;
            var extendedStyle = NativeMethods.GetWindowLongPtr(handle, -20);
            NativeMethods.SetWindowLongPtr(handle, -20, new(extendedStyle.ToInt64() | 0x08000000L | 0x80L));
            HwndSource.FromHwnd(handle)!.AddHook(Hook);
            bool supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
            bool excluded = supported && NativeMethods.SetWindowDisplayAffinity(handle, 0x11);
            int error = supported ? Marshal.GetLastWin32Error() : 50; // ERROR_NOT_SUPPORTED
            if (excluded)
            {
                excluded = NativeMethods.GetWindowDisplayAffinity(handle, out uint affinity) && affinity == 0x11;
                if (!excluded) error = Marshal.GetLastWin32Error();
            }
            if (!excluded) report(UiText.Format("CaptureExclusionFallback", error));
            var area = Forms.Screen.FromHandle(new WindowInteropHelper(main).Handle).WorkingArea;
            uint dpi = NativeMethods.GetDpiForWindow(handle);
            int width = (int)Math.Round(floating.Width * dpi / 96d), height = (int)Math.Round(floating.Height * dpi / 96d);
            if (!NativeMethods.SetWindowPos(handle, new(-1), area.Right - width - 20, area.Top + 20, width, height, 0x0010 | 0x0040))
                report(UiText.Format("FloatingPlacementFailed", Marshal.GetLastWin32Error()));
        };
    }
    private static nint Hook(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return 3; } // MA_NOACTIVATE: clicks still reach buttons.
        if (message == 0x0084 && NativeMethods.GetWindowRect(window, out var rect))
        {
            int screenY = unchecked((short)((lParam.ToInt64() >> 16) & 0xffff));
            int dragHeight = (int)(30 * NativeMethods.GetDpiForWindow(window) / 96);
            if (screenY < rect.Top + dragHeight) { handled = true; return 2; }
        }
        return 0;
    }
}
