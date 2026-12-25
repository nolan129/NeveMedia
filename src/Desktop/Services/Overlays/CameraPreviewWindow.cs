using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Recorder.Protocol;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace NeveMedia.Desktop.Services;

/// <summary>
/// Live webcam preview shown on screen while recording, at the corner/size where the recorder composites the camera into the video.
/// It is click-through, non-activating and excluded from capture (WDA_EXCLUDEFROMCAPTURE), so the video only contains the recorder's own
/// overlay. The camera is opened read-only/shared AFTER the worker already holds it; failure only means no preview, never a failed recording.
/// </summary>
internal sealed class CameraPreviewWindow : Window
{
    private static readonly TimeSpan MinFrameGap = TimeSpan.FromMilliseconds(50);
    private readonly Image image = new() { Stretch = Stretch.UniformToFill };
    private PixelRect rect;
    private readonly CaptureCamera camera;
    private readonly nint windowTarget;
    private readonly DispatcherTimer? follow;
    private WriteableBitmap? bitmap;
    private byte[]? pixels;
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private int pending;
    private long lastFrame;
    private bool disposed;

    internal bool ExcludedFromCapture { get; private set; }
    internal PixelRect Rectangle => rect;
    internal int FramesShown { get; private set; }

    private CameraPreviewWindow(PixelRect rectangle, CaptureCamera camera, nint windowTarget)
    {
        rect = rectangle; this.camera = camera; this.windowTarget = windowTarget;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false;
        Focusable = false; Topmost = true; Background = Brushes.Black;
        Content = new Border { BorderThickness = new(2), BorderBrush = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), Child = image, IsHitTestVisible = false };
        SourceInitialized += (_, _) =>
        {
            nint h = new WindowInteropHelper(this).Handle;
            long ex = NativeMethods.GetWindowLongPtr(h, -20).ToInt64();
            NativeMethods.SetWindowLongPtr(h, -20, new(ex | 0x20L | 0x80L | 0x08000000L)); // TRANSPARENT|TOOLWINDOW|NOACTIVATE
            ExcludedFromCapture = NativeMethods.SetWindowDisplayAffinity(h, 0x11) && NativeMethods.GetWindowDisplayAffinity(h, out uint a) && a == 0x11;
            Capture.CaptureWindowPlacement.Place(this, rect);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (!disposed) Capture.CaptureWindowPlacement.Place(this, rect); });
        if (windowTarget != 0)
        {
            follow = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            follow.Tick += (_, _) => Follow();
        }
    }

    private void Follow()
    {
        if (disposed) return;
        try
        {
            using var scope = new Capture.CaptureNative.PhysicalDpiScope();
            if (!NativeMethods.IsWindowVisible(windowTarget) || NativeMethods.IsIconic(windowTarget) ||
                !NativeMethods.GetWindowRect(windowTarget, out var area) || area.Right - area.Left < 2 || area.Bottom - area.Top < 2)
            { Hide(); return; }
            var next = PreviewRect(new(area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top), camera);
            if (rect != next)
            {
                rect = next;
                if (new WindowInteropHelper(this).Handle != 0) Capture.CaptureWindowPlacement.Place(this, rect);
            }
            if (!IsVisible) Show();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Debug.WriteLine("Camera preview follow unavailable: " + error.Message);
            Dispose();
        }
    }

    /// <summary>Screen rectangle of the PiP inside the recorded area, mirroring the worker's CameraLayout.</summary>
    internal static PixelRect PreviewRect(PixelRect area, CaptureCamera camera)
    {
        var layout = CameraLayout.Fit(area.Width, area.Height, camera.Size);
        int x = camera.Corner is CameraCorner.TopLeft or CameraCorner.BottomLeft ? area.X + layout.Margin : area.X + area.Width - layout.Margin - layout.Width;
        int y = camera.Corner is CameraCorner.TopLeft or CameraCorner.TopRight ? area.Y + layout.Margin : area.Y + area.Height - layout.Margin - layout.Height;
        return new(x, y, layout.Width, layout.Height);
    }

    internal static string Normalize(string id) => id.Trim().ToLowerInvariant().Replace('#', '\\').TrimStart('\\', '?');

    /// <summary>Null when the camera cannot be shared; the recording is unaffected.</summary>
    internal static async Task<CameraPreviewWindow?> TryStartAsync(CaptureCamera camera, PixelRect area, nint windowTarget = 0,
        Func<bool>? isCurrent = null)
    {
        if (!camera.Enabled || string.IsNullOrWhiteSpace(camera.DeviceId) || area.Width < 2 || area.Height < 2) return null;
        CameraPreviewWindow? window = null;
        try
        {
            string wanted = Normalize(camera.DeviceId);
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            var device = devices.FirstOrDefault(d => Normalize(d.Id) == wanted);
            if (device is null) { Debug.WriteLine("Camera preview: device not found for " + camera.DeviceId); return null; }
            var place = PreviewRect(area, camera);
            // The corner of a region over several screens can lie where there is no screen.
            if (windowTarget == 0) place = Capture.DesktopArea.Settle(Capture.DesktopSnapshot.GetMonitors().Select(m => m.Bounds).ToArray(), place);
            window = new CameraPreviewWindow(place, camera, windowTarget);
            window.capture = new MediaCapture();
            await window.capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = device.Id, StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly, MemoryPreference = MediaCaptureMemoryPreference.Cpu
            });
            var source = window.capture.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
            if (source is null) { window.Dispose(); return null; }
            window.reader = await window.capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            window.reader.FrameArrived += window.OnFrame;
            var status = await window.reader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success) { Debug.WriteLine("Camera preview: reader " + status); window.Dispose(); return null; }
            if (isCurrent is not null && !isCurrent()) { window.Dispose(); return null; }
            if (windowTarget == 0) window.Show();
            else
            {
                window.Follow();
                if (window.disposed) return null;
                window.follow!.Start();
            }
            return window;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Debug.WriteLine("Camera preview unavailable: " + error.Message);
            window?.Dispose();
            return null;
        }
    }

    private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (disposed || Volatile.Read(ref pending) != 0) return;
        long now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(lastFrame, now) < MinFrameGap) return;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var soft = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (soft is null) return;
            int width = soft.PixelWidth, height = soft.PixelHeight, length = checked(width * height * 4);
            if (pixels is null || pixels.Length != length) pixels = new byte[length];
            soft.CopyToBuffer(pixels.AsBuffer());
            lastFrame = now;
            Volatile.Write(ref pending, 1);
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (disposed || pixels is null) return;
                    if (bitmap is null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                    { bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null); image.Source = bitmap; }
                    bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0); FramesShown++;
                }
                finally { Volatile.Write(ref pending, 0); }
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Debug.WriteLine("Camera preview frame: " + error.Message); }
    }

    internal void Dispose()
    {
        if (disposed) return;
        disposed = true;
        follow?.Stop();
        var r = reader; var c = capture; reader = null; capture = null;
        if (r is not null) r.FrameArrived -= OnFrame;
        _ = Task.Run(async () =>
        {
            try { if (r is not null) await r.StopAsync(); } catch { /* the camera is released with the capture object */ }
            try { r?.Dispose(); c?.Dispose(); } catch { }
        });
        if (Dispatcher.CheckAccess()) CloseSafe(); else Dispatcher.BeginInvoke(CloseSafe);
    }

    private void CloseSafe() { try { Close(); } catch (InvalidOperationException) { } }
}

/// <summary>Owns the preview for one recording: starts when recording with a camera, stops with it, and yields to the worker's fallback.</summary>
internal sealed class CameraPreviewController : IDisposable
{
    private CameraPreviewWindow? window;
    private int version;
    private bool starting;
    private MainViewModel? desired;

    internal static bool ShouldShow(bool showPreview, RecordingState state, CaptureCamera? camera, string platformNotice) =>
        showPreview && (state is RecordingState.Recording or RecordingState.Paused) && camera is { Enabled: true } &&
        !platformNotice.Contains("camera", StringComparison.OrdinalIgnoreCase);

    internal void Sync(MainViewModel model)
    {
        var request = model.ActiveRequest;
        // The worker reports a startup fallback as a platform notice; then the video has no camera, so no preview either.
        if (!ShouldShow(model.Settings.ShowCameraPreview, model.State, request?.Camera, model.PlatformNotice)) { Stop(); return; }
        desired = model;
        if (window is not null || starting) return;
        starting = true; int mine = ++version;
        var area = request!.Region ?? request.Source.Bounds;
        nint handle = 0;
        if (request.Source.Kind == CaptureKind.Window && long.TryParse(request.Source.NativeTarget, out long h) && h > 0)
            handle = (nint)h;
        _ = StartAsync(request.Camera!, area, handle, mine);
    }

    private async Task StartAsync(CaptureCamera camera, PixelRect area, nint handle, int mine)
    {
        CameraPreviewWindow? started = null;
        try { started = await CameraPreviewWindow.TryStartAsync(camera, area, handle, () => mine == version); }
        finally { starting = false; }
        if (mine != version)
        {
            started?.Dispose();
            if (desired is { } latest) Sync(latest);
            return;
        }
        window = started;
    }

    internal void Stop()
    {
        version++;
        desired = null;
        var current = window; window = null;
        current?.Dispose();
    }

    public void Dispose() => Stop();
}
