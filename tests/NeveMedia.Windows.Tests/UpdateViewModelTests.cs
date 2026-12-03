using NeveMedia.Application.Update;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Windows.Tests;

public sealed class UpdateViewModelTests
{
    [Fact]
    public async Task UpdateViewModelManualFlowAndSourceInvalidation()
    {
        var service = new Service(); var saved = new List<string>(); int applied = 0;
        using var vm = new UpdateViewModel(service, s => { saved.Add(s); return Task.CompletedTask; }, (_, _) => { applied++; return Task.CompletedTask; }, () => null);
        vm.Initialize(""); Assert.False(vm.CheckCommand.CanExecute(null)); Assert.Equal(0, service.Checks);
        vm.SourceUrl = "https://updates.invalid/app.json";
        await vm.CheckCommand.ExecuteAsync(); Assert.Single(saved); Assert.Contains("2.0.0", vm.ReleaseInfo); Assert.False(vm.CanInstall);
        await vm.DownloadCommand.ExecuteAsync(); Assert.True(vm.CanInstall);
        await vm.InstallCommand.ExecuteAsync(); Assert.Equal(1, applied);
        vm.SourceUrl = ""; Assert.False(vm.CanInstall); await vm.SaveSourceAsync(); Assert.Equal("", saved.Last());
    }
    [Fact]
    public async Task UpdateViewModelRefusesNewActivityDuringPrepare()
    {
        string? busy = null; int applied = 0;
        var service = new Service { Preparing = () => busy = "Đang quay" };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => { applied++; return Task.CompletedTask; }, () => busy);
        vm.Initialize("https://updates.invalid/app.json");
        await vm.CheckCommand.ExecuteAsync(); await vm.DownloadCommand.ExecuteAsync();
        await vm.InstallCommand.ExecuteAsync();
        Assert.Equal(0, applied); Assert.Contains("Đang quay", vm.Status); Assert.False(vm.CanInstall);
        busy = null; vm.RefreshActivity(); Assert.True(vm.CanInstall);
        busy = "Đang chạy phụ đề trực tiếp"; vm.RefreshActivity(); Assert.False(vm.InstallCommand.CanExecute(null));
    }
    [Fact]
    public async Task UpdateViewModelInvalidSourceAndNetworkErrorRemainUsable()
    {
        var service = new Service { FailCheck = true };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => Task.CompletedTask, () => null);
        vm.Initialize("http://updates.invalid/app.json");
        await vm.CheckCommand.ExecuteAsync(); Assert.Equal(0, service.Checks); Assert.Contains("HTTPS", vm.Status);
        vm.SourceUrl = "https://updates.invalid/app.json";
        await vm.CheckCommand.ExecuteAsync(); Assert.Contains("kết nối", vm.Status); Assert.True(vm.CanEdit); Assert.False(vm.CanInstall);
    }
    [Fact]
    public async Task UpdateViewModelCancelDownloadRestoresCommands()
    {
        var service = new Service { WaitDownload = true };
        using var vm = new UpdateViewModel(service, _ => Task.CompletedTask, (_, _) => Task.CompletedTask, () => null);
        vm.Initialize("https://updates.invalid/app.json"); await vm.CheckCommand.ExecuteAsync();
        Task downloading = vm.DownloadCommand.ExecuteAsync();
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsWorking); Assert.False(vm.CheckCommand.CanExecute(null));
        vm.CancelCommand.Execute(null); await downloading;
        Assert.False(vm.IsWorking); Assert.False(vm.CanInstall); Assert.Contains("hủy", vm.Status); Assert.True(vm.DownloadCommand.CanExecute(null));
    }
    private sealed class Service : IUpdateService
    {
        public string CurrentVersion => "1.0.0";
        public int Checks;
        public bool FailCheck, WaitDownload;
        public Action? Preparing;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<UpdateRelease?> CheckAsync(string manifestUrl, CancellationToken cancellationToken = default)
        { Checks++; return FailCheck ? Task.FromException<UpdateRelease?>(new System.Net.Http.HttpRequestException("offline")) : Task.FromResult<UpdateRelease?>(new("2.0.0", "Bản mới", 128)); }
        public async Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default)
        { Started.TrySetResult(); if (WaitDownload) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); progress?.Report(new(128, 128)); }
        public Task<string> PrepareApplyAsync(CancellationToken cancellationToken = default) { Preparing?.Invoke(); return Task.FromResult("unused-test-path"); }
    }
}
