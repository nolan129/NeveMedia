using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Services.Capture;

public sealed record CaptureMonitor(string Device, PixelRect Bounds, uint DpiX, uint DpiY)
{
    /// <summary>Not a real monitor: the frame of a region that lies on several of them.</summary>
    public bool IsSeveral => Device == CaptureSource.AllScreensTarget;
}
public sealed record CaptureFrame(CaptureMonitor Monitor, BitmapSource Image);
public sealed record DesktopSnapshot(IReadOnlyList<CaptureFrame> Frames, IReadOnlyList<CaptureWindow> Windows, CapturePoint Cursor, TimeSpan CaptureTime)
{
    public IReadOnlyList<PixelRect> Screens { get; } = Frames.Select(f => f.Monitor.Bounds).ToArray();

    /// <summary>The frozen pixels of a region, put together from every screen it reaches; places without a screen are black.</summary>
    public BitmapSource Crop(PixelRect region)
    {
        if (Frames.FirstOrDefault(f => CaptureGeometry.Intersect(f.Monitor.Bounds, region) == region) is { } one)
        {
            var crop = new CroppedBitmap(one.Image, new(region.X - one.Monitor.Bounds.X, region.Y - one.Monitor.Bounds.Y, region.Width, region.Height));
            crop.Freeze(); return crop;
        }
        int stride = checked(region.Width * 4); var pixels = new byte[checked(stride * region.Height)];
        foreach (var frame in Frames)
        {
            if (CaptureGeometry.Intersect(frame.Monitor.Bounds, region) is not { } part) continue;
            BitmapSource image = frame.Image.Format == PixelFormats.Bgr32 ? frame.Image : new FormatConvertedBitmap(frame.Image, PixelFormats.Bgr32, null, 0);
            image.CopyPixels(new(part.X - frame.Monitor.Bounds.X, part.Y - frame.Monitor.Bounds.Y, part.Width, part.Height), pixels, stride,
                (part.Y - region.Y) * stride + (part.X - region.X) * 4);
        }
        var joined = BitmapSource.Create(region.Width, region.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        joined.Freeze(); return joined;
    }

    /// <summary>The screen that holds the region, or a frame of just the region when it lies on several screens.</summary>
    public CaptureFrame FrameFor(PixelRect region)
    {
        if (Frames.FirstOrDefault(f => CaptureGeometry.Intersect(f.Monitor.Bounds, region) == region) is { } one) return one;
        var main = DesktopArea.Main(Screens, region); var monitor = Frames.First(f => f.Monitor.Bounds == main).Monitor;
        return new(new(CaptureSource.AllScreensTarget, region, monitor.DpiX, monitor.DpiY), Crop(region));
    }

    /// <summary>Called on a worker. No overlay HWND exists until every frozen bitmap has been acquired.</summary>
    public static DesktopSnapshot Take() => Take(requireCursor: true);

    internal static DesktopSnapshot Take(bool requireCursor)
    {
        using var dpi = new CaptureNative.PhysicalDpiScope();
        var monitors = GetMonitors();
        var windows = SnapshotWindows();
        if (!NativeMethods.GetCursorPos(out var cursor))
        {
            if (requireCursor) throw CaptureNative.Error("GetCursorPos");
            // Timing-only verification can run on an isolated desktop without access to the input cursor.
            cursor = new() { X = monitors[0].Bounds.X, Y = monitors[0].Bounds.Y };
        }
        var clock = Stopwatch.StartNew();
        var frames = monitors.Select(m => new CaptureFrame(m, Capture(m.Bounds))).ToArray();
        clock.Stop();
        if (!CaptureDpiLayout.SameDisplays(monitors, GetMonitors())) throw new InvalidOperationException(CaptureDisplayWatch.ChangedMessage);
        Trace.WriteLine($"Capture stills: {frames.Length} monitors, {clock.Elapsed.TotalMilliseconds:F1} ms");
        return new(frames, windows, new(cursor.X, cursor.Y), clock.Elapsed);
    }

    internal static IReadOnlyList<CaptureMonitor> GetMonitors()
    {
        using var dpi = new CaptureNative.PhysicalDpiScope();
        List<CaptureMonitor> monitors = [];
        Exception? enumerationError = null;
        if (!CaptureNative.EnumDisplayMonitors(0, 0, (nint h, nint dc, ref CaptureNative.Rect r, nint data) =>
        {
            var info = new CaptureNative.MonitorInfo { Size = Marshal.SizeOf<CaptureNative.MonitorInfo>(), Device = "" };
            if (!CaptureNative.GetMonitorInfo(h, ref info)) { enumerationError = CaptureNative.Error("GetMonitorInfo"); return false; }
            int result = CaptureNative.GetDpiForMonitor(h, 0, out uint x, out uint y);
            if (result < 0) { enumerationError = Marshal.GetExceptionForHR(result); return false; }
            if (info.Monitor.Pixels is { Width: > 0, Height: > 0 } bounds) monitors.Add(new(info.Device, bounds, x, y));
            return true;
        }, 0)) throw enumerationError ?? CaptureNative.Error("EnumDisplayMonitors");
        if (monitors.Count == 0) throw new InvalidOperationException("Không tìm thấy màn hình để chụp.");
        return monitors;
    }

    internal static IReadOnlyList<CaptureWindow> SnapshotWindows()
    {
        List<CaptureWindow> windows = [];
        // EnumWindows enumerates top-level windows in front-to-back z order.
        if (!NativeMethods.EnumWindows((h, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(h, out uint process);
            if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h)) return true;
            // NeveMedia's own normal windows (player, settings...) are capturable; only its overlays (tool windows such as the
            // capture overlay, or windows excluded from capture such as the floating recorder) are skipped.
            if (process == Environment.ProcessId &&
                ((NativeMethods.GetWindowLongPtr(h, -20).ToInt64() & 0x80) != 0 ||
                 (NativeMethods.GetWindowDisplayAffinity(h, out uint affinity) && affinity == 0x11))) return true;
            if (CaptureNative.GetCloaked(h, 14, out int cloaked, sizeof(int)) != 0 || cloaked != 0) return true;
            var name = new StringBuilder(128); CaptureNative.GetClassName(h, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW") return true;
            if (CaptureNative.GetFrame(h, 9, out var frame, Marshal.SizeOf<CaptureNative.Rect>()) == 0 && frame.Pixels is { Width: > 0, Height: > 0 } r)
                windows.Add(new(h, r));
            return true;
        }, 0)) throw CaptureNative.Error();
        return windows;
    }

    private static BitmapSource Capture(PixelRect r)
    {
        nint screen = 0, memory = 0, bitmap = 0, previous = 0;
        try
        {
            screen = CaptureNative.GetDC(0); if (screen == 0) throw CaptureNative.Error();
            memory = CaptureNative.CreateCompatibleDC(screen); if (memory == 0) throw CaptureNative.Error();
            var info = new CaptureNative.BitmapInfo { Size = 40, Width = r.Width, Height = -r.Height, Planes = 1, BitCount = 32 };
            bitmap = CaptureNative.CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) throw CaptureNative.Error();
            previous = CaptureNative.SelectObject(memory, bitmap);
            if (previous == 0 || previous == new nint(-1)) throw CaptureNative.Error();
            if (!CaptureNative.BitBlt(memory, 0, 0, r.Width, r.Height, screen, r.X, r.Y, 0x40CC0020)) throw CaptureNative.Error();
            if (!CaptureNative.GdiFlush()) throw CaptureNative.Error("GdiFlush");
            // Bgr32 ignores GDI's unspecified alpha bytes. WPF copies before the DIB is released.
            var image = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, bits, checked(r.Width * r.Height * 4), checked(r.Width * 4));
            image.Freeze(); return image;
        }
        finally
        {
            if (previous != 0 && previous != new nint(-1) && memory != 0) CaptureNative.SelectObject(memory, previous);
            if (bitmap != 0) CaptureNative.DeleteObject(bitmap);
            if (memory != 0) CaptureNative.DeleteDC(memory);
            if (screen != 0) CaptureNative.ReleaseDC(0, screen);
        }
    }
}
