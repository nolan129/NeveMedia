using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NeveMedia.Desktop.Services.Capture;

internal static class CaptureWindowPlacement
{
    internal static void Place(Window window, PixelRect rectangle)
    {
        using var scope = new CaptureNative.PhysicalDpiScope();
        nint hwnd = new WindowInteropHelper(window).Handle;
        // Move first: a newly created HWND may still have the primary monitor's DPI.
        Set();
        var dpi = VisualTreeHelper.GetDpi(window);
        window.Width = rectangle.Width / dpi.DpiScaleX; window.Height = rectangle.Height / dpi.DpiScaleY;
        Set(); // Reassert the physical rectangle after WPF's DIP layout.
        void Set()
        {
            if (!NativeMethods.SetWindowPos(hwnd, new(-1), rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height, 0x0010))
                throw CaptureNative.Error("SetWindowPos");
        }
    }
}
