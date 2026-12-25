using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.ComponentModel;
using System.Windows.Shapes;

namespace NeveMedia.Desktop.Services;

// Overlay interaction and physical-pixel interop stay outside views/view models.
public sealed class RecordingOverlays : IRecordingOverlays
{
    internal static PixelRect PrimaryScreen()
    {
        var monitors = Capture.DesktopSnapshot.GetMonitors();
        return (monitors.FirstOrDefault(m => m.Bounds is { X: 0, Y: 0 }) ?? monitors[0]).Bounds;
    }
    private static Window CreateWindow(CaptureSource monitor)
    {
        Window window = new()
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = (Brush)System.Windows.Application.Current.FindResource("SelectionScrimBrush"),
            Topmost = true, ShowInTaskbar = false, Title = UiText.Get("Region"),
            Width = monitor.Bounds.Width, Height = monitor.Bounds.Height
        };
        window.SourceInitialized += (_, _) =>
        {
            var rect = monitor.Bounds;
            if (!NativeMethods.SetWindowPos(new WindowInteropHelper(window).Handle, new(-1), rect.X, rect.Y, rect.Width, rect.Height, 0x0040))
                throw new Win32Exception();
        };
        return window;
    }

    public async Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = CreateWindow(monitor);
        Canvas canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
        TextBlock label = new() { Text = UiText.Get("RegionHint"), FontSize = (double)System.Windows.Application.Current.FindResource("OverlayLabelSize"), Background = (Brush)System.Windows.Application.Current.FindResource("PanelBrush"), Padding = new(12), TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        Canvas.SetLeft(label, 24); Canvas.SetTop(label, 24);
        Rectangle selection = new() { Stroke = (Brush)System.Windows.Application.Current.FindResource("AccentBrush"), StrokeThickness = 2, Fill = (Brush)System.Windows.Application.Current.FindResource("SelectionFillBrush") };
        canvas.Children.Add(selection); canvas.Children.Add(label); window.Content = canvas;
        PixelRect? result = null;
        bool committed = false, closed = false;
        NativeMethods.Point? start = null;
        TaskCompletionSource<PixelRect?> completion = new();
        void Update()
        {
            if (start is not { } anchor || !NativeMethods.GetCursorPos(out var end)) return;
            result = RecordingMath.NormalizeRegion(monitor.Bounds, anchor.X, anchor.Y, end.X, end.Y);
            if (result is not { } rect) { selection.Width = selection.Height = 0; return; }
            var first = window.PointFromScreen(new(rect.X, rect.Y));
            var last = window.PointFromScreen(new(rect.Right, rect.Bottom));
            Canvas.SetLeft(selection, first.X); Canvas.SetTop(selection, first.Y);
            selection.Width = last.X - first.X; selection.Height = last.Y - first.Y;
            label.Text = UiText.Format("RegionDimensions", rect.Width, rect.Height, rect.X, rect.Y);
        }
        canvas.MouseLeftButtonDown += (_, e) => { if (NativeMethods.GetCursorPos(out var point)) { start = point; canvas.CaptureMouse(); } e.Handled = true; };
        canvas.MouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) Update(); };
        canvas.MouseLeftButtonUp += (_, e) => { Update(); start = null; canvas.ReleaseMouseCapture(); if (result is not null) { committed = true; window.Close(); } e.Handled = true; };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape && window.IsActive) { result = null; window.Close(); e.Handled = true; } };
        window.Closed += (_, _) => { closed = true; canvas.ReleaseMouseCapture(); completion.TrySetResult(committed ? result : null); };
        using var registration = cancellationToken.Register(() => window.Dispatcher.BeginInvoke(() => { if (!closed) { committed = false; window.Close(); } }));
        try { window.Show(); window.Activate(); canvas.Focus(); return await completion.Task; }
        finally { if (!closed) window.Close(); }
    }

    public async Task<RegionEdit?> EditRegion(CaptureSource monitor, PixelRect? initial, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var editor = new RegionEditorWindow(monitor, initial);
        using var registration = cancellationToken.Register(() => editor.Dispatcher.BeginInvoke(editor.Cancel));
        editor.Show(); editor.Activate();
        return await editor.Result;
    }

    public async Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken cancellationToken)
    {
        if (seconds == 0) return !cancellationToken.IsCancellationRequested;
        if (seconds is not (3 or 5)) throw new ArgumentOutOfRangeException(nameof(seconds));
        // Over all screens the number would sit on the seam between two of them.
        var window = CreateWindow(monitor.IsAllScreens ? monitor with { Bounds = PrimaryScreen() } : monitor);
        TextBlock count = new() { FontSize = (double)System.Windows.Application.Current.FindResource("CountdownSize"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        StackPanel panel = new() { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(count);
        panel.Children.Add(new TextBlock { Text = UiText.Get("CountdownHint"), TextAlignment = TextAlignment.Center, FontSize = (double)System.Windows.Application.Current.FindResource("OverlayLabelSize") });
        window.Content = panel;
        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape && window.IsActive) { canceled.Cancel(); e.Handled = true; } };
        window.Closed += (_, _) => canceled.Cancel();
        bool finished = false;
        try
        {
            window.Show(); window.Activate();
            for (int i = seconds; i > 0; i--) { count.Text = i.ToString(); await Task.Delay(1000, canceled.Token); }
            finished = true;
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        finally { window.Close(); }
        return finished;
    }
}
