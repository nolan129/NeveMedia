namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Convert local DIPs only; desktop origins always remain signed physical pixels.</summary>
public static class CaptureDpiLayout
{
    public static int Pixel(double dip, double scale) => checked((int)Math.Round(dip * scale, MidpointRounding.AwayFromZero));
    public static int Extent(double dip, double scale) => checked((int)Math.Ceiling(dip * scale));

    public static CapturePoint FromLocal(PixelRect screen, double x, double y, double scaleX, double scaleY) =>
        new(screen.X + Pixel(x, scaleX), screen.Y + Pixel(y, scaleY));

    public static System.Windows.Rect LocalRect(PixelRect screen, PixelRect region, double scaleX, double scaleY) =>
        new((region.X - screen.X) / scaleX, (region.Y - screen.Y) / scaleY, region.Width / scaleX, region.Height / scaleY);

    public static PixelRect Magnifier(PixelRect screen, CapturePoint pointer, double scale)
    {
        int width = Extent(260, scale), height = Extent(224, scale), gap = Extent(24, scale);
        int x = pointer.X + gap, y = pointer.Y + gap;
        if (x + width > screen.Right) x = pointer.X - width - gap;
        if (y + height > screen.Bottom) y = pointer.Y - height - gap;
        return CaptureGeometry.Fit(screen, new(x, y, width, height));
    }

    /// <summary>Enumeration order is not part of display identity.</summary>
    public static bool SameDisplays(IReadOnlyList<CaptureMonitor> before, IReadOnlyList<CaptureMonitor> after) =>
        before.Count == after.Count && before.All(m => after.Contains(m));

    public static PixelRect PinBounds(PixelRect region, double zoom, double scaleX, double scaleY) =>
        new(region.X - Pixel(9, scaleX), region.Y - Pixel(9, scaleY),
            Extent(region.Width * zoom, 1) + Extent(18, scaleX), Extent(region.Height * zoom, 1) + Extent(18, scaleY));

    /// <summary>Keep a detached pin reachable when a display is removed or moved.</summary>
    public static PixelRect Reachable(PixelRect rectangle, IReadOnlyList<CaptureMonitor> monitors)
    {
        if (monitors.Count == 0) throw new ArgumentException("Không tìm thấy màn hình.", nameof(monitors));
        var screen = monitors.MaxBy(m => (long)(CaptureGeometry.Intersect(m.Bounds, rectangle)?.Width ?? 0) *
            (CaptureGeometry.Intersect(m.Bounds, rectangle)?.Height ?? 0))!.Bounds;
        // Oversized images may extend beyond the screen, but their top-left drag surface stays reachable.
        return rectangle with { X = Math.Clamp(rectangle.X, screen.X, screen.Right - Math.Min(rectangle.Width, screen.Width)),
            Y = Math.Clamp(rectangle.Y, screen.Y, screen.Bottom - Math.Min(rectangle.Height, screen.Height)) };
    }
}
