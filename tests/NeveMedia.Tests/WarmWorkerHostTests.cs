using System.Collections.Concurrent;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;
using NeveMedia.Infrastructure.Ai.Live;

namespace NeveMedia.Tests;

public sealed class WarmWorkerHostTests
{
    [Fact]
    public async Task Warmup_serializes_with_live_start_and_never_loads_models_itself()
    {
        await using var f = new WarmHostFixture();
        await using var audio = new LiveWorker();
        var seen = new TaskCompletionSource<AiMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Handle = async (m, w) =>
        {
            if (m.Type == "Warmup") { seen.TrySetResult(m); return; }
            if (m.Type is "StartLive" or "StopLive")
            {
                var reply = await audio.CommandAsync(m.Type, m.Payload);
                await w.SendAsync(reply.Type, reply.Payload, m.MessageId);
            }
            else await w.DefaultAsync(m);
        };
        var warm = f.Host.WarmUpAsync();
        var command = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => f.Host.WarmUpAsync()));
        Assert.Equal(new[] { "Warmup" }, f.Commands.ToArray());
        var capture = new LiveCapture();
        var service = new LiveSubtitleService(new AiProbe(), new AiModels(), f.Host, capture, [], new LiveKeys());
        var start = service.StartAsync(LiveFixture.Request());
        try
        {
            Assert.False(start.IsCompleted);
            await f.Workers[0].SendAsync("WarmedUp", new { seconds = 1.5 }, command.MessageId);
            await warm.WaitAsync(TimeSpan.FromSeconds(5));
            await start.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { "Warmup", "LoadModels", "StartLive" }, f.Commands.ToArray());
            Assert.Single(f.Workers);
        }
        finally { await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.False(capture.Running);
    }

    [Theory]
    [InlineData("UnknownCommand")]
    [InlineData("RuntimeError")]
    [InlineData("failed")]
    [InlineData("UnknownReply")]
    public async Task Failure_is_silent_and_retries_only_after_sixty_seconds(string failure)
    {
        await using var f = new WarmHostFixture(idleTimeout: TimeSpan.FromMinutes(10));
        f.Handle = (m, w) => m.Type != "Warmup" ? w.DefaultAsync(m) : failure switch
        {
            "failed" => w.SendAsync("WarmedUp", new { seconds = 0, failed = true }, m.MessageId),
            "UnknownReply" => w.SendAsync("UnknownCommand", new { }, m.MessageId),
            _ => w.SendAsync("JobFailed", new { code = failure, terminal = false }, m.MessageId)
        };
        await f.Host.WarmUpAsync().WaitAsync(TimeSpan.FromSeconds(5));
        f.Time.Advance(TimeSpan.FromSeconds(59));
        await f.Host.WarmUpAsync();
        Assert.Single(f.Commands);
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await f.Host.WarmUpAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, f.Commands.Count(c => c == "Warmup"));
    }

    [Fact]
    public async Task Timeout_at_thirty_seconds_reaps_child_and_enters_cooldown()
    {
        await using var f = new WarmHostFixture();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Handle = (m, w) =>
        {
            if (m.Type == "Warmup") { seen.TrySetResult(); return Task.CompletedTask; }
            return w.DefaultAsync(m);
        };
        var warm = f.Host.WarmUpAsync();
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Time.Advance(TimeSpan.FromSeconds(29)); Assert.False(warm.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await warm.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(f.Workers[0].Completion.IsCompleted);
        await f.Host.WarmUpAsync(); Assert.Single(f.Workers);
        Assert.DoesNotContain("CancelJob", f.Commands);
    }

    [Fact]
    public async Task Warmup_counts_as_activity_but_does_not_disable_idle_shutdown()
    {
        await using var f = new WarmHostFixture();
        await f.Host.WarmUpAsync().WaitAsync(TimeSpan.FromSeconds(5));
        f.Time.Advance(TimeSpan.FromSeconds(59)); Assert.False(f.Workers[0].Completion.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await f.Workers[0].Shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(f.Commands, c => Assert.Equal("Warmup", c));
    }

    [Fact]
    public async Task Missing_runtime_does_not_launch_worker()
    {
        await using var f = new WarmHostFixture(runtimePresent: false);
        await f.Host.WarmUpAsync(); Assert.Empty(f.Workers);
    }

    [Fact]
    public async Task Busy_worker_is_skipped_instead_of_queuing_warmup()
    {
        await using var f = new WarmHostFixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = f.Host.RunExclusiveAsync(async (_, _) => { entered.SetResult(); await release.Task; return true; });
        await entered.Task;
        await f.Host.WarmUpAsync(); Assert.Empty(f.Workers);
        release.SetResult(); await busy;
    }

    [Fact]
    public async Task Cancellation_during_handshake_reaps_starting_child()
    {
        await using var f = new WarmHostFixture();
        f.HangHandshake = true;
        using var cancellation = new CancellationTokenSource();
        var warm = f.Host.WarmUpAsync(cancellation.Token);
        Assert.Single(f.Workers);
        cancellation.Cancel();
        await warm.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(f.Workers.Single().Completion.IsCompleted);
        await f.Host.WarmUpAsync(); Assert.Single(f.Workers);
    }
}

internal sealed class WarmHostFixture : IAsyncDisposable
{
    private readonly AiTemp temp = new();
    public AiManualTime Time { get; } = new();
    public List<AiPipeWorker> Workers { get; } = [];
    public ConcurrentQueue<string> Commands { get; } = new();
    public Func<AiMessage, AiPipeWorker, Task>? Handle;
    public bool HangHandshake;
    public AiWorkerHost Host { get; }
    public WarmHostFixture(bool runtimePresent = true, TimeSpan? idleTimeout = null)
    {
        string python = Path.Combine(temp.Root, "python.exe");
        string worker = Path.Combine(temp.Root, "workers", "ai", "neve_ai");
        Directory.CreateDirectory(worker);
        File.WriteAllText(Path.Combine(worker, "__main__.py"), "");
        if (runtimePresent) File.WriteAllText(python, "");
        // A missing-runtime test must not discover the developer's repository venv in an ancestor.
        string searchRoot = runtimePresent ? temp.Root : Path.GetTempPath();
        var locator = new AiRuntimeLocator(searchRoot, temp.Root, _ => python, searchRoot);
        Host = new(locator, new() { TimeProvider = Time, IdleTimeout = idleTimeout ?? TimeSpan.FromSeconds(60) }, (context, _) =>
        {
            var child = new AiPipeWorker(context);
            child.Handle = (m, w) =>
            {
                Commands.Enqueue(m.Type);
                return Handle?.Invoke(m, w) ?? (m.Type == "Warmup" ?
                    w.SendAsync("WarmedUp", new { seconds = 1 }, m.MessageId) : w.DefaultAsync(m));
            };
            Workers.Add(child); if (!HangHandshake) child.Start();
            return Task.FromResult<IAiWorkerProcess>(child);
        });
    }
    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }
}
