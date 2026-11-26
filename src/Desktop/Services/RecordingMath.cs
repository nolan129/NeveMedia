namespace NeveMedia.Desktop.Services;

public static class RecordingMath
{
    public static long EstimateBytes(int videoKbps, int audioKbps, long durationMicroseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(videoKbps);
        ArgumentOutOfRangeException.ThrowIfNegative(audioKbps);
        ArgumentOutOfRangeException.ThrowIfNegative(durationMicroseconds);
        return checked((long)decimal.Floor(((decimal)videoKbps + audioKbps) * durationMicroseconds / 8000m));
    }

    // Clamp physical pixels to one monitor; 4:2:0 crop dimensions must be even.
    public static PixelRect? NormalizeRegion(PixelRect monitor, int x1, int y1, int x2, int y2)
    {
        int left = Math.Clamp(Math.Min(x1, x2), monitor.X, monitor.Right);
        int top = Math.Clamp(Math.Min(y1, y2), monitor.Y, monitor.Bottom);
        int right = Math.Clamp(Math.Max(x1, x2), monitor.X, monitor.Right);
        int bottom = Math.Clamp(Math.Max(y1, y2), monitor.Y, monitor.Bottom);
        int width = (right - left) & ~1, height = (bottom - top) & ~1;
        return width >= 2 && height >= 2 ? new(left, top, width, height) : null;
    }

    public static (int Width, int Height) Fit(int width, int height, int maxWidth, int maxHeight)
    {
        if (width < 2 || height < 2 || maxWidth < 2 || maxHeight < 2) throw new ArgumentOutOfRangeException(nameof(width));
        decimal scale = Math.Min(1m, Math.Min((decimal)maxWidth / width, (decimal)maxHeight / height));
        return (Math.Max(2, (int)(width * scale) & ~1), Math.Max(2, (int)(height * scale) & ~1));
    }

    public static string FormatDuration(long microseconds) =>
        TimeSpan.FromTicks(checked(microseconds * 10)).ToString(@"hh\:mm\:ss");
}
