using System.Diagnostics;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai.Live;

/// <summary>Routes exactly one primary source, optionally mixed with a separate default microphone.</summary>
public sealed class LiveAudioCaptureRouter(Func<ILiveAudioCapture> endpointFactory,
    Func<ILiveAudioCapture> applicationFactory, bool supportsApplicationAudio) : ILiveAudioCapture
{
    private readonly SemaphoreSlim lifecycle = new(1);
    private readonly object sync = new();
    private readonly object audioSync = new();
    private readonly List<(ILiveAudioCapture Capture, Action<LiveAudioBlock> Audio)> inputs = [];
    private CancellationTokenSource? startup;
    private bool disposed;
    private int faulted;
    private LivePcmMixer? mixer;
    public event Action<LiveAudioBlock>? BlockCaptured;
    public event Action<string>? Faulted;

    public Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default) =>
        StartAsync(new(source, deviceId, "auto", null, TranslationEngines.Nllb), cancellationToken);

    public async Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (inputs.Count != 0) throw new InvalidOperationException("Đang thu âm cho phụ đề trực tiếp.");
            if (!Enum.IsDefined(request.Source)) throw new ArgumentException("Nguồn âm thanh không hợp lệ.");
            if (request.Source == LiveAudioSourceKind.Application)
            {
                if (!supportsApplicationAudio) throw new NotSupportedException("Thu âm ứng dụng cần Windows build 20348 trở lên.");
                if (!int.TryParse(request.DeviceId, out int pid) || pid <= 0 || pid == Environment.ProcessId)
                    throw new IOException("Hãy làm mới và chọn ứng dụng cần nghe.");
            }
            if (request.Source == LiveAudioSourceKind.Microphone && request.IncludeMicrophone)
                throw new ArgumentException("Không thể kết hợp micro với chính nguồn micro.");
            using var life = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (sync) startup = life;
            faulted = 0;
            mixer = request.IncludeMicrophone ? new LivePcmMixer() : null;
            var clock = Stopwatch.StartNew();
            try
            {
                await AddAsync(request.Source == LiveAudioSourceKind.Application ? applicationFactory() : endpointFactory(),
                    request.Source, request.DeviceId, clock, life.Token).ConfigureAwait(false);
                if (request.IncludeMicrophone)
                    await AddAsync(endpointFactory(), LiveAudioSourceKind.Microphone, null, clock, life.Token).ConfigureAwait(false);
                life.Token.ThrowIfCancellationRequested();
            }
            catch { await ReleaseAsync().ConfigureAwait(false); throw; }
            finally { lock (sync) startup = null; }
        }
        finally { lifecycle.Release(); }
    }

    private async Task AddAsync(ILiveAudioCapture capture, LiveAudioSourceKind source, string? id, Stopwatch clock, CancellationToken ct)
    {
        long? offset = null;
        void Audio(LiveAudioBlock block)
        {
            if (Volatile.Read(ref faulted) != 0) return;
            try
            {
                lock (audioSync)
                {
                    if (mixer is not { } mix) BlockCaptured?.Invoke(block);
                    else
                    {
                        long now = clock.Elapsed.Ticks / 10;
                        offset ??= Math.Max(0, now - block.StartUs - block.Pcm16Mono16k.Length * 1_000_000L / 32000);
                        foreach (var ready in mix.Append(block with { StartUs = block.StartUs + offset.Value }, now)) BlockCaptured?.Invoke(ready);
                    }
                }
            }
            catch (Exception) { Fault("Không chuyển đổi được âm thanh trực tiếp."); }
        }
        inputs.Add((capture, Audio));
        capture.BlockCaptured += Audio; capture.Faulted += Fault;
        await capture.StartAsync(source, id, ct).ConfigureAwait(false);
    }
    private void Fault(string message)
    {
        if (Interlocked.Exchange(ref faulted, 1) != 0) return;
        try { Faulted?.Invoke(message); }
        catch (Exception e) { Trace.TraceError("Live audio fault subscriber: {0}", e.Message); }
        finally { _ = StopAfterFaultAsync(); }
    }
    private async Task StopAfterFaultAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        catch (Exception e) { Trace.TraceError("Live audio cleanup: {0}", e.Message); }
    }
    public async Task StopAsync()
    {
        lock (sync) startup?.Cancel();
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try { await ReleaseAsync().ConfigureAwait(false); }
        finally { lifecycle.Release(); }
    }
    private async Task ReleaseAsync()
    {
        Exception? failure = null;
        foreach (var (capture, audio) in inputs)
        {
            // Stop may flush the final PCM block. Unsubscribe only after callbacks have joined.
            try { await capture.StopAsync().ConfigureAwait(false); }
            catch (Exception e) { failure ??= e; }
            finally
            {
                capture.BlockCaptured -= audio; capture.Faulted -= Fault;
                try { await capture.DisposeAsync().ConfigureAwait(false); }
                catch (Exception e) { failure ??= e; }
            }
        }
        inputs.Clear();
        if (mixer is { } mix && faulted == 0)
            foreach (var block in mix.Flush()) BlockCaptured?.Invoke(block);
        mixer = null;
        if (failure is not null) throw new IOException("Không giải phóng được nguồn âm thanh trực tiếp.", failure);
    }
    public async ValueTask DisposeAsync()
    {
        lock (sync) startup?.Cancel();
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try { disposed = true; }
        finally { lifecycle.Release(); }
        await StopAsync().ConfigureAwait(false);
    }
}
