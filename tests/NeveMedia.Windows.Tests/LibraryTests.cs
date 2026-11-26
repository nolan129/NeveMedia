using NeveMedia.Application;
using NeveMedia.Application.Library;
using NeveMedia.Domain;

namespace NeveMedia.Windows.Tests;

public sealed class LibraryTests
{
    private sealed class Files : ILibraryFiles
    {
        public bool Exists(string path) => File.Exists(path);
        public long Length(string path) => new FileInfo(path).Length;
    }
    private sealed class Bin : ILibraryRecycleBin
    {
        public int Calls;
        public bool Fail;
        public Task RecycleAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Fail) throw new IOException("Recycle denied");
            File.Move(path, path + ".recycled");
            return Task.CompletedTask;
        }
    }
    private sealed class Clipboard(ClipboardCleanupResult result = ClipboardCleanupResult.Unreferenced) : IClipboardState
    {
        public int Calls;
        public Task<ClipboardCleanupResult> PrepareForDeletionAsync(IReadOnlyList<string> paths,
            IReadOnlyList<ClipboardPacket> packets, CancellationToken cancellationToken = default)
        { Calls++; return Task.FromResult(result); }
    }
    private static LibraryService Service(SharingFixture f) => new(f.Store, f.Clock, new Files());
    private static Task<MediaArtifact?> Read(SharingFixture f, string id) => f.Store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(id)));

    [Theory]
    [InlineData(ArtifactOwnership.ManagedTemporary, LibraryTab.Temporary, "Bản tạm")]
    [InlineData(ArtifactOwnership.UserSaved, LibraryTab.Saved, "Đã lưu")]
    [InlineData(ArtifactOwnership.ImportedReference, LibraryTab.Opened, "Đã mở")]
    public async Task OwnershipDefinesTabAndStatus(ArtifactOwnership ownership, LibraryTab tab, string status)
    {
        using var f = new SharingFixture(); await f.AddAsync(ownership);
        var page = await Service(f).QueryAsync(tab);
        Assert.Equal(status, Assert.Single(page.Rows).Status); Assert.Equal(1, page.All);
        Assert.Equal(1, page.Saved + page.Temporary + page.Opened);
    }

    [Fact]
    public async Task CountsAreIndependentOfFilterAndSearch()
    {
        using var f = new SharingFixture();
        await f.AddAsync(); await f.AddAsync(ArtifactOwnership.UserSaved); await f.AddAsync(ArtifactOwnership.ImportedReference);
        var page = await Service(f).QueryAsync(LibraryTab.Saved, "not present");
        Assert.Empty(page.Rows); Assert.Equal((3, 1, 1, 1, 0), (page.All, page.Saved, page.Temporary, page.Opened, page.Matching));
    }
    [Fact]
    public async Task DeletedArtifactsAreExcluded()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        Assert.Equal(CleanupOutcome.Deleted, await f.Cleanup.DeleteAsync(a.Id, true));
        var page = await Service(f).QueryAsync(); Assert.Empty(page.Rows); Assert.Equal(0, page.All);
    }
    [Fact]
    public async Task MissingFileIsPersistedAndUnavailableWithoutCreatingAFile()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); File.Delete(a.Path);
        var row = Assert.Single((await Service(f).QueryAsync()).Rows);
        Assert.Equal("Thiếu file", row.Status); Assert.False(row.Available);
        Assert.Equal(ArtifactState.Missing, (await Read(f, a.Id))!.State); Assert.False(File.Exists(a.Path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).GetAvailableAsync(a.Id));
    }
    [Theory]
    [InlineData(ArtifactOwnership.UserSaved)]
    [InlineData(ArtifactOwnership.ImportedReference)]
    public async Task MissingDoesNotChangeOwnershipTab(ArtifactOwnership ownership)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ownership); File.Delete(a.Path);
        var page = await Service(f).QueryAsync(ownership == ArtifactOwnership.UserSaved ? LibraryTab.Saved : LibraryTab.Opened);
        Assert.True(Assert.Single(page.Rows).Missing);
    }
    [Fact]
    public async Task UnpublishedWritingArtifactIsNotMarkedMissing()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(state: ArtifactState.Writing); File.Delete(a.Path);
        await Service(f).QueryAsync(); Assert.Equal(ArtifactState.Writing, (await Read(f, a.Id))!.State);
    }
    [Fact]
    public async Task CursorPagesAreNewestFirstStableAtEqualTimestampsAndNeverOverlap()
    {
        using var f = new SharingFixture();
        var source = new List<MediaArtifact>();
        for (int i = 0; i < 113; i++) { f.Clock.UtcNow = f.Clock.UtcNow.AddMinutes(i % 3 == 0 ? 1 : 0); source.Add(await f.AddAsync()); }
        var service = Service(f); var first = await service.QueryAsync();
        var second = await service.QueryAsync(after: first.Next); var third = await service.QueryAsync(after: second.Next);
        Assert.Equal(50, first.Rows.Count); Assert.Equal(50, second.Rows.Count); Assert.Equal(13, third.Rows.Count); Assert.Null(third.Next);
        var ids = first.Rows.Concat(second.Rows).Concat(third.Rows).Select(r => r.Artifact.Id).ToArray();
        Assert.Equal(113, ids.Distinct().Count());
        Assert.Equal(source.OrderByDescending(a => a.CreatedUtc).ThenByDescending(a => a.Id, StringComparer.Ordinal).Select(a => a.Id), ids);
    }
    [Fact]
    public async Task ExactPageDoesNotAdvertiseAnotherPage()
    {
        using var f = new SharingFixture(); for (int i = 0; i < 50; i++) await f.AddAsync();
        Assert.Null((await Service(f).QueryAsync()).Next);
    }
    [Fact]
    public async Task SearchUsesFileNameCaseInsensitiveAndTrimsWhitespace()
    {
        using var f = new SharingFixture(); var path = Path.Combine(f.Root, "Bài giảng Unicode.MP4"); await File.WriteAllTextAsync(path, "video");
        var service = Service(f); await service.RecordOpenedAsync(path);
        Assert.Single((await service.QueryAsync(search: "  UNICODE  ")).Rows);
        Assert.Empty((await service.QueryAsync(search: Path.GetFileName(f.Root))).Rows);
    }
    [Theory]
    [InlineData(ArtifactOwnership.UserSaved)]
    [InlineData(ArtifactOwnership.ImportedReference)]
    public async Task RemoveFromListKeepsBytesAndA1RecordAndPersists(ArtifactOwnership ownership)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ownership); var before = await File.ReadAllBytesAsync(a.Path);
        await Service(f).RemoveFromListAsync(a.Id);
        Assert.Empty((await Service(f).QueryAsync()).Rows); Assert.Equal(before, await File.ReadAllBytesAsync(a.Path));
        Assert.Equal(ArtifactState.Ready, (await Read(f, a.Id))!.State);
    }
    [Fact]
    public async Task TemporaryCannotBypassCleanupThroughHiding()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).RemoveFromListAsync(a.Id)); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task MissingTemporaryCanBeRemovedWithoutFilesystemWork()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); File.Delete(a.Path); var service = Service(f);
        await service.QueryAsync(); await service.RemoveFromListAsync(a.Id); Assert.Empty((await service.QueryAsync()).Rows);
    }
    [Theory]
    [InlineData(ArtifactOwnership.UserSaved)]
    [InlineData(ArtifactOwnership.ImportedReference)]
    public async Task ExplicitDeleteUsesRecycleInterface(ArtifactOwnership ownership)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ownership); var bin = new Bin();
        await Service(f).RecycleAsync(a.Id, true, bin, new Clipboard());
        Assert.Equal(1, bin.Calls); Assert.True(File.Exists(a.Path + ".recycled")); Assert.False(File.Exists(a.Path));
        Assert.Empty((await Service(f).QueryAsync()).Rows);
    }
    [Fact]
    public async Task RecycleRequiresSeparateConfirmation()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.UserSaved); var bin = new Bin();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).RecycleAsync(a.Id, false, bin, new Clipboard()));
        Assert.Equal(0, bin.Calls); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task TemporaryCannotUseRecyclePath()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var bin = new Bin();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).RecycleAsync(a.Id, true, bin, new Clipboard())); Assert.Equal(0, bin.Calls);
    }
    [Fact]
    public async Task RecycleFailurePreservesRecordAndFile()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.UserSaved);
        await Assert.ThrowsAsync<IOException>(() => Service(f).RecycleAsync(a.Id, true, new Bin { Fail = true }, new Clipboard()));
        Assert.Single((await Service(f).QueryAsync()).Rows); Assert.True(File.Exists(a.Path));
    }
    [Theory]
    [InlineData(ClipboardCleanupResult.Busy)]
    [InlineData(ClipboardCleanupResult.ForeignReference)]
    public async Task ClipboardDefersRecycling(ClipboardCleanupResult result)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.UserSaved); var bin = new Bin();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).RecycleAsync(a.Id, true, bin, new Clipboard(result)));
        Assert.Equal(0, bin.Calls); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task LeaseDefersRecycling()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.UserSaved);
        var lease = await f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner); var bin = new Bin();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).RecycleAsync(a.Id, true, bin, new Clipboard())); Assert.Equal(0, bin.Calls);
        await f.Leases.ReleaseAsync(lease.Id, f.Owner);
    }
    [Fact]
    public async Task SharedRetentionDefersRecycleEvenAfterClipboardReplacement()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.UserSaved);
        await f.Sharing.CopyAsync(a.Id); var bin = new Bin();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f).RecycleAsync(a.Id, true, bin, new Clipboard())); Assert.Equal(0, bin.Calls);
    }
    [Fact]
    public async Task ImportReferencesOriginalWithoutCopyOrRetention()
    {
        using var f = new SharingFixture(); var path = Path.Combine(f.Root, "ngoài.mp4"); await File.WriteAllTextAsync(path, "original");
        var before = Directory.GetFiles(f.Root, "*.mp4", SearchOption.AllDirectories).Length; var a = await Service(f).RecordOpenedAsync(path, 20);
        Assert.Equal(ArtifactOwnership.ImportedReference, a.Ownership); Assert.Equal(path, a.Path);
        Assert.Null(a.RetainUntilUtc); Assert.Equal(before, Directory.GetFiles(f.Root, "*.mp4", SearchOption.AllDirectories).Length);
    }
    [Fact]
    public async Task ReopeningSameNormalizedPathUpdatesTimeAndDoesNotDuplicate()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.ImportedReference); var service = Service(f);
        f.Clock.UtcNow = f.Clock.UtcNow.AddHours(1);
        var reopened = await service.RecordOpenedAsync(Path.Combine(Path.GetDirectoryName(a.Path)!, ".", Path.GetFileName(a.Path)).ToUpperInvariant());
        var page = await service.QueryAsync(LibraryTab.Opened);
        Assert.Equal(a.Id, reopened.Id); Assert.Equal(f.Clock.UtcNow, Assert.Single(page.Rows).Time); Assert.Equal(1, page.Opened);
    }
    [Fact]
    public async Task ReopeningHiddenImportShowsItAgain()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.ImportedReference); var service = Service(f);
        await service.RemoveFromListAsync(a.Id); await service.RecordOpenedAsync(a.Path); Assert.Single((await service.QueryAsync()).Rows);
    }
    [Fact]
    public async Task SuccessfulReopenRestoresMissingImportUsingA1Transitions()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ArtifactOwnership.ImportedReference);
        var bytes = await File.ReadAllBytesAsync(a.Path); File.Delete(a.Path); var service = Service(f);
        await service.QueryAsync(); await File.WriteAllBytesAsync(a.Path, bytes);
        var restored = await service.RecordOpenedAsync(a.Path);
        Assert.Equal(a.Id, restored.Id); Assert.Equal(ArtifactState.Ready, restored.State);
        Assert.True(Assert.Single((await service.QueryAsync()).Rows).Available);
    }
    [Theory]
    [InlineData(ArtifactOwnership.UserSaved)]
    [InlineData(ArtifactOwnership.ManagedTemporary)]
    public async Task OpeningTrackedFileDoesNotChangeOwnership(ArtifactOwnership ownership)
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(ownership); var reopened = await Service(f).RecordOpenedAsync(a.Path);
        Assert.Equal(a.Id, reopened.Id); Assert.Equal(ownership, reopened.Ownership); Assert.Equal(0, (await Service(f).QueryAsync()).Opened);
    }
    [Fact]
    public async Task ImportMissingPathDoesNotCreateAnArtifact()
    {
        using var f = new SharingFixture(); await Assert.ThrowsAsync<FileNotFoundException>(() => Service(f).RecordOpenedAsync(Path.Combine(f.Root, "absent.mp4")));
        Assert.Empty((await Service(f).QueryAsync()).Rows);
    }
    [Theory]
    [InlineData(300, "còn 5 giờ")]
    [InlineData(5, "còn 5 phút")]
    [InlineData(1440, "còn 1 ngày")]
    [InlineData(-1, "Đã hết hạn")]
    public async Task RelativeExpiryUsesCurrentClock(int minutes, string text)
    {
        using var f = new SharingFixture(); await f.AddAsync(retention: TimeSpan.FromMinutes(minutes));
        Assert.Equal(text, Assert.Single((await Service(f).QueryAsync()).Rows).Expiry(f.Clock.UtcNow));
    }
    [Fact]
    public async Task PermanentOwnershipHasNoExpiryColumnValue()
    {
        using var f = new SharingFixture(); await f.AddAsync(ArtifactOwnership.UserSaved);
        Assert.Equal("—", Assert.Single((await Service(f).QueryAsync()).Rows).Expiry(f.Clock.UtcNow));
    }
    [Fact]
    public async Task CleanupSummaryIncludesOnlyExistingTemporaryCandidates()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); await f.AddAsync(ArtifactOwnership.UserSaved);
        var missing = await f.AddAsync(); File.Delete(missing.Path);
        var page = await Service(f).QueryAsync(LibraryTab.Saved); Assert.Equal(1, page.CleanupCount); Assert.Equal(a.Bytes, page.CleanupBytes);
    }
    [Fact]
    public async Task CancelledQueryDoesNotReturnPartialData()
    {
        using var f = new SharingFixture(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(f).QueryAsync(cancellationToken: cts.Token));
    }
}
