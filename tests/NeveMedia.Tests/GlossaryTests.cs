using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public sealed class GlossaryTests
{
    [Theory]
    [InlineData("cat Cat cats scatter", "cat", false, true, 2)]
    [InlineData("cat Cat cats scatter", "cat", true, true, 1)]
    [InlineData("cat Cat cats scatter", "cat", false, false, 4)]
    [InlineData("Đặng đặng ĐặngX", "đặng", false, true, 2)]
    [InlineData("这个神经网络可以识别图像", "神经网络", false, true, 1)]
    [InlineData("𠀀神经网络𠀁", "神经网络", false, true, 1)]
    public void Unicode_case_and_word_boundaries(string text, string term, bool sensitive, bool whole, int expected) =>
        Assert.Equal(expected, Glossary.Match(text, [new(term, "đích", CaseSensitive: sensitive, WholeWord: whole)], "en", "vi").Count);

    [Fact] public void Longest_term_wins_even_when_a_shorter_term_starts_earlier()
    {
        var entries = new GlossaryEntry[] { new("New York", "NY"), new("York City", "YC"), new("New York City", "thành phố"), new("City", "phố") };
        var found = Glossary.Match("New York City and City", entries, "en", "vi");
        Assert.Equal(new[] { "New York City", "City" }, found.Select(m => m.Entry.Source));
        Assert.Equal("thành phố and phố", Glossary.Replace("New York City and City", found, e => e.Target));
    }
    [Fact] public void Language_pairs_and_disabled_filter_relevant_entries_only()
    {
        var doc = new GlossaryDocument(true, [new("hello", "xin chào", "en", "vi"), new("hello", "bonjour", "en", "fr"), new("world", "thế giới")]);
        Assert.Single(Glossary.Relevant(doc, ["hello", "hello"], "en", "vi"));
        Assert.Empty(Glossary.Relevant(doc with { Enabled = false }, ["hello world"], "en", "vi"));
    }
    [Fact] public void Validation_normalizes_and_rejects_duplicate_pair_lengths_and_limit()
    {
        Assert.Equal("Đặng", Glossary.Validate(new(true, [new("Đặng".Normalize(System.Text.NormalizationForm.FormD), "đích")])).Entries[0].Source);
        Assert.Throws<ArgumentException>(() => Glossary.Validate(new(true, [new("cat", "mèo"), new("CAT", "khác", CaseSensitive: true)])));
        Assert.Throws<ArgumentException>(() => Glossary.Validate(new(true, [new(new string('a', 81), "x")])));
        Assert.Throws<ArgumentException>(() => Glossary.Validate(new(true, [new("a", "x", "bad code")])));
        Assert.Throws<ArgumentException>(() => Glossary.Validate(new(true, Enumerable.Range(0, 2001).Select(i => new GlossaryEntry("term" + i, "x")).ToArray())));
        Assert.Equal(2000, Glossary.Validate(new(true, Enumerable.Range(0, 2000).Select(i => new GlossaryEntry("term" + i, "x")).ToArray())).Entries.Count);
    }
    [Fact] public void Csv_round_trip_quotes_commas_newlines_and_Vietnamese()
    {
        GlossaryEntry[] entries = [new("tên, \"riêng\"\nx", "đích\r\ny", "en", "vi", true, false), new("神经网络", "mạng nơ ron")];
        var result = GlossaryCsv.Import("\ufeff" + GlossaryCsv.Export(entries));
        Assert.Equal(entries, result.Entries); Assert.Equal(0, result.SkippedRows);
    }
    [Fact] public void Csv_skips_invalid_duplicate_and_unclosed_records()
    {
        var result = GlossaryCsv.Import(GlossaryCsv.Header + "\ncat,mèo,en,vi,false,true\ncat,trùng,en,vi,true,true\ninvalid\nbird,chim,*,*,false,true\n\"unfinished");
        Assert.Equal(2, result.Entries.Count); Assert.Equal(3, result.SkippedRows);
        Assert.Equal(2, GlossaryCsv.Import(GlossaryCsv.Header + "\ncat,mèo,en,vi,false,true\nbird,chim,*,*,maybe,true", [new("cat", "x", "en", "vi")]).SkippedRows);
    }
    [Fact] public async Task Store_is_lazy_one_record_durable_and_recovers_corruption()
    {
        using var fixture = new StorageFixture();
        var store = new GlossaryStore(fixture.Store);
        Assert.Empty((await store.LoadAsync()).Entries);
        await store.SaveAsync(new(false, [new("hello", "xin chào")]));
        var reopened = await new GlossaryStore(fixture.Store).LoadAsync();
        Assert.False(reopened.Enabled); Assert.Equal("xin chào", Assert.Single(reopened.Entries).Target);
        await fixture.Store.ExecuteAsync(s => { s.SetSetting(GlossaryStore.SettingKey, "{broken"); return Task.FromResult(true); });
        Assert.Empty((await new GlossaryStore(fixture.Store).LoadAsync()).Entries);
        Assert.Single((await store.LoadAsync()).Entries); // cached immutable snapshot
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new(true, [new("", "bad")])));
        Assert.Single((await store.LoadAsync()).Entries);
    }
}
