using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Input;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Verification;

internal static class ShellVerification
{
    internal static async Task Run(MainViewModel shell, Action<bool, string> check)
    {
        check(!shell.OpenCaptureCommand.CanExecute(null), "capture launcher disabled until connected");
        int launched = 0; shell.CaptureLauncher = () => launched++;
        shell.OpenCaptureCommand.Execute(null);
        check(launched == 1 && shell.CaptureHotkeyText == "Ctrl+Shift+A", "capture integration invokes supplied launcher with default gesture");
        bool notified = false;
        System.ComponentModel.PropertyChangedEventHandler changed = (_, e) => { if (e.PropertyName == nameof(shell.CaptureHotkeyText)) notified = true; };
        shell.PropertyChanged += changed; shell.CaptureHotkeyText = "Alt+A";
        check(notified, "capture gesture changes notify bindings");
        shell.PropertyChanged -= changed; shell.CaptureHotkeyText = "Ctrl+Shift+A"; shell.CaptureLauncher = null;
        string? window = null, selected = null;
        void Requested(string key, string? tab) { window = key; selected = tab; }
        shell.WindowRequested += Requested;
        foreach (string key in new[] { "recent", "editor", "subtitles", "player-subtitles", "batch" })
        { shell.OpenWindow(key); check(window == key, "window request " + key); }
        shell.OpenWindow("live");
        check(window == "subtitles" && shell.Subtitles.TabIndex == 1, "live panel opens the subtitle window on its live tab");
        shell.OpenWindow("subtitles"); check(shell.Subtitles.TabIndex == 0, "subtitles for a file open on the file tab");
        shell.OpenSettings("models");
        check(window == "settings" && selected == "models" && shell.Settings.SelectedTabIndex == 5, "models navigation selects settings tab before opening");
        shell.OpenSettings("translation");
        check(shell.Settings.SelectedTabIndex == 4 && shell.Settings.SubtitleTabIndex == 2, "translation navigation selects nested subtitle settings");
        shell.WindowRequested -= Requested;
        check(ShellInputBindings.IsTextInput(new TextBox()) && ShellInputBindings.IsTextInput(new PasswordBox()) &&
            !ShellInputBindings.IsTextInput(new Button()), "player keyboard guard recognizes text input");
        using var fake = new TestPlayer();
        using var player = new PlayerPlaybackViewModel(fake);
        check(!player.PlayPauseCommand.CanExecute(null) && !player.PreviousFrameCommand.CanExecute(null) && !player.CloseFileCommand.CanExecute(null), "media commands disabled in empty player");
        await player.Open(Path.GetFullPath("shell-test.mp4")); await Drain();
        await player.SeekBackwardCommand.ExecuteAsync(); await Drain();
        check(fake.Snapshot.PositionUs == 0, "five-second backward seek clamps at zero");
        await player.SeekForwardCommand.ExecuteAsync(); await Drain();
        check(fake.Snapshot.PositionUs == 5_000_000, "five-second forward seek");
        await player.PreviousFrameCommand.ExecuteAsync(); await player.NextFrameCommand.ExecuteAsync(); await Drain();
        check(fake.Steps.SequenceEqual(new[] { false, true }), "frame commands reach service in both directions");
        await player.ToggleLoopCommand.ExecuteAsync(); await player.ToggleMuteCommand.ExecuteAsync(); await Drain();
        check(fake.Snapshot.Loop && fake.Snapshot.Mute, "loop and mute commands reach service");
        player.SpeedChoices.Last().Command.Execute(null); player.AspectChoices[1].Command.Execute(null); await Drain();
        check(player.SpeedChoices.Last().IsChecked && player.AspectChoices[1].IsChecked && fake.Snapshot.Speed == 2 && fake.Snapshot.AspectRatio == "16:9", "speed and aspect menus select actual player values");
        player.AudioChoices.Last().Command.Execute(null); player.SubtitleChoices.Last().Command.Execute(null); await Drain();
        check(player.AudioChoices.Last().IsChecked && player.SubtitleChoices.Last().IsChecked && fake.Snapshot.AudioId == "1" && fake.Snapshot.SubtitleId == "2", "dynamic track menus select service track ids");
        await player.VolumeUpCommand.ExecuteAsync(); await Drain();
        check(fake.Snapshot.Volume == 100, "volume increase clamps at one hundred");
        await player.VolumeDownCommand.ExecuteAsync(); await Drain();
        check(fake.Snapshot.Volume == 95, "volume decrease changes by five");
        await player.CloseFileCommand.ExecuteAsync(); await Drain();
        check(!player.HasFile && !player.HasMedia && !player.NextFrameCommand.CanExecute(null), "closing file empties player and disables media actions");
    }
    private static async Task Drain() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    internal static void VerifyBindings(Window window, Action<bool, string> check)
    {
        foreach (var key in new[] { Key.Space, Key.Left, Key.Right, Key.Up, Key.Down, Key.M, Key.F, Key.OemComma, Key.OemPeriod, Key.Enter })
        {
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, key)
                { RoutedEvent = Keyboard.KeyDownEvent, Source = new TextBox() };
            check(window.InputBindings.OfType<KeyBinding>().All(binding => !binding.Gesture.Matches(window, input)), "text input preserves player key " + key);
        }
    }
    internal sealed class TestPlayer : IPlayerService
    {
        public PlayerSnapshot Snapshot { get; private set; } = new();
        public IReadOnlyList<PlayerTrack> Tracks { get; } = [new("1", "audio", "Tiếng Việt", "vi"), new("2", "sub", "Phụ đề Việt", "vi")];
        public List<bool> Steps { get; } = [];
        public event EventHandler<PlayerSnapshot>? Changed;
        private Task Set(PlayerSnapshot state) { Snapshot = state; Changed?.Invoke(this, state); return Task.CompletedTask; }
        public Task Open(string path, bool autoplay = true) => Set(Snapshot with { State = autoplay ? PlayerState.Playing : PlayerState.Paused, Path = path, PositionUs = 1_000_000, DurationUs = 10_000_000 });
        public Task Play() => Set(Snapshot with { State = PlayerState.Playing });
        public Task Pause() => Set(Snapshot with { State = PlayerState.Paused });
        public Task Stop() => Set(Snapshot with { State = PlayerState.Paused, PositionUs = 0 });
        public Task Close() => Set(new());
        public Task Seek(long microseconds) => Set(Snapshot with { PositionUs = microseconds });
        public Task SetVolume(double value) => Set(Snapshot with { Volume = value });
        public Task SetMute(bool value) => Set(Snapshot with { Mute = value });
        public Task SetSpeed(double value) => Set(Snapshot with { Speed = value });
        public Task SetLoop(bool value) => Set(Snapshot with { Loop = value });
        public Task SetFullscreen(bool value) => Set(Snapshot with { Fullscreen = value });
        public Task SetAspectRatio(string value) => Set(Snapshot with { AspectRatio = value });
        public Task StepFrame(bool forward) { Steps.Add(forward); return Pause(); }
        public Task SelectAudio(string id) => Set(Snapshot with { AudioId = id });
        public Task SelectSubtitle(string id) => Set(Snapshot with { SubtitleId = id });
        public Task AddSubtitle(string path) => Task.CompletedTask;
        public Task SetSubtitleDelay(long value) => Set(Snapshot with { SubtitleDelayUs = value });
        public Task SetSubtitleFontSize(double value) => Set(Snapshot with { SubtitleFontSize = value });
        public Task CaptureFrame(string path) => Task.CompletedTask;
        public void Dispose() { }
    }
}
