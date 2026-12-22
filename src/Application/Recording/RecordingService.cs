using System.Diagnostics;
using System.Text.Json;
using NeveMedia.Domain;

namespace NeveMedia.Application.Recording;

/// <summary>Single-session coordinator. Media work never runs inside the storage coordinator.</summary>
public sealed class RecordingService : IAsyncDisposable
{
    private readonly IArtifactStore store;
    private readonly IArtifactLeaseManager leases;
    private readonly JobAdmissionService admission;
    private readonly ICacheRoots roots;
    private readonly IClock clock;
    private readonly QuotaPolicy quota;
    private readonly IRecordingBackend backend;
    private readonly IRecordingOutputProbe probe;
    private readonly IRecordingDisk disk;
    private readonly ProcessIdentity owner;
    private readonly SemaphoreSlim gate = new(1);
    private readonly object stopLock = new();
    private readonly object closeLock = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly TimeSpan pollingInterval;
    private readonly TimeSpan readyRetention;
    private Task<MediaArtifact?>? stop;
    private Task? events, monitoring;
    private RecordingSession? session;
    private MediaArtifact? artifact, retainedSource;
    private Job? job;
    private OperationLease? lease;
    private long budget, runway, pauseStart, usedBefore;
    private bool terminal, warned, cancelRequested, disposed;
    private Task? close;
    public RecordingPaths? Paths { get; private set; }
    public RecordingUpdate Snapshot { get; private set; } = new(RecordingState.Idle);
    public RecordingMediaInfo? MediaInfo { get; private set; }
    public event EventHandler<RecordingUpdate>? Changed;
    public event EventHandler<MediaArtifact>? Completed;

    public RecordingService(IArtifactStore store, IArtifactLeaseManager leases, JobAdmissionService admission,
        ICacheRoots roots, IClock clock, QuotaPolicy quota, IRecordingBackend backend,
        IRecordingOutputProbe probe, IRecordingDisk disk, ProcessIdentity owner, TimeSpan? pollingInterval = null,
        TimeSpan? readyRetention = null)
    {
        this.store = store; this.leases = leases; this.admission = admission; this.roots = roots;
        this.clock = clock; this.quota = quota; this.backend = backend; this.probe = probe;
        this.disk = disk; this.owner = owner;
        this.pollingInterval = pollingInterval ?? TimeSpan.FromSeconds(1);
        this.readyRetention = readyRetention ?? RetentionPolicy.ReadyRetention;
        if (this.readyRetention != TimeSpan.FromHours(24) && this.readyRetention != TimeSpan.FromHours(48) &&
            this.readyRetention != TimeSpan.FromDays(7)) throw new ArgumentOutOfRangeException(nameof(readyRetention));
    }

    public async Task StartAsync(RecordingPlan plan, CancellationToken ct = default)
    {
        EntityId.Validate(plan.SessionId);
        if (plan.BytesPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(plan));
        await gate.WaitAsync(ct);
        if (disposed || session is not null)
        {
            gate.Release();
            ObjectDisposedException.ThrowIf(disposed, this);
            throw new InvalidOperationException("A recording session is single-use.");
        }
        try
        {
            var directory = Path.Combine(roots.ManagedRoots[0], "Sessions", plan.SessionId);
            Paths = new(directory, Path.Combine(directory, "capture.partial"), Path.Combine(directory, "video.mp4"), EntityId.New());
            roots.EnsureManagedPath(Paths.PartialPath); roots.EnsureManagedPath(Paths.OutputPath);
            if (Directory.Exists(directory)) throw new IOException("Refusing to reuse an existing session directory.");
            // A ten-second runway includes muxing overhead and time to stop/flush before the limit.
            runway = checked(Math.Max(4 * 1024 * 1024, plan.BytesPerSecond * 12));
            var capacity = await store.ExecuteAsync(s =>
            {
                long used = 0;
                for (int offset = 0; ; offset += 100)
                {
                    var page = s.ListArtifacts(offset);
                    used = checked(used + page.Where(a => a.Ownership == ArtifactOwnership.ManagedTemporary &&
                        a.State is not (ArtifactState.Deleted or ArtifactState.Missing)).Sum(a => a.Bytes));
                    if (page.Count < 100) break;
                }
                var activeJobs = s.GetJobs().Where(j => j.IsActive).Select(j => j.Id).ToHashSet();
                var reserved = (JsonSerializer.Deserialize<List<JobReservation>>(s.GetSetting("storage.jobReservations.v1") ?? "[]") ?? [])
                    .Where(r => activeJobs.Contains(r.JobId)).Sum(r => checked(r.SourceBytes + r.OutputBytes));
                usedBefore = checked(used + reserved);
                return Task.FromResult(Math.Min(quota.QuotaBytes - used - reserved,
                    disk.FreeBytes(directory) - quota.MinimumFreeBytes - reserved));
            }, ct);
            budget = Math.Max(runway, (capacity - runway) / 2);
            job = new(EntityId.New(), "Recording", JobState.Queued, [], Paths.ArtifactId, 100, 0, false, null,
                owner, [Paths.PartialPath, Paths.OutputPath]);
            var decision = await admission.TryAdmitAsync(job, budget, checked(budget + runway),
                [new(Path.GetPathRoot(directory)!, disk.FreeBytes(directory), 0, budget, checked(budget + runway))], ct);
            if (!decision.Accepted)
            {
                job = null;
                throw new IOException($"Không đủ dung lượng để quay ({decision.Reason}). Hãy lưu/dọn clip cũ, tăng quota hoặc đổi ổ cache.");
            }
            session = new(plan.SessionId, RecordingState.Preparing, [plan.SourceId], plan.Preset,
                clock.UtcNow, Stopwatch.GetTimestamp(), [], Paths.ArtifactId);
            artifact = new(Paths.ArtifactId, 1, Paths.PartialPath, ArtifactOwnership.ManagedTemporary, clock.UtcNow)
            { SessionId = plan.SessionId, Kind = ArtifactKind.Video };
            await PersistAsync();
            lease = await leases.AcquireAsync(artifact.Id, artifact.Revision, LeaseKind.Capture, owner, job.Id, ct);
            Directory.CreateDirectory(directory);
            job = job.TransitionTo(JobState.Running);
            await PersistAsync();
            await backend.StartAsync(Paths, ct);
            session = session.TransitionTo(RecordingState.Recording);
            await PersistAsync();
            // The admission reserves all remaining capacity for this recording, so decision.Warn fires even on an empty cache; warn on real usage only.
            warned = OverEightyPercent(0);
            Publish(new(RecordingState.Recording, Message: warned ? QuotaWarning : null));
            events = PumpAsync();
            monitoring = MonitorAsync();
        }
        catch (Exception error)
        {
            if (session is not null && !terminal) await RecoverAsync(error, ct.IsCancellationRequested);
            else if (job is not null)
            {
                job = job.TransitionTo(JobState.Failed) with { ErrorCode = error.Message };
                await store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); });
            }
            await CloseBackendAsync();
            throw;
        }
        finally { gate.Release(); }
    }

    public Task PauseAsync() => ChangePauseAsync(true);
    public Task ResumeAsync() => ChangePauseAsync(false);
    private async Task ChangePauseAsync(bool pause)
    {
        await gate.WaitAsync();
        try
        {
            if (terminal || session is null || session.State != (pause ? RecordingState.Recording : RecordingState.Paused)) return;
            if (pause) await backend.PauseAsync(); else await backend.ResumeAsync();
            if (pause) pauseStart = MonotonicUs();
            else session = session with { PauseSpans = session.PauseSpans.Append(new PauseSpan(pauseStart, MonotonicUs())).ToArray() };
            session = session.TransitionTo(pause ? RecordingState.Paused : RecordingState.Recording);
            await PersistAsync();
            Publish(Snapshot with { State = session.State });
        }
        catch (Exception error) { await RecoverAsync(error, false); await CloseBackendAsync(); throw; }
        finally { gate.Release(); }
    }

    public Task<MediaArtifact?> StopAsync()
    {
        lock (stopLock) return stop ??= StopCoreAsync();
    }
    private async Task<MediaArtifact?> StopCoreAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (terminal) return artifact?.State == ArtifactState.Ready ? artifact : null;
            if (session?.State is not (RecordingState.Recording or RecordingState.Paused)) return null;
            session = session.TransitionTo(RecordingState.Stopping);
            await PersistAsync();
            session = session.TransitionTo(RecordingState.Finalizing);
            artifact = artifact!.TransitionTo(ArtifactState.Finalizing);
            await PersistAsync();
            Publish(Snapshot with { State = RecordingState.Finalizing });
        }
        catch (Exception error)
        {
            if (!terminal && session is not null) await RecoverAsync(error, false);
            throw;
        }
        finally { gate.Release(); }
        try
        {
            var output = await backend.StopAsync();
            if (output.ArtifactId != Paths!.ArtifactId || !string.Equals(Path.GetFullPath(output.Path), Paths.OutputPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Worker returned an unexpected artifact or path.");
            roots.EnsureManagedPath(output.Path);
            var info = probe.Read(output.Path);
            if (info.DurationUs <= 0 || info.Bytes <= 0 || info.Width < 2 || info.Height < 2)
                throw new InvalidDataException("Output media metadata is invalid.");
            await gate.WaitAsync();
            try
            {
                if (terminal || cancelRequested) return null;
                MediaInfo = info;
                artifact = new RetentionPolicy(clock).OnReady((artifact! with
                {
                    Path = output.Path, Bytes = info.Bytes, DurationUs = info.DurationUs,
                    Streams = [new("video", "h264", info.Width, info.Height)], IntegrityStatus = IntegrityStatus.Verified
                }).TransitionTo(ArtifactState.Ready));
                if (clock.UtcNow + readyRetention > artifact.RetainUntilUtc)
                    artifact = artifact with { RetainUntilUtc = clock.UtcNow + readyRetention };
                long sourceBytes = disk.LengthIfPresent(Paths.PartialPath);
                if (sourceBytes > 0)
                    retainedSource = new(EntityId.New(), 1, Paths.PartialPath, ArtifactOwnership.ManagedTemporary, clock.UtcNow, ArtifactState.Recoverable)
                    {
                        SessionId = session!.Id, ParentId = artifact.Id, Kind = ArtifactKind.Video,
                        Bytes = sourceBytes, DurationUs = info.DurationUs, RetainUntilUtc = artifact.RetainUntilUtc,
                        CleanupDeferredReason = "Capture source retained after successful finalization."
                    };
                session = session!.TransitionTo(RecordingState.Completed);
                job = job!.TransitionTo(JobState.Succeeded) with { Progress = 1 };
                await PersistAsync();
                await ReleaseLeaseAsync(); terminal = true;
                Publish(new(RecordingState.Completed, info.DurationUs));
                Completed?.Invoke(this, artifact);
                return artifact;
            }
            finally { gate.Release(); }
        }
        catch (Exception error)
        {
            await gate.WaitAsync();
            try { if (!terminal) await RecoverAsync(error, cancelRequested); }
            finally { gate.Release(); }
            if (cancelRequested) return null;
            throw;
        }
        finally { await CloseBackendAsync(); }
    }

    public async Task CancelAsync()
    {
        if (terminal) return;
        cancelRequested = true;
        try { await backend.CancelAsync(); }
        catch (Exception error) when (session is not null)
        {
            await gate.WaitAsync();
            try { if (!terminal) await RecoverAsync(error, true); }
            finally { gate.Release(); }
        }
        await gate.WaitAsync();
        try { if (!terminal && session is not null) await RecoverAsync(new OperationCanceledException("Đã hủy; giữ file để khôi phục."), true); }
        finally { gate.Release(); }
        await CloseBackendAsync();
    }

    /// <summary>Also callable by a host/test; a periodic check runs even when Progress stops arriving.</summary>
    public async Task CheckCapacityAsync()
    {
        bool shouldStop = false;
        await gate.WaitAsync();
        try
        {
            if (terminal || session?.State is not (RecordingState.Recording or RecordingState.Paused)) return;
            long bytes = disk.LengthIfPresent(Paths!.PartialPath);
            artifact = artifact! with { Bytes = bytes };
            await PersistAsync();
            if (lease is not null) await leases.HeartbeatAsync(lease.Id, owner);
            shouldStop = bytes >= budget - runway || disk.FreeBytes(Paths.PartialPath) <= quota.MinimumFreeBytes + bytes + runway;
            if (shouldStop || !warned && OverEightyPercent(bytes))
            {
                warned = true;
                Publish(Snapshot with { Message = shouldStop ? "Sắp chạm giới hạn dung lượng; đang dừng và hoàn tất phần đã quay." : QuotaWarning });
            }
        }
        finally { gate.Release(); }
        if (shouldStop) await StopAsync();
    }

    private const string QuotaWarning = "Dữ liệu tạm đã dùng quá 80% hạn mức; hãy lưu hoặc dọn bớt clip cũ.";
    private bool OverEightyPercent(long recorded) => ((decimal)usedBefore + recorded) * 5 > (decimal)quota.QuotaBytes * 4;

    private async Task MonitorAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(pollingInterval);
            while (await timer.WaitForNextTickAsync(lifetime.Token)) await CheckCapacityAsync();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { await HandleFailureAsync(error); }
    }
    private async Task PumpAsync()
    {
        try
        {
            await foreach (var update in backend.Events(lifetime.Token))
            {
                await gate.WaitAsync();
                try
                {
                    if (terminal) continue;
                    if (update.TerminalFailure) await RecoverAsync(new IOException(update.Message ?? "Worker đã dừng."), false);
                    else if (session is not null)
                        Publish(update with { State = session.State, DurationUs = Math.Max(Snapshot.DurationUs, update.DurationUs) });
                }
                finally { gate.Release(); }
                if (terminal) { await CloseBackendAsync(); break; }
            }
            if (!terminal && !lifetime.IsCancellationRequested) await HandleFailureAsync(new IOException("Worker đã đóng luồng sự kiện trước ArtifactReady."));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { await HandleFailureAsync(error); }
    }
    private async Task HandleFailureAsync(Exception error)
    {
        await gate.WaitAsync();
        try { if (!terminal && session is not null) await RecoverAsync(error, cancelRequested); }
        finally { gate.Release(); }
        await CloseBackendAsync();
    }
    private async Task RecoverAsync(Exception error, bool cancelled)
    {
        if (artifact is null || session is null || job is null || terminal) return;
        // Stop the writer before releasing either its capacity reservation or its operation lease.
        await CloseBackendAsync();
        // The known partial/output paths were persisted before capture. Never trust a worker's arbitrary recovery path.
        string path = disk.LengthIfPresent(Paths!.PartialPath) > 0 ? Paths.PartialPath : Paths.OutputPath;
        artifact = new RetentionPolicy(clock).OnRecoverable(artifact.TransitionTo(ArtifactState.Recoverable) with
        { Path = path, Bytes = checked(disk.LengthIfPresent(Paths.PartialPath) + disk.LengthIfPresent(Paths.OutputPath)), CleanupDeferredReason = error.Message });
        session = session.TransitionTo(cancelled && session.State is RecordingState.Preparing or RecordingState.Recording or RecordingState.Paused
            ? RecordingState.Cancelled : RecordingState.Failed);
        if (cancelled && job.State == JobState.Running)
        {
            job = job.TransitionTo(JobState.Cancelling);
            await store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); });
        }
        job = job.TransitionTo(cancelled ? JobState.Cancelled : JobState.Failed) with { CancelRequested = cancelled, ErrorCode = error.Message };
        await PersistAsync();
        await ReleaseLeaseAsync(); terminal = true;
        Publish(new(session.State, Snapshot.DurationUs, Message: $"{error.Message} File được giữ để khôi phục: {path}", RecoveryPath: path, TerminalFailure: !cancelled));
    }
    private Task PersistAsync() => store.ExecuteAsync(async s =>
    {
        await s.AtomicAsync(() =>
        {
            s.SaveSession(session!);
            s.SaveArtifact(artifact!, retainedSource is null
                ? [new(artifact!.Id, Paths!.PartialPath, ArtifactOwnership.ManagedTemporary), new(artifact.Id, Paths.OutputPath, ArtifactOwnership.ManagedTemporary)]
                : [new(artifact!.Id, Paths!.OutputPath, ArtifactOwnership.ManagedTemporary)]);
            if (retainedSource is not null) s.SaveArtifact(retainedSource, [new(retainedSource.Id, Paths!.PartialPath, ArtifactOwnership.ManagedTemporary)]);
            s.SaveJob(job!);
            return Task.CompletedTask;
        });
        return true;
    });
    private async Task ReleaseLeaseAsync()
    {
        if (lease is null) return;
        await leases.ReleaseAsync(lease.Id, owner); lease = null;
    }
    private void Publish(RecordingUpdate update) { Snapshot = update; Changed?.Invoke(this, update); }
    private long MonotonicUs() => checked((long)((decimal)(Stopwatch.GetTimestamp() - session!.MonotonicOrigin) * 1_000_000 / Stopwatch.Frequency));
    private Task CloseBackendAsync()
    {
        lock (closeLock)
        {
            if (close is not null) return close;
            lifetime.Cancel();
            return close = backend.DisposeAsync().AsTask();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        if (session is not null && !terminal) await CancelAsync();
        await CloseBackendAsync();
        if (events is not null) await events;
        if (monitoring is not null) await monitoring;
        lifetime.Dispose();
    }
}
