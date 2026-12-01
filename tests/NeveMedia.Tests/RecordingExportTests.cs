using NeveMedia.Application.Media;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public sealed class RecordingExportTests
{
    [Fact]
    public void Gif_command_uses_palette_limits_and_accurate_range_with_argument_tokens()
    {
        var args = MediaCommandBuilder.RecordingGif("a b & c.mp4", "output.partial", MediaPolicyTests.Info(), 1_234_567, 3_234_567).ToList();
        Assert.Equal("1.234567", args[args.IndexOf("-ss") + 1]); Assert.Equal("2", args[args.IndexOf("-t") + 1]);
        Assert.Contains("a b & c.mp4", args);
        string filter = args[args.IndexOf("-filter_complex") + 1];
        Assert.Contains("fps=25/2", filter); // GIF delays are centiseconds: 12.5 fps = exactly 8 cs, 15 fps would round to 16.67 fps Assert.Contains("min(960,iw)", filter); Assert.Contains("h=-1", filter);
        Assert.Contains("palettegen=stats_mode=single", filter); Assert.Contains("paletteuse=new=1", filter); Assert.Contains("-an", args);
        Assert.Equal("gif", args[args.IndexOf("-f") + 1]); Assert.Contains("-n", args);
        Assert.Equal("output.partial", args[^1]);
    }
    [Fact]
    public void Exact_cut_decodes_and_encodes_instead_of_keyframe_copy()
    {
        var args = MediaCommandBuilder.Encode("input.mp4", "new.partial", MediaPolicyTests.Info(), "libx264", ContainerChoice.Mp4,
            QualityPreset.High, startUs: 1_234_567, endUs: 2_234_567).ToList();
        Assert.Equal("1.234567", args[args.IndexOf("-ss") + 1]); Assert.Equal("1", args[args.IndexOf("-t") + 1]);
        Assert.DoesNotContain("copy", args); Assert.Contains("libx264", args); Assert.Contains("-n", args);
    }
    [Theory]
    [InlineData(-1, 10)] [InlineData(20, 10)] [InlineData(0, 400_000_000)]
    public void Gif_rejects_invalid_trim(long start, long end) => Assert.Throws<ArgumentOutOfRangeException>(() =>
        MediaCommandBuilder.RecordingGif("source", "output", MediaPolicyTests.Info(), start, end));
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Export_creates_verified_temporary_child_with_retention_and_releases_leases(bool gif)
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        var result = await f.Service.ExportRecordingAsync(new(source.Id, 1_000_000, 3_000_000, gif));
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(source.Path, result.OutputPath);
        Assert.EndsWith(gif ? ".gif" : ".mp4", result.OutputPath);
        var output = await f.Storage.Get(result.OutputArtifactId!);
        Assert.Equal(source.Id, output.ParentId); Assert.Equal(ArtifactOwnership.ManagedTemporary, output.Ownership);
        Assert.Equal(ArtifactState.Ready, output.State); Assert.Equal(IntegrityStatus.Verified, output.IntegrityStatus);
        Assert.True(output.RetainUntilUtc >= output.CreatedUtc.AddHours(24));
        Assert.Equal(10_000_000, new FileInfo(source.Path).Length);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
    [Fact]
    public async Task Cancelled_gif_removes_partial_outputs_and_releases_leases()
    {
        using var f = new MediaFfmpegFixture(); var source = await f.Source();
        using var cancel = new CancellationTokenSource();
        string? partial = null;
        f.OnEncode = (path, ct) => { partial = path; cancel.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.ExportRecordingAsync(new(source.Id, 0, 2_000_000, true), cancellationToken: cancel.Token));
        Assert.NotNull(partial); Assert.False(File.Exists(partial)); Assert.True(File.Exists(source.Path));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
    [FfmpegIntegrationFact]
    public async Task Real_recording_gif_is_decodable_bounded_and_preserves_original()
    {
        using var f = await FfmpegIntegrationTests.RealMediaFixture.CreateAsync(); long sourceBytes = new FileInfo(f.Source.Path).Length;
        var result = await f.Service.ExportRecordingAsync(new(f.Source.Id, 1_100_000, 3_100_000, true));
        Assert.True(result.Succeeded, result.Error); await f.DecodeAsync(result.OutputPath!);
        var info = await f.ReadInfoAsync(result.OutputPath!);
        Assert.Equal("gif", info.VideoCodec); Assert.InRange(info.Width, 2, 960); Assert.InRange(info.FramesPerSecond, 1, 15.1);
        Assert.False(info.HasAudio); Assert.InRange(info.DurationUs, 1_900_000, 2_100_000);
        Assert.Equal(sourceBytes, new FileInfo(f.Source.Path).Length);
    }
}
