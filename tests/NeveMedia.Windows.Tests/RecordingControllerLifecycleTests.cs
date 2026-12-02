using System.IO.Pipes;
using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Media;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Windows.Tests;

public sealed class RecordingControllerLifecycleTests
{
    [Fact]
    public Task NativeMeterAndGapWarningDoNotChangeRecorderLifecycle() => OnDispatcher(async () =>
    {
        using var f = new Setup { HandshakeInitiallyAllowed = true };
        await f.Controller.Start(f.Request with { SystemAudio = true, Microphone = true });
        var dispatcher = Dispatcher.CurrentDispatcher;
        var host = f.SingleHost;
        var measured = Signal(); var warning = Signal(); var cancelled = Signal();
        f.Controller.Changed += (_, value) =>
        {
            Assert.True(dispatcher.CheckAccess());
            if (value.SystemAudioLevel == 75 && value.MicrophoneLevel == 25) measured.TrySetResult();
            if (value.State == NeveMedia.Desktop.Services.RecordingState.Canceled) cancelled.TrySetResult();
        };
        f.Controller.Notice += (_, message) => { if (message.Contains("Video vẫn tiếp tục")) warning.TrySetResult(); };
        host.Meter = new(0.75, 0.25);
        host.Gap = new("mic", 1_000_000, 500_000, "DeviceUnavailable");
        await host.Host.SendCommandAsync("ProbeSources", new { });
        await measured.Task; await warning.Task;
        Assert.True(f.Controller.AudioMeterAvailable);
        Assert.Equal(NeveMedia.Desktop.Services.RecordingState.Recording, f.Controller.Snapshot.State);
        var paused = Signal();
        f.Controller.Changed += (_, value) => { if (value.State == NeveMedia.Desktop.Services.RecordingState.Paused) paused.TrySetResult(); };
        await f.Controller.Pause(); await paused.Task;
        Assert.False(f.Controller.AudioMeterAvailable);
        Assert.Null(f.Controller.AudioMeter);
        await host.Host.SendCommandAsync("ProbeSources", new { });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Null(f.Controller.AudioMeter);
        await f.Controller.Cancel(); await cancelled.Task;
        Assert.False(f.Controller.AudioMeterAvailable);
        Assert.Equal(0, f.Controller.Snapshot.SystemAudioLevel);
        Assert.Equal(0, f.Controller.Snapshot.MicrophoneLevel);
    });

    [Fact]
    public Task OverlappingPrepareCancelsAndDisposesPreviousHandshake() => OnDispatcher(async () =>
    {
        using var f = new Setup();
        await f.Controller.Prepare(f.Request);
        var old = f.SingleHost;
        await old.Launched.Task;
        await f.Controller.Prepare(f.Request with { SessionId = EntityId.New() });
        await old.Disposed.Task;
        Assert.True(old.LaunchCancelled.Task.IsCompleted);
        Assert.Equal(1, old.Disposals);
        Assert.Equal(2, f.Hosts.Count);
        await f.Controller.CancelPrepare();
    });

    [Fact]
    public Task RepeatedPrepareWithEqualRequestStillReleasesOldHost() => OnDispatcher(async () =>
    {
        using var f = new Setup { HandshakeInitiallyAllowed = true };
        await f.Controller.Prepare(f.Request);
        var old = f.SingleHost;
        await old.Ready.Task;
        await f.Controller.Prepare(f.Request with { });
        await old.Disposed.Task;
        Assert.Equal(1, old.Disposals);
        Assert.Equal(2, f.Hosts.Count);
        await f.Controller.CancelPrepare();
    });

    [Fact]
    public Task CancelPrepareInterruptsHandshakeWithoutWorkerReadyOrTimeout() => OnDispatcher(async () =>
    {
        using var f = new Setup();
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        await host.Launched.Task;
        var cancel = f.Controller.CancelPrepare();
        // Cancellation propagates synchronously; the worker gate never opens in this test.
        Assert.True(host.LaunchCancelled.Task.IsCompleted);
        Assert.False(host.AllowHandshake.Task.IsCompleted);
        await cancel;
        Assert.Equal(1, host.Disposals);
        Assert.True(host.Worker!.Completion.IsCompleted);
    });

    [Fact]
    public Task CancelPrepareAfterHandshakeReleasesConnectedHost() => OnDispatcher(async () =>
    {
        using var f = new Setup { HandshakeInitiallyAllowed = true };
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        await host.Ready.Task;
        await f.Controller.CancelPrepare();
        Assert.Equal(1, host.Disposals);
        Assert.True(host.Worker!.Completion.IsCompleted);
        Assert.Equal(0, host.Starts);
    });

    [Fact]
    public Task CancelPrepareIsIdempotentAndDoesNotLaunchAnything() => OnDispatcher(async () =>
    {
        using var f = new Setup();
        await f.Controller.CancelPrepare();
        Assert.Empty(f.Hosts);
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        await host.Launched.Task;
        await f.Controller.CancelPrepare();
        await f.Controller.CancelPrepare();
        Assert.Equal(1, host.Disposals);
    });

    [Fact]
    public Task StartWithDifferentSessionDisposesPreparedHost() => StartDifferentRequest(true);

    [Fact]
    public Task StartWithDifferentOptionsDisposesPreparedHost() => StartDifferentRequest(false);

    private static Task StartDifferentRequest(bool differentSession) => OnDispatcher(async () =>
    {
        using var f = new Setup();
        await f.Controller.Prepare(f.Request);
        var old = f.SingleHost;
        await old.Launched.Task;
        f.HandshakeInitiallyAllowed = true;
        var request = differentSession ? f.Request with { SessionId = EntityId.New() } : f.Request with { Fps = 25 };
        await f.Controller.Start(request);
        Assert.Equal(1, old.Disposals);
        Assert.Equal(0, old.Starts);
        Assert.Equal(2, f.Hosts.Count);
        Assert.Equal(1, f.Hosts[1].Starts);
        Assert.Equal(request.SessionId, f.Hosts[1].StartedSession);
        Assert.Equal(request.Fps, f.Hosts[1].StartedRequest!.CustomProfile!.Fps);
    });

    [Fact]
    public Task EqualPrepareAndStartReuseExactlyOneHost() => OnDispatcher(async () =>
    {
        using var f = new Setup { HandshakeInitiallyAllowed = true };
        await f.Controller.Prepare(f.Request);
        await f.Controller.Start(f.Request with { });
        var host = f.SingleHost;
        Assert.Equal(1, host.Starts);
        Assert.Equal(0, host.Disposals);
        await f.Controller.CancelPrepare();
        Assert.Equal(0, host.Disposals);
        f.Controller.Dispose();
        Assert.Equal(1, host.Disposals);
    });

    [Fact]
    public Task FailedStartDisposesHostAndAllowsAnotherStart() => OnDispatcher(async () =>
    {
        using var f = new Setup { HandshakeInitiallyAllowed = true, RejectStart = true };
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        var error = await Assert.ThrowsAsync<ProtocolException>(() => f.Controller.Start(f.Request));
        Assert.Equal("TestStartFailure", error.Code);
        Assert.Equal(1, host.Disposals);
        Assert.True(host.Worker!.Completion.IsCompleted);
        f.RejectStart = false;
        await f.Controller.Start(f.Request with { SessionId = EntityId.New() });
        Assert.Equal(2, f.Hosts.Count);
        Assert.Equal(1, f.Hosts[1].Starts);
    });

    [Fact]
    public Task CancelledStartCommandLeavesNoWorker() => OnDispatcher(async () =>
    {
        using var f = new Setup { HandshakeInitiallyAllowed = true, HoldStart = true };
        using var cancellation = new CancellationTokenSource();
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        var start = f.Controller.Start(f.Request, cancellation.Token);
        await host.StartEntered.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.False(host.AllowStart.Task.IsCompleted);
        Assert.Equal(1, host.Disposals);
        Assert.True(host.Worker!.Completion.IsCompleted);
    });

    [Fact]
    public Task CancelledStartInterruptsPreparedHandshakeBeforeReady() => OnDispatcher(async () =>
    {
        using var f = new Setup();
        using var cancellation = new CancellationTokenSource();
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        await host.Launched.Task;
        var start = f.Controller.Start(f.Request, cancellation.Token);
        cancellation.Cancel();
        try
        {
            Assert.True(host.LaunchCancelled.Task.IsCompleted,
                "Start cancellation must reach the prepared handshake before WorkerReady; otherwise it waits for the connect timeout.");
        }
        finally
        {
            // Release only for teardown, so a regression cannot leave the test's pipe/host behind.
            host.AllowHandshake.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        }
        Assert.Equal(1, host.Disposals);
        Assert.True(host.Worker!.Completion.IsCompleted);
    });

    [Fact]
    public Task DisposeDuringPrepareTerminatesAndDisposesWorker() => OnDispatcher(async () =>
    {
        using var f = new Setup();
        await f.Controller.Prepare(f.Request);
        var host = f.SingleHost;
        await host.Launched.Task;
        f.Controller.Dispose();
        Assert.True(host.LaunchCancelled.Task.IsCompleted);
        Assert.False(host.AllowHandshake.Task.IsCompleted);
        Assert.True(host.Worker!.Completion.IsCompleted);
        Assert.Equal(1, host.Disposals);
        f.Controller.Dispose();
        Assert.Equal(1, host.Disposals);
        Assert.Throws<ObjectDisposedException>(() => { _ = f.Controller.Prepare(f.Request); });
        await Assert.ThrowsAsync<ObjectDisposedException>(() => f.Controller.Start(f.Request));
    });

    [Fact]
    public Task PrepareCancellationTokenCancelsHandshakeAndCleanupReleasesHost() => OnDispatcher(async () =>
    {
        using var f = new Setup();
        using var cancellation = new CancellationTokenSource();
        await f.Controller.Prepare(f.Request, cancellation.Token);
        var host = f.SingleHost;
        await host.Launched.Task;
        cancellation.Cancel();
        Assert.True(host.LaunchCancelled.Task.IsCompleted);
        await f.Controller.CancelPrepare();
        Assert.Equal(1, host.Disposals);
        Assert.True(host.Worker!.Completion.IsCompleted);
    });

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Setup : IDisposable
    {
        private readonly SharingFixture storage = new();
        public RecordingController Controller { get; }
        public List<HostSlot> Hosts { get; } = [];
        public HostSlot SingleHost => Assert.Single(Hosts);
        public bool HandshakeInitiallyAllowed, RejectStart, HoldStart;
        public RecordingRequest Request { get; } = new(EntityId.New(),
            new(EntityId.New(), "Test monitor", CaptureKind.Screen, new(0, 0, 1920, 1080), NativeTarget: @"\\.\DISPLAY1"),
            null, 1280, 720, 30, 1000, 64, false, false, true, "default", "default");
        public Setup()
        {
            var recordingStorage = new RecordingStorage(storage.Store, storage.Roots);
            Controller = new(Dispatcher.CurrentDispatcher, () => true, () =>
            {
                var slot = new HostSlot(HandshakeInitiallyAllowed, RejectStart, HoldStart);
                Hosts.Add(slot);
                return slot.Host;
            }, () => Task.FromResult(recordingStorage));
        }
        public void Dispose() { Controller.Dispose(); storage.Dispose(); }
    }

    private sealed class HostSlot
    {
        public RecorderProcessHost Host { get; }
        public FakeWorker? Worker;
        public readonly TaskCompletionSource Launched = Signal(), Ready = Signal(), LaunchCancelled = Signal(),
            Disposed = Signal(), AllowHandshake = Signal(), StartEntered = Signal(), AllowStart = Signal();
        public int Starts, Disposals;
        public string? StartedSession;
        public StartCaptureRequest? StartedRequest;
        public RecorderAudioMeter? Meter;
        public RecorderAudioGap? Gap;
        public HostSlot(bool handshakeAllowed, bool rejectStart, bool holdStart)
        {
            if (handshakeAllowed) AllowHandshake.SetResult();
            if (!holdStart) AllowStart.SetResult();
            // Infinite test timeouts ensure success/cancellation cannot come from a real clock.
            Host = new(new("unused-test-worker.exe")
            { ConnectTimeout = Timeout.InfiniteTimeSpan, CommandTimeout = Timeout.InfiniteTimeSpan }, (context, ct) =>
            {
                Worker = new FakeWorker(this, context, ct, rejectStart);
                Launched.TrySetResult();
                return Task.FromResult<IRecorderWorkerProcess>(Worker);
            });
        }
    }

    private sealed class FakeWorker : IRecorderWorkerProcess
    {
        private readonly CancellationTokenSource lifetime = new();
        private readonly CancellationTokenRegistration registration;
        private readonly HostSlot slot;
        public Task Completion { get; }
        public FakeWorker(HostSlot slot, WorkerLaunchContext context, CancellationToken launchToken, bool rejectStart)
        {
            this.slot = slot;
            registration = launchToken.Register(() => slot.LaunchCancelled.TrySetResult());
            Completion = Task.Run(async () =>
            {
                using var client = new NamedPipeClientStream(".", context.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await using var pipe = new NdjsonConnection(client);
                try
                {
                    await client.ConnectAsync(lifetime.Token);
                    await slot.AllowHandshake.Task.WaitAsync(lifetime.Token);
                    var auth = await RecorderHandshake.ConnectAsync(pipe, context.Token, lifetime.Token);
                    long sequence = 1;
                    await pipe.WriteAsync(ControlMessage.Create("WorkerReady", new { state = "Idle", audioMeterAvailable = false },
                        auth.SessionId, sequence, auth.CorrelationId), lifetime.Token);
                    slot.Ready.TrySetResult();
                    while (await pipe.ReadAsync(lifetime.Token) is { } command)
                    {
                        if (command.Type == "StartCapture")
                        {
                            slot.Starts++;
                            slot.StartedSession = command.SessionId;
                            slot.StartedRequest = command.ReadPayload<StartCaptureRequest>();
                            slot.StartEntered.TrySetResult();
                            await slot.AllowStart.Task.WaitAsync(lifetime.Token);
                            await pipe.WriteAsync(rejectStart
                                ? ControlMessage.Create("JobFailed", new RecorderFailure("TestStartFailure", "Injected failure", null, false), auth.SessionId, ++sequence, command.MessageId)
                                : ControlMessage.Create("CaptureStarted", new RecorderSnapshot("Recording"), auth.SessionId, ++sequence, command.MessageId), lifetime.Token);
                        }
                        else if (command.Type == "ProbeSources")
                        {
                            if (slot.Meter is { } meter)
                                await pipe.WriteAsync(ControlMessage.Create("AudioMeter", meter, auth.SessionId, ++sequence), lifetime.Token);
                            if (slot.Gap is { } gap)
                                await pipe.WriteAsync(ControlMessage.Create("AudioGap", gap, auth.SessionId, ++sequence), lifetime.Token);
                            await pipe.WriteAsync(ControlMessage.Create("WorkerReady", new { state = "Recording", audioMeterAvailable = true },
                                auth.SessionId, ++sequence, command.MessageId), lifetime.Token);
                        }
                        else if (command.Type == "PauseCapture")
                            await pipe.WriteAsync(ControlMessage.Create("CapturePaused", new RecorderSnapshot("Paused"),
                                auth.SessionId, ++sequence, command.MessageId), lifetime.Token);
                        else if (command.Type == "CancelJob")
                            await pipe.WriteAsync(ControlMessage.Create("CaptureStopped", new RecorderSnapshot("Cancelled"),
                                auth.SessionId, ++sequence, command.MessageId), lifetime.Token);
                        else throw new InvalidOperationException("Unexpected test worker command: " + command.Type);
                    }
                }
                catch (Exception) when (lifetime.IsCancellationRequested) { /* Simulated process termination. */ }
            });
        }
        public void Terminate() => lifetime.Cancel();
        public async ValueTask DisposeAsync()
        {
            Terminate();
            await Completion;
            registration.Dispose();
            lifetime.Dispose();
            Interlocked.Increment(ref slot.Disposals);
            slot.Disposed.TrySetResult();
        }
    }

    private static async Task OnDispatcher(Func<Task> test)
    {
        var completion = Signal();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await test(); completion.TrySetResult(); }
                catch (Exception error) { completion.TrySetException(error); }
                finally { dispatcher.InvokeShutdown(); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        // Watchdog for a broken test, never a timing assertion or a worker timeout.
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
        thread.Join();
    }
}
