using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;

namespace NeveMedia.Application.Batch;

/// <summary>Delegates admission, leases and artifact publication to the existing single-file services.</summary>
public sealed class ServiceBatchJobRunner(Func<string, CancellationToken, Task<string>> resolveSource,
    Func<IMediaToolsService?> media, Func<ISubtitleService?> subtitles,
    Func<CancellationToken, Task<IDisposable?>> reserveAi) : IBatchJobRunner
{
    public Task<IDisposable?> AcquireAsync(BatchRequest request, CancellationToken cancellationToken) =>
        request.Kind == BatchKind.Subtitle ? reserveAi(cancellationToken) : Task.FromResult<IDisposable?>(null);
    public async Task<BatchResult> RunAsync(BatchRequest request, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (request.Kind == BatchKind.Compress && media() is null) return new(false, [], "MediaUnavailable", "Chưa tìm thấy FFmpeg. Kiểm tra thư mục Tools.");
        if (request.Kind == BatchKind.Subtitle && subtitles() is null) return new(false, [], "AiUnavailable", "AI chưa kết nối. Kiểm tra Model & Tài nguyên.");
        string id = await resolveSource(request.SourcePath, cancellationToken).ConfigureAwait(false);
        if (request.Kind == BatchKind.Compress)
        {
            var c = request.Compression!;
            var result = await media()!.CompressAsync(new(id, c.Mode, c.TargetBytes, c.Quality, c.Codec, c.Container, c.MaxHeight),
                new Forward<MediaJobProgress>(p => progress.Report(p.Fraction)), cancellationToken).ConfigureAwait(false);
            return new(result.Succeeded, result.OutputArtifactId is { } output && result.OutputPath is { } path ? [new(output, path)] : [],
                result.Succeeded ? null : "CompressFailed", result.Error);
        }
        var s = request.Subtitle!;
        var subtitle = await subtitles()!.GenerateAsync(new(id, s.SourceLanguage, s.TargetLanguage, s.Profile, TranslationEngine: s.Engine),
            new Forward<SubtitleProgress>(p => progress.Report(p.Fraction)), cancellationToken: cancellationToken).ConfigureAwait(false);
        return new(subtitle.Succeeded, subtitle.Files.Select(f => new BatchOutput(f.ArtifactId, f.Path)).ToArray(),
            subtitle.Succeeded ? null : "SubtitleFailed", subtitle.Error);
    }
    private sealed class Forward<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
