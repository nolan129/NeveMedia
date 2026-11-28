using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Transient text only. Uses monotonic time; translation revisions do not prolong silence.</summary>
public sealed class LiveSubtitlePresentation(TimeProvider time)
{
    private SubtitleCue? latest;
    private long updated;
    private bool active;
    public string Primary => latest is null ? "" : latest.Status == SubtitleCueStatus.Gap ? LiveTranscriptRow.GapText :
        string.IsNullOrWhiteSpace(latest.TranslatedText) ? latest.SourceText : latest.TranslatedText;
    public string Secondary => latest is { TranslatedText.Length: > 0 } ? latest.SourceText : "";
    public bool IsPartial => latest?.Status == SubtitleCueStatus.Partial;
    public bool IsVisible => active && latest is not null && time.GetElapsedTime(updated) < TimeSpan.FromSeconds(4);
    public void Accept(SubtitleCue cue)
    {
        if (latest is { } old)
        {
            if (old.Id == cue.Id && old.Revision >= cue.Revision) return;
            if (old.Id != cue.Id && cue.StartUs < old.StartUs) return;
        }
        if (latest is null || latest.Id != cue.Id || latest.SourceText != cue.SourceText ||
            latest.Status == SubtitleCueStatus.Partial && cue.Status != SubtitleCueStatus.Partial)
            updated = time.GetTimestamp();
        latest = cue; active = true;
    }
    public void Stop() { active = false; latest = null; }
}

public sealed record LiveTranscriptRow(SubtitleCue Cue)
{
    public const string GapText = "— bỏ qua đoạn do quá tải —";
    public string Id => Cue.Id;
    public bool IsPartial => Cue.Status == SubtitleCueStatus.Partial;
    public double Opacity => IsPartial ? 0.55 : 1;
    public string Text => Cue.Status == SubtitleCueStatus.Gap ? GapText : Cue.SourceText +
        (string.IsNullOrWhiteSpace(Cue.TranslatedText) ? "" : "\n" + Cue.TranslatedText);
}

public sealed class LiveTranscriptScroll
{
    public bool Follow { get; private set; } = true;
    public void UserScrolled(double offset, double scrollableHeight) => Follow = scrollableHeight - offset <= 2;
    public void Resume() => Follow = true;
}
