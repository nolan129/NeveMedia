using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

public class RtHealthPresentationTests
{
    [Fact]
    public async Task Runtime_shows_wrong_and_missing_versions_and_clears_after_reprobe()
    {
        var probe = new SubtitleFixture.Probe { Value = new(true, "python", true, "RTX", null)
        {
            MissingPackages = ["jinja2"], PackageRequirements = new Dictionary<string, string> { ["jinja2"] = "==3.1.6" },
            OutdatedPackages = [new("transformers", "==5.24.1", "5.0.0")]
        } };
        dynamic state = State(new Models(), probe); await state.ProbeAsync();
        Assert.True((bool)state.RuntimeWarning);
        Assert.Contains("jinja2 (cần ==3.1.6, chưa cài)", (string)state.Runtime);
        Assert.Contains("transformers (cần ==5.24.1, đang có 5.0.0)", (string)state.Runtime);
        Assert.Equal(AiRuntimeHealth.UpdateCommand, (string)state.RuntimeUpdateCommand);
        probe.Value = probe.Value with { MissingPackages = [] }; await state.ProbeAsync();
        Assert.True((bool)state.RuntimeWarning); Assert.Contains("sai phiên bản", (string)state.Runtime);
        probe.Value = probe.Value with { OutdatedPackages = [] }; await state.ProbeAsync();
        Assert.False((bool)state.RuntimeWarning); Assert.Equal("", (string)state.RuntimeUpdateCommand);
    }

    [Fact]
    public async Task Start_reports_qwen_version_but_allows_nllb_and_transcript()
    {
        var engine = new SubtitleFixture.Engine(); var models = new SubtitleFixture.Models();
        models.Values.Add(SubtitleFixture.Model("qwen", ModelKind.Translation));
        var value = new AiRuntimeStatus(true, "python", true, null, null)
            { OutdatedPackages = [new("transformers", "==5.24.1", "5.0.0")] };
        var probe = new SubtitleFixture.Probe { Value = value with { Error = AiRuntimeHealth.PackageMessage(value) } };
        dynamic session = SubtitleFixture.Session(engine, models, probe);
        session.TranslationEngine = TranslationEngines.Qwen;
        SubtitleFixture.Set(session, "TargetLanguage", 1); await session.GenerateAsync();
        Assert.Equal(0, engine.Calls); Assert.Contains("transformers (cần ==5.24.1, đang có 5.0.0)", (string)session.Status);
        session.TranslationEngine = TranslationEngines.Nllb; await session.GenerateAsync(); Assert.Equal(1, engine.Calls);
        session.TranslationEngine = TranslationEngines.Qwen;
        SubtitleFixture.Set(session, "TargetLanguage", 0); await session.GenerateAsync(); Assert.Equal(2, engine.Calls);
    }

    private sealed class Models : IModelManager
    {
        public ModelStatus Value = SubtitleFixture.Model("small", ModelKind.Asr);
        public ModelIntegrity Result = new(true, [], null);
        public bool Hold;
        public int Calls;
        public IProgress<double>? Progress;
        public Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelStatus>>([Value]);
        public Task InstallAsync(string modelId, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default)
        { Value = Value with { State = ModelInstallState.Installed, Path = "fixture://small", Error = null }; return Task.CompletedTask; }
        public Task RemoveAsync(string modelId, CancellationToken cancellationToken = default)
        { Value = Value with { State = ModelInstallState.NotInstalled, Path = null }; return Task.CompletedTask; }
        public async Task<ModelIntegrity> VerifyAsync(string modelId, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++; Progress = progress; progress?.Report(.4);
            if (Hold) await Task.Delay(Timeout.Infinite, cancellationToken);
            return Result;
        }
    }
    private static dynamic State(Models models, IAiRuntimeProbe? probe = null) => Activator.CreateInstance(
        SubtitledExportTests.Type("Services.Ai.AiModelsState"), models, probe ?? new SubtitleFixture.Probe())!;
    private static ModelStatus Row(dynamic state) => ((ObservableCollection<ModelStatus>)state.Models).Single();

    [Fact]
    public async Task Runtime_shows_missing_packages_update_command_and_warning()
    {
        var probe = new SubtitleFixture.Probe { Value = new(true, "python", true, "RTX", null)
            { MissingPackages = ["jinja2"], PythonVersion = "3.12.8" } };
        dynamic state = State(new Models(), probe); await state.ProbeAsync();
        Assert.True((bool)state.RuntimeWarning);
        Assert.Contains(AiRuntimeHealth.MissingMessage(["jinja2"]), (string)state.Runtime);
        Assert.Equal(AiRuntimeHealth.UpdateCommand, (string)state.RuntimeUpdateCommand);
        Assert.Contains("Python 3.12.8", (string)state.Runtime); Assert.Contains("RTX", (string)state.Runtime);
        probe.Value = probe.Value with { MissingPackages = [], Error = null };
        await state.ProbeAsync(); Assert.False((bool)state.RuntimeWarning);
        Assert.Contains("Runtime AI: sẵn sàng", (string)state.Runtime); Assert.Equal("", (string)state.RuntimeUpdateCommand);
    }

    [Fact]
    public async Task Successful_verification_shows_time_and_survives_refresh()
    {
        dynamic state = State(new Models()); await state.RefreshAsync(); await state.VerifyAsync("small");
        Assert.Equal(ModelInstallState.Installed, Row(state).State);
        Assert.Contains("Toàn vẹn ✓ (lúc ", (string)state.IntegrityText("small"));
        await state.RefreshAsync(); Assert.Contains("Toàn vẹn ✓", (string)state.IntegrityText("small"));
    }

    [Fact]
    public async Task Corruption_flag_survives_fast_list_until_successful_recheck()
    {
        var manager = new Models { Result = new(false, ["model.bin"], "Hỏng: file model.bin — nên Xóa rồi Tải lại.") };
        dynamic state = State(manager); await state.RefreshAsync(); await state.VerifyAsync("small");
        Assert.Equal(ModelInstallState.Failed, Row(state).State);
        await state.RefreshAsync(); Assert.Equal(ModelInstallState.Failed, Row(state).State);
        Assert.Contains("model.bin", Row(state).Error); Assert.True((bool)state.CanVerify(Row(state)));
        manager.Result = new(true, [], null); await state.VerifyAsync("small");
        Assert.Equal(ModelInstallState.Installed, Row(state).State); Assert.Null(Row(state).Error);
    }

    [Fact]
    public async Task Delete_then_install_clears_integrity_result()
    {
        var manager = new Models { Result = new(false, ["model.bin"], "Hỏng") };
        dynamic state = State(manager); await state.RefreshAsync(); await state.VerifyAsync("small");
        await state.RemoveAsync("small", true); Assert.Equal("", (string)state.IntegrityText("small"));
        await state.InstallAsync("small"); Assert.Equal(ModelInstallState.Installed, Row(state).State);
        Assert.Equal("", (string)state.IntegrityText("small"));
    }

    [Fact]
    public async Task Busy_refusal_is_not_reported_as_corrupt_or_overwrites_previous_result()
    {
        var manager = new Models(); dynamic state = State(manager); await state.RefreshAsync(); await state.VerifyAsync("small");
        string before = state.IntegrityText("small");
        manager.Result = new(false, [], "Model đang được worker sử dụng."); await state.VerifyAsync("small");
        Assert.Equal(ModelInstallState.Installed, Row(state).State);
        Assert.Equal(before, (string)state.IntegrityText("small")); Assert.Contains("worker", (string)state.Status);
    }

    [Fact]
    public async Task Progress_cancel_and_late_progress_do_not_leave_ui_busy()
    {
        var manager = new Models { Hold = true }; dynamic state = State(manager); await state.RefreshAsync();
        Task running = state.VerifyAsync("small");
        Assert.True((bool)state.IsBusy); Assert.True((bool)state.IsVerifying);
        Assert.Equal(.4, (double)state.VerificationFraction); Assert.False((bool)state.CanVerify(Row(state)));
        await state.VerifyAsync("small"); Assert.Equal(1, manager.Calls);
        state.Cancel(); await running;
        Assert.False((bool)state.IsBusy); Assert.False((bool)state.IsVerifying); Assert.Contains("Đã hủy", (string)state.Status);
        manager.Progress!.Report(.9); Assert.Equal(.4, (double)state.VerificationFraction);
    }

    [Fact]
    public async Task Verify_command_requires_installed_selection_and_supports_cancel_and_recheck()
    {
        // The models VM only needs a gateway identity. No WPF app, window or native services.
        object shell = RuntimeHelpers.GetUninitializedObject(SubtitledExportTests.Type("ViewModels.MainViewModel"));
        dynamic gateway = SubtitledExportTests.Type("Services.Ai.SubtitleGateway").GetMethod("For")!.Invoke(null, [shell])!;
        var manager = new Models { Hold = true };
        gateway.Configure(new SubtitleFixture.Engine(), manager, new SubtitleFixture.Probe(), null!, "fixture://models");
        dynamic vm = Activator.CreateInstance(SubtitledExportTests.Type("ViewModels.AiModelsViewModel"), shell, (Func<string, bool>)(_ => true))!;
        try
        {
            ICommand verify = vm.VerifyCommand; Assert.False(verify.CanExecute(null));
            await vm.State.RefreshAsync(); vm.Selected = Row(vm.State); Assert.True(verify.CanExecute(null));
            Task running = vm.VerifyCommand.ExecuteAsync(); Assert.False(verify.CanExecute(null));
            Assert.True(((ICommand)vm.CancelCommand).CanExecute(null));
            vm.CancelCommand.Execute(null); await running; Assert.True(verify.CanExecute(null));
            manager.Hold = false; manager.Result = new(false, ["model.bin"], "Hỏng: file model.bin — nên Xóa rồi Tải lại.");
            await vm.VerifyCommand.ExecuteAsync(); Assert.Equal(ModelInstallState.Failed, ((ModelStatus)vm.Selected).State);
            Assert.True(verify.CanExecute(null)); Assert.True(((ICommand)vm.RemoveCommand).CanExecute(null));
            Assert.False(((ICommand)vm.InstallCommand).CanExecute(null)); Assert.Contains("model.bin", (string)vm.Details);
        }
        finally { ((IDisposable)vm).Dispose(); }
    }

    [Fact]
    public async Task Qwen_missing_jinja_is_reported_at_start_but_nllb_still_runs()
    {
        var engine = new SubtitleFixture.Engine(); var models = new SubtitleFixture.Models();
        models.Values.Add(SubtitleFixture.Model("qwen", ModelKind.Translation));
        var probe = new SubtitleFixture.Probe { Value = new(true, "python", true, null, AiRuntimeHealth.MissingMessage(["jinja2"])) { MissingPackages = ["jinja2"] } };
        dynamic session = SubtitleFixture.Session(engine, models, probe);
        session.TranslationEngine = TranslationEngines.Qwen;
        SubtitleFixture.Set(session, "TargetLanguage", 1); await session.GenerateAsync();
        Assert.Equal(0, engine.Calls); Assert.Equal(AiRuntimeHealth.MissingMessage(["jinja2"]), (string)session.Status);
        session.TranslationEngine = TranslationEngines.Nllb; await session.GenerateAsync(); Assert.Equal(1, engine.Calls);
    }
}
