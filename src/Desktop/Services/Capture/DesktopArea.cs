namespace NeveMedia.Desktop.Services.Capture;

/// <summary>
/// The connected screens seen as one area, in physical desktop pixels. Screens of different sizes leave gaps inside their
/// bounding rectangle; a region may cover a gap (it stays black), but only when it reaches more than one screen.
/// </summary>
public static class DesktopArea
{
    /// <summary>An edge dragged this little past its screen was meant to stop at the screen's edge.</summary>
    public const int SnapPixels = 16;
    // H.264 level 5.2, the most a common hardware encoder and player accept.
    private const int MaxVideoWidth = 4096, MaxVideoHeight = 2304;

    public static PixelRect Union(IReadOnlyList<PixelRect> screens)
    {
        if (screens.Count == 0) throw new ArgumentException("Không tìm thấy màn hình.", nameof(screens));
        int left = screens.Min(s => s.X), top = screens.Min(s => s.Y);
        return new(left, top, checked(screens.Max(s => s.Right) - left), checked(screens.Max(s => s.Bottom) - top));
    }

    /// <summary>What each screen shows of the region; screens it does not reach are left out.</summary>
    public static IReadOnlyList<PixelRect> Parts(IReadOnlyList<PixelRect> screens, PixelRect region) =>
        screens.Select(s => CaptureGeometry.Intersect(s, region)).OfType<PixelRect>().ToArray();

    public static bool Spans(IReadOnlyList<PixelRect> screens, PixelRect region) => Parts(screens, region).Count > 1;

    /// <summary>The screen that shows most of the region, or the nearest one when none shows it.</summary>
    public static PixelRect Main(IReadOnlyList<PixelRect> screens, PixelRect region) =>
        screens.MaxBy(s => CaptureGeometry.Intersect(s, region) is { } part ? (long)part.Width * part.Height : -Distance(s, region));
    private static long Distance(PixelRect a, PixelRect b) =>
        Math.Max(0L, Math.Max((long)a.X - b.Right, (long)b.X - a.Right)) + Math.Max(0L, Math.Max((long)a.Y - b.Bottom, (long)b.Y - a.Bottom));

    /// <summary>Moves the region back onto the screens and keeps its size where it can.</summary>
    public static PixelRect Settle(IReadOnlyList<PixelRect> screens, PixelRect region) => Settle(screens, region, CaptureGeometry.Fit);
    /// <summary>The same with the even size and the minimum that the region editor enforces.</summary>
    public static PixelRect SettleEven(IReadOnlyList<PixelRect> screens, PixelRect region) => Settle(screens, region, RegionGeometry.Fit);
    private static PixelRect Settle(IReadOnlyList<PixelRect> screens, PixelRect region, Func<PixelRect, PixelRect, PixelRect> fit)
    {
        var inside = fit(Union(screens), region);
        return Spans(screens, inside) ? inside : fit(Main(screens, inside), inside);
    }
    /// <summary>Cuts off what no screen can show and leaves the other edges where they are.</summary>
    public static PixelRect Clip(IReadOnlyList<PixelRect> screens, PixelRect region)
    {
        var bounds = Spans(screens, region) ? Union(screens) : Main(screens, region);
        return CaptureGeometry.Intersect(bounds, region) ?? CaptureGeometry.Fit(bounds, region);
    }
    /// <summary>Pulls back the edges that only just left the screen.</summary>
    public static PixelRect Snap(PixelRect screen, PixelRect region, int distance = SnapPixels)
    {
        if (CaptureGeometry.Intersect(screen, region) is null) return region;
        int left = region.X < screen.X && region.X >= screen.X - distance ? screen.X : region.X;
        int top = region.Y < screen.Y && region.Y >= screen.Y - distance ? screen.Y : region.Y;
        int right = region.Right > screen.Right && region.Right <= screen.Right + distance ? screen.Right : region.Right;
        int bottom = region.Bottom > screen.Bottom && region.Bottom <= screen.Bottom + distance ? screen.Bottom : region.Bottom;
        return new(left, top, right - left, bottom - top);
    }

    public static PixelRect Drag(IReadOnlyList<PixelRect> screens, CapturePoint start, CapturePoint end)
    {
        var home = Main(screens, new(start.X, start.Y, 1, 1));
        return Clip(screens, Snap(home, CaptureGeometry.FromDrag(Union(screens), CaptureGeometry.ClampPoint(home, start), end)));
    }
    /// <summary>Moves or resizes; a region that lies on one screen sticks to its edges within <paramref name="snap"/> pixels.</summary>
    public static PixelRect Reshape(IReadOnlyList<PixelRect> screens, PixelRect origin, RegionHandle handle, int dx, int dy, int snap = SnapPixels)
    {
        var home = Main(screens, origin);
        bool sticks = snap > 0 && CaptureGeometry.Intersect(home, origin) == origin;
        if (handle != RegionHandle.Move)
        {
            var resized = CaptureGeometry.Resize(Union(screens), origin, handle, dx, dy);
            return Clip(screens, sticks ? Snap(home, resized, snap) : resized);
        }
        int x = origin.X + dx, y = origin.Y + dy;
        return Settle(screens, origin with { X = sticks ? Stick(x, home.X, home.Right - origin.Width) : x, Y = sticks ? Stick(y, home.Y, home.Bottom - origin.Height) : y });
        int Stick(int value, int low, int high) => value < low && value >= low - snap ? low : value > high && value <= high + snap ? high : value;
    }

    /// <summary>Sides of one part that no other part continues; the sides between two screens are not edges of the region.</summary>
    public static (bool Left, bool Top, bool Right, bool Bottom) OuterEdges(PixelRect part, IReadOnlyList<PixelRect> parts)
    {
        bool rows(PixelRect o) => o.Y < part.Bottom && o.Bottom > part.Y;
        bool columns(PixelRect o) => o.X < part.Right && o.Right > part.X;
        return (!parts.Any(o => o.Right == part.X && rows(o)), !parts.Any(o => o.Bottom == part.Y && columns(o)),
            !parts.Any(o => o.X == part.Right && rows(o)), !parts.Any(o => o.Y == part.Bottom && columns(o)));
    }

    /// <summary>
    /// The chosen size and bitrate are meant for one screen. Squeezing several screens into them would make text unreadable, so a
    /// region that spans screens keeps the scale one screen would get, and the bitrate grows with the picture.
    /// </summary>
    public static (int Width, int Height, int Kbps) VideoSize(IReadOnlyList<PixelRect> screens, PixelRect recorded, int maxWidth, int maxHeight, int kbps)
    {
        if (!Spans(screens, recorded)) return (maxWidth, maxHeight, kbps);
        var screen = Main(screens, recorded);
        double one = Scale(screen, maxWidth, maxHeight);
        double scale = Math.Min(Math.Max(one, Scale(recorded, maxWidth, maxHeight)), Scale(recorded, MaxVideoWidth, MaxVideoHeight));
        int width = Math.Max(2, (int)Math.Round(recorded.Width * scale)), height = Math.Max(2, (int)Math.Round(recorded.Height * scale));
        double growth = (double)width * height / (screen.Width * one * screen.Height * one);
        return (width, height, (int)Math.Round(kbps * Math.Clamp(growth, 1, 4)));
        static double Scale(PixelRect r, int w, int h) => Math.Min(1, Math.Min((double)w / r.Width, (double)h / r.Height));
    }
}
