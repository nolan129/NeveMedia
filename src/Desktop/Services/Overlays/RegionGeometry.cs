namespace NeveMedia.Desktop.Services;

public sealed record RegionEdit(PixelRect Region, bool StartRequested);

public enum RegionHandle { None, Move, N, S, E, W, NE, NW, SE, SW }

/// <summary>Pure physical-pixel geometry for the region editor (no WPF types; unit-tested). Bounds may have negative origin.</summary>
public static class RegionGeometry
{
    public const int MinSize = 64;

    public static PixelRect MakeEven(PixelRect r) => new(r.X, r.Y, Math.Max(2, r.Width & ~1), Math.Max(2, r.Height & ~1));

    /// <summary>Size within [MinSize, bounds] (even), position inside bounds.</summary>
    public static PixelRect Fit(PixelRect bounds, PixelRect r)
    {
        int min = Math.Min(MinSize, Math.Min(bounds.Width, bounds.Height));
        int w = Math.Clamp(r.Width, min, bounds.Width) & ~1, h = Math.Clamp(r.Height, min, bounds.Height) & ~1;
        int x = Math.Clamp(r.X, bounds.X, bounds.Right - w), y = Math.Clamp(r.Y, bounds.Y, bounds.Bottom - h);
        return new(x, y, w, h);
    }

    public static PixelRect Move(PixelRect bounds, PixelRect r, int dx, int dy) =>
        new(Math.Clamp(r.X + dx, bounds.X, bounds.Right - r.Width), Math.Clamp(r.Y + dy, bounds.Y, bounds.Bottom - r.Height), r.Width, r.Height);

    public static PixelRect Resize(PixelRect bounds, PixelRect r, RegionHandle handle, int dx, int dy)
    {
        if (handle == RegionHandle.Move) return Move(bounds, r, dx, dy);
        int min = Math.Min(MinSize, Math.Min(bounds.Width, bounds.Height));
        int left = r.X, top = r.Y, right = r.Right, bottom = r.Bottom;
        if (handle is RegionHandle.W or RegionHandle.NW or RegionHandle.SW) left = Math.Clamp(left + dx, bounds.X, right - min);
        if (handle is RegionHandle.E or RegionHandle.NE or RegionHandle.SE) right = Math.Clamp(right + dx, left + min, bounds.Right);
        if (handle is RegionHandle.N or RegionHandle.NW or RegionHandle.NE) top = Math.Clamp(top + dy, bounds.Y, bottom - min);
        if (handle is RegionHandle.S or RegionHandle.SW or RegionHandle.SE) bottom = Math.Clamp(bottom + dy, top + min, bounds.Bottom);
        // Make dimensions even by moving only the edge being dragged; the opposite (anchor) edge must not shift.
        bool horizontal = handle is RegionHandle.W or RegionHandle.NW or RegionHandle.SW or RegionHandle.E or RegionHandle.NE or RegionHandle.SE;
        bool vertical = handle is RegionHandle.N or RegionHandle.NW or RegionHandle.NE or RegionHandle.S or RegionHandle.SW or RegionHandle.SE;
        if (horizontal && ((right - left) & 1) != 0) { if (handle is RegionHandle.W or RegionHandle.NW or RegionHandle.SW) left++; else right--; }
        if (vertical && ((bottom - top) & 1) != 0) { if (handle is RegionHandle.N or RegionHandle.NW or RegionHandle.NE) top++; else bottom--; }
        return MakeEven(new(left, top, right - left, bottom - top));
    }

    /// <summary>Which handle (or Move) a point hits; positions are in the same unit as the rectangle, tolerance in that unit.</summary>
    public static RegionHandle HitTest(double x, double y, double left, double top, double right, double bottom, double tolerance)
    {
        bool nearL = Math.Abs(x - left) <= tolerance, nearR = Math.Abs(x - right) <= tolerance;
        bool nearT = Math.Abs(y - top) <= tolerance, nearB = Math.Abs(y - bottom) <= tolerance;
        bool inX = x >= left - tolerance && x <= right + tolerance, inY = y >= top - tolerance && y <= bottom + tolerance;
        if (!inX || !inY) return RegionHandle.None;
        if (nearL && nearT) return RegionHandle.NW;
        if (nearR && nearT) return RegionHandle.NE;
        if (nearL && nearB) return RegionHandle.SW;
        if (nearR && nearB) return RegionHandle.SE;
        if (nearT) return RegionHandle.N;
        if (nearB) return RegionHandle.S;
        if (nearL) return RegionHandle.W;
        if (nearR) return RegionHandle.E;
        return x > left && x < right && y > top && y < bottom ? RegionHandle.Move : RegionHandle.None;
    }

    /// <summary>Remembered region re-used on the same monitor: clamp into the current bounds or discard when it no longer fits.</summary>
    public static PixelRect? Restore(PixelRect bounds, PixelRect? remembered) =>
        remembered is { } r && bounds.Width >= 2 && bounds.Height >= 2 ? Fit(bounds, r) : null;

    public static double ScaleOf(uint dpi) => dpi == 0 ? 1.0 : dpi / 96.0;
}
