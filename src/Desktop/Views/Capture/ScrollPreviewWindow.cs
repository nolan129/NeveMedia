using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Views.Capture;

/// <summary>Small live chrome. A failed exclusion is fatal, so we never capture our own controls.</summary>
internal sealed class ScrollChromeWindow : Window
{
    private readonly PixelRect rectangle;
    internal event Action<Exception>? Failed;
    internal ScrollChromeWindow(PixelRect rectangle, bool clickThrough)
    {
        this.rectangle = rectangle;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        Width = rectangle.Width; Height = rectangle.Height;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long styles = NativeMethods.GetWindowLongPtr(hwnd, -20).ToInt64();
            long required = 0x08000000L | 0x00080000L | 0x80L | (clickThrough ? 0x20L : 0);
            NativeMethods.SetWindowLongPtr(hwnd, -20, new(styles | required));
            if ((NativeMethods.GetWindowLongPtr(hwnd, -20).ToInt64() & required) != required)
                throw CaptureNative.Error("SetWindowLongPtr(WS_EX_STYLE)");
            if (!NativeMethods.SetWindowDisplayAffinity(hwnd, 0x11) || !NativeMethods.GetWindowDisplayAffinity(hwnd, out uint affinity) || affinity != 0x11)
                throw CaptureNative.Error("WDA_EXCLUDEFROMCAPTURE");
            HwndSource.FromHwnd(hwnd)!.AddHook((nint h, int message, nint w, nint l, ref bool handled) =>
            { if (message == 0x21) { handled = true; return 3; } return 0; }); // MA_NOACTIVATE
            Place();
        };
        Loaded += (_, _) => SafePlace();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (IsVisible) SafePlace(); });
    }
    private void SafePlace()
    {
        try { Place(); }
        catch (Exception error) { Failed?.Invoke(error); }
    }
    private void Place()
    {
        CaptureWindowPlacement.Place(this, rectangle);
    }
}

internal sealed class ScrollPreviewPanel : Border
{
    private readonly Image image = new() { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock height = new() { Foreground = Brushes.White, Margin = new(0, 8, 0, 8) };
    private readonly TextBlock status = new() { Foreground = Brushes.Gold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 8) };
    private readonly ScrollViewer viewer;
    private readonly Button finish, cancel;
    internal event Action? Finish;
    internal event Action? Cancel;
    internal ScrollPreviewPanel(double maximumImageHeight)
    {
        Background = CaptureChrome.Panel; CornerRadius = new(8); Padding = new(12); BorderBrush = Brushes.DimGray; BorderThickness = new(1);
        var dock = new DockPanel();
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom);
        bottom.Children.Add(height); bottom.Children.Add(status);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        finish = new Button { Content = "Xong", Padding = new(14, 6, 14, 6), Margin = new(0, 0, 8, 0) };
        cancel = new Button { Content = "Hủy", Padding = new(14, 6, 14, 6) };
        finish.Click += (_, _) => Finish?.Invoke(); cancel.Click += (_, _) => Cancel?.Invoke();
        row.Children.Add(finish); row.Children.Add(cancel); bottom.Children.Add(row); dock.Children.Add(bottom);
        viewer = new ScrollViewer { Content = image, MaxHeight = maximumImageHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        dock.Children.Add(viewer); Child = dock;
        SetStatus("Đang chuẩn bị…");
    }
    private double glideTarget;
    private bool gliding;
    private long glideTick;
    internal void Update(BitmapSource preview, int pixels)
    {
        image.Source = preview; height.Text = $"Cao: {pixels} px";
        viewer.UpdateLayout();
        // Glide to the new bottom instead of jumping: the preview then moves smoothly while the page is scrolled.
        glideTarget = viewer.ScrollableHeight;
        if (gliding) return;
        gliding = true; glideTick = System.Diagnostics.Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Glide; Unloaded += StopGlide;
    }
    private void Glide(object? sender, EventArgs e)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(glideTick, now).TotalSeconds; glideTick = now;
        double current = viewer.VerticalOffset, delta = glideTarget - current;
        if (Math.Abs(delta) < 0.5) { viewer.ScrollToVerticalOffset(glideTarget); StopGlide(null, null); return; }
        // Frame-rate independent exponential easing (about 90 ms time constant).
        viewer.ScrollToVerticalOffset(current + delta * (1 - Math.Exp(-seconds / 0.09)));
    }
    private void StopGlide(object? sender, RoutedEventArgs? e)
    {
        CompositionTarget.Rendering -= Glide; Unloaded -= StopGlide; gliding = false;
    }
    internal void SetStatus(string text) => status.Text = text;
    internal void SetFinishing() { finish.IsEnabled = cancel.IsEnabled = false; SetStatus("Đang mở ảnh…"); }
}
