using System.Text.Json;
using NeveMedia.Application.Media;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public sealed class FfmpegIntegrationTheoryAttribute : TheoryAttribute
{
    public FfmpegIntegrationTheoryAttribute()
    { if (Environment.GetEnvironmentVariable("NM_FFMPEG_TESTS") != "1") Skip = "Claude cần kiểm thật: đặt NM_FFMPEG_TESTS=1 và cung cấp ffmpeg/ffprobe trong Tools, cạnh exe hoặc PATH."; }
}
public sealed class FfmpegIntegrationFactAttribute : FactAttribute
{
    public FfmpegIntegrationFactAttribute()
    { if (Environment.GetEnvironmentVariable("NM_FFMPEG_TESTS") != "1") Skip = "Claude cần kiểm thật: đặt NM_FFMPEG_TESTS=1; sandbox không khởi chạy được ffmpeg/ffprobe."; }
}
public sealed class FfmpegSourceTheoryAttribute : TheoryAttribute
{
    public FfmpegSourceTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("NM_FFMPEG_TESTS") != "1" ||
            !File.Exists(Environment.GetEnvironmentVariable("NM_FFMPEG_SOURCE")))
            Skip = "Đặt NM_FFMPEG_TESTS=1 và NM_FFMPEG_SOURCE=<video thật> để đo dung lượng.";
    }
}

/// <summary>Real encoders, real PNG and ffprobe. Opt-in only; no fake runner or synthetic output bytes.</summary>
public class FfmpegIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [FfmpegIntegrationTheory]
    [InlineData(1_000_000)] [InlineData(2_000_000)]
    public async Task Compress_real_clip_meets_measured_byte_cap(long targetBytes)
    {
        using var f = await RealMediaFixture.CreateAsync();
        var result = await f.Service.CompressAsync(new(f.Source.Id, CompressMode.TargetSize, targetBytes,
            QualityPreset.Balanced, VideoCodecChoice.H264, ContainerChoice.Mp4, 480));
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet, result.Error); Assert.InRange(result.Attempts, 1, 3);
        long bytes = await f.ProbeBytesAsync(result.OutputPath!);
        Assert.Equal(new FileInfo(result.OutputPath!).Length, bytes); Assert.Equal(result.ActualBytes, bytes); Assert.InRange(bytes, 1, targetBytes);
        Assert.Equal(f.Source.Id, (await f.Storage.Get(result.OutputArtifactId!)).ParentId);
    }

    [FfmpegIntegrationTheory]
    [InlineData(false)] [InlineData(true)]
    public async Task Cut_real_clip_is_decodable_and_source_is_preserved(bool exact)
    {
        using var f = await RealMediaFixture.CreateAsync(); long sourceBytes = new FileInfo(f.Source.Path).Length;
        var result = await f.Service.CutAsync(new(f.Source.Id, 2_100_000, 5_100_000, exact));
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(f.Source.Path, result.OutputPath);
        await f.DecodeAsync(result.OutputPath!);
        var info = await f.ReadInfoAsync(result.OutputPath!);
        Assert.InRange(info.DurationUs, exact ? 2_900_000 : 1_000_000, exact ? 3_200_000 : 6_000_000);
        Assert.Equal(sourceBytes, new FileInfo(f.Source.Path).Length);
    }

    /// <summary>Opt-in with NM_FFMPEG_SOURCE=&lt;path to any real video&gt;: compresses a 90 s excerpt to the cap and records the measured numbers.</summary>
    [FfmpegSourceTheory]
    [InlineData(10_000_000, false)] [InlineData(20_000_000, false)]
    [InlineData(10_000_000, true)] [InlineData(20_000_000, true)]
    public async Task Compress_real_world_excerpt_reports_measured_accuracy(long targetBytes, bool h265)
    {
        string? input = Environment.GetEnvironmentVariable("NM_FFMPEG_SOURCE");
        Assert.True(File.Exists(input), "NM_FFMPEG_SOURCE phải trỏ đến video thật.");
        using var f = await RealMediaFixture.CreateAsync(input);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await f.Service.CompressAsync(new(f.Source.Id, CompressMode.TargetSize, targetBytes, QualityPreset.Balanced,
            h265 ? VideoCodecChoice.H265 : VideoCodecChoice.H264, ContainerChoice.Mp4, 720), cancellationToken: timeout.Token);
        sw.Stop();
        long bytes = result.OutputPath is null ? 0 : await f.ProbeBytesAsync(result.OutputPath);
        string line = $"{DateTime.Now:HH:mm:ss} target={targetBytes:N0} codec={(h265 ? "H265" : "H264")} succeeded={result.Succeeded} targetMet={result.TargetMet} " +
            $"attempts={result.Attempts} bytes={bytes:N0} ({(double)bytes / targetBytes:P1}) time={sw.Elapsed.TotalSeconds:N1}s err={result.Error}";
        output.WriteLine(line);
        foreach (var attempt in f.EncodingTrace) output.WriteLine($"encoder={attempt.Encoder} videoBps={attempt.Bitrate} bytes={attempt.Bytes} " +
            $"({(double)attempt.Bytes / targetBytes:P2}) time={attempt.Seconds:N2}s");
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet, line); Assert.InRange(result.Attempts, 1, 3);
        Assert.Equal(result.ActualBytes, bytes); Assert.Equal(new FileInfo(result.OutputPath!).Length, bytes);
        Assert.InRange(bytes, targetBytes * 95 / 100, targetBytes);
    }
    private static IReadOnlyList<NeveMedia.Application.Ai.SubtitleCue> RealCues() =>
    [
        new("c1", 500_000, 5_000_000, "Mô hình mới cải thiện hiệu suất đáng kể", "Tiếng Việt: Chúng tôi kiểm tra cài đặt trước.", "vi", 1, NeveMedia.Application.Ai.SubtitleCueStatus.Final),
        new("c2", 5_500_000, 9_000_000, "字幕全部在本地生成，不需要任何云服务。", "Phụ đề được tạo hoàn toàn trên máy.", "zh", 1, NeveMedia.Application.Ai.SubtitleCueStatus.Final)
    ];

    [FfmpegIntegrationTheory]
    [InlineData(ContainerChoice.Mkv)] [InlineData(ContainerChoice.Mp4)]
    public async Task SoftSubtitle_real_clip_has_subtitle_track_and_source_is_preserved(ContainerChoice container)
    {
        using var f = await RealMediaFixture.CreateAsync(); long sourceBytes = new FileInfo(f.Source.Path).Length;
        var result = await f.Service.AddSoftSubtitleAsync(new(f.Source.Id, RealCues(), SubtitleTextMode.Bilingual, container));
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(f.Source.Path, result.OutputPath);
        await f.DecodeAsync(result.OutputPath!);
        var info = await f.ReadInfoAsync(result.OutputPath!);
        Assert.Contains(info.Streams, s => s.Type == "subtitle");
        Assert.Contains(info.Streams, s => s.Type == "video"); Assert.Contains(info.Streams, s => s.Type == "audio");
        Assert.Equal(sourceBytes, new FileInfo(f.Source.Path).Length);
        Assert.Equal(f.Source.Id, (await f.Storage.Get(result.OutputArtifactId!)).ParentId);
    }

    // The synthetic clip (no NM_FFMPEG_SOURCE) is 12 s with a keyframe every 2 s, so a fast cut from 5 s must snap to 4 s.
    [FfmpegIntegrationTheory]
    [InlineData(ContainerChoice.Mkv, false)] [InlineData(ContainerChoice.Mp4, false)]
    [InlineData(ContainerChoice.Mkv, true)] [InlineData(ContainerChoice.Mp4, true)]
    public async Task SoftSubtitle_real_clip_segment_remaps_cues_to_the_actual_cut(ContainerChoice container, bool exact)
    {
        using var f = await RealMediaFixture.CreateAsync(); long sourceBytes = new FileInfo(f.Source.Path).Length;
        NeveMedia.Application.Ai.SubtitleCue Cue(string id, long start, long end, string text) =>
            new(id, start, end, text, null, "en", 1, NeveMedia.Application.Ai.SubtitleCueStatus.Final);
        var cues = new[] { Cue("a", 500_000, 5_000_000, "first cue"), Cue("b", 5_500_000, 9_000_000, "second cue"), Cue("c", 10_000_000, 11_000_000, "outside cue") };
        var result = await f.Service.AddSoftSubtitleAsync(new(f.Source.Id, cues, SubtitleTextMode.Source, container,
            StartUs: 5_000_000, EndUs: 9_000_000, Exact: exact));
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(f.Source.Path, result.OutputPath);
        await f.DecodeAsync(result.OutputPath!);
        var info = await f.ReadInfoAsync(result.OutputPath!);
        Assert.Contains(info.Streams, s => s.Type == "subtitle"); Assert.Contains(info.Streams, s => s.Type == "video");
        Assert.Equal(sourceBytes, new FileInfo(f.Source.Path).Length);
        var track = SrtCues(await f.ReadSubtitleSrtAsync(result.OutputPath!));
        output.WriteLine($"exact={exact} {container} duration={info.DurationUs / 1e6:N2}s cues=" + string.Join(" | ", track.Select(c => $"{c.Start / 1e6:N2}-{c.End / 1e6:N2} {c.Text}")) + " note=" + result.Error);
        Assert.DoesNotContain(track, c => c.Text.Contains("outside"));
        if (exact)
        {
            // 5 s..9 s re-encoded: cue "a" ends exactly at the start, so only "b" remains, 0.5..4.0 s.
            Assert.InRange(info.DurationUs, 3_800_000, 4_300_000);
            var only = Assert.Single(track); Assert.Equal("second cue", only.Text);
            Assert.InRange(only.Start, 400_000, 650_000); Assert.InRange(only.End, 3_850_000, 4_150_000);
        }
        else
        {
            // Fast cut starts at the keyframe at 4 s: duration ~5 s, "a" 0..1 s, "b" 1.5..5 s relative to the real start.
            Assert.InRange(info.DurationUs, 4_700_000, 5_400_000);
            Assert.Equal(2, track.Count);
            Assert.InRange(track[0].Start, 0, 150_000); Assert.InRange(track[0].End, 850_000, 1_150_000);
            Assert.InRange(track[1].Start, 1_350_000, 1_650_000); Assert.InRange(track[1].End, 4_800_000, 5_200_000);
            Assert.Contains("keyframe", result.Error ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static List<(long Start, long End, string Text)> SrtCues(string srt)
    {
        var list = new List<(long, long, string)>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(srt,
            @"(\d+):(\d\d):(\d\d)[,.](\d{3}) --> (\d+):(\d\d):(\d\d)[,.](\d{3})\r?\n(.*?)(?:\r?\n\r?\n|\r?\n?$)", System.Text.RegularExpressions.RegexOptions.Singleline))
        {
            long At(int i) => (((long.Parse(m.Groups[i].Value) * 60 + long.Parse(m.Groups[i + 1].Value)) * 60 + long.Parse(m.Groups[i + 2].Value)) * 1000 + long.Parse(m.Groups[i + 3].Value)) * 1000;
            list.Add((At(1), At(5), m.Groups[9].Value.Trim()));
        }
        return list;
    }
    [FfmpegIntegrationFact]
    public async Task BurnIn_real_clip_renders_vietnamese_and_cjk_into_frames()
    {
        using var f = await RealMediaFixture.CreateAsync(); long sourceBytes = new FileInfo(f.Source.Path).Length;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await f.Service.BurnInAsync(new(f.Source.Id, RealCues(), SubtitleTextMode.Bilingual, new(), VideoCodecChoice.H264, ContainerChoice.Mp4));
        sw.Stop();
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(f.Source.Path, result.OutputPath);
        await f.DecodeAsync(result.OutputPath!);
        var info = await f.ReadInfoAsync(result.OutputPath!);
        Assert.InRange(info.DurationUs, 11_000_000, 13_000_000);
        Assert.Equal(sourceBytes, new FileInfo(f.Source.Path).Length);
        string dir = Path.Combine(f.Storage.DirectoryPath, "frames tiếng Việt 測試"); Directory.CreateDirectory(dir);
        await f.Service.SnapshotAsync(f.Source.Id, 2_000_000, Path.Combine(dir, "burn-before.png"));
        string outId = result.OutputArtifactId!;
        await f.Service.SnapshotAsync(outId, 2_000_000, Path.Combine(dir, "burn-after-vi.png"));
        await f.Service.SnapshotAsync(outId, 7_000_000, Path.Combine(dir, "burn-after-zh.png"));
        output.WriteLine($"burn-in ok time={sw.Elapsed.TotalSeconds:N1}s bytes={result.ActualBytes:N0}");
        Assert.NotEqual(new FileInfo(Path.Combine(dir, "burn-before.png")).Length, new FileInfo(Path.Combine(dir, "burn-after-vi.png")).Length);
    }

    [FfmpegIntegrationFact]
    public async Task Snapshot_real_clip_writes_valid_png_at_requested_frame()
    {
        using var f = await RealMediaFixture.CreateAsync(); string destination = Path.Combine(f.Storage.DirectoryPath, "frame tiếng Việt.png");
        Assert.Equal(destination, await f.Service.SnapshotAsync(f.Source.Id, 2_000_000, destination));
        byte[] signature = new byte[8]; using (var stream = File.OpenRead(destination)) stream.ReadExactly(signature);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, signature);
        Assert.Equal("png", (await f.ReadInfoAsync(destination)).VideoCodec); await f.DecodeAsync(destination);
    }

    internal sealed class RealMediaFixture : IDisposable
    {
        public StorageFixture Storage { get; } = new();
        public MediaArtifact Source { get; private set; } = null!;
        public IMediaToolsService Service { get; private set; } = null!;
        public List<(string Encoder, long Bitrate, long Bytes, double Seconds)> EncodingTrace { get; } = [];
        private object tools = null!, runner = null!;
        private string Tool(string key) => (string)tools.GetType().GetProperty(key)!.GetValue(tools)!;
        public static async Task<RealMediaFixture> CreateAsync(string? realInput = null)
        {
            var fixture = new RealMediaFixture();
            try
            {
                fixture.tools = MediaRuntime.Call(MediaRuntime.New("FfmpegLocator",
                    Environment.GetEnvironmentVariable("NM_FFMPEG_DIRECTORY") ?? AppContext.BaseDirectory, null, null), "Locate")!;
                fixture.runner = MediaRuntime.New("ProcessRunner");
                string path = Path.Combine(fixture.Storage.DirectoryPath, "clip mẫu có tiếng.mp4");
                if (realInput is not null)
                {
                    var inputInfo = await fixture.ReadInfoAsync(realInput);
                    long start = inputInfo.DurationUs >= 690_000_000 ? 600_000_000 : 0;
                    // Normalize only the benchmark fixture to 30 fps; production keeps the source frame rate.
                    // Re-encoding also avoids damaged/non-keyframe starts from stream-copy excerpts.
                    await fixture.RunAsync(fixture.Tool("FfmpegPath"), ["-hide_banner", "-nostdin", "-n", "-v", "error",
                        "-ss", MediaEncodingPolicy.Seconds(start), "-t", "90", "-i", realInput,
                        "-vf", "fps=30", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "16",
                        "-c:a", "copy", "-movflags", "+faststart", path]);
                }
                else
                await fixture.RunAsync(fixture.Tool("FfmpegPath"), ["-hide_banner", "-nostdin", "-n", "-v", "error",
                    "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                    "-t", "12", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "14", "-pix_fmt", "yuv420p", "-g", "60",
                    "-c:a", "aac", "-b:a", "96k", "-movflags", "+faststart", path]);
                var info = await fixture.ReadInfoAsync(path);
                fixture.Source = new(EntityId.New(), 1, path, ArtifactOwnership.ImportedReference, fixture.Storage.Clock.UtcNow, ArtifactState.Ready)
                { Bytes = new FileInfo(path).Length, DurationUs = info.DurationUs, Streams = info.Streams, IntegrityStatus = IntegrityStatus.Verified };
                await fixture.Storage.Save(fixture.Source);
                fixture.Service = MediaRuntime.Service(fixture.Storage, MediaRuntime.FakeRunner(fixture.TraceAsync), tools: fixture.tools);
                return fixture;
            }
            catch { fixture.Dispose(); throw; }
        }
        // Instrument the real runner; no command result or output bytes are simulated.
        private async Task<object> TraceAsync(MediaProcessCall call, Action<string>? stdout, CancellationToken ct)
        {
            // Preserve job-relative ASS lookup as well as arguments when decorating the real runner.
            var command = call.ToCommand();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var task = (Task)MediaRuntime.Call(runner, "RunAsync", command, stdout, ct)!;
            await task;
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            if (call.Value("-b:v") is { } bitrate && call.Arguments[^1].EndsWith(".partial", StringComparison.Ordinal))
                EncodingTrace.Add((call.Value("-c:v")!, long.Parse(bitrate, System.Globalization.CultureInfo.InvariantCulture),
                    File.Exists(call.Arguments[^1]) ? new FileInfo(call.Arguments[^1]).Length : 0, sw.Elapsed.TotalSeconds));
            return result;
        }
        private async Task<string> RunAsync(string executable, IReadOnlyList<string> args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var command = MediaRuntime.New("ProcessCommand", executable, args, true);
            var task = (Task)MediaRuntime.Call(runner, "RunAsync", command, null, timeout.Token)!;
            await task;
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            int code = (int)result.GetType().GetProperty("ExitCode")!.GetValue(result)!;
            string stdout = (string)result.GetType().GetProperty("StandardOutput")!.GetValue(result)!;
            Assert.True(code == 0, (string)result.GetType().GetProperty("StandardError")!.GetValue(result)!);
            return stdout;
        }
        public async Task<MediaProbeInfo> ReadInfoAsync(string path) => MediaRuntime.Static<MediaProbeInfo>("Ffprobe", "Parse",
            await RunAsync(Tool("FfprobePath"), ["-v", "error", "-show_streams", "-show_format", "-of", "json", path]));
        public async Task<long> ProbeBytesAsync(string path)
        {
            using var json = JsonDocument.Parse(await RunAsync(Tool("FfprobePath"), ["-v", "error", "-show_entries", "format=size", "-of", "json", path]));
            await DecodeAsync(path);
            return long.Parse(json.RootElement.GetProperty("format").GetProperty("size").GetString()!);
        }
        public async Task DecodeAsync(string path) => await RunAsync(Tool("FfmpegPath"), ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-i", path, "-f", "null", "-"]);
        public async Task<string> ReadSubtitleSrtAsync(string path) => await RunAsync(Tool("FfmpegPath"), ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-map", "0:s:0", "-f", "srt", "-"]);
        public void Dispose() => Storage.Dispose();
    }
}
