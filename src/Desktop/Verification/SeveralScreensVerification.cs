using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views.Capture;

namespace NeveMedia.Desktop.Verification;

/// <summary>Capturing and recording across screens. The first part needs no screen; <see cref="Show"/> opens the real overlays.</summary>
internal static class SeveralScreensVerification
{
    private static readonly PixelRect RightScreen = new(0, 0, 1920, 1200), LeftScreen = new(-1920, 116, 1920, 1080), All = new(-1920, 0, 3840, 1200);
    private sealed class TwoScreens : ICaptureSourceProvider
    {
        public IReadOnlyList<CaptureSource> Current = [new("right", "Phải", CaptureKind.Screen, RightScreen, 96, "right-screen"), new("left", "Trái", CaptureKind.Screen, LeftScreen, 96, "left-screen")];
        public IReadOnlyList<CaptureSource> GetScreens() => Current;
        public IReadOnlyList<CaptureSource> GetWindows() => [];
    }
    private sealed class Overlays : IRecordingOverlays
    {
        public CaptureSource? Edited, Counted;
        public RegionEdit? Edit;
        public Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken ct) => throw new InvalidOperationException("The editor selects regions.");
        public Task<RegionEdit?> EditRegion(CaptureSource monitor, PixelRect? initial, CancellationToken ct) { Edited = monitor; return Task.FromResult(Edit); }
        public Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken ct) { Counted = monitor; return Task.FromResult(true); }
    }
    private sealed class Interaction : IUserInteraction
    {
        public bool Confirm(string messageKey) => false;
        public string? ChooseSavePath() => null;
        public void ShowMain() { }
    }

    internal static async Task Run(Action<bool, string> check)
    {
        var sources = new TwoScreens(); var overlays = new Overlays(); var interaction = new Interaction();
        using var recorder = new FakeRecordingController(() => 0, false);
        using var shell = new MainViewModel(recorder, new FakeSharingController(interaction), sources, interaction, overlays);
        var record = shell.Record;
        check(record.AvailableSources.Count == 3 && record.AvailableSources[2].IsAllScreens && record.AvailableSources[2].Bounds == All &&
            record.SelectedSource == record.AvailableSources[0], "all screens are offered after the single ones, which stay the default");
        long one = record.EstimatedBytesPerMinute;
        record.SelectedSource = record.AvailableSources[2];
        check(record.EstimatedBytesPerMinute > one, "size estimate grows with several screens");
        await shell.StartCommand.ExecuteAsync();
        check(shell.ActiveRequest is { Region: null, MaxWidth: 2304, MaxHeight: 720 } whole && whole.Source.IsAllScreens && whole.Source.Bounds == All && whole.VideoKbps == 2 * record.VideoKbps &&
            overlays.Counted!.IsAllScreens, "all screens are recorded at the scale and bitrate of one screen");
        await shell.StopCommand.ExecuteAsync();

        record.SourceIndex = 2; record.SelectedSource = record.AvailableSources[0];
        var across = new PixelRect(-700, 60, 1500, 900);
        overlays.Edit = new(across, false); await shell.ChooseRegionCommand.ExecuteAsync();
        check(overlays.Edited is { IsAllScreens: true } && record.SelectedSource!.IsAllScreens && record.RegionFor(record.SelectedSource) == across, "a region over two screens selects all screens and is remembered");
        await shell.StartCommand.ExecuteAsync();
        check(shell.ActiveRequest is { Source.Kind: CaptureKind.Region } r && r.Source.IsAllScreens && r.Region == across, "the remembered region over two screens is recorded");
        await shell.StopCommand.ExecuteAsync();
        record.SelectedSource = record.AvailableSources[0];
        overlays.Edit = new(new(-900, 300, 640, 480), false); await shell.ChooseRegionCommand.ExecuteAsync();
        check(record.SelectedSource!.Id == "left", "a region drawn on another screen selects that screen");

        await shell.StartRegionRecording(record.FindAllScreens()!, across, new());
        check(shell.IsRecordingActive && shell.ActiveRequest!.Source.IsAllScreens, "the capture tool records a region over two screens");
        await shell.StopCommand.ExecuteAsync();
        sources.Current = [sources.Current[0]]; record.RefreshSources();
        check(record.AvailableSources.Count == 1 && record.FindAllScreens() is null, "one screen alone is not offered twice");
    }

    /// <summary>Covers every real screen for some seconds, so it runs only on request (--self-test --screens-only), best on a hidden desktop.</summary>
    internal static async Task Show(string output, Action<bool, string> check)
    {
        var monitors = DesktopSnapshot.GetMonitors();
        var pair = (from a in monitors from b in monitors where a.Bounds.Right == b.Bounds.X && a.Bounds.Y < b.Bounds.Bottom && b.Bounds.Y < a.Bounds.Bottom select (Left: a.Bounds, Right: b.Bounds)).FirstOrDefault();
        if (pair.Left.Width == 0) { check(true, "SKIPPED: needs two screens side by side"); return; }
        int seam = pair.Right.X, y = Math.Max(pair.Left.Y, pair.Right.Y) + 200;
        var straddling = new CaptureWindow(1, new(seam - 420, y, 900, 380));
        var snapshot = new DesktopSnapshot(monitors.Select(m => new CaptureFrame(m, Grid(m.Bounds))).ToArray(), [straddling], new(seam - 200, y + 100), TimeSpan.Zero);
        var interaction = new Interaction(); var sources = new WindowsCaptureSourceProvider();
        using var recorder = new FakeRecordingController(() => 0, false);
        using var shell = new MainViewModel(recorder, new FakeSharingController(interaction), sources, interaction, new Overlays());
        List<string> notices = [];
        var handlers = new ICaptureModeHandler[] { new ScreenshotModeHandler(), new ScrollModeHandler(() => new(), notices.Add), new RecordingModeHandler(shell), new UpcomingCaptureModeHandler(CaptureMode.Ocr) }.ToDictionary(h => h.Mode);
        var session = new CaptureSession(snapshot, new(), handlers, notices.Add);
        try
        {
            session.Show(); await Settle();
            check(notices.Count == 0, "overlays open on every screen: " + string.Join(" ", notices));
            var left = session.WindowOf(pair.Left)!; var right = session.WindowOf(pair.Right)!;
            left.Track(new(seam - 200, y + 100), left); await Save("1-hover");
            session.Select(left); // as the mouse button does before it presses
            left.Press(new(seam - 600, y), 1, left); left.Track(new(seam - 300, y + 100), left); left.Track(new(seam + 500, y + 460), left); await Save("2-dragging");
            var region = new PixelRect(seam - 600, y, 1100, 460);
            check(left.Region == region && session.SelectionWindow == left && session.HoverWindow == right, "a drag goes on to the next screen with the pointer");
            left.EndGesture(); await Save("3-selected");
            var tools = Toolbars(right).SingleOrDefault();
            check(tools is not null && !Toolbars(left).Any(), "the toolbar opens on the screen where the drag ended");
            tools!.Select(AnnotationTool.Rectangle);
            left.Press(new(seam - 200, y + 60), 1, left); left.Track(new(seam + 200, y + 200), left); left.EndGesture();
            tools.Select(AnnotationTool.Mosaic);
            left.Press(new(seam + 150, y + 300), 1, right); left.Track(new(seam - 150, y + 320), right); left.EndGesture();
            tools.Select(AnnotationTool.Text); left.Press(new(seam + 60, y + 240), 1, right); await Settle();
            var box = Find<TextBox>(right).SingleOrDefault(); check(box is not null, "text is typed on the screen where it was placed");
            box!.Text = "Chữ ở màn hình phải"; left.CommitText(); tools.Select(AnnotationTool.None);
            await Save("4-annotated");
            var still = left.Compose(); Write(still, "5-output");
            check(still.PixelWidth == region.Width && still.PixelHeight == region.Height, "the picture of a region over two screens has its physical size");
            left.Press(new(seam + 500, y + 200), 1, right); left.Track(new(seam + 700, y + 200), right); left.EndGesture();
            check(left.Region == region with { Width = 1300 }, "a handle on the other screen resizes the region");
            left.Press(new(seam + 300, y + 420), 1, right); left.Track(new(seam + 1300, y + 420), right); left.EndGesture(); await Settle();
            check(left.Region is { } moved && moved.X >= seam && Toolbars(right).Count() == 1, "a region can be moved completely to the other screen");
            session.SelectAll(left); await Save("6-all-screens");
            var all = DesktopArea.Union(session.Screens);
            check(session.SelectionWindow!.Region == all && session.Screens.SelectMany(s => Toolbars(session.WindowOf(s)!)).Count() == 1, "all screens are selected at once");
            var picture = session.SelectionWindow.Compose(); Write(picture, "7-all-output");
            check(picture.PixelWidth == all.Width && picture.PixelHeight == all.Height, "the picture of all screens has their physical size");
            session.SetMode(CaptureMode.Recording); await Save("8-all-recording");
            check(session.Screens.SelectMany(s => Find<Button>(session.WindowOf(s)!)).Count(b => Equals(b.Content, "Quay") && b.IsVisible) == 1, "recording is offered once for all screens");
            session.SetMode(CaptureMode.Scrolling); await Save("9-all-scrolling");
            check(session.Screens.SelectMany(s => Find<TextBlock>(session.WindowOf(s)!)).Any(t => t.IsVisible && t.Text.StartsWith("Chụp cuộn chỉ làm việc trong một màn hình", StringComparison.Ordinal)), "scrolling capture explains that it needs one screen");
        }
        finally { session.Dispose(); }

        var source = AllScreensSource.From(sources.GetScreens())!;
        var editor = new RegionEditorWindow(source, new(seam - 500, y, 1000, 400));
        editor.Show(); await Settle(); await SaveWindow(editor, source.Bounds, "10-editor");
        editor.HandleEditorKey(System.Windows.Input.Key.Right, System.Windows.Input.ModifierKeys.Shift);
        check(editor.CurrentRegion == new PixelRect(seam - 490, y, 1000, 400), "the region editor covers all screens"); editor.Cancel();
        var border = new RecordingBorderWindow(source.Bounds, "Đang quay · " + source.Label, dpi: source.Dpi);
        border.Show(); await Settle(); await SaveWindow(border, source.Bounds, "11-border"); border.Close();
        await shell.StartRegionRecording(source, new(seam - 500, y, 1000, 400), new());
        using (new RegionRecordingWindows(shell))
        {
            await Settle();
            await SaveWindow(System.Windows.Application.Current.Windows.OfType<Window>().Single(w => w.Title == "Ngoài vùng quay"), source.Bounds, "12-recording");
        }
        await shell.StopCommand.ExecuteAsync();

        async Task Settle() { await Task.Delay(120); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
        async Task Save(string name)
        {
            await Settle();
            var union = DesktopArea.Union(session.Screens); var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                foreach (var screen in session.Screens)
                    dc.DrawImage(Render((FrameworkElement)session.WindowOf(screen)!.Content, screen), new(screen.X - union.X, screen.Y - union.Y, screen.Width, screen.Height));
            var joined = new RenderTargetBitmap(union.Width, union.Height, 96, 96, PixelFormats.Pbgra32); joined.Render(visual); Write(joined, name);
        }
        Task SaveWindow(Window window, PixelRect bounds, string name) { Write(Render((FrameworkElement)window.Content, bounds), name); return Task.CompletedTask; }
        void Write(BitmapSource image, string name)
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(output, "screens-" + name + ".png")); encoder.Save(file);
        }
    }
    private static IEnumerable<CaptureAnnotationToolbar> Toolbars(Window window) => Find<CaptureAnnotationToolbar>(window).Where(t => t.IsVisible);
    private static BitmapSource Render(FrameworkElement root, PixelRect pixels)
    {
        var image = new RenderTargetBitmap(pixels.Width, pixels.Height, 96 * pixels.Width / root.ActualWidth, 96 * pixels.Height / root.ActualHeight, PixelFormats.Pbgra32);
        image.Render(root); return image;
    }
    /// <summary>Every 100 px of the desktop is labelled, so a shift between two screens is visible.</summary>
    private static BitmapSource Grid(PixelRect screen)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(screen.X < 0 ? Brushes.MidnightBlue : Brushes.DarkOliveGreen, null, new(0, 0, screen.Width, screen.Height));
            dc.PushTransform(new TranslateTransform(-screen.X, -screen.Y));
            for (int x = screen.X / 100 * 100; x < screen.Right; x += 100) dc.DrawLine(new Pen(Brushes.Gray, 1), new(x, screen.Y), new(x, screen.Bottom));
            for (int y = screen.Y / 100 * 100; y < screen.Bottom; y += 100)
            {
                dc.DrawLine(new Pen(Brushes.Gray, 1), new(screen.X, y), new(screen.Right, y));
                for (int x = screen.X / 100 * 100; x < screen.Right; x += 200)
                    dc.DrawText(new($"{x},{y}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new("Segoe UI"), 14, Brushes.White, 1), new(x + 4, y + 2));
            }
        }
        var image = new RenderTargetBitmap(screen.Width, screen.Height, 96, 96, PixelFormats.Pbgra32); image.Render(visual);
        var still = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0); still.Freeze(); return still;
    }
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); if (child is T found) yield return found;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }
}
