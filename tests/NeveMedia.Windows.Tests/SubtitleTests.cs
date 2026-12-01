using System.Collections.ObjectModel;
using System.Reflection;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

// The G3 file scope excludes the test project file. Load the built UI assembly to test its
// WPF-independent state machines without adding a Desktop project reference or starting WPF.
internal static class SubtitleFixture
{
    private static readonly Lazy<Assembly> Desktop = new(() =>
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NeveMedia.sln"))) directory = directory.Parent;
        if (directory is null) throw new InvalidOperationException("Không tìm thấy repo để nạp Desktop đã build.");
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        return Assembly.LoadFrom(Path.Combine(directory.FullName, "src", "Desktop", "bin", configuration, new DirectoryInfo(AppContext.BaseDirectory).Name, "NeveMedia.Desktop.dll")); // same TFM as this test project
    });
    public static dynamic Session(Engine? engine = null, Models? models = null, Probe? probe = null)
    {
        var result = Activator.CreateInstance(Desktop.Value.GetType("NeveMedia.Desktop.Services.Ai.SubtitleSession", true)!, engine ?? new Engine(), models ?? new Models(), probe ?? new Probe())!;
        Set(result, "SourceArtifactId", "source-artifact"); return result;
    }
    public static dynamic ModelState(Models manager, Probe? probe = null) => Activator.CreateInstance(Desktop.Value.GetType("NeveMedia.Desktop.Services.Ai.AiModelsState", true)!, manager, probe ?? new Probe())!;
    public static void Set(object target, string name, object? value)
    {
        var property = target.GetType().GetProperty(name)!;
        property.SetValue(target, property.PropertyType.IsEnum ? Enum.ToObject(property.PropertyType, value!) : value);
    }
    public static SubtitleRequest Request(object session) => (SubtitleRequest)session.GetType().GetMethod("CreateRequest")!.Invoke(session, null)!;
    public static ModelStatus Model(string id, ModelKind kind, ModelInstallState state = ModelInstallState.Installed) => new(new(id, id, kind, "fixture/" + id, "test", 10, 20, "MIT", "en/zh/vi", "fixture"), state, state == ModelInstallState.Installed ? "fixture://" + id : null, null, null);
    internal sealed class Probe : IAiRuntimeProbe
    {
        public AiRuntimeStatus Value = new(true, "fixture://python", true, "fixture GPU", null);
        public Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
    }
    internal sealed class Models : IModelManager
    {
        public List<ModelStatus> Values = [Model("turbo", ModelKind.Asr), Model("small", ModelKind.Asr), Model("nllb", ModelKind.Translation)];
        public int Installs, Removes;
        public bool Hold, FailInstall, FailRemove;
        public Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelStatus>>(Values.ToArray());
        public async Task InstallAsync(string id, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default)
        {
            Installs++;
            var index = Values.FindIndex(m => m.Descriptor.Id == id);
            Values[index] = Values[index] with { State = ModelInstallState.Downloading, DownloadFraction = .4 }; progress?.Report(Values[index]);
            try
            {
                if (Hold) await Task.Delay(Timeout.Infinite, cancellationToken);
                if (FailInstall) throw new IOException("fixture disk full");
                Values[index] = Values[index] with { State = ModelInstallState.Installed, DownloadFraction = 1 };
            }
            catch (OperationCanceledException) { Values[index] = Values[index] with { State = ModelInstallState.NotInstalled }; throw; }
            catch (IOException error) { Values[index] = Values[index] with { State = ModelInstallState.Failed, Error = error.Message }; throw; }
        }
        public Task RemoveAsync(string id, CancellationToken cancellationToken = default)
        {
            Removes++; if (FailRemove) throw new IOException("model in use");
            var index = Values.FindIndex(m => m.Descriptor.Id == id); Values[index] = Values[index] with { State = ModelInstallState.NotInstalled, Path = null }; return Task.CompletedTask;
        }
    }
    internal sealed class Engine : ISubtitleService
    {
        public int Calls;
        public SubtitleRequest? Last;
        public SubtitleResult Result = new(true, "cues", [], 0, null);
        public bool Hold, Throw;
        public List<SubtitleCue> Emitted = [];
        public Action<IProgress<SubtitleProgress>?, IProgress<SubtitleCue>?>? During;
        public async Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null, IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default)
        {
            Calls++; Last = request;
            foreach (var cue in Emitted) cues?.Report(cue);
            During?.Invoke(progress, cues);
            if (Hold) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (Throw) throw new IOException("fixture worker disconnected");
            return Result;
        }
        public Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SubtitleCue>>(Emitted);
    }
    public static SubtitleCue Cue(string id, long start = 0, int revision = 1, string text = "NeveMedia 2026", string? translation = null, bool edited = false) => new(id, start, start + 1_000_000, text, translation, "en", revision, translation is null ? SubtitleCueStatus.TranslationPending : SubtitleCueStatus.Final, edited);
}

public sealed class SubtitleRequestTests
{
    [Theory]
    [InlineData(0, "auto")][InlineData(1, "en")][InlineData(2, "zh")][InlineData(3, "vi")][InlineData(4, "ja")][InlineData(5, "ko")]
    public void SourceLanguageIsClosedMapping(int index, string expected)
    { object session = SubtitleFixture.Session(); SubtitleFixture.Set(session, "SourceLanguage", index); Assert.Equal(expected, SubtitleFixture.Request(session).SourceLanguage); }
    [Theory]
    [InlineData(0, null)][InlineData(1, "vi")][InlineData(2, "en")][InlineData(3, "zh")]
    public void TranslationIsClosedMapping(int index, string? expected)
    { object session = SubtitleFixture.Session(); SubtitleFixture.Set(session, "TargetLanguage", index); Assert.Equal(expected, SubtitleFixture.Request(session).TargetLanguage); }
    [Theory]
    [InlineData(0, "balanced")][InlineData(1, "light")][InlineData(2, "cpu")]
    public void ProfileIsClosedMapping(int index, string expected)
    { object session = SubtitleFixture.Session(); SubtitleFixture.Set(session, "Profile", index); Assert.Equal(expected, SubtitleFixture.Request(session).Profile); }
    [Theory]
    [InlineData("SourceLanguage")][InlineData("TargetLanguage")][InlineData("Profile")]
    public void UnknownChoiceCannotBecomeFreeText(string field)
    { object session = SubtitleFixture.Session(); SubtitleFixture.Set(session, field, 999); var error = Assert.Throws<TargetInvocationException>(() => SubtitleFixture.Request(session)); Assert.IsType<ArgumentOutOfRangeException>(error.InnerException); }
    [Theory]
    [InlineData(true, false, false)][InlineData(false, true, false)][InlineData(false, false, true)][InlineData(true, true, true)]
    public void ExportFlagsFlowUnchanged(bool srt, bool vtt, bool txt)
    { object session = SubtitleFixture.Session(); SubtitleFixture.Set(session, "ExportSrt", srt); SubtitleFixture.Set(session, "ExportVtt", vtt); SubtitleFixture.Set(session, "ExportTxt", txt); var r = SubtitleFixture.Request(session); Assert.Equal((srt, vtt, txt), (r.ExportSrt, r.ExportVtt, r.ExportTxt)); Assert.Equal("source-artifact", r.SourceArtifactId); }
}

public sealed class SubtitleJobTests
{
    [Fact] public async Task MissingSourceBlocksEngine()
    { var engine = new SubtitleFixture.Engine(); dynamic s = SubtitleFixture.Session(engine); SubtitleFixture.Set(s, "SourceArtifactId", null); await s.GenerateAsync(); Assert.Equal(0, engine.Calls); Assert.Contains("Chưa chọn", (string)s.Status); }
    [Fact] public async Task NoExportBlocksEngine()
    { var engine = new SubtitleFixture.Engine(); dynamic s = SubtitleFixture.Session(engine); s.ExportSrt = false; await s.GenerateAsync(); Assert.Equal(0, engine.Calls); Assert.False((bool)s.Completed); }
    [Theory][InlineData("turbo", 0)][InlineData("small", 1)][InlineData("small", 2)]
    public async Task MissingRequiredAsrBlocksEngine(string missing, int profile)
    { var e = new SubtitleFixture.Engine(); var m = new SubtitleFixture.Models(); m.Values.RemoveAll(x => x.Descriptor.Id == missing); dynamic s = SubtitleFixture.Session(e, m); SubtitleFixture.Set(s, "Profile", profile); await s.GenerateAsync(); Assert.Equal(0, e.Calls); Assert.True((bool)s.NeedsSetup); }
    [Fact] public async Task MissingTranslationBlocksOnlyTranslation()
    { var e = new SubtitleFixture.Engine(); var m = new SubtitleFixture.Models(); m.Values.RemoveAll(x => x.Descriptor.Kind == ModelKind.Translation); dynamic s = SubtitleFixture.Session(e, m); SubtitleFixture.Set(s, "TargetLanguage", 1); await s.GenerateAsync(); Assert.Equal(0, e.Calls); SubtitleFixture.Set(s, "TargetLanguage", 0); await s.GenerateAsync(); Assert.Equal(1, e.Calls); }
    [Fact] public async Task MissingRuntimeShowsReason()
    { var e = new SubtitleFixture.Engine(); var p = new SubtitleFixture.Probe { Value = new(false, null, false, null, "Python chưa cài") }; dynamic s = SubtitleFixture.Session(e, probe: p); await s.GenerateAsync(); Assert.Equal(0, e.Calls); Assert.Contains("Python", (string)s.Status); }
    [Fact] public async Task FailureNeverClaimsCompletion()
    { var e = new SubtitleFixture.Engine { Result = new(false, null, [], 4, "Thiếu model") }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); Assert.False((bool)s.Completed); Assert.Equal("Thiếu model", (string)s.Status); }
    [Fact] public async Task WorkerExceptionReleasesBusyState()
    { dynamic s = SubtitleFixture.Session(new SubtitleFixture.Engine { Throw = true }); await s.GenerateAsync(); Assert.False((bool)s.IsBusy); Assert.False((bool)s.Completed); Assert.Contains("worker disconnected", (string)s.Status); }
    [Fact] public async Task ProgressAndCancellationKeepReceivedCues()
    {
        var e = new SubtitleFixture.Engine { Hold = true, Emitted = [SubtitleFixture.Cue("a")], During = (p, _) => p!.Report(new(.4, 4_000_000, 1, "asr", .03)) };
        dynamic s = SubtitleFixture.Session(e); Task running = s.GenerateAsync(); Assert.True((bool)s.IsBusy); Assert.Equal(.4, ((SubtitleProgress)s.Progress).Fraction);
        s.Cancel(); await running; Assert.False((bool)s.Completed); Assert.False((bool)s.IsBusy); Assert.Single((ObservableCollection<SubtitleCue>)s.Cues); Assert.Contains("Đã hủy", (string)s.Status);
    }
    [Fact] public async Task ReentrantGenerateCannotStartSecondEngine()
    { var e = new SubtitleFixture.Engine { Hold = true }; dynamic s = SubtitleFixture.Session(e); Task first = s.GenerateAsync(); await s.GenerateAsync(); Assert.Equal(1, e.Calls); s.Cancel(); await first; }
    [Fact] public async Task RestartClearsPreviousResultAndCues()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a")] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); Assert.True((bool)s.Completed); e.Emitted.Clear(); e.Result = new(false, null, [], 0, "Lỗi mới"); await s.GenerateAsync(); Assert.False((bool)s.Completed); Assert.Empty((ObservableCollection<SubtitleCue>)s.Cues); }
}

public sealed class SubtitleCueTests
{
    [Fact] public async Task IncrementalCuesRemainOrdered()
    {
        var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("c", 8_000_000), SubtitleFixture.Cue("a"), SubtitleFixture.Cue("b", 3_000_000)] };
        dynamic s = SubtitleFixture.Session(e); bool visibleBeforeCompletion = false; e.During = (_, _) => visibleBeforeCompletion = ((ObservableCollection<SubtitleCue>)s.Cues).Count == 3 && !(bool)s.Completed;
        await s.GenerateAsync(); Assert.True(visibleBeforeCompletion); Assert.Equal(new[] { "a", "b", "c" }, ((ObservableCollection<SubtitleCue>)s.Cues).Select(c => c.Id));
    }
    [Fact] public async Task HigherRevisionReplacesAndMovesCue()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a", 5_000_000), SubtitleFixture.Cue("b", 2_000_000), SubtitleFixture.Cue("a", 0, 2, "updated")] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); var values = (ObservableCollection<SubtitleCue>)s.Cues; Assert.Equal(2, values.Count); Assert.Equal("updated", values[0].SourceText); }
    [Fact] public async Task StaleRevisionCannotReplaceNewTranslation()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a", revision: 2, translation: "Đúng 2026"), SubtitleFixture.Cue("a", revision: 1)] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); Assert.Equal("Đúng 2026", ((ObservableCollection<SubtitleCue>)s.Cues).Single().TranslatedText); }
    [Fact] public async Task UserEditedCueIsPreserved()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a", text: "edit", edited: true), SubtitleFixture.Cue("a", revision: 9)] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); Assert.Equal("edit", ((ObservableCollection<SubtitleCue>)s.Cues).Single().SourceText); }
    [Fact] public async Task MissingTranslationIsNeverInvented()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a")] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); var cue = ((ObservableCollection<SubtitleCue>)s.Cues).Single(); Assert.Null(cue.TranslatedText); Assert.Equal("NeveMedia 2026", cue.SourceText); Assert.Equal(SubtitleCueStatus.TranslationPending, cue.Status); }
    [Fact] public async Task InvalidCueTimesAndEmptyTextAreRejected()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("a", -1), SubtitleFixture.Cue("b") with { EndUs = 0 }, SubtitleFixture.Cue("c", text: " ")] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); Assert.Empty((ObservableCollection<SubtitleCue>)s.Cues); }
    [Fact] public async Task SameTimestampHasDeterministicOrder()
    { var e = new SubtitleFixture.Engine { Emitted = [SubtitleFixture.Cue("z"), SubtitleFixture.Cue("a")] }; dynamic s = SubtitleFixture.Session(e); await s.GenerateAsync(); Assert.Equal(new[] { "a", "z" }, ((ObservableCollection<SubtitleCue>)s.Cues).Select(c => c.Id)); }
}

public sealed class SubtitleModelTests
{
    [Fact] public async Task ListPreservesDescriptorAndLicense()
    { var m = new SubtitleFixture.Models(); dynamic s = SubtitleFixture.ModelState(m); await s.RefreshAsync(); Assert.Equal(m.Values, (ObservableCollection<ModelStatus>)s.Models); }
    [Fact] public async Task DownloadDoesNotBecomeInstalledBeforeVerification()
    { var m = new SubtitleFixture.Models { Hold = true }; dynamic s = SubtitleFixture.ModelState(m); Task running = s.InstallAsync("turbo"); Assert.True((bool)s.IsBusy); Assert.Equal(ModelInstallState.Downloading, ((ObservableCollection<ModelStatus>)s.Models).Single().State); s.Cancel(); await running; Assert.Contains("Đã hủy", (string)s.Status); Assert.False((bool)s.IsBusy); }
    [Fact] public async Task DownloadFailureIsVisibleAndModelStaysFailed()
    { var m = new SubtitleFixture.Models { FailInstall = true }; dynamic s = SubtitleFixture.ModelState(m); await s.InstallAsync("turbo"); Assert.Contains("disk full", (string)s.Status); Assert.Equal(ModelInstallState.Failed, ((ObservableCollection<ModelStatus>)s.Models).First().State); }
    [Fact] public async Task DownloadSuccessRequiresInstalledListState()
    { var m = new SubtitleFixture.Models(); dynamic s = SubtitleFixture.ModelState(m); await s.InstallAsync("turbo"); Assert.Contains("xác minh", (string)s.Status); Assert.Equal(ModelInstallState.Installed, ((ObservableCollection<ModelStatus>)s.Models).First().State); }
    [Fact] public async Task DeleteRequiresExplicitConfirmation()
    { var m = new SubtitleFixture.Models(); dynamic s = SubtitleFixture.ModelState(m); await s.RemoveAsync("turbo", false); Assert.Equal(0, m.Removes); await s.RemoveAsync("turbo", true); Assert.Equal(1, m.Removes); Assert.Equal(ModelInstallState.NotInstalled, ((ObservableCollection<ModelStatus>)s.Models).First().State); }
    [Fact] public async Task InUseDeleteErrorKeepsModelInstalled()
    { var m = new SubtitleFixture.Models { FailRemove = true }; dynamic s = SubtitleFixture.ModelState(m); await s.RemoveAsync("turbo", true); Assert.Contains("in use", (string)s.Status); Assert.Equal(ModelInstallState.Installed, m.Values.First().State); }
    [Fact] public async Task RuntimeErrorsAreDisplayedWithCudaAndGpu()
    { dynamic s = SubtitleFixture.ModelState(new SubtitleFixture.Models(), new SubtitleFixture.Probe { Value = new(false, null, false, null, "Python unavailable") }); await s.ProbeAsync(); Assert.Contains("Python unavailable", (string)s.Runtime); Assert.Contains("CUDA", (string)s.Runtime); Assert.Contains("GPU", (string)s.Runtime); }
}
