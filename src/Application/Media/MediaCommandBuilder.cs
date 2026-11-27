using System.Globalization;

namespace NeveMedia.Application.Media;

/// <summary>Returns argument tokens, never shell text. Output muxers are explicit for .partial files.</summary>
public static class MediaCommandBuilder
{
    private static List<string> Common() => ["-hide_banner", "-nostdin", "-n", "-loglevel", "error", "-progress", "pipe:1", "-stats_period", "0.1"];
    public static IReadOnlyList<string> Encode(string input, string output, MediaProbeInfo info, string encoder,
        ContainerChoice container, QualityPreset quality, int? maxHeight = null, long? videoBps = null, long? startUs = null, long? endUs = null)
    {
        long duration = MediaEncodingPolicy.Duration(info, startUs, endUs);
        var args = Common();
        if (startUs is > 0) args.AddRange(["-ss", MediaEncodingPolicy.Seconds(startUs.Value)]);
        args.AddRange(["-i", input, "-t", MediaEncodingPolicy.Seconds(duration), "-map", "0:V:0", "-map", "0:a:0?", "-sn", "-dn"]);
        var (w, h) = MediaEncodingPolicy.Dimensions(info, maxHeight);
        args.AddRange(["-vf", $"scale={w}:{h},setsar=1", "-pix_fmt", "yuv420p", "-c:v", encoder]);
        bool nvenc = encoder.EndsWith("_nvenc", StringComparison.Ordinal);
        args.AddRange(["-preset", nvenc ? "p4" : "medium"]);
        if (videoBps is { } bitrate)
        {
            if (bitrate <= 0) throw new ArgumentOutOfRangeException(nameof(videoBps));
            if (nvenc)
                args.AddRange(["-rc", "cbr", "-b:v", Number(bitrate), "-bufsize", Number(bitrate)]);
            else
                args.AddRange(["-b:v", Number(bitrate), "-maxrate", Number(checked((long)(bitrate * 1.15m))), "-bufsize", Number(checked(bitrate * 2))]);
        }
        else
        {
            if (nvenc) args.AddRange(["-rc", "vbr", "-b:v", "0"]);
            args.AddRange([nvenc ? "-cq" : "-crf", Number(MediaEncodingPolicy.QualityValue(encoder, quality))]);
        }
        if (info.HasAudio) args.AddRange(["-c:a", "aac", "-b:a", Number(MediaEncodingPolicy.AudioBps(info))]);
        else args.Add("-an");
        args.AddRange(["-map_metadata", "-1", "-metadata:s:v:0", "rotate=0"]);
        if (encoder is "libx265" or "hevc_nvenc" && container == ContainerChoice.Mp4) args.AddRange(["-tag:v", "hvc1"]);
        Finish(args, output, container);
        return args;
    }

    public static IReadOnlyList<string> FastCut(string input, string output, long startUs, long endUs, ContainerChoice container)
    {
        if (startUs < 0 || endUs <= startUs) throw new ArgumentOutOfRangeException(nameof(startUs));
        var args = Common();
        args.AddRange(["-ss", MediaEncodingPolicy.Seconds(startUs), "-to", MediaEncodingPolicy.Seconds(endUs), "-i", input,
            "-map", "0:V:0", "-map", "0:a:0?", "-c", "copy", "-avoid_negative_ts", "make_zero"]);
        Finish(args, output, container);
        return args;
    }

    public static IReadOnlyList<string> Snapshot(string input, string output, long positionUs)
    {
        if (positionUs < 0) throw new ArgumentOutOfRangeException(nameof(positionUs));
        var args = Common();
        args.AddRange(["-ss", MediaEncodingPolicy.Seconds(positionUs), "-i", input, "-map", "0:V:0", "-frames:v", "1",
            "-c:v", "png", "-f", "image2", "-update", "1", output]);
        return args;
    }

    private static void Finish(List<string> args, string output, ContainerChoice container)
    {
        if (!Enum.IsDefined(container)) throw new ArgumentOutOfRangeException(nameof(container));
        if (container == ContainerChoice.Mp4) args.AddRange(["-movflags", "+faststart"]);
        args.AddRange(["-f", container == ContainerChoice.Mp4 ? "mp4" : "matroska", output]);
    }
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
