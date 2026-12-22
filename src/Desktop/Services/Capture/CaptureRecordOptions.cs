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
    /// <summary>Recording bars always open in the top-right corner of the recorded screen's work area.</summary>
    public static PixelRect Controls(PixelRect area, int width, int height, int margin)
    {
        width = Math.Min(width, area.Width); height = Math.Min(height, area.Height);
        return Clamp(area, new(area.Right - width - margin, area.Y + margin, width, height));
    }
    /// <summary>Keeps a dragged bar fully reachable; an oversized bar aligns to the area's top-left.</summary>
    public static PixelRect Clamp(PixelRect area, PixelRect bar) => bar with
    {
        X = Math.Max(area.X, Math.Min(bar.X, area.Right - bar.Width)),
        Y = Math.Max(area.Y, Math.Min(bar.Y, area.Bottom - bar.Height))
    };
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
