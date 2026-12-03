using System.Diagnostics;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Media;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public class MediaServiceTests
{
    private static CompressRequest Request(MediaArtifact source, long target = 1_000_000) => MediaPolicyTests.Request(target) with { SourceArtifactId = source.Id };

    [Fact]
    public async Task Estimate_probes_but_never_encodes()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var result = await f.Service.EstimateAsync(Request(source));
        Assert.Equal(970_000, result.EstimatedBytes); Assert.Equal(10_000_000, result.SourceBytes);
        Assert.All(f.Calls, c => Assert.Contains("ffprobe", c.FileName));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }

    [Fact]
    public async Task Compatible_small_source_returns_identity_without_encode()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var result = await f.Service.CompressAsync(Request(source, 20_000_000));
        Assert.True(result.Succeeded); Assert.True(result.TargetMet); Assert.Equal(0, result.Attempts);
        Assert.Equal(source.Id, result.OutputArtifactId); Assert.Equal(source.Path, result.OutputPath);
        Assert.Single(f.Calls); Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs())));
    }

    [Theory]
    [InlineData(900_000, 1)] [InlineData(1_200_000, 2)]
    public async Task Compression_measures_bytes_and_retries_if_needed(long first, int attempts)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.Sizes(first, 900_000);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet); Assert.Equal(attempts, result.Attempts);
        Assert.Equal(900_000, result.ActualBytes); Assert.Equal(result.ActualBytes, new FileInfo(result.OutputPath!).Length);
        var encodes = f.Calls.Where(c => c.FileName.Contains("ffmpeg") && c.Arguments[^1].EndsWith(".partial")).ToArray();
        Assert.Equal(attempts, encodes.Length);
        if (attempts > 1) Assert.True(long.Parse(encodes[1].Value("-b:v")!) < long.Parse(encodes[0].Value("-b:v")!));
    }

    [Theory]
    [InlineData(VideoCodecChoice.H264, true, "h264_nvenc")]
    [InlineData(VideoCodecChoice.H265, true, "hevc_nvenc")]
    [InlineData(VideoCodecChoice.H264, false, "libx264")]
    [InlineData(VideoCodecChoice.H265, false, "libx265")]
    public async Task Undershoot_seventy_percent_increases_bitrate_for_all_encoders(VideoCodecChoice codec, bool nvenc, string encoder)
    {
        using var f = new MediaFfmpegFixture(); f.NvencWorks = nvenc; var source = await f.Source(); f.Sizes(700_000, 960_000);
        var result = await f.Service.CompressAsync(Request(source) with { Codec = codec });
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet); Assert.Equal(2, result.Attempts);
        Assert.Equal(960_000, result.ActualBytes); Assert.Equal(960_000, new FileInfo(result.OutputPath!).Length);
        var encodes = f.Calls.Where(c => c.FileName.Contains("ffmpeg") && c.Arguments[^1].EndsWith(".partial")).ToArray();
        Assert.Equal(2, encodes.Length); Assert.All(encodes, c => Assert.Equal(encoder, c.Value("-c:v")));
        Assert.Equal("712000", encodes[0].Value("-b:v"));
        Assert.Equal(encoder == "hevc_nvenc" ? "1033548" : "966896", encodes[1].Value("-b:v"));
        Assert.All(encodes, c => Assert.DoesNotContain("-multipass", c.Arguments));
        if (nvenc) Assert.All(encodes, c => { Assert.Equal("cbr", c.Value("-rc")); Assert.Null(c.Value("-maxrate")); });
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(result.OutputPath!)!, "*.partial"));
    }

    [Theory]
    [InlineData(700_000, 820_000, 750_000, 820_000)]
    [InlineData(700_000, 1_100_000, 930_000, 930_000)]
    [InlineData(700_000, 1_100_000, 1_200_000, 700_000)]
    [InlineData(1_100_000, 700_000, 920_000, 920_000)]
    [InlineData(1_100_000, 700_000, 1_200_000, 700_000)]
    public async Task Mixed_refinements_keep_largest_measured_output_under_target_with_three_attempt_limit(long first, long second, long third, long expected)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.Sizes(first, second, third, 999_999);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet); Assert.Equal(3, result.Attempts);
        Assert.Equal(expected, result.ActualBytes); Assert.InRange(result.ActualBytes, 1, 1_000_000);
        Assert.Equal(expected, new FileInfo(result.OutputPath!).Length);
        Assert.Equal(3, f.Calls.Count(c => c.FileName.Contains("ffmpeg") && c.Arguments[^1].EndsWith(".partial")));
        Assert.Single(f.OutputSizes); // A fourth attempt was never consumed.
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(result.OutputPath!)!, "*.partial"));
    }

    [Theory]
    [InlineData(850_000)] [InlineData(1_000_000)]
    public async Task At_undershoot_boundary_or_exact_target_stops_without_extra_attempts(long actual)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.Sizes(actual, 999_999);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet); Assert.Equal(1, result.Attempts); Assert.Equal(actual, result.ActualBytes);
        Assert.Single(f.OutputSizes);
    }

    [Fact]
    public async Task Undershoot_at_bitrate_ceiling_stops_without_redundant_encode()
    {
        using var f = new MediaFfmpegFixture(); f.Info = f.Info with { Width = 320, Height = 180 }; var source = await f.Source(); f.Sizes(700_000, 999_999);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet); Assert.Equal(1, result.Attempts); Assert.Equal(700_000, result.ActualBytes);
    }

    [Fact]
    public async Task Oversized_after_three_attempts_retains_best_without_claiming_target()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.Sizes(1_400_000, 1_100_000, 1_300_000);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded, result.Error); Assert.False(result.TargetMet); Assert.Equal(3, result.Attempts);
        Assert.Equal(1_100_000, result.ActualBytes); Assert.Contains("Chưa đạt dung lượng", result.Error);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(result.OutputPath!)!, "*.mp4"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(result.OutputPath!)!, "*.partial"));
    }

    [Fact]
    public async Task Retry_encoder_failure_keeps_completed_best()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.Sizes(1_400_000, 1_100_000);
        int n = 0; f.OnEncode = (_, _) => { if (++n == 2) f.FailEncode = true; return Task.CompletedTask; };
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded); Assert.False(result.TargetMet); Assert.Equal(2, result.Attempts);
        Assert.Equal(1_400_000, result.ActualBytes); Assert.Contains("encode failed", result.Error);
    }

    [Fact]
    public async Task New_artifact_has_parent_ready_retention_and_never_edits_shared_source()
    {
        using var f = new MediaFfmpegFixture(); var imported = await f.Source();
        string managedPath = Path.Combine(f.Storage.Root, "published source.mp4"); File.Copy(imported.Path, managedPath);
        // Expired, shared managed input must survive the admission service's real cleanup pass via its source lease.
        var source = imported with { Id = EntityId.New(), Path = managedPath, Ownership = ArtifactOwnership.ManagedTemporary,
            HasBeenShared = true, RetainUntilUtc = f.Storage.Clock.UtcNow };
        await f.Storage.Save(source);
        await f.Storage.Publish(source); byte[] original = await File.ReadAllBytesAsync(source.Path);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.True(result.Succeeded, result.Error);
        var output = await f.Storage.Get(result.OutputArtifactId!);
        Assert.Equal(source.Id, output.ParentId); Assert.Equal(ArtifactOwnership.ManagedTemporary, output.Ownership);
        Assert.Equal(ArtifactState.Ready, output.State); Assert.Equal(IntegrityStatus.Verified, output.IntegrityStatus);
        Assert.Equal(f.Storage.Clock.UtcNow.AddHours(24), output.RetainUntilUtc);
        Assert.NotEqual(source.Path, output.Path); Assert.Equal(original, await File.ReadAllBytesAsync(source.Path));
        Assert.Equal(JsonSerializer.Serialize(source), JsonSerializer.Serialize(await f.Storage.Get(source.Id)));
        Assert.Equal(source.Path, f.Storage.Clipboard.Paths.Single());
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(output.Path)!, "manifest.json")));
    }

    [Fact]
    public async Task Completed_job_releases_leases_and_reservation()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var result = await f.Service.CompressAsync(Request(source)); Assert.True(result.Succeeded, result.Error);
        await f.Storage.Store.ExecuteAsync(s =>
        {
            Assert.Empty(s.GetLeases()); Assert.Equal(JobState.Succeeded, s.GetJobs().Single().State);
            Assert.Empty(JsonSerializer.Deserialize<List<JobReservation>>(s.GetSetting("storage.jobReservations.v1")!)!);
            return Task.FromResult(true);
        });
    }

    [Fact]
    public async Task Leases_cover_source_and_output_while_encoder_runs()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        f.OnEncode = async (_, _) => await f.Storage.Store.ExecuteAsync(s =>
        {
            Assert.Contains(s.GetLeases(), l => l.ArtifactId == source.Id && l.Kind == LeaseKind.Transcode);
            Assert.Contains(s.GetLeases(), l => l.ArtifactId != source.Id && l.Kind == LeaseKind.Finalize);
            Assert.Equal(JobState.Running, s.GetJobs().Single().State); return Task.FromResult(true);
        });
        Assert.True((await f.Service.CompressAsync(Request(source))).Succeeded);
    }

    [Fact]
    public async Task Cancellation_deletes_owned_partials_and_preserves_input()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); using var cts = new CancellationTokenSource();
        string? partial = null;
        f.OnEncode = (path, ct) => { partial = path; cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.CompressAsync(Request(source), cancellationToken: cts.Token));
        Assert.NotNull(partial); Assert.False(File.Exists(partial)); Assert.Equal(10_000_000, new FileInfo(source.Path).Length);
        await f.Storage.Store.ExecuteAsync(s =>
        {
            Assert.Empty(s.GetLeases()); Assert.Equal(JobState.Cancelled, s.GetJobs().Single().State);
            Assert.Empty(JsonSerializer.Deserialize<List<JobReservation>>(s.GetSetting("storage.jobReservations.v1")!)!);
            Assert.DoesNotContain(s.ListArtifacts(), a => a.ParentId == source.Id && a.State == ArtifactState.Ready);
            return Task.FromResult(true);
        });
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Failed_encode_or_probe_never_publishes_ready(bool encodeFailure)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        f.FailEncode = encodeFailure; f.FailOutputProbe = !encodeFailure;
        var result = await f.Service.CompressAsync(Request(source)); Assert.False(result.Succeeded); Assert.False(result.TargetMet);
        Assert.True(File.Exists(source.Path)); Assert.Empty(Directory.GetFiles(f.Storage.Root, "*.partial", SearchOption.AllDirectories));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }

    [Fact]
    public async Task Invalid_encoded_metadata_is_not_ready()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.InvalidOutput = true;
        var result = await f.Service.CompressAsync(Request(source)); Assert.False(result.Succeeded); Assert.Contains("không khớp", result.Error);
    }

    [Fact]
    public async Task Quota_refusal_never_starts_encoder_or_reserves_job()
    {
        using var f = new MediaFfmpegFixture(new QuotaPolicy(1_000_000, 0)); var source = await f.Source();
        var result = await f.Service.CompressAsync(Request(source)); Assert.False(result.Succeeded); Assert.Contains("CacheQuotaExceeded", result.Error);
        Assert.All(f.Calls, c => Assert.Contains("ffprobe", c.FileName));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs())));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }

    [Fact]
    public async Task Disk_reserve_refusal_never_starts_encoder()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var service = MediaRuntime.Service(f.Storage, f.Runner, disk: MediaRuntime.Disk(_ => 1_000_000));
        var result = await service.CompressAsync(Request(source));
        Assert.False(result.Succeeded); Assert.Contains("DiskReserveInsufficient", result.Error);
        Assert.All(f.Calls, c => Assert.Contains("ffprobe", c.FileName)); Assert.True(File.Exists(source.Path));
    }

    [Fact]
    public async Task Output_cannot_exceed_reserved_capacity_even_when_runner_finishes_immediately()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); f.Sizes(21_000_000);
        var result = await f.Service.CompressAsync(Request(source));
        Assert.False(result.Succeeded); Assert.Contains("vượt reservation", result.Error); Assert.Equal(1, result.Attempts);
        Assert.Empty(Directory.GetFiles(f.Storage.Root, "*.partial", SearchOption.AllDirectories)); Assert.True(File.Exists(source.Path));
    }

    [Fact]
    public async Task Capacity_monitor_cancels_running_encoder_and_releases_reservation()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        bool running = false;
        var service = MediaRuntime.Service(f.Storage, f.Runner, disk: MediaRuntime.Disk(_ => running ? 1 : 10_000_000_000));
        f.OnEncode = async (_, ct) => { running = true; await Task.Delay(TimeSpan.FromSeconds(5), ct); };
        var result = await service.CompressAsync(Request(source));
        Assert.False(result.Succeeded); Assert.Contains("sắp hết chỗ", result.Error);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Empty(Directory.GetFiles(f.Storage.Root, "*.partial", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Publication_failure_respects_durable_transaction_state(bool afterCommit)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var service = MediaRuntime.Service(f.Storage, f.Runner, storeOverride: new MediaFaultingStore(f.Storage.Store, afterCommit));
        var result = await service.CompressAsync(Request(source));
        Assert.False(result.Succeeded); Assert.Contains("Injected", result.Error); Assert.True(File.Exists(source.Path));
        await f.Storage.Store.ExecuteAsync(s =>
        {
            var child = s.ListArtifacts().Single(a => a.ParentId == source.Id);
            Assert.Equal(afterCommit ? ArtifactState.Ready : ArtifactState.Missing, child.State);
            Assert.Equal(afterCommit, File.Exists(child.Path));
            Assert.Equal(afterCommit ? JobState.Succeeded : JobState.Failed, s.GetJobs().Single().State);
            Assert.Empty(s.GetLeases());
            Assert.Empty(JsonSerializer.Deserialize<List<JobReservation>>(s.GetSetting("storage.jobReservations.v1")!)!);
            return Task.FromResult(true);
        });
    }

    [Fact]
    public async Task Below_floor_refuses_encode_with_actionable_warning()
    {
        using var f = new MediaFfmpegFixture(); f.Info = f.Info with { DurationUs = 300_000_000 }; var source = await f.Source();
        var estimate = await f.Service.EstimateAsync(Request(source)); Assert.True(estimate.BelowQualityFloor);
        var result = await f.Service.CompressAsync(Request(source)); Assert.False(result.Succeeded); Assert.Equal(0, result.Attempts);
        Assert.Contains("giảm độ phân giải/FPS", result.Error); Assert.All(f.Calls, c => Assert.Contains("ffprobe", c.FileName));
    }

    [Fact]
    public async Task Nvenc_initialization_failure_falls_back_to_cpu_without_changing_codec()
    {
        using var f = new MediaFfmpegFixture(); f.NvencWorks = false; var source = await f.Source();
        Assert.True((await f.Service.CompressAsync(Request(source))).Succeeded);
        Assert.Contains(f.Calls, c => c.Arguments[^1].EndsWith(".partial") && c.Value("-c:v") == "libx264");
    }

    [Fact]
    public async Task H265_quality_uses_correct_encoder_and_ignores_target_bytes()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var result = await f.Service.CompressAsync(Request(source) with { Mode = CompressMode.Quality, Codec = VideoCodecChoice.H265, TargetBytes = long.MaxValue });
        Assert.True(result.Succeeded, result.Error); Assert.False(result.TargetMet); Assert.Equal(1, result.Attempts);
        var call = f.Calls.Single(c => c.FileName.Contains("ffmpeg") && c.Arguments[^1].EndsWith(".partial"));
        Assert.Equal("hevc_nvenc", call.Value("-c:v")); Assert.Equal("28", call.Value("-cq")); Assert.Equal("hvc1", call.Value("-tag:v"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Cut_uses_stream_copy_or_reencode_and_reports_actual_duration(bool exact)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); var reports = new InlineProgress();
        var result = await f.Service.CutAsync(new(source.Id, 1_500_000, 3_500_000, exact), reports);
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(source.Id, result.OutputArtifactId);
        var call = f.Calls.Single(c => c.FileName.Contains("ffmpeg") && c.Arguments[^1].EndsWith(".partial"));
        Assert.Equal(exact, call.Arguments.Contains("-vf")); Assert.Equal(!exact, call.Arguments.Contains("copy"));
        Assert.Contains(reports.Values, p => p.Stage.Contains("thời lượng thực 2s"));
        if (!exact) Assert.Contains(reports.Values, p => p.Stage.Contains("lệch yêu cầu 0.5s"));
    }

    [Fact]
    public async Task Convert_creates_mkv_and_scales_without_upscale()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var result = await f.Service.ConvertAsync(new(source.Id, VideoCodecChoice.H265, ContainerChoice.Mkv, 720));
        Assert.True(result.Succeeded, result.Error); Assert.EndsWith(".mkv", result.OutputPath);
        var output = await f.Storage.Get(result.OutputArtifactId!); Assert.Equal(source.Id, output.ParentId);
        Assert.Contains(f.Calls, c => c.Value("-vf") == "scale=1280:720,setsar=1");
    }

    [Fact]
    public async Task Snapshot_creates_managed_child_and_exports_new_png()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); string destination = Path.Combine(f.Storage.DirectoryPath, "Đích tiếng Việt", "frame.png");
        Assert.Equal(destination, await f.Service.SnapshotAsync(source.Id, 1_000_000, destination)); Assert.True(File.Exists(destination));
        var child = await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts().Single(a => a.ParentId == source.Id)));
        Assert.Equal(ArtifactState.Ready, child.State); Assert.Equal(ArtifactKind.Thumbnail, child.Kind); Assert.EndsWith("frame.png", child.Path);
        Assert.Equal(new FileInfo(child.Path).Length, new FileInfo(destination).Length);
        Assert.Empty(Directory.GetFiles(f.Storage.DirectoryPath, "*.partial", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Snapshot_never_overwrites_existing_destination()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); string destination = Path.Combine(f.Storage.DirectoryPath, "frame.png");
        await File.WriteAllTextAsync(destination, "keep");
        await Assert.ThrowsAsync<IOException>(() => f.Service.SnapshotAsync(source.Id, 1, destination)); Assert.Equal("keep", await File.ReadAllTextAsync(destination)); Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task Snapshot_cancellation_preserves_existing_input_and_cleans_partial()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source(); using var cts = new CancellationTokenSource();
        f.OnEncode = (_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        string destination = Path.Combine(f.Storage.DirectoryPath, "frame.png");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.SnapshotAsync(source.Id, 1, destination, cts.Token));
        Assert.False(File.Exists(destination)); Assert.True(File.Exists(source.Path)); Assert.Empty(Directory.GetFiles(f.Storage.DirectoryPath, "*.partial", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Hdr_is_rejected_before_encoder_with_clear_diagnostic()
    {
        using var f = new MediaFfmpegFixture(); f.Info = f.Info with { IsHdr = true }; var source = await f.Source();
        var result = await f.Service.CompressAsync(Request(source)); Assert.False(result.Succeeded); Assert.Contains("HDR", result.Error);
        Assert.All(f.Calls, c => Assert.Contains("ffprobe", c.FileName));
    }

    [Fact]
    public async Task Burn_in_runs_in_session_directory_with_complete_ass_until_encoder_finishes()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        string? assPath = null;
        f.OnEncode = async (destination, _) =>
        {
            var call = f.Calls.Last();
            Assert.Equal(Path.GetDirectoryName(destination), call.WorkingDirectory);
            Assert.Contains("subtitles=filename=subtitles.ass", call.Value("-vf"));
            assPath = Path.Combine(call.WorkingDirectory!, "subtitles.ass");
            Assert.Contains("Tiếng Việt 字幕", await File.ReadAllTextAsync(assPath));
        };
        NeveMedia.Application.Ai.SubtitleCue[] cues =
        [new("c1", 0, 1_000_000, "Tiếng Việt 字幕", null, "vi", 1, NeveMedia.Application.Ai.SubtitleCueStatus.Final)];
        var result = await f.Service.BurnInAsync(new(source.Id, cues, SubtitleTextMode.Source, new(),
            VideoCodecChoice.H264, ContainerChoice.Mp4));
        Assert.True(result.Succeeded, result.Error);
        Assert.NotNull(assPath); Assert.False(File.Exists(assPath));
        Assert.True(File.Exists(source.Path));
    }

    [Fact]
    public async Task Instrumented_runner_preserves_working_directory_arguments_and_priority()
    {
        string directory = @"C:\Phiên có dấu & 測試\Cache\Sessions\job";
        string[] arguments = ["-vf", "subtitles=filename=subtitles.ass", "out.partial"];
        var runner = MediaRuntime.FakeRunner((call, _, _) =>
        {
            Assert.Equal(directory, call.WorkingDirectory);
            var forwarded = call.ToCommand();
            var start = MediaRuntime.Static<ProcessStartInfo>("ProcessRunner", "CreateStartInfo", forwarded);
            Assert.Equal(directory, start.WorkingDirectory);
            Assert.Equal(arguments, start.ArgumentList);
            Assert.False((bool)forwarded.GetType().GetProperty("LowPriority")!.GetValue(forwarded)!);
            return Task.FromResult(MediaRuntime.Result());
        });
        var command = MediaRuntime.New("ProcessCommand", "ffmpeg.exe", arguments, false);
        command.GetType().GetProperty("WorkingDirectory")!.SetValue(command, directory);
        await (Task)MediaRuntime.Call(runner, "RunAsync", command, null, CancellationToken.None)!;
    }

    [Fact]
    public void Real_runner_builds_argument_list_without_shell_or_quoting()
    {
        string[] args = ["-i", @"C:\Tiếng Việt\a & b.mp4", "-f", "mp4", @"C:\Tạm\x.partial"];
        var command = MediaRuntime.New("ProcessCommand", "ffmpeg.exe", args, true);
        var start = MediaRuntime.Static<ProcessStartInfo>("ProcessRunner", "CreateStartInfo", command);
        Assert.False(start.UseShellExecute); Assert.Equal("", start.Arguments); Assert.Equal(args, start.ArgumentList);
        Assert.True(start.RedirectStandardOutput); Assert.True(start.RedirectStandardError); Assert.True(start.CreateNoWindow);
    }

    [Fact]
    public void Probe_parses_rotation_audio_fps_bitrate_and_hdr()
    {
        var expected = MediaPolicyTests.Info() with { Rotation = -90, IsHdr = true, AudioBitrate = 96_000 };
        var actual = MediaRuntime.Static<MediaProbeInfo>("Ffprobe", "Parse", MediaRuntime.Json(expected));
        Assert.Equal(expected.DurationUs, actual.DurationUs); Assert.Equal(-90, actual.Rotation); Assert.True(actual.HasAudio);
        Assert.Equal(96_000, actual.AudioBitrate); Assert.Equal(30, actual.FramesPerSecond); Assert.True(actual.IsHdr); Assert.Equal(3_000_000, actual.Bitrate);
    }

    [Fact]
    public void Probe_parses_rational_fps_without_audio()
    {
        string json = MediaRuntime.Json(MediaPolicyTests.Info(false)).Replace("\"avg_frame_rate\":\"30\"", "\"avg_frame_rate\":\"30000/1001\"");
        var info = MediaRuntime.Static<MediaProbeInfo>("Ffprobe", "Parse", json);
        Assert.False(info.HasAudio); Assert.InRange(info.FramesPerSecond, 29.96, 29.98);
    }

    [Fact]
    public void Probe_rejects_no_video_and_malformed_json()
    {
        Assert.Throws<InvalidDataException>(() => MediaRuntime.Static<MediaProbeInfo>("Ffprobe", "Parse", "{\"streams\":[]}"));
        Assert.ThrowsAny<JsonException>(() => MediaRuntime.Static<MediaProbeInfo>("Ffprobe", "Parse", "bad"));
    }

    [Fact]
    public void Progress_parses_microseconds_speed_and_throttles_to_ten_hz()
    {
        var reports = new InlineProgress(); var time = new MediaTimeProvider();
        object parser = MediaRuntime.New("FfmpegProgress", 10_000_000L, "Đang nén", reports, time);
        void Line(string line) => MediaRuntime.Call(parser, "Accept", line);
        Line("out_time_us=N/A"); Line("out_time_us=1000000"); Line("speed=2.3x"); Line("progress=continue");
        Assert.Equal(.1, reports.Values.Single().Fraction); Assert.Contains("2.3x", reports.Values[0].Stage);
        time.Advance(99); Line("out_time_us=2000000"); Line("progress=continue"); Assert.Single(reports.Values);
        time.Advance(1); Line("progress=continue"); Assert.Equal(2, reports.Values.Count); Assert.Equal(2_000_000, reports.Values[1].ProcessedUs);
        time.Advance(100); Line("out_time_us=99999999"); Line("progress=end"); Assert.Equal(.99, reports.Values[^1].Fraction);
    }

    [Fact]
    public void Locator_prefers_tools_then_executable_then_path_and_reports_missing()
    {
        using var f = new StorageFixture(); string app = Path.Combine(f.DirectoryPath, "app"), exe = Path.Combine(f.DirectoryPath, "exe"), path = Path.Combine(f.DirectoryPath, "path");
        foreach (string dir in new[] { Path.Combine(app, "Tools"), exe, path })
        { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "ffmpeg.exe"), ""); File.WriteAllText(Path.Combine(dir, "ffprobe.exe"), ""); }
        object locator = MediaRuntime.New("FfmpegLocator", app, exe, path);
        string Locate()
        { var result = MediaRuntime.Call(locator, "Locate")!; return (string)result.GetType().GetProperty("FfmpegPath")!.GetValue(result)!; }
        Assert.Equal(Path.Combine(app, "Tools", "ffmpeg.exe"), Locate());
        File.Delete(Locate()); Assert.Equal(Path.Combine(exe, "ffmpeg.exe"), Locate());
        File.Delete(Locate()); Assert.Equal(Path.Combine(path, "ffmpeg.exe"), Locate());
        File.Delete(Locate()); Assert.Contains("Thiếu ffmpeg.exe", Assert.Throws<FileNotFoundException>(() => Locate()).Message);
    }

    private sealed class InlineProgress : IProgress<MediaJobProgress>
    {
        public List<MediaJobProgress> Values { get; } = [];
        public void Report(MediaJobProgress value) => Values.Add(value);
    }
    private sealed class MediaTimeProvider : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => ticks;
        public void Advance(long ms) => ticks += ms;
    }
}
