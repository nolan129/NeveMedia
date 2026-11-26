using System.Collections.Concurrent;

namespace NeveMedia.Recorder.Worker;

/// <summary>Keeps async worker continuations on the thread that initialized COM/WinRT.</summary>
internal sealed class WorkerEventLoop : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();
    public override void Post(SendOrPostCallback callback, object? state) => queue.Add((callback, state));

    public static void Run(Func<Task> work)
    {
        var previous = Current;
        using var context = new WorkerEventLoop();
        SetSynchronizationContext(context);
        try
        {
            Task task = work();
            _ = task.ContinueWith(_ => context.queue.CompleteAdding(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            foreach (var item in context.queue.GetConsumingEnumerable()) item.Callback(item.State);
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(previous); }
    }

    public void Dispose() => queue.Dispose();
}
