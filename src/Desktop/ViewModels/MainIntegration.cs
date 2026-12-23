using System.IO;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Desktop.ViewModels;

public sealed record RecordingPreferences(AfterRecordingAction Action, string? SaveDirectory,
    int RetentionHours = 24, long QuotaBytes = QuotaPolicy.DefaultQuotaBytes, bool StartupEnabled = false,
    bool CloseToTray = true, bool StartInTray = true, bool KeepReady = false);

public sealed class MainRecordingPreferences(IArtifactStore store, SharingService sharing,
    Action<TemporaryStorageOptions>? configureStorage = null, IStartupRegistration? startup = null)
{
    public const string ActionSetting = "recording.afterRecordingAction";
    public const string RetentionSetting = "storage.readyRetentionHours";
    public const string QuotaSetting = "storage.quotaBytes";
    public const string CloseToTraySetting = "app.closeToTray";
    public const string StartInTraySetting = "app.startInTray";
    /// <summary>Also read by the tray process (rust/nm-app/src/tray.rs).</summary>
    public const string KeepReadySetting = "app.keepReady";
    public Task<RecordingPreferences> Load() => store.ExecuteAsync(s =>
    {
        bool closeToTray = s.GetSetting(CloseToTraySetting) != "false", startInTray = s.GetSetting(StartInTraySetting) != "false";
        if (startup is not null) startup.StartInTray = startInTray;
        var value = s.GetSetting(ActionSetting);
        var action = Enum.TryParse<AfterRecordingAction>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed : AfterRecordingAction.ShowResult;
        var retention = int.TryParse(s.GetSetting(RetentionSetting), out var hours) && hours is 24 or 48 or 168 ? hours : 24;
        var quota = long.TryParse(s.GetSetting(QuotaSetting), out var bytes) && bytes >= TemporaryStorageOptions.BytesPerGiB &&
            bytes <= 1024 * TemporaryStorageOptions.BytesPerGiB && bytes % TemporaryStorageOptions.BytesPerGiB == 0
            ? bytes : QuotaPolicy.DefaultQuotaBytes;
        return Task.FromResult(new RecordingPreferences(action, s.GetSetting(SharingService.AutoSaveDirectorySetting),
            retention, quota, startup?.IsEnabled ?? false, closeToTray, startInTray, s.GetSetting(KeepReadySetting) == "true"));
    });
    public Task SetCloseToTray(bool enabled) => store.ExecuteAsync(s =>
    { s.SetSetting(CloseToTraySetting, enabled ? "true" : "false"); return Task.FromResult(true); });
    public Task SetKeepReady(bool enabled) => store.ExecuteAsync(s =>
    { s.SetSetting(KeepReadySetting, enabled ? "true" : "false"); return Task.FromResult(true); });
    public async Task SetStartInTray(bool enabled)
    {
        await store.ExecuteAsync(s => { s.SetSetting(StartInTraySetting, enabled ? "true" : "false"); return Task.FromResult(true); }).ConfigureAwait(false);
        if (startup is null) return;
        startup.StartInTray = enabled;
        // Rewrite the Run value so an already enabled "start with Windows" picks the new argument up.
        if (startup.IsEnabled) startup.SetEnabled(true);
    }
    public async Task SetAction(AfterRecordingAction action)
    {
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        if (action is AfterRecordingAction.AutoSave or AfterRecordingAction.AutoCopyAndSave)
        {
            var current = await Load().ConfigureAwait(false);
            if (current.SaveDirectory is null || !Directory.Exists(current.SaveDirectory))
                throw new InvalidOperationException("Chọn thư mục lưu trước khi bật lưu tự động.");
            await sharing.ConfigureAutoSaveDirectoryAsync(current.SaveDirectory).ConfigureAwait(false);
        }
        await store.ExecuteAsync(s => { s.SetSetting(ActionSetting, action.ToString()); return Task.FromResult(true); }).ConfigureAwait(false);
    }
    public Task SetDirectory(string path) => sharing.ConfigureAutoSaveDirectoryAsync(path);
    public async Task InitializeStorage()
    {
        var current = await Load().ConfigureAwait(false);
        configureStorage?.Invoke(new(current.RetentionHours, current.QuotaBytes));
        // Heal an old startup entry (no --tray, or a moved install folder) so "start with Windows" behaves like the setting says.
        try { startup?.Refresh(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }
    public async Task SetStorage(TemporaryStorageOptions options)
    {
        options.Validate();
        await store.ExecuteAsync(async s =>
        {
            await s.AtomicAsync(() =>
            {
                s.SetSetting(RetentionSetting, options.RetentionHours.ToString(System.Globalization.CultureInfo.InvariantCulture));
                s.SetSetting(QuotaSetting, options.QuotaBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        configureStorage?.Invoke(options);
    }
    public Task SetStartup(bool enabled)
    {
        if (startup is null) throw new InvalidOperationException("Startup registration is unavailable.");
        startup.SetEnabled(enabled);
        return Task.CompletedTask;
    }
}

public sealed record MainIntegration(MainRecordingPreferences Preferences, IArtifactStore Store,
    Func<RecordingArtifact, AfterRecordingAction, Task<AfterRecordingResult>> AfterRecording,
    Func<RecordingArtifact, Task<IDisposable>> AcquirePreviewLease, Action<string> OpenFile,
    Func<string?>? ChooseFolder = null, Func<Task>? CleanupNow = null);

public sealed class CleanupSelectionRow(CleanupCandidate candidate)
{
    public CleanupCandidate Candidate { get; } = candidate;
    public bool CanSelect => Candidate.DeferredReason is not ("Leased" or "ActiveJob");
    public bool IsSelected { get; set; } = !candidate.RequiresSelection && candidate.DeferredReason is not ("Leased" or "ActiveJob");
    public static IReadOnlyList<string> SelectedIds(IEnumerable<CleanupSelectionRow> rows) =>
        rows.Where(row => row.CanSelect && row.IsSelected).Select(row => row.Candidate.ArtifactId).Distinct().ToArray();
}

/// <summary>Both user Stop and automatic/quota Stop can deliver the same Ready artifact.</summary>
public sealed class RecordingCompletionGate
{
    private readonly Dictionary<string, Task> completions = new(StringComparer.Ordinal);
    private readonly object gate = new();
    public Task Run(RecordingArtifact artifact, Func<RecordingArtifact, Task> complete)
    {
        lock (gate)
        {
            if (completions.TryGetValue(artifact.Id, out var current)) return current;
            // Yield before invoking user code, so reentrant delivery already sees the registered task.
            var pending = RunAsync();
            completions.Add(artifact.Id, pending);
            return pending;
        }
        async Task RunAsync() { await Task.Yield(); await complete(artifact); }
    }
}
