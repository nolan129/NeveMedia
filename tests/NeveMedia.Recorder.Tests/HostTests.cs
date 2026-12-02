using System.IO.Pipes;
using System.Runtime.Versioning;
using NeveMedia.Infrastructure.Media;
using NeveMedia.Recorder.Protocol;
using NeveMedia.Recorder.Worker;

namespace NeveMedia.Recorder.Tests;

[SupportedOSPlatform("windows")]
public sealed class HostTests
{
    [Fact]
    public async Task Meter_crosses_real_control_pipe_without_changing_capture_state()
    {
        var backend = new FakeBackend { Meter = new(0.75, 0.25) };
        await using var host = Host(backend);
        string session = ProtocolTests.Id();
        await host.ConnectAsync(session);
        await Task.Delay(250);
        Assert.Equal(0, backend.MeterReads);
        await host.StartAsync(session, ProtocolTests.Request() with { Audio = new(CaptureAudioMode.SystemAndMicrophone) });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        int count = 0;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        await foreach (var message in host.Events(timeout.Token))
        {
            if (message.Type != "AudioMeter") continue;
            Assert.Equal(backend.Meter, message.ReadPayload<RecorderAudioMeter>());
            Assert.Equal("Recording", host.Snapshot.State);
            if (++count == 4) break;
        }
        Assert.Equal(4, count);
        Assert.True(elapsed.ElapsedMilliseconds >= 200, "Meter must not flood the control pipe.");
        await host.PauseAsync();
        Assert.Equal("Paused", host.Snapshot.State);
        int reads = backend.MeterReads;
        await Task.Delay(250);
        Assert.Equal(reads, backend.MeterReads);
        await host.ResumeAsync();
        await host.StopAsync();
        Assert.Equal("Ready", host.Snapshot.State);
        Assert.Equal(1, backend.Stops);
        reads = backend.MeterReads;
        await Task.Delay(250);
        Assert.Equal(reads, backend.MeterReads);
    }

    private static RecorderHostOptions Options => new("unused.exe")
    { ConnectTimeout = TimeSpan.FromSeconds(3), CommandTimeout = TimeSpan.FromSeconds(3), FinalizeTimeout = TimeSpan.FromSeconds(5) };

    [Theory]
    [InlineData(19045, true, "ApplicationAudioUnsupported")]
    [InlineData(26100, false, "ApplicationProcessUnavailable")]
    public async Task Process_audio_preflight_failure_is_reported_without_capture_or_fallback(int build, bool alive, string code)
    {
        var backend = new FakeBackend { PreflightBuild = build, ProcessAlive = alive };
        await using var host = Host(backend);
        var request = ProtocolTests.Request() with { Audio = new(CaptureAudioMode.Application, ProcessId: 123) };
        var error = await Assert.ThrowsAsync<ProtocolException>(() => host.StartAsync(ProtocolTests.Id(), request));
        Assert.Equal(code, error.Code);
        Assert.Equal("Failed", host.Snapshot.State);
        Assert.Equal(0, backend.Starts);
        Assert.False(File.Exists(request.PartialPath));
        Assert.False(File.Exists(request.OutputPath));
    }

    [Fact]
    public async Task Camera_start_warning_arrives_while_screen_capture_is_recording()
    {
        var backend = new FakeBackend { CameraWarning = true };
        await using var host = Host(backend);
        await host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request() with { Camera = new(true, "unplugged") });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await foreach (var message in host.Events(timeout.Token))
        {
            if (message.Type != "Warning") continue;
            Assert.Equal("CameraUnavailable", message.ReadPayload<RecorderNotice>().Code);
            Assert.Equal("Recording", host.Snapshot.State);
            Assert.Equal(1, backend.Starts);
            return;
        }
        Assert.Fail("Expected startup camera warning before StopCapture.");
    }

    [Fact]
    public async Task Finalize_timings_arrive_before_artifact_ready()
    {
        var backend = new FakeBackend { ReportTimings = true };
        await using var host = Host(backend);
        await host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request());
        await host.StopAsync();
        var timings = new List<FinalizeTiming>();
        await foreach (var message in host.Events())
        {
            if (message.Type == "Progress" && message.ReadPayload<RecorderSnapshot>().Finalize is { } timing) timings.Add(timing);
            if (message.Type == "ArtifactReady") break;
        }
        Assert.Equal("nativeFinalize", Assert.Single(timings).Stage);
    }

    [Fact]
    public async Task Wrong_token_is_rejected_before_backend_runs()
    {
        var backend = new FakeBackend();
        await using var host = new RecorderProcessHost(Options, (context, _) => Task.FromResult<IRecorderWorkerProcess>(new FakeWorker(context, backend, wrongToken: true)));
        var error = await Assert.ThrowsAsync<ProtocolException>(() => host.ConnectAsync(ProtocolTests.Id()));
        Assert.Equal("AuthenticationFailed", error.Code);
        Assert.Equal(0, backend.Starts);
        Assert.Equal("Failed", host.Snapshot.State);
    }

    [Fact]
    public async Task Start_pause_resume_and_repeated_stop_finalize_once()
    {
        var backend = new FakeBackend { StopDelay = TimeSpan.FromMilliseconds(100) };
        await using var host = Host(backend);
        await host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request());
        await host.PauseAsync();
        Assert.Equal("Paused", host.Snapshot.State);
        await host.ResumeAsync();
        Assert.Equal("Recording", host.Snapshot.State);
        var results = await Task.WhenAll(host.StopAsync(), host.StopAsync(), host.StopAsync());
        Assert.All(results, item => Assert.Equal(results[0], item));
        Assert.Equal(results[0], await host.StopAsync());
        Assert.Equal(1, backend.Stops);
        Assert.Equal("Ready", host.Snapshot.State);
    }

    [Fact]
    public async Task Host_messageId_deduplicates_start_and_rejects_conflicts()
    {
        var backend = new FakeBackend();
        await using var host = Host(backend);
        await host.ConnectAsync(ProtocolTests.Id());
        string id = ProtocolTests.Id();
        var request = ProtocolTests.Request();
        await Task.WhenAll(host.SendCommandAsync("StartCapture", request, id), host.SendCommandAsync("StartCapture", request, id));
        await host.SendCommandAsync("StartCapture", request, id);
        Assert.Equal(1, backend.Starts);
        await Assert.ThrowsAsync<ProtocolException>(() => host.SendCommandAsync("StopCapture", new { }, id));
    }

    [Fact]
    public async Task Unknown_command_returns_error_and_does_not_end_recording()
    {
        var backend = new FakeBackend();
        await using var host = Host(backend);
        await host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request());
        var error = await Assert.ThrowsAsync<ProtocolException>(() => host.SendCommandAsync("FutureCommand", new { }));
        Assert.Equal("UnknownCommand", error.Code);
        Assert.Equal("Recording", host.Snapshot.State);
        await host.StopAsync();
        Assert.Equal(1, backend.Stops);
    }

    [Fact]
    public async Task Cancel_interrupts_pending_finalize_and_keeps_recovery()
    {
        var backend = new FakeBackend { StopDelay = TimeSpan.FromSeconds(10) };
        await using var host = Host(backend);
        await host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request());
        Task<RecorderArtifact> stop = host.StopAsync();
        await backend.StopEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await host.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stop);
        Assert.Equal("Cancelled", host.Snapshot.State);
        Assert.Equal(1, backend.Stops);
    }

    [Fact]
    public async Task Worker_death_reports_failure_and_leaves_existing_recovery_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "NeveMedia.Recorder.Tests", ProtocolTests.Id());
        Directory.CreateDirectory(directory);
        var request = ProtocolTests.Request(directory);
        await File.WriteAllTextAsync(request.PartialPath, "recoverable fragments");
        var backend = new FakeBackend();
        FakeWorker? worker = null;
        await using var host = new RecorderProcessHost(Options, (context, _) => Task.FromResult<IRecorderWorkerProcess>(worker = new(context, backend)));
        await host.StartAsync(ProtocolTests.Id(), request);
        await using var stream = host.Events().GetAsyncEnumerator();
        worker!.Terminate();
        ControlMessage? failed = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (await stream.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
            if (stream.Current.Type == "JobFailed") { failed = stream.Current; break; }
        Assert.NotNull(failed);
        Assert.Equal(request.PartialPath, failed.ReadPayload<RecorderFailure>().RecoveryPath);
        Assert.Equal("Failed", host.Snapshot.State);
        Assert.Equal("recoverable fragments", await File.ReadAllTextAsync(request.PartialPath));
        File.Delete(request.PartialPath);
        Directory.Delete(directory);
    }

    [Fact]
    public async Task Command_timeout_sets_failed_state()
    {
        var backend = new FakeBackend { StartDelay = TimeSpan.FromSeconds(10) };
        await using var host = new RecorderProcessHost(Options with { CommandTimeout = TimeSpan.FromMilliseconds(100) },
            (context, _) => Task.FromResult<IRecorderWorkerProcess>(new FakeWorker(context, backend)));
        var error = await Assert.ThrowsAsync<ProtocolException>(() => host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request()));
        Assert.Equal("WorkerTimeout", error.Code);
        Assert.Equal("Failed", host.Snapshot.State);
    }

    [Fact]
    public async Task Unknown_event_is_ignored_and_next_known_event_completes_command()
    {
        await using var host = new RecorderProcessHost(Options, (context, _) => Task.FromResult<IRecorderWorkerProcess>(
            new FakeWorker(context, async (pipe, auth, ct) =>
            {
                await pipe.WriteAsync(ControlMessage.Create("WorkerReady", new { state = "Idle", audioMeterAvailable = false }, auth.SessionId, 1, auth.CorrelationId), ct);
                var command = await pipe.ReadAsync(ct);
                await pipe.WriteAsync(ControlMessage.Create("NewEventV2", new { foo = "bar" }, auth.SessionId, 2, command!.MessageId), ct);
                await pipe.WriteAsync(ControlMessage.Create("CaptureStarted", new RecorderSnapshot("Recording"), auth.SessionId, 3, command.MessageId), ct);
                await Task.Delay(Timeout.Infinite, ct);
            })));
        await host.StartAsync(ProtocolTests.Id(), ProtocolTests.Request());
        Assert.Equal("Recording", host.Snapshot.State);
    }

    [Fact]
    public async Task Worker_replays_same_messageId_and_new_stop_id_without_refinalizing()
    {
        var backend = new FakeBackend();
        string name = "NeveMedia.Test." + Guid.NewGuid().ToString("N"), token = new('A', 64), session = ProtocolTests.Id();
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var worker = new FakeWorker(new(name, token), backend);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await server.WaitForConnectionAsync(timeout.Token);
        await using var pipe = new NdjsonConnection(server);
        await RecorderHandshake.AcceptAsync(pipe, token, session, timeout.Token);
        Assert.Equal("WorkerReady", (await pipe.ReadAsync(timeout.Token))!.Type);
        var start = ControlMessage.Create("StartCapture", ProtocolTests.Request(), session, 1);
        await pipe.WriteAsync(start, timeout.Token);
        Assert.Equal("CaptureStarted", (await pipe.ReadAsync(timeout.Token))!.Type);
        await pipe.WriteAsync(start with { Sequence = 2 }, timeout.Token);
        Assert.Equal("CaptureStarted", (await pipe.ReadAsync(timeout.Token))!.Type);
        // A conflicting Cancel must not cancel the original Start or the subsequent Stop.
        await pipe.WriteAsync(start with { Sequence = 3, Type = "CancelJob", Payload = System.Text.Json.JsonSerializer.SerializeToElement(new { }) }, timeout.Token);
        var conflict = await pipe.ReadAsync(timeout.Token);
        Assert.Equal("MessageIdConflict", conflict!.ReadPayload<RecorderFailure>().Code);
        var stop = ControlMessage.Create("StopCapture", new { }, session, 4);
        await pipe.WriteAsync(stop, timeout.Token);
        await ReadUntilReadyAsync(pipe, timeout.Token);
        await pipe.WriteAsync(stop with { Sequence = 5 }, timeout.Token);
        await ReadUntilReadyAsync(pipe, timeout.Token);
        await pipe.WriteAsync(ControlMessage.Create("StopCapture", new { }, session, 6), timeout.Token);
        await ReadUntilReadyAsync(pipe, timeout.Token);
        Assert.Equal(1, backend.Starts);
        Assert.Equal(1, backend.Stops);
    }

    private static async Task ReadUntilReadyAsync(NdjsonConnection pipe, CancellationToken ct)
    {
        while ((await pipe.ReadAsync(ct))!.Type != "ArtifactReady") { }
    }
    private static RecorderProcessHost Host(FakeBackend backend) => new(Options,
        (context, _) => Task.FromResult<IRecorderWorkerProcess>(new FakeWorker(context, backend)));

    private sealed class FakeBackend : IRecorderBackend
    {
        private StartCaptureRequest? request;
        public int Starts, Stops;
        public TimeSpan StartDelay, StopDelay;
        public bool ReportTimings;
        public bool CameraWarning;
        public RecorderAudioMeter? Meter;
        public int MeterReads;
        public bool AudioMeterAvailable => Meter is not null;
        public RecorderAudioMeter? TakeAudioMeter() { Interlocked.Increment(ref MeterReads); return Meter; }
        private readonly System.Collections.Concurrent.ConcurrentQueue<RecorderNotice> notices = new();
        public int? PreflightBuild;
        public bool ProcessAlive = true;
        private readonly List<FinalizeTiming> timings = [];
        public IReadOnlyList<FinalizeTiming> DrainTimings() { var result = timings.ToArray(); timings.Clear(); return result; }
        public TaskCompletionSource StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public RecorderSnapshot Snapshot { get; private set; } = new("Idle");
        public IReadOnlyList<RecorderNotice> DrainNotices()
        {
            var result = new List<RecorderNotice>();
            while (notices.TryDequeue(out var notice)) result.Add(notice);
            return result;
        }
        public object ProbeSources() => new { monitors = Array.Empty<string>() };
        public async Task StartAsync(StartCaptureRequest value, CancellationToken ct)
        {
            if (PreflightBuild is { } build) CapturePreflight.ValidateAudio(value.Audio, build, _ => ProcessAlive);
            Starts++; request = value; await Task.Delay(StartDelay, ct); Snapshot = new("Recording", 1_000_000);
            if (CameraWarning) notices.Enqueue(new("CameraUnavailable", "Không bật được camera; vẫn quay màn hình."));
        }
        public Task PauseAsync(CancellationToken ct) { Snapshot = Snapshot with { State = "Paused" }; return Task.CompletedTask; }
        public Task ResumeAsync(CancellationToken ct) { Snapshot = Snapshot with { State = "Recording" }; return Task.CompletedTask; }
        public async Task<RecorderArtifact> StopAsync(CancellationToken ct)
        {
            Stops++; StopEntered.TrySetResult(); await Task.Delay(StopDelay, ct);
            if (ReportTimings) timings.Add(new("nativeFinalize", 10, 10, true));
            return new(request!.ArtifactId, request.OutputPath, 1_000_000, 1024, true);
        }
        public Task CancelAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeWorker : IRecorderWorkerProcess
    {
        private readonly CancellationTokenSource lifetime = new();
        private readonly NamedPipeClientStream client;
        public Task Completion { get; }
        public FakeWorker(WorkerLaunchContext context, IRecorderBackend backend, bool wrongToken = false)
            : this(context, async (pipe, auth, ct) => await new WorkerControlSession(pipe, backend, auth.SessionId).RunAsync(auth.CorrelationId, ct), wrongToken) { }
        public FakeWorker(WorkerLaunchContext context, Func<NdjsonConnection, (string SessionId, string CorrelationId), CancellationToken, Task> body, bool wrongToken = false)
        {
            client = new(".", context.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            Completion = Task.Run(async () =>
            {
                await using var pipe = new NdjsonConnection(client);
                try
                {
                    await client.ConnectAsync(lifetime.Token);
                    var auth = await RecorderHandshake.ConnectAsync(pipe, wrongToken ? new('B', 64) : context.Token, lifetime.Token);
                    await body(pipe, auth, lifetime.Token);
                }
                catch (Exception) when (lifetime.IsCancellationRequested) { /* Simulated process termination. */ }
            });
        }
        public void Terminate() { lifetime.Cancel(); client.Dispose(); }
        public async ValueTask DisposeAsync()
        {
            Terminate();
            try { await Completion; }
            catch (Exception) when (lifetime.IsCancellationRequested) { /* Exit already reported to host. */ }
            lifetime.Dispose();
        }
    }
}
