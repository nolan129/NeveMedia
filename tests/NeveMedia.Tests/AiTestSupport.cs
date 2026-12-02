using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Tests;

internal sealed class AiProgress<T>(Action<T> report) : IProgress<T>
{ public void Report(T value) => report(value); }
internal sealed class AiDisk : IAiDiskSpace
{ public long Bytes { get; set; } = 100_000_000_000; public long FreeBytes(string path) => Bytes; }
internal sealed class AiTemp : IDisposable
{
    public string Root { get; } = Path.Combine(Directory.GetCurrentDirectory(), ".ai-test-data", Guid.NewGuid().ToString("N"));
    public AiTemp() => Directory.CreateDirectory(Root);
    public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
}
internal sealed class AiFakeClient : IAiWorkerClient, IAiWorkerSession
{
    public AiActivityGate Activities => AiActivityGate.For(this);
    private readonly SemaphoreSlim gate = new(1);
    public readonly HashSet<string> Using = [];
    public readonly List<(string Type, JsonElement Payload)> Commands = [];
    public Func<string, JsonElement, Action<AiMessage>?, CancellationToken, Task<AiMessage>>? Handle;
    public bool IsModelInUse(string id) => Using.Contains(id);
    public async Task<T> RunExclusiveAsync<T>(Func<IAiWorkerSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    { await gate.WaitAsync(cancellationToken); try { return await operation(this, cancellationToken); } finally { gate.Release(); } }
    public Task<AiMessage> CommandAsync(string type, object payload, Action<AiMessage>? onEvent = null, string? messageId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var p = JsonSerializer.SerializeToElement(payload, AiMessage.Json); Commands.Add((type, p));
        return Handle?.Invoke(type, p, onEvent, cancellationToken) ?? Task.FromResult(Reply(type switch
        { "LoadModels" => "ModelsLoaded", "UnloadModels" => "ModelsUnloaded", "TranscribeFile" => "JobDone", _ => "RuntimeInfo" }, new { }));
    }
    public static AiMessage Reply(string type, object payload) => AiMessage.Create(type, payload, Guid.Empty.ToString(), 1);
}
internal sealed class AiModels : IModelManager
{
    public List<ModelStatus> Items { get; } = ModelManifest.LoadDefault().Models.Select(m => new ModelStatus(m.Descriptor, ModelInstallState.Installed, "test-model/" + m.Descriptor.Id, 1, null)).ToList();
    public Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelStatus>>(Items.ToArray());
    public Task InstallAsync(string modelId, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Implicit install forbidden");
    public Task RemoveAsync(string modelId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
internal sealed class AiProbe : IAiRuntimeProbe
{
    public AiRuntimeStatus Status = new(true, "python", true, "fake GPU", null);
    public Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default) => Task.FromResult(Status);
}
internal sealed class AiServiceFixture : IDisposable
{
    public StorageFixture Storage { get; } = new();
    public AiFakeClient Client { get; } = new();
    public AiModels Models { get; } = new();
    public AiProbe Probe { get; } = new();
    public AiDisk Disk { get; } = new();
    public QuotaPolicy Quota { get; set; } = new();
    public SubtitleServiceOptions Options { get; set; } = new();
    public SubtitleService Service => new(Storage.Store, Storage.Leases, new(Storage.Store, Storage.Cleanup, Quota),
        Storage.Roots, Storage.Clock, Quota, Storage.Owner, Probe, Models, Client, Disk, Options);
    public AiServiceFixture()
    {
        Client.Handle = (type, p, events, ct) =>
        {
            if (type == "TranscribeFile") Emit(events, p, Cue());
            return Task.FromResult(AiFakeClient.Reply(type == "TranscribeFile" ? "JobDone" : type == "UnloadModels" ? "ModelsUnloaded" : "ModelsLoaded", new { }));
        };
    }
    public static SubtitleCue Cue(string id = "one", long start = 0, long end = 1_000_000, string text = "Neve 2026", string? translation = "Neve 2026 tiếng Việt") =>
        new(id, start, end, text, translation, "en", 1, SubtitleCueStatus.Final);
    public static void Emit(Action<AiMessage>? events, JsonElement payload, SubtitleCue cue) =>
        events?.Invoke(AiFakeClient.Reply("CueFinal", new { jobId = payload.GetProperty("jobId").GetString(), cue }));
    public Task<SubtitleResult> Generate(MediaArtifact source, CancellationToken ct = default) => Service.GenerateAsync(new(source.Id, "en", "vi", "balanced"), cancellationToken: ct);
    public void Dispose() => Storage.Dispose();
}

internal sealed class AiManualTime : TimeProvider
{
    private long ticks;
    private readonly List<Timer> timers = [];
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => ticks;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    { var timer = new Timer(this, callback, state); lock (timers) timers.Add(timer); timer.Change(dueTime, period); return timer; }
    public void Advance(TimeSpan duration)
    {
        ticks += duration.Ticks;
        Timer[] due;
        lock (timers) due = timers.Where(t => !t.Disposed && t.Due <= ticks).ToArray();
        foreach (var t in due) { t.Due = t.Period < 0 ? long.MaxValue : ticks + t.Period; t.Callback(t.State); }
    }
    private sealed class Timer(AiManualTime clock, TimerCallback callback, object? state) : ITimer
    {
        public TimerCallback Callback { get; } = callback;
        public object? State { get; } = state;
        public long Due = long.MaxValue, Period = -1;
        public bool Disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        { Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.ticks + dueTime.Ticks; Period = period.Ticks; return !Disposed; }
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

/// <summary>In-process fake child with a REAL named-pipe client. No Python/model, no sleeps.</summary>
internal sealed class AiPipeWorker(AiWorkerLaunchContext context) : IAiWorkerProcess
{
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource life = new();
    private readonly SemaphoreSlim emit = new(1);
    private NamedPipeClientStream? stream;
    private AiNdjsonConnection? pipe;
    private Task running = Task.CompletedTask;
    private string sessionId = Guid.Empty.ToString();
    private long sequence;
    public bool BadToken, BadSession, BadReady;
    public int Terminations, Commands;
    public TaskCompletionSource Shutdown { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<AiMessage> Transcribe { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Func<AiMessage, AiPipeWorker, Task>? Handle;
    public Task Completion => completion.Task;
    public void Start() => running = RunAsync();
    private async Task RunAsync()
    {
        try
        {
            stream = new NamedPipeClientStream(".", context.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await stream.ConnectAsync(life.Token); pipe = new(stream);
            var hello = await pipe.ReadAsync(life.Token) ?? throw new IOException(); sessionId = hello.SessionId;
            await pipe.WriteAsync(AiMessage.Create("Hello", new { token = BadToken ? new string('0', 64) : context.Token },
                BadSession ? Guid.NewGuid().ToString() : sessionId, 0, hello.MessageId), life.Token);
            await SendAsync(BadReady ? "RuntimeInfo" : "WorkerReady", new { pythonVersion = "fake" }, hello.MessageId);
            while (await pipe.ReadAsync(life.Token) is { } command)
            {
                Commands++;
                if (command.Type == "Shutdown") { Shutdown.TrySetResult(); break; }
                if (command.Type == "TranscribeFile") Transcribe.TrySetResult(command);
                if (Handle is not null) await Handle(command, this);
                else await DefaultAsync(command);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        finally { stream?.Dispose(); completion.TrySetResult(); }
    }
    public Task DefaultAsync(AiMessage command) => command.Type switch
    {
        "ProbeRuntime" => SendAsync("RuntimeInfo", new { cudaAvailable = true, gpuName = "fake", ctranslate2 = "4.9.1", fasterWhisper = "1.2.1" }, command.MessageId),
        "LoadModels" => SendAsync("ModelsLoaded", new { }, command.MessageId),
        "UnloadModels" => SendAsync("ModelsUnloaded", new { }, command.MessageId),
        "CancelJob" => SendAsync("JobCancelled", command.Payload, command.MessageId),
        "TranscribeFile" => SendAsync("JobDone", new { }, command.MessageId),
        _ => SendAsync("JobFailed", new { code = "UnknownCommand", message = "private transcript", terminal = false }, command.MessageId)
    };
    public async Task SendAsync(string type, object payload, string correlation, string? messageId = null, long? overrideSequence = null)
    {
        await emit.WaitAsync(life.Token);
        try { await pipe!.WriteAsync(AiMessage.Create(type, payload, sessionId, overrideSequence ?? ++sequence, correlation, messageId), life.Token); }
        finally { emit.Release(); }
    }
    public async Task OversizeAsync() => await stream!.WriteAsync(new byte[AiNdjsonConnection.MaxMessageBytes + 1], life.Token);
    public void Terminate() { Terminations++; life.Cancel(); stream?.Dispose(); completion.TrySetResult(); }
    public async ValueTask DisposeAsync() { Terminate(); await running; life.Dispose(); }
}

internal sealed class AiHostFixture : IAsyncDisposable
{
    public AiManualTime Time { get; } = new();
    public List<AiPipeWorker> Workers { get; } = [];
    public Action<AiPipeWorker>? Configure;
    public AiWorkerHost Host { get; }
    public AiHostFixture()
    {
        Host = new(options: new() { TimeProvider = Time }, launcher: (context, ct) =>
        {
            var worker = new AiPipeWorker(context); Configure?.Invoke(worker); Workers.Add(worker); worker.Start();
            return Task.FromResult<IAiWorkerProcess>(worker);
        });
    }
    public Task<AiMessage> Command(string type = "ProbeRuntime", object? payload = null, string? id = null, CancellationToken ct = default) =>
        Host.RunExclusiveAsync((s, token) => s.CommandAsync(type, payload ?? new { }, messageId: id, cancellationToken: token), ct);
    public ValueTask DisposeAsync() => new(Host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
}
