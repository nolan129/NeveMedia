using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Live overlays have no frozen desktop image. They never receive input outside the toolbar.</summary>
internal sealed class RegionRecordingWindows : IDisposable
{
    private readonly Window scrim, controls;
    private readonly MainViewModel shell;
    private readonly PixelRect screen, area;
    private readonly double scale;
    private PixelRect placement;
    private NativeMethods.Point? drag;
    private bool disposed;
    private readonly CaptureDisplayWatch displays;
    private readonly PixelRect region;
    public RegionRecordingWindows(MainViewModel shell)
    {
        this.shell = shell;
        var request = shell.ActiveRequest ?? throw new InvalidOperationException("Chưa có vùng quay.");
        screen = request.Source.Bounds;
        region = request.Region!.Value;
        var monitors = DesktopSnapshot.GetMonitors();
        var bounds = monitors.Select(m => m.Bounds).ToArray();
        if (request.Source.IsAllScreens ? DesktopArea.Union(bounds) != screen : !bounds.Contains(screen))
            throw new InvalidOperationException(CaptureDisplayWatch.ChangedMessage);
        area = RecordingBar.WorkArea(region);
        scale = (monitors.FirstOrDefault(m => CaptureGeometry.Contains(m.Bounds, new(area.X, area.Y))) ?? monitors[0]).DpiX / 96d;
        scrim = Create("Ngoài vùng quay", screen, true);
        placement = CaptureRecordingLayout.Controls(area, Pixels(RecordingBar.RegionWidth), Pixels(RecordingBar.Height(shell)), Pixels(RecordingBar.Margin));
        controls = Create("Điều khiển quay vùng", placement, false);
        controls.Content = RecordingBar.CreateRegionBar(shell, out var grip);
        grip.MouseLeftButtonDown += (_, e) => { if (NativeMethods.GetCursorPos(out var p)) { drag = p; grip.CaptureMouse(); } e.Handled = true; };
        grip.MouseMove += (_, e) =>
        {
            if (drag is not { } old || e.LeftButton != MouseButtonState.Pressed || !NativeMethods.GetCursorPos(out var p)) return;
            placement = CaptureRecordingLayout.Clamp(area, placement with { X = placement.X + p.X - old.X, Y = placement.Y + p.Y - old.Y });
            drag = p; Place(controls, placement);
        };
        grip.MouseLeftButtonUp += (_, _) => { drag = null; grip.ReleaseMouseCapture(); };
        shell.PropertyChanged += ShellChanged;
        displays = new(monitors, () =>
        {
            Dispose();
            shell.AddPlatformNotice("DPI hoặc bố cục màn hình đã đổi; lớp điều khiển quay đã đóng. Dùng Ctrl+Alt+R để dừng.");
        });
        try { scrim.Show(); controls.Show(); }
        catch { Dispose(); throw; }
    }
    private int Pixels(double dip) => (int)Math.Ceiling(dip * scale);
    private void ShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(shell.HasPlatformNotice)) return;
        controls.Dispatcher.BeginInvoke(() =>
        {
            if (disposed) return;
            placement = CaptureRecordingLayout.Clamp(area, placement with { Height = Math.Min(Pixels(RecordingBar.Height(shell)), area.Height) });
            try { Place(controls, placement); }
            catch (Exception error) { Dispose(); shell.AddPlatformNotice("Đã đóng lớp điều khiển quay: " + error.Message); }
        });
    }
    private Window Create(string title, PixelRect rectangle, bool clickThrough)
    {
        var window = new Window { Title = title, Width = rectangle.Width, Height = rectangle.Height, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Opacity = 0,
            MinWidth = 0, MinHeight = 0 }; // WPF-UI's implicit Window style forces at least 460x320
        window.SourceInitialized += (_, _) =>
        {
            nint h = new WindowInteropHelper(window).Handle;
            long style = NativeMethods.GetWindowLongPtr(h, -20).ToInt64();
            NativeMethods.SetWindowLongPtr(h, -20, new(style | 0x08000000L | 0x80L | (clickThrough ? 0x20L : 0)));
            if (!NativeMethods.SetWindowDisplayAffinity(h, 0x11) || !NativeMethods.GetWindowDisplayAffinity(h, out uint a) || a != 0x11)
                shell.AddPlatformNotice("Không ẩn được lớp điều khiển khỏi video; lớp này đã được ẩn. Dùng Ctrl+Alt+R để dừng.");
            else window.Opacity = 1;
            HwndSource.FromHwnd(h)!.AddHook((nint hwnd, int message, nint w, nint l, ref bool handled) =>
            { if (message == 0x21) { handled = true; return 3; } return 0; });
            Place(window, rectangle);
        };
        window.Loaded += (_, _) => SafePlace();
        window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(SafePlace);
        return window;
        void SafePlace()
        {
            if (disposed) return;
            try { Place(window, ReferenceEquals(window, controls) ? placement : rectangle); }
            catch (Exception error) { Dispose(); shell.AddPlatformNotice("Đã đóng lớp điều khiển quay: " + error.Message); }
        }
    }
    private void Place(Window window, PixelRect rect)
    {
        CaptureWindowPlacement.Place(window, rect);
        if (ReferenceEquals(window, scrim)) UpdateScrim();
    }
    private void UpdateScrim()
    {
        var dpi = VisualTreeHelper.GetDpi(scrim);
        var outer = new RectangleGeometry(new(0, 0, screen.Width / dpi.DpiScaleX, screen.Height / dpi.DpiScaleY));
        var inner = new RectangleGeometry(CaptureDpiLayout.LocalRect(screen, region, dpi.DpiScaleX, dpi.DpiScaleY));
        scrim.Content = new System.Windows.Shapes.Path { Fill = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)),
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, outer, inner), IsHitTestVisible = false };
    }
    public void Dispose() { if (disposed) return; disposed = true; shell.PropertyChanged -= ShellChanged; displays.Dispose(); controls.Close(); scrim.Close(); }
}
