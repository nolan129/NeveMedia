using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;
using NeveMedia.Infrastructure.Ai.Live;

namespace NeveMedia.Tests;

public sealed class WarmLiveSubtitleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prepare_is_best_effort_and_skips_live_and_file_work(bool fail)
    {
        await using var liveWorker = new LiveWorker();
        var client = new WarmClient(liveWorker) { Fail = fail };
        var service = new LiveSubtitleService(new AiProbe(), new AiModels(), client, new LiveCapture(), [], new LiveKeys());
        await service.PrepareAsync(); Assert.Equal(1, client.Warmups);
        using (client.Activities.TryEnter(false)) await service.PrepareAsync();
        Assert.Equal(1, client.Warmups);
        await service.StartAsync(LiveFixture.Request());
        try { await service.PrepareAsync(); Assert.Equal(1, client.Warmups); }
        finally { await service.StopAsync(); }
        await service.PrepareAsync(); Assert.Equal(2, client.Warmups);
    }

    [Theory]
    [InlineData("vi", "Đang nạp model nhận dạng và dịch (lần đầu có thể mất ~10–20 giây)…")]
    [InlineData(null, "Đang nạp model nhận dạng…")]
    public async Task Startup_steps_are_ordered_and_load_models_is_not_split(string? target, string loadStep)
    {
        await using var f = new LiveFixture();
        await f.Service.StartAsync(LiveFixture.Request(target: target));
        await f.WaitStatus(s => s.State == "listening");
        Assert.Equal(new[]
        {
            "Đang kiểm tra AI runtime…", "Đang kiểm tra model…", "Đang khởi động AI worker…",
            loadStep, "Đang mở thiết bị âm thanh…", "Đang kết nối luồng âm thanh…"
        }, f.AllStatuses.Where(s => s.State == "starting").Select(s => s.Message));
        Assert.Single(f.Worker.Commands, c => c.Type == "LoadModels");
    }

    [Theory]
    [InlineData("probe")]
    [InlineData("load")]
    [InlineData("capture")]
    [InlineData("connect")]
    public async Task Stop_during_startup_cancels_and_releases_admission(string stage)
    {
        await using var worker = new LiveWorker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new WarmClient(worker) { Stage = stage, Entered = entered };
        var capture = new WarmCapture(stage == "capture", entered);
        var probe = new WarmProbe(stage == "probe", entered);
        var service = new LiveSubtitleService(probe, new AiModels(), client, capture, [], new LiveKeys());
        var start = service.StartAsync(LiveFixture.Request());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.False(service.IsRunning); Assert.False(capture.Running);
        using var reservation = client.Activities.TryEnter(false); Assert.NotNull(reservation);
    }

    [Fact]
    public async Task Cancelling_live_while_waiting_for_warmup_does_not_abort_warmup()
    {
        await using var f = new WarmHostFixture();
        var entered = new TaskCompletionSource<AiMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Handle = (m, w) =>
        {
            if (m.Type == "Warmup") { entered.TrySetResult(m); return Task.CompletedTask; }
            return w.DefaultAsync(m);
        };
        var warm = f.Host.WarmUpAsync();
        var command = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var service = new LiveSubtitleService(new AiProbe(), new AiModels(), f.Host, new LiveCapture(), [], new LiveKeys());
        var start = service.StartAsync(LiveFixture.Request());
        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.False(warm.IsCompleted);
        await f.Workers[0].SendAsync("WarmedUp", new { seconds = 1 }, command.MessageId);
        await warm.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "Warmup" }, f.Commands.ToArray());
    }
}

internal sealed class WarmClient(LiveWorker worker) : IAiWorkerClient, IAiWorkerSession
{
    public AiActivityGate Activities => AiActivityGate.For(this);
    public int Warmups;
    public bool Fail;
    public string? Stage;
    public TaskCompletionSource? Entered;
    public bool IsModelInUse(string modelId) => false;
    public Task WarmUpAsync(CancellationToken cancellationToken = default)
    { Warmups++; return Fail ? Task.FromException(new AiWorkerException("UnknownCommand", "safe")) : Task.CompletedTask; }
    public Task<T> RunExclusiveAsync<T>(Func<IAiWorkerSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        worker.RunExclusiveAsync((_, _) => operation(this, cancellationToken), cancellationToken);
    public async Task<AiMessage> CommandAsync(string type, object payload, Action<AiMessage>? onEvent = null,
        string? messageId = null, CancellationToken cancellationToken = default)
    {
        if (Stage == "load" && type == "LoadModels" || Stage == "connect" && type == "StartLive")
        { Entered!.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
        return await worker.CommandAsync(type, payload, onEvent, messageId, cancellationToken);
    }
}

internal sealed class WarmProbe(bool block, TaskCompletionSource entered) : IAiRuntimeProbe
{
    public async Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default)
    {
        if (block) { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
        return new(true, "fake", true, "fake", null);
    }
}

internal sealed class WarmCapture(bool block, TaskCompletionSource entered) : ILiveAudioCapture
{
    private readonly LiveCapture capture = new();
    public bool Running => capture.Running;
    public event Action<LiveAudioBlock>? BlockCaptured { add => capture.BlockCaptured += value; remove => capture.BlockCaptured -= value; }
    public event Action<string>? Faulted { add => capture.Faulted += value; remove => capture.Faulted -= value; }
    public async Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default)
    {
        await capture.StartAsync(source, deviceId, cancellationToken);
        if (block) { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken); }
    }
    public Task StopAsync() => capture.StopAsync();
    public ValueTask DisposeAsync() => capture.DisposeAsync();
}
