using System.IO;
using NeveMedia.Application.Update;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Windows.Tests;

public sealed class UpdateViewModelTests
{
    [Fact]
    public async Task UpdateViewModelManualCheckAndSingleUpdateAction()
    {
        using var service = new Service(); var saved = new List<UpdatePreferences>(); int applied = 0, opened = 0;
        using var vm = new UpdateViewModel(service, p => { saved.Add(p); return Task.CompletedTask; },
            (path, _) => { Assert.Equal(service.Path, path); applied++; return Task.CompletedTask; }, () => null, () => opened++);
        vm.Initialize(new()); Assert.True(vm.CheckOnStartup); Assert.True(vm.CheckCommand.CanExecute(null));
        await vm.CheckCommand.ExecuteAsync(); Assert.Single(saved); Assert.Contains("2.0.0", vm.ReleaseInfo); Assert.True(vm.CanInstall);
        await vm.UpdateCommand.ExecuteAsync(); Assert.Equal(1, service.Downloads); Assert.Equal(1, applied);
        vm.OpenGitHubCommand.Execute(null); Assert.Equal(1, opened);
        vm.CheckOnStartup = false; vm.SkipThisVersion = true; await vm.FlushAsync();
        Assert.False(saved.Last().CheckOnStartup); Assert.Equal("2.0.0", saved.Last().SkippedVersion);
    }
    [Fact]
    public async Task UpdateViewModelRefusesActivityDuringDownloadAndBeforeHandoff()
    {
        string? busy = null; int applied = 0;
        using var service = new Service { Downloaded = () => busy = "Đang quay" };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => { applied++; return Task.CompletedTask; }, () => busy);
        vm.Initialize(new()); await vm.CheckCommand.ExecuteAsync();
        await vm.UpdateCommand.ExecuteAsync();
        Assert.Equal(0, applied); Assert.Contains("Đang quay", vm.Status); Assert.False(vm.CanInstall);
        busy = null; vm.RefreshActivity(); Assert.True(vm.CanInstall);
        service.Downloaded = null; service.Opening = () => busy = "Đang nén";
        await vm.UpdateCommand.ExecuteAsync(); Assert.Equal(0, applied); Assert.Equal(1, service.Downloads);
        busy = null; service.Opening = null; vm.RefreshActivity();
        await vm.UpdateCommand.ExecuteAsync(); Assert.Equal(1, applied);
        busy = "Đang chạy phụ đề trực tiếp"; vm.RefreshActivity(); Assert.False(vm.UpdateCommand.CanExecute(null));
    }
    [Fact]
    public async Task UpdateViewModelManualNetworkErrorAndSilentAutomaticFailure()
    {
        using var service = new Service { FailCheck = true };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => Task.CompletedTask, () => null);
        vm.Initialize(new()); string initial = vm.Status;
        Assert.False(await vm.CheckAsync(automatic: true)); Assert.Equal(initial, vm.Status); Assert.Null(vm.Release);
        await vm.CheckCommand.ExecuteAsync();
        Assert.Contains("kết nối", vm.Status); Assert.True(vm.CanEdit); Assert.False(vm.CanInstall);
    }
    [Fact]
    public async Task UpdateViewModelCancelDownloadRestoresCommands()
    {
        using var service = new Service { WaitDownload = true };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => Task.CompletedTask, () => null);
        vm.Initialize(new()); await vm.CheckCommand.ExecuteAsync();
        Task updating = vm.UpdateCommand.ExecuteAsync();
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsWorking); Assert.False(vm.CheckCommand.CanExecute(null));
        vm.CancelCommand.Execute(null); await updating;
        Assert.False(vm.IsWorking); Assert.Contains("hủy", vm.Status); Assert.True(vm.UpdateCommand.CanExecute(null));
        Assert.Equal(0, service.Opens);
    }
    [Fact]
    public async Task UpdateViewModelMissingKeyCannotInstallAndManualIgnoresThrottleAndSkip()
    {
        using var service = new Service { Verified = false };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => throw new Exception("Must not apply"), () => null);
        vm.Initialize(new(false, DateTimeOffset.UtcNow, "2.0.0"));
        await vm.CheckCommand.ExecuteAsync(); Assert.Equal(1, service.Checks); Assert.Contains("khóa phát hành", vm.Status);
        Assert.False(vm.CanInstall); await vm.UpdateCommand.ExecuteAsync(); Assert.Equal(0, service.Downloads);
    }
    [Fact]
    public async Task UpdateViewModelLaunchFailureKeepsCommandsUsableAndRetainsDownload()
    {
        using var service = new Service(); int attempts = 0;
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask,
            (_, _) => { attempts++; throw new IOException("Không khởi chạy được bộ cài."); }, () => null);
        vm.Initialize(new()); await vm.CheckCommand.ExecuteAsync(); await vm.UpdateCommand.ExecuteAsync();
        Assert.Contains("Không khởi chạy", vm.Status); Assert.True(vm.CanEdit);
        await vm.UpdateCommand.ExecuteAsync(); Assert.Equal(2, attempts); Assert.Equal(1, service.Downloads);
    }
    [Fact]
    public async Task UpdateViewModelPreferenceWritesAreOrdered()
    {
        using var service = new Service();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new List<UpdatePreferences>();
        async Task Save(UpdatePreferences p) { if (saved.Count == 0) await first.Task; saved.Add(p); }
        using var vm = new UpdateViewModel(service, Save, (_, _) => Task.CompletedTask, () => null);
        vm.Initialize(new()); vm.CheckOnStartup = false; vm.CheckOnStartup = true;
        first.SetResult(); await vm.FlushAsync();
        Assert.Equal(2, saved.Count); Assert.False(saved[0].CheckOnStartup); Assert.True(saved[1].CheckOnStartup);
    }
    [Fact]
    public async Task UpdateViewModelPreferenceDiskErrorIsVisibleAndPreventsHandoff()
    {
        using var service = new Service();
        using var vm = new UpdateViewModel(service, _ => throw new IOException("Disk full"), (_, _) => throw new Exception("Must not apply"), () => null);
        vm.Initialize(new()); await vm.CheckCommand.ExecuteAsync();
        Assert.Equal(0, service.Checks); Assert.Contains("Không lưu được", vm.Status); Assert.True(vm.CanEdit);
    }
    private sealed class Service : IUpdateService, IDisposable
    {
        public string CurrentVersion => "1.0.0";
        public string CheckStatus => Verified ? "Có bản 2.0.0." : "Bản này chưa cấu hình khóa phát hành";
        public int Checks, Downloads, Opens;
        public bool FailCheck, WaitDownload, Verified = true;
        public Action? Downloaded, Opening;
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NeveMedia-UpdateVM-" + Guid.NewGuid().ToString("N") + ".exe");
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<UpdateRelease?> CheckAsync(CancellationToken cancellationToken = default)
        { Checks++; return FailCheck ? Task.FromException<UpdateRelease?>(new System.Net.Http.HttpRequestException("offline")) : Task.FromResult<UpdateRelease?>(new("2.0.0", "Bản mới", 128, Verified)); }
        public async Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default)
        {
            Downloads++; Started.TrySetResult();
            if (WaitDownload) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            await File.WriteAllTextAsync(Path, "fixture", cancellationToken);
            progress?.Report(new(128, 128)); Downloaded?.Invoke();
        }
        public Task<FileStream> OpenInstallerAsync(CancellationToken cancellationToken = default)
        { Opens++; Opening?.Invoke(); return Task.FromResult(new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read)); }
        public void Dispose()
        {
            string full = System.IO.Path.GetFullPath(Path);
            Assert.StartsWith(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()), full, StringComparison.OrdinalIgnoreCase);
            if (File.Exists(full)) File.Delete(full);
        }
    }
}
