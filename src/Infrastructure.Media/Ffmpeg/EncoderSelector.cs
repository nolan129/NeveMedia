using NeveMedia.Application.Media;

namespace NeveMedia.Infrastructure.Media.Ffmpeg;

public sealed class EncoderSelector(FfmpegTools tools, IProcessRunner runner)
{
    public async Task<string> SelectAsync(VideoCodecChoice codec, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(codec)) throw new ArgumentOutOfRangeException(nameof(codec));
        var listing = await runner.RunAsync(new(tools.FfmpegPath, ["-hide_banner", "-encoders"]), cancellationToken: ct);
        if (listing.ExitCode != 0) throw new IOException($"Không liệt kê được encoder: {listing.StandardError}");
        var available = (listing.StandardOutput + "\n" + listing.StandardError).Split('\n')
            .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length >= 2).Select(p => p[1]).ToHashSet(StringComparer.Ordinal);
        string[] candidates = codec == VideoCodecChoice.H264 ? ["h264_nvenc", "libx264"] : ["hevc_nvenc", "libx265"];
        var failures = new List<string>();
        foreach (string encoder in candidates.Where(available.Contains))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var test = await runner.RunAsync(new(tools.FfmpegPath,
                    [/* NVENC rejects frames below ~145x49 (HEVC more): probe at 256x256 or it silently falls back to the slow CPU encoder */ "-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:r=30",
                     "-frames:v", "2", "-an", "-pix_fmt", "yuv420p", "-c:v", encoder, "-f", "null", "-"]), cancellationToken: timeout.Token);
                if (test.ExitCode == 0) return encoder;
                failures.Add($"{encoder}: {test.StandardError}");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { failures.Add($"{encoder}: khởi tạo quá 15 giây"); }
        }
        throw new IOException($"Không có encoder khả dụng cho {codec}. {string.Join("; ", failures)}");
    }
}
