using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Services;

/// <summary>
/// Click-through, non-activating, topmost frame around what is being recorded (monitor / region / window).
/// It is excluded from capture (WDA_EXCLUDEFROMCAPTURE); when that is unavailable the frame is drawn OUTSIDE the recorded rectangle instead.
/// </summary>
internal sealed class RecordingBorderWindow : Window
{
    private readonly Border frame = new() { BorderThickness = new(3), Background = Brushes.Transparent, IsHitTestVisible = false };
    private readonly Canvas pieces = new() { IsHitTestVisible = false }; // one outline per monitor when several are recorded
    private readonly TextBlock label = new() { Foreground = Brushes.White, FontSize = 12, Margin = new(8, 2, 8, 2) };
    private readonly Border tag = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new(0, 0, 6, 0) };
    private readonly nint windowTarget;
    private readonly DispatcherTimer? follow;
    private PixelRect rect; private bool excluded; private bool closed;
    private bool placeQueued;
    private readonly string recordingText;
    internal PixelRect Rectangle => rect;
    internal Color FrameColor => ((SolidColorBrush)frame.BorderBrush).Color;

    public RecordingBorderWindow(PixelRect rectangle, string text, nint windowHandle = 0, uint dpi = 96)
    {
        rect = rectangle; windowTarget = windowHandle; label.Text = recordingText = text;
        Width = rectangle.Width / RegionGeometry.ScaleOf(dpi); Height = rectangle.Height / RegionGeometry.ScaleOf(dpi);
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
        tag.Child = label; var grid = new Grid(); grid.Children.Add(frame); grid.Children.Add(pieces); grid.Children.Add(tag); Content = grid;
        SetPaused(false);
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLongPtr(h, -20).ToInt64();
            NativeMethods.SetWindowLongPtr(h, -20, new(ex | 0x80000L | 0x20L | 0x80L | 0x08000000L)); // LAYERED|TRANSPARENT|TOOLWINDOW|NOACTIVATE
            excluded = NativeMethods.SetWindowDisplayAffinity(h, 0x11) && NativeMethods.GetWindowDisplayAffinity(h, out uint a) && a == 0x11;
            Place();
        };
        Loaded += (_, _) => SafePlace();
        Closed += (_, _) => closed = true;
        DpiChanged += (_, _) =>
        {
            if (closed || placeQueued) return;
            placeQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { placeQueued = false; SafePlace(); }));
        };
        if (windowHandle != 0)
        {
            follow = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            follow.Tick += (_, _) => Follow();
            Loaded += (_, _) => { if (!closed) follow.Start(); };
            Closed += (_, _) => follow.Stop();
        }
    }

    public bool ExcludedFromCapture => excluded;

    public new void Show()
    {
        using var scope = new CaptureNative.PhysicalDpiScope();
        base.Show();
    }

    public void SetPaused(bool value)
    {
        var color = value ? Color.FromRgb(0xF5, 0xA6, 0x23) : Color.FromRgb(0xE5, 0x39, 0x35);
        var brush = new SolidColorBrush(color); brush.Freeze();
        frame.BorderBrush = brush; tag.Background = brush;
        foreach (var piece in pieces.Children.OfType<Border>()) piece.BorderBrush = brush;
        label.Text = value ? recordingText.Replace("Đang quay", "Tạm dừng") : recordingText;
    }

    public void Update(PixelRect value) { if (closed) return; rect = value; SafePlace(); }

    private void Follow()
    {
        if (closed) return;
        try
        {
            using var scope = new CaptureNative.PhysicalDpiScope();
            if (!NativeMethods.GetWindowRect(windowTarget, out var r) || NativeMethods.IsIconic(windowTarget)) { Visibility = Visibility.Hidden; return; }
            var next = new PixelRect(r.Left, r.Top, Math.Max(2, r.Right - r.Left), Math.Max(2, r.Bottom - r.Top));
            bool hidden = Visibility != Visibility.Visible;
            if (next != rect) Update(next);
            else if (hidden) SafePlace();
            if (!closed && hidden) Visibility = Visibility.Visible;
        }
        catch (Exception error) { Fail(error); }
    }

    private void SafePlace()
    {
        if (closed) return;
        try { Place(); }
        catch (Exception error) { Fail(error); }
    }

    private void Fail(Exception error)
    {
        Trace.WriteLine("Recording border closed: " + error);
        follow?.Stop();
        try { Close(); }
        catch (Exception cleanupError) { Trace.WriteLine("Recording border cleanup failed: " + cleanupError); }
    }

    private void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        var displays = RecordingBorderLayout.Displays();
        var monitor = RecordingBorderLayout.Destination(rect, displays)
            ?? throw new InvalidOperationException("Không tìm thấy màn hình chứa viền quay.");
        var bounds = RecordingBorderLayout.FrameBounds(rect, excluded, monitor.DpiX / 96d, monitor.DpiY / 96d);
        // Placement moves the HWND before reading WPF's DPI and reasserts these physical bounds.
        CaptureWindowPlacement.Place(this, bounds);
        var dpi = VisualTreeHelper.GetDpi(this);
        frame.BorderThickness = excluded ? new(3) : new((rect.X - bounds.X) / dpi.DpiScaleX, (rect.Y - bounds.Y) / dpi.DpiScaleY,
            (bounds.Right - rect.Right) / dpi.DpiScaleX, (bounds.Bottom - rect.Bottom) / dpi.DpiScaleY);
        tag.Visibility = excluded ? Visibility.Visible : Visibility.Collapsed;
        ShowPieces(excluded ? DesktopArea.Parts(displays.Select(m => m.Bounds).ToArray(), rect) : [], monitor.Bounds, dpi);
    }

    /// <summary>The bounding frame of several monitors partly lies where there is none, so outline what each monitor shows.</summary>
    private void ShowPieces(IReadOnlyList<PixelRect> parts, PixelRect main, DpiScale dpi)
    {
        pieces.Children.Clear();
        bool several = parts.Count > 1;
        frame.Visibility = several ? Visibility.Hidden : Visibility.Visible;
        tag.Margin = default;
        if (!several) return;
        foreach (var part in parts)
        {
            var place = CaptureDpiLayout.LocalRect(rect, part, dpi.DpiScaleX, dpi.DpiScaleY);
            var (left, top, right, bottom) = DesktopArea.OuterEdges(part, parts);
            var outline = new Border { Width = place.Width, Height = place.Height, BorderBrush = frame.BorderBrush,
                BorderThickness = new(left ? 3 : 0, top ? 3 : 0, right ? 3 : 0, bottom ? 3 : 0) };
            Canvas.SetLeft(outline, place.X); Canvas.SetTop(outline, place.Y); pieces.Children.Add(outline);
            if (CaptureGeometry.Intersect(part, main) is not null) tag.Margin = new(place.X, place.Y, 0, 0);
        }
    }
}
