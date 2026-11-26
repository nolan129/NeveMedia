using System.Diagnostics;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;

namespace NeveMedia.Desktop.Services.Sharing;

public interface IFileLocationOpener { void Open(string path); }
public sealed class ExplorerFileLocationOpener : IFileLocationOpener
{
    public void Open(string path)
    {
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add("/select,");
        start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Không mở được Explorer.");
    }
}

/// <summary>The UI confirms deletion before calling DeleteTemporary. No destructive filesystem work lives here.</summary>
public sealed class RealSharingController(SharingService sharing, ICleanupService cleanup, IFileLocationOpener locations)
    : ISharingController
{
    public RetentionInfo GetRetention(RecordingArtifact artifact) => Retention(Read(artifact));
    public async Task<ShareReceipt> CopyForSend(RecordingArtifact artifact)
    {
        await ValidateIdentityAsync(artifact);
        var completed = await Task.Run(() => sharing.CopyAsync(artifact.Id));
        return new(completed, false, artifact.Path);
    }
    public async Task<ShareReceipt> SaveAs(RecordingArtifact artifact)
    {
        await ValidateIdentityAsync(artifact);
        var saved = await Task.Run(() => sharing.SaveAsAsync(artifact.Id));
        return new(saved is not null, false, saved?.Path, saved is null ? null : ToDesktop(saved));
    }
    public ShareDragPayload DragPayload(RecordingArtifact artifact)
    {
        Read(artifact);
        // Contract is synchronous. Run store awaits off the dispatcher to avoid a captured-context deadlock.
        var lease = Task.Run(() => sharing.PrepareDragAsync(artifact.Id)).GetAwaiter().GetResult();
        return new([lease.Artifact.Path], false, lease);
    }
    public async Task DeleteTemporary(RecordingArtifact artifact)
    {
        await ValidateIdentityAsync(artifact);
        var outcome = await Task.Run(() => cleanup.DeleteAsync(artifact.Id, ignoreRetention: true));
        if (outcome != CleanupOutcome.Deleted)
            throw new InvalidOperationException($"Chưa xóa bản tạm: {outcome}. Tác vụ/clipboard có thể còn sử dụng file.");
    }
    public Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact) => ExtendRetention(artifact, TimeSpan.FromHours(24));
    public async Task<RetentionInfo> ExtendRetention(RecordingArtifact artifact, TimeSpan extension)
    {
        await ValidateIdentityAsync(artifact);
        return Retention(await Task.Run(() => sharing.ExtendAsync(artifact.Id, extension)));
    }
    public async Task<ShareReceipt> CopyPath(RecordingArtifact artifact)
    {
        await ValidateIdentityAsync(artifact);
        await Task.Run(() => sharing.CopyPathAsync(artifact.Id));
        return new(true, false, artifact.Path);
    }
    public async Task<ShareReceipt> OpenLocation(RecordingArtifact artifact)
    {
        await ValidateIdentityAsync(artifact);
        await using var lease = await Task.Run(() => sharing.AcquireAsync(artifact.Id, LeaseKind.Save));
        await Task.Run(() => locations.Open(lease.Artifact.Path));
        return new(true, false, lease.Artifact.Path);
    }
    public async Task<AfterRecordingResult> AfterRecording(RecordingArtifact artifact, AfterRecordingAction action)
    {
        await ValidateIdentityAsync(artifact);
        return await Task.Run(() => sharing.AfterRecordingAsync(artifact.Id, action));
    }
    private MediaArtifact Read(RecordingArtifact artifact) => Task.Run(() => ValidateIdentityAsync(artifact)).GetAwaiter().GetResult();
    private async Task<MediaArtifact> ValidateIdentityAsync(RecordingArtifact artifact)
    {
        if (artifact.IsSimulated) throw new InvalidOperationException("Real sharing refuses simulated artifacts.");
        var stored = await Task.Run(() => sharing.GetArtifactAsync(artifact.Id)).ConfigureAwait(false);
        if (!string.Equals(stored.Path, artifact.Path, StringComparison.OrdinalIgnoreCase) ||
            stored.Bytes != artifact.Bytes || stored.DurationUs != artifact.DurationMicroseconds)
            throw new InvalidOperationException("Artifact snapshot is stale or does not match its registered identity.");
        return stored;
    }
    private static RetentionInfo Retention(MediaArtifact artifact) => new(artifact.RetainUntilUtc ?? DateTimeOffset.MaxValue,
        artifact.Ownership == ArtifactOwnership.ManagedTemporary, artifact.State is ArtifactState.Deleted or ArtifactState.Missing);
    private static RecordingArtifact ToDesktop(MediaArtifact artifact)
    {
        var video = artifact.Streams.FirstOrDefault(s => s.Type == "video");
        return new(artifact.Id, artifact.Path, artifact.DurationUs, artifact.Bytes, video?.Width ?? 0, video?.Height ?? 0, false);
    }
}
