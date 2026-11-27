using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class TranslationUsageMeterTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact] public async Task Counts_are_persisted_per_engine_and_limits_are_explicit()
    {
        using var temp = new AiTemp(); var path = Path.Combine(temp.Root, "usage.json"); var clock = new Clock();
        var meter = new TranslationUsageMeter(path, clock);
        Assert.Equal(new(TranslationEngines.GoogleNmt, 0, 500_000), await meter.GetAsync(TranslationEngines.GoogleNmt));
        await meter.AddAsync(TranslationEngines.GoogleNmt, 123); await meter.AddAsync(TranslationEngines.GoogleNmt, 456);
        await meter.AddAsync(TranslationEngines.Gemini, 80);
        var reopened = new TranslationUsageMeter(path, clock);
        Assert.Equal(new(TranslationEngines.GoogleNmt, 579, 500_000), await reopened.GetAsync(TranslationEngines.GoogleNmt));
        Assert.Equal(new(TranslationEngines.Gemini, 80, 0), await reopened.GetAsync(TranslationEngines.Gemini));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }

    [Fact] public async Task Utc_month_boundary_resets_both_engines_and_new_addition_is_persisted()
    {
        using var temp = new AiTemp(); var path = Path.Combine(temp.Root, "usage.json"); var clock = new Clock();
        var meter = new TranslationUsageMeter(path, clock);
        await meter.AddAsync(TranslationEngines.GoogleNmt, 499_999); await meter.AddAsync(TranslationEngines.Gemini, 99);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(0, (await meter.GetAsync(TranslationEngines.GoogleNmt)).CharactersThisMonth);
        Assert.Equal(0, (await meter.GetAsync(TranslationEngines.Gemini)).CharactersThisMonth);
        await meter.AddAsync(TranslationEngines.GoogleNmt, 10);
        Assert.Equal(10, (await new TranslationUsageMeter(path, clock).GetAsync(TranslationEngines.GoogleNmt)).CharactersThisMonth);
        Assert.Equal(0, (await meter.GetAsync(TranslationEngines.Gemini)).CharactersThisMonth);
    }

    [Fact] public async Task Concurrent_instances_do_not_lose_increments()
    {
        using var temp = new AiTemp(); var path = Path.Combine(temp.Root, "usage.json"); var clock = new Clock();
        var first = new TranslationUsageMeter(path, clock); var second = new TranslationUsageMeter(path, clock);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => (i % 2 == 0 ? first : second).AddAsync(TranslationEngines.GoogleNmt, 1)));
        Assert.Equal(40, (await first.GetAsync(TranslationEngines.GoogleNmt)).CharactersThisMonth);
    }

    [Fact] public async Task Invalid_input_is_rejected_and_corruption_does_not_reset_usage()
    {
        using var temp = new AiTemp(); var path = Path.Combine(temp.Root, "usage.json"); var meter = new TranslationUsageMeter(path);
        await Assert.ThrowsAsync<ArgumentException>(() => meter.GetAsync("qwen"));
        await Assert.ThrowsAsync<ArgumentException>(() => meter.AddAsync("unknown", 5));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => meter.AddAsync(TranslationEngines.GoogleNmt, -1));
        Assert.False(File.Exists(path)); await File.WriteAllTextAsync(path, "{bad json");
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => meter.AddAsync(TranslationEngines.GoogleNmt, 4));
        Assert.Equal("{bad json", await File.ReadAllTextAsync(path));
    }
}
