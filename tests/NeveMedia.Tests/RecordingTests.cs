using System.Threading.Channels;
using NeveMedia.Application;
using NeveMedia.Application.Recording;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public sealed class RecordingTests
{
    private sealed class Disk : IRecordingDisk
    {
        public long Free { get; set; } = 20L * 1024 * 1024 * 1024;
        public long? SizeOverride { get; set; }
        public long FreeBytes(string path) => Free;
        public long LengthIfPresent(string path) => SizeOverride ?? (File.Exists(path) ? new FileInfo(path).Length : 0);
    }
    private sealed class Probe : IRecordingOutputProbe
    {
        public bool Fail { get; set; }
        public RecordingMediaInfo Read(string path) => Fail ? throw new InvalidDataException("bad mp4") : new(12_345_678, new FileInfo(path).Length, 1280, 720);
    }
    private sealed class Backend : IRecordingBackend
    {
        public readonly Channel<RecordingUpdate> Channel = System.Threading.Channels.Channel.CreateUnbounded<RecordingUpdate>();
        public RecordingPaths? Paths;
        public int Starts, Stops, Pauses, Resumes, Cancels, Disposals;
        public bool FailStart, FailStop, WrongPath, WrongId;
        public TaskCompletionSource? StopHold;
        public readonly TaskCompletionSource StopEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task StartAsync(RecordingPaths paths, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Starts++; Paths = paths;
            File.WriteAllText(paths.PartialPath, "recorded fragments");
            if (FailStart) throw new IOException("start failed");
            return Task.CompletedTask;
        }
        public Task PauseAsync() { Pauses++; return Task.CompletedTask; }
        public Task ResumeAsync() { Resumes++; return Task.CompletedTask; }
        public async Task<RecordingOutput> StopAsync()
        {
            Stops++; StopEntered.TrySetResult();
            if (StopHold is not null) await StopHold.Task;
            if (FailStop) throw new IOException("worker exited");
            File.WriteAllText(Paths!.OutputPath, "valid completed media");
            return new(WrongId ? EntityId.New() : Paths.ArtifactId, WrongPath ? Paths.PartialPath : Paths.OutputPath);
        }
        public Task CancelAsync() { Cancels++; StopHold?.TrySetException(new OperationCanceledException()); return Task.CompletedTask; }
        public IAsyncEnumerable<RecordingUpdate> Events(CancellationToken ct) => Channel.Reader.ReadAllAsync(ct);
        public ValueTask DisposeAsync() { Disposals++; Channel.Writer.TryComplete(); return ValueTask.CompletedTask; }
    }
    private sealed class Setup : IAsyncDisposable
    {
        public StorageFixture Storage { get; } = new();
        public Backend Backend { get; } = new();
        public Disk Disk { get; } = new();
        public Probe Probe { get; } = new();
        public RecordingService Service { get; }
        public RecordingPlan Plan { get; } = new(EntityId.New(), "monitor-1", "quickSend", 133_000);
        public Setup(QuotaPolicy? quota = null)
        {
            quota ??= new();
            Service = new(Storage.Store, Storage.Leases, new(Storage.Store, Storage.Cleanup, quota), Storage.Roots,
                Storage.Clock, quota, Backend, Probe, Disk, Storage.Owner, TimeSpan.FromHours(1));
        }
        public Task Start() => Service.StartAsync(Plan);
        public async Task<MediaArtifact> Artifact() => await Storage.Get(Service.Paths!.ArtifactId);
        public async ValueTask DisposeAsync() { await Service.DisposeAsync(); Storage.Dispose(); }
    }

    [Fact] public async Task StartPersistsWritingSessionAndManifestBeforeCapture()
    {
        await using var f = new Setup(); await f.Start();
        Assert.Equal(ArtifactState.Writing, (await f.Artifact()).State);
        Assert.Equal(RecordingState.Recording, f.Service.Snapshot.State);
        Assert.Equal(f.Plan.SessionId, Assert.Single(f.Storage.Manifests.ReadAll()).Session.Id);
        Assert.Equal(1, f.Backend.Starts);
    }
    [Fact] public async Task CaptureHoldsLeaseAndActiveReservation()
    {
        await using var f = new Setup(); await f.Start();
        await f.Storage.Store.ExecuteAsync(s =>
        {
            Assert.Equal(LeaseKind.Capture, Assert.Single(s.GetLeases()).Kind);
            Assert.Equal(JobState.Running, Assert.Single(s.GetJobs()).State);
            Assert.Contains(s.GetJobs()[0].Id, s.GetSetting("storage.jobReservations.v1")); return Task.FromResult(true);
        });
    }
    [Fact] public async Task StartStopPublishesVerifiedReady()
    {
        await using var f = new Setup(); await f.Start();
        var result = await f.Service.StopAsync();
        Assert.NotNull(result); result.EnsureReady();
        Assert.Equal(f.Service.Paths!.OutputPath, result.Path);
        Assert.Equal(12_345_678, result.DurationUs);
        Assert.Equal(RecordingState.Completed, f.Service.Snapshot.State);
        Assert.Equal(1280, f.Service.MediaInfo!.Width);
    }
    [Fact] public async Task ReadyRetentionStartsAtPublication()
    {
        await using var f = new Setup(); await f.Start(); f.Storage.Clock.Advance(TimeSpan.FromHours(2));
        var result = await f.Service.StopAsync();
        Assert.Equal(f.Storage.Clock.UtcNow.AddHours(24), result!.RetainUntilUtc);
    }
    [Fact] public async Task StopReleasesLeaseAndReservationJob()
    {
        await using var f = new Setup(); await f.Start(); await f.Service.StopAsync();
        await f.Storage.Store.ExecuteAsync(s =>
        {
            Assert.Empty(s.GetLeases()); Assert.Equal(JobState.Succeeded, Assert.Single(s.GetJobs()).State);
            Assert.Equal(RecordingState.Completed, Assert.Single(s.GetSessions()).State); return Task.FromResult(true);
        });
        Assert.Equal(1, f.Backend.Disposals);
    }
    [Fact] public async Task StopWaitsForArtifactReadyAndCannotShareFinalizing()
    {
        await using var f = new Setup(); await f.Start(); f.Backend.StopHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = f.Service.StopAsync(); await f.Backend.StopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(task.IsCompleted); Assert.Equal(ArtifactState.Finalizing, (await f.Artifact()).State);
        Assert.Throws<InvalidOperationException>(() => (f.Artifact().GetAwaiter().GetResult()).EnsureReady());
        f.Backend.StopHold.SetResult(); await task;
    }
    [Fact] public async Task ConcurrentStopsShareExactlyOneFinalize()
    {
        await using var f = new Setup(); await f.Start();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => f.Service.StopAsync()));
        Assert.Equal(1, f.Backend.Stops); Assert.All(results, r => Assert.Same(results[0], r));
    }
    [Fact] public async Task RepeatedStopAfterReadyReturnsOriginal()
    {
        await using var f = new Setup(); await f.Start();
        var first = await f.Service.StopAsync(); f.Storage.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Same(first, await f.Service.StopAsync()); Assert.Equal(1, f.Backend.Stops);
    }
    [Fact] public async Task QuotaRefusalNeverLaunchesWorker()
    {
        await using var f = new Setup(new(1_000_000, 0));
        await Assert.ThrowsAsync<IOException>(() => f.Start());
        Assert.Equal(0, f.Backend.Starts); Assert.Empty(f.Storage.Manifests.ReadAll());
    }
    [Fact] public async Task DiskReserveRefusalNeverLaunchesWorker()
    {
        await using var f = new Setup(); f.Disk.Free = QuotaPolicy.DefaultReserveBytes;
        await Assert.ThrowsAsync<IOException>(() => f.Start()); Assert.Equal(0, f.Backend.Starts);
    }
    [Fact] public async Task WorkerDiesDuringCaptureKeepsRecoverable()
    {
        await using var f = new Setup(); await f.Start();
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Service.Changed += (_, u) => { if (u.TerminalFailure) failed.TrySetResult(); };
        await f.Backend.Channel.Writer.WriteAsync(new(RecordingState.Failed, Message: "worker died", TerminalFailure: true));
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State);
        Assert.True(File.Exists(f.Service.Paths!.PartialPath)); Assert.Null(await f.Service.StopAsync());
    }
    [Fact] public async Task WorkerDiesWhileStoppingKeepsRecovery()
    {
        await using var f = new Setup(); await f.Start(); f.Backend.FailStop = true;
        await Assert.ThrowsAsync<IOException>(() => f.Service.StopAsync());
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State); Assert.Equal(1, f.Backend.Stops);
    }
    [Fact] public async Task ProbeFailureNeverPublishesReady()
    {
        await using var f = new Setup(); await f.Start(); f.Probe.Fail = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => f.Service.StopAsync());
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State);
        Assert.True(File.Exists(f.Service.Paths!.OutputPath));
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task UnexpectedWorkerIdentityOrPathRejected(bool wrongId)
    {
        await using var f = new Setup(); await f.Start(); f.Backend.WrongId = wrongId; f.Backend.WrongPath = !wrongId;
        await Assert.ThrowsAsync<InvalidDataException>(() => f.Service.StopAsync());
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State);
    }
    [Fact] public async Task CancelKeepsPartialAndRecoveryRetention()
    {
        await using var f = new Setup(); await f.Start(); await f.Service.CancelAsync();
        var result = await f.Artifact();
        Assert.Equal(ArtifactState.Recoverable, result.State);
        Assert.Equal(f.Storage.Clock.UtcNow.AddDays(7), result.RetainUntilUtc);
        Assert.Equal(f.Service.Paths!.PartialPath, result.Path); Assert.True(File.Exists(result.Path));
        Assert.Null(await f.Service.StopAsync());
    }
    [Fact] public async Task CancelDuringFinalizeNeverPublishesReady()
    {
        await using var f = new Setup(); await f.Start(); f.Backend.StopHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = f.Service.StopAsync(); await f.Backend.StopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Service.CancelAsync(); Assert.Null(await stop);
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State);
    }
    [Fact] public async Task PauseResumeUsesWorkerAndPersistsState()
    {
        await using var f = new Setup(); await f.Start();
        await f.Service.PauseAsync(); Assert.Equal(RecordingState.Paused, f.Service.Snapshot.State);
        await f.Service.PauseAsync(); await f.Service.ResumeAsync(); await f.Service.ResumeAsync();
        Assert.Equal(1, f.Backend.Pauses); Assert.Equal(1, f.Backend.Resumes);
        Assert.Equal(RecordingState.Recording, f.Service.Snapshot.State);
    }
    [Fact] public async Task ProgressHasIntegerDurationAndNoInventedMeter()
    {
        await using var f = new Setup(); await f.Start();
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Service.Changed += (_, u) => { if (u.DurationUs == 9_876_543) updated.TrySetResult(); };
        await f.Backend.Channel.Writer.WriteAsync(new(RecordingState.Recording, 9_876_543, null));
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Null(f.Service.Snapshot.AudioPeak);
    }
    [Fact] public async Task LowDiskStopsEarlyAndCompletes()
    {
        await using var f = new Setup(); await f.Start(); f.Disk.Free = QuotaPolicy.DefaultReserveBytes + 1;
        await f.Service.CheckCapacityAsync(); Assert.Equal(1, f.Backend.Stops);
        Assert.Equal(ArtifactState.Ready, (await f.Artifact()).State);
    }
    [Fact] public async Task QuotaBudgetStopsEarly()
    {
        await using var f = new Setup(); await f.Start(); f.Disk.SizeOverride = QuotaPolicy.DefaultQuotaBytes;
        await f.Service.CheckCapacityAsync(); Assert.Equal(1, f.Backend.Stops);
    }
    [Theory] [InlineData(0, false)] [InlineData(79, false)] [InlineData(81, true)]
    public async Task QuotaWarningReflectsRealUsageNotTheRecordingsOwnReservation(int usedPercent, bool warns)
    {
        await using var f = new Setup(); List<string> messages = [];
        await f.Storage.Store.ExecuteAsync(s =>
        {
            s.SaveArtifact(new(EntityId.New(), 1, Path.Combine(f.Storage.Roots.ManagedRoots[0], "old.mp4"), ArtifactOwnership.ManagedTemporary, f.Storage.Clock.UtcNow, ArtifactState.Ready)
            { Bytes = QuotaPolicy.DefaultQuotaBytes / 100 * usedPercent, IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = f.Storage.Clock.UtcNow.AddDays(1) });
            return Task.FromResult(true);
        });
        f.Service.Changed += (_, u) => { if (u.Message is { } m) messages.Add(m); };
        await f.Start(); await f.Service.CheckCapacityAsync();
        Assert.Equal(warns, messages.Any(m => m.Contains("80%")));
    }
    [Fact] public async Task StartFailureKeepsFragmentsAndReleasesLease()
    {
        await using var f = new Setup(); f.Backend.FailStart = true;
        await Assert.ThrowsAsync<IOException>(() => f.Start());
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State);
        Assert.True(File.Exists(f.Service.Paths!.PartialPath));
        await f.Storage.Store.ExecuteAsync(s => { Assert.Empty(s.GetLeases()); return Task.FromResult(true); });
    }
    [Fact] public async Task DuplicateStartDoesNotCancelOriginal()
    {
        await using var f = new Setup(); await f.Start();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Start());
        Assert.Equal(ArtifactState.Writing, (await f.Artifact()).State); Assert.Equal(0, f.Backend.Disposals);
    }
    [Fact] public async Task ReadyAccountsForBothFilesAndManifestOwnsBoth()
    {
        await using var f = new Setup(); await f.Start(); var artifact = await f.Service.StopAsync();
        var paths = f.Service.Paths!;
        Assert.Equal(new FileInfo(paths.OutputPath).Length, artifact!.Bytes);
        var manifest = Assert.Single(f.Storage.Manifests.ReadAll());
        Assert.Equal(2, manifest.Files.Count);
        Assert.Equal(new FileInfo(paths.PartialPath).Length + artifact.Bytes, manifest.Artifacts.Sum(a => a.Bytes));
    }
    [Fact] public async Task DisposeRetainsUnfinishedRecording()
    {
        await using var f = new Setup(); await f.Start(); await f.Service.DisposeAsync();
        Assert.Equal(ArtifactState.Recoverable, (await f.Artifact()).State); Assert.Equal(1, f.Backend.Disposals);
    }
}
