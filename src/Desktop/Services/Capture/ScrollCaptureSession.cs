using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using NeveMedia.Desktop.Views.Capture;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>One dispatcher-owned lifetime for the hook, timer, excluded HWNDs and in-flight worker.</summary>
internal sealed class ScrollCaptureSession
{
    // Sample back-to-back while the wheel is moving (capture + stitch already takes tens of ms): many small appends make the
    // live preview grow continuously instead of jumping by a whole wheel notch every ~150 ms.
    private const int SampleIntervalMs = 30;
    private readonly PixelRect region;
    private readonly CaptureMonitor monitor;
    private readonly CapturePreferences preferences;
    private readonly Action<string> notice;
    private readonly Action ended;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer timer;
    private readonly List<ScrollChromeWindow> windows = [];
    private ScrollPreviewPanel? panel;
    private ScrollStitchState? state;
    private ScrollMouseHook? hook;
    private Task sampling = Task.CompletedTask;
    private long lastSample;
    private bool disposed, finishing, stopped;
    private System.Windows.Application? app;
    private CaptureDisplayWatch? displays;

    internal ScrollCaptureSession(PixelRect region, CaptureMonitor monitor, CapturePreferences preferences, Action<string> notice, Action ended)
    {
        this.region = region; this.monitor = monitor; this.preferences = preferences; this.notice = notice; this.ended = ended;
        timer = new(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += Tick;
    }
    internal async Task StartAsync()
    {
        try
        {
            var monitors = DesktopSnapshot.GetMonitors();
            if (!monitors.Contains(monitor) || CaptureGeometry.Fit(monitor.Bounds, region) != region)
                throw new InvalidOperationException(CaptureDisplayWatch.ChangedMessage);
            displays = new(monitors, () => Fail(new InvalidOperationException(CaptureDisplayWatch.ChangedMessage)));
            dispatcher.ShutdownStarted += Shutdown;
            app = System.Windows.Application.Current; if (app is not null) app.Exit += Exit;
            timer.Start();
            // Drop the static overlay, then wait for DWM before acquiring a fresh initial frame.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var first = await Task.Run(() =>
            {
                int result = CaptureNative.DwmFlush(); if (result < 0) System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(result);
                return ScrollScreenCapture.Take(region, monitor);
            });
            if (disposed) return;
            state = ScrollStitcher.Start(first);
            double scale = monitor.DpiX / 96d;
            var placement = ScrollPreviewLayout.Place(monitor.Bounds, region, (int)Math.Ceiling(300 * scale),
                Math.Min(monitor.Bounds.Height, (int)(monitor.Bounds.Height * 0.6 + 140 * scale)), (int)Math.Ceiling(8 * scale));
            panel = new(Math.Max(1, (placement.Height / scale) - 140));
            panel.Finish += () => _ = FinishAsync(); panel.Cancel += Cancel;
            // A border can straddle a monitor seam; split its HWNDs before WPF applies per-monitor DPI.
            foreach (var bounds in ScrollPreviewLayout.BordersOnDisplays(region, monitors))
            {
                var border = new ScrollChromeWindow(bounds, true) { Title = "Viền chụp cuộn", Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)) };
                border.Failed += Fail;
                windows.Add(border); border.Show();
                if (disposed) return;
            }
            var previewWindow = new ScrollChromeWindow(placement, false) { Title = "Xem trước chụp cuộn", Content = panel };
            previewWindow.Failed += Fail;
            previewWindow.Closed += (_, _) => { if (!disposed) Cancel(); };
            windows.Add(previewWindow); previewWindow.Show();
            if (disposed) return;
            var initial = state;
            var preview = await Task.Run(() => ScrollScreenCapture.Bitmap(ScrollStitcher.Preview(initial)));
            if (disposed) return;
            panel.Update(preview, state.Height); panel.SetStatus("Cuộn chuột trong vùng chọn để chụp dài thêm");
            hook = new(region);
            if (state.AtLimit) StopAtLimit();
        }
        catch (Exception error) { Fail(error); }
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (disposed || finishing) return;
        // Poll rather than register/consume Esc, including when the underlying application has focus.
        if ((CaptureNative.GetAsyncKeyState(0x1B) & 0x8000) != 0) { Cancel(); return; }
        if (stopped || hook is null || !sampling.IsCompleted || hook.LastWheel == 0) return;
        long now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(hook.LastWheel, now).TotalMilliseconds > 600 ||
            Stopwatch.GetElapsedTime(lastSample, now).TotalMilliseconds < SampleIntervalMs) return;
        lastSample = now; sampling = SampleAsync();
    }
    private async Task SampleAsync()
    {
        try
        {
            var current = state!;
            var result = await Task.Run(() =>
            {
                var stitched = ScrollStitcher.Append(current, ScrollScreenCapture.Take(region, monitor));
                return (Stitched: stitched, Preview: stitched.Appended ? ScrollScreenCapture.Bitmap(ScrollStitcher.Preview(stitched.State)) : null);
            });
            if (disposed) return;
            state = result.Stitched.State;
            if (result.Preview is { } preview) panel!.Update(preview, state.Height);
            if (state.AtLimit) StopAtLimit();
        }
        catch (Exception error) { Fail(error); }
    }
    private void StopAtLimit()
    {
        stopped = true; hook?.Dispose(); hook = null;
        panel!.SetStatus("Đã đạt giới hạn 30000 px. Chọn Xong để chú thích và lưu ảnh.");
    }
    private async Task FinishAsync()
    {
        if (disposed || finishing || state is null) return;
        if (displays?.Check() != true) return;
        finishing = true; timer.Stop(); hook?.Dispose(); hook = null; panel!.SetFinishing();
        try
        {
            await sampling;
            if (disposed) return;
            var final = state!;
            var image = await Task.Run(() => ScrollScreenCapture.Bitmap(ScrollStitcher.Compose(final)));
            if (disposed) return;
            var editor = new ScrollAnnotationWindow(image, preferences);
            // Show before releasing the lifetime, so a creation error still reaches Fail and cleans up.
            editor.Show(); Cleanup(); editor.Activate();
        }
        catch (Exception error) { Fail(error); }
    }
    private void Shutdown(object? sender, EventArgs e) => Cancel();
    private void Exit(object? sender, ExitEventArgs e) => Cancel();
    private void Fail(Exception error)
    {
        if (disposed) return;
        Cleanup(); notice("Đã dừng chụp cuộn: " + error.Message);
    }
    private void Cancel() => Cleanup();
    private void Cleanup()
    {
        if (disposed) return; disposed = true;
        timer.Stop(); timer.Tick -= Tick; displays?.Dispose(); hook?.Dispose(); hook = null;
        dispatcher.ShutdownStarted -= Shutdown; if (app is not null) app.Exit -= Exit;
        foreach (var window in windows) window.Close(); windows.Clear(); state = null; panel = null; ended();
    }
}
