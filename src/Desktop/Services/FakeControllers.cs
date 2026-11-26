using System.Diagnostics;
using System.Windows.Threading;

namespace NeveMedia.Desktop.Services;

// Deliberately no capture, media, clipboard, filesystem writes or AI dependency.
public sealed class FakeRecordingController : IRecordingController
{
    private readonly Func<long> now;
    private readonly DispatcherTimer? timer;
    private long segmentStart, accumulated;
    private RecordingRequest? request;
    private RecordingArtifact? result;
    public FakeRecordingController(Func<long>? nowMicroseconds = null, bool automaticTicks = true)
    {
        now = nowMicroseconds ?? (() => (long)((decimal)Stopwatch.GetTimestamp() * 1_000_000 / Stopwatch.Frequency));
        if (automaticTicks)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += OnTick;
        }
    }
    public RecordingSnapshot Snapshot { get; private set; } = new(RecordingState.Idle, 0);
    public event EventHandler<RecordingSnapshot>? Changed;
    public Task Start(RecordingRequest value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Snapshot.State is RecordingState.Recording or RecordingState.Paused or RecordingState.Finalizing)
            throw new InvalidOperationException("Recording already active.");
        if (!Guid.TryParse(value.SessionId, out _) || value.Fps is not (15 or 30) || value.VideoKbps <= 0 || value.AudioKbps < 0 ||
            value.MaxWidth < 2 || value.MaxHeight < 2 || (value.Source.Kind == CaptureKind.Region && value.Region is null))
            throw new ArgumentException("Invalid recording request.", nameof(value));
        var bounds = value.Region ?? value.Source.Bounds;
        if (bounds.Width < 2 || bounds.Height < 2) throw new ArgumentException("Empty capture source.", nameof(value));
        request = value; result = null; accumulated = 0; segmentStart = now();
        Publish(RecordingState.Recording); timer?.Start();
        return Task.CompletedTask;
    }
    public void Pulse() { if (Snapshot.State == RecordingState.Recording) Publish(RecordingState.Recording); }
    private void OnTick(object? sender, EventArgs e) => Pulse();
    private long Duration => accumulated + (Snapshot.State == RecordingState.Recording ? Math.Max(0, now() - segmentStart) : 0);
    private void Publish(RecordingState state, long? duration = null)
    {
        long elapsed = duration ?? Duration;
        // Simulated meters are explicitly labelled in the UI.
        bool active = state == RecordingState.Recording;
        Snapshot = new(state, elapsed, active && request?.SystemAudio == true ? 32 : 0,
            active && request?.Microphone == true ? 18 : 0);
        Changed?.Invoke(this, Snapshot);
    }
    public Task Pause()
    {
        if (Snapshot.State == RecordingState.Recording) { accumulated = Duration; Publish(RecordingState.Paused, accumulated); }
        return Task.CompletedTask;
    }
    public Task Resume()
    {
        if (Snapshot.State == RecordingState.Paused) { segmentStart = now(); Publish(RecordingState.Recording, accumulated); }
        return Task.CompletedTask;
    }
    public Task<RecordingArtifact?> Stop()
    {
        if (Snapshot.State == RecordingState.Ready) return Task.FromResult(result);
        if (request is null || Snapshot.State is not (RecordingState.Recording or RecordingState.Paused))
            return Task.FromResult<RecordingArtifact?>(null);
        accumulated = Duration; timer?.Stop(); Publish(RecordingState.Finalizing, accumulated);
        var bounds = request.Region ?? request.Source.Bounds;
        var size = RecordingMath.Fit(bounds.Width, bounds.Height, request.MaxWidth, request.MaxHeight);
        result = new(Guid.NewGuid().ToString(), $"fake://{request.SessionId}/sample.mp4", accumulated,
            RecordingMath.EstimateBytes(request.VideoKbps, request.SystemAudio || request.Microphone ? request.AudioKbps : 0, accumulated),
            size.Width, size.Height, true);
        Publish(RecordingState.Ready, accumulated);
        return Task.FromResult<RecordingArtifact?>(result);
    }
    public Task Cancel()
    {
        timer?.Stop(); request = null; result = null; accumulated = 0;
        Publish(RecordingState.Canceled, 0);
        return Task.CompletedTask;
    }
    public void Dispose() { if (timer is not null) { timer.Stop(); timer.Tick -= OnTick; } }
}

public sealed class FakeSharingController(IUserInteraction interaction) : ISharingController
{
    private readonly Dictionary<string, RetentionInfo> retention = [];
    public RetentionInfo GetRetention(RecordingArtifact artifact)
    {
        if (!artifact.IsSimulated) throw new InvalidOperationException("Fake sharing accepts simulated artifacts only.");
        if (!retention.TryGetValue(artifact.Id, out var value))
            retention[artifact.Id] = value = new(DateTimeOffset.Now.AddHours(24), true);
        return value;
    }
    private void RequireAvailable(RecordingArtifact artifact)
    {
        if (GetRetention(artifact).IsDeleted) throw new InvalidOperationException("The temporary artifact was deleted.");
    }
    public Task<ShareReceipt> CopyForSend(RecordingArtifact artifact) { RequireAvailable(artifact); return Task.FromResult(new ShareReceipt(true, true)); }
    public Task<ShareReceipt> SaveAs(RecordingArtifact artifact)
    {
        RequireAvailable(artifact);
        string? path = interaction.ChooseSavePath();
        return Task.FromResult(new ShareReceipt(path is not null, true, path));
    }
    public ShareDragPayload DragPayload(RecordingArtifact artifact) { RequireAvailable(artifact); return new([], true); }
    public Task DeleteTemporary(RecordingArtifact artifact)
    {
        var current = GetRetention(artifact);
        if (!current.IsTemporary) throw new InvalidOperationException("Only temporary artifacts can be deleted.");
        retention[artifact.Id] = current with { IsDeleted = true };
        return Task.CompletedTask;
    }
    public Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact)
    {
        RequireAvailable(artifact);
        var current = GetRetention(artifact);
        var extended = current with { KeepUntil = (current.KeepUntil > DateTimeOffset.Now ? current.KeepUntil : DateTimeOffset.Now).AddHours(24) };
        retention[artifact.Id] = extended;
        return Task.FromResult(extended);
    }
    public Task<ShareReceipt> CopyPath(RecordingArtifact artifact) { RequireAvailable(artifact); return Task.FromResult(new ShareReceipt(true, true)); }
    public Task<ShareReceipt> OpenLocation(RecordingArtifact artifact) { RequireAvailable(artifact); return Task.FromResult(new ShareReceipt(true, true)); }
}
