using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Recorder.Worker;

/// <summary>Camera is optional. Only startup failures trigger one screen-only retry.</summary>
internal static class CameraStartup
{
    internal static async Task StartAsync(CaptureCamera? camera, Func<IReadOnlyList<string>> devices,
        Action<CaptureCamera?> configure, Func<CancellationToken, Task> start, Action reset,
        Action<RecorderNotice> warn, CancellationToken ct, TimeSpan? cameraTimeout = null)
    {
        ct.ThrowIfCancellationRequested();
        bool enabled = camera?.Enabled == true;
        if (enabled)
        {
            try
            {
                if (!devices().Contains(camera!.DeviceId, StringComparer.Ordinal))
                    throw new InvalidOperationException("Thiết bị đã chọn không còn kết nối.");
                configure(camera);
            }
            catch (Exception error) when (CanFallback(error, ct))
            {
                enabled = false;
                configure(null);
                warn(Warning(error));
            }
        }
        else configure(null);

        if (!enabled) { await start(ct); return; }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(cameraTimeout ?? TimeSpan.FromSeconds(8));
        try { await start(deadline.Token); }
        catch (Exception error) when (CanFallback(error, ct))
        {
            // Reset disposes the failed native attempt and rewinds only our newly-created partial stream.
            reset();
            configure(null);
            warn(Warning(error));
            await start(ct);
        }
    }

    private static bool CanFallback(Exception error, CancellationToken ct) =>
        !ct.IsCancellationRequested && error is not (OutOfMemoryException or AccessViolationException);
    private static RecorderNotice Warning(Exception error) => new("CameraUnavailable",
        "Không bật được camera; vẫn quay màn hình. " +
        (error is OperationCanceledException ? "Camera khởi động quá lâu." : error.Message));
}
