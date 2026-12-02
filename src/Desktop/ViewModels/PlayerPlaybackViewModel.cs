using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Services.MediaTools;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class PlayerPlaybackViewModel : ObservableObject, IDisposable
{
    private IPlayerService? player;
    private readonly Dispatcher dispatcher;
    private PlayerSnapshot snapshot = new();
    private string status = "", filePath = "";
    private bool autoplay = true;
    private MainViewModel? editorShell;
    private long? selectionIn, selectionOut;
    private IReadOnlyList<PlayerTrack> audioTracks = [], subtitleTracks = [];
    public PlayerPlaybackViewModel(IPlayerService? suppliedPlayer = null)
    {
        dispatcher = Dispatcher.CurrentDispatcher;
        OpenCommand = new(async () => { OpenFileDialog dialog = new() { Filter = UiText.Get("PlayerVideoFilter"), CheckFileExists = true }; if (dialog.ShowDialog() == true) await Open(dialog.FileName); }, Fail);
        PlayPauseCommand = new(async () => { if (Snapshot.State == PlayerState.Playing) await Required.Pause(); else await Required.Play(); }, Fail, () => HasMedia);
        StopCommand = new(() => Required.Stop(), Fail, () => HasMedia);
        FullscreenCommand = new(() => Required.SetFullscreen(!Snapshot.Fullscreen), Fail, () => HasMedia);
        LoadSubtitleCommand = new(async () => { OpenFileDialog dialog = new() { Filter = UiText.Get("PlayerSubtitleFilter"), CheckFileExists = true }; if (dialog.ShowDialog() == true) await Required.AddSubtitle(dialog.FileName); }, Fail, () => HasMedia);
        CaptureCommand = new(async () =>
        {
            SaveFileDialog dialog = new() { Filter = "PNG|*.png", FileName = $"Frame-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png", OverwritePrompt = true };
            if (dialog.ShowDialog() == true) await CaptureFrame(dialog.FileName);
        }, Fail, () => HasMedia);
        MarkInCommand = new RelayCommand(_ => { selectionIn = Snapshot.PositionUs; SelectionChanged(); }, _ => HasMedia);
        MarkOutCommand = new RelayCommand(_ => { selectionOut = Snapshot.PositionUs; SelectionChanged(); }, _ => HasMedia);
        EditCommand = new(() => OpenEditor(false), Fail, () => HasMedia && editorShell is not null);
        CutSelectionCommand = new(() => OpenEditor(true), Fail, () => HasSelection && editorShell is not null);
        InitializeMenuCommands();
        if (suppliedPlayer is not null) { player = suppliedPlayer; player.Changed += PlayerChanged; Update(player.Snapshot); }
    }
    public void ConnectEditor(MainViewModel shell) { editorShell = shell; ConnectSubtitles(shell); }
    public long SelectionIn => selectionIn ?? 0;
    public long SelectionOut => selectionOut ?? Snapshot.DurationUs;
    public bool HasSelection => HasMedia && selectionIn.HasValue && selectionOut.HasValue && SelectionIn < SelectionOut && SelectionOut <= Snapshot.DurationUs;
    public System.Windows.GridLength SelectionBefore => new(Math.Clamp(SelectionIn / (double)DurationUs, 0, 1), System.Windows.GridUnitType.Star);
    public System.Windows.GridLength SelectionLength => new(Math.Clamp((SelectionOut - SelectionIn) / (double)DurationUs, 0, 1), System.Windows.GridUnitType.Star);
    public System.Windows.GridLength SelectionAfter => new(Math.Clamp(1 - SelectionOut / (double)DurationUs, 0, 1), System.Windows.GridUnitType.Star);
    public string SelectionText => $"Điểm vào: {EditorTime.Format(SelectionIn)} · Điểm ra: {EditorTime.Format(Math.Max(0, SelectionOut))}";
    public RelayCommand MarkInCommand { get; }
    public RelayCommand MarkOutCommand { get; }
    public AsyncCommand EditCommand { get; }
    public AsyncCommand CutSelectionCommand { get; }
    private void SelectionChanged()
    {
        foreach (var name in new[] { nameof(SelectionIn), nameof(SelectionOut), nameof(HasSelection), nameof(SelectionText), nameof(SelectionBefore), nameof(SelectionLength), nameof(SelectionAfter), nameof(MarkInTooltip), nameof(MarkOutTooltip), nameof(CutTooltip) }) Changed(name);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public void SelectRange(long? start, long? end) { selectionIn = start; selectionOut = end; SelectionChanged(); }
    private async Task OpenEditor(bool selected)
    {
        if (editorShell is null) return;
        var shell = editorShell;
        string path = filePath;
        long duration = Snapshot.DurationUs, start = SelectionIn, end = SelectionOut;
        if (selected) EditorTime.ValidateRange(start, end, duration);
        var source = await MediaEditorGateway.For(shell).ResolvePlaying(path, duration);
        if (path != filePath) return;
        MediaEditorGateway.Open(shell, source, selected ? 1 : 0, selected ? start : null, selected ? end : null);
    }
    private IPlayerService Required => player ?? throw new InvalidOperationException(UiText.Get("PlayerUnavailable"));
    public PlayerSnapshot Snapshot => snapshot;
    public bool HasMedia => player is not null && Snapshot.State is PlayerState.Playing or PlayerState.Paused or PlayerState.Ended;
    public bool HasFile => filePath.Length > 0;
    public string Title => string.IsNullOrEmpty(filePath) ? UiText.Get("PlayerEmpty") : UiText.Format("PlayerNowPlaying", Path.GetFileName(filePath));
    public string Status { get => status; private set => Set(ref status, value); }
    public string Time => $"{FormatTime(Snapshot.PositionUs)} / {FormatTime(Snapshot.DurationUs)}";
    public string PlayLabel => UiText.Get(Snapshot.State == PlayerState.Playing ? "PlayerPause" : "PlayerPlay");
    public string PlayIcon => Snapshot.State == PlayerState.Playing ? "Pause24" : "Play24";
    public string PlayTooltip => UiText.Get(Snapshot.State == PlayerState.Playing ? "TransportPause" : "TransportPlay");
    public string VolumeIcon => Mute || Volume == 0 ? "SpeakerMute24" : Volume < 50 ? "Speaker124" : "Speaker224";
    public string MuteTooltip => UiText.Get(Mute ? "TransportUnmute" : "TransportMute");
    public string SpeedLabel => Speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "x";
    public string FullscreenIcon => Snapshot.Fullscreen ? "FullScreenMinimize24" : "FullScreenMaximize24";
    public string FullscreenTooltip => UiText.Get(Snapshot.Fullscreen ? "TransportExitFullscreen" : "TransportFullscreen");
    public string MarkInTooltip => UiText.Format("TransportMarkIn", EditorTime.Format(SelectionIn));
    public string MarkOutTooltip => UiText.Format("TransportMarkOut", EditorTime.Format(Math.Max(0, SelectionOut)));
    public string CutTooltip => HasSelection
        ? UiText.Format("TransportCutRange", EditorTime.Format(SelectionIn), EditorTime.Format(SelectionOut))
        : UiText.Get("MediaCutSelection");
    public long DurationUs => Math.Max(1, Snapshot.DurationUs);
    public long PositionUs { get => Snapshot.PositionUs; set { if (HasMedia && Math.Abs(value - Snapshot.PositionUs) > 10_000) Run(p => p.Seek(value)); } }
    public double Volume { get => Snapshot.Volume; set => Run(p => p.SetVolume(value)); }
    public bool Mute { get => Snapshot.Mute; set => Run(p => p.SetMute(value)); }
    public IReadOnlyList<double> Speeds { get; } = [.5, .75, 1, 1.25, 1.5, 2];
    public double Speed { get => Snapshot.Speed; set => Run(p => p.SetSpeed(value)); }
    public long SubtitleDelayUs { get => Snapshot.SubtitleDelayUs; set => Run(p => p.SetSubtitleDelay(value)); }
    public double SubtitleFontSize { get => Snapshot.SubtitleFontSize; set => Run(p => p.SetSubtitleFontSize(value)); }
    public IReadOnlyList<PlayerTrack> AudioTracks => audioTracks;
    public IReadOnlyList<PlayerTrack> SubtitleTracks => subtitleTracks;
    public string AudioId { get => Snapshot.AudioId; set { if (value is not null && value != Snapshot.AudioId && HasMedia) Run(p => p.SelectAudio(value)); } }
    public string SubtitleId { get => Snapshot.SubtitleId; set { if (value is not null && value != Snapshot.SubtitleId && HasMedia) Run(p => p.SelectSubtitle(value)); } }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand PlayPauseCommand { get; }
    public AsyncCommand StopCommand { get; }
    public AsyncCommand FullscreenCommand { get; }
    public AsyncCommand LoadSubtitleCommand { get; }
    public AsyncCommand CaptureCommand { get; }
    public async Task Open(string path, bool play = true)
    {
        subtitleMediaGeneration++;
        CancelPlayerSubtitleJob();
        pendingGeneratedSubtitle = null;
        selectionIn = selectionOut = null; SelectionChanged();
        filePath = Path.GetFullPath(path); autoplay = play; Changed(nameof(Title)); Changed(nameof(HasFile)); Status = "";
        if (player is not null) await player.Open(filePath, autoplay);
    }
    public async Task Attach(nint window)
    {
        if (player is not null) return;
        try
        {
            player = new MpvPlayer(window); player.Changed += PlayerChanged;
            Update(player.Snapshot);
            if (filePath.Length > 0) await player.Open(filePath, autoplay);
        }
        catch (Exception error) { Dispose(); Fail(error); }
    }
    public async Task ExitFullscreen() { if (player is not null) await player.SetFullscreen(false); }
    public async Task CaptureFrame(string newPngPath)
    {
        if (editorShell is null) { await Required.CaptureFrame(newPngPath); }
        else
        {
            var gateway = MediaEditorGateway.For(editorShell);
            string path = filePath;
            long position = Snapshot.PositionUs, duration = Snapshot.DurationUs;
            var source = await gateway.ResolvePlaying(path, duration);
            await gateway.Service.SnapshotAsync(source.Artifact.Id, position, newPngPath);
        }
        Status = UiText.Get("PlayerFrameSaved");
    }
    private async void Run(Func<IPlayerService, Task> action)
    {
        try { if (player is not null) await action(player); }
        catch (Exception error) { Fail(error); }
    }
    public void Fail(Exception error) => Status = error is DllNotFoundException or BadImageFormatException ? UiText.Get("PlayerMissingDll") : UiText.Format("PlayerError", error.Message);
    private void PlayerChanged(object? sender, PlayerSnapshot value)
    {
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() => { if (ReferenceEquals(sender, player)) Update(player!.Snapshot); });
    }
    private void Update(PlayerSnapshot value)
    {
        snapshot = value;
        RefreshMenuChoices();
        if (pendingCueSeek is not null) _ = FlushCueSeek();
        if (value.State is PlayerState.Playing or PlayerState.Paused or PlayerState.Ended && pendingGeneratedSubtitle is not null)
            _ = FlushGeneratedSubtitle();
        SelectionChanged();
        var currentTracks = player?.Tracks ?? [];
        var nextAudio = new[] { new PlayerTrack("no", "audio", "", "") }.Concat(currentTracks.Where(t => t.Type == "audio")).ToArray();
        var nextSubs = new[] { new PlayerTrack("no", "sub", "", "") }.Concat(currentTracks.Where(t => t.Type == "sub")).ToArray();
        if (!audioTracks.SequenceEqual(nextAudio)) { audioTracks = nextAudio; Changed(nameof(AudioTracks)); }
        if (!subtitleTracks.SequenceEqual(nextSubs)) { subtitleTracks = nextSubs; Changed(nameof(SubtitleTracks)); }
        if (value.Error is not null) Status = UiText.Format("PlayerError", value.Error);
        foreach (string name in new[] { nameof(Snapshot), nameof(HasMedia), nameof(Time), nameof(PlayLabel), nameof(PlayIcon), nameof(PlayTooltip), nameof(VolumeIcon), nameof(MuteTooltip), nameof(SpeedLabel), nameof(FullscreenIcon), nameof(FullscreenTooltip), nameof(PositionUs), nameof(DurationUs), nameof(Volume), nameof(Mute), nameof(Speed), nameof(AudioId), nameof(SubtitleId), nameof(SubtitleDelayUs), nameof(SubtitleFontSize) }) Changed(name);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public static string FormatTime(long us)
    {
        long seconds = Math.Max(0, us) / 1_000_000;
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }
    public void Dispose()
    {
        DisconnectSubtitles();
        if (player is not null) { player.Changed -= PlayerChanged; player.Dispose(); player = null; }
        Update(new());
    }
}
