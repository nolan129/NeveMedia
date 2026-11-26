using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Tests;

public class CleanupTests
{
    [Fact]
    public async Task Physical_delete_accepts_an_ordinary_managed_file()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        f.Files.Delete(a.Path); Assert.False(File.Exists(a.Path));
    }
    [Fact]
    public async Task Expired_managed_file_is_deleted_and_journal_completed()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id));
        Assert.False(File.Exists(a.Path)); Assert.Equal(ArtifactState.Deleted, (await f.Get(a.Id)).State);
        Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetPendingDeletions())));
        Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetFiles(a.Id))));
    }
    [Fact]
    public async Task Retention_blocks_automatic_cleanup()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(expired: false);
        Assert.Equal(CleanupOutcome.NotEligible, await f.Cleanup.DeleteAsync(a.Id)); Assert.True(File.Exists(a.Path));
    }
    [Theory]
    [InlineData(ArtifactOwnership.UserSaved)] [InlineData(ArtifactOwnership.ImportedReference)]
    public async Task Protected_files_survive_manual_and_automatic_cleanup(ArtifactOwnership ownership)
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ownership: ownership);
        Assert.Equal(CleanupOutcome.Protected, await f.Cleanup.DeleteAsync(a.Id));
        Assert.Equal(CleanupOutcome.Protected, await f.Cleanup.DeleteAsync(a.Id, true)); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task Lease_blocks_cleanup_even_when_retention_is_ignored()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        var lease = await f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner);
        f.Clock.Advance(TimeSpan.FromDays(100));
        Assert.Equal(CleanupOutcome.Leased, await f.Cleanup.DeleteAsync(a.Id, true));
        await f.Leases.ReleaseAsync(lease.Id, f.Owner);
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id));
    }
    [Fact]
    public async Task Foreign_clipboard_reference_defers_and_restores_ready()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); f.Clipboard.Paths = [a.Path];
        Assert.Equal(CleanupOutcome.Deferred, await f.Cleanup.DeleteAsync(a.Id));
        var stored = await f.Get(a.Id); Assert.Equal(ArtifactState.Ready, stored.State);
        Assert.Equal("ForeignReference", stored.CleanupDeferredReason); Assert.True(File.Exists(a.Path)); Assert.Equal(0, f.Clipboard.Revocations);
    }
    [Fact]
    public async Task Busy_clipboard_defers_then_retries()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); f.Clipboard.Busy = true;
        Assert.Equal(CleanupOutcome.Deferred, await f.Cleanup.DeleteAsync(a.Id));
        Assert.Equal(ArtifactState.Ready, (await f.Get(a.Id)).State); f.Clipboard.Busy = false;
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id));
    }
    [Fact]
    public async Task Exact_app_packet_is_revoked_then_file_deleted()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var packet = await f.Publish(a);
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id)); Assert.Equal(1, f.Clipboard.Revocations);
        var stored = await f.Store.ExecuteAsync(s => Task.FromResult(s.GetClipboardPackets(a.Id).Single()));
        Assert.Equal(ClipboardPacketState.Revoked, stored.State); Assert.Equal(packet.Id, stored.Id);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Mixed_list_or_replaced_marker_never_revokes(bool mixed)
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); await f.Publish(a);
        if (mixed) f.Clipboard.Paths = [a.Path, Path.Combine(f.DirectoryPath, "foreign.mp4")]; else f.Clipboard.Marker = "foreign";
        var paths = f.Clipboard.Paths;
        Assert.Equal(CleanupOutcome.Deferred, await f.Cleanup.DeleteAsync(a.Id));
        Assert.Equal(paths, f.Clipboard.Paths); Assert.Equal(0, f.Clipboard.Revocations); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task Foreign_unrelated_clipboard_is_left_intact()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); f.Clipboard.Paths = ["unrelated.mp4"];
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id)); Assert.Equal(["unrelated.mp4"], f.Clipboard.Paths);
    }
    [Fact]
    public async Task Outside_root_is_rejected_before_clipboard_or_delete()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(path: Path.Combine(f.DirectoryPath, "outside.mp4"));
        Assert.Equal(CleanupOutcome.UnsafePath, await f.Cleanup.DeleteAsync(a.Id));
        Assert.True(File.Exists(a.Path)); Assert.Equal(0, f.Clipboard.Calls); Assert.Equal(ArtifactState.Ready, (await f.Get(a.Id)).State);
    }
    [Fact]
    public async Task Managed_root_prefix_collision_is_not_inside_root()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(path: Path.Combine(f.Root + "-other", "outside.mp4"));
        Assert.Equal(CleanupOutcome.UnsafePath, await f.Cleanup.DeleteAsync(a.Id)); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task Sharing_violation_becomes_delete_pending_and_retries()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var fs = new FaultingFileSystem(f.Files);
        var cleanup = new CleanupService(f.Store, f.Clock, f.Roots, f.Clipboard, fs);
        Assert.Equal(CleanupOutcome.DeletePending, await cleanup.DeleteAsync(a.Id));
        Assert.Equal(ArtifactState.DeletePending, (await f.Get(a.Id)).State); Assert.True(File.Exists(a.Path));
        Assert.Equal(CleanupOutcome.Deleted, await cleanup.DeleteAsync(a.Id));
    }
    [Fact]
    public async Task Partially_deleted_multi_file_artifact_remains_pending_and_retries()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var sidecar = a.Path + ".srt"; await File.WriteAllTextAsync(sidecar, "cue");
        await f.Save(a, [new(a.Id, a.Path, a.Ownership), new(a.Id, sidecar, a.Ownership)]);
        var fs = new FaultingFileSystem(f.Files) { FailAt = 2 }; var cleanup = new CleanupService(f.Store, f.Clock, f.Roots, f.Clipboard, fs);
        Assert.Equal(CleanupOutcome.DeletePending, await cleanup.DeleteAsync(a.Id));
        Assert.False(File.Exists(a.Path)); Assert.True(File.Exists(sidecar));
        Assert.Equal(CleanupOutcome.Deleted, await cleanup.DeleteAsync(a.Id)); Assert.False(File.Exists(sidecar));
    }
    [Fact]
    public async Task Protected_associated_file_blocks_entire_artifact_deletion()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var saved = a.Path + ".saved"; await File.WriteAllTextAsync(saved, "saved");
        await f.Save(a, [new(a.Id, a.Path, a.Ownership), new(a.Id, saved, ArtifactOwnership.UserSaved)]);
        Assert.Equal(CleanupOutcome.UnsafePath, await f.Cleanup.DeleteAsync(a.Id)); Assert.True(File.Exists(a.Path)); Assert.True(File.Exists(saved));
    }
    [Fact]
    public async Task Manual_delete_ignores_only_retention()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(expired: false);
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id, true));
    }
    [Fact]
    public async Task Interrupted_expiry_can_be_extended_after_deferral()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        await f.Save(a.TransitionTo(ArtifactState.Expiring)); f.Clipboard.Busy = true;
        Assert.Equal(CleanupOutcome.Deferred, await f.Cleanup.DeleteAsync(a.Id));
        var service = new ArtifactService(f.Store, f.Clock, f.Files, f.Roots);
        var extended = await service.ExtendAsync(a.Id, TimeSpan.FromDays(7)); Assert.Equal(ArtifactState.Ready, extended.State);
    }
    [Fact]
    public async Task Recoverable_deferral_preserves_unverified_state()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ArtifactState.Recoverable); f.Clipboard.Busy = true;
        Assert.Equal(CleanupOutcome.Deferred, await f.Cleanup.DeleteAsync(a.Id)); Assert.Equal(ArtifactState.Recoverable, (await f.Get(a.Id)).State);
    }
    [Fact]
    public async Task Deletion_pending_cannot_be_extended_or_leased()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        await new CleanupService(f.Store, f.Clock, f.Roots, f.Clipboard, new FaultingFileSystem(f.Files)).DeleteAsync(a.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ArtifactService(f.Store, f.Clock, f.Files, f.Roots).ExtendAsync(a.Id, TimeSpan.FromDays(7)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner));
    }
    [Fact]
    public async Task Cleanup_handles_more_than_one_page_without_skipping()
    {
        using var f = new StorageFixture();
        var artifacts = await f.Artifacts(105);
        var result = await f.Cleanup.RunAsync(); Assert.Equal(105, result.Deleted);
        Assert.All(artifacts, artifact => Assert.False(File.Exists(artifact.Path)));
        Assert.Equal(0, (await f.Cleanup.RunAsync()).Deleted);
    }
    [Fact]
    public async Task Unicode_spaces_and_long_paths_are_supported()
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "Phiên quay tiếng Việt", new string('a', 80), new string('b', 80), "bản quay 01.mp4");
        var a = await f.Artifact(path: path); Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id));
    }
    [Fact]
    public async Task Junction_escape_is_rejected_and_target_survives()
    {
        using var f = new StorageFixture(); var outside = Path.Combine(f.DirectoryPath, "Outside"); Directory.CreateDirectory(outside);
        var target = Path.Combine(outside, "keep.mp4"); await File.WriteAllTextAsync(target, "keep");
        var junction = Path.Combine(f.Root, "junction");
        // Junctions require no symlink privilege on Windows. No shell deletion is used.
        if (OperatingSystem.IsWindows())
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
            { ArgumentList = { "/c", "mklink", "/J", junction, outside }, UseShellExecute = false, CreateNoWindow = true,
              RedirectStandardOutput = true, RedirectStandardError = true })!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(junction, outside);
        try
        {
            var a = new MediaArtifact(EntityId.New(), 1, Path.Combine(junction, "keep.mp4"), ArtifactOwnership.ManagedTemporary,
                f.Clock.UtcNow, ArtifactState.Ready) { IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = f.Clock.UtcNow };
            await f.Save(a);
            Assert.Equal(CleanupOutcome.UnsafePath, await f.Cleanup.DeleteAsync(a.Id)); Assert.True(File.Exists(target));
            Assert.Throws<InvalidOperationException>(() => f.Files.Delete(a.Path));
        }
        finally { Directory.Delete(junction); }
    }
    [Fact]
    public void Cache_root_itself_and_relative_paths_cannot_be_deleted()
    {
        using var f = new StorageFixture();
        Assert.Throws<InvalidOperationException>(() => f.Roots.EnsureManagedPath(f.Root));
        Assert.Throws<ArgumentException>(() => f.Roots.EnsureManagedPath("relative.mp4"));
    }
    [Fact]
    public void Save_destination_cannot_be_inside_cache()
    {
        using var f = new StorageFixture();
        Assert.Throws<InvalidOperationException>(() => f.Roots.EnsureSaveDestination(Path.Combine(f.Root, "saved.mp4")));
        f.Roots.EnsureSaveDestination(Path.Combine(f.DirectoryPath, "Saved", "permanent.mp4"));
    }
}
