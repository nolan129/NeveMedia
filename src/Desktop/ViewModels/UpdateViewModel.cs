using System.IO;
using System.Net.Http;
using NeveMedia.Application.Update;

namespace NeveMedia.Desktop.ViewModels;

public sealed class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly IUpdateService service;
    private readonly Func<string, Task> save;
    private readonly Func<string, CancellationToken, Task> apply;
    private readonly Func<string?> busyReason;
    private CancellationTokenSource? operation;
    private string sourceUrl = "", status = "Để trống URL để tắt cập nhật. Chỉ kiểm tra khi bạn bấm nút.", blockedReason = "";
    private UpdateRelease? release;
    private bool working, downloaded, disposed;
    private double progress;
    public UpdateViewModel(IUpdateService service, Func<string, Task> save, Func<string, CancellationToken, Task> apply, Func<string?> busyReason)
    {
        this.service = service; this.save = save; this.apply = apply; this.busyReason = busyReason;
        CheckCommand = new(Check, Error, () => CanEdit && !string.IsNullOrWhiteSpace(SourceUrl));
        DownloadCommand = new(Download, Error, () => CanEdit && release is not null && !downloaded);
        InstallCommand = new(Install, Error, () => CanInstall);
        CancelCommand = new(_ => operation?.Cancel(), _ => IsWorking);
    }
    public string SourceUrl
    {
        get => sourceUrl;
        set { if (Set(ref sourceUrl, value)) { release = null; downloaded = false; Notify(); } }
    }
    public string CurrentVersion => service.CurrentVersion;
    public string Status { get => status; private set => Set(ref status, value); }
    public string ReleaseInfo => release is null ? "Chưa có bản cập nhật đã xác minh." : $"Phiên bản {release.Version} · {release.Size / 1048576d:0.0} MB\n{release.Notes}";
    public double Progress { get => progress; private set => Set(ref progress, value); }
    public bool IsWorking => working;
    public bool CanEdit => !working && !disposed;
    public string BlockedReason => blockedReason;
    public bool CanInstall => CanEdit && downloaded && string.IsNullOrEmpty(blockedReason);
    public AsyncCommand CheckCommand { get; }
    public AsyncCommand DownloadCommand { get; }
    public AsyncCommand InstallCommand { get; }
    public RelayCommand CancelCommand { get; }
    public void Initialize(string url) { SourceUrl = url; RefreshActivity(); }
    public void RefreshActivity()
    {
        string reason = busyReason() ?? "";
        if (reason != blockedReason) { blockedReason = reason; Changed(nameof(BlockedReason)); Changed(nameof(CanInstall)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }
    private async Task Check() => await Run(async ct =>
    {
        release = null; downloaded = false; Progress = 0; Notify();
        NeveMedia.Infrastructure.Storage.Update.UpdateManifestVerifier.Https(SourceUrl.Trim());
        await save(SourceUrl.Trim());
        Status = "Đang kiểm tra phiên bản và chữ ký…";
        release = await service.CheckAsync(SourceUrl.Trim(), ct);
        Status = release is null ? "Bạn đang dùng phiên bản mới nhất." : "Chữ ký hợp lệ. Bạn có thể tải bản cập nhật.";
    });
    public async Task SaveSourceAsync()
    {
        if (disposed || working) return;
        try
        {
            string url = SourceUrl.Trim();
            if (url.Length > 0) NeveMedia.Infrastructure.Storage.Update.UpdateManifestVerifier.Https(url);
            await save(url);
            if (url.Length == 0) Status = "Đã tắt nguồn cập nhật.";
        }
        catch (Exception error) { Error(error); }
    }
    private async Task Download() => await Run(async ct =>
    {
        if (release is null) return;
        Status = "Đang tải và xác minh gói cập nhật…";
        await service.DownloadAsync(release, new Progress<UpdateProgress>(p => { if (working && !disposed) Progress = p.Percent; }), ct);
        downloaded = true; Status = "Đã xác minh gói. Có thể cài đặt khi các tác vụ khác kết thúc.";
    });
    private async Task Install() => await Run(async ct =>
    {
        if (busyReason() is { } reason) throw new InvalidOperationException(reason);
        Status = "Đang chuẩn bị cập nhật và kiểm tra tác vụ cần bảo vệ…";
        string path = await service.PrepareApplyAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (busyReason() is { } finalReason) throw new InvalidOperationException(finalReason);
        await apply(path, ct);
    });
    private async Task Run(Func<CancellationToken, Task> action)
    {
        working = true; operation = new(); Notify();
        try { await action(operation.Token); }
        catch (OperationCanceledException) { Status = operation.IsCancellationRequested ? "Đã hủy cập nhật." : "Kết nối cập nhật quá thời gian chờ. Hãy thử lại."; }
        finally { operation.Dispose(); operation = null; working = false; RefreshActivity(); Notify(); }
    }
    private void Error(Exception error) => Status = error switch
    {
        HttpRequestException => "Không kết nối được nguồn cập nhật. Hãy kiểm tra URL và kết nối mạng. " + error.Message,
        UnauthorizedAccessException => "Không có quyền ghi thư mục cập nhật hoặc thư mục app. Hãy chuyển bản portable đến thư mục bạn có quyền ghi.",
        IOException => "Không đọc/ghi được dữ liệu cập nhật. " + error.Message,
        _ => "Không cập nhật được: " + error.Message
    };
    private void Notify()
    {
        foreach (string p in new[] { nameof(IsWorking), nameof(CanEdit), nameof(CanInstall), nameof(ReleaseInfo) }) Changed(p);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public void Dispose() { disposed = true; operation?.Cancel(); }
}
