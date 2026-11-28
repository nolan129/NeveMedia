using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Observe capture activation directly, without waiting for queued live status notifications.</summary>
public sealed class RecordingSubtitleCapture : ILiveAudioCapture
{
    private readonly ILiveAudioCapture inner;
    public RecordingSubtitleCapture(ILiveAudioCapture inner)
    {
        this.inner = inner;
        inner.BlockCaptured += Block; inner.Faulted += Fault;
    }
    public event Action? Started;
    public event Action<LiveAudioBlock>? BlockCaptured;
    public event Action<string>? Faulted;
    private void Block(LiveAudioBlock block) => BlockCaptured?.Invoke(block);
    private void Fault(string message) => Faulted?.Invoke(message);
    public async Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default)
    {
        await inner.StartAsync(source, deviceId, cancellationToken).ConfigureAwait(false);
        // WASAPI starts its session stopwatch immediately before StartRecording. This callback avoids
        // model loading/pipe setup and UI dispatch delay; the accepted anchor tolerance is ~200 ms.
        Started?.Invoke();
    }
    public Task StopAsync() => inner.StopAsync();
    public async ValueTask DisposeAsync()
    {
        inner.BlockCaptured -= Block; inner.Faulted -= Fault;
        await inner.DisposeAsync();
    }
}
