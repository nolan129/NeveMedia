using System.Text;

namespace NeveMedia.Infrastructure.Ocr;

public static class OcrText
{
    // Count Unicode scalars, not UTF-16 code units (extensions B-I use surrogate pairs).
    public static bool IsCjk(Rune rune) => rune.Value is >= 0x3400 and <= 0x4DBF
        or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF
        or >= 0x20000 and <= 0x2FA1F or >= 0x30000 and <= 0x323AF;

    public static double CjkRatio(string text)
    {
        int total = 0, cjk = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) continue;
            total++;
            if (IsCjk(rune)) cjk++;
        }
        return total == 0 ? 0 : (double)cjk / total;
    }

    /// <summary>Null means that engine failed or was unavailable. Empty text is a valid result.</summary>
    public static OcrResult SelectAuto(OcrResult? tesseract, OcrResult? windows)
    {
        if (windows is not null && (tesseract is null || CjkRatio(windows.Text) >= 0.30)) return windows;
        return tesseract ?? throw new InvalidOperationException("Cả hai engine OCR đều không nhận dạng được ảnh.");
    }

    public static string JoinWords(IEnumerable<string> words)
    {
        var result = new StringBuilder();
        Rune? previous = null;
        foreach (string word in words)
        {
            var runes = word.Trim().EnumerateRunes().ToArray();
            if (runes.Length == 0) continue;
            if (previous is { } last && !(IsCjk(last) && IsCjk(runes[0]))) result.Append(' ');
            result.Append(word.Trim());
            previous = runes[^1];
        }
        return result.ToString();
    }

    public static string JoinLines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);
}
