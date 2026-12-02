using System.Globalization;
using NeveMedia.Domain;

namespace NeveMedia.Application.Media;

public sealed record MediaProbeInfo(long DurationUs, int Width, int Height, double FramesPerSecond,
    int Rotation, long Bitrate, long AudioBitrate, string VideoCodec, string PixelFormat,
    string Format, IReadOnlyList<MediaStreamInfo> Streams, bool IsHdr = false, long? KeyframeIntervalUs = null)
{
    public bool HasAudio => Streams.Any(s => s.Type == "audio");
    public int DisplayWidth => Math.Abs(Rotation % 180) == 90 ? Height : Width;
    public int DisplayHeight => Math.Abs(Rotation % 180) == 90 ? Width : Height;
}

public sealed record BitrateBudget(long EffectiveTargetBytes, long VideoBps, long AudioBps,
    bool BelowQualityFloor, string? Warning);

public sealed record BitrateMeasurement(long VideoBps, long Bytes);

/// <summary>Integer-byte policy; decimal intermediates avoid overflow and floating point rounding.</summary>
public static class MediaEncodingPolicy
{
    public static long AudioBps(MediaProbeInfo info) => !info.HasAudio ? 0 : info.AudioBitrate is >= 90_000 and <= 100_000 ? 96_000 : 64_000;

    public static (int Width, int Height) Dimensions(MediaProbeInfo info, int? maxHeight)
    {
        if (info.DisplayWidth < 2 || info.DisplayHeight < 2 || maxHeight is < 2)
            throw new ArgumentOutOfRangeException(nameof(maxHeight), "Kích thước video phải từ 2 pixel.");
        decimal ratio = Math.Min(1m, (decimal)(maxHeight ?? info.DisplayHeight) / info.DisplayHeight);
        return (Math.Max(2, (int)(info.DisplayWidth * ratio) / 2 * 2), Math.Max(2, (int)(info.DisplayHeight * ratio) / 2 * 2));
    }

    public static long Duration(MediaProbeInfo info, long? startUs, long? endUs)
    {
        long start = startUs ?? 0, end = endUs ?? info.DurationUs;
        if (info.DurationUs <= 0 || start < 0 || end <= start || end > info.DurationUs)
            throw new ArgumentOutOfRangeException(nameof(startUs), "Khoảng cắt phải nằm trong thời lượng nguồn.");
        return end - start;
    }

    public static BitrateBudget Budget(long targetBytes, long durationUs, long audioBps, int width, int height, double fps)
    {
        if (targetBytes <= 0 || durationUs <= 0 || audioBps < 0 || width < 2 || height < 2 || !double.IsFinite(fps) || fps < 0)
            throw new ArgumentOutOfRangeException(nameof(targetBytes));
        long effective = (long)decimal.Floor(targetBytes * .97m);
        long video = checked((long)decimal.Floor(effective * 8m * 1_000_000 / durationUs) - audioBps);
        decimal floor = Math.Max(64_000m, 250_000m * width * height / (1920m * 1080) * (decimal)Math.Max(1, fps / 30));
        bool below = video < floor;
        return new(effective, video, audioBps, below, below
            ? "Ngân sách bitrate dưới mức sàn chất lượng. Hãy giảm độ phân giải/FPS hoặc cắt ngắn video." : null);
    }

    public static long RetryBitrate(long previousBps, long targetBytes, long actualBytes, long durationUs, long audioBps)
    {
        if (previousBps <= 0 || targetBytes <= 0 || actualBytes <= 0 || durationUs <= 0 || audioBps < 0)
            throw new ArgumentOutOfRangeException(nameof(previousBps));
        decimal audioBytes = audioBps * (decimal)durationUs / 8_000_000;
        decimal ratio = Math.Clamp((targetBytes * .97m - audioBytes) / Math.Max(1, actualBytes - audioBytes), .05m, .95m);
        return Math.Max(1, (long)decimal.Floor(previousBps * ratio));
    }

    public static long UndershootBitrate(long previousBps, long effectiveTargetBytes, long actualBytes, int width, int height, double fps)
    {
        if (previousBps <= 0 || effectiveTargetBytes <= 0 || actualBytes <= 0 || width < 2 || height < 2 || !double.IsFinite(fps) || fps < 0)
            throw new ArgumentOutOfRangeException(nameof(previousBps));
        // Refinement ceiling: 0.25 bits/pixel/frame at output dimensions (never larger than source),
        // with a 250 kbps minimum and 100 Mbps absolute cap. This is a policy bound, not a quality guarantee.
        decimal rate = fps == 0 ? 30m : (decimal)Math.Clamp(fps, 1, 120);
        long ceiling = (long)Math.Clamp(width * (decimal)height * rate * .25m, 250_000m, 100_000_000m);
        if (previousBps >= ceiling) return previousBps;
        // Multiply before dividing to avoid losing a byte/bps to repeating-decimal rounding.
        decimal proposed = decimal.Floor(previousBps * (decimal)effectiveTargetBytes * .98m / actualBytes);
        return Math.Max(previousBps, (long)Math.Min(ceiling, proposed));
    }

    /// <summary>Feedback for HEVC NVENC target-size jobs; callers still verify the finished byte cap.</summary>
    public static long RefineHevcBitrate(BitrateMeasurement current, BitrateMeasurement? previous,
        long targetBytes, long durationUs, long audioBps, int width, int height, double fps)
    {
        if (current.VideoBps <= 0 || current.Bytes <= 0 || targetBytes <= 0 || durationUs <= 0 || audioBps < 0 ||
            width < 2 || height < 2 || !double.IsFinite(fps) || fps < 0 ||
            previous is { VideoBps: <= 0 } or { Bytes: <= 0 })
            throw new ArgumentOutOfRangeException(nameof(current));

        decimal aim = decimal.Floor(targetBytes * .98m);
        decimal audioBytes = audioBps * (decimal)durationUs / 8_000_000;
        // Audio is fixed across attempts. Scaling total bytes would under-correct the video rate.
        decimal proposed = current.VideoBps * Math.Max(1, aim - audioBytes) / Math.Max(1, current.Bytes - audioBytes);
        if (previous is not null && previous.VideoBps != current.VideoBps)
        {
            decimal rateDelta = (decimal)current.VideoBps - previous.VideoBps;
            decimal sizeDelta = (decimal)current.Bytes - previous.Bytes;
            // A positive measured slope also absorbs fixed audio/mux overhead. Ignore flat/noisy or
            // non-monotonic observations instead of dividing by a tiny/negative response.
            if (Math.Sign(rateDelta) == Math.Sign(sizeDelta) && Math.Abs(sizeDelta) >= current.Bytes * .01m)
                proposed = current.VideoBps + (aim - current.Bytes) * rateDelta / sizeDelta;
        }

        decimal rate = fps == 0 ? 30m : (decimal)Math.Clamp(fps, 1, 120);
        decimal ceiling = Math.Clamp(width * (decimal)height * rate * .25m, 250_000m, 100_000_000m);
        bool increase = current.Bytes < aim;
        decimal lower = increase ? current.VideoBps : Math.Max(1, current.VideoBps * .05m);
        // A slight overshoot may need less than a 5% cut. Forcing that minimum would throw away
        // the measured slope and leave the final attempt well below the 95% utilization goal.
        decimal upper = increase ? Math.Max(current.VideoBps, Math.Min(ceiling, current.VideoBps * 2m)) : Math.Max(1, current.VideoBps - 1m);
        proposed = Math.Clamp(proposed, lower, upper);

        // If the two observations bracket the byte cap, keep the next rate strictly inside it.
        if (previous is not null && (current.Bytes <= targetBytes) != (previous.Bytes <= targetBytes))
        {
            long lowRate = Math.Min(current.VideoBps, previous.VideoBps), highRate = Math.Max(current.VideoBps, previous.VideoBps);
            if (highRate - lowRate > 1 &&
                (current.Bytes > previous.Bytes) == (current.VideoBps > previous.VideoBps))
                proposed = Math.Clamp(proposed, lowRate + 1m, highRate - 1m);
        }
        return Math.Max(1, (long)decimal.Floor(proposed));
    }

    public static int QualityValue(string encoder, QualityPreset quality) => (encoder, quality) switch
    {
        ("h264_nvenc", QualityPreset.Small) => 31, ("h264_nvenc", QualityPreset.Balanced) => 25, ("h264_nvenc", QualityPreset.High) => 19,
        ("hevc_nvenc", QualityPreset.Small) => 34, ("hevc_nvenc", QualityPreset.Balanced) => 28, ("hevc_nvenc", QualityPreset.High) => 22,
        ("libx264", QualityPreset.Small) => 29, ("libx264", QualityPreset.Balanced) => 23, ("libx264", QualityPreset.High) => 18,
        ("libx265", QualityPreset.Small) => 32, ("libx265", QualityPreset.Balanced) => 26, ("libx265", QualityPreset.High) => 20,
        _ => throw new ArgumentOutOfRangeException(nameof(encoder))
    };

    public static bool CanReuse(CompressRequest r, MediaProbeInfo info, long bytes)
    {
        var size = Dimensions(info, r.MaxHeight);
        string codec = r.Codec == VideoCodecChoice.H264 ? "h264" : "hevc";
        bool container = r.Container == ContainerChoice.Mp4 ? info.Format.Split(',').Contains("mp4") : info.Format.Split(',').Contains("matroska");
        return r.Mode == CompressMode.TargetSize && r.TargetBytes > 0 && bytes <= r.TargetBytes &&
            (r.StartUs ?? 0) == 0 && (r.EndUs ?? info.DurationUs) == info.DurationUs &&
            size == (info.Width, info.Height) && info.Rotation == 0 && !info.IsHdr && info.PixelFormat == "yuv420p" &&
            info.VideoCodec == codec && container && info.Streams.Where(s => s.Type == "audio").All(s => s.Codec == "aac");
    }

    public static string Seconds(long us) => (us / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);
}
