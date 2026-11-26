using NeveMedia.Domain;

namespace NeveMedia.Application.Sharing;

public enum ClipboardPublishStatus { Published, Busy, Uncertain }
public sealed record ClipboardPublishResult(ClipboardPublishStatus Status, int Attempts);
public sealed record ClipboardObservation(bool Busy, IReadOnlyList<string> Paths, string? Marker);
public interface IFileClipboard
{
    Task<ClipboardPublishResult> PublishAsync(ClipboardPacket packet, CancellationToken cancellationToken = default);
    Task CopyTextAsync(string text, CancellationToken cancellationToken = default);
    Task<ClipboardObservation> InspectAsync(CancellationToken cancellationToken = default);
}

public sealed record SaveSelection(string Path, bool OverwriteConfirmed = false);
public interface ISaveFileDialog
{
    Task<SaveSelection?> ChooseAsync(string suggestedFileName, CancellationToken cancellationToken = default);
}
public interface IStagedSave : IDisposable
{
    void Commit(bool overwriteConfirmed);
}
public interface ISaveFileOperations
{
    Task<IStagedSave> StageAsync(MediaArtifact source, string destination, CancellationToken cancellationToken = default);
}
public enum AfterRecordingAction { ShowResult, AutoCopy, AutoSave, AutoCopyAndSave }
public sealed record AfterRecordingResult(bool Copied, MediaArtifact? SavedArtifact);
public sealed record CleanupCandidate(string ArtifactId, string Path, DateTimeOffset? KeepUntil,
    bool RequiresSelection, string? DeferredReason);

/// <summary>Dispose only ends this application's read lease; it does not acknowledge delivery.</summary>
public sealed class SharingLease(MediaArtifact artifact, Func<Task> release) : IDisposable, IAsyncDisposable
{
    private int released;
    public MediaArtifact Artifact { get; } = artifact;
    public void Dispose() => Task.Run(() => DisposeAsync().AsTask()).GetAwaiter().GetResult();
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref released, 1) == 0)
            await release().ConfigureAwait(false);
    }
}
