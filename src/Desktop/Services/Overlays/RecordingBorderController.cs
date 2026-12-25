using System.Diagnostics;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Services;

/// <summary>Owns the single recording frame window; driven by DesktopHost from the recording state (UI thread only).</summary>
internal sealed class RecordingBorderController : IDisposable
{
    private RecordingBorderWindow? window;
    private RecordingRequest? shownFor;
    private CaptureDisplayWatch? displays;
    private readonly Func<IReadOnlyList<CaptureMonitor>> readDisplays;
    internal RecordingBorderWindow? CurrentWindow => window;

    internal RecordingBorderController(Func<IReadOnlyList<CaptureMonitor>>? readDisplays = null) =>
        this.readDisplays = readDisplays ?? (() => RecordingBorderLayout.Displays());

    public void Show(RecordingRequest request)
    {
        // A failed/closed border stays closed for this request, including pause/resume notifications.
        if (ReferenceEquals(shownFor, request)) return;
        Hide();
        shownFor = request;
        try
        {
            var monitors = readDisplays();
            nint handle = 0; PixelRect rect = request.Source.Bounds;
            string name = request.Source.Label;
            uint dpi = request.Source.Dpi;
            if (request.Source.Kind == CaptureKind.Window)
            {
                if (!long.TryParse(request.Source.NativeTarget, out long h) || h <= 0) return;
                handle = (nint)h;
                using var scope = new CaptureNative.PhysicalDpiScope();
                if (NativeMethods.GetWindowRect(handle, out var r)) rect = new(r.Left, r.Top, Math.Max(2, r.Right - r.Left), Math.Max(2, r.Bottom - r.Top));
                name = name.Length > 40 ? name[..40] + "…" : name;
            }
            else
            {
                if (RecordingBorderLayout.Source(request, monitors) is not { } source) return;
                rect = source.Rectangle; dpi = source.Dpi;
                if (request.Source.Kind == CaptureKind.Region)
                    name = UiText.Format("BorderRegionFormat", rect.Width, rect.Height);
            }
            var created = new RecordingBorderWindow(rect, UiText.Format("BorderRecordingFormat", name), handle, dpi);
            window = created;
            created.Closed += (_, _) => { if (ReferenceEquals(window, created)) { window = null; CloseBorder(); } };
            displays = new(monitors, () => Refresh(request));
            if (!displays.Check() && window is null) return;
            created.Show();
        }
        catch (Exception error) { Fail(error); }
    }

    private void Refresh(RecordingRequest request)
    {
        if (window is null) return;
        try
        {
            if (request.Source.Kind == CaptureKind.Window) window.Update(window.Rectangle);
            else if (RecordingBorderLayout.Source(request, readDisplays()) is { } source) window.Update(source.Rectangle);
            else CloseBorder();
        }
        catch (Exception error) { Fail(error); }
    }

    private void Fail(Exception error)
    {
        Trace.WriteLine("Recording border closed: " + error);
        CloseBorder();
    }

    public void SetPaused(bool paused) => window?.SetPaused(paused);

    public void Hide()
    {
        shownFor = null;
        CloseBorder();
    }

    private void CloseBorder()
    {
        displays?.Dispose(); displays = null;
        var old = window; window = null;
        try { old?.Close(); }
        catch (Exception error) { Trace.WriteLine("Recording border cleanup failed: " + error); }
    }

    public void Dispose() => Hide();
}

/// <summary>The recorder's region crop is a fixed physical offset within its source monitor.</summary>
internal static class RecordingBorderLayout
{
    /// <summary>Display source; replaced only by --self-test/--render-check to model monitors that do not exist on this machine.</summary>
    internal static Func<IReadOnlyList<CaptureMonitor>> Displays { get; set; } = DesktopSnapshot.GetMonitors;

    internal static (PixelRect Rectangle, uint Dpi)? Source(RecordingRequest request, IReadOnlyList<CaptureMonitor> monitors)
    {
        if (request.Source.IsAllScreens)
        {
            // The video keeps the layout it started with, so a border for another layout would be wrong.
            if (monitors.Count == 0 || DesktopArea.Union(monitors.Select(m => m.Bounds).ToArray()) != request.Source.Bounds) return null;
            var recorded = request.Region ?? request.Source.Bounds;
            return Destination(recorded, monitors) is { } main ? (recorded, main.DpiX) : null;
        }
        // Never substitute a neighbouring/replacement display for a removed device.
        var monitor = monitors.FirstOrDefault(m => string.Equals(m.Device, request.Source.NativeTarget, StringComparison.OrdinalIgnoreCase));
        if (monitor is null) return null;
        if (request.Source.Kind == CaptureKind.Screen) return (monitor.Bounds, monitor.DpiX);
        if (request.Source.Kind != CaptureKind.Region || request.Region is not { Width: > 0, Height: > 0 } region) return null;
        long x = (long)region.X - request.Source.Bounds.X, y = (long)region.Y - request.Source.Bounds.Y;
        if (x < 0 || y < 0 || x + region.Width > monitor.Bounds.Width || y + region.Height > monitor.Bounds.Height) return null;
        return (new(checked((int)(monitor.Bounds.X + x)), checked((int)(monitor.Bounds.Y + y)), region.Width, region.Height), monitor.DpiX);
    }

    internal static CaptureMonitor? Destination(PixelRect rectangle, IReadOnlyList<CaptureMonitor> monitors) =>
        monitors.Where(m => CaptureGeometry.Intersect(m.Bounds, rectangle) is not null)
            .MaxBy(m => { var r = CaptureGeometry.Intersect(m.Bounds, rectangle)!.Value; return (long)r.Width * r.Height; });

    internal static PixelRect FrameBounds(PixelRect rectangle, bool excluded, double scaleX, double scaleY)
    {
        int x = excluded ? 0 : CaptureDpiLayout.Extent(3, scaleX), y = excluded ? 0 : CaptureDpiLayout.Extent(3, scaleY);
        return new(checked(rectangle.X - x), checked(rectangle.Y - y), checked(rectangle.Width + 2 * x), checked(rectangle.Height + 2 * y));
    }
}
