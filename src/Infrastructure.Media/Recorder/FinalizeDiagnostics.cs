using System.Diagnostics;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Infrastructure.Media.Recorder;

/// <summary>QPC-based phase timings; all reported times are integer microseconds.</summary>
public sealed class FinalizeDiagnostics(Action<FinalizeTiming>? report = null)
{
    private readonly long origin = Stopwatch.GetTimestamp();
    private readonly object gate = new();
    private string? stage;
    private long started;
    public FinalizeTiming? Current
    {
        get { lock (gate) return stage is null ? null : new(stage, Us(started), Us(origin), false); }
    }
    private static long Us(long since) => (long)((decimal)(Stopwatch.GetTimestamp() - since) * 1_000_000 / Stopwatch.Frequency);

    public T Measure<T>(string name, Func<T> work)
    {
        long start = Begin(name);
        bool success = false;
        try { T result = work(); success = true; return result; }
        finally { End(name, start, success); }
    }
    public async Task MeasureAsync(string name, Func<Task> work)
    {
        long start = Begin(name);
        bool success = false;
        try { await work(); success = true; }
        finally { End(name, start, success); }
    }
    public async Task<T> MeasureAsync<T>(string name, Func<Task<T>> work)
    {
        long start = Begin(name);
        bool success = false;
        try { T result = await work(); success = true; return result; }
        finally { End(name, start, success); }
    }
    public void Record(string name, long startTimestamp, bool success = true) =>
        report?.Invoke(new(name, Us(startTimestamp), Us(origin), true, success));
    public void Complete() => report?.Invoke(new("totalFinalize", Us(origin), Us(origin), true));
    private long Begin(string name)
    {
        lock (gate) { stage = name; started = Stopwatch.GetTimestamp(); return started; }
    }
    private void End(string name, long start, bool success)
    {
        Record(name, start, success);
        lock (gate) { if (stage == name) stage = null; }
    }
}
