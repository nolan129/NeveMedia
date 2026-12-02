using NeveMedia.Desktop.Services.Player;

namespace NeveMedia.Desktop.ViewModels;

public sealed class PlayerMenuChoice : ObservableObject
{
    private readonly Func<string> label;
    private readonly Func<bool> selected;
    public PlayerMenuChoice(string label, RelayCommand command, Func<bool> selected) : this(() => label, command, selected) { }
    internal PlayerMenuChoice(Func<string> label, RelayCommand command, Func<bool> selected)
    {
        this.label = label; this.selected = selected;
        // Reassert the service selection even when clicking an already selected, paused track/rate.
        Command = new(p => { command.Execute(p); Refresh(); }, p => command.CanExecute(p));
    }
    public string Label => label();
    public RelayCommand Command { get; }
    public bool IsChecked => selected();
    internal void Refresh() => Changed(nameof(IsChecked));
}

public sealed partial class PlayerPlaybackViewModel
{
    public AsyncCommand CloseFileCommand { get; private set; } = null!;
    public AsyncCommand SeekBackwardCommand { get; private set; } = null!;
    public AsyncCommand SeekForwardCommand { get; private set; } = null!;
    public AsyncCommand PreviousFrameCommand { get; private set; } = null!;
    public AsyncCommand NextFrameCommand { get; private set; } = null!;
    public AsyncCommand VolumeUpCommand { get; private set; } = null!;
    public AsyncCommand VolumeDownCommand { get; private set; } = null!;
    public AsyncCommand ToggleMuteCommand { get; private set; } = null!;
    public AsyncCommand EditSubtitlesCommand { get; private set; } = null!;
    public AsyncCommand ToggleLoopCommand { get; private set; } = null!;
    public IReadOnlyList<PlayerMenuChoice> SpeedChoices { get; private set; } = [];
    public IReadOnlyList<PlayerMenuChoice> AspectChoices { get; private set; } = [];
    public IReadOnlyList<PlayerMenuChoice> AudioChoices { get; private set; } = [];
    public IReadOnlyList<PlayerMenuChoice> SubtitleChoices { get; private set; } = [];
    private IReadOnlyList<PlayerTrack> menuAudio = [], menuSubtitles = [];
    private void InitializeMenuCommands()
    {
        CloseFileCommand = new(async () =>
        {
            subtitleMediaGeneration++; CancelPlayerSubtitleJob(); pendingGeneratedSubtitle = null; pendingCueSeek = null;
            if (player is not null) await player.Close();
            filePath = ""; selectionIn = selectionOut = null;
            Changed(nameof(Title)); Changed(nameof(HasFile)); Status = "";
            Update(player?.Snapshot ?? new());
        }, Fail, () => HasFile);
        SeekBackwardCommand = MediaCommand(p => p.Seek(Math.Max(0, Snapshot.PositionUs - 5_000_000)));
        SeekForwardCommand = MediaCommand(p => p.Seek(Math.Min(Snapshot.DurationUs, Snapshot.PositionUs + 5_000_000)));
        PreviousFrameCommand = MediaCommand(p => p.StepFrame(false));
        NextFrameCommand = MediaCommand(p => p.StepFrame(true));
        VolumeUpCommand = MediaCommand(p => p.SetVolume(Math.Min(100, Snapshot.Volume + 5)));
        VolumeDownCommand = MediaCommand(p => p.SetVolume(Math.Max(0, Snapshot.Volume - 5)));
        ToggleMuteCommand = MediaCommand(p => p.SetMute(!Snapshot.Mute));
        ToggleLoopCommand = MediaCommand(p => p.SetLoop(!Snapshot.Loop));
        EditSubtitlesCommand = new(() => subtitleJob!.EditCuesCommand.ExecuteAsync(), Fail,
            () => HasMedia && subtitleJob?.CanEditCues == true && string.Equals(subtitleJob.SourcePath, filePath, StringComparison.OrdinalIgnoreCase));
        SpeedChoices = Speeds.Select(speed => new PlayerMenuChoice(speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "x",
            new(_ => Run(p => p.SetSpeed(speed)), _ => HasMedia), () => Snapshot.Speed == speed)).ToArray();
        AspectChoices = new[] { ("Mặc định", "-1"), ("16:9", "16:9"), ("4:3", "4:3"), ("21:9", "21:9") }
            .Select(r => new PlayerMenuChoice(r.Item1, new(_ => Run(p => p.SetAspectRatio(r.Item2)), _ => HasMedia),
                () => Snapshot.AspectRatio == r.Item2)).ToArray();
    }
    private AsyncCommand MediaCommand(Func<IPlayerService, Task> action) => new(() => action(Required), Fail, () => HasMedia);
    private void RefreshMenuChoices()
    {
        // Update builds the track lists after assigning the snapshot; derive from the same service here.
        var tracks = player?.Tracks ?? [];
        var audio = new[] { new PlayerTrack("no", "audio", "", "") }.Concat(tracks.Where(t => t.Type == "audio")).ToArray();
        var subs = new[] { new PlayerTrack("no", "sub", "", "") }.Concat(tracks.Where(t => t.Type == "sub")).ToArray();
        if (!menuAudio.SequenceEqual(audio))
        {
            menuAudio = audio;
            AudioChoices = audio.Select(t => new PlayerMenuChoice(() => t.Label, new(_ => AudioId = t.Id, _ => HasMedia), () => Snapshot.AudioId == t.Id)).ToArray();
            Changed(nameof(AudioChoices));
        }
        if (!menuSubtitles.SequenceEqual(subs))
        {
            menuSubtitles = subs;
            SubtitleChoices = subs.Select(t => new PlayerMenuChoice(() => t.Label, new(_ => SubtitleId = t.Id, _ => HasMedia), () => Snapshot.SubtitleId == t.Id)).ToArray();
            Changed(nameof(SubtitleChoices));
        }
        foreach (var choice in SpeedChoices.Concat(AspectChoices).Concat(AudioChoices).Concat(SubtitleChoices)) choice.Refresh();
    }
}
