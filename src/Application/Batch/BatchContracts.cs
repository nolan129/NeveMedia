using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;

namespace NeveMedia.Application.Batch;

public enum BatchKind { Compress, Subtitle }
public enum BatchState { Queued, Running, Done, Failed, Canceled }
public sealed record BatchCompression(CompressMode Mode = CompressMode.TargetSize, long? TargetBytes = 20_000_000,
    QualityPreset Quality = QualityPreset.Balanced, VideoCodecChoice Codec = VideoCodecChoice.H264,
    ContainerChoice Container = ContainerChoice.Mp4, int? MaxHeight = null);
public sealed record BatchSubtitle(string Engine = TranslationEngines.Nllb, string SourceLanguage = "auto",
    string? TargetLanguage = "vi", string Profile = "balanced");
public sealed record BatchRequest(string SourcePath, BatchKind Kind, BatchCompression? Compression = null, BatchSubtitle? Subtitle = null);
public sealed record BatchOutput(string ArtifactId, string Path);
public sealed record BatchResult(bool Succeeded, IReadOnlyList<BatchOutput> Outputs, string? ErrorCode = null, string? Error = null);
public sealed record BatchItem(Guid Id, BatchRequest Request, BatchState State, double Progress = 0,
    string? ErrorCode = null, string? Error = null, IReadOnlyList<BatchOutput>? Outputs = null);
public sealed record BatchAddResult(bool Accepted, Guid? Id, string? Error);

public interface IBatchJobRunner
{
    // A reservation prevents live AI from starting between availability and execution.
    Task<IDisposable?> AcquireAsync(BatchRequest request, CancellationToken cancellationToken);
    Task<BatchResult> RunAsync(BatchRequest request, IProgress<double> progress, CancellationToken cancellationToken);
}
