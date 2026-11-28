using System.Globalization;
using System.Text;
using NeveMedia.Application.Ai;

namespace NeveMedia.Application.Media;

public static class SubtitleAssWriter
{
    public static string Write(IReadOnlyList<SubtitleCue> cues, SubtitleTextMode text, BurnInStyle style,
        int width, int height, long durationUs, long? startUs = null, long? endUs = null)
    {
        SubtitleMediaPolicy.ValidateStyle(style);
        if (width < 2 || height < 2) throw new ArgumentException("Kích thước video không hợp lệ.");
        var prepared = SubtitleMediaPolicy.Prepare(cues, text, durationUs, startUs, endUs);
        int fontSize = Math.Max(1, (int)Math.Round(height * style.FontSizePercentOfHeight / 100m));
        int margin = (int)Math.Round(height * style.MarginBottomPercent / 100m);
        string rgb = style.PrimaryColor;
        string color = "&H00" + rgb[4..6] + rgb[2..4] + rgb[..2];
        var output = new StringBuilder();
        output.Append(CultureInfo.InvariantCulture, $"[Script Info]\nScriptType: v4.00+\nPlayResX: {width}\nPlayResY: {height}\nWrapStyle: 2\nScaledBorderAndShadow: yes\n\n[V4+ Styles]\n");
        output.Append("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
        output.Append(CultureInfo.InvariantCulture, $"Style: Default,{style.FontName},{fontSize},{color},&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,{(style.OutlineBox ? 3 : 1)},2,0,2,{width / 20},{width / 20},{margin},1\n\n[Events]\n");
        output.Append("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
        foreach (var cue in prepared)
        {
            long start = cue.StartUs / 10_000, end = Math.Max(start + 1, cue.EndUs / 10_000);
            string value = string.Join(@"\N", SubtitleMediaPolicy.Lines(cue, text)
                .SelectMany(line => Wrap(line, width * .9 / fontSize)).Select(Escape));
            output.Append(CultureInfo.InvariantCulture, $"Dialogue: 0,{Time(start)},{Time(end)},Default,,0,0,0,,{value}\n");
        }
        return output.ToString();
    }

    public static byte[] WriteUtf8(IReadOnlyList<SubtitleCue> cues, SubtitleTextMode text, BurnInStyle style,
        int width, int height, long durationUs, long? startUs = null, long? endUs = null) =>
        new UTF8Encoding(false, true).GetBytes(Write(cues, text, style, width, height, durationUs, startUs, endUs));

    private static string Time(long cs) => string.Create(CultureInfo.InvariantCulture,
        $"{cs / 360_000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}");

    // libass does not decode \\\\ as one literal backslash. An invisible WORD JOINER prevents
    // user text such as \\N/\\h from becoming an ASS escape while keeping the backslash visible.
    private static string Escape(string text) => text.Replace("\\", "\\\u2060").Replace("{", "\\{").Replace("}", "\\}");

    // Estimate Latin glyphs at .55 em and CJK at 1 em. Balance at most two lines per language;
    // no text is truncated when a cue is too long to fit the two-line preset.
    private static IEnumerable<string> Wrap(string text, double maxEm)
    {
        var explicitLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Select(s => string.Join(" ", s.Replace('\0', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(s => s.Length > 0).ToArray();
        string clean = string.Join(" ", explicitLines);
        var elements = new List<string>();
        var iterator = StringInfo.GetTextElementEnumerator(clean);
        while (iterator.MoveNext()) elements.Add(iterator.GetTextElement());
        double Width(string s) => char.GetUnicodeCategory(s, 0) is UnicodeCategory.NonSpacingMark ? 0 : char.ConvertToUtf32(s, 0) >= 0x2E80 ? 1 : .55;
        double total = elements.Sum(Width);
        if (explicitLines.Length == 2 && explicitLines.All(s => s.Sum(c => c >= 0x2E80 ? 1 : .55) <= maxEm)) return explicitLines;
        if (total <= maxEm && explicitLines.Length <= 1 || elements.Count < 2) return [clean];
        double used = 0; int split = 1;
        for (int i = 0; i < elements.Count - 1; i++)
        {
            used += Width(elements[i]); split = i + 1;
            if (used >= total / 2) break;
        }
        // Prefer a nearby word boundary without splitting surrogate pairs or combining marks.
        int boundary = Enumerable.Range(1, elements.Count - 1).Where(i => elements[i] == " ")
            .OrderBy(i => Math.Abs(i - split)).FirstOrDefault();
        if (boundary > 0 && Math.Abs(boundary - split) <= Math.Max(3, elements.Count / 5)) split = boundary;
        return [string.Concat(elements.Take(split)).Trim(), string.Concat(elements.Skip(split)).Trim()];
    }
}
