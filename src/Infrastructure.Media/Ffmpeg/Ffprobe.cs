using System.Globalization;
using System.Text.Json;
using NeveMedia.Application.Media;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Media.Ffmpeg;

public sealed class Ffprobe(FfmpegTools tools, IProcessRunner runner)
{
    public async Task<MediaProbeInfo> ReadAsync(string path, CancellationToken ct = default)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new FileNotFoundException("Không tìm thấy file media.", path);
        var result = await runner.RunAsync(new(tools.FfprobePath,
            ["-v", "error", "-show_format", "-show_streams", "-of", "json", path]), cancellationToken: ct);
        if (result.ExitCode != 0) throw new InvalidDataException($"ffprobe không đọc được media: {result.StandardError}");
        return Parse(result.StandardOutput);
    }

    public static MediaProbeInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var streams = root.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => Text(s, "codec_type") == "video" &&
            !(s.TryGetProperty("disposition", out var disposition) && Number(disposition, "attached_pic") == 1));
        if (video.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("Media không có video.");
        root.TryGetProperty("format", out var format);
        decimal duration = Number(format, "duration");
        if (duration <= 0) duration = Number(video, "duration");
        int width = checked((int)Number(video, "width")), height = checked((int)Number(video, "height"));
        if (width < 2 || height < 2) throw new InvalidDataException("Kích thước video không hợp lệ.");
        int rotation = 0;
        if (video.TryGetProperty("tags", out var tags)) rotation = (int)Number(tags, "rotate");
        if (video.TryGetProperty("side_data_list", out var sides))
            foreach (var side in sides.EnumerateArray()) if (side.TryGetProperty("rotation", out _)) rotation = (int)Number(side, "rotation");
        string rate = Text(video, "avg_frame_rate");
        double fps = Rational(rate);
        if (fps == 0) fps = Rational(Text(video, "r_frame_rate"));
        var audio = streams.FirstOrDefault(s => Text(s, "codec_type") == "audio");
        bool hdr = Text(video, "color_transfer") is "smpte2084" or "arib-std-b67";
        var info = streams.Where(s => Text(s, "codec_type") is "video" or "audio" or "subtitle").Select(s =>
            new MediaStreamInfo(Text(s, "codec_type"), Text(s, "codec_name"),
                NullableInt(s, "width"), NullableInt(s, "height"), NullableInt(s, "sample_rate"))).ToArray();
        return new(checked((long)decimal.Floor(Math.Max(0, duration) * 1_000_000)), width, height, fps,
            rotation % 360, checked((long)Number(format, "bit_rate")), checked((long)Number(audio, "bit_rate")),
            Text(video, "codec_name"), Text(video, "pix_fmt"), Text(format, "format_name"), info, hdr);
    }

    // Keyframes are queried only for the bounded seek window of a fast cut, never for the whole input.
    public async Task<long?> PreviousKeyframeAsync(string path, long positionUs, CancellationToken ct)
    {
        long start = Math.Max(0, positionUs - 30_000_000);
        var result = await runner.RunAsync(new(tools.FfprobePath,
            ["-v", "error", "-select_streams", "V:0", "-skip_frame", "nokey", "-read_intervals",
             $"{MediaEncodingPolicy.Seconds(start)}%{MediaEncodingPolicy.Seconds(positionUs + 1)}",
             "-show_frames", "-show_entries", "frame=best_effort_timestamp_time", "-of", "json", path]), cancellationToken: ct);
        if (result.ExitCode != 0) return null;
        using var doc = JsonDocument.Parse(result.StandardOutput);
        if (!doc.RootElement.TryGetProperty("frames", out var frames)) return null;
        return frames.EnumerateArray().Select(f => (long?)checked((long)(Number(f, "best_effort_timestamp_time") * 1_000_000)))
            .Where(t => t >= 0 && t <= positionUs).DefaultIfEmpty(null).Max();
    }

    private static string Text(JsonElement node, string key) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value.ToString() : "";
    private static decimal Number(JsonElement node, string key) => decimal.TryParse(Text(node, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;
    private static int? NullableInt(JsonElement node, string key) => Number(node, key) is > 0 and var n ? checked((int)n) : null;
    private static double Rational(string text)
    {
        var parts = text.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n) || n < 0) return 0;
        if (parts.Length == 1) return n;
        return double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 && double.IsFinite(d) && double.IsFinite(n / d) ? n / d : 0;
    }
}
