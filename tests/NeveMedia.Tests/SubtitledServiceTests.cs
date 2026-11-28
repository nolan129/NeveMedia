using System.Globalization;
using System.Reflection;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;
using NeveMedia.Domain;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Tests;

public class SubtitledServiceTests
{
    [Theory]
    [InlineData(false, ContainerChoice.Mkv)] [InlineData(false, ContainerChoice.Mp4)]
    [InlineData(true, ContainerChoice.Mkv)] [InlineData(true, ContainerChoice.Mp4)]
    public async Task Success_publishes_new_verified_child_retained_24_hours_and_preserves_shared_source(bool burn, ContainerChoice container)
    {
        using var f = new SubtitledFixture(); var source = await f.Source();
        var reports = new SubtitledProgress();
        string before = JsonSerializer.Serialize(source); byte[] bytes = await File.ReadAllBytesAsync(source.Path);
        var result = await f.Run(source.Id, burn, container, reports);
        Assert.True(result.Succeeded, result.Error); Assert.Equal(1, result.Attempts);
        Assert.NotEqual(source.Id, result.OutputArtifactId); Assert.NotEqual(source.Path, result.OutputPath);
        var output = await f.Storage.Get(result.OutputArtifactId!);
        Assert.Equal(source.Id, output.ParentId); Assert.Equal(ArtifactState.Ready, output.State);
        Assert.Equal(ArtifactOwnership.ManagedTemporary, output.Ownership); Assert.Equal(IntegrityStatus.Verified, output.IntegrityStatus);
        Assert.Equal(f.Storage.Clock.UtcNow.AddHours(24), output.RetainUntilUtc);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Storage.Get(source.Id)));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source.Path));
        Assert.Equal(source.Path, Assert.Single(f.Storage.Clipboard.Paths));
        Assert.Equal(new FileInfo(result.OutputPath!).Length, result.ActualBytes);
        Assert.Contains(reports.Values, p => p.Fraction is > 0 and < 1); Assert.Equal(1, reports.Values[^1].Fraction);
        AssertNoTemporaryFiles(f);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        if (!burn && container == ContainerChoice.Mp4) Assert.Contains("không hiển thị ở mọi trình phát", result.Error);
        if (burn)
        {
            Assert.Equal(Path.GetDirectoryName(result.OutputPath), f.EncodeCall!.WorkingDirectory);
            Assert.StartsWith(f.Storage.Root, f.EncodeCall.WorkingDirectory);
            Assert.DoesNotContain(Path.GetDirectoryName(source.Path)!, f.EncodeCall.WorkingDirectory!);
            Assert.Contains("subtitles=filename=subtitles.ass", f.EncodeCall.Value("-vf"));
        }
        else Assert.Null(f.EncodeCall!.WorkingDirectory);
    }

    [Theory]
    [InlineData(true, "h264_nvenc")] [InlineData(false, "libx264")]
    public async Task Burn_uses_encoder_selector_and_offsets_clipped_cues_before_render(bool nvenc, string encoder)
    {
        using var f = new SubtitledFixture { NvencWorks = nvenc }; var source = await f.Source();
        SubtitleCue[] cues = [SubtitledWriterTests.Cue(start: 0, end: 3_000_000),
            SubtitledWriterTests.Cue(start: 4_000_000, end: 20_000_000, id: "tail")];
        var result = await f.Service.BurnInAsync(new(source.Id, cues, SubtitleTextMode.Bilingual, new(), VideoCodecChoice.H264,
            ContainerChoice.Mp4, 720, 2_000_000, 5_000_000));
        Assert.True(result.Succeeded, result.Error); Assert.Equal(encoder, f.EncodeCall!.Value("-c:v"));
        Assert.Contains("PlayResY: 720", f.SubtitleText);
        Assert.Contains("Dialogue: 0,0:00:00.00,0:00:01.00", f.SubtitleText);
        Assert.Contains("Dialogue: 0,0:00:02.00,0:00:03.00", f.SubtitleText);
        Assert.Contains("Bản dịch\\NGốc 中文", f.SubtitleText); AssertNoTemporaryFiles(f);
    }

    [Theory]
    [InlineData(SubtitleTextMode.Source, "Gốc 中文\n")]
    [InlineData(SubtitleTextMode.Translation, "Bản dịch\n")]
    [InlineData(SubtitleTextMode.Bilingual, "Bản dịch\nGốc 中文\n")]
    public async Task Soft_srt_uses_exporter_with_requested_text_and_clamps_source_duration(SubtitleTextMode mode, string expected)
    {
        using var f = new SubtitledFixture(); var source = await f.Source();
        var result = await f.Service.AddSoftSubtitleAsync(new(source.Id, [SubtitledWriterTests.Cue(end: 20_000_000)], mode, ContainerChoice.Mkv));
        Assert.True(result.Succeeded, result.Error); Assert.Contains("00:00:00,000 --> 00:00:10,000", f.SubtitleText);
        Assert.Contains(expected, f.SubtitleText); Assert.Equal("copy", f.EncodeCall!.Value("-c:v"));
        Assert.DoesNotContain(f.Calls, c => c.Arguments.Contains("-encoders"));
    }

    [Fact]
    public async Task Soft_keeps_multiple_video_audio_tracks_when_input_streams_are_interleaved()
    {
        using var f = new SubtitledFixture();
        f.Info = f.Info with { Streams = [new("video", "h264"), new("audio", "aac"), new("video", "h264"), new("audio", "opus")] };
        var source = await f.Source(); var result = await f.Run(source.Id, false, ContainerChoice.Mkv);
        Assert.True(result.Succeeded, result.Error);
        var output = await f.Storage.Get(result.OutputArtifactId!);
        Assert.Equal(2, output.Streams.Count(s => s.Type == "video")); Assert.Equal(2, output.Streams.Count(s => s.Type == "audio"));
        Assert.Contains(output.Streams, s => s.Type == "audio" && s.Codec == "opus");
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Cancellation_removes_output_and_subtitle_file_and_releases_leases_reservation(bool burn)
    {
        using var f = new SubtitledFixture(); var source = await f.Source(); using var cancel = new CancellationTokenSource();
        f.OnEncode = () => cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Run(source.Id, burn, ct: cancel.Token));
        AssertNoTemporaryFiles(f); Assert.True(File.Exists(source.Path));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("storage.jobReservations.v1"))));
        var jobs = await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs()));
        Assert.Equal(JobState.Cancelled, Assert.Single(jobs).State);
        await AssertNoReadyChild(f, source.Id);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Cancellation_during_output_verification_does_not_publish(bool burn)
    {
        using var f = new SubtitledFixture(); var source = await f.Source(); using var cancel = new CancellationTokenSource();
        f.OnOutputProbe = () => cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Run(source.Id, burn, ct: cancel.Token));
        AssertNoTemporaryFiles(f); await AssertNoReadyChild(f, source.Id);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Expired_shared_managed_source_survives_admission_cleanup(bool burn)
    {
        using var f = new SubtitledFixture(); var source = await f.Source(managed: true);
        string before = JsonSerializer.Serialize(source);
        var result = await f.Run(source.Id, burn);
        Assert.True(result.Succeeded, result.Error); Assert.True(File.Exists(source.Path));
        Assert.Equal(before, JsonSerializer.Serialize(await f.Storage.Get(source.Id)));
    }

    [Theory]
    [InlineData(false, "encoder")] [InlineData(true, "encoder")]
    [InlineData(false, "probe")] [InlineData(true, "probe")]
    [InlineData(false, "duration")] [InlineData(true, "duration")]
    [InlineData(false, "video")] [InlineData(true, "video")]
    [InlineData(false, "empty")] [InlineData(true, "empty")]
    [InlineData(false, "subtitle")] [InlineData(true, "audio")]
    public async Task Invalid_output_or_ffmpeg_failure_never_publishes_ready(bool burn, string fault)
    {
        using var f = new SubtitledFixture { Fault = fault }; var source = await f.Source();
        var result = await f.Run(source.Id, burn);
        Assert.False(result.Succeeded); Assert.NotNull(result.Error); Assert.Null(result.OutputArtifactId);
        AssertNoTemporaryFiles(f); await AssertNoReadyChild(f, source.Id);
        Assert.True(File.Exists(source.Path));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Insufficient_space_rejects_before_creating_files_or_encoder(bool burn)
    {
        using var f = new SubtitledFixture { FreeBytes = 0 }; var source = await f.Source();
        var result = await f.Run(source.Id, burn);
        Assert.False(result.Succeeded); Assert.Contains("Không đủ dung lượng", result.Error);
        Assert.Null(f.EncodeCall); AssertNoTemporaryFiles(f); await AssertNoReadyChild(f, source.Id);
        Assert.DoesNotContain(f.Calls, c => c.Arguments.Contains("-encoders"));
    }

    [Theory]
    [InlineData(false, "empty")] [InlineData(true, "empty")]
    [InlineData(false, "gap")] [InlineData(true, "gap")]
    [InlineData(false, "blank")] [InlineData(true, "blank")]
    [InlineData(false, "limit")] [InlineData(true, "limit")]
    [InlineData(false, "mode")] [InlineData(true, "mode")]
    public async Task Invalid_cues_return_failed_in_Vietnamese_without_starting_job(bool burn, string invalid)
    {
        using var f = new SubtitledFixture(); var source = await f.Source();
        IReadOnlyList<SubtitleCue> cues = invalid switch
        {
            "empty" => [], "gap" => [SubtitledWriterTests.Cue() with { Status = SubtitleCueStatus.Gap }],
            "blank" => [SubtitledWriterTests.Cue(" ")],
            "limit" => Enumerable.Repeat(SubtitledWriterTests.Cue(), 50_001).ToArray(), _ => [SubtitledWriterTests.Cue()]
        };
        var mode = invalid == "mode" ? (SubtitleTextMode)99 : SubtitleTextMode.Source;
        var result = burn ? await f.Service.BurnInAsync(new(source.Id, cues, mode, new(), VideoCodecChoice.H264, ContainerChoice.Mp4))
            : await f.Service.AddSoftSubtitleAsync(new(source.Id, cues, mode, ContainerChoice.Mp4));
        Assert.False(result.Succeeded); Assert.Null(f.EncodeCall);
        if (invalid is "empty" or "gap" or "blank") Assert.Contains("Không có phụ đề để gắn.", result.Error);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs())));
    }

    [Theory]
    [InlineData("style")] [InlineData("codec")] [InlineData("container")] [InlineData("quality")]
    [InlineData("height")] [InlineData("range")]
    public async Task Invalid_burn_request_returns_failure(string invalid)
    {
        using var f = new SubtitledFixture(); var source = await f.Source();
        var request = new BurnInRequest(source.Id, [SubtitledWriterTests.Cue()], SubtitleTextMode.Source, new(), VideoCodecChoice.H264, ContainerChoice.Mp4);
        request = invalid switch
        {
            "style" => request with { Style = new(FontName: "x,evil") }, "codec" => request with { Codec = (VideoCodecChoice)99 },
            "container" => request with { Container = (ContainerChoice)99 }, "quality" => request with { Quality = (QualityPreset)99 },
            "height" => request with { MaxHeight = 0 }, _ => request with { StartUs = 9_000_000, EndUs = 11_000_000 }
        };
        var result = await f.Service.BurnInAsync(request); Assert.False(result.Succeeded); Assert.Null(f.EncodeCall);
    }

    private static void AssertNoTemporaryFiles(SubtitledFixture f) => Assert.DoesNotContain(Directory.GetFiles(f.Storage.Root, "*", SearchOption.AllDirectories),
        p => p.EndsWith(".partial") || p.EndsWith(".ass") || p.EndsWith(".srt"));
    private static async Task AssertNoReadyChild(SubtitledFixture f, string sourceId) =>
        Assert.DoesNotContain(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts())), a => a.ParentId == sourceId && a.State == ArtifactState.Ready);
}

internal sealed class SubtitledProgress : IProgress<MediaJobProgress>
{
    public List<MediaJobProgress> Values { get; } = [];
    public void Report(MediaJobProgress value) => Values.Add(value);
}

internal sealed record SubtitledCall(IReadOnlyList<string> Arguments, string? WorkingDirectory)
{
    public string? Value(string option) => SubtitledCommandTests.Value(Arguments, option);
}

internal sealed class SubtitledFixture : IDisposable
{
    public StorageFixture Storage { get; } = new();
    public IMediaToolsService Service { get; }
    public MediaProbeInfo Info { get; set; } = MediaPolicyTests.Info() with { DurationUs = 10_000_000 };
    public bool NvencWorks { get; set; } = true;
    public long FreeBytes { get; set; } = 1_000_000_000_000;
    public string? Fault { get; set; }
    public Action? OnEncode { get; set; }
    public Action? OnOutputProbe { get; set; }
    public SubtitledCall? EncodeCall { get; private set; }
    public List<SubtitledCall> Calls { get; } = [];
    public string? SubtitleText { get; private set; }
    private MediaProbeInfo? outputInfo;

    public SubtitledFixture()
    {
        var runner = DispatchProxy.Create(MediaRuntime.Type("IProcessRunner"), typeof(SubtitledRunnerProxy));
        ((SubtitledRunnerProxy)runner).Run = Run;
        Service = MediaRuntime.Service(Storage, runner, disk: MediaRuntime.Disk(_ => FreeBytes));
    }

    public async Task<MediaArtifact> Source(bool managed = false)
    {
        string path = Path.Combine(managed ? Storage.Root : Storage.DirectoryPath, "Nguồn có dấu & 中文", "source.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, new byte[1024]);
        var source = new MediaArtifact(EntityId.New(), 1, path,
            managed ? ArtifactOwnership.ManagedTemporary : ArtifactOwnership.ImportedReference, Storage.Clock.UtcNow, ArtifactState.Ready)
        { HasBeenShared = true, Streams = Info.Streams, DurationUs = Info.DurationUs, Bytes = 1024,
            IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = managed ? Storage.Clock.UtcNow : Storage.Clock.UtcNow.AddHours(24) };
        await Storage.Save(source); await Storage.Publish(source); return source;
    }

    public Task<MediaJobResult> Run(string id, bool burn, ContainerChoice container = ContainerChoice.Mp4,
        IProgress<MediaJobProgress>? progress = null, CancellationToken ct = default) => burn
        ? Service.BurnInAsync(new(id, [SubtitledWriterTests.Cue()], SubtitleTextMode.Bilingual, new(), VideoCodecChoice.H264, container), progress, ct)
        : Service.AddSoftSubtitleAsync(new(id, [SubtitledWriterTests.Cue()], SubtitleTextMode.Bilingual, container), progress, ct);

    private async Task<object> Run(object command, Action<string>? stdout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var type = command.GetType(); string exe = (string)type.GetProperty("FileName")!.GetValue(command)!;
        var call = new SubtitledCall((IReadOnlyList<string>)type.GetProperty("Arguments")!.GetValue(command)!,
            (string?)type.GetProperty("WorkingDirectory")!.GetValue(command)); Calls.Add(call);
        if (exe.Contains("ffprobe"))
        {
            bool output = call.Arguments[^1].EndsWith(".partial");
            if (output) OnOutputProbe?.Invoke();
            if (output && Fault == "probe") return MediaRuntime.Result(stdout: "{\"streams\":[]}");
            return MediaRuntime.Result(stdout: MediaRuntime.Json(output ? outputInfo! : Info));
        }
        if (call.Arguments.Contains("-encoders")) return MediaRuntime.Result(stdout: " V..... h264_nvenc GPU\n V..... libx264 CPU\n");
        if (call.Arguments.Contains("lavfi")) return MediaRuntime.Result(NvencWorks || call.Value("-c:v") == "libx264" ? 0 : 1);
        EncodeCall = call;
        bool burn = call.Value("-vf") is not null;
        string subtitle = burn ? Path.Combine(call.WorkingDirectory!, "subtitles.ass") : call.Arguments[call.Arguments.ToList().LastIndexOf("-i") + 1];
        SubtitleText = await File.ReadAllTextAsync(subtitle, ct);
        Assert.StartsWith(Storage.Root, subtitle);
        Assert.False(File.Exists(call.Arguments[^1]));
        await File.WriteAllBytesAsync(call.Arguments[^1], Fault == "empty" ? [] : new byte[1024], ct);
        OnEncode?.Invoke(); ct.ThrowIfCancellationRequested();
        if (Fault == "encoder") return MediaRuntime.Result(1, stderr: "Lỗi encoder giả lập");
        var size = burn ? call.Value("-vf")!.Split(',')[0][6..].Split(':').Select(int.Parse).ToArray() : [Info.Width, Info.Height];
        string codec = call.Value("-c:v") is "libx265" or "hevc_nvenc" ? "hevc" : Info.VideoCodec;
        var streams = burn ? new List<MediaStreamInfo> { new("video", codec), new("audio", "aac") }
            : Info.Streams.Where(s => s.Type == "video").Concat(Info.Streams.Where(s => s.Type == "audio")).ToList();
        if (!burn && Fault != "subtitle") streams.Add(new("subtitle", call.Value("-c:s") == "srt" ? "subrip" : "mov_text"));
        long duration = call.Value("-t") is { } time ? (long)(decimal.Parse(time, CultureInfo.InvariantCulture) * 1_000_000) : Info.DurationUs;
        outputInfo = Info with { Width = size[0], Height = size[1], Streams = streams, VideoCodec = Fault == "video" ? "wrong" : codec,
            DurationUs = Fault == "duration" ? duration + 5_000_000 : duration, Format = call.Arguments.Contains("matroska") ? "matroska" : "mp4" };
        if (Fault == "audio") outputInfo = outputInfo with { Streams = [new("video", codec)] };
        stdout?.Invoke("out_time_us=1000000"); stdout?.Invoke("progress=continue");
        return MediaRuntime.Result();
    }

    public void Dispose() => Storage.Dispose();
}

public class SubtitledRunnerProxy : DispatchProxy
{
    internal Func<object, Action<string>?, CancellationToken, Task<object>> Run { get; set; } = null!;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => typeof(SubtitledRunnerProxy)
        .GetMethod(nameof(RunTyped), BindingFlags.NonPublic | BindingFlags.Instance)!
        .MakeGenericMethod(targetMethod!.ReturnType.GenericTypeArguments[0]).Invoke(this, args);
    private async Task<T> RunTyped<T>(object command, Action<string>? stdout, CancellationToken ct) => (T)await Run(command, stdout, ct);
}
