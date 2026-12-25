namespace NeveMedia.Desktop.Services.Capture;

public readonly record struct CapturePoint(int X, int Y);
public sealed record CaptureWindow(nint Handle, PixelRect Bounds);

/// <summary>All rectangles are half-open physical pixels, including negative desktop coordinates.</summary>
public static class CaptureGeometry
{
    public static bool Contains(PixelRect r, CapturePoint p) => p.X >= r.X && p.X < r.Right && p.Y >= r.Y && p.Y < r.Bottom;
    public static PixelRect? Intersect(PixelRect a, PixelRect b)
    {
        int l = Math.Max(a.X, b.X), t = Math.Max(a.Y, b.Y), r = Math.Min(a.Right, b.Right), d = Math.Min(a.Bottom, b.Bottom);
        return r > l && d > t ? new(l, t, r - l, d - t) : null;
    }
    public static PixelRect Fit(PixelRect screen, PixelRect r)
    {
        int w = Math.Clamp(r.Width, 1, screen.Width), h = Math.Clamp(r.Height, 1, screen.Height);
        return new(Math.Clamp(r.X, screen.X, screen.Right - w), Math.Clamp(r.Y, screen.Y, screen.Bottom - h), w, h);
    }
    public static CapturePoint ClampPoint(PixelRect s, CapturePoint p) => new(Math.Clamp(p.X, s.X, s.Right - 1), Math.Clamp(p.Y, s.Y, s.Bottom - 1));
    public static bool IsDrag(CapturePoint a, CapturePoint b) => (long)(a.X - b.X) * (a.X - b.X) + (long)(a.Y - b.Y) * (a.Y - b.Y) >= 16;
    public static PixelRect FromDrag(PixelRect screen, CapturePoint start, CapturePoint end)
    {
        start = ClampPoint(screen, start);
        end = new(Math.Clamp(end.X, screen.X, screen.Right), Math.Clamp(end.Y, screen.Y, screen.Bottom));
        return Fit(screen, new(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(1, Math.Abs(end.X - start.X)), Math.Max(1, Math.Abs(end.Y - start.Y))));
    }
    public static PixelRect Move(PixelRect screen, PixelRect r, int dx, int dy) => Fit(screen, r with { X = r.X + dx, Y = r.Y + dy });
    public static PixelRect Resize(PixelRect s, PixelRect r, RegionHandle handle, int dx, int dy)
    {
        if (handle == RegionHandle.Move) return Move(s, r, dx, dy);
        int l = r.X, t = r.Y, rr = r.Right, b = r.Bottom;
        if (handle is RegionHandle.W or RegionHandle.NW or RegionHandle.SW) l = Math.Clamp(l + dx, s.X, rr - 1);
        if (handle is RegionHandle.E or RegionHandle.NE or RegionHandle.SE) rr = Math.Clamp(rr + dx, l + 1, s.Right);
        if (handle is RegionHandle.N or RegionHandle.NW or RegionHandle.NE) t = Math.Clamp(t + dy, s.Y, b - 1);
        if (handle is RegionHandle.S or RegionHandle.SW or RegionHandle.SE) b = Math.Clamp(b + dy, t + 1, s.Bottom);
        return new(l, t, rr - l, b - t);
    }
    public static RegionHandle HitTest(PixelRect r, CapturePoint p, double tolerance) =>
        RegionGeometry.HitTest(p.X, p.Y, r.X, r.Y, r.Right, r.Bottom, tolerance);
    public static PixelRect Detect(IEnumerable<CaptureWindow> zOrder, PixelRect screen, CapturePoint p) =>
        zOrder.FirstOrDefault(w => Contains(w.Bounds, p)) is { } w ? Intersect(screen, w.Bounds) ?? screen : screen;
    /// <summary>A window that lies across screens is offered whole.</summary>
    public static PixelRect DetectAcross(IEnumerable<CaptureWindow> zOrder, IReadOnlyList<PixelRect> screens, PixelRect screen, CapturePoint p) =>
        zOrder.FirstOrDefault(w => Contains(w.Bounds, p)) is { } w && Intersect(screen, w.Bounds) is not null
            ? DesktopArea.Clip(screens, DesktopArea.Snap(screen, w.Bounds)) : screen;

    public static IReadOnlyList<CapturePoint> Handles(PixelRect r) => [new(r.X, r.Y), new(r.X + r.Width / 2, r.Y), new(r.Right, r.Y),
        new(r.Right, r.Y + r.Height / 2), new(r.Right, r.Bottom), new(r.X + r.Width / 2, r.Bottom), new(r.X, r.Bottom), new(r.X, r.Y + r.Height / 2)];

    /// <summary>Right-align below, otherwise above, otherwise inside; always keep the panel on this screen.</summary>
    public static PixelRect PlaceToolbar(PixelRect screen, PixelRect region, int width, int height, int gap = 8)
    {
        width = Math.Clamp(width, 1, screen.Width); height = Math.Clamp(height, 1, screen.Height);
        int y = region.Bottom + gap;
        if (y + height > screen.Bottom)
            y = region.Y - gap - height >= screen.Y ? region.Y - gap - height : region.Bottom - height - gap;
        return Fit(screen, new(region.Right - width, y, width, height));
    }
}
