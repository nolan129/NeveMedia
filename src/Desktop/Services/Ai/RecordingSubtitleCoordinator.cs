using System.Diagnostics;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Observes recorder states only. All live startup, shutdown and persistence run off the UI thread.</summary>
public sealed class RecordingSubtitleCoordinator : IDisposable
{
    private readonly ILiveSubtitleService live;
    private readonly IRecordedSubtitleService save;
    private readonly RecordingSubtitleCapture capture;
    private readonly IRecordingController recorder;
    private readonly Func<bool> busy;
    private readonly Action<Action> dispatch;
    private readonly Action<string> warning;
    private readonly Action<bool> ownership;
    private readonly Func<long> now;
    private readonly TimeSpan grace;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly object gate = new();
    private Run? current;
    private Task operation = Task.CompletedTask;
    private bool disposed;
    private sealed class Run(LiveSubtitleRequest request)
    {
        public readonly LiveSubtitleRequest Request = request;
        public readonly CancellationTokenSource Startup = new();
        public readonly TaskCompletionSource<RecordingArtifact?> End = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<PauseSpan> Pauses = [];
        public long? RecStart, LiveStart, PauseStart, RecStop;
        public RecordingState State;
        public bool Started, Owns;
        public string? Failure;
    }
    public RecordingSubtitleCoordinator(IRecordingController recorder, ILiveSubtitleService live, IRecordedSubtitleService save,
        RecordingSubtitleCapture capture, Func<bool> busy, Action<Action> dispatch, Action<string> warning,
        Action<bool> ownership, Func<long>? monotonicMicroseconds = null, TimeSpan? stopGrace = null)
    {
        this.recorder = recorder; this.live = live; this.save = save; this.capture = capture;
        this.busy = busy; this.dispatch = dispatch; this.warning = warning; this.ownership = ownership;
        now = monotonicMicroseconds ?? (() => clock.Elapsed.Ticks / 10);
        grace = stopGrace ?? TimeSpan.FromSeconds(3);
        recorder.Changed += Changed; capture.Started += CaptureStarted; live.StatusChanged += LiveStatusChanged;
    }
    private void LiveStatusChanged(LiveStatus status)
    {
        if (status.State != "failed") return;
        lock (gate) if (current is { Owns: true } r)
        {
            r.Failure = status.Message ?? "AI gặp lỗi";
            Warn(r.Failure);
        }
    }
    public event Action<string, SubtitleResult>? Completed;
    public bool IsArmed { get { lock (gate) return current is not null; } }
    public Task Completion { get { lock (gate) return operation; } }
    public bool Arm(LiveSubtitleRequest request)
    {
        lock (gate)
        {
            if (disposed) return false;
            if (current is not null || !operation.IsCompleted)
            { dispatch(() => warning("Không bật được phụ đề: AI đang bận; bản quay vẫn bình thường")); return false; }
            current = new(request); return true;
        }
    }
    private void CaptureStarted()
    {
        long stamp = now();
        lock (gate) if (current is { Started: true } r) r.LiveStart ??= stamp;
    }
    private void Changed(object? sender, RecordingSnapshot snapshot)
    {
        long stamp = now();
        lock (gate)
        {
            if (current is not { } r) return;
            if (snapshot.State == RecordingState.Recording && r.RecStart is null)
            {
                r.RecStart = stamp; r.Started = true;
                operation = Task.Run(() => RunAsync(r));
            }
            if (snapshot.State == RecordingState.Paused && r.State != RecordingState.Paused) r.PauseStart = stamp;
            if (r.PauseStart is { } pause && snapshot.State is RecordingState.Recording or RecordingState.Finalizing or RecordingState.Ready or RecordingState.Canceled)
            {
                if (r.RecStart is { } start && stamp > pause) r.Pauses.Add(new(Math.Max(0, pause - start), stamp - start));
                r.PauseStart = null;
            }
            if (snapshot.State is RecordingState.Finalizing or RecordingState.Ready or RecordingState.Canceled) r.RecStop ??= stamp;
            r.State = snapshot.State;
            if (snapshot.State == RecordingState.Canceled) r.End.TrySetResult(null);
        }
    }
    /// <summary>Called after Ready. Returns immediately; callers must never await Completion on the video path.</summary>
    public bool Complete(RecordingArtifact artifact)
    {
        lock (gate)
        {
            if (current is not { Started: true } r) return false;
            r.RecStop ??= now(); r.End.TrySetResult(artifact); return true;
        }
    }
    public void Cancel()
    {
        lock (gate)
        {
            if (current is not { } r) return;
            r.End.TrySetResult(null);
            if (!r.Started) { current = null; r.Startup.Dispose(); }
        }
    }
    private async Task RunAsync(Run r)
    {
        bool owns = false;
        string? error = null;
        Task startup = Task.CompletedTask, stopped = Task.CompletedTask;
        try
        {
            if (!r.End.Task.IsCompleted)
            {
                if (live.IsRunning || busy()) throw new InvalidOperationException("AI đang bận");
                // The service's admission check is synchronous. A thrown Busy must never grant us ownership.
                startup = live.StartAsync(r.Request, r.Startup.Token);
                owns = true; lock (gate) r.Owns = true;
                dispatch(() => ownership(true));
                await Task.WhenAny(startup, r.End.Task).ConfigureAwait(false);
                if (startup.IsCompleted)
                {
                    try { await startup.ConfigureAwait(false); }
                    catch (Exception e) { error = Reason(e); Warn(error); }
                }
            }
        }
        catch (Exception e) { error = Reason(e); Warn(error); }
        try
        {
            var artifact = await r.End.Task.ConfigureAwait(false);
            if (owns)
            {
                if (!startup.IsCompleted) r.Startup.Cancel();
                stopped = StopOwnedAsync();
                try { await stopped.WaitAsync(grace).ConfigureAwait(false); }
                catch (TimeoutException) { /* Snapshot the best final revision after the bounded grace. */ }
                catch (Exception e) { error ??= Reason(e); Warn(error); }
            }
            if (artifact is null) return;
            SubtitleResult result;
            long? liveStart, recStart; long stop; PauseSpan[] pauses;
            lock (gate) { liveStart = r.LiveStart; recStart = r.RecStart; stop = r.RecStop ?? now(); pauses = r.Pauses.ToArray(); error ??= r.Failure; }
            if (!owns || error is not null && liveStart is null) result = new(false, null, [], 0, error ?? "Phụ đề chưa sẵn sàng");
            else
            {
                var cues = liveStart is null || recStart is null ? [] : RecordingSubtitleTimeline.Map(live.SnapshotFinalCues(), liveStart.Value,
                    recStart.Value, stop, pauses, artifact.DurationMicroseconds);
                result = cues.Count == 0 ? error is null ? new(true, null, [], 0, "Không nhận được lời thoại") : new(false, null, [], 0, error) :
                    await save.SaveRecordedCuesAsync(artifact.Id, cues, true, true, true, CancellationToken.None).ConfigureAwait(false);
            }
            dispatch(() => Completed?.Invoke(artifact.Id, result));
        }
        catch (Exception e)
        {
            string reason = Reason(e); Warn(reason);
            if (r.End.Task.IsCompletedSuccessfully && r.End.Task.Result is { } artifact)
                dispatch(() => Completed?.Invoke(artifact.Id, new(false, null, [], 0, reason)));
        }
        finally
        {
            // Keep ownership until teardown really ends, even when the 3 s export grace expired.
            // That prevents another live session from clearing this session's retained cues.
            try { await stopped.ConfigureAwait(false); await startup.ConfigureAwait(false); }
            catch (Exception) { /* The recording warning/result above already reports failures. */ }
            if (owns) dispatch(() => ownership(false));
            lock (gate) if (ReferenceEquals(current, r)) current = null;
            r.Startup.Dispose();
        }
        async Task StopOwnedAsync()
        {
            // Stop cancels admitted startup as well; do not wait for model loading first.
            await live.StopAsync().ConfigureAwait(false);
        }
    }
    private void Warn(string reason) => dispatch(() => warning("Không bật được phụ đề: " + reason + "; bản quay vẫn bình thường"));
    private static string Reason(Exception e) => e is OperationCanceledException ? "Phụ đề đã dừng trước khi sẵn sàng" :
        e is InvalidOperationException or System.IO.IOException ? e.Message : "AI hoặc thiết bị âm thanh gặp lỗi";
    public void Dispose()
    {
        disposed = true; recorder.Changed -= Changed; capture.Started -= CaptureStarted; live.StatusChanged -= LiveStatusChanged; Cancel();
    }
}
