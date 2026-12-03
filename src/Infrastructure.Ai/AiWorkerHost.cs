using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Ai;

public interface IAiWorkerSession
{
    Task EnsureReadyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task<AiMessage> CommandAsync(string type, object payload, Action<AiMessage>? onEvent = null,
        string? messageId = null, CancellationToken cancellationToken = default);
}
public interface IAiWorkerClient
{
    AiActivityGate Activities => AiActivityGate.For(this);
    Task WarmUpAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    bool IsModelInUse(string modelId);
    Task<T> RunExclusiveAsync<T>(Func<IAiWorkerSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);
}
public sealed record AiWorkerLaunchContext(string PipeName, string Token);
public interface IAiWorkerProcess : IAsyncDisposable
{
    Task Completion { get; }
    void Terminate();
}
public sealed record AiWorkerHostOptions
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan JobTimeout { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan CancelTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>Lazy single-worker host. The exclusive scope covers LoadModels + TranscribeFile together.
/// CurrentUserOnly applies an OS-enforced current-user pipe ACL; no network listener is created.</summary>
public sealed class AiWorkerHost : IAiWorkerClient, IAsyncDisposable
{
    private sealed record Pending(string Type, string Fingerprint, Action<AiMessage>? OnEvent, JsonElement Payload)
    { public TaskCompletionSource<AiMessage> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously); }
    private readonly AiWorkerHostOptions options;
    private readonly AiRuntimeLocator locator;
    private readonly Func<AiWorkerLaunchContext, CancellationToken, Task<IAiWorkerProcess>> launch;
    private readonly SemaphoreSlim gate = new(1), send = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<string, Pending> pending = new();
    private readonly HashSet<string> loaded = new(StringComparer.Ordinal);
    private readonly object modelLock = new();
    private readonly object idleLock = new();
    private ITimer? idle;
    private Task idleTask = Task.CompletedTask;
    private long idleGeneration;
    private AiNdjsonConnection? pipe;
    private NamedPipeServerStream? server;
    private IAiWorkerProcess? child;
    private CancellationTokenSource? connectionLife;
    private Task? reader, monitor;
    private string sessionId = EntityId.New();
    private long sequence, received;
    private int disposed;
    private Exception? failure;
    private Pending? livePending;
    private int warming;
    private DateTimeOffset warmupRetryAfter;

    public AiWorkerHost(AiRuntimeLocator? locator = null, AiWorkerHostOptions? options = null,
        Func<AiWorkerLaunchContext, CancellationToken, Task<IAiWorkerProcess>>? launcher = null)
    { this.locator = locator ?? new(); this.options = options ?? new(); launch = launcher ?? LaunchAsync; }

    public bool IsModelInUse(string modelId) { lock (modelLock) return loaded.Contains(modelId); }

    public async Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref warming, 1, 0) != 0) return;
        try
        {
            if (Volatile.Read(ref disposed) != 0 || cancellationToken.IsCancellationRequested ||
                options.TimeProvider.GetUtcNow() < warmupRetryAfter ||
                AiActivityGate.For(this).IsBusy || gate.CurrentCount == 0) return;
            if (locator.Locate().Error is not null)
            { warmupRetryAfter = options.TimeProvider.GetUtcNow().AddSeconds(60); return; }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), options.TimeProvider);
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            await RunExclusiveAsync(async (session, ct) =>
            {
                // Admission may have changed while acquiring the worker; interactive jobs win.
                if (AiActivityGate.For(this).IsBusy) return false;
                var reply = await session.CommandAsync("Warmup", new { }, cancellationToken: ct);
                if (reply.Type != "WarmedUp" || reply.Payload.TryGetProperty("failed", out var failed) &&
                    failed.ValueKind is not (JsonValueKind.False or JsonValueKind.Null))
                    warmupRetryAfter = options.TimeProvider.GetUtcNow().AddSeconds(60);
                return true;
            }, bounded.Token);
        }
        catch (Exception)
        {
            // Optional acceleration must never surface worker/runtime details in the UI.
            warmupRetryAfter = options.TimeProvider.GetUtcNow().AddSeconds(60);
        }
        finally { Volatile.Write(ref warming, 0); }
    }

    public async Task<T> RunExclusiveAsync<T>(Func<IAiWorkerSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await gate.WaitAsync(linked.Token);
        var scope = new Session(this);
        try
        {
            lock (idleLock) { idleGeneration++; idle?.Dispose(); idle = null; }
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            return await operation(scope, linked.Token);
        }
        finally
        {
            scope.Close();
            // An escaped task may never keep a native operation running outside its scope.
            if (linked.IsCancellationRequested || pending.Values.Any(p => !p.Reply.Task.IsCompleted)) await StopAsync(false);
            if (Volatile.Read(ref disposed) == 0)
            {
                lock (idleLock)
                {
                    long generation = ++idleGeneration;
                    idle = options.TimeProvider.CreateTimer(_ =>
                    { lock (idleLock) idleTask = CloseIdleAsync(generation); }, null, options.IdleTimeout, Timeout.InfiniteTimeSpan);
                }
            }
            gate.Release();
        }
    }

    private async Task CloseIdleAsync(long generation)
    {
        if (!await gate.WaitAsync(0)) return;
        try
        {
            lock (idleLock) if (generation != idleGeneration) return;
            await StopAsync(true);
        }
        finally { gate.Release(); }
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        if (pipe is not null && failure is null) return;
        await StopAsync(false);
        failure = null; pending.Clear(); sequence = received = 0; sessionId = EntityId.New();
        string name = "NeveMedia.Ai." + Guid.NewGuid().ToString("N"), token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // CurrentUserOnly rejects other user SIDs and remote clients on Windows, without another package.
        server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance, 8192, 8192);
        connectionLife = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var deadline = new CancellationTokenSource(options.ConnectTimeout, options.TimeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, connectionLife.Token, deadline.Token);
        try
        {
            child = await launch(new(name, token), timeout.Token);
            var connected = server.WaitForConnectionAsync(timeout.Token);
            if (await Task.WhenAny(connected, child.Completion) != connected) throw new AiWorkerException("WorkerExited", "Worker AI thoát trước khi kết nối.");
            await connected;
            pipe = new(server);
            var hello = AiMessage.Create("Hello", new { token }, sessionId, 0);
            await pipe.WriteAsync(hello, timeout.Token);
            var echo = await pipe.ReadAsync(timeout.Token);
            if (echo is null || echo.Type != "Hello" || echo.Sequence != 0 || echo.SessionId != sessionId || echo.CorrelationId != hello.MessageId ||
                !echo.Payload.TryGetProperty("token", out var echoed) || echoed.ValueKind != JsonValueKind.String || !TokenMatches(token, echoed.GetString()!))
                throw new AiWorkerException("AuthenticationFailed", "Worker AI không xác thực được token handshake.");
            var ready = await pipe.ReadAsync(timeout.Token);
            if (ready is null || ready.Type != "WorkerReady" || ready.Sequence < 1 || ready.SessionId != sessionId || ready.CorrelationId != hello.MessageId)
                throw new AiWorkerException("InvalidHandshake", "Worker AI chưa sẵn sàng sau handshake.");
            received = ready.Sequence;
            reader = ReadAsync(pipe, connectionLife.Token);
            monitor = MonitorAsync(child, reader, connectionLife.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { await StopAsync(false); throw new AiWorkerException("WorkerConnectTimeout", "Worker AI không kết nối đúng hạn; kiểm tra runtime trong Cài đặt > Model & Tài nguyên."); }
        catch
        { await StopAsync(false); throw; }
    }
    private static bool TokenMatches(string expected, string actual) => actual.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(expected), System.Text.Encoding.ASCII.GetBytes(actual));

    private async Task<AiMessage> CommandAsync(string type, object payload, Action<AiMessage>? onEvent, string? messageId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (failure is not null) throw new AiWorkerException("WorkerUnavailable", "Worker AI đã dừng; hãy thử lại.");
        string id = messageId ?? EntityId.New(); EntityId.Validate(id);
        var element = JsonSerializer.SerializeToElement(payload, AiMessage.Json);
        var candidate = new Pending(type, type + "\n" + element.GetRawText(), onEvent, element);
        if (pending.Count >= 4096 && !pending.ContainsKey(id)) throw new AiWorkerException("CommandLimit", "Đã đạt giới hạn lệnh của worker; hãy khởi động lại AI.");
        var entry = pending.GetOrAdd(id, candidate);
        if (entry.Fingerprint != candidate.Fingerprint) throw new AiWorkerException("MessageIdConflict", "messageId đã dùng cho một lệnh khác.");
        if (type == "StartLive") Volatile.Write(ref livePending, entry);
        using var deadline = new CancellationTokenSource(type is "TranscribeFile" or "DownloadModel" ? options.JobTimeout : options.CommandTimeout, options.TimeProvider);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            if (ReferenceEquals(candidate, entry)) await WriteAsync(type, element, id, bounded.Token);
            var reply = await entry.Reply.Task.WaitAsync(bounded.Token);
            if (type is "StopLive" or "UnloadModels") Volatile.Write(ref livePending, null);
            return reply;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (type == "Warmup")
            {
                // No jobId exists for warmup. Reap immediately at its deadline instead of a CancelJob grace period.
                await StopAsync(false);
                throw new OperationCanceledException(ct);
            }
            if (lifetime.IsCancellationRequested)
            {
                // Disposal already stopped the reader; an acknowledgement can no longer arrive.
                await StopAsync(false);
                throw new OperationCanceledException(ct);
            }
            // Cancel is out-of-band; a blocked model call cannot delay disposal indefinitely.
            try
            {
                using var cancel = new CancellationTokenSource(options.CancelTimeout, options.TimeProvider);
                var jobId = element.TryGetProperty("jobId", out var job) ? job.GetString() : null;
                await WriteAsync("CancelJob", JsonSerializer.SerializeToElement(new { jobId }, AiMessage.Json), EntityId.New(), cancel.Token);
                await entry.Reply.Task.WaitAsync(options.CancelTimeout, options.TimeProvider, cancel.Token);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException) { /* Forced close below owns and reaps the child. */ }
            await StopAsync(false);
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        { await StopAsync(false); throw new AiWorkerException("WorkerTimeout", "Worker AI không phản hồi trong thời hạn."); }
        catch (IOException) when (failure is not null) { await StopAsync(false); throw; }
    }

    private async Task WriteAsync(string type, JsonElement payload, string id, CancellationToken ct)
    {
        await send.WaitAsync(ct);
        try { await (pipe ?? throw new AiWorkerException("WorkerDisconnected", "Pipe AI đã đóng.")).WriteAsync(
            AiMessage.Create(type, payload, sessionId, ++sequence, id, id), ct); }
        finally { send.Release(); }
    }

    private async Task ReadAsync(AiNdjsonConnection connection, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (await connection.ReadAsync(ct) is { } m)
            {
                if (m.SessionId != sessionId) throw new AiWorkerException("WrongSession", "Worker trả sai session.");
                if (!seen.Add(m.MessageId)) continue;
                if (seen.Count > 1_000_000) throw new AiWorkerException("EventLimit", "Worker vượt giới hạn thông điệp.");
                if (m.Sequence <= received) throw new AiWorkerException("InvalidSequence", "Worker trả sequence không tăng.");
                received = m.Sequence;
                var live = Volatile.Read(ref livePending);
                if (live is not null && m.Type is "LiveCue" or "LiveStatus" or "Warning" or "JobFailed")
                {
                    bool matches = !m.Payload.TryGetProperty("liveId", out var liveId) ||
                        liveId.ValueKind == JsonValueKind.String && live.Payload.GetProperty("liveId").GetString() == liveId.GetString();
                    if (matches) live.OnEvent?.Invoke(m);
                }
                pending.TryGetValue(m.CorrelationId, out var p);
                // Cancellation replies may correlate to CancelJob rather than TranscribeFile.
                if (p is null && m.Type == "JobCancelled" && m.Payload.TryGetProperty("jobId", out var job))
                    p = pending.Values.FirstOrDefault(v => !v.Reply.Task.IsCompleted && v.Payload.TryGetProperty("jobId", out var j) && j.GetString() == job.GetString());
                if (p is null || p.Reply.Task.IsCompleted) continue;
                if (m.Type == "JobFailed")
                {
                    var code = m.Payload.GetProperty("code").GetString() ?? "WorkerFailed";
                    // Worker exceptions may contain model text. Surface only a safe code, never a transcript.
                    var error = new AiWorkerException(code, "Tác vụ AI thất bại (" + SafeCode(code) + ").");
                    p.Reply.TrySetException(error);
                    if (m.Payload.TryGetProperty("terminal", out var terminal) && terminal.GetBoolean()) { Fail(error); return; }
                    continue;
                }
                if (m.Type is "CueFinal" or "JobProgress" or "DownloadProgress" || m.Type == "Warning" && !ReferenceEquals(p, live)) p.OnEvent?.Invoke(m);
                if (!IsReply(p.Type, m.Type)) continue;
                if (m.Type == "ModelsLoaded")
                {
                    lock (modelLock)
                    {
                        loaded.Clear();
                        foreach (string key in new[] { "asr", "translator" })
                            if (p.Payload.TryGetProperty(key, out var model) && model.ValueKind == JsonValueKind.Object) loaded.Add(model.GetProperty("id").GetString()!);
                    }
                }
                else if (m.Type == "ModelsUnloaded") { lock (modelLock) loaded.Clear(); }
                p.Reply.TrySetResult(m);
            }
            if (!ct.IsCancellationRequested) Fail(new AiWorkerException("WorkerDisconnected", "Worker AI đóng pipe giữa tác vụ."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Fail(ex is AiWorkerException ? ex : new AiWorkerException("WorkerProtocolError", "Dữ liệu worker AI không hợp lệ.")); }
    }
    private static string SafeCode(string code) => new(code.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(64).ToArray());
    private static bool IsReply(string command, string response) => (command, response) switch
    {
        ("ProbeRuntime", "RuntimeInfo") or ("DownloadModel", "DownloadDone") or ("LoadModels", "ModelsLoaded") or
        ("UnloadModels", "ModelsUnloaded") or ("TranscribeFile", "JobDone" or "JobCancelled") or ("CancelJob", "JobCancelled") => true,
        ("LoadTextTranslator", "ModelsLoaded") or ("TranslateText", "TextTranslated" or "JobCancelled") => true,
        ("StartLive", "LiveStarted") or ("StopLive", "LiveStopped") => true,
        ("Warmup", "WarmedUp" or "UnknownCommand") => true,
        ("SetGlossary", "GlossarySet") => true,
        _ => false
    };
    private void Fail(Exception error)
    {
        Interlocked.CompareExchange(ref failure, error, null);
        var live = Interlocked.Exchange(ref livePending, null);
        live?.OnEvent?.Invoke(AiMessage.Create("JobFailed", new { code = "WorkerUnavailable", terminal = true }, sessionId, received + 1));
        foreach (var p in pending.Values) p.Reply.TrySetException(failure!);
        child?.Terminate();
    }
    private async Task MonitorAsync(IAiWorkerProcess process, Task read, CancellationToken ct)
    {
        try
        {
            await process.Completion.WaitAsync(ct);
            // Allow terminal bytes to drain, but never wait forever on a pipe held by a descendant.
            await read.WaitAsync(TimeSpan.FromSeconds(1), options.TimeProvider, ct);
            if (!ct.IsCancellationRequested) Fail(new AiWorkerException("WorkerExited", "Tiến trình worker AI đã thoát giữa tác vụ."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (!ct.IsCancellationRequested) Fail(new AiWorkerException("WorkerExited", "Tiến trình worker AI đã thoát giữa tác vụ.")); }
    }

    private async Task StopAsync(bool graceful)
    {
        var process = child;
        if (process is null && server is null) return;
        if (graceful && pipe is not null && failure is null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(options.CancelTimeout, options.TimeProvider);
                await WriteAsync("Shutdown", JsonSerializer.SerializeToElement(new { }), EntityId.New(), timeout.Token);
                if (process is not null) await process.Completion.WaitAsync(timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { /* Bounded graceful shutdown, then reap. */ }
        }
        connectionLife?.Cancel();
        if (pipe is not null) await pipe.DisposeAsync(); else if (server is not null) await server.DisposeAsync();
        process?.Terminate();
        foreach (var p in pending.Values) p.Reply.TrySetException(new AiWorkerException("WorkerStopped", "Worker AI đã dừng."));
        if (reader is not null) await reader;
        if (monitor is not null) await monitor;
        if (process is not null) { await process.Completion; await process.DisposeAsync(); }
        pending.Clear();
        Volatile.Write(ref livePending, null);
        child = null; server = null; pipe = null; reader = monitor = null;
        connectionLife?.Dispose(); connectionLife = null;
        lock (modelLock) loaded.Clear();
    }

    private Task<IAiWorkerProcess> LaunchAsync(AiWorkerLaunchContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var runtime = locator.Locate();
        if (runtime.Error is not null) throw new AiWorkerException("RuntimeMissing", runtime.Error);
        var start = new ProcessStartInfo(runtime.PythonPath!)
        { WorkingDirectory = runtime.WorkerDirectory!, UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "-m", "neve_ai", "--pipe", context.PipeName, "--token", context.Token }) start.ArgumentList.Add(arg);
        start.Environment["PYTHONUTF8"] = "1";
        start.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        // Worker stdout/stderr are deliberately not forwarded: third-party errors can contain transcript text.
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        var process = Process.Start(start) ?? throw new IOException("Không chạy được Python AI.");
        try { return Task.FromResult<IAiWorkerProcess>(new ChildProcess(process)); }
        catch
        {
            if (!process.HasExited) { process.Kill(true); process.WaitForExit(); }
            process.Dispose(); throw;
        }
    }
    private sealed class ChildProcess : IAiWorkerProcess
    {
        private readonly Process process;
        private readonly AiProcessJob job;
        private readonly Task output, error;
        public Task Completion { get; }
        public ChildProcess(Process process)
        {
            this.process = process;
            job = new(process);
            output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            Completion = process.WaitForExitAsync();
        }
        public void Terminate() => job.Terminate();
        public async ValueTask DisposeAsync() { job.Dispose(); await Task.WhenAll(output, error); process.Dispose(); }
    }
    private sealed class Session(AiWorkerHost host) : IAiWorkerSession
    {
        private int closed;
        private readonly SemaphoreSlim serial = new(1);
        public void Close() => Interlocked.Exchange(ref closed, 1);
        public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
        {
            await serial.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref closed) != 0, this);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, host.lifetime.Token);
                await host.ConnectAsync(linked.Token);
            }
            finally { serial.Release(); }
        }
        public async Task<AiMessage> CommandAsync(string type, object payload, Action<AiMessage>? onEvent = null, string? messageId = null, CancellationToken cancellationToken = default)
        {
            await serial.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref closed) != 0, this);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, host.lifetime.Token);
                await host.ConnectAsync(linked.Token);
                return await host.CommandAsync(type, payload, onEvent, messageId, linked.Token);
            }
            finally { serial.Release(); }
        }
    }
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            lock (idleLock) { idleGeneration++; idle?.Dispose(); idle = null; }
            await StopAsync(true);
        }
        finally { gate.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        Task closing;
        lock (idleLock) { idle?.Dispose(); idle = null; closing = idleTask; }
        await closing;
        await gate.WaitAsync();
        try { await StopAsync(true); }
        finally { gate.Release(); }
        // Waiters use lifetime.Token; keep synchronization primitives valid until they unwind.
    }
}
