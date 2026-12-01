using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Windows.Sharing;
using ArtifactState = NeveMedia.Domain.ArtifactState;

namespace NeveMedia.Windows.Tests;

public sealed class SharingTests
{
    [Fact]
    public async Task CopyCommitsPublishingBeforeNativeAndPublishesOneFile()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        // A second independent SQLite connection can see the committed packet before native publication.
        f.Api.Publishing = packet =>
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(f.Root, "state.db") + ";Pooling=False");
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "SELECT data FROM clipboard_packets WHERE id=$id";
            command.Parameters.AddWithValue("$id", packet.Id);
            Assert.Contains("\"State\":0", (string)command.ExecuteScalar()!);
        };
        Assert.True(await f.Sharing.CopyAsync(a.Id));
        Assert.Equal([a.Path], f.Api.Contents.Paths);
        Assert.Equal(1u, f.Api.Contents.PreferredDropEffect);
        Assert.Equal(0u, f.Api.Contents.History); Assert.Equal(0u, f.Api.Contents.Cloud); Assert.True(f.Api.Contents.Exclude);
        Assert.Null(f.Api.Text);
        Assert.Equal(ClipboardPacketState.Published, Assert.Single(await f.Packets(a.Id)).State);
        Assert.Empty(await f.ActiveLeases(a.Id));
    }

    [Theory]
    [InlineData(ArtifactState.Writing)] [InlineData(ArtifactState.Finalizing)]
    [InlineData(ArtifactState.Recoverable)] [InlineData(ArtifactState.DeletePending)]
    public async Task CopyAndSaveRejectNonReady(ArtifactState state)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(state: state);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.CopyAsync(a.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.SaveAsAsync(a.Id));
        Assert.Equal(0, f.Api.Opens); Assert.Null(f.Dialog.Suggested);
    }
    [Fact]
    public async Task MissingSourceIsPersistedAndNeverPublished()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); File.Delete(a.Path);
        await Assert.ThrowsAsync<FileNotFoundException>(() => f.Sharing.CopyAsync(a.Id));
        Assert.Equal(ArtifactState.Missing, (await f.Sharing.GetArtifactAsync(a.Id)).State);
        Assert.Empty(await f.ActiveLeases(a.Id)); Assert.Equal(0, f.Api.Publishes);
    }
    [Fact]
    public async Task SizeMismatchDoesNotCopy()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await File.AppendAllTextAsync(a.Path, "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => f.Sharing.CopyAsync(a.Id));
        Assert.Empty(await f.Packets(a.Id)); Assert.Empty(await f.ActiveLeases(a.Id));
    }
    [Fact]
    public async Task PartialCannotBeSharedOrSaved()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(extension: ".mp4.partial");
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.CopyAsync(a.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.SaveAsAsync(a.Id));
    }
    [Fact]
    public async Task BusyRetriesAtMostFiveAndPreservesSource()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Api.Busy = true;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<IOException>(() => f.Sharing.CopyAsync(a.Id));
        Assert.Equal(5, f.Api.Opens); Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2));
        Assert.True(File.Exists(a.Path)); Assert.Empty(await f.ActiveLeases(a.Id));
        Assert.Equal(ClipboardPacketState.Failed, Assert.Single(await f.Packets(a.Id)).State);
    }
    [Fact]
    public async Task ContentionCanRecoverWithoutRepublishingTwice()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Api.BusyCount = 2;
        await f.Sharing.CopyAsync(a.Id);
        Assert.Equal(3, f.Api.Opens); Assert.Equal(1, f.Api.Publishes);
    }
    [Fact]
    public async Task UncertainCopyRecoversPublishedPacketAndIsIdempotent()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromMinutes(1));
        f.Api.ThrowOnPublish = true;
        await Assert.ThrowsAsync<IOException>(() => f.Sharing.CopyAsync(a.Id));
        Assert.Equal(ClipboardPacketState.Publishing, Assert.Single(await f.Packets(a.Id)).State);
        Assert.True((await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc >= f.Clock.UtcNow.AddHours(24));
        Assert.Equal(1, await f.Sharing.ReconcilePublishingAsync());
        Assert.Equal(ClipboardPacketState.Published, Assert.Single(await f.Packets(a.Id)).State);
        Assert.Equal(0, await f.Sharing.ReconcilePublishingAsync());
    }
    [Fact]
    public async Task ReplacedUncertainPacketKeepsOriginalGrantedDeadline()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Api.ThrowOnPublish = true;
        await Assert.ThrowsAsync<IOException>(() => f.Sharing.CopyAsync(a.Id));
        var deadline = (await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc;
        f.Api.Contents = new([], null); f.Clock.UtcNow = f.Clock.UtcNow.AddHours(2);
        await f.Sharing.ReconcilePublishingAsync();
        Assert.Equal(deadline, (await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc);
        Assert.Equal(ClipboardPacketState.Failed, Assert.Single(await f.Packets(a.Id)).State);
    }
    [Fact]
    public async Task RecoveryBusyLeavesPacketUncertain()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Api.ThrowOnPublish = true;
        await Assert.ThrowsAsync<IOException>(() => f.Sharing.CopyAsync(a.Id)); f.Api.Busy = true;
        Assert.Equal(0, await f.Sharing.ReconcilePublishingAsync());
        Assert.Equal(ClipboardPacketState.Publishing, Assert.Single(await f.Packets(a.Id)).State);
    }
    [Fact]
    public async Task SaveCreatesIndependentVerifiedUserSavedArtifact()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        var saved = (await f.Sharing.SaveAsAsync(a.Id))!;
        Assert.NotEqual(a.Id, saved.Id); Assert.Equal(a.Id, saved.ParentId);
        Assert.Equal(ArtifactOwnership.UserSaved, saved.Ownership); saved.EnsureReady();
        Assert.Equal(await File.ReadAllTextAsync(a.Path), await File.ReadAllTextAsync(saved.Path));
        Assert.True(File.Exists(a.Path)); Assert.Empty(Directory.GetFiles(f.Root, "*.partial"));
        Assert.StartsWith("Recording_2026-11-26_", f.Dialog.Suggested);
        Assert.Empty(await f.ActiveLeases(a.Id));
    }
    [Fact]
    public async Task GifExportCanBeCopiedAndSavedOnlyAsGif()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(extension: ".gif");
        await f.Sharing.CopyAsync(a.Id);
        Assert.Equal(1, f.Api.Publishes);
        // The suggested name follows the source format; an MP4 destination is rejected for a GIF source.
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.SaveAsAsync(a.Id));
        Assert.EndsWith(".gif", f.Dialog.Suggested);
        f.Dialog.Selection = new(Path.ChangeExtension(f.SavePath, ".gif"));
        var saved = (await f.Sharing.SaveAsAsync(a.Id))!;
        Assert.Equal(".gif", Path.GetExtension(saved.Path)); Assert.Equal(a.Id, saved.ParentId);
        Assert.Empty(await f.ActiveLeases(a.Id));
    }
    [Fact]
    public async Task CancelSavePreservesSourceAndPreviousClipboard()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Dialog.Selection = null;
        f.Api.Contents = new(["C:\\foreign.mp4"], null);
        Assert.Null(await f.Sharing.SaveAsAsync(a.Id));
        Assert.True(File.Exists(a.Path)); Assert.Equal(["C:\\foreign.mp4"], f.Api.Contents.Paths);
        Assert.Empty(await f.ActiveLeases(a.Id)); Assert.Equal(0, f.Api.Opens);
    }
    [Fact]
    public async Task SaveRejectsCacheDestination()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        f.Dialog.Selection = new(Path.Combine(f.Cache, "saved.mp4"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.SaveAsAsync(a.Id));
        Assert.True(File.Exists(a.Path)); Assert.False(File.Exists(f.Dialog.Selection.Path));
    }
    [Fact]
    public async Task SaveRejectsSourceEvenOutsideCache()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.ImportedReference);
        f.Dialog.Selection = new(a.Path, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.SaveAsAsync(a.Id));
        Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task SaveRejectsSharedDestinationEvenWithOverwriteConsent()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var b = await f.AddAsync(ArtifactOwnership.UserSaved);
        await f.Sharing.CopyAsync(b.Id); f.Dialog.Selection = new(b.Path, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Sharing.SaveAsAsync(a.Id));
        Assert.Equal(b.Bytes, new FileInfo(b.Path).Length);
    }
    [Fact]
    public async Task ExistingDestinationRequiresExplicitConsent()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await File.WriteAllTextAsync(f.SavePath, "existing");
        await Assert.ThrowsAsync<IOException>(() => f.Sharing.SaveAsAsync(a.Id));
        Assert.Equal("existing", await File.ReadAllTextAsync(f.SavePath)); Assert.True(File.Exists(a.Path));
        Assert.Empty(Directory.GetFiles(f.Root, "*.partial"));
    }
    [Fact]
    public async Task ConsentedOverwriteOnlyReplacesUnregisteredDestination()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await File.WriteAllTextAsync(f.SavePath, "old");
        f.Dialog.Selection = new(f.SavePath, true);
        var saved = await f.Sharing.SaveAsAsync(a.Id);
        Assert.Equal(a.Bytes, new FileInfo(saved!.Path).Length); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task CopyAndSaveControllerPublishesSavedArtifactNotTemporarySource()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        var controller = new RealSharingController(f.Sharing, f.Cleanup, new TestLocation());
        var receipt = await controller.SaveAs(SharingFixture.Desktop(a));
        Assert.NotNull(receipt.SavedArtifact);
        await controller.CopyForSend(receipt.SavedArtifact);
        Assert.Equal([f.SavePath], f.Api.Contents.Paths);
        f.Clock.UtcNow = f.Clock.UtcNow.AddDays(8); await f.Cleanup.RunAsync();
        Assert.True(File.Exists(f.SavePath)); Assert.False(File.Exists(a.Path));
    }
    [Theory]
    [InlineData(24)] [InlineData(168)]
    public async Task ExtendAddsToExistingDeadlineAndNeverShortens(int hours)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromDays(10));
        var extended = await f.Sharing.ExtendAsync(a.Id, TimeSpan.FromHours(hours));
        Assert.Equal(a.RetainUntilUtc!.Value.AddHours(hours), extended.RetainUntilUtc);
    }
    [Fact]
    public async Task InvalidRetentionRejected()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Sharing.ExtendAsync(a.Id, TimeSpan.FromHours(1)));
    }
    [Fact]
    public async Task RecopyDoesNotShortenLongRetention()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromDays(10));
        await f.Sharing.CopyAsync(a.Id);
        Assert.Equal(a.RetainUntilUtc, (await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc);
    }
    [Fact]
    public async Task DragKeepsLeaseUntilDisposedAndThenStillKeepsPromisedRetention()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromMinutes(-1));
        var controller = new RealSharingController(f.Sharing, f.Cleanup, new TestLocation());
        var payload = controller.DragPayload(SharingFixture.Desktop(a));
        Assert.Equal([a.Path], payload.Paths); Assert.Equal(LeaseKind.Drag, Assert.Single(await f.ActiveLeases(a.Id)).Kind);
        Assert.Equal(CleanupOutcome.Leased, await f.Cleanup.DeleteAsync(a.Id, true));
        payload.Lifetime!.Dispose(); payload.Lifetime.Dispose();
        Assert.Empty(await f.ActiveLeases(a.Id));
        Assert.Equal(CleanupOutcome.NotEligible, await f.Cleanup.DeleteAsync(a.Id));
    }
    [Fact]
    public async Task CopyPathIsTextOnlyAndGrantsRetention()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromMinutes(1));
        await f.Sharing.CopyPathAsync(a.Id);
        Assert.Equal(a.Path, f.Api.Text); Assert.Empty(f.Api.Contents.Paths);
        Assert.True((await f.Sharing.GetArtifactAsync(a.Id)).RetainUntilUtc >= f.Clock.UtcNow.AddHours(24));
    }
    [Fact]
    public async Task OpenLocationUsesValidatedSourceAndReleasesLease()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var location = new TestLocation();
        var controller = new RealSharingController(f.Sharing, f.Cleanup, location);
        await controller.OpenLocation(SharingFixture.Desktop(a));
        Assert.Equal(a.Path, location.Path); Assert.Empty(await f.ActiveLeases(a.Id));
    }
    [Theory]
    [InlineData(AfterRecordingAction.ShowResult, false, false)]
    [InlineData(AfterRecordingAction.AutoCopy, true, false)]
    [InlineData(AfterRecordingAction.AutoSave, false, true)]
    [InlineData(AfterRecordingAction.AutoCopyAndSave, true, true)]
    public async Task AfterRecordingActionsHaveExpectedEffects(AfterRecordingAction action, bool copy, bool save)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        if (save) await f.Sharing.ConfigureAutoSaveDirectoryAsync(f.Root);
        var result = await f.Sharing.AfterRecordingAsync(a.Id, action);
        Assert.Equal(copy, result.Copied); Assert.Equal(save, result.SavedArtifact is not null);
        Assert.Equal(copy ? 1 : 0, f.Api.Publishes);
        if (copy) Assert.Equal([save ? result.SavedArtifact!.Path : a.Path], f.Api.Contents.Paths);
        Assert.Null(f.Dialog.Suggested); // AutoSave uses its configured folder, never the Save As dialog.
    }
    [Fact]
    public async Task AutoCopyAndSaveWithoutConfiguredFolderDoesNotTouchClipboard()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); f.Dialog.Selection = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Sharing.AfterRecordingAsync(a.Id, AfterRecordingAction.AutoCopyAndSave));
        Assert.Null(f.Dialog.Suggested); Assert.Equal(0, f.Api.Publishes); Assert.True(File.Exists(a.Path));
    }
    private sealed class TestLocation : IFileLocationOpener
    {
        public string? Path { get; private set; }
        public void Open(string path) => Path = path;
    }
}
