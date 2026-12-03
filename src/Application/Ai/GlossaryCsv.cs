using System.Text;

namespace NeveMedia.Application.Ai;

public sealed record GlossaryImport(IReadOnlyList<GlossaryEntry> Entries, int SkippedRows);

public static class GlossaryCsv
{
    public const string Header = "source,target,sourceLang,targetLang,caseSensitive,wholeWord";
    public static string Export(IEnumerable<GlossaryEntry> entries)
    {
        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        return Header + "\r\n" + string.Concat(entries.Select(e => string.Join(",", new[] { e.Source, e.Target, e.SourceLang,
            e.TargetLang, e.CaseSensitive.ToString().ToLowerInvariant(), e.WholeWord.ToString().ToLowerInvariant() }.Select(Quote)) + "\r\n"));
    }
    public static GlossaryImport Import(string csv, IReadOnlyList<GlossaryEntry>? existing = null)
    {
        var accepted = (existing ?? []).ToList();
        var added = new List<GlossaryEntry>();
        int skipped = 0;
        bool first = true;
        foreach (var (cells, valid) in Rows(csv.TrimStart('\ufeff')))
        {
            if (first && valid && string.Join(",", cells).Equals(Header, StringComparison.OrdinalIgnoreCase)) { first = false; continue; }
            first = false;
            if (!valid || cells.Count != 6 || !bool.TryParse(cells[4], out bool sensitive) || !bool.TryParse(cells[5], out bool whole))
            { skipped++; continue; }
            try
            {
                var entry = new GlossaryEntry(cells[0], cells[1], cells[2], cells[3], sensitive, whole);
                var validated = Glossary.Validate(new(true, accepted.Append(entry).ToArray()));
                entry = validated.Entries[^1];
                accepted.Add(entry); added.Add(entry);
            }
            catch (ArgumentException) { skipped++; }
        }
        return new(added, skipped);
    }
    private static IEnumerable<(List<string> Cells, bool Valid)> Rows(string csv)
    {
        var cells = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, closed = false, valid = true, started = false;
        for (int i = 0; i < csv.Length; i++)
        {
            char c = csv[i]; started = true;
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < csv.Length && csv[i + 1] == '"') { field.Append('"'); i++; }
                else { quoted = false; closed = true; }
            }
            else if (c == ',') { cells.Add(field.ToString()); field.Clear(); closed = false; }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                cells.Add(field.ToString()); yield return (cells, valid);
                cells = []; field.Clear(); closed = false; valid = true; started = false;
            }
            else if (c == '"' && field.Length == 0 && !closed) quoted = true;
            else { if (c == '"' || closed) valid = false; field.Append(c); }
        }
        if (started) { cells.Add(field.ToString()); yield return (cells, valid && !quoted); }
    }
}
