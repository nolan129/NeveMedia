using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    private readonly MainRecordingPreferences? preferences;
    private readonly SemaphoreSlim changes = new(1, 1);
    private static readonly int[] RetentionHours = [24, 48, 168];
    private int actionIndex, retentionIndex, quotaGiB = 2, operations;
    private bool startupEnabled;
    private string saveDirectory = "";
    private Task pending = Task.CompletedTask;
    public SettingsViewModel(MainViewModel shell, MainRecordingPreferences? preferences = null,
        Func<string?>? chooseFolder = null, Func<Task>? cleanupNow = null) : base(shell)
    {
        this.preferences = preferences;
        ChooseFolderCommand = new(async () =>
        {
            if (preferences is null || chooseFolder is null) return;
            var path = chooseFolder();
            if (path is null) return;
            if (await Enqueue(() => Task.Run(() => preferences.SetDirectory(path)))) Shell.Report("SaveFolderConfigured");
        }, Shell.ReportError, () => preferences is not null && !Shell.IsBusy);
        CleanupCommand = new(async () =>
        {
            if (cleanupNow is not null) await Enqueue(cleanupNow);
        }, Shell.ReportError, () => cleanupNow is not null && !Shell.IsBusy);
    }
    public string[] AfterActions { get; } = [UiText.Get("AfterShowResult"), UiText.Get("AfterAutoCopy"),
        UiText.Get("AfterAutoSave"), UiText.Get("AfterAutoCopyAndSave")];
    public string[] Retentions { get; } = [UiText.Get("OneDay"), UiText.Get("TwoDays"), UiText.Get("SevenDays")];
    public AfterRecordingAction Action => (AfterRecordingAction)actionIndex;
    public bool CanEdit => preferences is not null && !Shell.IsBusy;
    public bool IsWorking => operations > 0;
    public int ActionIndex
    {
        get => actionIndex;
        set
        {
            if (value is < 0 or > 3 || value == actionIndex || preferences is null) return;
            actionIndex = value; Changed();
            _ = Enqueue(() => Task.Run(() => preferences.SetAction((AfterRecordingAction)value)));
        }
    }
    public int RetentionIndex
    {
        get => retentionIndex;
        set
        {
            if (value < 0 || value >= RetentionHours.Length || value == retentionIndex || preferences is null) return;
            retentionIndex = value; Changed();
            SaveStorage();
        }
    }
    public int QuotaGiB
    {
        get => quotaGiB;
        set
        {
            if (value == quotaGiB || preferences is null) return;
            if (value is < 1 or > 1024) { Shell.Report("InvalidQuota"); Changed(); return; }
            quotaGiB = value; Changed();
            SaveStorage();
        }
    }
    public bool StartupEnabled
    {
        get => startupEnabled;
        set
        {
            if (value == startupEnabled || preferences is null) return;
            startupEnabled = value; Changed();
            _ = Enqueue(() => Task.Run(() => preferences.SetStartup(value)));
        }
    }
    public string SaveDirectory => saveDirectory;
    public AsyncCommand ChooseFolderCommand { get; }
    public AsyncCommand CleanupCommand { get; }
    private void SaveStorage()
    {
        var options = new TemporaryStorageOptions(RetentionHours[retentionIndex], quotaGiB * TemporaryStorageOptions.BytesPerGiB);
        _ = Enqueue(() => Task.Run(() => preferences!.SetStorage(options)));
    }
    public async Task InitializeAsync()
    {
        if (preferences is null) return;
        await Task.Run(preferences.InitializeStorage);
        Apply(await Task.Run(preferences.Load));
    }
    private void Apply(RecordingPreferences current)
    {
        actionIndex = (int)current.Action; saveDirectory = current.SaveDirectory ?? "";
        retentionIndex = Array.IndexOf(RetentionHours, current.RetentionHours);
        quotaGiB = checked((int)(current.QuotaBytes / TemporaryStorageOptions.BytesPerGiB));
        startupEnabled = current.StartupEnabled;
        foreach (var property in new[] { nameof(ActionIndex), nameof(SaveDirectory), nameof(RetentionIndex),
            nameof(QuotaGiB), nameof(StartupEnabled), nameof(CanEdit) }) Changed(property);
    }
    private Task<bool> Enqueue(Func<Task> operation)
    {
        var task = Persist();
        pending = task;
        return task;
        async Task<bool> Persist()
        {
            operations++; ActivityChanged();
            await changes.WaitAsync();
            var succeeded = false;
            try { await operation(); succeeded = true; }
            catch (Exception error) { Shell.ReportError(error); }
            finally
            {
                try
                {
                    // Refresh from durable/Windows state on success AND failure, once queued writes settle.
                    if (operations == 1 && preferences is not null) Apply(await Task.Run(preferences.Load));
                }
                catch (Exception error) { Shell.ReportError(error); }
                changes.Release(); operations--; ActivityChanged();
            }
            return succeeded;
        }
    }
    private void ActivityChanged()
    {
        Changed(nameof(IsWorking)); Changed(nameof(CanEdit)); Shell.SharingActivityChanged();
    }
    public Task FlushAsync() => pending;
}
