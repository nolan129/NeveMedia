using NeveMedia.Application;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public sealed class AcceptanceStorageTests
{
    [Fact]
    public async Task ACC_08_DerivedArtifactKeepsPublishedParentBytesPathAndPacket()
    {
        using var f = new StorageFixture();
        var parent = await f.Artifact(expired: false);
        var artifacts = new ArtifactService(f.Store, f.Clock, f.Files, f.Roots);
        Assert.True(await artifacts.ShareAsync(parent.Id, (_, _) => Task.FromResult(true)));
        var published = await f.Get(parent.Id);
        var packet = await f.Publish(published);
        var bytes = await File.ReadAllBytesAsync(parent.Path);

        // Exercise the M1 storage contract; no transcode worker is simulated as implemented.
        var outputPath = Path.Combine(f.Root, EntityId.New() + ".mp4");
        await File.WriteAllTextAsync(outputPath, "derived output bytes");
        var output = new MediaArtifact(EntityId.New(), 1, outputPath, ArtifactOwnership.ManagedTemporary,
            f.Clock.UtcNow, ArtifactState.Ready)
        {
            ParentId = parent.Id, Bytes = new FileInfo(outputPath).Length,
            IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = parent.RetainUntilUtc
        };
        await f.Save(output);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Save(published with { Path = output.Path, Revision = published.Revision + 1 }));

        Assert.NotEqual(parent.Id, output.Id);
        Assert.NotEqual(parent.Path, output.Path);
        Assert.Equal(parent.Id, (await f.Get(output.Id)).ParentId);
        var current = await f.Get(parent.Id);
        Assert.Equal((published.Path, published.Revision, published.Bytes, published.RetainUntilUtc, published.HasBeenShared),
            (current.Path, current.Revision, current.Bytes, current.RetainUntilUtc, current.HasBeenShared));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(parent.Path));
        Assert.Equal(packet.Marker, f.Clipboard.Marker);
        Assert.Equal([parent.Path], f.Clipboard.Paths);
        Assert.True(File.Exists(output.Path));
    }

    [Fact]
    public async Task ACC_13_FullCacheAdmissionPreservesRetainedAndExpiredLeasedFiles()
    {
        using var f = new StorageFixture();
        var retained = await f.Artifact(expired: false);
        var leased = await f.Artifact();
        var retainedBytes = await File.ReadAllBytesAsync(retained.Path);
        var leasedBytes = await File.ReadAllBytesAsync(leased.Path);
        var lease = await f.Leases.AcquireAsync(leased.Id, leased.Revision, LeaseKind.Export, f.Owner);
        var admission = new JobAdmissionService(f.Store, f.Cleanup,
            new QuotaPolicy(retained.Bytes + leased.Bytes, 0));
        var job = new Job(EntityId.New(), "Capture", JobState.Queued, [], null, 0, 0, false, null);

        var result = await admission.TryAdmitAsync(job, 1, 1, [new("cache-volume", 1000, 0, 1, 1)]);

        Assert.False(result.Accepted);
        Assert.Equal("CacheQuotaExceeded", result.Reason);
        Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs())));
        Assert.Equal(retainedBytes, await File.ReadAllBytesAsync(retained.Path));
        Assert.Equal(leasedBytes, await File.ReadAllBytesAsync(leased.Path));
        Assert.Equal(ArtifactState.Ready, (await f.Get(retained.Id)).State);
        Assert.Equal(ArtifactState.Ready, (await f.Get(leased.Id)).State);
        Assert.Equal(lease.Id, Assert.Single(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases(leased.Id)))).Id);
        Assert.Equal(0, f.Clipboard.Calls);
    }

    [Theory]
    [InlineData(LeaseKind.Export)]
    [InlineData(LeaseKind.Remux)]
    [InlineData(LeaseKind.Transcode)]
    public async Task ACC_16_ManualDeleteWaitsForOutputOperationLease(LeaseKind kind)
    {
        using var f = new StorageFixture();
        var artifact = await f.Artifact();
        var bytes = await File.ReadAllBytesAsync(artifact.Path);
        var lease = await f.Leases.AcquireAsync(artifact.Id, artifact.Revision, kind, f.Owner);

        Assert.Equal(CleanupOutcome.Leased, await f.Cleanup.DeleteAsync(artifact.Id, ignoreRetention: true));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(artifact.Path));
        Assert.Equal(0, f.Clipboard.Calls);
        Assert.Equal(ArtifactState.Ready, (await f.Get(artifact.Id)).State);

        await f.Leases.ReleaseAsync(lease.Id, f.Owner);
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(artifact.Id, ignoreRetention: true));
        Assert.False(File.Exists(artifact.Path));
    }
}
