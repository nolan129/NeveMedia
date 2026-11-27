using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

internal static class TranslationUiFixture
{
    public static Assembly Desktop => ((object)SubtitleFixture.Session()).GetType().Assembly;
    public static dynamic Settings(Keys keys, Meter meter, Translator? google = null,
        TranslationEngineChoice? saved = null, Func<TranslationEngineChoice, Task>? persist = null, TimeSpan? timeout = null)
    {
        Func<Task<TranslationEngineChoice>> load = () => Task.FromResult(saved ?? TranslationEngineChoice.Default);
        return Activator.CreateInstance(Desktop.GetType("NeveMedia.Desktop.ViewModels.TranslationSettingsViewModel", true)!,
            keys, meter, new ITextTranslator[] { google ?? new(), new Translator(TranslationEngines.Gemini) }, load,
            persist ?? (_ => Task.CompletedTask), timeout)!;
    }
    internal sealed class Keys : ITranslationKeyStore
    {
        public Dictionary<string, string> Values = [];
        public int Reads, Writes, Clears;
        public bool FailWrite;
        public Task<bool> HasKeyAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(Values.ContainsKey(id));
        public Task SetKeyAsync(string id, string apiKey, CancellationToken cancellationToken = default)
        {
            Writes++;
            if (FailWrite) throw new IOException("must never echo " + apiKey);
            Values[id] = apiKey; return Task.CompletedTask;
        }
        public Task ClearKeyAsync(string id, CancellationToken cancellationToken = default) { Clears++; Values.Remove(id); return Task.CompletedTask; }
        public Task<string?> GetKeyAsync(string id, CancellationToken cancellationToken = default)
        { Reads++; throw new InvalidOperationException("UI must never retrieve a saved key."); }
    }
    internal sealed class Meter : ITranslationUsageMeter
    {
        public long Used;
        public Task<TranslationUsage> GetAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(new TranslationUsage(id, Used, 500_000));
        public Task AddAsync(string id, int count, CancellationToken cancellationToken = default) { Used += count; return Task.CompletedTask; }
    }
    internal sealed class Translator(string engine = TranslationEngines.GoogleNmt) : ITextTranslator
    {
        public string EngineId => engine;
        public string DisplayName => engine;
        public bool SendsTextOffDevice => true;
        public int Calls;
        public string? Error;
        public bool Hold;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (string Text, string Source, string Target, int Context)? Last;
        public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage,
            IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
        {
            Calls++; Last = (text, sourceLanguage, targetLanguage, previousSourceLines.Count); Entered.TrySetResult();
            if (Hold) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (Error is not null) throw new TranslationException(Error, "secret-key-in-provider-message");
            return "Xin chào.";
        }
    }
}

public sealed class TranslationUiSettingsTests
{
    [Fact]
    public async Task DefaultsAreQwenAndGoogleWithoutActivatingCloud()
    {
        var translator = new TranslationUiFixture.Translator();
        dynamic settings = TranslationUiFixture.Settings(new(), new(), translator);
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync();
        Assert.Equal(TranslationEngines.Qwen, (string)settings.FileEngine);
        Assert.Equal(TranslationEngines.GoogleNmt, (string)settings.LiveEngine);
        Assert.Equal("Chưa có key — sẽ dùng NLLB offline", (string)settings.LiveStatus);
        Assert.Equal(0, translator.Calls);
    }
    [Fact]
    public async Task ChoicesLoadAndPersistInOrder()
    {
        var writes = new List<TranslationEngineChoice>();
        dynamic settings = TranslationUiFixture.Settings(new(), new(), saved: new(TranslationEngines.Nllb, TranslationEngines.Nllb),
            persist: c => { writes.Add(c); return Task.CompletedTask; });
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync();
        Assert.Equal(1, (int)settings.FileEngineIndex); Assert.Equal(1, (int)settings.LiveEngineIndex);
        settings.FileEngineIndex = 0; settings.LiveEngineIndex = 2;
        await settings.FlushAsync();
        Assert.Equal(new[] { new TranslationEngineChoice(TranslationEngines.Qwen, TranslationEngines.Nllb), new(TranslationEngines.Qwen, TranslationEngines.Gemini) }, writes);
    }
    [Fact]
    public async Task LiveChoiceAndPersistenceDoNotReapplyFileDefaultToExistingJob()
    {
        dynamic settings = TranslationUiFixture.Settings(new(), new());
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync();
        var changed = new List<string?>();
        ((System.ComponentModel.INotifyPropertyChanged)settings).PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        settings.LiveEngineIndex = 1; await settings.FlushAsync();
        Assert.DoesNotContain("FileEngine", changed);
        changed.Clear(); settings.FileEngineIndex = 1; await settings.FlushAsync();
        Assert.Single(changed, name => name == "FileEngine");
    }
    [Fact]
    public async Task FailedPreferenceWriteRestoresDurableChoiceAndSanitizesError()
    {
        dynamic settings = TranslationUiFixture.Settings(new(), new(), persist: _ => throw new IOException("secret-key-in-provider-message"));
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync(); settings.FileEngineIndex = 1; await settings.FlushAsync();
        Assert.Equal(TranslationEngines.Qwen, (string)settings.FileEngine);
        Assert.Contains("Không lưu", (string)settings.Status);
        Assert.DoesNotContain("secret", (string)settings.Status);
    }
    [Fact]
    public async Task UnknownSavedEnginesUseSafeDefaults()
    {
        dynamic settings = TranslationUiFixture.Settings(new(), new(), saved: new("unknown", TranslationEngines.Qwen));
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync();
        Assert.Equal(TranslationEngines.Qwen, (string)settings.FileEngine);
        Assert.Equal(TranslationEngines.GoogleNmt, (string)settings.LiveEngine);
    }
    [Theory]
    [InlineData(TranslationEngines.GoogleNmt)]
    [InlineData(TranslationEngines.Gemini)]
    public async Task SaveAndDeleteUseStoreWithoutRetainingOrRetrievingKey(string engine)
    {
        const string key = "fixture-private-api-key-123456";
        var keys = new TranslationUiFixture.Keys();
        dynamic settings = TranslationUiFixture.Settings(keys, new());
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync();
        dynamic cloud = engine == TranslationEngines.GoogleNmt ? settings.Google : settings.Gemini;
        await cloud.SaveKeyAsync(key);
        Assert.Equal(key, keys.Values[engine]); Assert.Equal("Đã lưu", (string)cloud.KeyStatus);
        object vm = cloud;
        foreach (var property in vm.GetType().GetProperties().Where(p => p.PropertyType == typeof(string)))
            Assert.DoesNotContain(key, (string?)property.GetValue(vm) ?? "");
        foreach (var field in vm.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(string)))
            Assert.DoesNotContain(key, (string?)field.GetValue(vm) ?? "");
        await cloud.DeleteKeyAsync();
        Assert.False(keys.Values.ContainsKey(engine)); Assert.Equal("Chưa có key", (string)cloud.KeyStatus);
        Assert.Equal(0, keys.Reads); Assert.Equal(1, keys.Writes); Assert.Equal(1, keys.Clears);
    }
    [Fact]
    public async Task FailedKeyWriteCannotLeakKeyThroughExceptionMessage()
    {
        dynamic settings = TranslationUiFixture.Settings(new() { FailWrite = true }, new());
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync(); await settings.Google.SaveKeyAsync("fixture-secret-api-key-123456");
        Assert.False((bool)settings.Google.HasKey); Assert.False((bool)settings.Google.IsBusy);
        Assert.DoesNotContain("fixture-secret", (string)settings.Google.Status);
    }
    [Theory]
    [InlineData(399999, false)][InlineData(400000, true)][InlineData(500000, true)][InlineData(600000, true)]
    public async Task GoogleQuotaWarnsAtEightyPercent(long used, bool expected)
    {
        dynamic settings = TranslationUiFixture.Settings(new(), new() { Used = used });
        using var lifetime = (IDisposable)settings;
        await settings.InitializeAsync();
        Assert.Equal(expected, (bool)settings.Google.NearQuota);
        Assert.Contains("/ 500.000 ký tự tháng này", (string)settings.Google.UsageText);
        Assert.Contains("Tính phí theo token", (string)settings.Gemini.UsageText);
    }
    [Theory]
    [InlineData("NoKey", "Chưa lưu")][InlineData("InvalidKey", "không hợp lệ")]
    [InlineData("QuotaExceeded", "hết hạn mức")][InlineData("RateLimited", "giới hạn tốc độ")]
    [InlineData("Network", "kiểm tra mạng")][InlineData("BadResponse", "dữ liệu không hợp lệ")]
    [InlineData("UnsupportedLanguage", "chưa hỗ trợ")][InlineData("Unknown", "kiểm tra cấu hình")]
    public async Task ConnectionErrorsAreVietnameseAndNeverExposeProviderMessage(string code, string expected)
    {
        dynamic settings = TranslationUiFixture.Settings(new(), new(), new() { Error = code });
        using var lifetime = (IDisposable)settings;
        await settings.Google.TestConnectionAsync();
        Assert.Contains(expected, (string)settings.Google.Status);
        Assert.DoesNotContain("secret-key", (string)settings.Google.Status);
        Assert.False((bool)settings.Google.IsBusy);
    }
    [Fact]
    public async Task ConnectionTestUsesOnlyHelloWithEmptyContext()
    {
        var translator = new TranslationUiFixture.Translator();
        dynamic settings = TranslationUiFixture.Settings(new(), new(), translator);
        using var lifetime = (IDisposable)settings;
        await settings.Google.TestConnectionAsync();
        Assert.Equal(("Hello.", "en", "vi", 0), translator.Last);
        Assert.Contains("Xin chào.", (string)settings.Google.Status);
    }
    [Fact]
    public async Task BusyTestCanBeCancelledAndCannotStartAgainOrWriteKeys()
    {
        var translator = new TranslationUiFixture.Translator { Hold = true };
        var keys = new TranslationUiFixture.Keys();
        dynamic settings = TranslationUiFixture.Settings(keys, new(), translator);
        using var lifetime = (IDisposable)settings;
        Task running = settings.Google.TestConnectionAsync();
        await translator.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False((bool)settings.Google.TestCommand.CanExecute(null));
        await settings.Google.TestConnectionAsync(); await settings.Google.SaveKeyAsync("do-not-save-while-testing");
        Assert.Equal(1, translator.Calls); Assert.Equal(0, keys.Writes);
        settings.Google.CancelCommand.Execute(null); await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False((bool)settings.Google.IsBusy); Assert.Contains("Đã hủy", (string)settings.Google.Status);
    }
    [Fact]
    public async Task ConnectionTimeoutReleasesBusyState()
    {
        dynamic settings = TranslationUiFixture.Settings(new(), new(), new() { Hold = true }, timeout: TimeSpan.FromMilliseconds(50));
        using var lifetime = (IDisposable)settings;
        await ((Task)settings.Google.TestConnectionAsync()).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("hết thời gian", (string)settings.Google.Status); Assert.False((bool)settings.Google.IsBusy);
    }
}

public sealed class TranslationUiSubtitleTests
{
    [Theory]
    [InlineData(TranslationEngines.Qwen, "qwen3-4b")][InlineData(TranslationEngines.Nllb, "nllb")]
    public async Task SelectedEngineFlowsToRequestWhenItsOwnModelIsInstalled(string engine, string model)
    {
        var service = new SubtitleFixture.Engine(); var models = new SubtitleFixture.Models();
        models.Values.Add(SubtitleFixture.Model(model, ModelKind.Translation));
        dynamic session = SubtitleFixture.Session(service, models);
        session.TranslationEngine = engine; SubtitleFixture.Set(session, "TargetLanguage", 1);
        await session.GenerateAsync(); Assert.Equal(engine, service.Last!.TranslationEngine);
    }
    [Theory]
    [InlineData(TranslationEngines.Qwen, "nllb", "Qwen3-4B")]
    [InlineData(TranslationEngines.Nllb, "qwen3-4b", "NLLB")]
    public async Task OtherTranslationModelCannotSatisfySelectedEngine(string engine, string other, string missing)
    {
        var service = new SubtitleFixture.Engine(); var models = new SubtitleFixture.Models();
        models.Values.RemoveAll(m => m.Descriptor.Kind == ModelKind.Translation);
        models.Values.Add(SubtitleFixture.Model(other, ModelKind.Translation));
        dynamic session = SubtitleFixture.Session(service, models);
        session.TranslationEngine = engine; SubtitleFixture.Set(session, "TargetLanguage", 1);
        await session.GenerateAsync();
        Assert.Equal(0, service.Calls); Assert.True((bool)session.NeedsSetup);
        Assert.Contains(missing, (string)session.Status); Assert.Contains("Cài đặt > Model", (string)session.Status);
    }
    [Fact]
    public async Task TranscriptDoesNotRequireQwenModel()
    {
        var service = new SubtitleFixture.Engine(); dynamic session = SubtitleFixture.Session(service);
        session.TranslationEngine = TranslationEngines.Qwen;
        await session.GenerateAsync(); Assert.Equal(1, service.Calls);
    }
    [Fact]
    public async Task SameTimestampsReplaceOnlyOneRowWithoutCollectionResetOrMove()
    {
        var service = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a"), SubtitleFixture.Cue("b", 2_000_000)] };
        dynamic session = SubtitleFixture.Session(service);
        var cues = (ObservableCollection<SubtitleCue>)session.Cues;
        var changes = new List<NotifyCollectionChangedEventArgs>();
        service.During = (_, sink) =>
        {
            cues.CollectionChanged += (_, change) => changes.Add(change);
            sink!.Report(SubtitleFixture.Cue("a", revision: 2, translation: "Bản dịch mới"));
            sink.Report(SubtitleFixture.Cue("a", revision: 1));
        };
        await session.GenerateAsync();
        var change = Assert.Single(changes); Assert.Equal(NotifyCollectionChangedAction.Replace, change.Action);
        Assert.Equal(0, change.NewStartingIndex); Assert.Equal(2, cues.Count);
        Assert.Equal("Bản dịch mới", cues[0].TranslatedText); Assert.Equal("b", cues[1].Id);
    }
    [Fact]
    public async Task ChangedTimestampsStillMoveCueChronologically()
    {
        var service = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a", 5_000_000), SubtitleFixture.Cue("b", 2_000_000), SubtitleFixture.Cue("a", 0, 2)] };
        dynamic session = SubtitleFixture.Session(service); await session.GenerateAsync();
        Assert.Equal(new[] { "a", "b" }, ((ObservableCollection<SubtitleCue>)session.Cues).Select(c => c.Id));
    }
    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task QwenMemoryWarningRemainsSuccessfulAndSeparateFromCompletion(bool warningInResult)
    {
        const string warning = "Không đủ VRAM để dịch bằng Qwen; đã giữ phụ đề gốc.";
        var service = new SubtitleFixture.Engine { Result = new(true, "cues", [], 1, warningInResult ? warning : null) };
        if (!warningInResult) service.During = (progress, _) => progress!.Report(new(.4, 0, 1, "warning: " + warning));
        dynamic session = SubtitleFixture.Session(service); await session.GenerateAsync();
        Assert.True((bool)session.Completed); Assert.True((bool)session.HasWarning);
        Assert.Equal(warning, (string)session.Warning); Assert.Contains("Đã tạo", (string)session.Status);
    }
    [Fact]
    public async Task QwenFromManifestAppearsInModelStateAndSupportsInstallAndRemove()
    {
        var ai = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(TranslationUiFixture.Desktop.Location)!, "NeveMedia.Infrastructure.Ai.dll"));
        dynamic manifest = ai.GetType("NeveMedia.Infrastructure.Ai.ModelManifest", true)!.GetMethod("LoadDefault")!.Invoke(null, null)!;
        ModelDescriptor? qwen = null;
        foreach (dynamic entry in manifest.Models) { ModelDescriptor descriptor = entry.Descriptor; if (descriptor.Id.StartsWith("qwen")) qwen = descriptor; }
        Assert.NotNull(qwen); Assert.InRange(qwen.DownloadBytes, 4_000_000_000, 4_200_000_000);
        var manager = new SubtitleFixture.Models(); manager.Values.Add(new(qwen, ModelInstallState.NotInstalled, null, null, null));
        dynamic state = SubtitleFixture.ModelState(manager); await state.RefreshAsync();
        Assert.Contains((ObservableCollection<ModelStatus>)state.Models, m => m.Descriptor.Id == qwen.Id);
        await state.InstallAsync(qwen.Id); Assert.Equal(1, manager.Installs);
        await state.RemoveAsync(qwen.Id, true); Assert.Equal(1, manager.Removes);
    }
}
