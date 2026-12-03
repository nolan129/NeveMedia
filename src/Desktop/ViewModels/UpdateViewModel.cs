using System.IO;
using System.Net.Http;
using NeveMedia.Application.Update;

namespace NeveMedia.Desktop.ViewModels;

public sealed class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly IUpdateService service;
    private readonly Func<UpdatePreferences, Task> save;
    private readonly Func<string, CancellationToken, Task> apply;
    private readonly Func<string?> busyReason;
    private readonly Func<DateTimeOffset> now;
    private CancellationTokenSource? operation;
    private UpdatePreferences preferences = new();
    private Task saving = Task.CompletedTask;
    private Exception? saveError;
    private string status = "Kiểm tra phiên bản mới trên GitHub Releases.", blockedReason = "";
    private UpdateRelease? release;
    private bool working, downloaded, disposed;
    private double progress;
    public UpdateViewModel(IUpdateService service, Func<UpdatePreferences, Task> save,
        Func<string, CancellationToken, Task> apply, Func<string?> busyReason, Action? openGitHub = null, Func<DateTimeOffset>? now = null)
    {
        this.service = service; this.save = save; this.apply = apply; this.busyReason = busyReason;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        CheckCommand = new(async () => { await CheckAsync(); }, Error, () => CanEdit);
        UpdateCommand = new(Update, Error, () => CanInstall);
        CancelCommand = new(_ => operation?.Cancel(), _ => IsWorking);
        OpenGitHubCommand = new(_ => { try { openGitHub?.Invoke(); } catch (Exception ex) { Error(ex); } });
    }
    public UpdatePreferences Preferences => preferences;
    public UpdateRelease? Release => release;
    public string CurrentVersion => service.CurrentVersion;
    public string VersionChange => $"{CurrentVersion} → {release?.Version}";
    public string Status { get => status; private set => Set(ref status, value); }
    public string ReleaseInfo => release is null ? "Chưa có bản cập nhật." : $"Phiên bản {release.Version}\n{release.Notes}";
    public string ReleaseNotes => release?.Notes ?? "";
    public double Progress { get => progress; private set => Set(ref progress, value); }
    public bool IsWorking => working;
    public bool CanEdit => !working && !disposed;
    public string BlockedReason => blockedReason;
    public bool CanInstall => CanEdit && release?.IsVerified == true && string.IsNullOrEmpty(blockedReason);
    public bool CheckOnStartup
    {
        get => preferences.CheckOnStartup;
        set
        {
            if (value == preferences.CheckOnStartup) return;
            preferences = preferences with { CheckOnStartup = value }; Changed(); QueueSave();
        }
    }
    public bool SkipThisVersion
    {
        get => release is not null && preferences.SkippedVersion == release.Version;
        set
        {
            if (release is null || value == SkipThisVersion) return;
            preferences = preferences with { SkippedVersion = value ? release.Version : null }; Changed(); QueueSave();
        }
    }
    public AsyncCommand CheckCommand { get; }
    public AsyncCommand UpdateCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand OpenGitHubCommand { get; }
    public void Initialize(UpdatePreferences value) { preferences = value; Changed(nameof(CheckOnStartup)); RefreshActivity(); }
    public void RefreshActivity()
    {
        string reason = busyReason() ?? "";
        if (reason != blockedReason) { blockedReason = reason; Changed(nameof(BlockedReason)); Notify(); }
    }
    private void QueueSave()
    {
        var snapshot = preferences;
        saving = PersistAfter(saving, snapshot);
    }
    private async Task PersistAfter(Task previous, UpdatePreferences snapshot)
    {
        await previous;
        try { await save(snapshot); saveError = null; }
        catch (Exception ex) { saveError = ex; Error(ex); }
    }
    public async Task FlushAsync()
    {
        await saving;
        if (saveError is not null) throw new IOException("Không lưu được cài đặt cập nhật. Hãy kiểm tra quyền ghi và dung lượng ổ đĩa.", saveError);
    }
    public async Task<bool> CheckAsync(bool automatic = false)
    {
        if (!CanEdit) return false;
        return await Run(async ct =>
        {
            release = null; downloaded = false; Progress = 0; Notify();
            preferences = preferences with { LastCheckedAt = now() }; QueueSave(); await FlushAsync();
            if (!automatic) Status = "Đang kiểm tra phiên bản và chữ ký…";
            release = await service.CheckAsync(ct);
            Status = service.CheckStatus;
        }, automatic);
    }
    private async Task Update() => await Run(async ct =>
    {
        if (release is null || !release.IsVerified) return;
        if (busyReason() is { } reason) throw new InvalidOperationException(reason);
        if (!downloaded)
        {
            Status = "Đang tải và xác minh bộ cài…";
            await service.DownloadAsync(release, new Progress<UpdateProgress>(p => { if (working && !disposed) Progress = p.Percent; }), ct);
            downloaded = true;
        }
        Status = "Đang kiểm tra bộ cài và tác vụ cần bảo vệ…";
        await using var installer = await service.OpenInstallerAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (busyReason() is { } finalReason) throw new InvalidOperationException(finalReason);
        await FlushAsync();
        await apply(installer.Name, ct);
        Status = "Đã mở bộ cài. Đang đóng ứng dụng…";
    });
    private async Task<bool> Run(Func<CancellationToken, Task> action, bool silent = false)
    {
        working = true; operation = new(); Notify();
        try { await action(operation.Token); return true; }
        catch (OperationCanceledException)
        {
            if (!silent) Status = operation.IsCancellationRequested ? "Đã hủy cập nhật." : "Kết nối cập nhật quá thời gian chờ. Hãy thử lại.";
            return false;
        }
        catch (Exception ex) { if (!silent) Error(ex); return false; }
        finally { operation.Dispose(); operation = null; working = false; RefreshActivity(); Notify(); }
    }
    private void Error(Exception error) => Status = error switch
    {
        HttpRequestException => "Không kết nối được GitHub Releases. Hãy kiểm tra kết nối mạng. " + error.Message,
        UnauthorizedAccessException => "Không có quyền đọc/ghi thư mục cập nhật trong LocalAppData.",
        IOException => "Không đọc/ghi được dữ liệu cập nhật. " + error.Message,
        _ => "Không cập nhật được: " + error.Message
    };
    private void Notify()
    {
        foreach (string p in new[] { nameof(IsWorking), nameof(CanEdit), nameof(CanInstall), nameof(Release), nameof(ReleaseInfo),
            nameof(ReleaseNotes), nameof(VersionChange), nameof(SkipThisVersion) }) Changed(p);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public void Dispose() { disposed = true; operation?.Cancel(); }
}
