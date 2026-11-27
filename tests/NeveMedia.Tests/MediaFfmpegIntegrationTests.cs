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

/// <summary>Real encoders, real PNG and ffprobe. Opt-in only; no fake runner or synthetic output bytes.</summary>
public class FfmpegIntegrationTests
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
    [FfmpegIntegrationTheory]
    [InlineData(10_000_000, false)] [InlineData(20_000_000, false)] [InlineData(10_000_000, true)]
    public async Task Compress_real_world_excerpt_reports_measured_accuracy(long targetBytes, bool h265)
    {
        string? input = Environment.GetEnvironmentVariable("NM_FFMPEG_SOURCE");
        if (string.IsNullOrWhiteSpace(input) || !File.Exists(input)) return;      // not requested
        using var f = await RealMediaFixture.CreateAsync(input);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await f.Service.CompressAsync(new(f.Source.Id, CompressMode.TargetSize, targetBytes, QualityPreset.Balanced,
            h265 ? VideoCodecChoice.H265 : VideoCodecChoice.H264, ContainerChoice.Mp4, 720));
        sw.Stop();
        long bytes = result.OutputPath is null ? 0 : await f.ProbeBytesAsync(result.OutputPath);
        string line = $"{DateTime.Now:HH:mm:ss} target={targetBytes:N0} codec={(h265 ? "H265" : "H264")} succeeded={result.Succeeded} targetMet={result.TargetMet} " +
            $"attempts={result.Attempts} bytes={bytes:N0} ({(double)bytes / targetBytes:P1}) time={sw.Elapsed.TotalSeconds:N1}s err={result.Error}";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "claude", "ff-exp", "real-results.txt"), line + Environment.NewLine);
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet, line); Assert.InRange(bytes, 1, targetBytes);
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

    private sealed class RealMediaFixture : IDisposable
    {
        public StorageFixture Storage { get; } = new();
        public MediaArtifact Source { get; private set; } = null!;
        public IMediaToolsService Service { get; private set; } = null!;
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
                    await fixture.RunAsync(fixture.Tool("FfmpegPath"), ["-hide_banner", "-nostdin", "-n", "-v", "error", "-ss", "600", "-t", "90",
                        "-i", realInput, "-c", "copy", "-movflags", "+faststart", path]);
                else
                await fixture.RunAsync(fixture.Tool("FfmpegPath"), ["-hide_banner", "-nostdin", "-n", "-v", "error",
                    "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                    "-t", "12", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "14", "-pix_fmt", "yuv420p", "-g", "60",
                    "-c:a", "aac", "-b:a", "96k", "-movflags", "+faststart", path]);
                var info = await fixture.ReadInfoAsync(path);
                fixture.Source = new(EntityId.New(), 1, path, ArtifactOwnership.ImportedReference, fixture.Storage.Clock.UtcNow, ArtifactState.Ready)
                { Bytes = new FileInfo(path).Length, DurationUs = info.DurationUs, Streams = info.Streams, IntegrityStatus = IntegrityStatus.Verified };
                await fixture.Storage.Save(fixture.Source);
                fixture.Service = MediaRuntime.Service(fixture.Storage, fixture.runner, tools: fixture.tools);
                return fixture;
            }
            catch { fixture.Dispose(); throw; }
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
        public void Dispose() => Storage.Dispose();
    }
}
