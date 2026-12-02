using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Desktop.Verification;

internal static class OverlayVerification
{
    internal static async Task Run(string output, MainViewModel shell, bool render, Action<bool, string> check)
    {
        check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "overlay checks run on STA");
        var source = new CaptureSource("monitor-a", "Fake secondary", CaptureKind.Screen, new(-1920, -200, 1920, 1080), 120, @"\\.\DISPLAY2");
        var initial = new PixelRect(-1700, -100, 640, 360);
        // A fresh database per run; never read or change the user's settings.
        string database = Path.Combine(output, "overlay-settings-" + Guid.NewGuid().ToString("N") + ".sqlite");
        using (var store = new SqliteArtifactStore(database))
        {
            var settings = new SettingsViewModel(shell, overlayStore: store);
            await settings.InitializeAsync();
            check(settings.ShowRecordingBorder, "fresh settings default border on");
            settings.ShowRecordingBorder = false;
            settings.RememberRegion(source, initial);
            settings.RememberRegion(source with { Id = "monitor-b", NativeTarget = "other-device" }, new(-900, 50, 320, 200));
            await settings.FlushAsync();
        }
        using (var store = new SqliteArtifactStore(database))
        {
            var settings = new SettingsViewModel(shell, overlayStore: store);
            await settings.InitializeAsync();
            check(!settings.ShowRecordingBorder && settings.RegionFor(source) == initial, "border and region survive database reopen");
            check(settings.RegionFor(source with { Id = "changed-guid" }) == initial, "region identity prefers stable device name");
            var smaller = source with { Bounds = new(-1000, 0, 1000, 700) };
            check(settings.RegionFor(smaller) == RegionGeometry.Restore(smaller.Bounds, initial), "restored region clamps after monitor resize");
            check(settings.RegionFor(source with { NativeTarget = "unplugged" }) is null, "unmatched monitor cannot inherit remembered region");
            settings.KeepRegionsFor([source]);
            await settings.FlushAsync();
            var saved = await OverlayPreferences.Load(store);
            check(saved.Regions is { Length: 1 } && saved.Regions[0].MonitorBounds == source.Bounds, "disconnected monitor discarded and saved monitor dimensions retained");
            settings.ShowRecordingBorder = true; settings.ShowRecordingBorder = false; settings.ShowRecordingBorder = true;
            await settings.FlushAsync();
            check((await OverlayPreferences.Load(store)).ShowBorder, "rapid border toggles persist in order");
            await store.ExecuteAsync(s => { s.SetSetting(OverlayPreferences.SettingKey, "{broken"); return Task.FromResult(true); });
            check((await OverlayPreferences.Load(store)).ShowBorder, "invalid overlay settings fall back to safe defaults");
        }

        int baseline = System.Windows.Application.Current.Windows.Count;
        foreach (uint dpi in new uint[] { 120, 144 })
        {
            var monitor = source with { Dpi = dpi };
            var editor = new RegionEditorWindow(monitor, initial);
            try
            {
                check(editor.CurrentRegion == initial, $"editor initializes negative pixel coordinates at {dpi} DPI");
                var root = (FrameworkElement)editor.Content;
                var size = new Size(monitor.Bounds.Width / RegionGeometry.ScaleOf(dpi), monitor.Bounds.Height / RegionGeometry.ScaleOf(dpi));
                root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                var selection = Descendants(root).OfType<System.Windows.Shapes.Rectangle>().First();
                check(Math.Abs(Canvas.GetLeft(selection) - (initial.X - monitor.Bounds.X) / RegionGeometry.ScaleOf(dpi)) < .001,
                    $"editor selection uses physical to DIP transform at {dpi} DPI");
                if (render) Save(root, size, Path.Combine(output, $"region-editor-{dpi}.png"));
                var boxes = Descendants(root).OfType<TextBox>().ToDictionary(b => (string)b.ToolTip);
                boxes["W"].Text = "99999"; boxes["H"].Text = "3"; boxes["X"].Text = "-9999"; boxes["Y"].Text = "9999";
                editor.ApplyBoxes();
                var fit = RegionGeometry.Fit(monitor.Bounds, new(-9999, 9999, 99999, 3));
                check(editor.CurrentRegion == fit, $"numeric W H X Y fit and clamp at {dpi} DPI");
                boxes["W"].Text = "-20"; editor.ApplyBoxes();
                check(editor.CurrentRegion == fit && boxes["W"].Text == fit.Width.ToString(), "negative width rejected and restored");
                boxes["X"].Text = "abc"; editor.ApplyBoxes();
                check(editor.CurrentRegion == fit && boxes["X"].Text == fit.X.ToString(), "invalid coordinate rejected and restored");
                boxes["W"].Text = "640"; boxes["H"].Text = "360"; boxes["X"].Text = "-1700"; boxes["Y"].Text = "-100"; editor.ApplyBoxes();
                editor.HandleEditorKey(Key.Right); editor.HandleEditorKey(Key.Down, ModifierKeys.Shift);
                var moved = initial with { X = initial.X + 1, Y = initial.Y + 10 };
                check(editor.CurrentRegion == moved, "arrow and shift arrow move in physical pixels");
                editor.HandleEditorKey(Key.Left, editingText: true);
                check(editor.CurrentRegion?.X == initial.X + 1, "arrow inside numeric field preserves region");
                check(editor.PxDelta(.5 / RegionGeometry.ScaleOf(dpi)) == 1 && editor.PxDelta(-.5 / RegionGeometry.ScaleOf(dpi)) == -1,
                    "drag midpoint rounds symmetrically from total anchor delta");
                editor.Finish(dpi == 144);
                check(await editor.Result == new RegionEdit(moved, dpi == 144), "done and start return exact RegionEdit");
                editor.Cancel(); editor.Close();
            }
            finally { editor.Cancel(); }
        }
        foreach (var mode in new[] { "escape", "cancel", "close" })
        {
            var editor = new RegionEditorWindow(source, initial);
            if (mode == "escape") editor.HandleEditorKey(Key.Escape);
            else if (mode == "cancel") editor.Cancel();
            else editor.Close();
            editor.Cancel(); editor.Finish(true);
            check(await editor.Result is null, $"editor {mode} then repeated cancel returns null");
        }
        check(!RegionEditorWindow.ValidNumberText("--1", true) && !RegionEditorWindow.ValidNumberText("1a", true) &&
            !RegionEditorWindow.ValidNumberText("-2", false) && RegionEditorWindow.ValidNumberText("-20000", true), "numeric input validates sign digits and negative monitor origins");
        check(System.Windows.Application.Current.Windows.Count == baseline, "unshown editors do not leak WPF windows");
        foreach (uint dpi in new uint[] { 120, 144 })
        foreach (var kind in new[] { CaptureKind.Region, CaptureKind.Window, CaptureKind.Screen })
        {
            var monitor = source with { Dpi = dpi, Kind = kind };
            var rect = kind == CaptureKind.Region ? initial : monitor.Bounds;
            var border = new RecordingBorderWindow(rect, "Đang quay · " + kind, dpi: monitor.Dpi);
            try
            {
                var size = new Size(rect.Width / RegionGeometry.ScaleOf(dpi), rect.Height / RegionGeometry.ScaleOf(dpi));
                var root = (FrameworkElement)border.Content;
                root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                check(border.Rectangle == rect && border.Width == size.Width && border.Height == size.Height,
                    $"unshown {kind} border layout at {dpi} DPI with negative monitor origin");
                if (render) Save(root, size, Path.Combine(output, $"recording-border-layout-{kind}-{dpi}.png"));
                border.SetPaused(true);
                check(border.FrameColor == Color.FromRgb(0xF5, 0xA6, 0x23), "unshown paused border changes color");
                if (render && kind == CaptureKind.Region)
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                    var bitmap = Save(root, size, Path.Combine(output, $"recording-border-paused-{dpi}.png"));
                    byte[] pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(1, (int)size.Height / 2, 1, 1), pixel, 4, 0);
                    check(pixel[0] == 0x23 && pixel[1] == 0xA6 && pixel[2] == 0xF5 && pixel[3] == 255, "paused render contains amber border pixels");
                }
            }
            finally { border.Close(); }
        }
        check(System.Windows.Application.Current.Windows.Count == baseline, "unshown borders do not leak WPF windows");
    }

    internal static async Task RenderBorders(string output, Window main, MainViewModel model, Action<bool, string> check)
    {
        int baseline = System.Windows.Application.Current.Windows.Count;
        var realDisplays = RecordingBorderLayout.Displays; uint fakeDpi = 96;
        // The border now follows real monitors (a removed monitor closes it), so model the fake ones explicitly.
        RecordingBorderLayout.Displays = () => [new("border-monitor", new(-1600, -100, 1280, 720), fakeDpi, fakeDpi),
            new("fake-screen", new(-1920, 0, 1920, 1080), 144, 144), new("catch-all", new(-100000, -100000, 200000, 200000), 96, 96)];
        try {
        foreach (uint dpi in new uint[] { 120, 144 })
        foreach (var kind in new[] { CaptureKind.Region, CaptureKind.Window, CaptureKind.Screen })
        {
            fakeDpi = dpi;
            var source = new CaptureSource("border-monitor", "Fake monitor", kind, new(-1600, -100, 1280, 720), dpi, "border-monitor");
            var region = new PixelRect(-1400, 20, 640, 360);
            using var target = kind == CaptureKind.Window ? new NativeTargetWindow() : null;
            if (target is not null) source = source with { NativeTarget = target.Handle.ToString() };
            var expected = kind == CaptureKind.Region ? region : target?.Bounds ?? source.Bounds;
            var request = model.Record.CreateRequest(source, kind == CaptureKind.Region ? region : null);
            using var controller = new RecordingBorderController();
            controller.Show(request);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var border = controller.CurrentWindow!;
            check(border.Rectangle == expected, $"border {kind} uses physical source rectangle with {dpi} DPI metadata");
            var handle = new WindowInteropHelper(border).Handle;
            NativeMethods.GetWindowRect(handle, out var actual);
            check(actual.Left == expected.X && actual.Top == expected.Y && actual.Right == expected.Right && actual.Bottom == expected.Bottom,
                "native border is placed at exact physical coordinates");
            check(border.FrameColor == Color.FromRgb(0xE5, 0x39, 0x35), "recording border is red");
            var root = (FrameworkElement)border.Content;
            root.UpdateLayout();
            Save(root, new Size(root.ActualWidth, root.ActualHeight), Path.Combine(output, $"recording-border-{kind}-{dpi}.png"));
            controller.SetPaused(true);
            check(border.FrameColor == Color.FromRgb(0xF5, 0xA6, 0x23), "paused border changes to amber");
            controller.SetPaused(false);
            check(border.FrameColor == Color.FromRgb(0xE5, 0x39, 0x35), "resume restores red border");
            controller.Hide(); controller.Hide();
            check(controller.CurrentWindow is null && !border.IsVisible && HwndSource.FromHwnd(handle) is null, "hide destroys native border window idempotently");
        }
        check(System.Windows.Application.Current.Windows.Count == baseline, "border controller leaves no windows behind");
        using (var host = new DesktopHost((MainWindow)main, model, new NoInteraction()))
        {
            model.Record.CountdownIndex = 0;
            await model.StartCommand.ExecuteAsync();
            check(model.IsRecordingActive, "live border test starts fake recorder");
            model.Settings.ShowRecordingBorder = false;
            check(!System.Windows.Application.Current.Windows.OfType<RecordingBorderWindow>().Any(), "live toggle off immediately closes border");
            model.Settings.ShowRecordingBorder = true;
            check(System.Windows.Application.Current.Windows.OfType<RecordingBorderWindow>().Count() == 1, "live toggle on immediately shows single border");
            await model.PauseCommand.ExecuteAsync();
            model.Settings.ShowRecordingBorder = false; model.Settings.ShowRecordingBorder = true;
            check(System.Windows.Application.Current.Windows.OfType<RecordingBorderWindow>().Single().FrameColor == Color.FromRgb(0xF5, 0xA6, 0x23),
                "enabling border while paused preserves paused color");
            await model.StopCommand.ExecuteAsync();
            check(!System.Windows.Application.Current.Windows.OfType<RecordingBorderWindow>().Any(), "stopping recording destroys border");
        }
        // SH-05 opens the owned Result window after Stop; it is not an overlay leak.
        if (main is MainWindow { ToolWindows: { } tools })
            foreach (var tool in tools.Windows.Values.ToArray()) tool.Close();
        check(System.Windows.Application.Current.Windows.Count == baseline, "live toggle test releases all overlay windows");
        }
        finally { RecordingBorderLayout.Displays = realDisplays; }
    }

    private sealed class NoInteraction : IUserInteraction
    {
        public bool Confirm(string messageKey) => false;
        public string? ChooseSavePath() => null;
        public void ShowMain() { }
    }
    private sealed class NativeTargetWindow : IDisposable
    {
        private readonly Window window = new() { Width = 640, Height = 360, ShowActivated = false };
        internal nint Handle { get; }
        internal PixelRect Bounds
        {
            get
            {
                NativeMethods.GetWindowRect(Handle, out var r);
                return new(r.Left, r.Top, Math.Max(2, r.Right - r.Left), Math.Max(2, r.Bottom - r.Top));
            }
        }
        internal NativeTargetWindow() { Handle = new WindowInteropHelper(window).EnsureHandle(); }
        public void Dispose() => window.Close();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var item in Descendants(child)) yield return item;
        }
    }
    private static RenderTargetBitmap Save(Visual visual, Size size, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
        return bitmap;
    }
}
