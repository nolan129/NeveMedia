using System.Windows.Input;
using NeveMedia.Desktop.Mock;
using NeveMedia.Desktop.Services;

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
    private readonly Dictionary<string, PageViewModel> pages;
    private CancellationTokenSource? preparation;
    private PageViewModel currentPage;
    private string notice = UiText.Get("FakeNotice"), platformNotice = "";
    private bool preparing;
    public MainViewModel(IRecordingController recording, ISharingController sharing, ICaptureSourceProvider sources,
        IUserInteraction interaction, IRecordingOverlays overlays)
    {
        this.recording = recording; this.interaction = interaction; this.overlays = overlays;
        Navigation = [new("home", "Home"), new("record", "Record"), new("player", "Player"),
            new("subtitles", "Subtitles"), new("recent", "Recent"), new("settings", "Settings")];
        Record = new(this, sources); Result = new(this, sharing, interaction);
        pages = new() { ["home"] = new HomeViewModel(this), ["record"] = Record, ["result"] = Result,
            ["player"] = new PlayerViewModel(this), ["subtitles"] = new SubtitlesViewModel(this),
            ["editor"] = new EditorViewModel(this), ["recent"] = new RecentViewModel(this), ["settings"] = new SettingsViewModel(this) };
        currentPage = pages["home"]; Navigation[0].IsSelected = true;
        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? "home"));
        DemoCommand = new RelayCommand(_ => Report("StaticActionNotice"));
        StartCommand = new(Start, ReportError, () => !IsBusy && Record.SelectedSource is not null);
        StopCommand = new(Stop, ReportError, () => IsRecordingActive);
        PauseCommand = new(PauseOrResume, ReportError, () => IsRecordingActive);
        CancelCommand = new(Cancel, ReportError, () => IsBusy && State != RecordingState.Finalizing);
        ToggleRecordingCommand = new(async () => { if (IsRecordingActive) await Stop(); else if (!IsBusy) await Start(); }, ReportError, () => State != RecordingState.Finalizing);
        ShowMainCommand = new RelayCommand(_ => interaction.ShowMain());
        recording.Changed += RecordingChanged;
    }
    public RecordViewModel Record { get; }
    public ResultViewModel Result { get; }
    public IReadOnlyList<NavigationItem> Navigation { get; }
    public PageViewModel CurrentPage { get => currentPage; private set => Set(ref currentPage, value); }
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public string PlatformNotice { get => platformNotice; private set => Set(ref platformNotice, value); }
    public bool HasPlatformNotice => PlatformNotice.Length > 0;
    public RecordingState State => recording.Snapshot.State;
    public bool IsRecordingActive => State is RecordingState.Recording or RecordingState.Paused;
    public bool IsBusy => preparing || IsRecordingActive || State == RecordingState.Finalizing;
    public bool IsPreparing => preparing;
    public void CancelPreparation() => preparation?.Cancel();
    public bool CanConfigure => !IsBusy;
    public string Duration => RecordingMath.FormatDuration(recording.Snapshot.DurationMicroseconds);
    public double SystemAudioLevel => recording.Snapshot.SystemAudioLevel;
    public double MicrophoneLevel => recording.Snapshot.MicrophoneLevel;
    public string PauseIcon => State == RecordingState.Paused ? "Play24" : "Pause24";
    public string PauseLabel => UiText.Get(State == RecordingState.Paused ? "Resume" : "Pause");
    public string ActivityLabel => UiText.Get(preparing ? "Preparing" : State switch
    { RecordingState.Recording => "Recording", RecordingState.Paused => "Paused", RecordingState.Finalizing => "Finalizing", _ => "ReadyToRecord" });
    public ICommand NavigateCommand { get; }
    public ICommand DemoCommand { get; }
    public AsyncCommand StartCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand PauseCommand { get; }
    public AsyncCommand CancelCommand { get; }
    public AsyncCommand ToggleRecordingCommand { get; }
    public ICommand ShowMainCommand { get; }
    public void Report(string key) => Notice = UiText.Get(key);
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
            nameof(PauseIcon), nameof(PauseLabel), nameof(SystemAudioLevel), nameof(MicrophoneLevel), nameof(ActivityLabel) }) Changed(name);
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
                region = await overlays.SelectRegion(source, token);
                if (region is null) { Report("CanceledNotice"); return; }
                source = source with { Kind = CaptureKind.Region };
            }
            if (!await overlays.Countdown(Record.CountdownSeconds, source, token)) { Report("CanceledNotice"); return; }
            token.ThrowIfCancellationRequested();
            if (!Record.SourceStillAvailable()) { Report("SourceMissing"); return; }
            await recording.Start(Record.CreateRequest(source, region), token);
            Report("RecordingFakeNotice");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Report("CanceledNotice"); }
        finally { preparing = false; preparation.Dispose(); preparation = null; NotifyRecording(); }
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
        if (artifact is not null) { Result.Load(artifact); Navigate("result"); Report("ResultFakeNotice"); interaction.ShowMain(); }
    }
    private async Task Cancel()
    {
        if (!interaction.Confirm("ConfirmCancel")) return;
        if (preparing) preparation?.Cancel();
        else await recording.Cancel();
        Report("CanceledNotice");
    }
    public void Navigate(string key)
    {
        if (key is "editor:trim" or "editor:compress")
        { ((EditorViewModel)pages["editor"]).TabIndex = key == "editor:trim" ? 1 : 0; key = "editor"; }
        if (key == "result" && Result.Artifact is null) key = "record";
        if (!pages.TryGetValue(key, out var page)) return;
        CurrentPage = page;
        string section = key switch { "result" => "record", "editor" => "player", _ => key };
        foreach (var item in Navigation) item.IsSelected = item.Key == section;
    }
    public void Dispose() { preparation?.Cancel(); recording.Changed -= RecordingChanged; }
}

public abstract class PageViewModel(MainViewModel shell) : ObservableObject { public MainViewModel Shell { get; } = shell; }
public sealed class HomeViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class PlayerViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class EditorViewModel(MainViewModel shell) : PageViewModel(shell)
{ private int tabIndex; public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); } }
public sealed class SettingsViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class SubtitlesViewModel(MainViewModel shell) : PageViewModel(shell)
{ private int tabIndex; public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); } }
public sealed class RecentViewModel : PageViewModel
{
    private int filterIndex;
    public RecentViewModel(MainViewModel shell) : base(shell) => OpenCommand = new RelayCommand(_ => Shell.Navigate("player"));
    public int FilterIndex { get => filterIndex; set { if (Set(ref filterIndex, value)) Changed(nameof(Files)); } }
    public IReadOnlyList<RecentFile> Files => filterIndex switch {
        1 => SampleData.Files.Where(f => f.Status == "Đã lưu").ToArray(), 2 => SampleData.Files.Where(f => f.Status == "Bản tạm").ToArray(),
        3 => SampleData.Files.Where(f => f.Status == "Đã mở").ToArray(), _ => SampleData.Files };
    public ICommand OpenCommand { get; }
}
