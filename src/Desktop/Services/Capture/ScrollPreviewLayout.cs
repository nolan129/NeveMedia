namespace NeveMedia.Desktop.Services.Capture;

public static class ScrollPreviewLayout
{
    /// <summary>Physical screen coordinates: right, then left, then inside the top-right corner.</summary>
    public static PixelRect Place(PixelRect screen, PixelRect region, int width, int height, int gap = 8)
    {
        width = Math.Clamp(width, 1, screen.Width); height = Math.Clamp(height, 1, screen.Height);
        int x = region.Right + gap;
        if (x + width > screen.Right)
            x = region.X - gap - width >= screen.X ? region.X - gap - width : region.Right - width - gap;
        return CaptureGeometry.Fit(screen, new(x, region.Y, width, height));
    }

    public static IReadOnlyList<PixelRect> Borders(PixelRect region, int thickness = 2) =>
    [new(region.X - thickness, region.Y - thickness, region.Width + thickness * 2, thickness),
     new(region.X - thickness, region.Bottom, region.Width + thickness * 2, thickness),
     new(region.X - thickness, region.Y, thickness, region.Height),
     new(region.Right, region.Y, thickness, region.Height)];

    public static IReadOnlyList<PixelRect> BordersOnDisplays(PixelRect region, IReadOnlyList<CaptureMonitor> monitors) =>
        Borders(region).SelectMany(b => monitors.Select(m => CaptureGeometry.Intersect(b, m.Bounds)).OfType<PixelRect>()).ToArray();
}
