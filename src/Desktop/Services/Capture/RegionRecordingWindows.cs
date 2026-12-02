using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Live overlays have no frozen desktop image. They never receive input outside the toolbar.</summary>
internal sealed class RegionRecordingWindows : IDisposable
{
    private readonly Window scrim, controls;
    private readonly MainViewModel shell;
    private readonly PixelRect screen;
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
        var monitor = monitors.FirstOrDefault(m => m.Bounds == screen) ?? throw new InvalidOperationException(CaptureDisplayWatch.ChangedMessage);
        double scale = monitor.DpiX / 96d;
        scrim = Create("Ngoài vùng quay", screen, true);
        placement = CaptureRecordingLayout.Controls(screen, region, (int)Math.Ceiling(440 * scale), (int)Math.Ceiling(90 * scale), (int)Math.Ceiling(8 * scale));
        controls = Create("Điều khiển quay vùng", placement, false);
        var body = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var grip = new TextBlock { Text = "⋮⋮", FontSize = 23, Cursor = Cursors.SizeAll, Padding = new(8), ToolTip = "Kéo để di chuyển" };
        grip.MouseLeftButtonDown += (_, e) => { if (NativeMethods.GetCursorPos(out var p)) { drag = p; grip.CaptureMouse(); } e.Handled = true; };
        grip.MouseMove += (_, e) =>
        {
            if (drag is not { } old || e.LeftButton != MouseButtonState.Pressed || !NativeMethods.GetCursorPos(out var p)) return;
            placement = placement with { X = Math.Clamp(placement.X + p.X - old.X, screen.X, screen.Right - placement.Width),
                Y = Math.Clamp(placement.Y + p.Y - old.Y, screen.Y, screen.Bottom - placement.Height) };
            drag = p; Place(controls, placement);
        };
        grip.MouseLeftButtonUp += (_, _) => { drag = null; grip.ReleaseMouseCapture(); };
        body.Children.Add(grip);
        var pause = new Wpf.Ui.Controls.Button { Command = shell.PauseCommand, Padding = new(12, 6, 12, 6) };
        pause.SetBinding(ContentControl.ContentProperty, new Binding(nameof(shell.PauseLabel)) { Source = shell }); body.Children.Add(pause);
        var time = new TextBlock { FontFamily = new("Consolas"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 12, 0) };
        time.SetBinding(TextBlock.TextProperty, new Binding(nameof(shell.CaptureDuration)) { Source = shell }); body.Children.Add(time);
        body.Children.Add(new Wpf.Ui.Controls.Button { Content = "Dừng", Command = shell.StopCommand, Background = Brushes.Firebrick, Foreground = Brushes.White, Padding = new(14, 6, 14, 6), Margin = new(0, 0, 8, 0) });
        var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; column.Children.Add(body);
        var meters = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        meters.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(shell.AudioMeterAvailable)) { Source = shell, Converter = new BooleanToVisibilityConverter() });
        AddMeter(nameof(shell.SystemAudioLevel), nameof(shell.SystemAudioMeterLabel));
        AddMeter(nameof(shell.MicrophoneLevel), nameof(shell.MicrophoneMeterLabel));
        column.Children.Add(meters);
        void AddMeter(string level, string label)
        {
            var panel = new StackPanel { Width = 150, Margin = new(6, 0, 6, 2) };
            var text = new TextBlock { FontSize = 10 };
            text.SetBinding(TextBlock.TextProperty, new Binding(label) { Source = shell });
            var bar = new ProgressBar { Maximum = 100, Height = 3, Foreground = Brushes.LightGreen };
            bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new Binding(level) { Source = shell, Mode = BindingMode.OneWay });
            bar.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(label) { Source = shell });
            panel.Children.Add(text); panel.Children.Add(bar); meters.Children.Add(panel);
        }
        var warning = new TextBlock { Foreground = Brushes.Gold, FontSize = 11, Margin = new(10, 2, 10, 4),
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 410 };
        warning.SetBinding(TextBlock.TextProperty, new Binding(nameof(shell.PlatformNotice)) { Source = shell });
        warning.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(shell.PlatformNotice)) { Source = shell });
        warning.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(shell.HasPlatformNotice)) { Source = shell, Converter = new BooleanToVisibilityConverter() });
        column.Children.Add(warning);
        var border = new Border { Background = new SolidColorBrush(Color.FromRgb(31, 34, 40)), CornerRadius = new(8), Child = column };
        TextBlock.SetForeground(border, Brushes.White); controls.Content = border;
        displays = new(monitors, () =>
        {
            Dispose();
            shell.AddPlatformNotice("DPI hoặc bố cục màn hình đã đổi; lớp điều khiển quay đã đóng. Dùng Ctrl+Alt+R để dừng.");
        });
        try { scrim.Show(); controls.Show(); }
        catch { Dispose(); throw; }
    }
    private Window Create(string title, PixelRect rectangle, bool clickThrough)
    {
        var window = new Window { Title = title, Width = rectangle.Width, Height = rectangle.Height, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Opacity = 0 };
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
    public void Dispose() { if (disposed) return; disposed = true; displays.Dispose(); controls.Close(); scrim.Close(); }
}
