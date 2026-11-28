using System.Runtime.CompilerServices;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>Admission precedes runtime/model probes. File reservations include queued file jobs.</summary>
public sealed class AiActivityGate
{
    private static readonly ConditionalWeakTable<IAiWorkerClient, AiActivityGate> Gates = new();
    private readonly object sync = new();
    private int files;
    private bool live;
    public bool IsBusy { get { lock (sync) return live || files != 0; } }
    public static AiActivityGate For(IAiWorkerClient client) => Gates.GetValue(client, _ => new());
    public IDisposable? TryEnter(bool isLive)
    {
        lock (sync)
        {
            if (live || isLive && files != 0) return null;
            if (isLive) live = true; else files++;
            return new Reservation(this, isLive);
        }
    }
    private sealed class Reservation(AiActivityGate owner, bool isLive) : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            lock (owner.sync) { if (isLive) owner.live = false; else owner.files--; }
        }
    }
}
