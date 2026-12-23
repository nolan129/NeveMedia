using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;
using NeveMedia.Application;
using NeveMedia.Desktop.Services.Recording;

namespace NeveMedia.Desktop.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    private int selectedTabIndex, subtitleTabIndex;
    public int SelectedTabIndex { get => selectedTabIndex; set => Set(ref selectedTabIndex, value); }
    public int SubtitleTabIndex { get => subtitleTabIndex; set => Set(ref subtitleTabIndex, value); }
    public void SelectTab(string? tab)
    {
        SelectedTabIndex = tab switch
        {
            "record" => 1, "capture" => 2, "player" => 3, "subtitles" or "live" or "translation" => 4,
            "models" => 5, "storage" => 6, "hotkeys" => 7, "about" => 8, _ => 0
        };
        SubtitleTabIndex = tab switch { "live" => 1, "translation" => 2, _ => 0 };
    }
    private readonly MainRecordingPreferences? preferences;
    private readonly SemaphoreSlim changes = new(1, 1);
    private static readonly int[] RetentionHours = [24, 48, 168];
    private int actionIndex, retentionIndex, quotaGiB = 2, operations;
    private bool startupEnabled;
    private string saveDirectory = "";
    private Task pending = Task.CompletedTask;
    private Task overlayPending = Task.CompletedTask;
    private OverlayPreferences overlay = new();
    private OverlayPreferences durableOverlay = new();
    private readonly IArtifactStore? overlayStore;
    public TranslationSettingsViewModel? Translation { get; private set; }
    public UpdateViewModel? Update { get; private set; }
    public void ConfigureUpdate(UpdateViewModel value) { Update = value; Changed(nameof(Update)); }
    public LiveOverlaySettingsViewModel? LiveOverlay { get; private set; }
    public void ConfigureLiveOverlay(LiveOverlaySettingsViewModel value) { LiveOverlay = value; Changed(nameof(LiveOverlay)); }
    public void ConfigureTranslation(TranslationSettingsViewModel value) { Translation = value; Changed(nameof(Translation)); }
    public SettingsViewModel(MainViewModel shell, MainRecordingPreferences? preferences = null,
        Func<string?>? chooseFolder = null, Func<Task>? cleanupNow = null, IArtifactStore? overlayStore = null) : base(shell)
    {
        this.preferences = preferences;
        this.overlayStore = overlayStore;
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
    // Border visibility remains editable during recording, independently of capture options.
    public bool CanEditBorder => preferences is not null || Shell.IsSimulated;
    public bool ShowRecordingBorder
    {
        get => overlay.ShowBorder;
        set
        {
            if (value == overlay.ShowBorder || !CanEditBorder) return;
            overlay = overlay with { ShowBorder = value }; Changed(); SaveOverlay();
        }
    }
    public bool ShowCameraPreview
    {
        get => overlay.ShowCameraPreview;
        set
        {
            if (value == overlay.ShowCameraPreview || !CanEditBorder) return;
            overlay = overlay with { ShowCameraPreview = value }; Changed(); SaveOverlay();
        }
    }
    internal PixelRect? RegionFor(CaptureSource source) => overlay.Restore(source);
    internal void RememberRegion(CaptureSource source, PixelRect region)
    {
        var saved = new RememberedRegion(source.Id, source.NativeTarget, RegionGeometry.Fit(source.Bounds, region), source.Bounds);
        overlay = overlay with { Regions = (overlay.Regions ?? []).Where(r => r is not null && !OverlayPreferences.Matches(r, source)).Append(saved).ToArray() };
        SaveOverlay();
    }
    internal void KeepRegionsFor(IReadOnlyList<CaptureSource> monitors)
    {
        var kept = (overlay.Regions ?? []).Where(r => r is not null && monitors.Any(m => OverlayPreferences.Matches(r, m))).ToArray();
        if (kept.Length == (overlay.Regions?.Length ?? 0)) return;
        overlay = overlay with { Regions = kept }; SaveOverlay();
    }
    private async Task<IArtifactStore?> GetOverlayStore() => overlayStore ??
        (preferences is null ? null : (await RecordingStorage.Current).Store);
    private void SaveOverlay()
    {
        var snapshot = overlay;
        var previous = overlayPending;
        overlayPending = Task.Run(Persist);
        async Task Persist()
        {
            await previous;
            try
            {
                if (await GetOverlayStore() is { } store) await snapshot.Save(store);
                durableOverlay = snapshot;
            }
            catch (Exception error)
            {
                // Never wait for the UI dispatcher: shutdown flushes these writes before disposing storage.
                var restored = durableOverlay;
                _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Shell.ReportError(error);
                    if (!ReferenceEquals(overlay, snapshot)) return;
                    overlay = restored; Changed(nameof(ShowRecordingBorder)); Changed(nameof(ShowCameraPreview)); Shell.Record.NotifyRegionChanged();
                }));
            }
        }
    }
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
    private bool closeToTray = true, startInTray = true;
    /// <summary>Closing the window hides the app in the system tray; it only quits from the tray menu (or File > Exit).</summary>
    public bool CloseToTray
    {
        get => closeToTray;
        set
        {
            if (value == closeToTray || preferences is null) return;
            closeToTray = value; Changed();
            _ = Enqueue(() => Task.Run(() => preferences.SetCloseToTray(value)));
        }
    }
    /// <summary>When started with Windows the app starts hidden in the tray instead of opening its window.</summary>
    public bool StartInTray
    {
        get => startInTray;
        set
        {
            if (value == startInTray || preferences is null) return;
            startInTray = value; Changed();
            _ = Enqueue(() => Task.Run(() => preferences.SetStartInTray(value)));
        }
    }
    private bool keepReady;
    /// <summary>Stays in memory when idle, so that a capture starts at once. Otherwise only the tray process stays (IdleExit).</summary>
    public bool KeepReady
    {
        get => keepReady;
        set
        {
            if (value == keepReady || preferences is null) return;
            keepReady = value; Changed();
            _ = Enqueue(() => Task.Run(() => preferences.SetKeepReady(value)));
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
        if (await GetOverlayStore() is { } store)
        {
            overlay = durableOverlay = await Task.Run(() => OverlayPreferences.Load(store));
            Changed(nameof(ShowRecordingBorder));
            Changed(nameof(ShowCameraPreview));
            Shell.Record.RestoreRememberedRegions();
        }
        if (preferences is null) return;
        await Task.Run(preferences.InitializeStorage);
        Apply(await Task.Run(preferences.Load));
    }
    private void Apply(RecordingPreferences current)
    {
        actionIndex = (int)current.Action; saveDirectory = current.SaveDirectory ?? "";
        retentionIndex = Array.IndexOf(RetentionHours, current.RetentionHours);
        quotaGiB = checked((int)(current.QuotaBytes / TemporaryStorageOptions.BytesPerGiB));
        startupEnabled = current.StartupEnabled; closeToTray = current.CloseToTray; startInTray = current.StartInTray; keepReady = current.KeepReady;
        foreach (var property in new[] { nameof(ActionIndex), nameof(SaveDirectory), nameof(RetentionIndex),
            nameof(QuotaGiB), nameof(StartupEnabled), nameof(CloseToTray), nameof(StartInTray), nameof(KeepReady), nameof(CanEdit) }) Changed(property);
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
    public Task FlushAsync() => Task.WhenAll(pending, overlayPending, Translation?.FlushAsync() ?? Task.CompletedTask,
        LiveOverlay?.FlushAsync() ?? Task.CompletedTask);
    internal void FlushOverlayWrites() => overlayPending.GetAwaiter().GetResult();
}
