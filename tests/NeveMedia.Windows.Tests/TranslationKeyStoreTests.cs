using System.IO;
using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Windows;

namespace NeveMedia.Windows.Tests;

public sealed class TranslationKeyStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Directory.GetCurrentDirectory(), ".translation-key-tests", Guid.NewGuid().ToString("N"));
    private string KeyPath => Path.Combine(directory, "translation-keys.json");
    private const string GoogleKey = "google-key-test-12345678901234567890";
    private const string GeminiKey = "gemini-key-test-12345678901234567890";

    [Fact] public async Task Keys_round_trip_for_current_user_and_never_appear_in_plaintext_file()
    {
        var store = new DpapiTranslationKeyStore(KeyPath);
        Assert.False(await store.HasKeyAsync(TranslationEngines.GoogleNmt)); Assert.Null(await store.GetKeyAsync(TranslationEngines.GoogleNmt));
        await store.SetKeyAsync(TranslationEngines.GoogleNmt, GoogleKey); await store.SetKeyAsync(TranslationEngines.Gemini, GeminiKey);
        var reopened = new DpapiTranslationKeyStore(KeyPath);
        Assert.True(await reopened.HasKeyAsync(TranslationEngines.GoogleNmt)); Assert.Equal(GoogleKey, await reopened.GetKeyAsync(TranslationEngines.GoogleNmt));
        Assert.Equal(GeminiKey, await reopened.GetKeyAsync(TranslationEngines.Gemini));
        string file = await File.ReadAllTextAsync(KeyPath); Assert.DoesNotContain(GoogleKey, file); Assert.DoesNotContain(GeminiKey, file);
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(file)!; Assert.Equal(2, entries.Count);
        Assert.All(entries.Values, value => Assert.NotEmpty(Convert.FromBase64String(value)));
        await reopened.SetKeyAsync(TranslationEngines.GoogleNmt, new string('k', 256));
        Assert.Equal(new string('k', 256), await store.GetKeyAsync(TranslationEngines.GoogleNmt));
        await store.ClearKeyAsync(TranslationEngines.GoogleNmt); Assert.False(await reopened.HasKeyAsync(TranslationEngines.GoogleNmt));
        Assert.Equal(GeminiKey, await reopened.GetKeyAsync(TranslationEngines.Gemini));
        await store.ClearKeyAsync(TranslationEngines.GoogleNmt); Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Theory] [InlineData(20)] [InlineData(256)]
    public async Task Key_length_boundaries_are_accepted(int length)
    {
        var store = new DpapiTranslationKeyStore(KeyPath); string key = new('a', length);
        await store.SetKeyAsync(TranslationEngines.GoogleNmt, key); Assert.Equal(key, await store.GetKeyAsync(TranslationEngines.GoogleNmt));
    }

    [Theory] [InlineData("")] [InlineData("nllb")] [InlineData("qwen")] [InlineData("GOOGLE-NMT")] [InlineData("../key")]
    public async Task Invalid_engine_is_rejected_by_every_operation(string engine)
    {
        var store = new DpapiTranslationKeyStore(KeyPath);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetKeyAsync(engine, GoogleKey));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetKeyAsync(engine));
        await Assert.ThrowsAsync<ArgumentException>(() => store.HasKeyAsync(engine));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ClearKeyAsync(engine)); Assert.False(File.Exists(KeyPath));
    }

    [Theory] [InlineData("")] [InlineData("short")]
    [InlineData("1234567890123456789")] [InlineData("12345678901234567890 ")]
    [InlineData("12345678901234567890\n")] [InlineData("12345678901234567890\r")]
    [InlineData("12345678901234567890\t")] [InlineData("12345678901234567890\u00a0")]
    public async Task Invalid_key_is_rejected_without_echoing_it(string key)
    {
        var store = new DpapiTranslationKeyStore(KeyPath);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => store.SetKeyAsync(TranslationEngines.GoogleNmt, key));
        if (key.Length > 0) Assert.DoesNotContain(key, error.ToString()); Assert.False(File.Exists(KeyPath));
    }

    [Fact] public async Task Overlong_key_is_rejected_and_existing_value_is_preserved()
    {
        var store = new DpapiTranslationKeyStore(KeyPath); await store.SetKeyAsync(TranslationEngines.GoogleNmt, GoogleKey);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetKeyAsync(TranslationEngines.GoogleNmt, new string('x', 257)));
        Assert.Equal(GoogleKey, await store.GetKeyAsync(TranslationEngines.GoogleNmt));
    }

    [Fact] public async Task Concurrent_instances_preserve_both_engines()
    {
        var first = new DpapiTranslationKeyStore(KeyPath); var second = new DpapiTranslationKeyStore(KeyPath);
        await Task.WhenAll(first.SetKeyAsync(TranslationEngines.GoogleNmt, GoogleKey), second.SetKeyAsync(TranslationEngines.Gemini, GeminiKey));
        Assert.Equal(GoogleKey, await second.GetKeyAsync(TranslationEngines.GoogleNmt)); Assert.Equal(GeminiKey, await first.GetKeyAsync(TranslationEngines.Gemini));
    }

    [Fact] public async Task Corrupt_file_is_not_silently_overwritten()
    {
        Directory.CreateDirectory(directory); await File.WriteAllTextAsync(KeyPath, "{bad json");
        var store = new DpapiTranslationKeyStore(KeyPath);
        await Assert.ThrowsAsync<JsonException>(() => store.SetKeyAsync(TranslationEngines.GoogleNmt, GoogleKey));
        Assert.Equal("{bad json", await File.ReadAllTextAsync(KeyPath));
    }

    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
