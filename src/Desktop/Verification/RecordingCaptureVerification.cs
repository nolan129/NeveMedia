using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.ViewModels.Capture;
using NeveMedia.Desktop.Views.Capture;

namespace NeveMedia.Desktop.Verification;

internal static class RecordingCaptureVerification
{
    private sealed class Interaction : IUserInteraction
    {
        public bool Confirm(string key) => true;
        public string? ChooseSavePath() => null;
        public void ShowMain() { }
    }
    private sealed class Controller(List<string> calls) : IRecordingController
    {
        public long Clock;
        public FakeRecordingController Inner { get; } = new(automaticTicks: false);
        private FakeRecordingController? timed;
        public bool HoldPrepare;
        public RecordingRequest? Request;
        public RecordingSnapshot Snapshot => (timed ?? Inner).Snapshot;
        public event EventHandler<RecordingSnapshot>? Changed;
        public void UseClock()
        {
            timed = new(() => Clock, false); timed.Changed += (s, v) => Changed?.Invoke(this, v);
        }
        public Task Prepare(RecordingRequest request, CancellationToken ct)
        { calls.Add("Prepare"); return HoldPrepare ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask; }
        public Task CancelPrepare() { calls.Add("CancelPrepare"); return Task.CompletedTask; }
        public Task Start(RecordingRequest request, CancellationToken ct)
        { calls.Add("Start"); Request = request; return timed!.Start(request, ct); }
        public void Pulse() => timed!.Pulse();
        public Task Pause() => timed!.Pause();
        public Task Resume() => timed!.Resume();
        public Task<RecordingArtifact?> Stop() => timed!.Stop();
        public Task Cancel() => timed!.Cancel();
        public void Dispose() { timed?.Dispose(); Inner.Dispose(); }
    }
    private sealed class Overlays(List<string> calls) : IRecordingOverlays
    {
        public Func<CancellationToken, Task<bool>> Count = _ => Task.FromResult(true);
        public Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken ct) => throw new InvalidOperationException("Region was already selected.");
        public Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken ct) { calls.Add("Countdown"); return Count(ct); }
    }
    internal static async Task Run(string output, bool render, Action<bool, string> check)
    {
        List<string> calls = [];
        using var controller = new Controller(calls); controller.UseClock();
        var interaction = new Interaction(); var overlays = new Overlays(calls); var sources = new FakeCaptureSourceProvider();
        using var shell = new MainViewModel(controller, new FakeSharingController(interaction), sources, interaction, overlays);
        var monitor = sources.GetScreens()[0];
        var region = new PixelRect(monitor.Bounds.X + 30, monitor.Bounds.Y + 40, 640, 480);
        var selectedBefore = shell.Record.SelectedSource;
        await shell.StartRegionRecording(monitor, region, new("gif"));
        check(calls.SequenceEqual(new[] { "Prepare", "Countdown", "Start" }), "CAP-51 Prepare → Countdown → Start ordering");
        check(controller.Request is { Source.Kind: CaptureKind.Region } r && r.Region == region && r.Source.NativeTarget == monitor.NativeTarget &&
            shell.Record.SelectedSource == selectedBefore && shell.IsCaptureRecording && shell.CaptureOptions.Gif, "CAP-51 physical region and monitor enter existing pipeline without changing legacy source");
        controller.Clock = CaptureRecordingLayout.LimitUs - 1; controller.Pulse();
        check(shell.IsRecordingActive, "CAP-51 no automatic stop before one hour");
        await shell.PauseCommand.ExecuteAsync(); controller.Clock += 500_000_000; controller.Pulse();
        check(shell.IsRecordingActive && shell.State == RecordingState.Paused, "CAP-51 paused wall time does not consume recording limit");
        await shell.PauseCommand.ExecuteAsync(); controller.Clock++; controller.Pulse();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        check(shell.State == RecordingState.Ready && shell.LastOpenedWindow == "recording-edit" && shell.RecordingEdit.Format == "gif", "CAP-51 fake media clock stops at one hour into CAP-52 editor");
        shell.RecordingEdit.MoreCommand.Execute(null);
        check(shell.LastOpenedWindow == "result", "CAP-52 more options opens original Result for subtitles and retention");

        calls.Clear(); overlays.Count = _ => Task.FromResult(false);
        await shell.StartRegionRecording(monitor, region, new());
        check(calls.SequenceEqual(new[] { "Prepare", "Countdown", "CancelPrepare" }) && !shell.IsPreparing && !shell.IsStarting,
            "CAP-51 cancelled Countdown discards Prepare and never starts");
        calls.Clear(); controller.HoldPrepare = true;
        overlays.Count = ct => { shell.CancelPreparation(); ct.ThrowIfCancellationRequested(); return Task.FromResult(true); };
        await shell.StartRegionRecording(monitor, region, new());
        check(calls.SequenceEqual(new[] { "Prepare", "Countdown", "CancelPrepare" }) && !shell.IsBusy, "CAP-51 cancellation while warming drains Prepare and unlocks settings");

        calls.Clear(); controller.HoldPrepare = false; overlays.Count = _ => Task.FromResult(true);
        await shell.StartCommand.ExecuteAsync();
        check(!shell.IsCaptureRecording && !shell.CaptureOptions.Gif, "Ctrl+Alt+R retains original toolbar routing and MP4 default");
        controller.Clock += 24_000_000; await shell.StopCommand.ExecuteAsync();
        check(shell.LastOpenedWindow == "recording-edit", "SH-05 legacy recordings also open CAP-52");
        using var editor = new RecordingEditViewModel(shell);
        editor.Load(new(Guid.NewGuid().ToString(), "fake://recording.mp4", 24_000_000, 2_000_000, 1280, 720, true), new());
        editor.StartUs = 2_000_000; editor.EndUs = 22_000_000; editor.StartUs = 23_000_000;
        check(editor.StartUs < editor.EndUs && editor.EndUs <= editor.DurationUs, "CAP-52 trim handles cannot cross or escape source duration");
        editor.StartUs = 0; editor.EndUs = editor.DurationUs;
        await editor.CopyCommand.ExecuteAsync(); check(editor.Status.Contains("Đã sao chép", StringComparison.Ordinal), "CAP-52 unchanged MP4 uses existing CopyForSend");
        await editor.DownloadCommand.ExecuteAsync(); check(editor.Status.Contains("Đã hủy lưu", StringComparison.Ordinal), "CAP-52 SaveAs cancellation leaves editor available");
        await RecordingExportVerification.Run(output, shell, check);
        if (render) { await Render(output, shell, editor, check); await VerifyLiveBar(check); }
    }
    /// <summary>Opens the real region bar on the real display; the fake recorder still captures nothing.</summary>
    private static async Task VerifyLiveBar(Action<bool, string> check)
    {
        List<string> calls = [];
        using var controller = new Controller(calls); controller.UseClock();
        var interaction = new Interaction(); var sources = new WindowsCaptureSourceProvider();
        using var shell = new MainViewModel(controller, new FakeSharingController(interaction), sources, interaction, new Overlays(calls));
        var monitor = sources.GetScreens()[0];
        // A region in the bottom-right corner used to push the bar against the screen edge.
        var region = new PixelRect(monitor.Bounds.Right - 300, monitor.Bounds.Bottom - 200, 300, 200);
        await shell.StartRegionRecording(monitor, region, new());
        using (new RegionRecordingWindows(shell))
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var window = System.Windows.Application.Current.Windows.OfType<Window>().Single(w => w.Title == "Điều khiển quay vùng");
            NativeMethods.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var bar);
            var area = RecordingBar.WorkArea(region); double scale = VisualTreeHelper.GetDpi(window).DpiScaleX; int margin = (int)Math.Ceiling(RecordingBar.Margin * scale);
            check(area.Right - bar.Right == margin && bar.Top - area.Y == margin, "CAP-51 bar opens in the top-right corner of the recorded screen");
            check(bar.Right - bar.Left == (int)Math.Ceiling(RecordingBar.RegionWidth * scale) && bar.Bottom - bar.Top == (int)Math.Ceiling(RecordingBar.Height(shell) * scale), "CAP-51 bar window keeps its compact size");
        }
        await shell.StopCommand.ExecuteAsync();
    }
    private static async Task Render(string output, MainViewModel shell, RecordingEditViewModel editor, Action<bool, string> check)
    {
        using var warnings = new StringWriter(); using var listener = new TextWriterTraceListener(warnings);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        try
        {
            bool started = false;
            var panel = RecordingModeHandler.CreatePanel(shell.Record, () => started = true);
            panel.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            double panelWidth = Math.Max(470, panel.DesiredSize.Width);
            panel.Arrange(new(0, 0, panelWidth, 300)); panel.UpdateLayout(); Save(panel, Path.Combine(output, "capture-record-panel.png"));
            check(WhiteIcons(panel, 5), "CAP-50 speaker, microphone, mouse and menu icons are white");
            var accent = (Color)System.Windows.Application.Current.FindResource("SystemAccentColor");
            check(new[] { "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed", "RadioButtonOuterEllipseCheckedStrokePointerOver" }
                .All(key => System.Windows.Application.Current.FindResource(key) is SolidColorBrush brush && brush.Color == accent), "tick boxes keep their checked fill under the mouse");
            await VerifySwitches(check);
            var start = Descendants(panel).OfType<Button>().Single(b => Equals(b.Content, "Quay"));
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(started && !start.IsEnabled, "CAP-50 panel renders and starts only once");
            var labels = Descendants(panel).OfType<TextBlock>().Select(x => x.Text).ToArray();
            check(labels.Contains("Định dạng:") && labels.Contains("Camera"), "CAP-50 format, audio/mouse and Camera options render");
            var window = new RecordingEditWindow(editor) { ShowActivated = false, Opacity = 0 };
            window.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(DesktopVerification.HasWindowButtons(window), "recording edit window has minimize, maximize and close buttons");
            try
            {
                foreach (var size in new[] { new Size(940, 680), new Size(740, 520) })
                {
                    window.Width = size.Width; window.Height = size.Height; window.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var root = (FrameworkElement)window.Content; Save(root, Path.Combine(output, $"recording-edit-{size.Width}.png"));
                    check(root.ActualHeight > 350 && Descendants(root).OfType<System.Windows.Controls.Primitives.Thumb>().Count(t => t.Name is "StartHandle" or "EndHandle") == 2,
                        $"CAP-52 editor renders timeline handles at {size.Width}x{size.Height}");
                    check(Descendants(root).OfType<Button>().Where(b => b.Content is string s && s is "Tải về" or "Sao chép vào clipboard" or "Mở trong player" or "Tùy chọn khác…").All(b => b.Command is not null), "CAP-52 actions retain commands");
                }
            }
            finally { window.Close(); }
            listener.Flush(); check(warnings.ToString().Length == 0, "CAP-50/CAP-52 render without binding warnings");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); }
    }
    /// <summary>A switch has only two looks, on and off: the mouse must not change its colors.</summary>
    private static async Task VerifySwitches(Action<bool, string> check)
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        // Windows reports the mouse to WPF only where the real pointer is; set the read-only states the template reacts to instead.
        var over = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey", hidden)!.GetValue(null)!;
        var pressed = (DependencyPropertyKey)typeof(System.Windows.Controls.Primitives.ButtonBase).GetField("IsPressedPropertyKey", hidden)!.GetValue(null)!;
        var toggle = new Wpf.Ui.Controls.ToggleSwitch { OnContent = "", OffContent = "", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = toggle, Width = 200, Height = 120, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        window.Show();
        try
        {
            foreach (bool on in new[] { true, false })
            {
                toggle.IsChecked = on;
                string rest = await Look(), hover, down;
                toggle.SetValue(over, true); hover = await Look();
                toggle.SetValue(pressed, true); down = await Look();
                toggle.ClearValue(pressed); toggle.ClearValue(over);
                check(rest == hover && rest == down, $"switch {(on ? "on" : "off")} keeps its colors under the mouse (rest {rest}, hover {hover}, pressed {down})");
            }
        }
        finally { window.Close(); }
        async Task<string> Look()
        {
            await Task.Delay(400); // the template animates between states
            return string.Join(" ", Descendants(toggle).Where(x => x is UIElement { Opacity: > 0 }).Select(x => x switch
            {
                System.Windows.Shapes.Shape s => $"{s.Fill}/{s.Stroke}@{s.Opacity}",
                System.Windows.Controls.Border b => $"{b.Background}/{b.BorderBrush}@{b.Opacity}",
                _ => null
            }).Where(x => x is not null));
        }
    }
    /// <summary>Called while the fake recorder runs, so Pause and Stop are enabled as in a real recording.</summary>
    internal static void RenderRegionBar(string output, MainViewModel shell, Action<bool, string> check)
    {
        var bar = RecordingBar.CreateRegionBar(shell, out var grip);
        bar.Measure(new(RecordingBar.RegionWidth, RecordingBar.Height(shell))); bar.Arrange(new(0, 0, RecordingBar.RegionWidth, RecordingBar.Height(shell))); bar.UpdateLayout();
        Save(bar, Path.Combine(output, "region-recording-bar.png"));
        var buttons = Descendants(bar).OfType<Wpf.Ui.Controls.Button>().ToArray();
        check(buttons.Length == 2 && buttons.All(x => x.IsEnabled && x.ActualWidth == 32 && x.ActualHeight == 32) && WhiteIcons(bar, 2) &&
            grip.TranslatePoint(default, bar).X >= 0 && buttons[1].TranslatePoint(new(32, 0), bar).X <= bar.ActualWidth, "CAP-51 compact bar shows pause and stop without clipping");
    }
    // Fluent glyphs are square: a narrower glyph means it was measured with the wrong font and is clipped.
    private static bool WhiteIcons(DependencyObject root, int count)
    {
        var glyphs = Descendants(root).OfType<Wpf.Ui.Controls.SymbolIcon>().Where(i => i.Foreground == Brushes.White)
            .Select(i => (Icon: i, Text: Descendants(i).OfType<TextBlock>().Single())).ToArray();
        return glyphs.Length == count && glyphs.All(g => g.Text.Foreground is SolidColorBrush { Color: var color } && color == Colors.White && g.Text.ActualWidth >= g.Icon.FontSize - 0.5);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Save(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.Fill }, null, new(0, 0, element.ActualWidth, element.ActualHeight));
        bitmap.Render(visual); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
