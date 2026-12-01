namespace NeveMedia.Desktop.Services.Capture;

public sealed record CaptureRecordOptions(string Format = "mp4")
{
    public bool Gif => Format == "gif";
    public void Validate()
    {
        if (Format is not ("mp4" or "gif")) throw new ArgumentException("Định dạng bản quay không hợp lệ.");
    }
}

public static class CaptureRecordingLayout
{
    public const long LimitUs = 3_600_000_000;
    public static string Time(long elapsedUs) => $"{RecordingMath.FormatDuration(Math.Min(LimitUs, Math.Max(0, elapsedUs)))} / 01:00:00";
    public static PixelRect Controls(PixelRect screen, PixelRect region, int width, int height, int gap = 8)
    {
        width = Math.Min(width, screen.Width); height = Math.Min(height, screen.Height);
        int x = Math.Clamp(region.X + (region.Width - width) / 2, screen.X, screen.Right - width);
        int y = region.Bottom + gap;
        if (y + height > screen.Bottom) y = region.Y - gap - height;
        return new(x, Math.Clamp(y, screen.Y, screen.Bottom - height), width, height);
    }
}

/// <summary>Driven by the recorder's monotonic media clock, excluding pauses. One stop per session.</summary>
public sealed class CaptureRecordingLimit
{
    private bool requested;
    public void Reset() => requested = false;
    public bool ShouldStop(RecordingSnapshot snapshot)
    {
        if (requested || snapshot.State is not (RecordingState.Recording or RecordingState.Paused) ||
            snapshot.DurationMicroseconds < CaptureRecordingLayout.LimitUs) return false;
        return requested = true;
    }
}
