namespace NeveMedia.Domain;

public enum RecordingState { Idle, Preparing, Recording, Paused, Stopping, Finalizing, Completed, Cancelled, Failed }
public enum ArtifactState { Writing, Finalizing, Ready, Recoverable, Expiring, DeletePending, Deleted, Missing }
public enum ArtifactOwnership { ManagedTemporary, UserSaved, ImportedReference }
public enum ArtifactKind { Video, Audio, Thumbnail, Transcript, Waveform, Subtitle }
public enum IntegrityStatus { Unknown, Verified, Invalid }
public enum ClipboardPacketState { Publishing, Published, Superseded, Revoked, Failed }
public enum JobState { Queued, Running, Cancelling, Succeeded, Cancelled, Failed }
public enum AiWorkerState { Stopped, Starting, LoadingModels, Ready, Busy, Unloading, Failed }
public enum LeaseKind { Capture, Finalize, Playback, Save, Export, Remux, Transcode, Ai, Drag, Clipboard }
public enum CueStatus { Draft, Final, Failed }
public enum ModelInstallationState { Downloading, Verifying, Installed, Failed, Removed }

public sealed class InvalidStateTransitionException(string entity, object from, object to)
    : InvalidOperationException($"Invalid {entity} transition: {from} -> {to}.");

public static class StateTransitions
{
    public static bool CanTransition(ArtifactState from, ArtifactState to) => (from, to) switch
    {
        (ArtifactState.Writing, ArtifactState.Finalizing or ArtifactState.Recoverable or ArtifactState.Missing) => true,
        (ArtifactState.Finalizing, ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Missing) => true,
        (ArtifactState.Ready, ArtifactState.Expiring or ArtifactState.Missing) => true,
        (ArtifactState.Recoverable, ArtifactState.Finalizing or ArtifactState.Expiring or ArtifactState.Missing) => true,
        (ArtifactState.Expiring, ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.DeletePending or ArtifactState.Deleted or ArtifactState.Missing) => true,
        (ArtifactState.DeletePending, ArtifactState.Deleted) => true,
        (ArtifactState.Missing, ArtifactState.Recoverable) => true,
        _ => false
    };

    public static bool CanTransition(RecordingState from, RecordingState to) => (from, to) switch
    {
        (RecordingState.Idle, RecordingState.Preparing or RecordingState.Cancelled) => true,
        (RecordingState.Preparing, RecordingState.Recording or RecordingState.Cancelled or RecordingState.Failed) => true,
        (RecordingState.Recording, RecordingState.Paused or RecordingState.Stopping or RecordingState.Cancelled or RecordingState.Failed) => true,
        (RecordingState.Paused, RecordingState.Recording or RecordingState.Stopping or RecordingState.Cancelled or RecordingState.Failed) => true,
        (RecordingState.Stopping, RecordingState.Finalizing or RecordingState.Failed) => true,
        (RecordingState.Finalizing, RecordingState.Completed or RecordingState.Failed) => true,
        _ => false
    };

    public static bool CanTransition(JobState from, JobState to) => (from, to) switch
    {
        (JobState.Queued, JobState.Running or JobState.Cancelled or JobState.Failed) => true,
        (JobState.Running, JobState.Cancelling or JobState.Succeeded or JobState.Failed) => true,
        (JobState.Cancelling, JobState.Cancelled or JobState.Failed) => true,
        _ => false
    };

    public static bool CanTransition(ClipboardPacketState from, ClipboardPacketState to) => (from, to) switch
    {
        (ClipboardPacketState.Publishing, ClipboardPacketState.Published or ClipboardPacketState.Failed) => true,
        (ClipboardPacketState.Published, ClipboardPacketState.Superseded or ClipboardPacketState.Revoked) => true,
        _ => false
    };
}
