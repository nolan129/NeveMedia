namespace NeveMedia.Infrastructure.Ai;

/// <summary>Wait cancellably for live/text/model verification; reserve before calling SubtitleService.</summary>
public sealed class BatchAiAdmission(AiActivityGate gate)
{
    public async Task<IDisposable?> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (gate.TryEnter(false) is { } reservation) return reservation;
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }
    }
}
