using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

public sealed class SharingFailureTests
{
    [Fact]
    public async Task DiskFullDuringStagingPreservesInputAndClipboardAndReleasesLease()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await f.Sharing.CopyAsync(a.Id);
        var marker = f.Api.Contents.Marker;
        var sharing = f.WithSaveOperations(new FaultingSave());
        await sharing.ConfigureAutoSaveDirectoryAsync(f.Root);
        await Assert.ThrowsAsync<IOException>(() => sharing.AfterRecordingAsync(a.Id, AfterRecordingAction.AutoCopyAndSave));
        Assert.True(File.Exists(a.Path)); Assert.False(File.Exists(f.SavePath));
        Assert.Equal(marker, f.Api.Contents.Marker); Assert.Equal(1, f.Api.Publishes);
        Assert.Empty(await f.ActiveLeases(a.Id));
    }
    [Fact]
    public async Task CancellingSaveInProgressKeepsSourceAndReleasesLease()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        var blocking = new BlockingSave(); var sharing = f.WithSaveOperations(blocking);
        using var cancel = new CancellationTokenSource();
        var save = sharing.SaveAsAsync(a.Id, cancel.Token);
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(CleanupOutcome.Leased, await f.Cleanup.DeleteAsync(a.Id, true));
        cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
        Assert.True(File.Exists(a.Path)); Assert.Empty(await f.ActiveLeases(a.Id)); Assert.Equal(0, f.Api.Opens);
    }
    [Fact]
    public async Task StreamingStageCancellationRemovesOnlyOwnedPartial()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new StreamingSaveFileOperations(f.Roots).StageAsync(a, f.SavePath, cancel.Token));
        Assert.True(File.Exists(a.Path)); Assert.False(File.Exists(f.SavePath));
        Assert.Empty(Directory.GetFiles(f.Root, "*.partial"));
    }
    [Fact]
    public async Task RecoveryDoesNotResolvePublishingWhileItsLeaseIsAlive()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Api.ThrowOnPublish = true;
        await Assert.ThrowsAsync<IOException>(() => f.Sharing.CopyAsync(a.Id));
        var lease = await f.Leases.AcquireAsync(a.Id, a.Revision, LeaseKind.Clipboard, f.Owner);
        Assert.Equal(0, await f.Sharing.ReconcilePublishingAsync());
        Assert.Equal(ClipboardPacketState.Publishing, Assert.Single(await f.Packets(a.Id)).State);
        await f.Leases.ReleaseAsync(lease.Id, f.Owner);
        Assert.Equal(1, await f.Sharing.ReconcilePublishingAsync());
    }
    [Fact]
    public async Task SharingBLeavesAPromisedDeadlineUnchanged()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var b = await f.AddAsync();
        await f.Sharing.CopyAsync(a.Id); var promised = (await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc;
        f.Clock.UtcNow = f.Clock.UtcNow.AddHours(12); await f.Sharing.CopyAsync(b.Id);
        Assert.Equal(promised, (await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc);
        Assert.Equal(CleanupOutcome.NotEligible, await f.Cleanup.DeleteAsync(a.Id));
    }
    [Fact]
    public async Task ControllerRejectsFakeAndStaleArtifactSnapshots()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        var controller = new RealSharingController(f.Sharing, f.Cleanup, new NullLocation());
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.CopyForSend(SharingFixture.Desktop(a) with { IsSimulated = true }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.CopyForSend(SharingFixture.Desktop(a) with { Path = f.SavePath }));
        Assert.Equal(0, f.Api.Opens);
    }
    [Fact]
    public async Task ManualDeletionReportsForeignReferenceInsteadOfSuccess()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Api.Contents = new([a.Path], null);
        var controller = new RealSharingController(f.Sharing, f.Cleanup, new NullLocation());
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.DeleteTemporary(SharingFixture.Desktop(a)));
        Assert.False(controller.GetRetention(SharingFixture.Desktop(a)).IsDeleted);
        Assert.True(File.Exists(a.Path)); Assert.Equal(0, f.Api.Clears);
    }
    [Fact]
    public async Task ExtendedExpiredArtifactStartsFromNow()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromDays(-3));
        var extended = await f.Sharing.ExtendAsync(a.Id, TimeSpan.FromDays(7));
        Assert.Equal(f.Clock.UtcNow.AddDays(7), extended.RetainUntilUtc);
    }
    [Fact]
    public async Task ExplicitSevenDayControllerExtensionUsesNewContract()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        NeveMedia.Desktop.Services.ISharingController controller = new RealSharingController(f.Sharing, f.Cleanup, new NullLocation());
        var deadline = await controller.ExtendRetention(SharingFixture.Desktop(a), TimeSpan.FromDays(7));
        Assert.Equal(a.RetainUntilUtc!.Value.AddDays(7), deadline.KeepUntil);
    }
    [Fact]
    public async Task SaveAllowsLongUnicodePathOutsideCache()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        var directory = Path.Combine(f.Root, new string('a', 70), new string('b', 70));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "Bản quay có dấu và khoảng trắng.mp4");
        Assert.True(path.Length > 260); f.Dialog.Selection = new(path);
        var saved = await f.Sharing.SaveAsAsync(a.Id);
        Assert.Equal(path, saved!.Path); Assert.Equal(a.Bytes, new FileInfo(path).Length);
        await f.Sharing.CopyAsync(saved.Id); Assert.Equal([path], f.Api.Contents.Paths);
    }
    [Fact]
    public async Task AutoSaveUsesConfiguredFolderAndAvoidsSameSecondNameCollision()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        await f.Sharing.ConfigureAutoSaveDirectoryAsync(f.Root);
        var first = (await f.Sharing.AfterRecordingAsync(a.Id, AfterRecordingAction.AutoSave)).SavedArtifact!;
        var second = (await f.Sharing.AfterRecordingAsync(a.Id, AfterRecordingAction.AutoCopyAndSave)).SavedArtifact!;
        Assert.NotEqual(first.Path, second.Path); Assert.EndsWith("_1.mp4", second.Path);
        Assert.True(File.Exists(first.Path)); Assert.True(File.Exists(second.Path)); Assert.Null(f.Dialog.Suggested);
        Assert.Equal([second.Path], f.Api.Contents.Paths);
    }
    [Fact]
    public async Task AutoSaveCannotBeConfiguredInsideManagedCache()
    {
        using var f = new SharingFixture();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.ConfigureAutoSaveDirectoryAsync(f.Cache));
        Assert.Null(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting(SharingService.AutoSaveDirectorySetting))));
    }
    private sealed class FaultingSave : ISaveFileOperations
    {
        public Task<IStagedSave> StageAsync(MediaArtifact source, string destination, CancellationToken cancellationToken = default) =>
            throw new IOException("Disk full", unchecked((int)0x80070070));
    }
    private sealed class BlockingSave : ISaveFileOperations
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<IStagedSave> StageAsync(MediaArtifact source, string destination, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Cancellation must end staging.");
        }
    }
    private sealed class NullLocation : IFileLocationOpener { public void Open(string path) { } }
}
