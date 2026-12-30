using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Windows.Tests;

/// <summary>Tick several models, download them in one go, and set up the AI runtime from the Models page.</summary>
public class AiModelsBatchTests
{
    private static SubtitleFixture.Models Fixture(params string[] missing)
    {
        var models = new SubtitleFixture.Models();
        for (int i = 0; i < models.Values.Count; i++)
            if (missing.Contains(models.Values[i].Descriptor.Id)) models.Values[i] = models.Values[i] with { State = ModelInstallState.NotInstalled, Path = null };
        return models;
    }
    private static async Task<dynamic> State(SubtitleFixture.Models models)
    {
        dynamic state = SubtitleFixture.ModelState(models); await state.RefreshAsync(); return state;
    }
    private static dynamic Row(dynamic state, string id) { foreach (dynamic row in state.Rows) if ((string)row.Descriptor.Id == id) return row; throw new InvalidOperationException(id); }

    private sealed class RuntimeMissingModels : IModelManager
    {
        public int Installs;
        public Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelStatus>>(
            [SubtitleFixture.Model("a", ModelKind.Asr, ModelInstallState.NotInstalled), SubtitleFixture.Model("b", ModelKind.Asr, ModelInstallState.NotInstalled)]);
        public Task InstallAsync(string modelId, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default)
        { Installs++; throw new AiWorkerException("RuntimeMissing", "Chưa tìm thấy Python AI."); }
        public Task RemoveAsync(string modelId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeInstaller(AiRuntimeInstallResult result) : IAiRuntimeInstaller
    {
        public int Calls; public Task? Hold;
        public async Task<AiRuntimeInstallResult> InstallAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        {
            Calls++; progress?.Report("[3/4] Đang cài các gói Python…");
            if (Hold is not null) await Task.WhenAny(Hold, Task.Delay(Timeout.Infinite, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested(); return result;
        }
    }

    [Fact]
    public async Task Only_models_that_are_not_installed_can_be_ticked()
    {
        dynamic state = await State(Fixture("turbo", "nllb"));
        Assert.Equal(3, (int)state.Rows.Count);
        Assert.True((bool)Row(state, "turbo").CanCheck); Assert.False((bool)Row(state, "small").CanCheck);
        Row(state, "small").IsChecked = true; Assert.False((bool)Row(state, "small").IsChecked);   // an installed model cannot be queued
        Row(state, "turbo").IsChecked = true; Assert.Equal(1, (int)state.CheckedCount); Assert.True((bool)state.CanInstallChecked);
        Assert.Equal("Tải 1 model đã chọn", (string)state.CheckedLabel);
        state.ClearChecks(); Assert.Equal(0, (int)state.CheckedCount); Assert.False((bool)state.CanInstallChecked); Assert.Equal("Tải model đã chọn", (string)state.CheckedLabel);
        state.CheckAllMissing(); Assert.Equal(2, (int)state.CheckedCount);
    }

    [Fact]
    public async Task All_ticked_models_download_in_one_go_and_the_ticks_clear()
    {
        var models = Fixture("turbo", "small", "nllb"); dynamic state = await State(models);
        state.CheckAllMissing(); Assert.Equal(3, (int)state.CheckedCount);
        await state.InstallCheckedAsync();
        Assert.Equal(3, models.Installs); Assert.All(models.Values, m => Assert.Equal(ModelInstallState.Installed, m.State));
        Assert.Equal(0, (int)state.CheckedCount); Assert.False((bool)state.IsBusy);
        Assert.Contains("3/3", (string)state.Status);
        foreach (dynamic row in state.Rows) Assert.False((bool)row.CanCheck);
    }

    [Fact]
    public async Task Models_that_were_not_ticked_are_left_alone()
    {
        var models = Fixture("turbo", "nllb"); dynamic state = await State(models);
        Row(state, "nllb").IsChecked = true; await state.InstallCheckedAsync();
        Assert.Equal(1, models.Installs);
        Assert.Equal(ModelInstallState.Installed, models.Values.Single(m => m.Descriptor.Id == "nllb").State);
        Assert.Equal(ModelInstallState.NotInstalled, models.Values.Single(m => m.Descriptor.Id == "turbo").State);
    }

    [Fact]
    public async Task A_failed_model_does_not_stop_the_rest_and_every_failure_is_reported()
    {
        var models = Fixture("turbo", "nllb") ; models.FailInstall = true; dynamic state = await State(models);
        state.CheckAllMissing(); await state.InstallCheckedAsync();
        Assert.Equal(2, models.Installs);                                       // the second download was still attempted
        string status = state.Status; Assert.Contains("0/2", status); Assert.Contains("turbo", status); Assert.Contains("nllb", status); Assert.Contains("fixture disk full", status);
        Assert.False((bool)state.IsBusy);
    }

    [Fact]
    public async Task A_missing_runtime_stops_the_batch_instead_of_failing_every_model_the_same_way()
    {
        var models = new RuntimeMissingModels();
        dynamic state = Activator.CreateInstance(SubtitledExportTests.Type("Services.Ai.AiModelsState"), models, new SubtitleFixture.Probe())!;
        await state.RefreshAsync(); state.CheckAllMissing(); await state.InstallCheckedAsync();
        Assert.Equal(1, models.Installs); Assert.Contains("Chưa tìm thấy Python AI", (string)state.Status);
    }

    [Fact]
    public async Task Cancelling_stops_the_remaining_downloads()
    {
        var models = Fixture("turbo", "small", "nllb"); models.Hold = true; dynamic state = await State(models);
        state.CheckAllMissing(); Task run = state.InstallCheckedAsync();
        while (models.Installs == 0) await Task.Delay(10);
        state.Cancel(); await run;
        Assert.Equal(1, models.Installs); Assert.Contains("Đã hủy", (string)state.Status); Assert.False((bool)state.IsBusy);
    }

    [Fact]
    public async Task Nothing_runs_when_nothing_is_ticked_or_another_operation_is_busy()
    {
        var models = Fixture("turbo"); models.Hold = true; dynamic state = await State(models);
        await state.InstallCheckedAsync(); Assert.Equal(0, models.Installs);
        Row(state, "turbo").IsChecked = true; Task first = state.InstallCheckedAsync();
        while (models.Installs == 0) await Task.Delay(10);
        await state.InstallCheckedAsync(); Assert.Equal(1, models.Installs);   // re-entrancy is ignored while busy
        state.Cancel(); await first;
    }

    [Fact]
    public async Task Rows_keep_their_ticks_when_the_list_is_refreshed()
    {
        dynamic state = await State(Fixture("turbo", "nllb"));
        Row(state, "nllb").IsChecked = true; await state.RefreshAsync();
        Assert.True((bool)Row(state, "nllb").IsChecked); Assert.False((bool)Row(state, "turbo").IsChecked);
    }

    [Fact]
    public async Task Runtime_install_reports_progress_the_result_and_probes_again()
    {
        var probe = new SubtitleFixture.Probe { Value = new(false, null, false, null, "Chưa tìm thấy Python AI.") };
        dynamic state = SubtitleFixture.ModelState(Fixture(), probe);
        Assert.False((bool)state.RuntimeInstallAvailable); await state.InstallRuntimeAsync();          // no installer wired: a no-op, not a crash
        var installer = new FakeInstaller(new(true, "Đã cài runtime AI tại X.")); state.RuntimeInstaller = installer;
        Assert.True((bool)state.CanInstallRuntime);
        probe.Value = new(true, "python", true, "GPU", null);                                           // what the probe sees after the install
        int changed = 0; ((object)state).GetType().GetEvent("RuntimeChanged")!.AddEventHandler((object)state, (Action)(() => changed++));
        await state.InstallRuntimeAsync();
        Assert.Equal(1, changed); Assert.Equal(1, installer.Calls); Assert.Contains("Đã cài runtime AI", (string)state.Status);
        Assert.Contains("sẵn sàng", (string)state.Runtime); Assert.False((bool)state.IsBusy); Assert.False((bool)state.IsInstallingRuntime);
    }

    [Fact]
    public async Task Runtime_install_failure_is_shown_and_does_not_leave_the_page_busy()
    {
        dynamic state = SubtitleFixture.ModelState(Fixture());
        state.RuntimeInstaller = new FakeInstaller(new(false, AiRuntimeInstaller.PythonMissingMessage));
        await state.InstallRuntimeAsync();
        Assert.Contains("Python 3.12", (string)state.Status); Assert.False((bool)state.IsBusy);
    }

    [Fact]
    public async Task Runtime_install_can_be_cancelled_and_blocks_other_actions_while_running()
    {
        dynamic state = SubtitleFixture.ModelState(Fixture("turbo"));
        var installer = new FakeInstaller(new(true, "ok")) { Hold = new TaskCompletionSource().Task }; state.RuntimeInstaller = installer;
        Task run = state.InstallRuntimeAsync(); while (installer.Calls == 0) await Task.Delay(10);
        Assert.True((bool)state.IsBusy); Assert.True((bool)state.IsInstallingRuntime); Assert.False((bool)state.CanInstallRuntime);
        state.Cancel(); await run;
        Assert.Contains("Đã hủy", (string)state.Status); Assert.False((bool)state.IsBusy);
    }
}
