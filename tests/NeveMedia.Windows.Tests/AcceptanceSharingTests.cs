using NeveMedia.Application;
using NeveMedia.Application.Library;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

public sealed class AcceptanceSharingTests
{
    [Fact]
    public async Task ACC_11_PeriodicCleanupRevokesPublishedPacketOnlyAfterExpiry()
    {
        using var f = new SharingFixture();
        var artifact = await f.AddAsync();
        Assert.True(await f.Sharing.CopyAsync(artifact.Id));
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = new CleanupHostedService(f.Cleanup, f.Sharing,
            new(f.Store, f.Cleanup, f.Clock), new ResumeNotifications(), TimeSpan.FromMilliseconds(50));
        host.Changed += (_, status) =>
        {
            if (status.Report?.Deleted == 1) completion.TrySetResult();
        };
        await host.StartAsync();
        Assert.True(File.Exists(artifact.Path));
        Assert.Equal(0, f.Api.Clears);

        f.Clock.UtcNow = (await f.Sharing.GetArtifactAsync(artifact.Id)).RetainUntilUtc!.Value;
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(File.Exists(artifact.Path));
        Assert.Equal(1, f.Api.Clears);
        Assert.Empty(f.Api.Contents.Paths);
        Assert.Equal(ClipboardPacketState.Revoked, Assert.Single(await f.Packets(artifact.Id)).State);
        Assert.Null(host.Status.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACC_12_StoppedHostKeepsFileUntilRestartAndHonorsPersistedDeadline(bool expired)
    {
        using var f = new SharingFixture();
        var artifact = await f.AddAsync();
        Assert.True(await f.Sharing.CopyAsync(artifact.Id));
        var deadline = (await f.Sharing.GetArtifactAsync(artifact.Id)).RetainUntilUtc;
        var contents = f.Api.Contents;
        await using (var host = new CleanupHostedService(f.Cleanup, f.Sharing,
            new(f.Store, f.Cleanup, f.Clock), new ResumeNotifications(), TimeSpan.FromHours(1)))
        {
            await host.StartAsync();
        }
        f.Store.Dispose();
        f.Clock.UtcNow = deadline!.Value + (expired ? TimeSpan.Zero : TimeSpan.FromTicks(-1));
        Assert.True(File.Exists(artifact.Path));
        Assert.Equal(contents, f.Api.Contents);
        Assert.Equal(0, f.Api.Clears);

        // Reopen durable metadata and construct fresh services, without using native clipboard/GUI.
        using var store = new SqliteArtifactStore(Path.Combine(f.Root, "state.db"));
        var files = new ArtifactFileSystem(f.Roots);
        var cleanup = new CleanupService(store, f.Clock, f.Roots, new ClipboardState(f.Api), files);
        var sharing = new SharingService(store, new ArtifactLeaseManager(store, f.Clock), f.Clock,
            files, f.Roots, new ClipboardShareService(f.Api), f.Dialog, new StreamingSaveFileOperations(f.Roots), f.Owner);
        Assert.Equal(deadline, (await sharing.GetArtifactAsync(artifact.Id)).RetainUntilUtc);
        await using var restarted = new CleanupHostedService(cleanup, sharing,
            new(store, cleanup, f.Clock), new ResumeNotifications(), TimeSpan.FromHours(1));
        await restarted.StartAsync();

        Assert.Null(restarted.Status.Error);
        Assert.Equal(expired ? 1 : 0, restarted.Status.Report!.Deleted);
        Assert.Equal(!expired, File.Exists(artifact.Path));
        Assert.Equal(expired ? 1 : 0, f.Api.Clears);
        Assert.Equal(expired ? ClipboardPacketState.Revoked : ClipboardPacketState.Published,
            Assert.Single(await store.ExecuteAsync(s => Task.FromResult(s.GetClipboardPackets(artifact.Id)))).State);
        if (!expired) Assert.Equal(contents, f.Api.Contents);
    }

    [Fact]
    public async Task ACC_15_ExternalDeleteRejectsCopyAndShowsMissingWithoutReplacingClipboard()
    {
        using var f = new SharingFixture();
        var missing = await f.AddAsync();
        var other = await f.AddAsync();
        Assert.True(await f.Sharing.CopyAsync(other.Id));
        var contents = f.Api.Contents;
        var publishes = f.Api.Publishes;
        File.Delete(missing.Path);

        await Assert.ThrowsAsync<FileNotFoundException>(() => f.Sharing.CopyAsync(missing.Id));

        var library = new LibraryService(f.Store, f.Clock, new LibraryFiles());
        var row = Assert.Single((await library.QueryAsync()).Rows, r => r.Artifact.Id == missing.Id);
        Assert.Equal(ArtifactState.Missing, row.Artifact.State);
        Assert.Equal("Thiếu file", row.Status);
        Assert.False(row.Available);
        Assert.Equal(contents, f.Api.Contents);
        Assert.Equal(publishes, f.Api.Publishes);
        Assert.Empty(await f.Packets(missing.Id));
        Assert.Empty(await f.ActiveLeases(missing.Id));
    }

    private sealed class LibraryFiles : ILibraryFiles
    {
        public bool Exists(string path) => File.Exists(path);
        public long Length(string path) => new FileInfo(path).Length;
    }

    private sealed class ResumeNotifications : IResumeNotifications
    {
        public event EventHandler? Resumed { add { } remove { } }
    }
}
