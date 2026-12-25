using NeveMedia.Desktop.Views.Capture;

namespace NeveMedia.Desktop.Services.Capture;

internal sealed class CaptureSession : IDisposable
{
    private readonly List<CaptureOverlayWindow> windows = [];
    private readonly IReadOnlyDictionary<CaptureMode, ICaptureModeHandler> handlers;
    private bool closed;
    private CaptureDisplayWatch? displays;
    internal DesktopSnapshot Snapshot { get; }
    internal CapturePreferences Preferences { get; }
    internal CaptureMode Mode { get; private set; }
    internal CaptureOverlayWindow? SelectionWindow { get; private set; }
    internal CaptureOverlayWindow? HoverWindow { get; private set; }
    internal Action<string> Notice { get; }
    internal ICaptureTranslationService? TranslationService { get; init; }
    internal event EventHandler? Closed;
    internal CaptureSession(DesktopSnapshot snapshot, CapturePreferences preferences,
        IReadOnlyDictionary<CaptureMode, ICaptureModeHandler> handlers, Action<string> notice)
    {
        Snapshot = snapshot; Preferences = preferences; this.handlers = handlers; Notice = notice;
    }
    internal void Show()
    {
        using var dpi = new CaptureNative.PhysicalDpiScope();
        displays = new(Snapshot.Frames.Select(f => f.Monitor).ToArray(), () => Fail(new InvalidOperationException(CaptureDisplayWatch.ChangedMessage)));
        if (!EnsureCurrent()) return;
        var initial = Snapshot.Frames.FirstOrDefault(f => CaptureGeometry.Contains(f.Monitor.Bounds, Snapshot.Cursor)) ?? Snapshot.Frames[0];
        foreach (var frame in Snapshot.Frames) windows.Add(new(this, frame, frame == initial));
        HoverWindow = windows.First(w => w.Frame == initial);
        foreach (var window in windows.ToArray()) { if (closed) break; window.Show(); }
        windows.FirstOrDefault(w => w.Frame == initial)?.Activate();
    }
    internal bool EnsureCurrent() => !closed && (displays?.Check() ?? false);
    internal void Hover(CaptureOverlayWindow window)
    {
        if (HoverWindow == window) return;
        var old = HoverWindow; HoverWindow = window; old?.Redraw();
    }
    internal IReadOnlyList<PixelRect> Screens => Snapshot.Screens;
    internal CaptureOverlayWindow? WindowAt(CapturePoint p) => windows.FirstOrDefault(w => CaptureGeometry.Contains(w.Screen, p));
    internal CaptureOverlayWindow? WindowOf(PixelRect screen) => windows.FirstOrDefault(w => w.Screen == screen);
    internal void InvalidateOthers(CaptureOverlayWindow window) { foreach (var other in windows) if (other != window) other.Invalidate(); }
    /// <summary>One region over every screen, in the current mode: a picture, a recording or text recognition of all of them.</summary>
    internal void SelectAll(CaptureOverlayWindow window)
    {
        if (SelectionWindow is { IsSaving: true } || !EnsureCurrent()) return;
        ResetSelection(); Select(window); window.SelectArea(DesktopArea.Union(Screens));
    }
    internal void RedrawAll() { foreach (var window in windows) window.Redraw(); }
    internal void Select(CaptureOverlayWindow window)
    {
        if (SelectionWindow == window) return;
        SelectionWindow?.Reset(); SelectionWindow = window;
        foreach (var other in windows) other.Redraw();
    }
    internal void ResetSelection()
    {
        SelectionWindow?.Reset(); SelectionWindow = null;
        foreach (var window in windows) window.Redraw();
    }
    internal void SetMode(CaptureMode mode)
    {
        SelectionWindow?.CommitText(); Mode = mode;
        foreach (var window in windows) window.ModeChanged();
    }
    internal CaptureModePresentation Present(PixelRect region) => handlers[Mode].Present(Context(region));
    private CaptureModeContext Context(PixelRect region) => new(region, Snapshot.FrameFor(region), Dispose);
    internal CaptureModePresentation PresentTranslation(PixelRect region) =>
        handlers[CaptureMode.Ocr] is OcrModeHandler ocr
            ? ocr.PresentTranslation(Context(region), TranslationService)
            : handlers[CaptureMode.Ocr].Present(Context(region));
    internal void Fail(Exception error)
    {
        Notice("Đã dừng lớp phủ chụp màn hình: " + error.Message); Dispose();
    }
    public void Dispose()
    {
        if (closed) return; closed = true; displays?.Dispose();
        foreach (var window in windows) window.CloseFromSession();
        windows.Clear(); Closed?.Invoke(this, EventArgs.Empty);
    }
}
