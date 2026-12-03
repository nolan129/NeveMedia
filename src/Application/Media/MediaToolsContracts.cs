using NeveMedia.Application.Ai;

namespace NeveMedia.Application.Media;

// M2 contracts (CMP-01..03, PLY-04). Output is ALWAYS a new derived artifact (ParentId = source, ManagedTemporary, Ready, 24h retention);
// the source file/artifact is never modified and a clip already shared (Copy/drag) stays intact.
public enum CompressMode { TargetSize, Quality }
public enum QualityPreset { Small, Balanced, High }
public enum VideoCodecChoice { H264, H265 }
public enum ContainerChoice { Mp4, Mkv }
public enum SubtitleTextMode { Source, Translation, Bilingual }

/// <summary>MP4 mov_text subtitles are not displayed by every player. Always creates a new derived artifact.</summary>
public sealed record SoftSubtitleRequest(string SourceArtifactId, IReadOnlyList<SubtitleCue> Cues, SubtitleTextMode Text,
    ContainerChoice Container, string Language = "vie", long? StartUs = null, long? EndUs = null, bool Exact = false);
public sealed record BurnInStyle(string FontName = "Segoe UI", int FontSizePercentOfHeight = 5,
    string PrimaryColor = "FFFFFF", bool OutlineBox = true, int MarginBottomPercent = 6);
public sealed record BurnInRequest(string SourceArtifactId, IReadOnlyList<SubtitleCue> Cues, SubtitleTextMode Text,
    BurnInStyle Style, VideoCodecChoice Codec, ContainerChoice Container, int? MaxHeight = null,
    long? StartUs = null, long? EndUs = null, QualityPreset Quality = QualityPreset.Balanced);

/// <param name="TargetBytes">Required for TargetSize (integer bytes, e.g. 10_000_000); ignored for Quality.</param>
/// <param name="MaxHeight">null = keep source size; never upscales; aspect ratio kept; even dimensions.</param>
/// <param name="StartUs">Optional trim range in microseconds (compress only the selected part).</param>
public sealed record CompressRequest(string SourceArtifactId, CompressMode Mode, long? TargetBytes, QualityPreset Quality,
    VideoCodecChoice Codec, ContainerChoice Container, int? MaxHeight = null, long? StartUs = null, long? EndUs = null);

/// <param name="Exact">false = fast cut without re-encode (snaps to keyframes; UI must say so); true = re-encode for frame accuracy.</param>
public sealed record CutRequest(string SourceArtifactId, long StartUs, long EndUs, bool Exact);
public sealed record ConvertRequest(string SourceArtifactId, VideoCodecChoice Codec, ContainerChoice Container, int? MaxHeight = null);
public sealed record RecordingExportRequest(string SourceArtifactId, long StartUs, long EndUs, bool Gif);

public sealed record SizeEstimate(long EstimatedBytes, long SourceBytes, double ReductionPercent, bool BelowQualityFloor, string? Warning);
public sealed record MediaJobProgress(double Fraction, long ProcessedUs, TimeSpan Elapsed, string Stage);
/// <summary>TargetMet is only true when ActualBytes &lt;= TargetBytes (measured on the finished file, never assumed).</summary>
public sealed record MediaJobResult(bool Succeeded, string? OutputArtifactId, string? OutputPath, long ActualBytes, bool TargetMet,
    int Attempts, string? Error);

public interface IMediaToolsService
{
    Task<MediaJobResult> ExportRecordingAsync(RecordingExportRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new MediaJobResult(false, null, null, 0, false, 0, "Dịch vụ chưa hỗ trợ xuất bản quay."));
    Task<MediaJobResult> AddSoftSubtitleAsync(SoftSubtitleRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new MediaJobResult(false, null, null, 0, false, 0, "Dịch vụ chưa hỗ trợ gắn track phụ đề."));
    Task<MediaJobResult> BurnInAsync(BurnInRequest request, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new MediaJobResult(false, null, null, 0, false, 0, "Dịch vụ chưa hỗ trợ render phụ đề vào video."));
    /// <summary>Instant, no encoding: bitrate math of spec 8.5 (floor(target*0.97), audio share) + quality floor check.</summary>
    Task<SizeEstimate> EstimateAsync(CompressRequest request, CancellationToken cancellationToken = default);
    Task<MediaJobResult> CompressAsync(CompressRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<MediaJobResult> CutAsync(CutRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<MediaJobResult> ConvertAsync(ConvertRequest request, IProgress<MediaJobProgress>? progress = null, CancellationToken cancellationToken = default);
    /// <summary>Writes a PNG to destinationPath (caller-chosen, outside the managed cache); returns the path.</summary>
    Task<string> SnapshotAsync(string sourceArtifactId, long positionUs, string destinationPath, CancellationToken cancellationToken = default);
}
