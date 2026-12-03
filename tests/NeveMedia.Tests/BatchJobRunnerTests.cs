using NeveMedia.Application.Ai;
using NeveMedia.Application.Batch;
using NeveMedia.Application.Media;

namespace NeveMedia.Tests;

public sealed class BatchJobRunnerTests
{
    private sealed class Media : IMediaToolsService
    {
        public CompressRequest? Request;
        public bool Fail;
        public Task<MediaJobResult> CompressAsync(CompressRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Request = request; progress?.Report(new(.4, 0, TimeSpan.Zero, "encode"));
            return Task.FromResult(new MediaJobResult(!Fail, Fail ? null : "new-artifact", Fail ? null : "output.mp4", 5, true, 1, Fail ? "Không đủ dung lượng." : null));
        }
        public Task<SizeEstimate> EstimateAsync(CompressRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MediaJobResult> CutAsync(CutRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Batch must never trim");
        public Task<MediaJobResult> ConvertAsync(ConvertRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> SnapshotAsync(string sourceArtifactId, long positionUs, string destinationPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Subtitles : ISubtitleService
    {
        public SubtitleRequest? Request;
        public CancellationToken Token;
        public Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null, IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default)
        {
            Request = request; Token = cancellationToken; progress?.Report(new(.7, 0, 1, "asr"));
            return Task.FromResult(new SubtitleResult(true, "cues", [new("srt", "srt-artifact", "out.srt")], 1, null));
        }
        public Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string cuesArtifactId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Progress : IProgress<double>
    { public double Last; public void Report(double value) => Last = value; }
    [Fact]
    public async Task BatchJobRunner_compress_forwards_existing_options_with_no_trim_and_retains_artifact()
    {
        var media = new Media(); var progress = new Progress(); string? sourcePath = null;
        var runner = new ServiceBatchJobRunner((path, _) => { sourcePath = path; return Task.FromResult("source"); }, () => media, () => null, _ => throw new InvalidOperationException("No AI for compression"));
        var request = new BatchRequest("nguồn.mp4", BatchKind.Compress, new(CompressMode.TargetSize, 12_500_000, QualityPreset.High, VideoCodecChoice.H265, ContainerChoice.Mkv, 720));
        using var reservation = await runner.AcquireAsync(request, default);
        var result = await runner.RunAsync(request, progress, default);
        Assert.Equal("nguồn.mp4", sourcePath);
        Assert.Equal(new CompressRequest("source", CompressMode.TargetSize, 12_500_000, QualityPreset.High, VideoCodecChoice.H265, ContainerChoice.Mkv, 720), media.Request);
        Assert.Equal(.4, progress.Last); Assert.True(result.Succeeded); Assert.Equal(new BatchOutput("new-artifact", "output.mp4"), Assert.Single(result.Outputs));
    }
    [Fact]
    public async Task BatchJobRunner_subtitle_forwards_engine_languages_and_cancellation_with_srt_artifact()
    {
        var service = new Subtitles(); var progress = new Progress(); using var cancellation = new CancellationTokenSource();
        var runner = new ServiceBatchJobRunner((_, _) => Task.FromResult("source"), () => null, () => service, _ => Task.FromResult<IDisposable?>(null));
        var request = new BatchRequest("in.mp4", BatchKind.Subtitle, Subtitle: new("qwen", "zh", "vi", "cpu"));
        var result = await runner.RunAsync(request, progress, cancellation.Token);
        Assert.Equal(new SubtitleRequest("source", "zh", "vi", "cpu", TranslationEngine: "qwen"), service.Request);
        Assert.Equal(cancellation.Token, service.Token); Assert.Equal(.7, progress.Last);
        Assert.Equal(new BatchOutput("srt-artifact", "out.srt"), Assert.Single(result.Outputs));
    }
    [Fact]
    public async Task BatchJobRunner_failed_admission_preserves_vietnamese_error_and_has_no_output()
    {
        var media = new Media { Fail = true };
        var runner = new ServiceBatchJobRunner((_, _) => Task.FromResult("source"), () => media, () => null, _ => Task.FromResult<IDisposable?>(null));
        var result = await runner.RunAsync(new("in.mp4", BatchKind.Compress, new()), new Progress(), default);
        Assert.False(result.Succeeded); Assert.Equal("CompressFailed", result.ErrorCode); Assert.Contains("dung lượng", result.Error); Assert.Empty(result.Outputs);
    }
    [Fact]
    public async Task BatchJobRunner_unavailable_service_does_not_import_file_or_claim_success()
    {
        var runner = new ServiceBatchJobRunner((_, _) => throw new InvalidOperationException("must not import"), () => null, () => null, _ => Task.FromResult<IDisposable?>(null));
        var result = await runner.RunAsync(new("in.mp4", BatchKind.Compress, new()), new Progress(), default);
        Assert.False(result.Succeeded); Assert.Equal("MediaUnavailable", result.ErrorCode); Assert.Empty(result.Outputs);
    }
}
