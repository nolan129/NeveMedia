using System.Windows.Threading;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Also observes DPI-only changes and changes on displays that have no active HWND.</summary>
internal sealed class CaptureDisplayWatch : IDisposable
{
    internal const string ChangedMessage = "DPI hoặc bố cục màn hình đã đổi. Mở lại bộ công cụ để chọn vùng mới.";
    private readonly DispatcherTimer timer;
    private readonly Action changed;
    private IReadOnlyList<CaptureMonitor> monitors;
    private bool disposed;

    internal CaptureDisplayWatch(IReadOnlyList<CaptureMonitor> monitors, Action changed)
    {
        this.monitors = monitors; this.changed = changed;
        timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += Tick; timer.Start();
    }
    internal bool Check()
    {
        if (disposed) return false;
        IReadOnlyList<CaptureMonitor> current;
        try { current = DesktopSnapshot.GetMonitors(); }
        catch { changed(); return false; } // No trustworthy coordinate map remains.
        if (CaptureDpiLayout.SameDisplays(monitors, current)) return true;
        monitors = current; changed(); return false;
    }
    private void Tick(object? sender, EventArgs e) => Check();
    public void Dispose() { if (disposed) return; disposed = true; timer.Stop(); timer.Tick -= Tick; }
}
