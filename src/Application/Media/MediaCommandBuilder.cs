using System.Globalization;

namespace NeveMedia.Application.Media;

/// <summary>Returns argument tokens, never shell text. Output muxers are explicit for .partial files.</summary>
public static class MediaCommandBuilder
{
    public static IReadOnlyList<string> RecordingGif(string input, string output, MediaProbeInfo info, long startUs, long endUs)
    {
        long duration = MediaEncodingPolicy.Duration(info, startUs, endUs);
        var args = Common();
        // Accurate input seeking decodes/discards up to the requested frame when transcoding.
        // Bound the input too: palettegen must see EOF at the trim end, rather than buffering the remaining recording.
        args.AddRange(["-ss", MediaEncodingPolicy.Seconds(startUs), "-t", MediaEncodingPolicy.Seconds(duration), "-i", input,
            // Per-frame palettes keep the filter's buffering bounded even for an hour-long recording.
            "-filter_complex", "[0:V:0]fps=25/2,scale=w='min(960,iw)':h=-1:flags=lanczos,setsar=1,split[a][b];[a]palettegen=stats_mode=single[p];[b][p]paletteuse=new=1:dither=sierra2_4a[v]",
            "-map", "[v]", "-an", "-sn", "-dn", "-loop", "0", "-f", "gif", output]);
        return args;
    }

    public static IReadOnlyList<string> SoftSubtitle(string input, string output, string srt,
        ContainerChoice container, string language = "vie", bool preserveTimestamps = false)
    {
        SubtitleMediaPolicy.ValidateLanguage(language);
        var args = Common();
        if (preserveTimestamps) args.AddRange(["-copyts", "-avoid_negative_ts", "disabled"]);
        args.AddRange(["-i", input, "-i", srt, "-map", "0:V", "-map", "0:a?", "-map", "1:s:0",
            "-c:v", "copy", "-c:a", "copy", "-c:s", container == ContainerChoice.Mp4 ? "mov_text" : "srt",
            "-metadata:s:s:0", "language=" + language, "-metadata:s:s:0", "title=Phụ đề", "-disposition:s:0", "default"]);
        Finish(args, output, container);
        return args;
    }

    /// <summary>Fast start must be a probed keyframe. The caller measures its output PTS before remapping cues.</summary>
    public static IReadOnlyList<string> SoftSubtitleSegment(string input, string output, MediaProbeInfo info,
        ContainerChoice container, long startUs, long endUs, bool exact, string encoder = "libx264")
    {
        _ = MediaEncodingPolicy.Duration(info, startUs, endUs);
        var args = exact
            ? Encode(input, output, info, encoder, container, QualityPreset.Balanced, startUs: startUs, endUs: endUs).ToList()
            : FastCut(input, output, startUs, endUs, container).ToList();
        if (exact)
        {
            // Keep presentation zero at the requested frame, including MKV with AAC encoder delay.
            args.InsertRange(args.Count - 1, ["-avoid_negative_ts", "disabled"]);
        }
        else
        {
            args[args.IndexOf("0:V:0")] = "0:V";
            args[args.IndexOf("0:a:0?")] = "0:a?";
        }
        return args;
    }

    /// <summary>The caller must set the managed job directory as WorkingDirectory.</summary>
    public static IReadOnlyList<string> BurnIn(string input, string output, MediaProbeInfo info, string encoder,
        ContainerChoice container, QualityPreset quality, string assFileName, string fontsDirectory,
        int? maxHeight = null, long? startUs = null, long? endUs = null)
    {
        if (string.IsNullOrEmpty(assFileName) || !assFileName.EndsWith(".ass", StringComparison.Ordinal) ||
            !assFileName.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new ArgumentException("Tên file ASS tạm không hợp lệ.");
        var args = Encode(input, output, info, encoder, container, quality, maxHeight, startUs: startUs, endUs: endUs).ToList();
        int filter = args.IndexOf("-vf") + 1;
        // Encode normalizes rotation, even dimensions and sample aspect ratio. Render after scaling.
        args[filter] += ",subtitles=filename=" + assFileName + ":fontsdir=" + EscapeFilterValue(fontsDirectory);
        if (info.HasAudio && info.Streams.First(s => s.Type == "audio").Codec == "aac")
        {
            args[args.IndexOf("-c:a") + 1] = "copy";
            int bitrate = args.IndexOf("-b:a");
            args.RemoveRange(bitrate, 2);
        }
        return args;
    }

    /// <summary>Escape both libavfilter option-value and filtergraph layers; ArgumentList adds no shell layer.</summary>
    public static string EscapeFilterValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            throw new ArgumentException("Thư mục font không hợp lệ.");
        string option = string.Concat(value.Select(c => c is '\\' or '\'' or ':' or ' ' ? "\\" + c : c.ToString()));
        return string.Concat(option.Select(c => c is '\\' or '\'' or '[' or ']' or ',' or ';' or ' ' ? "\\" + c : c.ToString()));
    }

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
        // HEVC p4 severely underspends CBR on low-motion screen recordings, even with a lower
        // qmin or multipass. p1 responds to the byte-budget feedback on both static and moving
        // content. Keep quality-mode HEVC and every H.264 command on their existing presets.
        args.AddRange(["-preset", encoder == "hevc_nvenc" && videoBps is not null ? "p1" : nvenc ? "p4" : "medium"]);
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
