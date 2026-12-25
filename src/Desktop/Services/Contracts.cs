namespace NeveMedia.Desktop.Services;

public enum RecordingState { Idle, Recording, Paused, Finalizing, Ready, Canceled }
public enum CaptureKind { Screen, Window, Region }
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => checked(X + Width);
    public int Bottom => checked(Y + Height);
}
// NativeTarget is an opaque OS device/HWND key, separate from the application GUID.
public sealed record CaptureSource(string Id, string Label, CaptureKind Kind, PixelRect Bounds, uint Dpi = 96, string NativeTarget = "")
{
    /// <summary>NativeTarget of the source that stands for every connected screen; its Bounds is their bounding rectangle.</summary>
    public const string AllScreensTarget = "*";
    public bool IsAllScreens => Kind != CaptureKind.Window && NativeTarget == AllScreensTarget;
    public override string ToString() => Label;
}
public sealed record RecordingRequest(string SessionId, CaptureSource Source, PixelRect? Region,
    int MaxWidth, int MaxHeight, int Fps, int VideoKbps, int AudioKbps,
    bool SystemAudio, bool Microphone, bool Cursor, string OutputDeviceKey, string MicrophoneDeviceKey,
    bool ClickEffect = true, bool ApplicationAudio = false, int? ProcessId = null,
    NeveMedia.Recorder.Protocol.CaptureCamera? Camera = null);
public sealed record RecordingArtifact(string Id, string Path, long DurationMicroseconds,
    long Bytes, int Width, int Height, bool IsSimulated);
public sealed record RecordingSnapshot(RecordingState State, long DurationMicroseconds,
    double SystemAudioLevel = 0, double MicrophoneLevel = 0);

// All methods run on the UI dispatcher; adapters marshal worker notifications onto it.
public interface IRecordingController : IDisposable
{
    bool AudioMeterAvailable => false;
    RecordingSnapshot Snapshot { get; }
    event EventHandler<RecordingSnapshot>? Changed;
    // Warm-up during the countdown: launch/connect the worker and prepare the capture pipeline WITHOUT recording.
    // A following Start with an equal request consumes the prepared state; CancelPrepare discards it. Both are optional (default no-op).
    Task Prepare(RecordingRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task CancelPrepare() => Task.CompletedTask;
    Task Start(RecordingRequest request, CancellationToken cancellationToken = default);
    Task Pause();
    Task Resume();
    Task<RecordingArtifact?> Stop();
    Task Cancel();
}
public sealed record RetentionInfo(DateTimeOffset KeepUntil, bool IsTemporary, bool IsDeleted = false);
// SavedArtifact: set by SaveAs on success (UserSaved copy) so the UI can run Copy+Save by calling CopyForSend(SavedArtifact).
public sealed record ShareReceipt(bool Completed, bool IsSimulated, string? Destination = null, RecordingArtifact? SavedArtifact = null);
// Lifetime (optional) holds the artifact lease during OLE drag; the UI must Dispose it in a finally after DoDragDrop.
public sealed record ShareDragPayload(IReadOnlyList<string> Paths, bool IsSimulated, IDisposable? Lifetime = null);
public interface ISharingController
{
    RetentionInfo GetRetention(RecordingArtifact artifact);
    Task<ShareReceipt> CopyForSend(RecordingArtifact artifact);
    Task<ShareReceipt> SaveAs(RecordingArtifact artifact);
    ShareDragPayload DragPayload(RecordingArtifact artifact);
    Task DeleteTemporary(RecordingArtifact artifact);
    Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact);
    // Only 24 hours or 7 days are accepted by real implementations; never shortens an already granted deadline.
    Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact, TimeSpan extension) => ExtendRetention(artifact);
    Task<ShareReceipt> CopyPath(RecordingArtifact artifact);
    Task<ShareReceipt> OpenLocation(RecordingArtifact artifact);
}
public interface ICaptureSourceProvider
{
    IReadOnlyList<CaptureSource> GetScreens();
    IReadOnlyList<CaptureSource> GetWindows();
    IReadOnlyList<CaptureCameraDevice> GetCameras() => [];
}
public sealed record CaptureCameraDevice(string Id, string Label);
public interface IUserInteraction
{
    bool Confirm(string messageKey);
    string? ChooseSavePath();
    void ShowMain();
}
public interface IRecordingOverlays
{
    Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken cancellationToken);
    // Select first, then resize/move/type exact numbers; nothing starts until the user confirms (RegionEdit.StartRequested = 'Bắt đầu quay').
    async Task<RegionEdit?> EditRegion(CaptureSource monitor, PixelRect? initial, CancellationToken cancellationToken)
    {
        var picked = await SelectRegion(monitor, cancellationToken);
        return picked is { } region ? new RegionEdit(region, true) : null;
    }
    Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken cancellationToken);
}
public interface IDragPayloadProvider
{
    ShareDragPayload? PrepareDrag();
    void ReportDragFailure(Exception error);
}
