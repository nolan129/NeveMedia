namespace NeveMedia.Application.Batch;

/// <summary>Session-only queue: two FIFO lanes, one consumer per resource. Snapshots are immutable.</summary>
public sealed class BatchQueue : IAsyncDisposable
{
    public const int Capacity = 100;
    private readonly object sync = new();
    private readonly List<BatchItem> items = [];
    private readonly IBatchJobRunner runner;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim[] signals = [new(0, 1), new(0, 1)];
    private readonly Dictionary<Guid, CancellationTokenSource> active = [];
    private readonly Task[] consumers;
    private bool paused, stopped;
    public event Action? Changed;
    public BatchQueue(IBatchJobRunner runner)
    {
        this.runner = runner;
        consumers = Enum.GetValues<BatchKind>().Select(kind => Task.Run(() => ConsumeAsync(kind))).ToArray();
    }
    public IReadOnlyList<BatchItem> Items { get { lock (sync) return items.ToArray(); } }
    public bool IsPaused { get { lock (sync) return paused; } }
    public bool IsBusy { get { lock (sync) return active.Count > 0 || items.Any(i => i.State is BatchState.Queued or BatchState.Running); } }
    public BatchAddResult Add(BatchRequest request)
    {
        Guid id;
        lock (sync)
        {
            if (stopped) return new(false, null, "Hàng đợi đã dừng.");
            if (items.Count >= Capacity) return new(false, null, "Hàng đợi đã đầy (tối đa 100 mục). Hãy xóa mục đã xong trước khi thêm.");
            if (!Enum.IsDefined(request.Kind) || string.IsNullOrWhiteSpace(request.SourcePath) ||
                request.Kind == BatchKind.Compress && request.Compression is null ||
                request.Kind == BatchKind.Subtitle && request.Subtitle is null)
                return new(false, null, "Chưa chọn file hoặc cấu hình công việc hợp lệ.");
            var item = new BatchItem(Guid.NewGuid(), request, BatchState.Queued);
            items.Add(item); id = item.Id; Wake();
        }
        Changed?.Invoke();
        return new(true, id, null);
    }
    public void SetPaused(bool value)
    { lock (sync) { if (stopped) return; paused = value; Wake(); } Changed?.Invoke(); }
    public bool Retry(Guid id)
    {
        lock (sync)
        {
            int index = items.FindIndex(i => i.Id == id && i.State == BatchState.Failed);
            if (stopped || index < 0 || active.ContainsKey(id)) return false;
            var item = items[index]; items.RemoveAt(index);
            items.Add(item with { State = BatchState.Queued, Progress = 0, ErrorCode = null, Error = null, Outputs = null });
            Wake();
        }
        Changed?.Invoke(); return true;
    }
    public void Cancel(Guid id)
    {
        lock (sync)
        {
            int index = items.FindIndex(i => i.Id == id);
            if (index < 0) return;
            if (active.TryGetValue(id, out var cancellation)) cancellation.Cancel();
            else if (items[index].State == BatchState.Queued) items[index] = items[index] with { State = BatchState.Canceled };
        }
        Changed?.Invoke();
    }
    public void CancelAll()
    {
        lock (sync) CancelAllLocked();
        Changed?.Invoke();
    }
    private void CancelAllLocked()
    {
        foreach (var cancellation in active.Values) cancellation.Cancel();
        for (int n = 0; n < items.Count; n++)
            if (items[n].State == BatchState.Queued && !active.ContainsKey(items[n].Id)) items[n] = items[n] with { State = BatchState.Canceled };
    }
    public void ClearFinished()
    {
        lock (sync) items.RemoveAll(i => (i.State is BatchState.Done or BatchState.Failed or BatchState.Canceled) && !active.ContainsKey(i.Id));
        Changed?.Invoke();
    }
    public async Task CancelAndWaitAsync()
    {
        Guid[] pending;
        lock (sync)
        {
            pending = items.Where(i => i.State is BatchState.Queued or BatchState.Running).Select(i => i.Id).ToArray();
            CancelAllLocked();
        }
        Changed?.Invoke();
        // Only wait for this cancellation set; newly added jobs are independent of it.
        while (true)
        {
            lock (sync) if (!pending.Any(active.ContainsKey)) return;
            await Task.Delay(20).ConfigureAwait(false);
        }
    }
    private void Wake()
    {
        foreach (var signal in signals) if (signal.CurrentCount == 0) signal.Release();
    }
    private async Task ConsumeAsync(BatchKind kind)
    {
        try
        {
            while (true)
            {
                await signals[(int)kind].WaitAsync(lifetime.Token).ConfigureAwait(false);
                while (true)
                {
                    BatchItem? item;
                    CancellationTokenSource work;
                    lock (sync)
                    {
                        item = paused || stopped ? null : items.FirstOrDefault(i => i.Request.Kind == kind && i.State == BatchState.Queued);
                        if (item is null) break;
                        work = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                        active.Add(item.Id, work);
                    }
                    try
                    {
                        using var reservation = await runner.AcquireAsync(item.Request, work.Token).ConfigureAwait(false);
                        work.Token.ThrowIfCancellationRequested();
                        lock (sync)
                        {
                            // Pausing while waiting for AI must not start a new job.
                            if (paused) continue;
                            Update(item.Id, i => i with { State = BatchState.Running });
                        }
                        Changed?.Invoke();
                        var progress = new InlineProgress(value =>
                        {
                            lock (sync)
                            {
                                if (!double.IsFinite(value) || !active.TryGetValue(item.Id, out var current) || current != work) return;
                                Update(item.Id, i => i.State == BatchState.Running ? i with { Progress = Math.Max(i.Progress, Math.Clamp(value, 0, 1)) } : i);
                            }
                            Changed?.Invoke();
                        });
                        var result = await runner.RunAsync(item.Request, progress, work.Token).ConfigureAwait(false);
                        lock (sync) Update(item.Id, i => i with
                        {
                            State = work.IsCancellationRequested ? BatchState.Canceled : result.Succeeded ? BatchState.Done : BatchState.Failed,
                            Progress = result.Succeeded && !work.IsCancellationRequested ? 1 : i.Progress,
                            Outputs = result.Outputs.ToArray(), Error = result.Error, ErrorCode = result.ErrorCode
                        });
                    }
                    catch (OperationCanceledException) when (work.IsCancellationRequested)
                    { lock (sync) Update(item.Id, i => i with { State = BatchState.Canceled }); }
                    catch (Exception error)
                    {
                        lock (sync) Update(item.Id, i => i with { State = BatchState.Failed, ErrorCode = "BatchFailed",
                            Error = "Không xử lý được mục này: " + error.Message });
                    }
                    finally
                    {
                        lock (sync) { active.Remove(item.Id); work.Dispose(); }
                        Changed?.Invoke();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
    private void Update(Guid id, Func<BatchItem, BatchItem> update)
    { int index = items.FindIndex(i => i.Id == id); if (index >= 0) items[index] = update(items[index]); }
    public async Task StopAsync()
    {
        lock (sync) { stopped = true; paused = true; }
        CancelAll(); lifetime.Cancel();
        await Task.WhenAll(consumers).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    { public void Report(double value) => report(value); }
}
