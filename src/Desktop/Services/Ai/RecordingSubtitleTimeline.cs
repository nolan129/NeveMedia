using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Desktop.Services.Ai;

public static class RecordingSubtitleTimeline
{
    /// <summary>Both anchors and pauses come from the coordinator's single monotonic wall clock (µs).</summary>
    public static IReadOnlyList<SubtitleCue> Map(IReadOnlyList<SubtitleCue> cues, long liveStartWall, long recStartWall,
        long recStopWall, IReadOnlyList<PauseSpan> pauses, long durationUs)
    {
        if (durationUs <= 0 || recStopWall <= recStartWall) return [];
        long offset = checked(liveStartWall - recStartWall), endWall = recStopWall - recStartWall;
        var relative = cues.Where(c => c.Status is SubtitleCueStatus.Final or SubtitleCueStatus.TranslationPending)
            .Select(c => c with { StartUs = Math.Max(0, checked(c.StartUs + offset)), EndUs = Math.Min(endWall, checked(c.EndUs + offset)) })
            .Where(c => c.EndUs > c.StartUs);
        return SubtitleTimeline.Normalize(SubtitleTimeline.RemapPauses(relative, pauses)
            .Select(c => c with { EndUs = Math.Min(durationUs, c.EndUs) })
            .Where(c => c.StartUs < durationUs && c.EndUs > c.StartUs));
    }
}
