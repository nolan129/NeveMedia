using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;
using NeveMedia.Infrastructure.Ai.Live;

namespace NeveMedia.Tests;

internal sealed class LiveCapture : ILiveAudioCapture
{
    public event Action<LiveAudioBlock>? BlockCaptured;
    public event Action<string>? Faulted;
    public int Starts, Stops;
    public bool Running;
    public LiveSubtitleRequest? Request;
    public Action? OnStart;
    public Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default)
    { cancellationToken.ThrowIfCancellationRequested(); Starts++; Running = true; OnStart?.Invoke(); return Task.CompletedTask; }
    public Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default)
    { Request = request; return StartAsync(request.Source, request.DeviceId, cancellationToken); }
    public Task StopAsync() { if (Running) Stops++; Running = false; return Task.CompletedTask; }
    public ValueTask DisposeAsync() => new(StopAsync());
    public void Emit(int index, int frames = 3200) => BlockCaptured?.Invoke(new(index * frames * 1_000_000L / 16000, new byte[frames * 2]));
    public void Fail() => Fail("Micro đã ngắt kết nối.");
    public void Fail(string message) => Faulted?.Invoke(message);
}
internal sealed class LiveKeys : ITranslationKeyStore
{
    public bool HasKey = true;
    public Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(HasKey);
    public Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Service must only check key presence");
    public Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
internal sealed class LiveTranslator : ITextTranslator
{
    public string EngineId => TranslationEngines.GoogleNmt;
    public string DisplayName => "Fake cloud";
    public bool SendsTextOffDevice => true;
    public readonly ConcurrentQueue<(string Text, string[] Context)> Calls = new();
    public Func<string, CancellationToken, Task<string>> Translate = (text, ct) => Task.FromResult("Dịch " + text);
    public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
    { Calls.Enqueue((text, previousSourceLines.ToArray())); return Translate(text, cancellationToken); }
}

/// <summary>No processes or inference: control is a fake session, audio is a real in-memory OS named pipe.</summary>
internal sealed class LiveWorker : IAiWorkerClient, IAiWorkerSession, IAsyncDisposable
{
    private readonly SemaphoreSlim exclusive = new(1);
    private readonly CancellationTokenSource life = new();
    public readonly ConcurrentQueue<(string Type, JsonElement Payload)> Commands = new();
    public readonly Channel<(byte[] Header, byte[] Payload)> Blocks = Channel.CreateUnbounded<(byte[], byte[])>();
    public readonly TaskCompletionSource Eof = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource StopCalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public NamedPipeClientStream? Audio;
    public Task AudioTask = Task.CompletedTask;
    public bool ReadAudio = true, RejectToken, HangStop;
    public Func<JsonElement, Task>? Load;
    public string? LiveId;
    private Action<AiMessage>? events;
    public bool IsModelInUse(string modelId) => false;
    public async Task<T> RunExclusiveAsync<T>(Func<IAiWorkerSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    { await exclusive.WaitAsync(cancellationToken); try { return await operation(this, life.Token); } finally { exclusive.Release(); } }
    public async Task<AiMessage> CommandAsync(string type, object payload, Action<AiMessage>? onEvent = null, string? messageId = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var p = JsonSerializer.SerializeToElement(payload, AiMessage.Json); Commands.Enqueue((type, p));
        switch (type)
        {
            case "LoadModels":
                if (Load is not null) await Load(p);
                return AiFakeClient.Reply("ModelsLoaded", new { });
            case "StartLive":
                events = onEvent; LiveId = p.GetProperty("liveId").GetString();
                var spec = p.GetProperty("audioPipe");
                Audio = new NamedPipeClientStream(".", spec.GetProperty("name").GetString()!, PipeDirection.InOut, PipeOptions.Asynchronous);
                await Audio.ConnectAsync(cancellationToken);
                await Audio.WriteAsync(Encoding.ASCII.GetBytes((RejectToken ? new string('0', 64) : spec.GetProperty("token").GetString()) + "\n"), cancellationToken);
                if (ReadAudio) AudioTask = ReadAsync();
                return AiFakeClient.Reply("LiveStarted", new { liveId = LiveId });
            case "StopLive":
                StopCalled.TrySetResult();
                if (HangStop) await Task.Delay(Timeout.Infinite, cancellationToken);
                if (ReadAudio) await AudioTask.WaitAsync(cancellationToken);
                return AiFakeClient.Reply("LiveStopped", new { liveId = LiveId, cueCount = 0 });
            default: return AiFakeClient.Reply("ModelsUnloaded", new { });
        }
    }
    private async Task ReadAsync()
    {
        try
        {
            while (true)
            {
                byte[] header = new byte[48];
                int first = await Audio!.ReadAsync(header.AsMemory(0, 1), life.Token);
                if (first == 0) { Eof.TrySetResult(); return; }
                await Audio.ReadExactlyAsync(header.AsMemory(1), life.Token);
                int bytes = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(44));
                byte[] data = new byte[bytes]; await Audio.ReadExactlyAsync(data, life.Token);
                Blocks.Writer.TryWrite((header, data));
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
    public void Emit(SubtitleCue cue) => events?.Invoke(AiFakeClient.Reply("LiveCue", new { liveId = LiveId, cue }));
    public void Event(string type, object payload) => events?.Invoke(AiFakeClient.Reply(type, payload));
    public async ValueTask DisposeAsync() { life.Cancel(); Audio?.Dispose(); await AudioTask; life.Dispose(); }
}

internal sealed class LiveFixture : IAsyncDisposable
{
    public readonly LiveWorker Worker = new();
    public readonly LiveCapture Capture = new();
    public readonly AiProbe Probe = new();
    public readonly AiModels Models = new();
    public readonly LiveKeys Keys = new();
    public readonly LiveTranslator Translator = new();
    public readonly Channel<SubtitleCue> Cues = Channel.CreateUnbounded<SubtitleCue>();
    public readonly Channel<LiveStatus> Statuses = Channel.CreateUnbounded<LiveStatus>();
    public readonly ConcurrentQueue<LiveStatus> AllStatuses = new();
    public LiveSubtitleService Service { get; }
    public LiveFixture(TimeProvider? time = null, LiveSubtitleOptions? options = null, bool translator = true)
    {
        Service = new(Probe, Models, Worker, Capture, translator ? [Translator] : [], Keys, time, options);
        Service.CueChanged += c => Cues.Writer.TryWrite(c);
        Service.StatusChanged += s => { AllStatuses.Enqueue(s); Statuses.Writer.TryWrite(s); };
    }
    public static LiveSubtitleRequest Request(string engine = TranslationEngines.Nllb, string? target = "vi", string profile = "balanced") =>
        new(LiveAudioSourceKind.SystemLoopback, null, "auto", target, engine, profile);
    public static SubtitleCue Cue(string id = "one", int revision = 1, SubtitleCueStatus status = SubtitleCueStatus.Final, long start = 0) =>
        new(id, start, start + 1_000_000, "Source " + id, null, "en", revision, status);
    public async Task<SubtitleCue> WaitCue(Func<SubtitleCue, bool> match)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true) { var c = await Cues.Reader.ReadAsync(timeout.Token); if (match(c)) return c; }
    }
    public async Task<LiveStatus> WaitStatus(Func<LiveStatus, bool> match)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true) { var s = await Statuses.Reader.ReadAsync(timeout.Token); if (match(s)) return s; }
    }
    public async ValueTask DisposeAsync() { await Service.StopAsync().WaitAsync(TimeSpan.FromSeconds(8)); await Worker.DisposeAsync(); }
}
