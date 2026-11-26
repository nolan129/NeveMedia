using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

public sealed class CleanupSharingTests
{
    [Fact]
    public async Task RevokeChecksAndClearsInOneClipboardOpen()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await f.Sharing.CopyAsync(a.Id);
        var before = f.Api.Opens;
        var result = await new ClipboardState(f.Api).PrepareForDeletionAsync([a.Path], await f.Packets(a.Id));
        Assert.Equal(ClipboardCleanupResult.AppPacketRevoked, result); Assert.Equal(before + 1, f.Api.Opens);
        Assert.Equal(1, f.Api.Clears); Assert.Empty(f.Api.Contents.Paths);
    }
    [Theory]
    [InlineData("foreign")] [InlineData("newer")] [InlineData("mixed")]
    public async Task ForeignOrMixedPacketIsNeverCleared(string kind)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await f.Sharing.CopyAsync(a.Id);
        f.Api.Contents = kind switch
        {
            "mixed" => f.Api.Contents with { Paths = [a.Path, "C:\\other.mp4"] },
            "newer" => f.Api.Contents with { Marker = EntityId.New() },
            _ => f.Api.Contents with { Marker = null }
        };
        Assert.Equal(ClipboardCleanupResult.ForeignReference,
            await new ClipboardState(f.Api).PrepareForDeletionAsync([a.Path], await f.Packets(a.Id)));
        Assert.Equal(0, f.Api.Clears);
    }
    [Fact]
    public async Task UnrelatedClipboardIsLeftIntact()
    {
        var api = new FakeClipboardApi { Contents = new(["C:\\other.mp4"], null) };
        Assert.Equal(ClipboardCleanupResult.Unreferenced,
            await new ClipboardState(api).PrepareForDeletionAsync(["C:\\our.mp4"], []));
        Assert.Equal(0, api.Clears); Assert.Single(api.Contents.Paths);
    }
    [Fact]
    public async Task BusyClipboardDefersInOneAttempt()
    {
        var api = new FakeClipboardApi { Busy = true };
        Assert.Equal(ClipboardCleanupResult.Busy, await new ClipboardState(api).PrepareForDeletionAsync(["C:\\a.mp4"], []));
        Assert.Equal(1, api.Opens); Assert.Equal(0, api.Clears);
    }
    [Fact]
    public async Task MalformedClipboardDefersInsteadOfDeletingUnknownReference()
    {
        var api = new FakeClipboardApi { ThrowOnRead = true };
        Assert.Equal(ClipboardCleanupResult.Busy, await new ClipboardState(api).PrepareForDeletionAsync(["C:\\a.mp4"], []));
        Assert.Equal(0, api.Clears);
    }
    [Fact]
    public async Task ForeignDotSegmentReferenceStillProtectsArtifact()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        f.Api.Contents = new([Path.Combine(f.Cache, "unused", "..", Path.GetFileName(a.Path))], null);
        Assert.Equal(ClipboardCleanupResult.ForeignReference,
            await new ClipboardState(f.Api).PrepareForDeletionAsync([a.Path], []));
        Assert.Equal(0, f.Api.Clears);
    }
    [Fact]
    public async Task UnsupportedShortPathDefersInsteadOfAssumingUnreferenced()
    {
        var api = new FakeClipboardApi { Contents = new(["C:\\PROGRA~1\\clip.mp4"], null) };
        Assert.Equal(ClipboardCleanupResult.Busy,
            await new ClipboardState(api).PrepareForDeletionAsync(["C:\\cache\\clip.mp4"], []));
        Assert.Equal(0, api.Clears);
    }
    [Fact]
    public async Task ExpiryRevokesOwnPacketThenDeletesTemporary()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await f.Sharing.CopyAsync(a.Id);
        f.Clock.UtcNow = f.Clock.UtcNow.AddDays(2);
        Assert.Equal(1, (await f.Cleanup.RunAsync()).Deleted);
        Assert.False(File.Exists(a.Path)); Assert.Equal(1, f.Api.Clears);
        Assert.Equal(ClipboardPacketState.Revoked, Assert.Single(await f.Packets(a.Id)).State);
    }
    [Theory]
    [InlineData(ArtifactOwnership.UserSaved)] [InlineData(ArtifactOwnership.ImportedReference)]
    public async Task CleanupAndManualDeleteProtectNonTemporary(ArtifactOwnership ownership)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ownership, retention: TimeSpan.FromDays(-1));
        Assert.Equal(CleanupOutcome.Protected, await f.Cleanup.DeleteAsync(a.Id, true));
        Assert.Equal(0, (await f.Cleanup.RunAsync()).Deleted); Assert.True(File.Exists(a.Path));
    }
    [Theory]
    [InlineData(true, "Busy")] [InlineData(false, "ForeignReference")]
    public async Task CleanupRestoresReadyAndExposesDeferralReason(bool busy, string reason)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromDays(-1));
        f.Api.Busy = busy; f.Api.Contents = new([a.Path], null);
        Assert.Equal(CleanupOutcome.Deferred, await f.Cleanup.DeleteAsync(a.Id));
        var current = await f.Sharing.GetArtifactAsync(a.Id);
        Assert.Equal(ArtifactState.Ready, current.State); Assert.Equal(reason, current.CleanupDeferredReason);
        var candidate = Assert.Single(await new CleanupCoordinator(f.Store, f.Cleanup, f.Clock).PreviewAsync());
        Assert.Equal(reason, candidate.DeferredReason); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task ManualDeletionStillHonorsPlaybackLease()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        var lease = await f.Leases.AcquireAsync(a.Id, a.Revision, LeaseKind.Playback, f.Owner);
        var controller = new RealSharingController(f.Sharing, f.Cleanup, new NullLocation());
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.DeleteTemporary(SharingFixture.Desktop(a)));
        Assert.True(File.Exists(a.Path)); await f.Leases.ReleaseAsync(lease.Id, f.Owner);
        await controller.DeleteTemporary(SharingFixture.Desktop(a)); Assert.False(File.Exists(a.Path));
    }
    [Fact]
    public async Task ReplacingClipboardDoesNotShortenOldClipDuringSlowUpload()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await f.Sharing.CopyAsync(a.Id);
        await f.Clipboard.CopyTextAsync("different text"); f.Clock.UtcNow = f.Clock.UtcNow.AddHours(23);
        Assert.Equal(CleanupOutcome.NotEligible, await f.Cleanup.DeleteAsync(a.Id)); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task CleanNowListsUnexpiredCandidatesAndDeletesOnlyExplicitSelection()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var b = await f.AddAsync();
        await f.AddAsync(ArtifactOwnership.UserSaved);
        var coordinator = new CleanupCoordinator(f.Store, f.Cleanup, f.Clock);
        var preview = await coordinator.PreviewAsync();
        Assert.Equal(2, preview.Count); Assert.All(preview, p => Assert.True(p.RequiresSelection));
        var result = await coordinator.DeleteSelectedAsync([a.Id]);
        Assert.Equal(CleanupOutcome.Deleted, result[a.Id]); Assert.True(File.Exists(b.Path));
    }
    [Fact]
    public async Task HostedStartupAndResumePerformCleanup()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(retention: TimeSpan.FromDays(-1));
        var resume = new FakeResume();
        await using var host = new CleanupHostedService(f.Cleanup, f.Sharing, new(f.Store, f.Cleanup, f.Clock), resume);
        await host.StartAsync(); Assert.False(File.Exists(a.Path)); Assert.Equal(1, host.Status.Report!.Deleted);
        var b = await f.AddAsync(retention: TimeSpan.FromDays(-1));
        var completed = new TaskCompletionSource<CleanupRunStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Changed += (_, status) => completed.TrySetResult(status);
        resume.Raise(); await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(File.Exists(b.Path)); Assert.Null(host.Status.Error);
    }
    [Fact]
    public async Task HostedPeriodicTickCleansWithoutManualRequest()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var resume = new FakeResume();
        await using var host = new CleanupHostedService(f.Cleanup, f.Sharing, new(f.Store, f.Cleanup, f.Clock), resume,
            TimeSpan.FromMilliseconds(200));
        await host.StartAsync();
        f.Clock.UtcNow = f.Clock.UtcNow.AddDays(2);
        var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Changed += (_, status) => { if (status.Report?.Deleted == 1) completed.TrySetResult(true); };
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.False(File.Exists(a.Path));
    }
    private sealed class FakeResume : IResumeNotifications
    {
        public event EventHandler? Resumed;
        public void Raise() => Resumed?.Invoke(this, EventArgs.Empty);
    }
    private sealed class NullLocation : IFileLocationOpener { public void Open(string path) { } }
}
