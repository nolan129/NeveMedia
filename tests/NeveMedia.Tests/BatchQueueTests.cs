using System.Collections.Concurrent;
using NeveMedia.Application.Batch;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public sealed class BatchQueueTests
{
    private static BatchRequest Request(string path, BatchKind kind = BatchKind.Compress) => new(path, kind, new(), new());
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
    private sealed class Runner : IBatchJobRunner
    {
        public readonly ConcurrentQueue<string> Started = new();
        public readonly ConcurrentDictionary<string, TaskCompletionSource<BatchResult>> Jobs = new();
        public readonly ConcurrentDictionary<BatchKind, int> Counts = new();
        public readonly ConcurrentDictionary<BatchKind, int> Peaks = new();
        public readonly ConcurrentDictionary<string, IProgress<double>> Progress = new();
        public Func<BatchRequest, CancellationToken, Task<IDisposable?>>? Acquire;
        public Task<IDisposable?> AcquireAsync(BatchRequest request, CancellationToken cancellationToken) =>
            Acquire?.Invoke(request, cancellationToken) ?? Task.FromResult<IDisposable?>(null);
        public async Task<BatchResult> RunAsync(BatchRequest request, IProgress<double> progress, CancellationToken cancellationToken)
        {
            int count = Counts.AddOrUpdate(request.Kind, 1, (_, old) => old + 1);
            Peaks.AddOrUpdate(request.Kind, count, (_, old) => Math.Max(old, count));
            var job = new TaskCompletionSource<BatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            Jobs[request.SourcePath] = job; Progress[request.SourcePath] = progress; Started.Enqueue(request.SourcePath);
            try { return await job.Task.WaitAsync(cancellationToken); }
            finally { Counts.AddOrUpdate(request.Kind, 0, (_, old) => old - 1); }
        }
        public void Done(string path) => Jobs[path].SetResult(new(true, [new("result", path + ".out")]));
    }
    [Fact]
    public async Task BatchQueue_fifo_and_one_per_resource_but_two_resources_run_together()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner);
        queue.SetPaused(true);
        foreach (var request in new[] { Request("c1"), Request("s1", BatchKind.Subtitle), Request("c2"), Request("s2", BatchKind.Subtitle) }) queue.Add(request);
        queue.SetPaused(false);
        await Until(() => runner.Started.Count == 2);
        Assert.Contains("c1", runner.Started); Assert.Contains("s1", runner.Started);
        Assert.DoesNotContain("c2", runner.Started); Assert.DoesNotContain("s2", runner.Started);
        runner.Done("c1"); await Until(() => runner.Started.Contains("c2"));
        runner.Done("s1"); await Until(() => runner.Started.Contains("s2"));
        runner.Done("c2"); runner.Done("s2"); await Until(() => !queue.IsBusy);
        Assert.All(runner.Peaks.Values, peak => Assert.Equal(1, peak));
        Assert.All(queue.Items, item => { Assert.Equal(BatchState.Done, item.State); Assert.Equal(1, item.Progress); });
    }
    [Fact]
    public async Task BatchQueue_cancel_running_and_queued_does_not_stop_next_job()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner);
        var first = queue.Add(Request("first")); var canceled = queue.Add(Request("cancel")); queue.Add(Request("last"));
        await Until(() => runner.Started.Contains("first"));
        queue.Cancel(canceled.Id!.Value); queue.Cancel(first.Id!.Value);
        await Until(() => runner.Started.Contains("last"));
        runner.Done("last"); await Until(() => !queue.IsBusy);
        Assert.DoesNotContain("cancel", runner.Started);
        Assert.Equal(2, queue.Items.Count(i => i.State == BatchState.Canceled));
    }
    [Fact]
    public async Task BatchQueue_failure_isolated_and_retry_joins_fifo_tail_with_reset_progress()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner);
        var first = queue.Add(Request("bad")); queue.Add(Request("next"));
        await Until(() => runner.Started.Contains("bad")); runner.Progress["bad"].Report(.8);
        runner.Jobs["bad"].SetException(new IOException("fixture"));
        await Until(() => runner.Started.Contains("next"));
        Assert.Equal(BatchState.Failed, queue.Items[0].State); Assert.Contains("fixture", queue.Items[0].Error);
        queue.Add(Request("ahead")); Assert.True(queue.Retry(first.Id!.Value)); Assert.Equal(0, queue.Items.Last().Progress);
        runner.Done("next"); await Until(() => runner.Started.Contains("ahead"));
        runner.Done("ahead"); await Until(() => runner.Started.Count == 4); runner.Done("bad"); await Until(() => !queue.IsBusy);
        Assert.Equal(new[] { "bad", "next", "ahead", "bad" }, runner.Started.ToArray());
        Assert.Null(queue.Items.Last().Error);
    }
    [Fact]
    public async Task BatchQueue_capacity_counts_visible_items_and_clear_frees_terminal_slots()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner); queue.SetPaused(true);
        for (int n = 0; n < 100; n++) Assert.True(queue.Add(Request("file" + n)).Accepted);
        var full = queue.Add(Request("overflow")); Assert.False(full.Accepted); Assert.Contains("100", full.Error);
        queue.CancelAll(); queue.ClearFinished(); Assert.Empty(queue.Items);
        Assert.True(queue.Add(Request("new")).Accepted);
    }
    [Fact]
    public async Task BatchQueue_pause_does_not_interrupt_running_and_blocks_next_start()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner);
        queue.Add(Request("first")); queue.Add(Request("next")); await Until(() => runner.Started.Contains("first"));
        queue.SetPaused(true); runner.Done("first"); await Until(() => queue.Items[0].State == BatchState.Done);
        await Task.Delay(100); Assert.Single(runner.Started);
        queue.SetPaused(false); await Until(() => runner.Started.Contains("next")); runner.Done("next"); await Until(() => !queue.IsBusy);
    }
    [Fact]
    public async Task BatchQueue_ai_live_busy_waits_queued_and_compression_continues_then_reservation_excludes_live()
    {
        var gate = new AiActivityGate(); using var live = gate.TryEnter(true)!;
        var admission = new BatchAiAdmission(gate);
        var runner = new Runner { Acquire = (request, ct) => request.Kind == BatchKind.Subtitle ? admission.AcquireAsync(ct) : Task.FromResult<IDisposable?>(null) };
        await using var queue = new BatchQueue(runner);
        queue.Add(Request("subtitle", BatchKind.Subtitle)); queue.Add(Request("compress"));
        await Until(() => runner.Started.Contains("compress")); await Task.Delay(250);
        Assert.Equal(BatchState.Queued, queue.Items[0].State); Assert.DoesNotContain("subtitle", runner.Started);
        live.Dispose(); await Until(() => runner.Started.Contains("subtitle")); Assert.Null(gate.TryEnter(true));
        runner.Done("subtitle"); runner.Done("compress"); await Until(() => !queue.IsBusy);
        using var nextLive = gate.TryEnter(true); Assert.NotNull(nextLive);
    }
    [Fact]
    public async Task BatchQueue_cancel_ai_wait_and_stop_release_every_lane()
    {
        var gate = new AiActivityGate(); using var live = gate.TryEnter(true)!;
        var admission = new BatchAiAdmission(gate); var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Runner { Acquire = (request, ct) => { waiting.TrySetResult(); return admission.AcquireAsync(ct); } };
        await using var queue = new BatchQueue(runner); var added = queue.Add(Request("wait", BatchKind.Subtitle));
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5)); queue.Cancel(added.Id!.Value);
        await Until(() => !queue.IsBusy); Assert.Equal(BatchState.Canceled, queue.Items[0].State); Assert.Empty(runner.Started);
        await queue.StopAsync(); Assert.False(queue.Add(Request("after-stop")).Accepted);
    }
    [Fact]
    public async Task BatchQueue_pause_while_waiting_ai_does_not_start_when_gate_opens()
    {
        var ready = new TaskCompletionSource<IDisposable?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Runner { Acquire = (_, _) => { entered.TrySetResult(); return ready.Task; } };
        await using var queue = new BatchQueue(runner); queue.Add(Request("s", BatchKind.Subtitle));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); queue.SetPaused(true); ready.SetResult(null);
        await Task.Delay(100); Assert.Empty(runner.Started); Assert.Equal(BatchState.Queued, queue.Items[0].State);
        queue.SetPaused(false); await Until(() => runner.Started.Contains("s")); runner.Done("s"); await Until(() => !queue.IsBusy);
    }
    [Fact]
    public async Task BatchQueue_cancel_and_wait_keeps_queue_usable_when_app_exit_is_deferred()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner);
        queue.Add(Request("cancel")); await Until(() => runner.Started.Contains("cancel"));
        await queue.CancelAndWaitAsync(); Assert.False(queue.IsBusy);
        Assert.True(queue.Add(Request("continue")).Accepted); await Until(() => runner.Started.Contains("continue"));
        runner.Done("continue"); await Until(() => !queue.IsBusy);
    }
    [Fact]
    public async Task BatchQueue_progress_clamped_and_stale_callbacks_do_not_modify_terminal_or_retry()
    {
        var runner = new Runner(); await using var queue = new BatchQueue(runner); queue.Add(Request("p"));
        await Until(() => runner.Started.Contains("p")); var report = runner.Progress["p"];
        report.Report(.5); report.Report(double.NaN); report.Report(.2); Assert.Equal(.5, queue.Items[0].Progress);
        report.Report(2); Assert.Equal(1, queue.Items[0].Progress);
        runner.Done("p"); await Until(() => !queue.IsBusy); report.Report(0);
        Assert.Equal(1, queue.Items[0].Progress); queue.ClearFinished(); Assert.Empty(queue.Items);
    }
}
