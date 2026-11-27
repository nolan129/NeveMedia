using NeveMedia.Application.Media;

namespace NeveMedia.Desktop.Services.MediaTools;

/// <summary>Disconnected by default. Test code may explicitly supply delegates; never publishes a fabricated file.</summary>
public sealed class FakeMediaToolsService : IMediaToolsService
{
    public const string Disconnected = "Chưa kết nối dịch vụ xử lý video. Chưa có file nào được tạo.";
    public Func<CompressRequest, CancellationToken, Task<SizeEstimate>>? Estimate { get; init; }
    public Func<CancellationToken, Task<MediaJobResult>>? Job { get; init; }
    public Task<SizeEstimate> EstimateAsync(CompressRequest request, CancellationToken cancellationToken = default) =>
        Estimate?.Invoke(request, cancellationToken) ?? Task.FromException<SizeEstimate>(new InvalidOperationException(Disconnected));
    private Task<MediaJobResult> Run(CancellationToken cancellationToken) => Job?.Invoke(cancellationToken) ??
        Task.FromResult(new MediaJobResult(false, null, null, 0, false, 0, Disconnected));
    public Task<MediaJobResult> CompressAsync(CompressRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => Run(cancellationToken);
    public Task<MediaJobResult> CutAsync(CutRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => Run(cancellationToken);
    public Task<MediaJobResult> ConvertAsync(ConvertRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default) => Run(cancellationToken);
    public Task<string> SnapshotAsync(string sourceArtifactId, long positionUs, string destinationPath, CancellationToken cancellationToken = default) =>
        Task.FromException<string>(new InvalidOperationException(Disconnected));
}
