using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading.Channels;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Infrastructure.Media;

/// <summary>Single-use host: create one instance per recording session. It never removes media files.</summary>
[SupportedOSPlatform("windows")]
public sealed class RecorderProcessHost : IRecorderService
{
    private sealed record Pending(string Type, string Fingerprint, TaskCompletionSource<ControlMessage> Reply);
    private readonly RecorderHostOptions options;
    private readonly Func<WorkerLaunchContext, CancellationToken, Task<IRecorderWorkerProcess>> launch;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim connectLock = new(1), sendLock = new(1);
    private readonly ConcurrentDictionary<string, Pending> pending = new();
    private readonly Channel<ControlMessage> events = Channel.CreateBounded<ControlMessage>(new BoundedChannelOptions(256)
    { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = false, SingleWriter = false });
    private readonly object stopLock = new();
    private readonly object eventLock = new();
    private NamedPipeServerStream? server;
    private NdjsonConnection? pipe;
    private IRecorderWorkerProcess? process;
    private Task? reader, monitor;
    private Task<RecorderArtifact>? stop;
    private long sequence, receivedSequence;
    private int failed, disposed;
    private string? sessionId, recoveryPath;
    private RecorderSnapshot snapshot = new("Idle");
    public RecorderSnapshot Snapshot => Volatile.Read(ref snapshot);

    public RecorderProcessHost(RecorderHostOptions options,
        Func<WorkerLaunchContext, CancellationToken, Task<IRecorderWorkerProcess>>? launcher = null)
    {
        this.options = options;
        launch = launcher ?? LaunchProcessAsync;
    }

    public IAsyncEnumerable<ControlMessage> Events(CancellationToken cancellationToken = default) => events.Reader.ReadAllAsync(cancellationToken);

    public async Task ConnectAsync(string id, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (!RecorderProtocol.IsId(id)) throw new ArgumentException("sessionId must be a UUID or ULID", nameof(id));
        await connectLock.WaitAsync(cancellationToken);
        try
        {
            if (sessionId is not null)
            {
                if (sessionId != id || failed != 0) throw new InvalidOperationException("Host is already bound or failed");
                return;
            }
            sessionId = id;
            string name = "NeveMedia.Recorder." + Guid.NewGuid().ToString("N");
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var security = new PipeSecurity();
            var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("No current Windows user");
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(sid);
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
            server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 8192, 8192, security);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
            timeout.CancelAfter(options.ConnectTimeout);
            process = await launch(new(name, token), timeout.Token);
            var connection = server.WaitForConnectionAsync(timeout.Token);
            if (await Task.WhenAny(connection, process.Completion) != connection)
                throw new IOException("Worker exited before connecting");
            await connection;
            pipe = new(server);
            string correlation = await RecorderHandshake.AcceptAsync(pipe, token, id, timeout.Token);
            var ready = await pipe.ReadAsync(timeout.Token) ?? throw new IOException("Worker disconnected during handshake");
            if (ready.Type != "WorkerReady" || ready.SessionId != id || ready.CorrelationId != correlation || ready.Sequence < 1)
                throw new ProtocolException("InvalidHandshake", "Expected authenticated WorkerReady");
            receivedSequence = ready.Sequence;
            Publish(ready);
            reader = ReadEventsAsync(lifetime.Token);
            monitor = MonitorProcessAsync(process);
        }
        catch (Exception ex)
        {
            Fail("WorkerConnectFailed", ex.Message);
            process?.Terminate();
            if (server is not null) await server.DisposeAsync();
            throw;
        }
        finally { connectLock.Release(); }
    }

    public async Task StartAsync(string id, StartCaptureRequest request, CancellationToken cancellationToken = default)
    {
        request.Validate();
        recoveryPath = request.PartialPath;
        await ConnectAsync(id, cancellationToken);
        await SendCommandAsync("StartCapture", request, cancellationToken: cancellationToken);
    }
    public async Task<ControlMessage> ProbeSourcesAsync(string id, CancellationToken cancellationToken = default)
    {
        await ConnectAsync(id, cancellationToken);
        return await SendCommandAsync("ProbeSources", new { }, cancellationToken: cancellationToken);
    }
    public async Task PauseAsync(CancellationToken cancellationToken = default) =>
        _ = await SendCommandAsync("PauseCapture", new { }, cancellationToken: cancellationToken);
    public async Task ResumeAsync(CancellationToken cancellationToken = default) =>
        _ = await SendCommandAsync("ResumeCapture", new { }, cancellationToken: cancellationToken);

    public Task<RecorderArtifact> StopAsync(CancellationToken cancellationToken = default)
    {
        lock (stopLock) return (stop ??= StopCoreAsync()).WaitAsync(cancellationToken);
    }
    private async Task<RecorderArtifact> StopCoreAsync()
    {
        var reply = await SendCommandAsync("StopCapture", new { }, cancellationToken: lifetime.Token);
        if (reply.Type != "ArtifactReady") throw new OperationCanceledException("Recording was cancelled; recovery file retained");
        return reply.ReadPayload<RecorderArtifact>();
    }
    public async Task CancelAsync(CancellationToken cancellationToken = default) =>
        _ = await SendCommandAsync("CancelJob", new { }, cancellationToken: cancellationToken);

    /// <summary>Same messageId returns the same task/result. Caller cancellation only stops waiting.</summary>
    public async Task<ControlMessage> SendCommandAsync(string type, object payload, string? messageId = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (pipe is null || sessionId is null || failed != 0) throw new InvalidOperationException("Worker is not connected");
        string id = messageId ?? Guid.NewGuid().ToString();
        if (!RecorderProtocol.IsId(id)) throw new ArgumentException("Invalid messageId", nameof(messageId));
        if (pending.Count >= 4096 && !pending.ContainsKey(id)) throw new ProtocolException("CommandLimit", "Session command limit reached");
        var element = System.Text.Json.JsonSerializer.SerializeToElement(payload, RecorderProtocol.Json);
        string fingerprint = type + "\n" + element.GetRawText();
        var candidate = new Pending(type, fingerprint, new(TaskCreationOptions.RunContinuationsAsynchronously));
        var entry = pending.GetOrAdd(id, candidate);
        if (entry.Fingerprint != fingerprint) throw new ProtocolException("MessageIdConflict", "messageId reused with different command");
        if (ReferenceEquals(entry, candidate))
        {
            try
            {
                await sendLock.WaitAsync(lifetime.Token);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    timeout.CancelAfter(options.CommandTimeout);
                    await pipe.WriteAsync(new(1, id, id, sessionId, ++sequence, type, element), timeout.Token);
                }
                finally { sendLock.Release(); }
                _ = EnforceTimeoutAsync(entry);
            }
            catch (Exception ex) { Fail("WorkerDisconnected", ex.Message); }
        }
        return await entry.Reply.Task.WaitAsync(cancellationToken);
    }

    private async Task EnforceTimeoutAsync(Pending entry)
    {
        try { await entry.Reply.Task.WaitAsync(entry.Type == "StopCapture" ? options.FinalizeTimeout : options.CommandTimeout, lifetime.Token); }
        catch (TimeoutException) { Fail("WorkerTimeout", "Worker command timed out: " + entry.Type); process?.Terminate(); }
        catch (Exception) when (entry.Reply.Task.IsCompleted || lifetime.IsCancellationRequested) { /* Observed by command caller. */ }
    }

    private async Task ReadEventsAsync(CancellationToken ct)
    {
        try
        {
            while (await pipe!.ReadAsync(ct) is { } message)
            {
                if (failed != 0) continue;
                if (message.SessionId != sessionId || message.Sequence <= receivedSequence)
                    throw new ProtocolException("InvalidSequence", "Wrong session or non-increasing event sequence");
                receivedSequence = message.Sequence;
                if (!RecorderProtocol.Events.Contains(message.Type)) continue;
                if (message.Type == "JobFailed")
                {
                    var failure = message.ReadPayload<RecorderFailure>();
                    if (failure.Terminal) { Fail(failure.Code, failure.Message); continue; }
                }
                Publish(message);
                if (pending.TryGetValue(message.CorrelationId, out var entry) && IsReply(entry.Type, message))
                {
                    if (message.Type == "JobFailed")
                    {
                        var failure = message.ReadPayload<RecorderFailure>();
                        entry.Reply.TrySetException(new ProtocolException(failure.Code, failure.Message));
                    }
                    else entry.Reply.TrySetResult(message);
                }
            }
            if (!ct.IsCancellationRequested && Snapshot.State is not ("Ready" or "Cancelled")) Fail("WorkerDisconnected", "Worker pipe closed; recovery file retained");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Fail("WorkerDisconnected", ex.Message); }
    }

    private static bool IsReply(string command, ControlMessage message) => message.Type == "JobFailed" || command switch
    {
        "StartCapture" => message.Type == "CaptureStarted",
        "PauseCapture" => message.Type == "CapturePaused",
        "ResumeCapture" => message.Type == "CaptureResumed",
        "StopCapture" => message.Type == "ArtifactReady" || message.Type == "CaptureStopped" && message.ReadPayload<RecorderSnapshot>().State == "Cancelled",
        "CancelJob" => message.Type is "CaptureStopped" or "ArtifactReady",
        "ProbeSources" => message.Type == "WorkerReady",
        _ => false
    };

    private void Publish(ControlMessage message)
    {
        lock (eventLock)
        {
            if (failed != 0) return;
            if (message.Type is "CaptureStarted" or "CapturePaused" or "CaptureResumed" or "CaptureStopped" or "Progress" or "ArtifactFinalizing")
                Volatile.Write(ref snapshot, message.ReadPayload<RecorderSnapshot>());
            else if (message.Type == "ArtifactReady")
                Volatile.Write(ref snapshot, new("Ready", message.ReadPayload<RecorderArtifact>().DurationUs));
            events.Writer.TryWrite(message);
        }
    }

    private void Fail(string code, string message)
    {
        lock (eventLock)
        {
            if (Interlocked.Exchange(ref failed, 1) != 0) return;
            Volatile.Write(ref snapshot, Snapshot with { State = "Failed" });
            if (sessionId is not null) events.Writer.TryWrite(ControlMessage.Create("JobFailed", new RecorderFailure(code, message, recoveryPath, true), sessionId, Interlocked.Increment(ref receivedSequence), sessionId));
            foreach (var item in pending.Values) item.Reply.TrySetException(new ProtocolException(code, message));
        }
        process?.Terminate();
    }

    private async Task MonitorProcessAsync(IRecorderWorkerProcess child)
    {
        try
        {
            await child.Completion;
            // Drain bytes written immediately before process exit before deciding whether Ready arrived.
            if (reader is not null) await reader.WaitAsync(TimeSpan.FromSeconds(2), lifetime.Token);
            if (!lifetime.IsCancellationRequested && Snapshot.State is not ("Ready" or "Cancelled")) Fail("WorkerExited", "Worker exited; recovery file retained");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (!lifetime.IsCancellationRequested) Fail("WorkerExited", ex.Message); }
    }

    private Task<IRecorderWorkerProcess> LaunchProcessAsync(WorkerLaunchContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(options.WorkerPath) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--pipe"); info.ArgumentList.Add(context.PipeName);
        info.ArgumentList.Add("--token"); info.ArgumentList.Add(context.Token);
        return Task.FromResult<IRecorderWorkerProcess>(new ChildProcess(Process.Start(info) ?? throw new IOException("Cannot start recorder worker")));
    }

    private sealed class ChildProcess(Process process) : IRecorderWorkerProcess
    {
        public Task Completion { get; } = process.WaitForExitAsync();
        public void Terminate() { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        public ValueTask DisposeAsync() { process.Dispose(); return ValueTask.CompletedTask; }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        if (pipe is not null) await pipe.DisposeAsync();
        else if (server is not null) await server.DisposeAsync();
        process?.Terminate();
        foreach (var entry in pending.Values) entry.Reply.TrySetCanceled();
        if (reader is not null) await reader;
        if (monitor is not null) await monitor;
        if (process is not null) await process.DisposeAsync();
        events.Writer.TryComplete();
        lifetime.Dispose();
    }
}
