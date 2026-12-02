using System.Text.Json;

namespace NeveMedia.Recorder.Protocol;

public interface IRecorderBackend : IAsyncDisposable
{
    bool AudioMeterAvailable => false;
    RecorderSnapshot Snapshot { get; }
    IReadOnlyList<RecorderNotice> DrainNotices();
    IReadOnlyList<FinalizeTiming> DrainTimings() => [];
    RecorderAudioMeter? TakeAudioMeter() => null;
    object ProbeSources();
    Task StartAsync(StartCaptureRequest request, CancellationToken cancellationToken);
    Task PauseAsync(CancellationToken cancellationToken);
    Task ResumeAsync(CancellationToken cancellationToken);
    Task<RecorderArtifact> StopAsync(CancellationToken cancellationToken);
    Task CancelAsync(CancellationToken cancellationToken);
}

public static class RecorderHandshake
{
    public static async Task<string> AcceptAsync(NdjsonConnection pipe, string token, string sessionId, CancellationToken ct)
    {
        var hello = await pipe.ReadAsync(ct);
        Verify(hello, token);
        var reply = ControlMessage.Create("Hello", new HelloPayload(token), sessionId, 0, hello!.MessageId);
        await pipe.WriteAsync(reply, ct);
        return reply.MessageId;
    }

    public static async Task<(string SessionId, string CorrelationId)> ConnectAsync(NdjsonConnection pipe, string token, CancellationToken ct)
    {
        var hello = ControlMessage.Create("Hello", new HelloPayload(token), Guid.Empty.ToString(), 0);
        await pipe.WriteAsync(hello, ct);
        var reply = await pipe.ReadAsync(ct);
        Verify(reply, token);
        if (reply!.CorrelationId != hello.MessageId) throw new ProtocolException("AuthenticationFailed", "Invalid handshake correlation");
        return (reply.SessionId, reply.MessageId);
    }

    private static void Verify(ControlMessage? hello, string token)
    {
        if (hello is null || hello.Type != "Hello" || !RecorderProtocol.TokenMatches(token, hello.ReadPayload<HelloPayload>().Token ?? ""))
            throw new ProtocolException("AuthenticationFailed", "Worker authentication rejected");
    }
}

/// <summary>One session per worker. Command execution is ordered; Cancel interrupts a pending finalize.</summary>
public sealed class WorkerControlSession(NdjsonConnection pipe, IRecorderBackend backend, string sessionId)
{
    private sealed record Reply(string Type, JsonElement Payload);
    private sealed record Cached(string Fingerprint, List<Reply> Replies);
    private readonly Dictionary<string, Cached> commands = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim emitLock = new(1);
    private readonly CancellationTokenSource operation = new();
    private long eventSequence, commandSequence;
    private volatile string state = "Idle";
    private string? recoveryPath;
    private RecorderArtifact? artifact;

    public async Task RunAsync(string handshakeCorrelationId, CancellationToken ct)
    {
        await EmitAsync("WorkerReady", new { state = "Idle", backend = "ScreenRecorderLib/7.0.1", audioMeterAvailable = backend.AudioMeterAvailable }, handshakeCorrelationId, ct);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task commandsTask = Task.CompletedTask;
        Task progress = ReportAsync(lifetime);
        var received = new Dictionary<string, string>(StringComparer.Ordinal);
        int queued = 0;
        try
        {
            while (await pipe.ReadAsync(lifetime.Token) is { } command)
            {
                if (command.SessionId != sessionId || command.Sequence <= commandSequence)
                    throw new ProtocolException("InvalidSequence", "Wrong session or non-increasing command sequence");
                commandSequence = command.Sequence;
                if (Interlocked.Increment(ref queued) > 64)
                    throw new ProtocolException("CommandQueueFull", "Too many commands pending");
                string fingerprint = command.Type + "\n" + command.Payload.GetRawText();
                bool first = !received.ContainsKey(command.MessageId);
                if (first)
                {
                    if (received.Count >= 4096) throw new ProtocolException("CommandLimit", "Session command limit reached");
                    received.Add(command.MessageId, fingerprint);
                }
                // Cancel must be able to interrupt Stop/remux; all backend calls remain serialized.
                if (command.Type == "CancelJob" && first)
                {
                    RecorderProtocol.ValidateCommand(command);
                    operation.Cancel();
                }
                var previous = commandsTask;
                commandsTask = ExecuteQueuedAsync(previous, command, lifetime.Token);
            }

            async Task ExecuteQueuedAsync(Task previous, ControlMessage command, CancellationToken token)
            {
                try { await ExecuteAfterAsync(previous, command, token); }
                finally { Interlocked.Decrement(ref queued); }
            }
        }
        finally
        {
            operation.Cancel();
            lifetime.Cancel();
            try { await commandsTask; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            try { await progress; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            // Native capture gets a bounded chance to flush; never deletes the recovery input.
            using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await backend.CancelAsync(flush.Token);
        }
    }

    private async Task ExecuteAfterAsync(Task previous, ControlMessage command, CancellationToken ct)
    {
        await previous;
        string fingerprint = command.Type + "\n" + command.Payload.GetRawText();
        if (commands.TryGetValue(command.MessageId, out var cached))
        {
            if (cached.Fingerprint != fingerprint)
            {
                await EmitAsync("JobFailed", new RecorderFailure("MessageIdConflict", "messageId reused with different command", recoveryPath, false), command.MessageId, ct);
                return;
            }
            foreach (var reply in cached.Replies) await EmitAsync(reply.Type, reply.Payload, command.MessageId, ct);
            return;
        }
        if (commands.Count >= 4096) throw new ProtocolException("CommandLimit", "Session command limit reached");
        cached = new(fingerprint, []);
        commands.Add(command.MessageId, cached);
        async Task ReplyAsync(string type, object payload)
        {
            var element = JsonSerializer.SerializeToElement(payload, RecorderProtocol.Json);
            cached.Replies.Add(new(type, element));
            await EmitAsync(type, element, command.MessageId, ct);
        }
        bool validated = false;
        try
        {
            RecorderProtocol.ValidateCommand(command);
            validated = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, operation.Token);
            timeout.CancelAfter(command.Type == "StopCapture" ? TimeSpan.FromSeconds(120) : TimeSpan.FromSeconds(25));
            switch (command.Type)
            {
                case "ProbeSources":
                    await ReplyAsync("WorkerReady", new { state, sources = backend.ProbeSources(), audioMeterAvailable = backend.AudioMeterAvailable });
                    break;
                case "StartCapture":
                    Require(state == "Idle");
                    var request = command.ReadPayload<StartCaptureRequest>();
                    recoveryPath = request.PartialPath;
                    state = "Starting";
                    await backend.StartAsync(request, timeout.Token);
                    state = "Recording";
                    await ReplyAsync("CaptureStarted", backend.Snapshot);
                    foreach (var notice in backend.DrainNotices()) await ReplyAsync("Warning", notice);
                    break;
                case "PauseCapture":
                    Require(state is "Recording" or "Paused");
                    if (state != "Paused") await backend.PauseAsync(timeout.Token);
                    state = "Paused";
                    await ReplyAsync("CapturePaused", backend.Snapshot);
                    break;
                case "ResumeCapture":
                    Require(state is "Paused" or "Recording");
                    if (state != "Recording") await backend.ResumeAsync(timeout.Token);
                    state = "Recording";
                    await ReplyAsync("CaptureResumed", backend.Snapshot);
                    break;
                case "StopCapture":
                    if (artifact is not null) { await ReplyAsync("ArtifactReady", artifact); break; }
                    if (state == "Cancelled") { await ReplyAsync("CaptureStopped", new RecorderSnapshot("Cancelled", backend.Snapshot.DurationUs)); break; }
                    Require(state is "Recording" or "Paused");
                    state = "Finalizing";
                    await ReplyAsync("ArtifactFinalizing", new RecorderSnapshot(state, backend.Snapshot.DurationUs));
                    artifact = await backend.StopAsync(timeout.Token);
                    state = "Ready";
                    foreach (var timing in backend.DrainTimings())
                        await ReplyAsync("Progress", new RecorderSnapshot("Finalizing", artifact.DurationUs, Finalize: timing));
                    await ReplyAsync("CaptureStopped", new RecorderSnapshot("Stopped", artifact.DurationUs));
                    foreach (var notice in backend.DrainNotices()) await ReplyAsync("Warning", notice);
                    await ReplyAsync("ArtifactReady", artifact);
                    break;
                case "CancelJob":
                    if (state == "Ready") { await ReplyAsync("ArtifactReady", artifact!); break; }
                    using (var flush = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        flush.CancelAfter(TimeSpan.FromSeconds(15));
                        await backend.CancelAsync(flush.Token);
                    }
                    state = "Cancelled";
                    foreach (var timing in backend.DrainTimings())
                        await ReplyAsync("Progress", new RecorderSnapshot("Finalizing", backend.Snapshot.DurationUs, Finalize: timing));
                    await ReplyAsync("CaptureStopped", new RecorderSnapshot(state, backend.Snapshot.DurationUs));
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            // A backend Start failure cannot leave the session stuck in Starting, even for a preflight error.
            bool terminal = validated && (ex is not ProtocolException || state == "Starting");
            if (ex is OperationCanceledException && operation.IsCancellationRequested)
            {
                state = "Cancelled";
                await ReplyAsync("CaptureStopped", new RecorderSnapshot(state, backend.Snapshot.DurationUs));
            }
            else
            {
                if (terminal) state = "Failed";
                await ReplyAsync("JobFailed", new RecorderFailure(ex is ProtocolException pe ? pe.Code : ex is OperationCanceledException ? "CommandTimeout" : "CaptureFailed", ex.Message, recoveryPath, terminal));
            }
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new ProtocolException("InvalidState", "Command is not valid in the current recorder state");
    }

    private async Task ReportAsync(CancellationTokenSource lifetime)
    {
        CancellationToken ct = lifetime.Token;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        long lastProgress = Environment.TickCount64;
        long lastMeter = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                // One awaited writer, no telemetry queue. A slow pipe coalesces native peaks.
                if (state == "Recording" && Environment.TickCount64 - lastMeter >= 100 && backend.TakeAudioMeter() is { } meter)
                {
                    lastMeter = Environment.TickCount64;
                    await EmitAsync("AudioMeter", meter, sessionId, ct);
                }
                if (Environment.TickCount64 - lastProgress < 500) continue;
                lastProgress = Environment.TickCount64;
                if (state is "Recording" or "Paused" or "Finalizing")
                {
                    await EmitAsync("Progress", backend.Snapshot, sessionId, ct);
                    foreach (var timing in backend.DrainTimings())
                        await EmitAsync("Progress", new RecorderSnapshot("Finalizing", backend.Snapshot.DurationUs, Finalize: timing), sessionId, ct);
                    foreach (var notice in backend.DrainNotices()) await EmitAsync("Warning", notice, sessionId, ct);
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            state = "Failed";
            try { await EmitAsync("JobFailed", new RecorderFailure("CaptureFailed", ex.Message, recoveryPath, true), sessionId, ct); }
            finally { lifetime.Cancel(); }
        }
    }

    private async Task EmitAsync(string type, object payload, string correlationId, CancellationToken ct)
    {
        await emitLock.WaitAsync(ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await pipe.WriteAsync(ControlMessage.Create(type, payload, sessionId, ++eventSequence, correlationId), timeout.Token);
        }
        finally { emitLock.Release(); }
    }
}
