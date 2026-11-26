using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;

namespace NeveMedia.Desktop.Verification;

// No test packages needed. Runs in the real STA application with --self-test / --render-check.
internal static class DesktopVerification
{
    private sealed class Interaction : IUserInteraction
    {
        public bool Answer;
        public int Confirmations, Activations;
        public string? Destination;
        public bool Confirm(string key) { Confirmations++; return Answer; }
        public string? ChooseSavePath() => Destination;
        public void ShowMain() => Activations++;
    }
    private sealed class Overlays : IRecordingOverlays
    {
        public PixelRect? Region = new(-1800, 20, 640, 480);
        public bool Continue = true;
        public Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken token) => Task.FromResult(Region);
        public Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken token) => Task.FromResult(Continue);
    }
    public static async Task Run(string output, bool render)
    {
        Directory.CreateDirectory(output);
        List<string> results = [];
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL {name}");
            results.Add($"PASS {name}");
        }
        long clock = 0;
        using FakeRecordingController recorder = new(() => clock, false);
        Interaction interaction = new(); Overlays overlays = new();
        FakeSharingController sharing = new(interaction);
        using MainViewModel model = new(recorder, sharing, new FakeCaptureSourceProvider(), interaction, overlays);
        var settings = model.Record;
        Check(model.Navigation.Count == 6, "exactly six navigation destinations");
        foreach (var item in model.Navigation)
        { model.NavigateCommand.Execute(item.Key); Check(model.Navigation.Count(i => i.IsSelected) == 1 && item.IsSelected, $"navigation {item.Key}"); }
        Check(settings.EstimatedBytesPerMinute == 7_980_000, "default preset uses 8.4 decimal MB estimate");
        settings.PresetIndex = 0; Check(settings.ResolutionIndex == 0 && settings.FpsIndex == 0 && settings.VideoKbps == 500, "tiny preset fields");
        settings.PresetIndex = 2; Check(settings.ResolutionIndex == 2 && settings.FpsIndex == 0 && settings.EstimatedBytesPerMinute == 12_480_000, "text preset fields and estimate");
        settings.PresetIndex = 3; Check(settings.FpsIndex == 1 && settings.EstimatedBytesPerMinute == 23_220_000, "motion preset includes 96kbps audio");
        settings.ResolutionIndex = 1; Check(settings.PresetIndex == 4, "editing resolution sets custom");
        settings.PresetIndex = 1; settings.FpsIndex = 0; Check(settings.PresetIndex == 4, "editing FPS sets custom");
        settings.PresetIndex = 1; settings.QualityIndex = 0; Check(settings.PresetIndex == 4, "editing quality sets custom");
        settings.PresetIndex = 1; settings.SystemAudio = false; settings.Microphone = false;
        Check(settings.EstimatedBytesPerMinute == 7_500_000, "muted audio excluded from estimate");
        settings.Microphone = true; Check(settings.EstimatedBytesPerMinute == 7_980_000, "microphone includes audio once");
        settings.SystemAudio = true; Check(settings.EstimatedBytesPerMinute == 7_980_000, "mixed audio is one encoded track");
        var monitor = new PixelRect(-1920, -1080, 1920, 1080);
        Check(RecordingMath.NormalizeRegion(monitor, -1901, -1001, -100, -20) == new PixelRect(-1901, -1001, 1800, 980), "negative physical coordinates and even crop");
        Check(RecordingMath.NormalizeRegion(monitor, 200, 100, -2000, -2000) == monitor, "clamp region to one monitor");
        Check(RecordingMath.NormalizeRegion(monitor, -100, -100, -100, -80) is null, "reject empty region");
        Check(RecordingMath.NormalizeRegion(monitor, -100, -20, -1901, -1001) == new PixelRect(-1901, -1001, 1800, 980), "reverse drag normalization");
        Check(RecordingMath.Fit(600, 900, 1280, 720) == (480, 720), "portrait aspect ratio fit");
        Check(RecordingMath.Fit(300, 300, 1920, 1080) == (300, 300), "do not upscale small source");
        Check(RecordingMath.EstimateBytes(1000, 64, 1_000_000) == 133_000, "microseconds to integer bytes");
        settings.CountdownIndex = 2; Check(settings.CountdownSeconds == 5, "five second countdown");
        settings.CountdownIndex = 0;
        await model.StartCommand.ExecuteAsync(); Check(recorder.Snapshot.State == RecordingState.Recording && !model.CanConfigure, "start locks recording settings");
        clock = 3_000_000; recorder.Pulse(); Check(model.Duration == "00:00:03", "monotonic clock reaches three seconds");
        await model.PauseCommand.ExecuteAsync(); clock = 30_000_000; recorder.Pulse();
        Check(recorder.Snapshot.DurationMicroseconds == 3_000_000 && model.PauseIcon == "Play24", "paused interval excluded");
        await model.PauseCommand.ExecuteAsync(); clock = 32_000_000; recorder.Pulse();
        Check(recorder.Snapshot.DurationMicroseconds == 5_000_000 && model.PauseIcon == "Pause24", "resume keeps media timeline continuous");
        await model.StopCommand.ExecuteAsync();
        Check(model.CurrentPage == model.Result && model.Result.Artifact?.DurationMicroseconds == 5_000_000, "stop opens result with integer duration");
        var first = model.Result.Artifact!;
        Check(first.IsSimulated && first.Path.StartsWith("fake://", StringComparison.Ordinal), "fake artifact cannot be mistaken for real file");
        Check(first.Bytes == 665_000 && Guid.TryParse(first.Id, out _), "result has byte count and GUID");
        Check(await recorder.Stop() == first, "repeated stop is idempotent");
        await model.Result.CopyCommand.ExecuteAsync();
        Check(model.Notice.Contains(UiText.Get("Copied"), StringComparison.Ordinal) && !model.Notice.Contains("Đã gửi", StringComparison.Ordinal), "copy message never claims sent");
        Check(model.Result.PrepareDrag() is { IsSimulated: true, Paths.Count: 0 }, "fake drag never exports invalid file paths");
        var before = sharing.GetRetention(first).KeepUntil;
        await model.Result.ExtendCommand.ExecuteAsync(); Check(sharing.GetRetention(first).KeepUntil == before.AddHours(24), "extend retention 24h");
        await model.Result.SaveCommand.ExecuteAsync(); Check(model.Result.Available, "cancel save preserves temporary artifact");
        interaction.Destination = @"C:\Users\Example\Videos\sample.mp4";
        await model.Result.SaveCommand.ExecuteAsync(); Check(model.Notice == UiText.Get("FakeSaved"), "fake save clearly reports no file created");
        await model.Result.DeleteCommand.ExecuteAsync(); Check(interaction.Confirmations == 1 && model.Result.Available, "reject deletion preserves artifact");
        interaction.Answer = true; await model.Result.DeleteCommand.ExecuteAsync();
        Check(interaction.Confirmations == 2 && !model.Result.Available, "deletion requires explicit confirmation");
        Check(!model.Result.CopyCommand.CanExecute(null) && model.Result.PrepareDrag() is null, "deleted result cannot share or drag");
        await model.StartCommand.ExecuteAsync(); clock += 1_000_000; await model.StopCommand.ExecuteAsync();
        Check(model.Result.Artifact!.Id != first.Id && model.Result.Artifact.Path != first.Path, "new recording never overwrites previous artifact");
        settings.SourceIndex = 2; overlays.Region = null;
        await model.StartCommand.ExecuteAsync(); Check(!model.IsBusy && recorder.Snapshot.State == RecordingState.Ready, "cancel region does not start recording");
        overlays.Region = new(-1800, 20, 640, 480); overlays.Continue = false;
        await model.StartCommand.ExecuteAsync(); Check(!model.IsBusy && recorder.Snapshot.State == RecordingState.Ready, "cancel countdown does not start recording");
        overlays.Continue = true;
        await model.StartCommand.ExecuteAsync(); clock += 1_000_000; await model.StopCommand.ExecuteAsync();
        Check(model.Result.Artifact!.Width == 640 && model.Result.Artifact.Height == 480, "region remains small without upscale");
        settings.SourceIndex = 0; await model.StartCommand.ExecuteAsync();
        interaction.Answer = false; await model.CancelCommand.ExecuteAsync(); Check(model.IsRecordingActive, "cancel recording prompts before discarding");
        interaction.Answer = true; await model.CancelCommand.ExecuteAsync(); Check(model.State == RecordingState.Canceled && !model.IsBusy, "confirmed cancel stops fake timer");
        Check(model.Result.Artifact is not null, "cancel new recording preserves previous result");
        settings.SelectedSource = null; Check(!model.StartCommand.CanExecute(null), "start disabled without selected source");
        settings.RefreshSources(true);
        if (render) await Render(output, model, recorder, Check);
        results.Add($"TOTAL {results.Count} passed; 0 failed");
        await File.WriteAllLinesAsync(Path.Combine(output, render ? "ui-verification.log" : "logic-tests.log"), results);
    }

    private static async Task Render(string output, MainViewModel model, FakeRecordingController recorder, Action<bool, string> check)
    {
        string bindings = Path.Combine(output, "binding.log");
        using TextWriterTraceListener listener = new(bindings);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        MainWindow window = new() { DataContext = model, ShowActivated = false, Opacity = 0 };
        Application.Current.MainWindow = window;
        window.Show();
        try
        {
            var sidebar = (Wpf.Ui.Controls.NavigationView)window.FindName("Sidebar");
            check(sidebar.MenuItems.OfType<Wpf.Ui.Controls.NavigationViewItem>().Count() == 6, "rendered sidebar has six destinations");
            foreach (var item in sidebar.MenuItems.OfType<Wpf.Ui.Controls.NavigationViewItem>()) check(item.Command is not null, $"bound sidebar {item.CommandParameter}");
            foreach (var size in new[] { new Size(1000, 760), new Size(820, 620), new Size(1280, 800) })
            {
                window.Width = size.Width; window.Height = size.Height;
                foreach (string page in new[] { "home", "record", "result", "player", "subtitles", "editor", "recent", "settings" })
                {
                    model.Navigate(page);
                    var root = (FrameworkElement)window.Content;
                    root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); root.UpdateLayout();
                    if (size.Width == 1000 && page is "home" or "record" or "result") Save(root, size, Path.Combine(output, page + ".png"));
                    check(root.ActualWidth > 0 && root.ActualHeight > 0, $"layout {page} {size.Width}x{size.Height}");
                }
            }
            model.Navigate("result"); window.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var menu = Descendants(window).OfType<Wpf.Ui.Controls.DropDownButton>().First();
            var flyout = (ContextMenu)menu.Flyout;
            flyout.PlacementTarget = menu; flyout.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(flyout.Items.OfType<MenuItem>().All(i => i.Command is not null), "result menu commands resolve across popup boundary");
            flyout.IsOpen = false;
            await recorder.Start(model.Record.CreateRequest(model.Record.SelectedSource!, null));
            FloatingRecorderWindow floating = new() { DataContext = new FloatingRecorderViewModel(model), ShowActivated = false, Opacity = 0 };
            floating.Show();
            var floatingRoot = (FrameworkElement)floating.Content;
            floatingRoot.Measure(new Size(540, 100)); floatingRoot.Arrange(new Rect(0, 0, 540, 100)); floatingRoot.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Save(floatingRoot, new(540, 100), Path.Combine(output, "floating.png"));
            check(floating.Topmost && !floating.ShowActivated, "floating is topmost and does not request activation");
            floating.Close(); await recorder.Cancel();
            listener.Flush();
            check(new FileInfo(bindings).Length == 0, "zero WPF binding warnings");
        }
        finally { window.Close(); PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); }
    }
    private static void Save(Visual visual, Size size, string path)
    {
        RenderTargetBitmap bitmap = new((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        PngBitmapEncoder encoder = new(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(path); encoder.Save(file);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
