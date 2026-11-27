using System.Diagnostics;
using System.Globalization;
using NeveMedia.Application.Media;

namespace NeveMedia.Infrastructure.Media.Ffmpeg;

/// <summary>One parser per process; throttles reports to at most 10 Hz. Completion is published by the service after verification.</summary>
public sealed class FfmpegProgress(long durationUs, string stage, IProgress<MediaJobProgress>? progress, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly long origin = (timeProvider ?? TimeProvider.System).GetTimestamp();
    private TimeSpan last = TimeSpan.MinValue;
    private long processed;
    private string speed = "";
    public void Accept(string line)
    {
        int equals = line.IndexOf('=');
        if (equals < 0) return;
        string key = line[..equals], value = line[(equals + 1)..];
        if (key == "out_time_us" && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us)) processed = Math.Max(processed, Math.Max(0, us));
        if (key == "speed" && double.TryParse(value.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n >= 0) speed = value;
        if (key != "progress") return;
        var elapsed = time.GetElapsedTime(origin);
        if (last != TimeSpan.MinValue && elapsed - last < TimeSpan.FromMilliseconds(100)) return;
        last = elapsed;
        progress?.Report(new(durationUs > 0 ? Math.Clamp((double)processed / durationUs, 0, .99) : 0,
            processed, elapsed, speed.Length > 0 ? $"{stage} · {speed}" : stage));
    }
}
