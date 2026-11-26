using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

/// <summary>Testable command sequencing; confirmation and native operations remain behind their services.</summary>
public sealed class ResultActions(ISharingController sharing, IUserInteraction interaction)
{
    public async Task<ShareReceipt> CopyAndSave(RecordingArtifact artifact)
    {
        var saved = await sharing.SaveAs(artifact);
        if (!saved.Completed || saved.IsSimulated) return saved;
        if (saved.SavedArtifact is null) throw new InvalidOperationException("Save thành công nhưng thiếu identity của bản đã lưu.");
        return await sharing.CopyForSend(saved.SavedArtifact);
    }
    public Task<RetentionInfo> Extend(RecordingArtifact artifact, TimeSpan extension)
    {
        if (extension != TimeSpan.FromHours(24) && extension != TimeSpan.FromDays(7))
            throw new ArgumentOutOfRangeException(nameof(extension));
        return sharing.ExtendRetention(artifact, extension);
    }
    public async Task<bool> Delete(RecordingArtifact artifact, Action closePreview)
    {
        if (!interaction.Confirm("ConfirmDeleteTemporary")) return false;
        closePreview();
        await sharing.DeleteTemporary(artifact);
        return true;
    }
}

/// <summary>An obsolete asynchronous acquire can never resurrect a preview or leak its lease.</summary>
public sealed class ResultPreviewLease(Func<RecordingArtifact, Task<IDisposable>> acquire) : IDisposable
{
    private readonly object gate = new();
    private long generation;
    private IDisposable? lease;
    public bool IsHeld { get { lock (gate) return lease is not null; } }
    public async Task<bool> Open(RecordingArtifact artifact)
    {
        long request;
        lock (gate) request = ++generation;
        var candidate = await acquire(artifact).ConfigureAwait(false);
        IDisposable? previous = null;
        var accepted = false;
        lock (gate)
        {
            if (request == generation) { previous = lease; lease = candidate; accepted = true; }
        }
        if (!accepted) candidate.Dispose();
        previous?.Dispose();
        return accepted;
    }
    public void Dispose()
    {
        IDisposable? previous;
        lock (gate) { generation++; previous = lease; lease = null; }
        previous?.Dispose();
    }
}
