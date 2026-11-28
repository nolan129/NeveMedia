using System.Windows.Input;
using NeveMedia.Desktop.Services;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class NavigationItem(string key, string labelKey) : ObservableObject
{
    public string Key { get; } = key;
    public string Label => UiText.Get(labelKey);
    private bool selected;
    public bool IsSelected { get => selected; set => Set(ref selected, value); }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly IRecordingController recording;
    private readonly IUserInteraction interaction;
    private readonly IRecordingOverlays overlays;
    private readonly MainIntegration? integration;
    private readonly RecordingCompletionGate completions = new();
    private readonly Dictionary<string, PageViewModel> pages;
    private CancellationTokenSource? preparation;
    private PageViewModel currentPage;
    private string notice, platformNotice = "";
    private bool preparing, completing;
    public MainViewModel(IRecordingController recording, ISharingController sharing, ICaptureSourceProvider sources,
        IUserInteraction interaction, IRecordingOverlays overlays, MainIntegration? integration = null)
    {
        this.recording = recording; this.interaction = interaction; this.overlays = overlays;
        this.integration = integration;
        notice = UiText.Get(IsSimulated ? "FakeNotice" : "ReadyToRecord");
        Navigation = [new("home", "Home"), new("record", "Record"), new("player", "Player"),
            new("subtitles", "Subtitles"), new("recent", "Recent"), new("settings", "Settings")];
        Settings = new(this, integration?.Preferences, integration?.ChooseFolder, integration?.CleanupNow);
        Record = new(this, sources); Result = new(this, sharing, interaction, integration?.AcquirePreviewLease);
        pages = new() { ["home"] = new HomeViewModel(this), ["record"] = Record, ["result"] = Result,
            ["player"] = new PlayerViewModel(this), ["subtitles"] = new SubtitlesViewModel(this),
            ["editor"] = new EditorViewModel(this), ["recent"] = new RecentViewModel(this, integration?.Store, sharing, interaction, integration?.CleanupNow), ["settings"] = Settings };
        currentPage = pages["home"]; Navigation[0].IsSelected = true;
        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? "home"));
        DemoCommand = new RelayCommand(_ => Report("StaticActionNotice"));
        StartCommand = new(Start, ReportError, () => !IsBusy && Record.SelectedSource is not null);
        StopCommand = new(Stop, ReportError, () => IsRecordingActive);
        ChooseRegionCommand = new(ChooseRegion, ReportError, () => !IsBusy && Record.SelectedSource is not null && Record.IsRegionTab);
        PauseCommand = new(PauseOrResume, ReportError, () => IsRecordingActive);
        CancelCommand = new(Cancel, ReportError, () => IsBusy && State != RecordingState.Finalizing);
        ToggleRecordingCommand = new(async () => { if (IsRecordingActive) await Stop(); else if (!IsBusy) await Start(); }, ReportError, () => State != RecordingState.Finalizing);
        ShowMainCommand = new RelayCommand(_ => interaction.ShowMain());
        recording.Changed += RecordingChanged;
    }
    public RecordViewModel Record { get; }
    public ResultViewModel Result { get; }
    public SettingsViewModel Settings { get; }
    public RecordingSubtitleCoordinator? RecordingSubtitles { get; private set; }
    public void ConfigureRecordingSubtitles(RecordingSubtitleCoordinator coordinator)
    {
        RecordingSubtitles = coordinator;
        coordinator.Completed += (id, result) => Result.SetSubtitles(id, result);
    }
    public bool IsSimulated => recording is FakeRecordingController;
    public bool AudioMeterAvailable => recording.AudioMeterAvailable;
    public IReadOnlyList<NavigationItem> Navigation { get; }
    public PageViewModel CurrentPage { get => currentPage; private set => Set(ref currentPage, value); }
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public string PlatformNotice { get => platformNotice; private set => Set(ref platformNotice, value); }
    public bool HasPlatformNotice => PlatformNotice.Length > 0;
    public RecordingState State => recording.Snapshot.State;
    public bool IsRecordingActive => State is RecordingState.Recording or RecordingState.Paused;
    public bool IsBusy => preparing || completing || Result.IsWorking || Settings.IsWorking || IsRecordingActive || State == RecordingState.Finalizing;
    public bool IsPreparing => preparing;
    private bool starting;
    private bool subtitlesForRecording;
    // True from the end of the countdown until the worker reports Recording: the floating bar is already visible.
    public bool IsStarting => starting;
    public void CancelPreparation() => preparation?.Cancel();
    public bool CanConfigure => !IsBusy;
    public string Duration => RecordingMath.FormatDuration(recording.Snapshot.DurationMicroseconds);
    public double SystemAudioLevel => recording.Snapshot.SystemAudioLevel;
    public double MicrophoneLevel => recording.Snapshot.MicrophoneLevel;
    public string PauseIcon => State == RecordingState.Paused ? "Play24" : "Pause24";
    public string PauseLabel => UiText.Get(State == RecordingState.Paused ? "Resume" : "Pause");
    public string ActivityLabel => UiText.Get(starting ? "Starting" : preparing ? "Preparing" : State switch
    { RecordingState.Recording => "Recording", RecordingState.Paused => "Paused", RecordingState.Finalizing => "Finalizing", _ => "ReadyToRecord" });
    public ICommand NavigateCommand { get; }
    public ICommand DemoCommand { get; }
    public AsyncCommand StartCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand ChooseRegionCommand { get; }
    public RecordingRequest? ActiveRequest { get; private set; }
    public AsyncCommand PauseCommand { get; }
    public AsyncCommand CancelCommand { get; }
    public AsyncCommand ToggleRecordingCommand { get; }
    public ICommand ShowMainCommand { get; }
    public void Report(string key) => Notice = UiText.Get(key);
    public void ReportMessage(string message) => Notice = message;
    public void ReportError(Exception error) => Notice = UiText.Format("OperationError", error.Message);
    public void AddPlatformNotice(string message)
    {
        if (PlatformNotice.Contains(message, StringComparison.Ordinal)) return;
        PlatformNotice = PlatformNotice.Length == 0 ? message : PlatformNotice + " · " + message;
        Changed(nameof(HasPlatformNotice));
    }
    private void RecordingChanged(object? sender, RecordingSnapshot value) => NotifyRecording();
    private void NotifyRecording()
    {
        foreach (string name in new[] { nameof(State), nameof(IsRecordingActive), nameof(IsBusy), nameof(CanConfigure), nameof(Duration),
            nameof(PauseIcon), nameof(PauseLabel), nameof(SystemAudioLevel), nameof(MicrophoneLevel), nameof(ActivityLabel), nameof(AudioMeterAvailable) }) Changed(name);
        CommandManager.InvalidateRequerySuggested();
    }
    private async Task Start()
    {
        if (IsBusy) return;
        var source = Record.SelectedSource;
        if (source is null || !Record.SourceStillAvailable()) { Report("SourceMissing"); return; }
        preparation = new(); preparing = true; NotifyRecording();
        var token = preparation.Token;
        try
        {
            PixelRect? region = null;
            if (Record.SourceIndex == 2)
            {
                region = Record.RegionFor(source);
                if (region is null)
                {   // nothing chosen yet: open the editor instead of failing
                    var edit = await overlays.EditRegion(source, null, token);
                    if (edit is null) { Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice"); return; }
                    Record.SetRegion(source, edit.Region); region = edit.Region;
                    if (!edit.StartRequested) return;   // 'Xong' only keeps the region; recording starts on 'Bắt đầu quay'
                }
                source = source with { Kind = CaptureKind.Region };
            }
            var request = Record.CreateRequest(source, region); ActiveRequest = request;
            // Warm the worker/storage while the countdown is shown so Start is nearly instant afterwards.
            Task warm = recording.Prepare(request, token);
            bool counted;
            try { counted = await overlays.Countdown(Record.CountdownSeconds, source, token); }
            catch { await recording.CancelPrepare(); throw; }
            if (!counted) { await recording.CancelPrepare(); Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice"); return; }
            try { await warm; } catch { /* Start reports the real error */ }
            token.ThrowIfCancellationRequested();
            if (!Record.SourceStillAvailable()) { await recording.CancelPrepare(); Report("SourceMissing"); return; }
            Navigate("record");
            starting = true; Changed(nameof(IsStarting)); Changed(nameof(ActivityLabel));
            Record.SubtitleWarning = "";
            subtitlesForRecording = false;
            if (Record.RecordingSubtitlesEnabled && Record.CanUseRecordingSubtitles)
            {
                var live = SubtitleGateway.For(this).Live;
                if (RecordingSubtitles is null || live is null)
                    Record.SubtitleWarning = "Không bật được phụ đề: AI chưa sẵn sàng; bản quay vẫn bình thường";
                else
                {
                    subtitlesForRecording = RecordingSubtitles.Arm(live.RecordingRequest(request.SystemAudio));
                    if (!subtitlesForRecording) Record.SubtitleWarning = "Không bật được phụ đề: AI đang bận; bản quay vẫn bình thường";
                }
            }
            try { await recording.Start(request, token); }
            catch { RecordingSubtitles?.Cancel(); throw; }
            Report(IsSimulated ? "RecordingFakeNotice" : "RecordingNotice");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice"); }
        finally { preparing = false; if (starting) { starting = false; Changed(nameof(IsStarting)); } preparation.Dispose(); preparation = null; NotifyRecording(); }
    }
    private async Task ChooseRegion()
    {
        if (IsBusy || Record.SelectedSource is not { } source) return;
        preparation = new(); preparing = true; NotifyRecording();
        var token = preparation.Token; RegionEdit? edit = null;
        try
        {
            edit = await overlays.EditRegion(source, Record.RegionFor(source), token);
            if (edit is not null) Record.SetRegion(source, edit.Region);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { preparing = false; preparation.Dispose(); preparation = null; NotifyRecording(); }
        if (edit is { StartRequested: true }) await Start();
    }
    private async Task PauseOrResume()
    {
        if (State == RecordingState.Paused) await recording.Resume();
        else if (State == RecordingState.Recording) await recording.Pause();
    }
    private async Task Stop()
    {
        if (!IsRecordingActive) return;
        var artifact = await recording.Stop();
        if (artifact is not null) await HandleReady(artifact);
    }
    public Task HandleReady(RecordingArtifact artifact) => completions.Run(artifact, CompleteReady);
    private async Task CompleteReady(RecordingArtifact artifact)
    {
        if (State != RecordingState.Ready) { ReportError(new InvalidOperationException("Chỉ xử lý kết quả sau Ready.")); return; }
        completing = true; NotifyRecording();
        try
        {
            Result.Load(artifact); Navigate("result"); interaction.ShowMain();
            if (subtitlesForRecording && RecordingSubtitles is not null)
            {
                Result.BeginSubtitles();
                RecordingSubtitles.Complete(artifact);
            }
            else if (Record.SubtitleWarning.Length > 0)
                Result.SetSubtitles(artifact.Id, new(false, null, [], 0, Record.SubtitleWarning));
            Report(artifact.IsSimulated ? "ResultFakeNotice" : "ResultReadyNotice");
            if (!artifact.IsSimulated && integration is not null)
            {
                await Settings.FlushAsync();
                var result = await integration.AfterRecording(artifact, Settings.Action);
                if (result.Copied) Report("Copied");
                else if (result.SavedArtifact is not null) Report("Saved");
                Result.RefreshRetention();
            }
        }
        catch (Exception error) { ReportError(error); }
        finally { completing = false; NotifyRecording(); }
    }
    internal void SharingActivityChanged() => NotifyRecording();
    public void OpenMedia(string path)
    {
        if (integration is null) { Navigate("player"); return; }
        integration.OpenFile(SingleInstance.ValidateFilePath(path));
    }
    private async Task Cancel()
    {
        if (!interaction.Confirm("ConfirmCancel")) return;
        if (preparing) preparation?.Cancel();
        else await recording.Cancel();
        Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice");
    }
    public void Navigate(string key)
    {
        if (key is "editor:trim" or "editor:compress")
        { ((EditorViewModel)pages["editor"]).TabIndex = key == "editor:trim" ? 1 : 0; key = "editor"; }
        if (key == "result" && Result.Artifact is null) key = "record";
        if (!pages.TryGetValue(key, out var page)) return;
        if (CurrentPage == Result && page != Result) Result.Leave();
        CurrentPage = page;
        if (page == Result) Result.Enter();
        if (page is RecentViewModel recent) _ = recent.RefreshFiles();
        string section = key switch { "result" => "record", "editor" => "player", _ => key };
        foreach (var item in Navigation) item.IsSelected = item.Key == section;
    }
    public void Dispose() { preparation?.Cancel(); RecordingSubtitles?.Dispose(); recording.Changed -= RecordingChanged; Result.Leave(); }
}

public abstract class PageViewModel(MainViewModel shell) : ObservableObject { public MainViewModel Shell { get; } = shell; }
public sealed class HomeViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class PlayerViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class EditorViewModel(MainViewModel shell) : PageViewModel(shell)
{ private int tabIndex; public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); } }
public sealed class SubtitlesViewModel(MainViewModel shell) : PageViewModel(shell)
{ private int tabIndex; public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); } }

