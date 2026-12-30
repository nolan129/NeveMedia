using System.Collections.ObjectModel;
using System.Windows.Input;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class LiveSubtitleViewModel : ObservableObject
{
    private readonly ILiveSubtitleService service;
    private readonly ILiveAudioDevices devices;
    private readonly Action<Action> dispatch;
    private readonly Func<Task<string?>> availability;
    private readonly TimeProvider time;
    private ITimer? startupTimer;
    private long startupStamp, timerGeneration;
    private bool starting, stopping, viewOpen;
    private long? lastPrepare;
    private CancellationTokenSource preparation = new();
    private Task prepareOperation = Task.CompletedTask;
    private CancellationTokenSource? startup;
    private Task serviceOperation = Task.CompletedTask;
    private Task? shutdown;
    private bool closed, running, refreshing, serviceTransition, failed;
    private Task refreshOperation = Task.CompletedTask;
    private bool refreshed, toggling, announceListening;
    private int transitions;
    private bool Transitioning => transitions > 0 || serviceTransition;
    private int sourceKindIndex, sourceIndex, targetIndex, profileIndex;
    private string status = "Đã dừng", unavailableReason = "Đang kiểm tra runtime AI…";
    private string notice = "";
    private string startupStep = "";
    private string engine = TranslationEngines.GoogleNmt;
    private bool hasKey, keyChecked;
    private IReadOnlyList<LiveAudioDevice> allDevices = [];
    private LiveDeviceChoice? device;
    private bool includeMicrophone, preferencesLoaded, sourceChosen;
    private Task saveSource = Task.CompletedTask;
    public ILiveSourcePreferences? SourcePreferences { private get; set; }
    public LiveSubtitleViewModel(ILiveSubtitleService service, ILiveAudioDevices devices, Action<Action> dispatch,
        Func<Task<string?>> availability, Action openModels, Action openTranslation)
        : this(service, devices, dispatch, availability, openModels, openTranslation, TimeProvider.System) { }
    public LiveSubtitleViewModel(ILiveSubtitleService service, ILiveAudioDevices devices, Action<Action> dispatch,
        Func<Task<string?>> availability, Action openModels, Action openTranslation, TimeProvider timeProvider)
    {
        time = timeProvider;
        this.service = service; this.devices = devices; this.dispatch = dispatch; this.availability = availability;
        SourceKinds = [new("Hệ thống"), new("Micro"), new("Ứng dụng…", devices.SupportsApplicationAudio,
            devices.SupportsApplicationAudio ? "Chỉ nghe ứng dụng đã chọn và các tiến trình con." : "Cần Windows build 20348 trở lên.")];
        StartCommand = new(StartAsync, Fail, () => CanStart);
        StopCommand = new(StopAsync, Fail, () => CanStop);
        RefreshCommand = new(RefreshAsync, Fail, () => CanEdit && !refreshing);
        ModelsCommand = new(_ => openModels()); TranslationCommand = new(_ => openTranslation());
        service.CueChanged += CueReceived; service.StatusChanged += StatusReceived;
        RebuildDevices();
    }
    public ObservableCollection<LiveTranscriptRow> Cues { get; } = [];
    public ObservableCollection<LiveDeviceChoice> Devices { get; } = [];
    public LiveSourceChoice[] SourceKinds { get; }
    public string[] Sources { get; } = ["Tự nhận", "Tiếng Anh", "Tiếng Trung", "Tiếng Việt", "Tiếng Nhật", "Tiếng Hàn"];
    public string[] Targets { get; } = ["Tiếng Việt", "Chỉ chép chữ"];
    public string[] Profiles { get; } = ["Cân bằng · turbo / GPU", "Nhẹ · small / GPU hoặc CPU", "CPU · small int8"];
    public int SourceKindIndex
    {
        get => sourceKindIndex;
        set
        {
            if (!CanEdit || value is < 0 or > 2 || !SourceKinds[value].IsEnabled || !Set(ref sourceKindIndex, value)) return;
            sourceChosen = true; device = null;
            if (!CanIncludeMicrophone) { includeMicrophone = false; Changed(nameof(IncludeMicrophone)); }
            RebuildDevices();
            if (SourcePreferences is { } preferences)
                saveSource = SaveSourceAsync(saveSource, preferences, (LiveAudioSourceKind)value);
        }
    }
    public bool CanIncludeMicrophone => sourceKindIndex != 1;
    public bool IncludeMicrophone { get => includeMicrophone; set { if (CanEdit && CanIncludeMicrophone) Set(ref includeMicrophone, value); } }
    public string DeviceLabel => sourceKindIndex == 2 ? "Ứng dụng cần nghe" : "Thiết bị";
    public string SourceHint => sourceKindIndex == 2 ? "Chỉ thu ứng dụng này và tiến trình con; ứng dụng đóng sẽ dừng live. Không chuyển sang hệ thống." :
        !devices.SupportsApplicationAudio ? "Thu âm ứng dụng cần Windows build 20348 trở lên." : "";
    public int SourceIndex { get => sourceIndex; set { if (CanEdit && value is >= 0 and <= 5) Set(ref sourceIndex, value); } }
    public int TargetIndex { get => targetIndex; set { if (CanEdit && value is 0 or 1 && Set(ref targetIndex, value)) Changed(nameof(PrivacyWarning)); } }
    public int ProfileIndex { get => profileIndex; set { if (CanEdit && value is >= 0 and <= 2) Set(ref profileIndex, value); } }
    public LiveDeviceChoice? SelectedDevice { get => device; set { if (CanEdit && Set(ref device, value)) Notify(); } }
    public bool CanEdit => !closed && !running && !Transitioning;
    public bool CanStart => CanEdit && !refreshing && UnavailableReason.Length == 0;
    public bool CanStop => !closed && !stopping && (starting || running && !Transitioning);
    public bool IsRunning => running;
    public bool IsTransitioning => Transitioning;
    public string Status => status;
    public string ServiceNotice => (starting ? string.Join(" · ", new[] { startupStep, notice }.Where(s => s.Length != 0)) : notice) +
        (starting && StartupSeconds > 60 ? " · Khởi động lâu bất thường; kiểm tra Cài đặt > Model & Tài nguyên" : "");
    private long StartupSeconds => (long)Math.Max(0, time.GetElapsedTime(startupStamp).TotalSeconds);
    public string StartLabel => UnavailableReason.Length == 0 ? "Bắt đầu · Ctrl+Alt+L" : "Bắt đầu chưa khả dụng";
    public string UnavailableReason => unavailableReason.Length != 0 ? unavailableReason :
        sourceKindIndex == 2 && (device?.Id is null || !Devices.Contains(device)) ? "Hãy làm mới và chọn ứng dụng cần nghe." : "";
    public bool NeedsModels => (unavailableReason + status + ServiceNotice).Contains("model", StringComparison.OrdinalIgnoreCase) ||
        (unavailableReason + status + ServiceNotice).Contains("runtime", StringComparison.OrdinalIgnoreCase) ||
        (unavailableReason + status + ServiceNotice).Contains("Python", StringComparison.OrdinalIgnoreCase);
    public string EngineLabel => engine == TranslationEngines.Nllb ? "NLLB — offline" :
        (engine == TranslationEngines.Gemini ? "Gemini 3.5 Flash-Lite" : "Google NMT") +
        (!keyChecked ? " — đang kiểm tra key" : hasKey ? " — đã có key" : " — chưa có key — dùng NLLB offline (cần model)");
    public string PrivacyWarning => targetIndex == 0 && TranslationEngines.IsCloud(engine)
        ? "Văn bản nhận dạng sẽ gửi tới Google khi có key. Thiếu key: dùng NLLB nếu đã cài, nếu chưa cài thì chỉ chép chữ." : "Xử lý cục bộ trên máy.";
    public AsyncCommand StartCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand RefreshCommand { get; }
    public RelayCommand ModelsCommand { get; }
    public RelayCommand TranslationCommand { get; }
    public event Action<SubtitleCue>? CuePresented;
    public event Action? Stopped;
    /// <summary>What just happened, for someone who is looking at a film and not at this application.</summary>
    public event Action<LiveNotice>? Announced;
    public Task OnOpenedAsync()
    {
        if (viewOpen || closed) return Task.CompletedTask;
        viewOpen = true;
        return PrepareAsync();
    }
    public void OnClosed() => viewOpen = false;
    public Task PrepareAsync()
    {
        if (closed || running || Transitioning || !prepareOperation.IsCompleted ||
            lastPrepare is { } stamp && time.GetElapsedTime(stamp) < TimeSpan.FromSeconds(2)) return Task.CompletedTask;
        lastPrepare = time.GetTimestamp();
        if (preparation.IsCancellationRequested) { preparation.Dispose(); preparation = new(); }
        var token = preparation.Token;
        prepareOperation = Task.Run(async () =>
        {
            try { await service.PrepareAsync(token).ConfigureAwait(false); }
            catch (Exception) { /* Best effort, including older service implementations. */ }
        });
        return prepareOperation;
    }
    private void BeginStartupClock()
    {
        if (starting) return;
        starting = announceListening = true; startupStamp = time.GetTimestamp();
        long generation = ++timerGeneration;
        startupTimer = time.CreateTimer(_ => dispatch(() =>
        {
            if (closed || !starting || generation != timerGeneration) return;
            UpdateStartupText(); Notify();
        }), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        UpdateStartupText();
    }
    private void UpdateStartupText()
    {
        status = $"Đang khởi động… {StartupSeconds} s";
        Announced?.Invoke(new($"Đang bật phụ đề trực tiếp… {StartupSeconds} s", startupStep, 3)); // Renewed every second.
    }
    private void EndStartupClock()
    {
        starting = false; timerGeneration++;
        startupTimer?.Dispose(); startupTimer = null;
    }
    public void UpdateEngine(string id, bool present, bool checkedKey)
    {
        engine = id; hasKey = present; keyChecked = checkedKey;
        Changed(nameof(EngineLabel)); Changed(nameof(PrivacyWarning));
    }
    public Task RefreshAsync()
    {
        if (!refreshOperation.IsCompleted) return refreshOperation;
        return CanEdit ? refreshOperation = RefreshOnceAsync() : Task.CompletedTask;
    }
    private async Task RefreshOnceAsync()
    {
        refreshing = true; Notify();
        try
        {
            var reason = await Task.Run(availability);
            var found = await Task.Run(devices.List);
            if (!preferencesLoaded && SourcePreferences is { } preferences)
            {
                var saved = await Task.Run(preferences.LoadAsync);
                if (!sourceChosen && Enum.IsDefined(saved) && SourceKinds[(int)saved].IsEnabled) sourceKindIndex = (int)saved;
                preferencesLoaded = true; Changed(nameof(SourceKindIndex));
            }
            if (closed) return;
            unavailableReason = reason ?? ""; allDevices = found; refreshed = true; RebuildDevices();
        }
        catch (Exception) { if (!closed) unavailableReason = Unreadable; throw; }
        finally { refreshing = false; if (!closed) Notify(); }
    }
    private const string Unreadable = "Không đọc được runtime hoặc thiết bị âm thanh. Hãy làm mới để thử lại.";
    private void RebuildDevices()
    {
        string? selected = device?.Id;
        Devices.Clear();
        if (sourceKindIndex != 2) Devices.Add(new(null, "Mặc định hệ thống"));
        foreach (var item in allDevices.Where(d => (int)d.Kind == sourceKindIndex))
            Devices.Add(new(item.Id, item.Name + (item.IsDefault ? " · mặc định" : "")));
        device = Devices.FirstOrDefault(d => d.Id == selected) ?? (sourceKindIndex == 2 ? null : Devices.FirstOrDefault());
        Changed(nameof(SelectedDevice)); Changed(nameof(DeviceLabel)); Changed(nameof(SourceHint)); Changed(nameof(CanIncludeMicrophone)); Notify();
    }
    private async Task SaveSourceAsync(Task previous, ILiveSourcePreferences preferences, LiveAudioSourceKind source)
    {
        await previous.ConfigureAwait(false);
        try { await preferences.SaveAsync(source).ConfigureAwait(false); }
        catch (Exception) { dispatch(() => { if (!closed) { notice = "Không lưu được lựa chọn nguồn âm thanh."; Notify(); } }); }
    }
    public async Task StartAsync()
    {
        if (!CanStart) return;
        transitions++; failed = false; notice = startupStep = ""; Cues.Clear(); Stopped?.Invoke(); BeginStartupClock(); Notify();
        startup?.Dispose(); startup = new();
        var token = startup.Token;
        var request = new LiveSubtitleRequest((LiveAudioSourceKind)sourceKindIndex, device?.Id,
            new[] { "auto", "en", "zh", "vi", "ja", "ko" }[sourceIndex], targetIndex == 0 ? "vi" : null,
            engine, new[] { "balanced", "light", "cpu" }[profileIndex], includeMicrophone);
        try
        {
            serviceOperation = Task.Run(() => service.StartAsync(request, token));
            await serviceOperation;
            // Listening is only established by the service, never by a timer/fake progress.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { if (!closed) { running = false; serviceTransition = false; status = "Đã dừng"; Stopped?.Invoke(); } }
        catch (Exception error) { if (!closed) { Fail(error); Announced?.Invoke(new(NotStarted, error.Message, 8)); } }
        finally { EndStartupClock(); transitions--; if (!closed) Notify(); }
    }
    public async Task StopAsync()
    {
        if (!CanStop) return;
        transitions++; stopping = true; EndStartupClock();
        if (!serviceOperation.IsCompleted) startup?.Cancel();
        preparation.Cancel(); status = "Đang dừng"; Notify();
        var pending = serviceOperation;
        try
        {
            serviceOperation = Task.Run(async () =>
            {
                // Startup cancellation must settle before a queued Start can race past Stop.
                try { await pending.ConfigureAwait(false); }
                catch (Exception) { /* Still release the service after a cancelled/failed start. */ }
                await service.StopAsync().ConfigureAwait(false);
                await prepareOperation.ConfigureAwait(false);
            });
            await serviceOperation;
            if (!closed) { running = false; serviceTransition = false; if (!failed) status = "Đã dừng"; Stopped?.Invoke(); Announced?.Invoke(TurnedOff); }
        }
        catch (Exception error) { if (!closed) { serviceTransition = false; status = "Lỗi · " + error.Message; Announced?.Invoke(new("Chưa tắt được phụ đề trực tiếp", error.Message, 8)); } }
        finally { stopping = false; transitions--; if (!closed) Notify(); }
    }
    private const string NotStarted = "Chưa bật được phụ đề trực tiếp";
    private static readonly LiveNotice TurnedOff = new("Đã tắt phụ đề trực tiếp", Seconds: 2);
    /// <summary>
    /// Menu, hotkey and tray. Looks at the runtime again every time, because it may have been installed after the application
    /// started, and always announces the outcome. Never throws.
    /// </summary>
    public async Task ToggleAsync()
    {
        if (closed || toggling || Transitioning) return;
        if (CanStop) { await StopAsync(); return; }
        toggling = true;
        try
        {
            Announced?.Invoke(new("Đang bật phụ đề trực tiếp…", Seconds: 10));
            try
            {
                if (refreshed && refreshOperation.IsCompleted) unavailableReason = await Task.Run(availability) ?? "";
                else await RefreshAsync();
            }
            catch (Exception) { unavailableReason = Unreadable; }
            if (closed) return;
            Notify();
            if (CanStart) await StartAsync();
            else if (UnavailableReason.Length != 0)
                Announced?.Invoke(new(NotStarted, unavailableReason.Length != 0 ? unavailableReason :
                    "Mở menu Phụ đề > Bảng phụ đề trực tiếp… để chọn ứng dụng cần nghe.", 8));
        }
        finally { toggling = false; }
    }
    public async Task StopForCloseAsync()
    {
        if (closed) return;
        bool active = running || starting;
        transitions++; stopping = true; EndStartupClock();
        if (!serviceOperation.IsCompleted) startup?.Cancel();
        preparation.Cancel(); status = "Đang dừng"; Notify();
        var pending = serviceOperation;
        serviceOperation = Task.Run(async () =>
        {
            try { await pending.ConfigureAwait(false); }
            catch (Exception) { /* Failed/cancelled startup still needs StopAsync cleanup. */ }
            await service.StopAsync().ConfigureAwait(false);
            await prepareOperation.ConfigureAwait(false);
        });
        try { await serviceOperation; running = false; serviceTransition = false; if (!failed) status = "Đã dừng"; Stopped?.Invoke(); if (active) Announced?.Invoke(TurnedOff); }
        finally { stopping = false; transitions--; if (!closed) Notify(); }
    }
    private void CueReceived(SubtitleCue cue) => dispatch(() =>
    {
        if (closed || !running && !Transitioning) return;
        int index = -1;
        for (int i = 0; i < Cues.Count; i++) if (Cues[i].Id == cue.Id) { index = i; break; }
        if (index >= 0)
        {
            if (Cues[index].Cue.Revision >= cue.Revision) return;
            Cues[index] = new(cue);
        }
        else
        {
            // Partials stay at the bottom; finals/gaps arriving out of order use media time.
            int insert = 0;
            while (insert < Cues.Count && !Cues[insert].IsPartial && Cues[insert].Cue.StartUs <= cue.StartUs) insert++;
            Cues.Insert(cue.Status == SubtitleCueStatus.Partial ? Cues.Count : insert, new(cue));
            // UI history is bounded and transient; the host owns its independent session budget.
            if (Cues.Count > 2000) Cues.RemoveAt(0);
        }
        CuePresented?.Invoke(cue);
    });
    private void StatusReceived(LiveStatus value) => dispatch(() =>
    {
        if (closed) return;
        bool wasStarting = starting;
        if (value.State == "starting" && !stopping) BeginStartupClock();
        else EndStartupClock();
        if (stopping && value.State == "starting") return;
        serviceTransition = value.State is "starting" or "stopping";
        failed = value.State == "failed";
        if (value.State == "failed" && value.Message == "Ứng dụng đã đóng" && sourceKindIndex == 2)
        { device = null; Changed(nameof(SelectedDevice)); }
        if (!string.IsNullOrWhiteSpace(value.Message))
        {
            if (value.State == "starting" && value.Message.StartsWith("Đang ", StringComparison.Ordinal)) startupStep = value.Message;
            else notice = value.Message;
        }
        running = value.State is "starting" or "listening" or "speech" or "degraded" or "stopping";
        status = (value.State switch
        {
            "starting" => "Đang khởi động", "listening" => "Đang nghe", "speech" => "Có tiếng nói",
            "degraded" => $"Chậm (backlog {value.BacklogSeconds:0.#} s)", "stopping" => "Đang dừng",
            "failed" => "Lỗi", _ => "Đã dừng"
        }) + (string.IsNullOrWhiteSpace(value.Message) ? "" : " · " + value.Message);
        if (starting) UpdateStartupText();
        if (!running) Stopped?.Invoke();
        if (failed) Announced?.Invoke(new(wasStarting ? NotStarted : "Phụ đề trực tiếp đã dừng", value.Message ?? "", 8));
        else if (announceListening && value.State is ("listening" or "speech"))
        {
            announceListening = false;
            Announced?.Invoke(new("Phụ đề trực tiếp đang nghe", notice.Length != 0 ? notice : "Phụ đề sẽ hiện ở đây khi có lời thoại."));
        }
        Notify();
    });
    private void Fail(Exception error)
    {
        EndStartupClock();
        status = "Lỗi · " + error.Message; running = serviceTransition = false; failed = true; Stopped?.Invoke(); Notify();
    }
    private void Notify()
    {
        foreach (string name in new[] { nameof(CanEdit), nameof(CanStart), nameof(CanStop), nameof(IsRunning), nameof(IsTransitioning),
            nameof(Status), nameof(StartLabel), nameof(UnavailableReason), nameof(NeedsModels), nameof(ServiceNotice) }) Changed(name);
        CommandManager.InvalidateRequerySuggested();
    }
    // Called on the UI thread before teardown. Cleanup awaits only the raw background operation,
    // never its UI continuation, so the OnExit fallback cannot deadlock the Dispatcher.
    public Task ShutdownAsync()
    {
        if (shutdown is not null) return shutdown;
        closed = true; EndStartupClock();
        if (!serviceOperation.IsCompleted) startup?.Cancel();
        preparation.Cancel();
        service.CueChanged -= CueReceived; service.StatusChanged -= StatusReceived; Stopped?.Invoke();
        var pending = serviceOperation;
        shutdown = Task.Run(async () =>
        {
            try { await pending.ConfigureAwait(false); }
            catch (Exception) { /* Start errors are already surfaced by the UI; still release the session. */ }
            await service.StopAsync().ConfigureAwait(false);
            await prepareOperation.ConfigureAwait(false);
            await saveSource.ConfigureAwait(false);
            preparation.Dispose();
            startup?.Dispose();
        });
        return shutdown;
    }
}

/// <summary>A short message in the place of the subtitles.</summary>
public sealed record LiveNotice(string Title, string Detail = "", double Seconds = 4);
public sealed record LiveDeviceChoice(string? Id, string Name);
public sealed record LiveSourceChoice(string Name, bool IsEnabled = true, string Hint = "");
