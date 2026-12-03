using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

internal static class CloudGlossary
{
    private const string OpeningMarks = "\"'“”‘’([{«»—–-";
    private const string SentenceOpeners = ".!?…。！？:;";

    /// <summary>Only whitespace/quotes/dashes separate the position from the text start, a line break or a sentence-ending mark.</summary>
    internal static bool SentenceStart(string text, int position)
    {
        int i = position - 1;
        while (i >= 0 && (char.IsWhiteSpace(text[i]) || OpeningMarks.Contains(text[i])))
        {
            if (text[i] == '\n') return true;
            i--;
        }
        return i < 0 || SentenceOpeners.Contains(text[i]);
    }

    private static string FirstLetterUpper(string term) => char.ToUpperInvariant(term[0]) + term[1..];

    private static string DisplayTarget(string text, int start, string term) =>
        term.Length > 0 && char.IsLower(term[0]) && start < text.Length && char.IsUpper(text[start]) && SentenceStart(text, start)
            ? FirstLetterUpper(term) : term;

    /// <summary>Exact target occurrences, or (only at a sentence opening) the first-letter capital form of a lower-case target.</summary>
    internal static int CountTerm(string text, string term)
    {
        int count = 0, at = 0;
        while (term.Length > 0 && (at = text.IndexOf(term, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            string actual = text.Substring(at, term.Length);
            if (actual == term || (char.IsLower(term[0]) && actual == FirstLetterUpper(term) && SentenceStart(text, at))) count++;
            at += term.Length;
        }
        return count;
    }

    public static string CanonicalizeTargets(string translated, IReadOnlyList<GlossaryMatch> matches)
    {
        var targets = matches.Select(m => new GlossaryEntry(m.Entry.Target, m.Entry.Target)).Distinct().ToArray();
        var found = Glossary.Match(translated, targets, "", "");
        for (int i = found.Count - 1; i >= 0; i--)
        {
            var m = found[i];
            translated = translated[..m.Start] + DisplayTarget(translated, m.Start, m.Entry.Target) + translated[(m.Start + m.Length)..];
        }
        return translated;
    }
    public static void RequireTargets(string translated, IReadOnlyList<GlossaryMatch> matches)
    {
        foreach (var group in matches.GroupBy(m => m.Entry.Target))
        {
            int count = CountTerm(translated, group.Key);
            if (count < group.Count()) throw new TranslationException("GlossaryNotRetained", "Engine không giữ đủ thuật ngữ; đã giữ câu gốc để kiểm tra.");
        }
    }
}
