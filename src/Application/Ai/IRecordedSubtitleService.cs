namespace NeveMedia.Application.Ai;

/// <summary>Publish already captured cues as a new child of a Ready media artifact; no worker is needed.</summary>
public interface IRecordedSubtitleService
{
    Task<SubtitleResult> SaveRecordedCuesAsync(string mediaArtifactId, IReadOnlyList<SubtitleCue> cues,
        bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default);
}
