namespace NeveMedia.Desktop.Services;

/// <summary>Owns the single recording frame window; driven by DesktopHost from the recording state (UI thread only).</summary>
internal sealed class RecordingBorderController : IDisposable
{
    private RecordingBorderWindow? window;
    private RecordingRequest? shownFor;
    internal RecordingBorderWindow? CurrentWindow => window;

    public void Show(RecordingRequest request)
    {
        if (window is not null && ReferenceEquals(shownFor, request)) return;
        Hide();
        shownFor = request;
        nint handle = 0; PixelRect rect = request.Source.Bounds;
        string name = request.Source.Label;
        if (request.Source.Kind == CaptureKind.Region && request.Region is { } region)
        { rect = region; name = UiText.Format("BorderRegionFormat", region.Width, region.Height); }
        else if (request.Source.Kind == CaptureKind.Window && long.TryParse(request.Source.NativeTarget, out long h) && h > 0)
        {
            handle = (nint)h;
            if (NativeMethods.GetWindowRect(handle, out var r)) rect = new(r.Left, r.Top, Math.Max(2, r.Right - r.Left), Math.Max(2, r.Bottom - r.Top));
            name = name.Length > 40 ? name[..40] + "…" : name;
        }
        window = new RecordingBorderWindow(rect, UiText.Format("BorderRecordingFormat", name), handle, request.Source.Dpi);
        try { window.Show(); }
        catch { Hide(); throw; }
    }

    public void SetPaused(bool paused) => window?.SetPaused(paused);

    public void Hide()
    {
        var old = window; window = null; shownFor = null;
        old?.Close();
    }

    public void Dispose() => Hide();
}
