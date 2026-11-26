using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace NeveMedia.Desktop.Services;

/// <summary>
/// Click-through, non-activating, topmost frame around what is being recorded (monitor / region / window).
/// It is excluded from capture (WDA_EXCLUDEFROMCAPTURE); when that is unavailable the frame is drawn OUTSIDE the recorded rectangle instead.
/// </summary>
internal sealed class RecordingBorderWindow : Window
{
    private readonly Border frame = new() { BorderThickness = new(3), Background = Brushes.Transparent, IsHitTestVisible = false };
    private readonly TextBlock label = new() { Foreground = Brushes.White, FontSize = 12, Margin = new(8, 2, 8, 2) };
    private readonly Border tag = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new(0, 0, 6, 0) };
    private readonly nint windowTarget;
    private readonly DispatcherTimer? follow;
    private PixelRect rect; private bool excluded; private bool closed;
    private readonly string recordingText;
    internal PixelRect Rectangle => rect;
    internal Color FrameColor => ((SolidColorBrush)frame.BorderBrush).Color;

    public RecordingBorderWindow(PixelRect rectangle, string text, nint windowHandle = 0, uint dpi = 96)
    {
        rect = rectangle; windowTarget = windowHandle; label.Text = recordingText = text;
        Width = rectangle.Width / RegionGeometry.ScaleOf(dpi); Height = rectangle.Height / RegionGeometry.ScaleOf(dpi);
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
        tag.Child = label; var grid = new Grid(); grid.Children.Add(frame); grid.Children.Add(tag); Content = grid;
        SetPaused(false);
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLongPtr(h, -20).ToInt64();
            NativeMethods.SetWindowLongPtr(h, -20, new(ex | 0x80000L | 0x20L | 0x80L | 0x08000000L)); // LAYERED|TRANSPARENT|TOOLWINDOW|NOACTIVATE
            excluded = NativeMethods.SetWindowDisplayAffinity(h, 0x11) && NativeMethods.GetWindowDisplayAffinity(h, out uint a) && a == 0x11;
            Place();
        };
        Loaded += (_, _) => Place();
        Closed += (_, _) => closed = true;
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!closed) Place(); }));
        if (windowHandle != 0)
        {
            follow = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            follow.Tick += (_, _) => Follow();
            Loaded += (_, _) => follow.Start();
            Closed += (_, _) => follow.Stop();
        }
    }

    public bool ExcludedFromCapture => excluded;

    public void SetPaused(bool value)
    {
        var color = value ? Color.FromRgb(0xF5, 0xA6, 0x23) : Color.FromRgb(0xE5, 0x39, 0x35);
        var brush = new SolidColorBrush(color); brush.Freeze();
        frame.BorderBrush = brush; tag.Background = brush;
        label.Text = value ? recordingText.Replace("Đang quay", "Tạm dừng") : recordingText;
    }

    public void Update(PixelRect value) { rect = value; Place(); }

    private void Follow()
    {
        if (!NativeMethods.GetWindowRect(windowTarget, out var r) || NativeMethods.IsIconic(windowTarget)) { Visibility = Visibility.Hidden; return; }
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        var next = new PixelRect(r.Left, r.Top, Math.Max(2, r.Right - r.Left), Math.Max(2, r.Bottom - r.Top));
        if (next != rect) Update(next);
    }

    private void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int pad = excluded ? 0 : (int)Math.Ceiling(3 * scale);
        frame.BorderThickness = new(excluded ? 3 : pad / scale);
        tag.Visibility = excluded ? Visibility.Visible : Visibility.Collapsed;
        Width = (rect.Width + 2 * pad) / scale; Height = (rect.Height + 2 * pad) / scale;
        NativeMethods.SetWindowPos(h, new(-1), rect.X - pad, rect.Y - pad, rect.Width + 2 * pad, rect.Height + 2 * pad, 0x0010 | 0x0040);
    }
}
