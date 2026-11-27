using System.Globalization;
using System.Text;

namespace NeveMedia.Application.Ai;

public static class SubtitleExporter
{
    public static string Export(IEnumerable<SubtitleCue> cues, string format, bool includeSource = true, bool includeTranslation = true)
    {
        format = format.ToLowerInvariant();
        if (format is not ("srt" or "vtt" or "txt")) throw new ArgumentException("Định dạng phụ đề không được hỗ trợ.", nameof(format));
        var output = new StringBuilder(format == "vtt" ? "WEBVTT\n\n" : "");
        int index = 0;
        foreach (var cue in SubtitleTimeline.Normalize(cues))
        {
            var lines = new List<string>();
            if (includeSource) lines.Add(Clean(cue.SourceText));
            if (includeTranslation && !string.IsNullOrWhiteSpace(cue.TranslatedText)) lines.Add(Clean(cue.TranslatedText));
            lines.RemoveAll(string.IsNullOrWhiteSpace);
            if (lines.Count == 0) continue;
            if (format != "txt")
            {
                // Millisecond rounding must not collapse a sub-millisecond cue.
                long startMs = cue.StartUs / 1000, endMs = Math.Max(startMs + 1, cue.EndUs / 1000);
                if (format == "srt") output.Append(++index).Append('\n');
                output.Append(Time(startMs, format == "srt" ? ',' : '.')).Append(" --> ")
                    .Append(Time(endMs, format == "srt" ? ',' : '.')).Append('\n');
            }
            foreach (string line in lines) output.Append(format == "vtt" ? EscapeVtt(line) : line).Append('\n');
            if (format != "txt") output.Append('\n');
        }
        return output.ToString();
    }

    public static byte[] ExportUtf8(IEnumerable<SubtitleCue> cues, string format, bool includeSource = true, bool includeTranslation = true) =>
        new UTF8Encoding(false, true).GetBytes(Export(cues, format, includeSource, includeTranslation));
    private static string Clean(string text) => text.Replace("\r", " ").Replace("\n", " ").Replace("\0", "").Trim();
    private static string EscapeVtt(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    private static string Time(long ms, char separator) => string.Create(CultureInfo.InvariantCulture,
        $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}{separator}{ms % 1000:000}");
}
