using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Services.Capture;

internal static class ScrollScreenCapture
{
    internal static ScrollFrame Take(PixelRect region, CaptureMonitor? expectedMonitor = null)
    {
        using var dpi = new CaptureNative.PhysicalDpiScope();
        VerifyMonitor();
        nint screen = 0, memory = 0, bitmap = 0, previous = 0;
        try
        {
            screen = CaptureNative.GetDC(0); if (screen == 0) throw CaptureNative.Error("GetDC");
            memory = CaptureNative.CreateCompatibleDC(screen); if (memory == 0) throw CaptureNative.Error("CreateCompatibleDC");
            var info = new CaptureNative.BitmapInfo { Size = 40, Width = region.Width, Height = -region.Height, Planes = 1, BitCount = 32 };
            bitmap = CaptureNative.CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) throw CaptureNative.Error("CreateDIBSection");
            previous = CaptureNative.SelectObject(memory, bitmap);
            if (previous == 0 || previous == new nint(-1)) throw CaptureNative.Error("SelectObject");
            if (!CaptureNative.BitBlt(memory, 0, 0, region.Width, region.Height, screen, region.X, region.Y, 0x40CC0020))
                throw CaptureNative.Error("BitBlt");
            if (!CaptureNative.GdiFlush()) throw CaptureNative.Error("GdiFlush");
            var bytes = new byte[checked(region.Width * region.Height * 4)]; Marshal.Copy(bits, bytes, 0, bytes.Length);
            for (int i = 3; i < bytes.Length; i += 4) bytes[i] = 255; // GDI leaves alpha unspecified.
            VerifyMonitor();
            return new(region.Width, region.Height, bytes);
        }
        finally
        {
            if (previous != 0 && previous != new nint(-1) && memory != 0) CaptureNative.SelectObject(memory, previous);
            if (bitmap != 0) CaptureNative.DeleteObject(bitmap);
            if (memory != 0) CaptureNative.DeleteDC(memory);
            if (screen != 0) CaptureNative.ReleaseDC(0, screen);
        }
        void VerifyMonitor()
        {
            if (expectedMonitor is not null && !DesktopSnapshot.GetMonitors().Contains(expectedMonitor))
                throw new InvalidOperationException(CaptureDisplayWatch.ChangedMessage);
        }
    }

    internal static BitmapSource Bitmap(ScrollFrame frame)
    {
        var image = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Pixels, frame.Stride);
        image.Freeze(); return image;
    }
}
