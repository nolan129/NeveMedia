namespace NeveMedia.Application.Ai;

/// <summary>Lightweight versioned editing; independent of AI workers and live activity.</summary>
public interface ISubtitleEditService
{
    Task<SubtitleResult> SaveEditsAsync(string baseCuesArtifactId, IReadOnlyList<SubtitleCue> edited,
        bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default);
}

public static class SubtitleEdits
{
    /// <summary>Validate before normalization so malformed edits cannot silently disappear or be clamped into validity.</summary>
    public static IReadOnlyList<SubtitleCue> Prepare(IReadOnlyList<SubtitleCue> edited,
        IReadOnlyList<SubtitleCue> previous, long durationUs = 0, int maximumCues = 100_000)
    {
        ArgumentNullException.ThrowIfNull(edited);
        if (edited.Count > maximumCues) throw new ArgumentException("Số cue vượt ngân sách output phụ đề.");
        var originals = previous.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SubtitleCue>(edited.Count);
        foreach (var cue in edited)
        {
            if (cue is null || string.IsNullOrWhiteSpace(cue.Id) || !ids.Add(cue.Id) ||
                string.IsNullOrWhiteSpace(cue.SourceText) || string.IsNullOrWhiteSpace(cue.SourceLanguage) ||
                cue.SourceLanguage.Length > 12 || cue.Revision < 1 || cue.StartUs < 0 || cue.EndUs <= cue.StartUs ||
                durationUs > 0 && cue.EndUs > durationUs ||
                cue.Status is not (SubtitleCueStatus.Final or SubtitleCueStatus.TranslationPending or SubtitleCueStatus.Gap))
                throw new ArgumentException("Cue không hợp lệ: ID duy nhất, chữ gốc, ngôn ngữ và thời gian 0 ≤ bắt đầu < kết thúc ≤ thời lượng nguồn.");
            var clean = SubtitleTimeline.Clamp(cue);
            if (originals.TryGetValue(cue.Id, out var old))
                result.Add(SameContent(clean, old) ? old : clean with { EditedByUser = true, Revision = checked(old.Revision + 1) });
            else result.Add(clean with { EditedByUser = true });
        }
        return SubtitleTimeline.Normalize(result);
    }

    public static bool SameContent(SubtitleCue a, SubtitleCue b) => a.Id == b.Id && a.StartUs == b.StartUs && a.EndUs == b.EndUs &&
        a.SourceText == b.SourceText && a.TranslatedText == b.TranslatedText && a.SourceLanguage == b.SourceLanguage && a.Status == b.Status;
}
