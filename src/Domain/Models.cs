using System.Text.Json.Serialization;

namespace NeveMedia.Domain;

public static class EntityId
{
    public static string New() => Guid.NewGuid().ToString("D");
    public static void Validate(string id)
    {
        if (string.IsNullOrEmpty(id) || (!Guid.TryParse(id, out _) && !(id.Length == 26 && id[0] <= '7' && id.All(c => "0123456789ABCDEFGHJKMNPQRSTVWXYZ".Contains(c)))))
            throw new ArgumentException("An ID must be a Guid or canonical ULID.", nameof(id));
    }
}

public sealed record PauseSpan(long StartUs, long EndUs);
public sealed record MediaStreamInfo(string Type, string Codec, int? Width = null, int? Height = null, int? SampleRate = null);
public sealed record ProcessIdentity(int Pid, DateTimeOffset StartedUtc);

public sealed record MediaArtifact
{
    public string Id { get; init; }
    public int Revision { get; init; }
    public string? ParentId { get; init; }
    public string? SessionId { get; init; }
    public ArtifactKind Kind { get; init; }
    public ArtifactOwnership Ownership { get; init; }
    public ArtifactState State { get; private init; }
    public string Path { get; init; }
    public long Bytes { get; init; }
    public long DurationUs { get; init; }
    public IReadOnlyList<MediaStreamInfo> Streams { get; init; } = [];
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset? RetainUntilUtc { get; init; }
    public IntegrityStatus IntegrityStatus { get; init; }
    public string? CleanupDeferredReason { get; init; }
    public ArtifactState? ExpiryOriginState { get; init; }
    public bool HasBeenShared { get; init; }

    [JsonConstructor]
    public MediaArtifact(string id, int revision, string path, ArtifactOwnership ownership, DateTimeOffset createdUtc,
        ArtifactState state = ArtifactState.Writing)
    {
        EntityId.Validate(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(revision, 1);
        if (!Enum.IsDefined(state) || !Enum.IsDefined(ownership)) throw new ArgumentOutOfRangeException(nameof(state));
        Id = id; Revision = revision; Path = path; Ownership = ownership; CreatedUtc = createdUtc; State = state;
    }

    public MediaArtifact TransitionTo(ArtifactState next)
    {
        if (!StateTransitions.CanTransition(State, next)) throw new InvalidStateTransitionException(nameof(MediaArtifact), State, next);
        if (next == ArtifactState.Ready && IntegrityStatus != IntegrityStatus.Verified)
            throw new InvalidOperationException("Ready requires verified, closed and published output.");
        return this with { State = next };
    }

    public void EnsureReady()
    {
        if (State != ArtifactState.Ready || IntegrityStatus != IntegrityStatus.Verified)
            throw new InvalidOperationException("Only a verified Ready artifact can be shared, saved or played.");
    }
}

public sealed record RecordingSession(string Id, RecordingState State, IReadOnlyList<string> Sources, string Preset,
    DateTimeOffset? StartedUtc, long MonotonicOrigin, IReadOnlyList<PauseSpan> PauseSpans, string? OutputArtifactId)
{
    public RecordingSession TransitionTo(RecordingState next)
    {
        if (!StateTransitions.CanTransition(State, next)) throw new InvalidStateTransitionException(nameof(RecordingSession), State, next);
        return this with { State = next };
    }
}

public sealed record OperationLease(string Id, string ArtifactId, int Revision, LeaseKind Kind,
    ProcessIdentity OwnerProcessIdentity, string? JobId, DateTimeOffset AcquiredUtc, DateTimeOffset HeartbeatUtc);

public sealed record ClipboardPacket(string Id, string ArtifactId, int Revision, IReadOnlyList<string> FilePaths,
    string Marker, ClipboardPacketState State, DateTimeOffset PublishingUtc, DateTimeOffset? PublishedUtc,
    DateTimeOffset RetainUntilUtc)
{
    public ClipboardPacket TransitionTo(ClipboardPacketState next)
    {
        if (!StateTransitions.CanTransition(State, next)) throw new InvalidStateTransitionException(nameof(ClipboardPacket), State, next);
        return this with { State = next };
    }
}

public sealed record Job(string Id, string Type, JobState State, IReadOnlyList<string> InputIds, string? OutputId,
    int Priority, decimal Progress, bool CancelRequested, string? ErrorCode, ProcessIdentity? OwnerProcessIdentity = null,
    IReadOnlyList<string>? OwnedPaths = null)
{
    public bool IsActive => State is JobState.Queued or JobState.Running or JobState.Cancelling;
    public Job TransitionTo(JobState next)
    {
        if (!StateTransitions.CanTransition(State, next)) throw new InvalidStateTransitionException(nameof(Job), State, next);
        return this with { State = next };
    }
}

public sealed record SubtitleCue(string Id, string? ArtifactId, string? SessionId, string GenerationId,
    long SourceStartUs, long SourceEndUs, string SourceText, string? TranslatedText, string Language,
    int Revision, CueStatus Status, bool EditedByUser);
public sealed record LiveCueDisplay(string CueId, long DisplayReceivedAtMonoUs, long DisplayUntilMonoUs, string ReplacementPolicy);
public sealed record ModelInstallation(string Id, string ModelRevision, string RuntimeVersion, IReadOnlyList<string> Paths,
    IReadOnlyList<string> Hashes, string LicenseId, ModelInstallationState State, long InstalledBytes);
public sealed record CapabilitySnapshot(string OsBuild, IReadOnlyList<string> Adapters, IReadOnlyList<string> Encoders,
    IReadOnlyList<string> CaptureApis, IReadOnlyList<string> AudioModes, IReadOnlyList<string> ModelComputeTypes,
    IReadOnlyList<string> ProbeErrors);

public sealed record ArtifactFile(string ArtifactId, string Path, ArtifactOwnership Ownership);
public sealed record DeletionIntent(string Id, string ArtifactId, int Revision, IReadOnlyList<ArtifactFile> Files,
    DateTimeOffset CreatedUtc, DateTimeOffset? CompletedUtc = null);
public sealed record OrphanFile(string Path, DateTimeOffset DiscoveredUtc, string Reason);
public sealed record SessionManifest(int SchemaVersion, RecordingSession Session, IReadOnlyList<MediaArtifact> Artifacts,
    IReadOnlyList<ArtifactFile> Files, IReadOnlyList<Job> Jobs);
