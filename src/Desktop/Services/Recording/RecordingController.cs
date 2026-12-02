using System.IO;
using System.Windows.Threading;
using NeveMedia.Application.Recording;
using NeveMedia.Infrastructure.Media;
using NeveMedia.Infrastructure.Storage;
using DomainState = NeveMedia.Domain.RecordingState;

namespace NeveMedia.Desktop.Services.Recording;

public sealed class RecordingController : IRecordingController, IRecordingAudioTelemetry
{
    private readonly Dispatcher dispatcher;
    private readonly Func<bool> workerExists;
    private readonly Func<RecorderProcessHost> createHost;
    private readonly Func<Task<RecordingStorage>> getStorage;
    private RecordingService? service;
    private RecordingArtifact? result;
    private Task<RecordingArtifact?>? stop;
    private bool starting, disposed, userStop;
    private object? audioSession;
    private (object Session, NeveMedia.Recorder.Protocol.RecorderAudioMeter Meter)? pendingMeter;
    private readonly object meterLock = new();
    private bool meterDispatchPending;
    public NeveMedia.Recorder.Protocol.RecorderAudioMeter? AudioMeter { get; private set; }
    public RecordingController() : this(Dispatcher.CurrentDispatcher) { }
    public RecordingController(Dispatcher dispatcher, Action<string>? notice = null, Action<RecordingArtifact>? automaticResult = null)
        : this(dispatcher, () => File.Exists(WorkerPath), () => new RecorderProcessHost(new(WorkerPath)),
            () => RecordingStorage.Current, notice, automaticResult) { }
    internal RecordingController(Dispatcher dispatcher, Func<bool> workerExists, Func<RecorderProcessHost> createHost,
        Func<Task<RecordingStorage>> getStorage, Action<string>? notice = null, Action<RecordingArtifact>? automaticResult = null)
    {
        this.dispatcher = dispatcher;
        this.workerExists = workerExists;
        this.createHost = createHost;
        this.getStorage = getStorage;
        if (notice is not null) Notice += (_, message) => notice(message);
        if (automaticResult is not null) AutomaticResult += (_, artifact) => automaticResult(artifact);
    }
    public static string WorkerPath => Path.Combine(AppContext.BaseDirectory, "Recorder", "NeveMedia.Recorder.Worker.exe");
    public RecordingSnapshot Snapshot { get; private set; } = new(RecordingState.Idle, 0);
    public bool AudioMeterAvailable { get; private set; }
    public event EventHandler<RecordingSnapshot>? Changed;
    public event EventHandler<string>? Notice;
    public event EventHandler<RecordingArtifact>? AutomaticResult;

    public async Task Start(RecordingRequest request, CancellationToken cancellationToken = default)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        if (starting || Snapshot.State is RecordingState.Recording or RecordingState.Paused or RecordingState.Finalizing)
            throw new InvalidOperationException("Một phiên quay đang hoạt động.");
        // Validate the entire UI request before reserving capacity or launching a process.
        var validationDirectory = Path.Combine(Path.GetTempPath(), "NeveMedia-validation");
        try
        {
            RecorderBackend.Map(request, new(validationDirectory, Path.Combine(validationDirectory, "capture.partial"),
                Path.Combine(validationDirectory, "video.mp4"), Guid.NewGuid().ToString()));
            if (!workerExists()) throw new FileNotFoundException("Thiếu Recorder worker bên cạnh ứng dụng.", WorkerPath);
        }
        catch { await CancelPrepare(); throw; }
        starting = true;
        try
        {
            if (service is not null) { Detach(service); await service.DisposeAsync(); }
            result = null; stop = null; userStop = false;
            var meterSession = new object(); audioSession = meterSession;
            AudioMeter = null; AudioMeterAvailable = false;
            var storage = await getStorage();
            service = new(storage.Store, storage.Leases, storage.Admission, storage.Roots, storage.Clock, storage.Quota,
                new RecorderBackend(request, await TakePreparedHostAsync(request, cancellationToken),
                    meter => QueueMeter(meterSession, meter), gap => Dispatch(() =>
                    {
                        if (audioSession == meterSession && Snapshot.State is RecordingState.Recording or RecordingState.Paused)
                            Notice?.Invoke(this, $"Gián đoạn âm thanh ({gap.SourceId}): {gap.Reason}. Video vẫn tiếp tục quay.");
                    })), new RecordingOutputProbe(),
                new RecordingDisk(), ProcessLivenessProbe.Current, readyRetention: storage.ReadyRetention);
            service.Changed += OnChanged; service.Completed += OnCompleted;
            long bytesPerSecond = checked(((long)request.VideoKbps + (request.SystemAudio || request.Microphone ? request.AudioKbps : 0)) * 1000 / 8);
            await Task.Run(() => service.StartAsync(new(request.SessionId, request.Source.Id, "custom", bytesPerSecond), cancellationToken));
        }
        catch
        {   // cancelled/failed start must not leave an idle worker or a half-built service behind (recovery files are kept by DisposeAsync)
            await CancelPrepare();
            if (service is { } failed) { Detach(failed); service = null; try { await failed.DisposeAsync(); } catch { } }
            throw;
        }
        finally { starting = false; }
    }
    // Warm-up while the countdown runs: open storage and launch+handshake the worker WITHOUT recording.
    // Prepare has no await before it publishes `prepared`, so overlapping calls on the UI thread cannot interleave.
    private sealed record Prepared(RecordingRequest Request, RecorderProcessHost Host, Task Connect, CancellationTokenSource Cts);
    private Prepared? prepared;
    public Task Prepare(RecordingRequest request, CancellationToken cancellationToken = default)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        var old = prepared; prepared = null;
        if (old is not null) _ = DisposePreparedAsync(old);          // replaced: release the previous worker in the background
        if (!workerExists()) return Task.CompletedTask;             // Start reports the real error
        _ = getStorage();                                          // lazy: SQLite open + roots registry
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var host = createHost();
        var connect = Task.Run(() => host.ConnectAsync(request.SessionId, cts.Token));
        prepared = new(request, host, connect, cts);
        return Task.CompletedTask;
    }
    public Task CancelPrepare()
    {
        var old = prepared; prepared = null;
        return old is null ? Task.CompletedTask : DisposePreparedAsync(old);
    }
    private static async Task DisposePreparedAsync(Prepared warm)
    {
        try { warm.Cts.Cancel(); } catch (ObjectDisposedException) { }
        try { await warm.Connect; } catch { /* handshake cancelled or worker failed to start */ }
        await Task.Run(async () => await warm.Host.DisposeAsync());
        warm.Cts.Dispose();
    }
    private async Task<RecorderProcessHost> TakePreparedHostAsync(RecordingRequest request, CancellationToken cancellationToken)
    {
        var warm = prepared; prepared = null;
        if (warm is not null && warm.Request == request)
        {
            try { await warm.Connect.WaitAsync(cancellationToken); warm.Cts.Dispose(); return warm.Host; }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {   // Start was cancelled while the warm worker was still handshaking: abort the handshake now, do not wait for the connect timeout
                await DisposePreparedAsync(warm); throw;
            }
            catch { await DisposePreparedAsync(warm); }              // fall back to a cold launch
        }
        else if (warm is not null) await DisposePreparedAsync(warm);
        return createHost();
    }    public Task Pause() => service is { } active ? Task.Run(active.PauseAsync) : Task.CompletedTask;
    public Task Resume() => service is { } active ? Task.Run(active.ResumeAsync) : Task.CompletedTask;
    public Task<RecordingArtifact?> Stop()
    {
        dispatcher.VerifyAccess(); userStop = true;
        return stop ??= StopCore();
    }
    private async Task<RecordingArtifact?> StopCore()
    {
        if (service is null) return null;
        var artifact = await Task.Run(service.StopAsync);
        if (artifact is null) return null;
        return result ??= Map(artifact);
    }
    public Task Cancel() => service is { } active ? Task.Run(active.CancelAsync) : Task.CompletedTask;
    private RecordingArtifact Map(NeveMedia.Domain.MediaArtifact value)
    {
        var info = service!.MediaInfo!;
        return new(value.Id, value.Path, info.DurationUs, info.Bytes, info.Width, info.Height, false);
    }
    private void OnChanged(object? sender, RecordingUpdate update) => Dispatch(() =>
    {
        if (sender != service) return;
        var state = update.State switch
        {
            DomainState.Recording => RecordingState.Recording, DomainState.Paused => RecordingState.Paused,
            DomainState.Stopping or DomainState.Finalizing => RecordingState.Finalizing,
            DomainState.Completed => RecordingState.Ready, DomainState.Failed or DomainState.Cancelled => RecordingState.Canceled,
            _ => RecordingState.Idle
        };
        if (state != RecordingState.Recording) AudioMeter = null;
        AudioMeterAvailable = AudioMeter is { SystemPeak: not null } or { MicrophonePeak: not null };
        Snapshot = new(state, update.DurationUs, (AudioMeter?.SystemPeak ?? 0) * 100, (AudioMeter?.MicrophonePeak ?? 0) * 100);
        Changed?.Invoke(this, Snapshot);
        if (update.Message is { } message) Notice?.Invoke(this, message);
    });
    private void QueueMeter(object session, NeveMedia.Recorder.Protocol.RecorderAudioMeter meter)
    {
        lock (meterLock)
        {
            pendingMeter = (session, meter);
            if (meterDispatchPending) return;
            meterDispatchPending = true;
        }
        Dispatch(() =>
        {
            (object Session, NeveMedia.Recorder.Protocol.RecorderAudioMeter Meter)? latest;
            lock (meterLock) { latest = pendingMeter; pendingMeter = null; meterDispatchPending = false; }
            if (latest is not { } sample || sample.Session != audioSession || Snapshot.State != RecordingState.Recording) return;
            AudioMeter = sample.Meter;
            AudioMeterAvailable = AudioMeter.SystemPeak is not null || AudioMeter.MicrophonePeak is not null;
            Snapshot = Snapshot with { SystemAudioLevel = (AudioMeter.SystemPeak ?? 0) * 100,
                MicrophoneLevel = (AudioMeter.MicrophonePeak ?? 0) * 100 };
            Changed?.Invoke(this, Snapshot);
        });
    }
    private void OnCompleted(object? sender, NeveMedia.Domain.MediaArtifact artifact) => Dispatch(() =>
    {
        if (sender != service) return;
        result = Map(artifact);
        if (!userStop) AutomaticResult?.Invoke(this, result);
    });
    private void Dispatch(Action action)
    {
        if (disposed || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess()) action(); else dispatcher.BeginInvoke(action);
    }
    private void Detach(RecordingService value) { value.Changed -= OnChanged; value.Completed -= OnCompleted; }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        audioSession = null; AudioMeter = null; AudioMeterAvailable = false;
        if (prepared is { } warm) { prepared = null; Task.Run(async () => await warm.Host.DisposeAsync()).GetAwaiter().GetResult(); }
        // The application host normally awaits Stop. Disposal is the emergency recovery-preserving path.
        if (service is not null) { Detach(service); Task.Run(async () => await service.DisposeAsync()).GetAwaiter().GetResult(); }
    }
}
