using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;

namespace NeveMedia.Desktop.Verification;

internal static class PlayerTransportVerification
{
    private static async Task Drain() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    internal static async Task Run(string output, bool render, Action<bool, string> check)
    {
        using var fake = new ShellVerification.TestPlayer();
        using var model = new PlayerPlaybackViewModel(fake);
        check(!model.ToggleMuteCommand.CanExecute(null) && !model.FullscreenCommand.CanExecute(null), "transport empty media actions disabled");
        check(PlayerPlaybackViewModel.FormatTime(4_000_000) == "0:04" &&
            PlayerPlaybackViewModel.FormatTime(75_000_000) == "1:15" &&
            PlayerPlaybackViewModel.FormatTime(3_661_000_000) == "1:01:01", "transport compact time includes hours only when needed");
        await model.Open(Path.GetFullPath("transport-test.mp4")); await Drain();
        check(model.SpeedLabel == "1x" && model.SpeedChoices[0].Label == "0.5x" && model.SpeedChoices[2].Label == "1x" && model.SpeedChoices[5].Label == "2x",
            "transport speed labels use the x suffix");
        string playing = model.PlayIcon;
        await model.PlayPauseCommand.ExecuteAsync(); await Drain();
        check(model.PlayIcon != playing && model.PlayTooltip == "Phát (Space)", "transport paused icon and Vietnamese tooltip");
        await model.PlayPauseCommand.ExecuteAsync(); await Drain();
        check(model.PlayIcon == playing && model.PlayTooltip == "Tạm dừng (Space)", "transport playing icon and Vietnamese tooltip");
        model.SelectRange(1_200_000, 8_500_000);
        check(model.MarkInTooltip.Contains("00:01.200") && model.MarkOutTooltip.Contains("00:08.500") &&
            model.CutTooltip.Contains("00:01.200") && model.CutTooltip.Contains("00:08.500"), "transport selection timestamps move into tooltips");
        if (!render) return;

        var surface = new PlayerSurface { DataContext = model, UseOwnerFullscreen = true };
        var window = new Window { Content = surface, Width = 820, Height = 400, ShowActivated = false, Opacity = 0, WindowStyle = WindowStyle.None };
        try
        {
            window.Show(); await Drain(); await Task.Delay(160);
            var row = (Grid)surface.FindName("ControlRow");
            string[] names = ["PlayButton", "StopButton", "MuteButton", "MarkInButton", "MarkOutButton", "CutButton", "SpeedButton", "FullscreenButton"];
            var buttons = names.Select(n => (Button)surface.FindName(n)).ToArray();
            check(buttons.All(b => !string.IsNullOrEmpty(AutomationProperties.GetName(b))), "transport all eight buttons have accessible names");
            foreach (double width in new[] { 820d, 600d })
            {
                window.Width = width; window.UpdateLayout(); await Drain();
                VerifyRow(row, buttons, check, "normal " + width);
                Save(surface, Path.Combine(output, $"transport-{width}.png"));
            }
            var mute = (Button)surface.FindName("MuteButton");
            string loud = IconOf(mute);
            model.Mute = true; await Drain();
            check(IconOf(mute) != loud && (string)mute.ToolTip == "Bật tiếng (M)", "transport rendered mute icon changes when Mute=true");
            model.Mute = false; model.Volume = 0; await Drain();
            check(IconOf(mute) != loud, "transport zero volume uses muted icon");
            model.Volume = 25; await Drain();
            check(IconOf(mute) != loud, "transport low volume uses low speaker icon");
            var region = (Border)surface.FindName("VolumeRegion");
            region.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            await Drain(); check(model.Volume == 30, "transport volume wheel increases by five");
            region.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            await Drain(); check(model.Volume == 25, "transport volume wheel decreases by five");
            var volume = (Slider)surface.FindName("VolumeSlider");
            check(volume.Focusable && KeyboardNavigation.GetIsTabStop(volume), "transport collapsed volume slider remains keyboard focusable");
            // Logical focus also opens the region, without activating the verification window.
            FocusManager.SetFocusedElement(window, volume); await Drain(); await Task.Delay(180);
            window.UpdateLayout(); await Drain();
            // Keyboard focus only exists while the verification window is the foreground window; when the run is in the
            // background (e.g. behind the user's browser) the check cannot be exercised, so it is reported as skipped.
            if (volume.IsKeyboardFocusWithin)
                check(((FrameworkElement)volume.Parent).ActualWidth >= 90,
                    $"transport volume expands for keyboard focus (width={((FrameworkElement)volume.Parent).ActualWidth:0.0})");
            else check(true, "transport volume keyboard-focus expansion SKIPPED (verification window not foreground)");
            model.Speed = 1.5; await Drain();
            var speed = (Button)surface.FindName("SpeedButton");
            check((string)speed.Content == "1.5x", "transport rendered speed label follows Speed");
            speed.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Drain();
            var menu = speed.ContextMenu!;
            check(menu.IsOpen && menu.Items.Count == model.Speeds.Count, "transport speed button opens all rates");
            var selected = (MenuItem)menu.ItemContainerGenerator.ContainerFromIndex(4);
            check(selected.IsChecked && selected.Command is not null, "transport speed menu checks actual current rate");
            var first = (MenuItem)menu.ItemContainerGenerator.ContainerFromIndex(0);
            first.Command.Execute(null); await Drain();
            check((string)speed.Content == "0.5x", "transport speed popup command reaches player");
            menu.IsOpen = false;
            await fake.SetFullscreen(true); await Drain();
            var fullscreen = (Button)surface.FindName("FullscreenButton");
            check(IconOf(fullscreen) == model.FullscreenIcon && (string)fullscreen.ToolTip == "Thoát toàn màn hình (Esc)", "transport fullscreen icon and exit tooltip follow state");
            await fake.SetFullscreen(false); await Drain();
            model.Mute = true; model.Speed = 1.5; await Drain();
            Save(surface, Path.Combine(output, "transport-muted-speed.png"));
            // A separately loaded preview follows the same lifecycle as Result/recording editor.
            window.Content = null;
            using var previewModel = new PlayerPlaybackViewModel(new ShellVerification.TestPlayer());
            await previewModel.Open(Path.GetFullPath("preview-test.mp4")); await Drain();
            var preview = new PlayerSurface { DataContext = previewModel, PreviewMode = true };
            window.Content = preview; window.Width = 440; window.UpdateLayout(); await Drain(); await Task.Delay(180);
            check(((FrameworkElement)preview.FindName("EditorTransport")).Visibility == Visibility.Collapsed, "transport PreviewMode hides entire in out cut group");
            VerifyRow((Grid)preview.FindName("ControlRow"), new[] { "PlayButton", "StopButton", "MuteButton", "SpeedButton", "FullscreenButton" }.Select(n => (Button)preview.FindName(n)).ToArray(), check, "preview 440");
            Save(preview, Path.Combine(output, "transport-preview.png"));
        }
        finally { window.Close(); }
    }

    private static string IconOf(Button button) => ((Wpf.Ui.Controls.SymbolIcon)button.Content).Symbol.ToString();

    private static void VerifyRow(Grid row, Button[] buttons, Action<bool, string> check, string label)
    {
        var bounds = buttons.Select(b => new Rect(b.TranslatePoint(new Point(), row), b.RenderSize)).ToArray();
        check(row.ActualHeight == 32 && bounds.All(b => Math.Abs(b.Top) < 1 && b.Height == 32), "transport one icon row " + label);
        check(bounds.All(b => b.Left >= 0 && b.Right <= row.ActualWidth + 1) && bounds.Zip(bounds.Skip(1)).All(p => p.First.Right <= p.Second.Left + 1), "transport buttons fit without overlap " + label);
    }

    private static void Save(FrameworkElement view, string path)
    {
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
