using NeveMedia.Domain;

namespace NeveMedia.Application.Ai;

/// <summary>Pure media-time operations. Pause spans use the capture clock, in microseconds.</summary>
public static class SubtitleTimeline
{
    public static IReadOnlyList<SubtitleCue> Normalize(IEnumerable<SubtitleCue> cues)
    {
        var ordered = cues.Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.SourceText))
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(c => c.EditedByUser).ThenByDescending(c => c.Revision).First())
            .Select(Clamp).OrderBy(c => c.StartUs).ThenBy(c => c.EndUs).ThenBy(c => c.Id, StringComparer.Ordinal);
        var result = new List<SubtitleCue>();
        var speechEnds = new Dictionary<(string Language, string Text, string? Translation), long>();
        foreach (var cue in ordered)
        {
            // Only repeated overlapping speech is duplicate; the same words later are legitimate.
            var key = (cue.SourceLanguage, cue.SourceText, cue.TranslatedText);
            if (!cue.EditedByUser && speechEnds.TryGetValue(key, out long previousEnd) && previousEnd > cue.StartUs) continue;
            result.Add(cue);
            if (!cue.EditedByUser) speechEnds[key] = cue.EndUs;
        }
        return result;
    }

    public static SubtitleCue Clamp(SubtitleCue cue)
    {
        long start = Math.Clamp(cue.StartUs, 0, long.MaxValue - 1);
        return cue with { StartUs = start, EndUs = Math.Max(start + 1, cue.EndUs),
            SourceText = cue.SourceText.Trim(), TranslatedText = cue.TranslatedText?.Trim() };
    }

    public static IReadOnlyList<SubtitleCue> Offset(IEnumerable<SubtitleCue> cues, long offsetUs) =>
        Normalize(cues.Select(c => c with { StartUs = checked(c.StartUs + offsetUs), EndUs = checked(c.EndUs + offsetUs) }));

    public static IReadOnlyList<SubtitleCue> Split(SubtitleCue cue, long atUs, int sourceCharacterIndex, int? translatedCharacterIndex = null)
    {
        if (atUs <= cue.StartUs || atUs >= cue.EndUs || sourceCharacterIndex <= 0 || sourceCharacterIndex >= cue.SourceText.Length)
            throw new ArgumentOutOfRangeException(nameof(atUs));
        if (cue.TranslatedText is not null && (translatedCharacterIndex is null || translatedCharacterIndex <= 0 || translatedCharacterIndex >= cue.TranslatedText.Length))
            throw new ArgumentException("Chọn vị trí tách bản dịch; không suy đoán bản dịch.");
        string? left = cue.TranslatedText?[..translatedCharacterIndex!.Value], right = cue.TranslatedText?[translatedCharacterIndex!.Value..];
        return Normalize([cue with { EndUs = atUs, SourceText = cue.SourceText[..sourceCharacterIndex], TranslatedText = left, EditedByUser = true, Revision = checked(cue.Revision + 1) },
            cue with { Id = Guid.NewGuid().ToString(), StartUs = atUs, SourceText = cue.SourceText[sourceCharacterIndex..], TranslatedText = right, EditedByUser = true, Revision = checked(cue.Revision + 1) }]);
    }

    public static SubtitleCue Merge(IEnumerable<SubtitleCue> cues)
    {
        var list = Normalize(cues);
        if (list.Count == 0) throw new ArgumentException("Không có cue để gộp.");
        if (list.Select(c => c.SourceLanguage).Distinct().Count() != 1) throw new ArgumentException("Cue khác ngôn ngữ.");
        bool translated = list.All(c => !string.IsNullOrWhiteSpace(c.TranslatedText));
        bool translationExpected = list.Any(c => c.TranslatedText is not null || c.Status == SubtitleCueStatus.TranslationPending);
        return list[0] with { EndUs = list.Max(c => c.EndUs), SourceText = string.Join(" ", list.Select(c => c.SourceText)),
            TranslatedText = translated ? string.Join(" ", list.Select(c => c.TranslatedText)) : null,
            Status = translated || !translationExpected ? SubtitleCueStatus.Final : SubtitleCueStatus.TranslationPending,
            Revision = checked(list.Max(c => c.Revision) + 1), EditedByUser = true };
    }

    public static IReadOnlyList<SubtitleCue> RemapPauses(IEnumerable<SubtitleCue> cues, IEnumerable<PauseSpan> pauses)
    {
        var spans = new List<PauseSpan>();
        foreach (var span in pauses.OrderBy(s => s.StartUs))
        {
            if (span.StartUs < 0 || span.EndUs <= span.StartUs) throw new ArgumentException("Khoảng Pause không hợp lệ.");
            if (spans.Count > 0 && span.StartUs <= spans[^1].EndUs) spans[^1] = spans[^1] with { EndUs = Math.Max(spans[^1].EndUs, span.EndUs) };
            else spans.Add(span);
        }
        var output = new List<SubtitleCue>();
        foreach (var cue in Normalize(cues))
        {
            long cursor = cue.StartUs, removed = 0;
            int part = 0;
            foreach (var pause in spans)
            {
                if (pause.EndUs <= cursor) { removed = checked(removed + pause.EndUs - pause.StartUs); continue; }
                if (pause.StartUs >= cue.EndUs) break;
                if (pause.StartUs > cursor) Add(cursor, pause.StartUs, removed);
                cursor = Math.Max(cursor, pause.EndUs);
                removed = checked(removed + pause.EndUs - pause.StartUs);
                if (cursor >= cue.EndUs) break;
            }
            if (cursor < cue.EndUs) Add(cursor, cue.EndUs, removed);
            void Add(long start, long end, long delta) => output.Add(cue with
            { Id = part++ == 0 ? cue.Id : cue.Id + ":" + part, StartUs = start - delta, EndUs = end - delta });
        }
        return Normalize(output);
    }

    /// <summary>User edits win by ID or intersecting media interval. Neither input is modified.</summary>
    public static IReadOnlyList<SubtitleCue> PreserveEdits(IEnumerable<SubtitleCue> generated, IEnumerable<SubtitleCue> previous)
    {
        var edits = Normalize(previous.Where(c => c.EditedByUser));
        var ids = edits.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var intervals = new List<(long Start, long End)>();
        foreach (var edit in edits)
        {
            if (intervals.Count > 0 && edit.StartUs <= intervals[^1].End)
                intervals[^1] = (intervals[^1].Start, Math.Max(intervals[^1].End, edit.EndUs));
            else intervals.Add((edit.StartUs, edit.EndUs));
        }
        return Normalize(Normalize(generated).Where(c => !ids.Contains(c.Id) && !Overlaps(c)).Concat(edits));
        bool Overlaps(SubtitleCue cue)
        {
            int low = 0, high = intervals.Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (intervals[mid].Start < cue.EndUs) low = mid + 1; else high = mid;
            }
            return low > 0 && intervals[low - 1].End > cue.StartUs;
        }
    }
}
