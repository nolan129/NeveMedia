using System.Windows.Input;
using NeveMedia.Desktop.Services;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IRecordingController recording;
    private readonly IUserInteraction interaction;
    private readonly IRecordingOverlays overlays;
    private readonly MainIntegration? integration;
    private readonly RecordingCompletionGate completions = new();
    private CancellationTokenSource? preparation;
    private string notice, platformNotice = "";
    private bool preparing, completing;
    private readonly CaptureRecordingLimit captureLimit = new();
    public bool IsCaptureRecording { get; private set; }
    public CaptureRecordOptions CaptureOptions { get; private set; } = new();
    public string CaptureDuration => CaptureRecordingLayout.Time(recording.Snapshot.DurationMicroseconds);
    public MainViewModel(IRecordingController recording, ISharingController sharing, ICaptureSourceProvider sources,
        IUserInteraction interaction, IRecordingOverlays overlays, MainIntegration? integration = null)
    {
        this.recording = recording; this.interaction = interaction; this.overlays = overlays;
        this.integration = integration;
        notice = UiText.Get(IsSimulated ? "FakeNotice" : "ReadyToRecord");
        Settings = new(this, integration?.Preferences, integration?.ChooseFolder, integration?.CleanupNow);
        Record = new(this, sources); Result = new(this, sharing, interaction, integration?.AcquirePreviewLease);
        Services.MediaTools.MediaEditorGateway.For(this).RegisterSharing(sharing, integration?.AcquirePreviewLease);
        Recent = new(this, integration?.Store, sharing, interaction, integration?.CleanupNow);
        Editor = new(this); Subtitles = new(this);
        OpenWindowCommand = new RelayCommand(p => OpenWindow(p as string ?? "player"));
        InitializeShellCommands();
        StartCommand = new(Start, ReportError, () => !IsBusy && Record.SelectedSource is not null);
        StopCommand = new(Stop, ReportError, () => IsRecordingActive);
        ChooseRegionCommand = new(ChooseRegion, ReportError, () => !IsBusy && Record.SelectedSource is not null && Record.IsRegionTab);
        PauseCommand = new(PauseOrResume, ReportError, () => IsRecordingActive);
        CancelCommand = new(Cancel, ReportError, () => IsBusy && State != RecordingState.Finalizing);
        ToggleRecordingCommand = new(async () => { if (IsRecordingActive) await Stop(); else if (!IsBusy) await Start(); }, ReportError, () => State != RecordingState.Finalizing);
        ShowMainCommand = new RelayCommand(_ => interaction.ShowMain());
        recording.Changed += RecordingChanged;
        RecordedSubtitles.Finished += SubtitleFinished;
    }
    public RecordViewModel Record { get; }
    public ResultViewModel Result { get; }
    public Capture.RecordingEditViewModel RecordingEdit { get; private set; } = null!;
    public SettingsViewModel Settings { get; }
    public RecordedSubtitleJobs RecordedSubtitles => SubtitleGateway.For(this).RecordedJobs;
    public System.Collections.ObjectModel.ObservableCollection<RecordedSubtitleNotice> SubtitleNotices { get; } = [];
    public bool IsSimulated => recording is FakeRecordingController;
    public bool AudioMeterAvailable => recording.AudioMeterAvailable;
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public string PlatformNotice { get => platformNotice; private set => Set(ref platformNotice, value); }
    public bool HasPlatformNotice => PlatformNotice.Length > 0;
    public RecordingState State => recording.Snapshot.State;
    public bool IsRecordingActive => State is RecordingState.Recording or RecordingState.Paused;
    public bool IsBusy => preparing || completing || Result.IsWorking || Settings.IsWorking || IsRecordingActive || State == RecordingState.Finalizing;
    public bool IsPreparing => preparing;
    private bool starting;
    // True from the end of the countdown until the worker reports Recording: the floating bar is already visible.
    public bool IsStarting => starting;
    public void CancelPreparation() => preparation?.Cancel();
    public bool CanConfigure => !IsBusy;
    public string Duration => RecordingMath.FormatDuration(recording.Snapshot.DurationMicroseconds);
    public double SystemAudioLevel => recording.Snapshot.SystemAudioLevel;
    public double MicrophoneLevel => recording.Snapshot.MicrophoneLevel;
    public string SystemAudioMeterLabel => Services.Recording.RecordingAudioLevels.Label(
        ActiveRequest?.ApplicationAudio == true ? "Ứng dụng" : "Loa",
        (recording as Services.Recording.IRecordingAudioTelemetry)?.AudioMeter?.SystemPeak);
    public string MicrophoneMeterLabel => Services.Recording.RecordingAudioLevels.Label("Micro",
        (recording as Services.Recording.IRecordingAudioTelemetry)?.AudioMeter?.MicrophonePeak);
    public string PauseIcon => State == RecordingState.Paused ? "Play24" : "Pause24";
    public string PauseLabel => UiText.Get(State == RecordingState.Paused ? "Resume" : "Pause");
    public string ActivityLabel => UiText.Get(starting ? "Starting" : preparing ? "Preparing" : State switch
    { RecordingState.Recording => "Recording", RecordingState.Paused => "Paused", RecordingState.Finalizing => "Finalizing", _ => "ReadyToRecord" });
    public ICommand OpenWindowCommand { get; }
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
    /// <summary>Raised for every platform notice, even a repeated one, so a hidden (tray) window can still tell the user.</summary>
    public event Action<string>? PlatformNoticeRaised;
    public void AddPlatformNotice(string message)
    {
        PlatformNoticeRaised?.Invoke(message);
        if (PlatformNotice.Contains(message, StringComparison.Ordinal)) return;
        PlatformNotice = PlatformNotice.Length == 0 ? message : PlatformNotice + " · " + message;
        Changed(nameof(HasPlatformNotice));
    }
    private void SubtitleFinished(RecordedSubtitleJob job)
    {
        if (job.State == RecordedSubtitleState.Cancelled) return;
        string reason = job.Status.Length > 160 ? job.Status[..160] + "…" : job.Status;
        string message = job.State == RecordedSubtitleState.Completed
            ? $"Đã tạo xong phụ đề cho bản quay ({job.Result!.CueCount} câu)"
            : "Tạo phụ đề cho bản quay thất bại: " + reason;
        ReportMessage(message);
        if (SubtitleNotices.Count == 20) SubtitleNotices.RemoveAt(0);
        SubtitleNotices.Add(new(message, new RelayCommand(_ =>
        {
            Result.Load(job.Artifact); interaction.ShowMain(); OpenWindow("result");
        })));
    }
    private void RecordingChanged(object? sender, RecordingSnapshot value)
    {
        NotifyRecording();
        if (IsCaptureRecording && captureLimit.ShouldStop(value)) StopCommand.Execute(null);
    }
    private void NotifyRecording()
    {
        foreach (string name in new[] { nameof(State), nameof(IsRecordingActive), nameof(IsBusy), nameof(CanConfigure), nameof(Duration),
            nameof(PauseIcon), nameof(PauseLabel), nameof(SystemAudioLevel), nameof(MicrophoneLevel), nameof(SystemAudioMeterLabel), nameof(MicrophoneMeterLabel), nameof(ActivityLabel), nameof(AudioMeterAvailable), nameof(CaptureDuration) }) Changed(name);
        CommandManager.InvalidateRequerySuggested();
    }
    private async Task Start()
    {
        if (IsBusy) return;
        var source = Record.SelectedSource;
        if (source is null || !Record.SourceStillAvailable()) { Report("SourceMissing"); return; }
        IsCaptureRecording = false; CaptureOptions = new();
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
                    var edit = await EditRegion(source, null, token);
                    if (edit is null) { Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice"); return; }
                    source = Record.SourceFor(edit.Region, source); region = edit.Region;
                    if (!edit.StartRequested) return;   // 'Xong' only keeps the region; recording starts on 'Bắt đầu quay'
                }
                source = source with { Kind = CaptureKind.Region };
            }
            await StartPrepared(Record.CreateRequest(source, region), Record.SourceStillAvailable, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice"); }
        finally { preparing = false; if (starting) { starting = false; Changed(nameof(IsStarting)); } preparation.Dispose(); preparation = null; NotifyRecording(); }
    }
    public async Task StartRegionRecording(CaptureSource monitor, PixelRect region, CaptureRecordOptions options)
    {
        if (IsBusy) return;
        options.Validate();
        if (region.Width < 2 || region.Height < 2 || region.X < monitor.Bounds.X || region.Y < monitor.Bounds.Y ||
            region.Right > monitor.Bounds.Right || region.Bottom > monitor.Bounds.Bottom)
            throw new ArgumentException("Vùng quay nằm ngoài màn hình.");
        if (!Record.MonitorStillAvailable(monitor)) { Report("SourceMissing"); return; }
        IsCaptureRecording = true; CaptureOptions = options; captureLimit.Reset();
        preparation = new(); preparing = true; NotifyRecording();
        var token = preparation.Token;
        try
        {
            var request = Record.CreateRequest(monitor with { Kind = CaptureKind.Region }, region);
            await StartPrepared(request, () => Record.MonitorStillAvailable(monitor), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Report("RecordingCanceledNotice"); }
        finally
        {
            preparing = false; starting = false; Changed(nameof(IsStarting));
            preparation.Dispose(); preparation = null; NotifyRecording();
        }
    }
    private async Task StartPrepared(RecordingRequest request, Func<bool> sourceAvailable, CancellationToken token)
    {
        ActiveRequest = request;
        bool started = false;
        Task warm = Task.CompletedTask;
        try
        {
            warm = recording.Prepare(request, token);
            if (!await overlays.Countdown(Record.CountdownSeconds, request.Source, token))
            { Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice"); return; }
            try { await warm; } catch when (!token.IsCancellationRequested) { /* Start retries/reports preparation errors. */ }
            token.ThrowIfCancellationRequested();
            if (!sourceAvailable()) { Report("SourceMissing"); return; }
            starting = true; Changed(nameof(IsStarting)); Changed(nameof(ActivityLabel));
            await recording.Start(request, token); started = true;
            Report(IsSimulated ? "RecordingFakeNotice" : "RecordingNotice");
        }
        finally
        {
            if (!started) { preparation?.Cancel(); await recording.CancelPrepare(); }
            // Always observe a preparation cancelled while Countdown was in progress.
            if (!started) { try { await warm; } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) { ReportError(error); } }
        }
    }
    /// <summary>The editor covers every screen; the region decides which screen, or all of them, becomes the source.</summary>
    private async Task<RegionEdit?> EditRegion(CaptureSource source, PixelRect? initial, CancellationToken token)
    {
        var edit = await overlays.EditRegion(Record.FindAllScreens() ?? source, initial, token);
        if (edit is not null) Record.SetRegion(Record.SourceFor(edit.Region, source), edit.Region);
        return edit;
    }
    private async Task ChooseRegion()
    {
        if (IsBusy || Record.SelectedSource is not { } source) return;
        preparation = new(); preparing = true; NotifyRecording();
        var token = preparation.Token; RegionEdit? edit = null;
        try
        {
            edit = await EditRegion(source, Record.RegionFor(source), token);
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
            RecordedSubtitles.Register(artifact, ActiveRequest is { } request && (request.SystemAudio || request.Microphone || request.ApplicationAudio));
            Result.Load(artifact); RecordingEdit = new(this); RecordingEdit.Load(artifact, CaptureOptions); OpenWindow("recording-edit");
            RecordedSubtitles.StartAutomatically(artifact.Id, Record.AutoSubtitlesEnabled);
            Report(artifact.IsSimulated ? "ResultFakeNotice" : "ResultReadyNotice");
            if (!artifact.IsSimulated && integration is not null)
            {
                await Settings.FlushAsync();
                var result = Settings.Action == AfterRecordingAction.ShowResult
                    ? await integration.AfterRecording(artifact, Settings.Action)
                    : await RecordingEdit.RunAutomatic(output => integration.AfterRecording(output, Settings.Action));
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
        if (integration is null) { OpenWindow("player"); return; }
        integration.OpenFile(SingleInstance.ValidateFilePath(path));
    }
    private async Task Cancel()
    {
        if (!interaction.Confirm("ConfirmCancel")) return;
        if (preparing) preparation?.Cancel();
        else await recording.Cancel();
        Report(IsSimulated ? "CanceledNotice" : "RecordingCanceledNotice");
    }
    public void Dispose() { preparation?.Cancel(); Batch.Dispose(); foreach (var editor in RecordingEditorSessions.For(this).ToArray()) editor.Dispose(); _ = RecordedSubtitles.ShutdownAsync(); RecordedSubtitles.Finished -= SubtitleFinished; recording.Changed -= RecordingChanged; Result.Leave(); Playback.Dispose(); }
}

public abstract class PageViewModel(MainViewModel shell) : ObservableObject { public MainViewModel Shell { get; } = shell; }
public sealed class EditorViewModel(MainViewModel shell) : PageViewModel(shell)
{ private int tabIndex; public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); } }
public sealed class SubtitlesViewModel(MainViewModel shell) : PageViewModel(shell)
{ private int tabIndex; public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); } }

public sealed record RecordedSubtitleNotice(string Message, RelayCommand OpenCommand);
