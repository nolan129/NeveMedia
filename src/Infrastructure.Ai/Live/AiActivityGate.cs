using System.Runtime.CompilerServices;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>Admission precedes runtime/model probes. File reservations include queued file jobs.</summary>
public sealed class AiActivityGate
{
    private static readonly ConditionalWeakTable<IAiWorkerClient, AiActivityGate> Gates = new();
    private readonly object sync = new();
    private int files;
    private bool live;
    private bool verification;
    public bool IsBusy { get { lock (sync) return live || files != 0 || verification; } }
    public static AiActivityGate For(IAiWorkerClient client) => Gates.GetValue(client, _ => new());
    public IDisposable? TryEnter(bool isLive)
    {
        lock (sync)
        {
            if (verification || live || isLive && files != 0) return null;
            if (isLive) live = true; else files++;
            return new Reservation(this, isLive);
        }
    }
    public IDisposable? TryEnterVerification()
    {
        lock (sync)
        {
            if (live || files != 0 || verification) return null;
            verification = true;
            return new Verification(this);
        }
    }
    private sealed class Verification(AiActivityGate owner) : IDisposable
    {
        public void Dispose() { lock (owner.sync) owner.verification = false; }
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
