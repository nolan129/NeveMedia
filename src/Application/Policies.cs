using NeveMedia.Domain;

namespace NeveMedia.Application;

public sealed class RetentionPolicy(IClock clock)
{
    public static readonly TimeSpan ReadyRetention = TimeSpan.FromHours(24);
    public static readonly TimeSpan RecoveryRetention = TimeSpan.FromDays(7);
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);

    public MediaArtifact OnReady(MediaArtifact artifact)
    {
        artifact.EnsureReady();
        return GrantAtLeast(artifact, clock.UtcNow + ReadyRetention);
    }

    public MediaArtifact OnShared(MediaArtifact artifact)
    {
        artifact.EnsureReady();
        return GrantAtLeast(artifact, clock.UtcNow + ReadyRetention) with { HasBeenShared = true };
    }

    public MediaArtifact OnRecoverable(MediaArtifact artifact)
    {
        if (artifact.State != ArtifactState.Recoverable) throw new InvalidOperationException("Expected Recoverable artifact.");
        return GrantAtLeast(artifact, clock.UtcNow + RecoveryRetention);
    }

    public MediaArtifact Extend(MediaArtifact artifact, TimeSpan extension)
    {
        if (extension != ReadyRetention && extension != RecoveryRetention) throw new ArgumentOutOfRangeException(nameof(extension));
        if (artifact.State is not (ArtifactState.Ready or ArtifactState.Recoverable))
            throw new InvalidOperationException("Deletion has begun or the artifact is not available.");
        var start = artifact.RetainUntilUtc > clock.UtcNow ? artifact.RetainUntilUtc.Value : clock.UtcNow;
        return artifact with { RetainUntilUtc = start + extension, CleanupDeferredReason = null };
    }

    private static MediaArtifact GrantAtLeast(MediaArtifact artifact, DateTimeOffset until) =>
        artifact with { RetainUntilUtc = artifact.RetainUntilUtc > until ? artifact.RetainUntilUtc : until };
}

public sealed record VolumeReservation(string VolumeId, long FreeBytes, long AlreadyReservedBytes,
    long SourceAdditionalBytes, long OutputBytes);
public sealed record QuotaDecision(bool Accepted, bool Warn, string? Reason, long TotalCommittedBytes);

public sealed class QuotaPolicy
{
    public const long DefaultQuotaBytes = 2L * 1024 * 1024 * 1024;
    public const long DefaultReserveBytes = 1024L * 1024 * 1024;
    public long QuotaBytes { get; }
    public long MinimumFreeBytes { get; }
    public QuotaPolicy(long quotaBytes = DefaultQuotaBytes, long minimumFreeBytes = DefaultReserveBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quotaBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumFreeBytes);
        QuotaBytes = quotaBytes; MinimumFreeBytes = minimumFreeBytes;
    }

    /// <summary>Existing source bytes are included in usedBytes; only additional source/output consume new space.
    /// Pass separate volumes for source and output on different disks.</summary>
    public QuotaDecision Evaluate(long usedBytes, long reservedBytes, long newSourceBytes, long newOutputBytes,
        IReadOnlyList<VolumeReservation> volumes)
    {
        foreach (var value in new[] { usedBytes, reservedBytes, newSourceBytes, newOutputBytes })
            ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (volumes.Count == 0 || volumes.Select(v => v.VolumeId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != volumes.Count)
            throw new ArgumentException("Provide each target volume exactly once.", nameof(volumes));
        foreach (var v in volumes)
            foreach (var n in new[] { v.FreeBytes, v.AlreadyReservedBytes, v.SourceAdditionalBytes, v.OutputBytes })
                ArgumentOutOfRangeException.ThrowIfNegative(n);
        // Decimal arithmetic prevents overflow when validating untrusted long byte estimates.
        decimal total = (decimal)usedBytes + reservedBytes + newSourceBytes + newOutputBytes;
        var committed = (long)Math.Min(total, long.MaxValue);
        var warn = total * 5 > (decimal)QuotaBytes * 4;
        if (total > QuotaBytes) return new(false, warn, "CacheQuotaExceeded", committed);
        if (volumes.Sum(v => (decimal)v.SourceAdditionalBytes) != newSourceBytes ||
            volumes.Sum(v => (decimal)v.OutputBytes) != newOutputBytes)
            throw new ArgumentException("Volume reservations must account for all source and output bytes.", nameof(volumes));
        if (volumes.Any(v => (decimal)v.FreeBytes - v.AlreadyReservedBytes - v.SourceAdditionalBytes - v.OutputBytes < MinimumFreeBytes))
            return new(false, warn, "DiskReserveInsufficient", committed);
        return new(true, warn, null, committed);
    }
}
