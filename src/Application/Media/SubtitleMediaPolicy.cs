using NeveMedia.Application.Ai;

namespace NeveMedia.Application.Media;

/// <summary>Shared, pure validation and media-time clipping for subtitle exports.</summary>
public static class SubtitleMediaPolicy
{
    public const int MaximumCues = 50_000;

    public static IReadOnlyList<SubtitleCue> Prepare(IReadOnlyList<SubtitleCue> cues, SubtitleTextMode text,
        long durationUs, long? startUs = null, long? endUs = null, bool allowEmpty = false)
    {
        if (cues is null || cues.Count > MaximumCues || !Enum.IsDefined(text))
            throw new ArgumentException("Danh sách phụ đề không hợp lệ hoặc vượt giới hạn 50.000 cue.");
        long start = startUs ?? 0, end = endUs ?? durationUs;
        if (durationUs <= 0 || start < 0 || end <= start || end > durationUs)
            throw new ArgumentException("Khoảng cắt phải nằm trong thời lượng nguồn.");
        var result = cues.Where(c => c is not null)
            .GroupBy(c => c.Id, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(c => c.EditedByUser).ThenByDescending(c => c.Revision).First())
            .Where(c => c.Status != SubtitleCueStatus.Gap && !string.IsNullOrWhiteSpace(c.SourceText) && c.EndUs > c.StartUs)
            .Select(c => c with { StartUs = Math.Clamp(c.StartUs, start, end) - start, EndUs = Math.Clamp(c.EndUs, start, end) - start })
            .Where(c => c.EndUs > c.StartUs)
            .OrderBy(c => c.StartUs).ThenBy(c => c.EndUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
        if (result.Length == 0 && !allowEmpty) throw new ArgumentException("Không có phụ đề để gắn.");
        return result;
    }

    public static IReadOnlyList<string> Lines(SubtitleCue cue, SubtitleTextMode text)
    {
        string source = cue.SourceText.Trim(), translation = cue.TranslatedText?.Trim() ?? "";
        return text switch
        {
            SubtitleTextMode.Source => [source],
            SubtitleTextMode.Translation => [translation.Length == 0 ? source : translation],
            SubtitleTextMode.Bilingual => translation.Length == 0 ? [source] : [translation, source],
            _ => throw new ArgumentException("Chế độ văn bản phụ đề không hợp lệ.")
        };
    }

    public static void ValidateStyle(BurnInStyle style)
    {
        if (style is null || string.IsNullOrWhiteSpace(style.FontName) || style.FontName.Length > 100 ||
            !style.FontName.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-') ||
            style.PrimaryColor is null || style.PrimaryColor.Length != 6 || !style.PrimaryColor.All(Uri.IsHexDigit) ||
            style.FontSizePercentOfHeight is < 1 or > 15 || style.MarginBottomPercent is < 0 or > 30)
            throw new ArgumentException("Kiểu phụ đề không hợp lệ: kiểm tra font, màu hex, cỡ chữ (1–15%) và lề (0–30%).");
    }

    public static void ValidateLanguage(string language)
    {
        if (language is null || language.Length != 3 || !language.All(char.IsAsciiLetter))
            throw new ArgumentException("Ngôn ngữ phụ đề phải là mã ba chữ cái, ví dụ vie.");
    }
}
