using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NeveMedia.Application.Ai;

public sealed record GlossaryEntry(string Source, string Target, string SourceLang = "*", string TargetLang = "*",
    bool CaseSensitive = false, bool WholeWord = true);
public sealed record GlossaryDocument(bool Enabled, IReadOnlyList<GlossaryEntry> Entries)
{
    public static GlossaryDocument Empty { get; } = new(true, Array.Empty<GlossaryEntry>());
}
public interface IGlossaryStore
{
    Task<GlossaryDocument> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(GlossaryDocument document, CancellationToken cancellationToken = default);
}
public sealed record GlossaryMatch(int Start, int Length, GlossaryEntry Entry);

/// <summary>Pure matching/replacement. Longest terms win overlaps; Han words can adjoin other Han words.</summary>
public static class Glossary
{
    public const int MaximumEntries = 2000;
    public static GlossaryDocument Validate(GlossaryDocument document)
    {
        if (document.Entries is null || document.Entries.Count > MaximumEntries)
            throw new ArgumentException("Chỉ được khai báo tối đa 2000 thuật ngữ.");
        var entries = new List<GlossaryEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.Entries)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Source) || string.IsNullOrWhiteSpace(item.Target) ||
                item.Source.EnumerateRunes().Count() > 80 || item.Target.EnumerateRunes().Count() > 80)
                throw new ArgumentException("Nguồn và đích của thuật ngữ phải có 1–80 ký tự.");
            if (!Language(item.SourceLang) || !Language(item.TargetLang))
                throw new ArgumentException("Mã ngôn ngữ không hợp lệ; dùng mã của ứng dụng hoặc *.");
            var entry = item with { Source = item.Source.Trim().Normalize(), Target = item.Target.Trim().Normalize(),
                SourceLang = item.SourceLang.ToLowerInvariant(), TargetLang = item.TargetLang.ToLowerInvariant() };
            if (!seen.Add(entry.Source + "\0" + entry.SourceLang + "\0" + entry.TargetLang))
                throw new ArgumentException("Trùng thuật ngữ nguồn và cặp ngôn ngữ.");
            entries.Add(entry);
        }
        return new(document.Enabled, entries.AsReadOnly());
    }
    private static bool Language(string? value) => value is not null &&
        Regex.IsMatch(value, @"\A(?:\*|[A-Za-z]{2,3}(?:[-_][A-Za-z]+)*)\z", RegexOptions.CultureInvariant);

    public static IReadOnlyList<GlossaryMatch> Match(string text, IReadOnlyList<GlossaryEntry> entries, string source, string target)
    {
        var candidates = new List<GlossaryMatch>();
        foreach (var entry in entries)
        {
            if ((entry.SourceLang != "*" && !entry.SourceLang.Equals(source, StringComparison.OrdinalIgnoreCase)) ||
                (entry.TargetLang != "*" && !entry.TargetLang.Equals(target, StringComparison.OrdinalIgnoreCase))) continue;
            var comparison = entry.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int position = 0;
            while (position <= text.Length - entry.Source.Length)
            {
                int start = text.IndexOf(entry.Source, position, comparison);
                if (start < 0) break;
                int end = start + entry.Source.Length;
                if (!entry.WholeWord || (!BoundaryInside(text, start) && !BoundaryInside(text, end)))
                    candidates.Add(new(start, entry.Source.Length, entry));
                position = start + 1;
            }
        }
        var chosen = new List<GlossaryMatch>();
        var occupied = new bool[text.Length];
        foreach (var candidate in candidates.OrderByDescending(m => m.Length).ThenBy(m => m.Start))
        {
            var range = occupied.AsSpan(candidate.Start, candidate.Length);
            if (range.Contains(true)) continue;
            range.Fill(true); chosen.Add(candidate);
        }
        return chosen.OrderBy(m => m.Start).ToArray();
    }
    private static bool BoundaryInside(string text, int at)
    {
        if (at == 0 || at == text.Length) return false;
        var left = Rune.GetRuneAt(text, char.IsLowSurrogate(text[at - 1]) ? at - 2 : at - 1);
        var right = Rune.GetRuneAt(text, at);
        static bool Han(Rune r) => r.Value is >= 0x3400 and <= 0x9fff or >= 0x20000 and <= 0x2fa1f;
        static bool Word(Rune r) => Rune.IsLetterOrDigit(r) || r.Value == '_' || Rune.GetUnicodeCategory(r) is
            UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        return Word(left) && Word(right) && !Han(left) && !Han(right);
    }
    public static string Replace(string text, IReadOnlyList<GlossaryMatch> matches, Func<GlossaryEntry, string> replacement)
    {
        var result = new StringBuilder();
        int end = 0;
        foreach (var match in matches)
        {
            result.Append(text, end, match.Start - end).Append(replacement(match.Entry));
            end = match.Start + match.Length;
        }
        return result.Append(text, end, text.Length - end).ToString();
    }
    public static IReadOnlyList<GlossaryEntry> Relevant(GlossaryDocument document, IEnumerable<string> texts, string source, string target) =>
        !document.Enabled ? [] : texts.SelectMany(t => Match(t, document.Entries, source, target)).Select(m => m.Entry).Distinct().ToArray();
}
