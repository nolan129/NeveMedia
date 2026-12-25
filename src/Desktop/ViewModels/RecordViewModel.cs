using System.Windows.Input;
using NeveMedia.Desktop.Services;
using ProcessAudioCapability = NeveMedia.Recorder.Protocol.ProcessAudioCapability;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class RecordViewModel : PageViewModel
{
    private readonly ICaptureSourceProvider sources;
    private bool applyingPreset, systemAudio = true, microphone, cursor = true;
    private int sourceIndex, presetIndex = 1, resolutionIndex = 1, fpsIndex = 1, qualityIndex = 1, countdownIndex = 1;
    private CaptureSource? selectedSource;
    private IReadOnlyList<CaptureSource> availableSources = [];
    private bool sourceInventoryReady;
    private bool clickEffect = true;
    private int audioModeIndex;
    private CaptureAudioApplication? selectedApplication;
    private IReadOnlyList<CaptureAudioApplication> applications = [];
    private static readonly (int Width, int Height)[] Sizes = [(854, 480), (1280, 720), (1920, 1080), (2560, 1440), (3840, 2160)];
    private static readonly int[] Bitrates = [500, 1000, 1600, 3000];
    public RecordViewModel(MainViewModel shell, ICaptureSourceProvider sources) : base(shell)
    {
        this.sources = sources;
        RefreshSourcesCommand = new RelayCommand(_ => RefreshSources(), _ => Shell.CanConfigure);
        ResetAudioModeCommand = new RelayCommand(_ => AudioModeIndex = 0, _ => Shell.CanConfigure);
        RefreshSources(true);
    }
    public string[] Presets { get; } = [UiText.Get("PresetTiny"), UiText.Get("PresetQuick"), UiText.Get("PresetText"), UiText.Get("PresetMotion"), UiText.Get("PresetCustom")];
    public string[] Resolutions { get; } = ["854 × 480", "1280 × 720", "1920 × 1080", "2560 × 1440", "3840 × 2160"];
    public string[] FrameRates { get; } = ["15", "30"];
    public string[] Qualities { get; } = [UiText.Get("QualityTiny"), UiText.Get("QualityQuick"), UiText.Get("QualityText"), UiText.Get("QualityMotion")];
    public string[] Countdowns { get; } = [UiText.Get("NoCountdown"), UiText.Get("ThreeSeconds"), UiText.Get("FiveSeconds")];
    public string[] AudioDevices { get; private set; } = [UiText.Get("DefaultDevice")];
    private IReadOnlyList<CaptureAudioDevice> audioDevices = [];
    public int OutputDeviceIndex { get; set; }
    private int microphoneDeviceIndex;
    public int MicrophoneDeviceIndex { get => microphoneDeviceIndex; set => Set(ref microphoneDeviceIndex, value); }
    /// <summary>The screens, then all of them as one source when there are several.</summary>
    private IReadOnlyList<CaptureSource> Screens()
    {
        var screens = sources.GetScreens();
        return AllScreensSource.From(screens) is { } all ? [.. screens, all] : screens;
    }
    public CaptureSource? FindAllScreens() => AllScreensSource.From(sources.GetScreens());
    /// <summary>The source that records a region: the chosen one if it holds it, else the screen that does, else all screens.</summary>
    public CaptureSource SourceFor(PixelRect region, CaptureSource chosen)
    {
        bool holds(CaptureSource s) => Services.Capture.CaptureGeometry.Intersect(s.Bounds, region) == region;
        return holds(chosen) ? chosen : Screens().FirstOrDefault(holds) ?? chosen;
    }
    public CaptureSource? FindMonitor(string device, PixelRect bounds) => sources.GetScreens().FirstOrDefault(s =>
        s.Bounds == bounds && string.Equals(s.NativeTarget, device, StringComparison.OrdinalIgnoreCase));
    public bool MonitorStillAvailable(CaptureSource monitor) => Screens().Any(s => s.Id == monitor.Id &&
        s.NativeTarget == monitor.NativeTarget && s.Bounds == monitor.Bounds);
    public ICommand ResetAudioModeCommand { get; }
    public string[] AudioModes { get; } = ["Theo công tắc hệ thống / microphone", "Ứng dụng", "Ứng dụng + microphone"];
    public IReadOnlyList<CaptureAudioApplication> Applications => applications;
    public CaptureAudioApplication? SelectedApplication { get => selectedApplication; set => Set(ref selectedApplication, value); }
    public bool CanSelectApplicationAudio => ApplicationAudioUnavailableReason is null;
    public string? ApplicationAudioUnavailableReason => ProcessAudioCapability.UnavailableReason(ProcessAudioCapability.CurrentWindowsBuild, Applications.Count > 0);
    public string ApplicationAudioHint => ApplicationAudioUnavailableReason ?? "Thu theo cây tiến trình; trình duyệt có thể gồm mọi tab, không chọn riêng một tab.";
    public int AudioModeIndex
    {
        get => audioModeIndex;
        set
        {
            if (value is < 0 or > 2 || value > 0 && !CanSelectApplicationAudio || !Set(ref audioModeIndex, value)) return;
            Changed(nameof(IsApplicationAudio)); Changed(nameof(UseAudioSwitches)); Changed(nameof(CanSelectSystemDevice));
            Changed(nameof(CanSelectMicrophoneDevice)); Changed(nameof(SystemAudio)); Changed(nameof(Microphone)); Changed(nameof(Estimate));
            Changed(nameof(LoopbackAudioLabel));
            NotifySubtitleAudio();
        }
    }
    public bool IsApplicationAudio => AudioModeIndex > 0;
    private bool autoSubtitlesEnabled;
    private Func<bool, Task>? saveSubtitles;
    private Task subtitleSettingsWrite = Task.CompletedTask;
    public bool AutoSubtitlesEnabled
    {
        get => autoSubtitlesEnabled;
        set
        {
            if (!Shell.CanConfigure || !Set(ref autoSubtitlesEnabled, value)) return;
            if (saveSubtitles is { } save) subtitleSettingsWrite = PersistSubtitlesAsync(subtitleSettingsWrite, save, value);
        }
    }
    private async Task PersistSubtitlesAsync(Task previous, Func<bool, Task> save, bool value)
    {
        try { await previous; await save(value); }
        catch (Exception e) { Shell.ReportError(e); }
    }
    public Task FlushSubtitleSettingsAsync() => subtitleSettingsWrite;
    public void ConfigureAutoSubtitles(bool enabled, Func<bool, Task> save)
    { autoSubtitlesEnabled = enabled; saveSubtitles = save; Changed(nameof(AutoSubtitlesEnabled)); }
    public bool CanAutoSubtitles => SystemAudio || Microphone;
    public string AutoSubtitlesHint => !CanAutoSubtitles ? "Bật âm thanh hệ thống hoặc microphone để tự tạo phụ đề sau khi quay." :
        "Chạy sau khi quay xong, không ảnh hưởng bản quay.";
    private void NotifySubtitleAudio() { Changed(nameof(CanAutoSubtitles)); Changed(nameof(AutoSubtitlesHint)); }
    public bool UseAudioSwitches => !IsApplicationAudio;
    public string LoopbackAudioLabel => IsApplicationAudio ? "Âm thanh ứng dụng đã chọn" : UiText.Get("SystemAudio");
    public bool CanSelectSystemDevice => !IsApplicationAudio && SystemAudio;
    public bool CanSelectMicrophoneDevice => IsApplicationAudio ? AudioModeIndex == 2 : Microphone;
    public IReadOnlyList<CaptureSource> AvailableSources { get => availableSources; private set => Set(ref availableSources, value); }
    public CaptureSource? SelectedSource { get => selectedSource; set { if (Set(ref selectedSource, value)) { Changed(nameof(SourceDescription)); Changed(nameof(RegionSummary)); Changed(nameof(Estimate)); CommandManager.InvalidateRequerySuggested(); } } }
    public bool IsRegionTab => SourceIndex == 2;
    public PixelRect? RegionFor(CaptureSource? source) => source is not null ? Shell.Settings.RegionFor(source) : null;
    public void SetRegion(CaptureSource source, PixelRect region)
    {
        Shell.Settings.RememberRegion(source, region);
        if (SelectedSource?.Id != source.Id && AvailableSources.FirstOrDefault(s => s.Id == source.Id) is { } listed) SelectedSource = listed;
        NotifyRegionChanged();
    }
    internal void NotifyRegionChanged() { Changed(nameof(RegionSummary)); Changed(nameof(Estimate)); }
    internal void RestoreRememberedRegions()
    {
        if (sourceInventoryReady) Shell.Settings.KeepRegionsFor(Screens());
        NotifyRegionChanged();
    }
    public string RegionSummary => RegionFor(SelectedSource) is { } r
        ? UiText.Format("RegionSummaryFormat", r.Width, r.Height, r.X, r.Y) : UiText.Get("RegionNotChosen");
    public string SourceDescription => SelectedSource?.Label ?? UiText.Get("SourceMissing");
    public int SourceIndex { get => sourceIndex; set { if (value is < 0 or > 2 || !Shell.CanConfigure) return; if (Set(ref sourceIndex, value)) { Changed(nameof(IsRegionTab)); Changed(nameof(RegionSummary)); RefreshSources(true); } } }
    public ICommand RefreshSourcesCommand { get; }
    /// <summary>Ends when the last refresh of the sources has been shown; never fails.</summary>
    public Task SourcesLoaded { get; private set; } = Task.CompletedTask;
    public void RefreshSources(bool selectFirst = false)
    {
        if (sources is WorkerCaptureSourceProvider worker) { SourcesLoaded = RefreshWorkerSources(worker, selectFirst); return; }
        ApplySources(selectFirst);
    }
    private async Task RefreshWorkerSources(WorkerCaptureSourceProvider worker, bool selectFirst)
    {
        try
        {
            await worker.RefreshAsync();
            audioDevices = worker.SystemDevices.Concat(worker.MicrophoneDevices).DistinctBy(d => d.Id).ToArray();
            AudioDevices = new[] { UiText.Get("DefaultDevice") }.Concat(audioDevices.Select(d => d.Label)).ToArray();
            OutputDeviceIndex = 0;
            RestoreMicrophoneDevice();
            Changed(nameof(AudioDevices)); Changed(nameof(OutputDeviceIndex)); Changed(nameof(MicrophoneDeviceIndex));
            Changed(nameof(MicrophoneChoices));
            int? selectedPid = SelectedApplication?.ProcessId;
            applications = worker.Applications;
            SelectedApplication = selectedPid is null ? applications.FirstOrDefault() : applications.FirstOrDefault(a => a.ProcessId == selectedPid);
            Changed(nameof(Applications)); Changed(nameof(CanSelectApplicationAudio));
            Changed(nameof(ApplicationAudioUnavailableReason)); Changed(nameof(ApplicationAudioHint));
            ApplySources(selectFirst);
        }
        catch (Exception error) { Shell.ReportError(error); }
    }
    private void ApplySources(bool selectFirst)
    {
        ApplyCameraDevices();
        sourceInventoryReady = true;
        string? id = SelectedSource?.Id;
        AvailableSources = SourceIndex == 1 ? sources.GetWindows() : Screens();
        if (SourceIndex != 1) Shell.Settings.KeepRegionsFor(AvailableSources);
        SelectedSource = selectFirst ? AvailableSources.FirstOrDefault() : AvailableSources.FirstOrDefault(s => s.Id == id);
    }
    public bool SourceStillAvailable() => SelectedSource is { } current && (SourceIndex == 1 ? sources.GetWindows() : Screens())
        .Any(s => s.Id == current.Id && s.Bounds == current.Bounds);
    public int PresetIndex
    {
        get => presetIndex;
        set
        {
            if (value is < 0 or > 4 || !Set(ref presetIndex, value) || value == 4) return;
            applyingPreset = true;
            (ResolutionIndex, FpsIndex, QualityIndex) = value switch { 0 => (0, 0, 0), 2 => (2, 0, 2), 3 => (2, 1, 3), _ => (1, 1, 1) };
            applyingPreset = false; Changed(nameof(Estimate));
        }
    }
    private void Customize() { if (!applyingPreset) PresetIndex = 4; Changed(nameof(Estimate)); }
    public int ResolutionIndex { get => resolutionIndex; set { if (value >= 0 && value < Sizes.Length && Set(ref resolutionIndex, value)) Customize(); } }
    public int FpsIndex { get => fpsIndex; set { if ((value is 0 or 1) && Set(ref fpsIndex, value)) Customize(); } }
    public int QualityIndex { get => qualityIndex; set { if (value >= 0 && value < Bitrates.Length && Set(ref qualityIndex, value)) Customize(); } }
    public int CountdownIndex { get => countdownIndex; set { if (value is >= 0 and <= 2) Set(ref countdownIndex, value); } }
    public int CountdownSeconds => CountdownIndex switch { 1 => 3, 2 => 5, _ => 0 };
    public bool SystemAudio { get => IsApplicationAudio || systemAudio; set { if (Set(ref systemAudio, value)) { Changed(nameof(Estimate)); Changed(nameof(CanSelectSystemDevice)); NotifySubtitleAudio(); } } }
    public bool Microphone { get => IsApplicationAudio ? AudioModeIndex == 2 : microphone; set { if (Set(ref microphone, value)) { Changed(nameof(Estimate)); Changed(nameof(CanSelectMicrophoneDevice)); NotifySubtitleAudio(); } } }
    public bool Cursor { get => cursor; set { if (Set(ref cursor, value)) Changed(nameof(CanUseClickEffect)); } }
    public bool ClickEffect { get => clickEffect; set => Set(ref clickEffect, value); }
    public bool CanUseClickEffect => Cursor;
    public int VideoKbps => Bitrates[qualityIndex];
    public int AudioKbps => qualityIndex == 3 ? 96 : 64;
    private (int Width, int Height, int Kbps) VideoSize(CaptureSource? source, PixelRect? region)
    {
        var (width, height) = Sizes[resolutionIndex];
        return source is not { IsAllScreens: true } ? (width, height, VideoKbps) : Services.Capture.DesktopArea.VideoSize(
            sources.GetScreens().Select(s => s.Bounds).ToArray(), region ?? source.Bounds, width, height, VideoKbps);
    }
    public long EstimatedBytesPerMinute => RecordingMath.EstimateBytes(VideoSize(SelectedSource, IsRegionTab ? RegionFor(SelectedSource) : null).Kbps, IsApplicationAudio || SystemAudio || Microphone ? AudioKbps : 0, 60_000_000);
    public string Estimate => UiText.Format("EstimateFormat", EstimatedBytesPerMinute / 1_000_000m);
    public RecordingRequest CreateRequest(CaptureSource source, PixelRect? region)
    {
        if (IsApplicationAudio && (!CanSelectApplicationAudio || SelectedApplication is null || !Applications.Contains(SelectedApplication)))
            throw new InvalidOperationException(ApplicationAudioUnavailableReason ?? "Ứng dụng đã chọn không còn khả dụng. Hãy làm mới và chọn lại ứng dụng.");
        bool mic = IsApplicationAudio ? AudioModeIndex == 2 : Microphone;
        var size = VideoSize(source, region);
        return new(Guid.NewGuid().ToString(), source, region,
            size.Width, size.Height, fpsIndex == 0 ? 15 : 30, size.Kbps, AudioKbps,
            // Preserve loopback bandwidth reservation; ApplicationAudio selects the actual source in RecorderBackend.
            SystemAudio, mic, Cursor, IsApplicationAudio ? "default" : DeviceKey(OutputDeviceIndex, true),
            mic ? DeviceKey(MicrophoneDeviceIndex, false) : "default", ClickEffect, IsApplicationAudio,
            IsApplicationAudio ? SelectedApplication!.ProcessId : null, camera with { Enabled = CameraEnabled });
    }
    private string DeviceKey(int index, bool output)
    {
        if (index == 0) return "default";
        if (index < 0 || index > audioDevices.Count) throw new InvalidOperationException("Thiết bị âm thanh không còn khả dụng.");
        var device = audioDevices[index - 1];
        if (sources is WorkerCaptureSourceProvider worker && !(output ? worker.SystemDevices : worker.MicrophoneDevices).Any(d => d.Id == device.Id))
            throw new InvalidOperationException(output ? "Hãy chọn thiết bị đầu ra hệ thống." : "Hãy chọn microphone đầu vào.");
        return device.Id;
    }
}
