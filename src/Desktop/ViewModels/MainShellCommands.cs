using System.Windows.Input;
using NeveMedia.Desktop.Services.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class MainViewModel
{
    public PlayerPlaybackViewModel Playback { get; } = new();
    public RecentViewModel Recent { get; }
    public EditorViewModel Editor { get; }
    public SubtitlesViewModel Subtitles { get; }
    public BatchViewModel Batch { get; } = new();
    public event Action<string, string?>? WindowRequested;
    public event Action? ExitRequested;
    public string? LastOpenedWindow { get; private set; }
    public string? SettingsTab { get; private set; }
    private Action? captureLauncher;
    private string captureHotkeyText = "Ctrl+Shift+A";
    public Action? CaptureLauncher
    {
        get => captureLauncher;
        set { if (Set(ref captureLauncher, value)) CommandManager.InvalidateRequerySuggested(); }
    }
    public string CaptureHotkeyText { get => captureHotkeyText; set => Set(ref captureHotkeyText, value); }
    public RelayCommand OpenCaptureCommand { get; private set; } = null!;
    public RelayCommand OpenSettingsCommand { get; private set; } = null!;
    public RelayCommand ExitCommand { get; private set; } = null!;
    public RelayCommand CurrentSubtitlesCommand { get; private set; } = null!;
    public RelayCommand ToggleLiveCommand { get; private set; } = null!;
    public AsyncCommand OpenEditorCommand { get; private set; } = null!;
    public LiveSubtitleViewModel? LiveSubtitles => SubtitleGateway.For(this).Live;
    private void InitializeShellCommands()
    {
        OpenCaptureCommand = new(_ => CaptureLauncher?.Invoke(), _ => CaptureLauncher is not null && !IsRecordingActive);
        OpenSettingsCommand = new(p => OpenSettings(p as string));
        ExitCommand = new(_ => ExitRequested?.Invoke());
        CurrentSubtitlesCommand = new(_ => OpenWindow("player-subtitles"), _ => Playback.HasMedia);
        OpenEditorCommand = new(async () =>
        {
            if (Playback.HasMedia) await Playback.EditCommand.ExecuteAsync();
            else OpenWindow("editor");
        }, ReportError);
        ToggleLiveCommand = new(_ =>
        {
            var live = SubtitleGateway.For(this).Live;
            if (live?.CanStop == true) live.StopCommand.Execute(null);
            else if (live?.CanStart == true) live.StartCommand.Execute(null);
        }, _ => SubtitleGateway.For(this).Live is { IsTransitioning: false } live && (live.CanStart || live.CanStop));
    }
    public void OpenSettings(string? tab = null)
    {
        SettingsTab = tab ?? "general";
        Settings.SelectTab(SettingsTab);
        LastOpenedWindow = "settings";
        WindowRequested?.Invoke("settings", SettingsTab);
    }
    public void OpenWindow(string key)
    {
        if (key == "record") { OpenSettings("record"); return; }
        if (key == "settings") { OpenSettings(); return; }
        if (key == "player") { interaction.ShowMain(); return; }
        if (key is "editor:trim" or "editor:compress")
        { Editor.TabIndex = key == "editor:trim" ? 1 : 0; key = "editor"; }
        if (key == "result" && Result.Artifact is null) return;
        if (key == "subtitles") Subtitles.TabIndex = 0;
        if (key == "recording-edit" && RecordingEdit?.Artifact is null) return;
        if (key is not ("recent" or "editor" or "subtitles" or "player-subtitles" or "result" or "recording-edit" or "batch")) return;
        LastOpenedWindow = key;
        WindowRequested?.Invoke(key, null);
    }
}
