using NeveMedia.Application.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>
/// Transient text only, on monotonic time. Shows the last two lines that have something to read, or three while nobody can
/// have read the oldest yet: a new sentence moves the previous one up instead of replacing it, and speech that is not
/// translated yet only appears in the small source line.
/// </summary>
public sealed class LiveSubtitlePresentation(TimeProvider time)
{
    private const int Kept = 4;
    private sealed class Line(SubtitleCue cue) { public SubtitleCue Cue = cue; public long Updated; }
    private readonly List<Line> lines = [];
    private bool active, translating;
    private LiveNotice? notice;
    private long noticed;
    private LiveNotice? Notice => notice is { } n && time.GetElapsedTime(noticed).TotalSeconds < n.Seconds ? n : null;

    /// <summary>What was said just before, still on screen while the next sentence is spoken; one line per sentence.</summary>
    public string Previous => Notice is not null ? "" : string.Join('\n', Readable().SkipLast(1).Select(Text));
    public string Primary => Notice?.Title ?? (Readable() is { Count: > 0 } shown ? Text(shown[^1]) : "");
    /// <summary>Source of the newest speech, once the session has translations.</summary>
    public string Secondary => Notice is { } n ? n.Detail : active && translating && lines.LastOrDefault() is { } last && last.Cue.Status != SubtitleCueStatus.Gap &&
        time.GetElapsedTime(last.Updated) < Hold(last) ? last.Cue.SourceText : "";
    public bool IsPartial => Notice is null && Readable() is { Count: > 0 } shown && shown[^1].Cue.Status == SubtitleCueStatus.Partial;
    public bool IsVisible => Notice is not null || Readable().Count > 0 || Secondary.Length > 0;

    /// <summary>Shown instead of subtitles until its time is over or somebody speaks. It outlives <see cref="Stop"/>: it may say why.</summary>
    public void Announce(LiveNotice value) { notice = value; noticed = time.GetTimestamp(); }

    public void Accept(SubtitleCue cue)
    {
        active = true; notice = null;
        translating |= !string.IsNullOrWhiteSpace(cue.TranslatedText);
        var line = lines.Find(l => l.Cue.Id == cue.Id);
        if (line is null)
        {
            // Older than everything still remembered: its moment has passed.
            if (lines.Count == Kept && cue.StartUs < lines[0].Cue.StartUs) return;
            line = new(cue) { Updated = time.GetTimestamp() };
            int at = lines.FindLastIndex(l => l.Cue.StartUs <= cue.StartUs) + 1;
            lines.Insert(at, line);
            if (lines.Count > Kept) lines.RemoveAt(0);
            return;
        }
        if (line.Cue.Revision >= cue.Revision) return;
        // A preview without its translation (busy machine) must not blank a line that is being read.
        if (string.IsNullOrWhiteSpace(cue.TranslatedText)) cue = cue with { TranslatedText = line.Cue.TranslatedText };
        // New words restart the reading time, also when a slow translation arrives after the speech. A mere revision does not.
        if (line.Cue.SourceText != cue.SourceText || line.Cue.TranslatedText != cue.TranslatedText ||
            line.Cue.Status == SubtitleCueStatus.Partial && cue.Status != SubtitleCueStatus.Partial)
            line.Updated = time.GetTimestamp();
        line.Cue = cue;
    }
    public void Stop() { active = translating = false; lines.Clear(); }

    private List<Line> Readable()
    {
        if (!active) return [];
        var shown = lines.Where(l => Text(l).Length > 0 && time.GetElapsedTime(l.Updated) < Hold(l)).ToList();
        bool unread = shown.Count > 2 && time.GetElapsedTime(shown[^3].Updated).TotalSeconds < Math.Max(1, Text(shown[^3]).Length / 17d);
        return shown.TakeLast(unread ? 3 : 2).ToList();
    }
    private string Text(Line line) => line.Cue.Status == SubtitleCueStatus.Gap ? LiveTranscriptRow.GapText :
        !string.IsNullOrWhiteSpace(line.Cue.TranslatedText) ? line.Cue.TranslatedText : translating ? "" : line.Cue.SourceText;
    /// <summary>At least 4 s, longer for long lines (about 15 characters per second), at most 8 s.</summary>
    private TimeSpan Hold(Line line) => TimeSpan.FromSeconds(Math.Clamp(1 + Text(line).Length / 15d, 4, 8));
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
