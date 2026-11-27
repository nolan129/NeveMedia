using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

internal sealed class SharingFixture : IDisposable, IAsyncDisposable
{
    public string Root { get; } = Path.Combine(AppContext.BaseDirectory, ".sharing-test-data", Guid.NewGuid().ToString("N"));
    public string Cache => Path.Combine(Root, "cache");
    public string SavePath => Path.Combine(Root, "Recording đã lưu.mp4");
    public TestClock Clock { get; } = new();
    public FakeClipboardApi Api { get; } = new();
    public FakeSaveDialog Dialog { get; } = new();
    public SqliteArtifactStore Store { get; }
    public CacheRoots Roots { get; }
    public ArtifactLeaseManager Leases { get; }
    public ClipboardShareService Clipboard { get; }
    public CleanupService Cleanup { get; }
    public SharingService Sharing { get; }
    public ProcessIdentity Owner { get; } = new(Environment.ProcessId, DateTimeOffset.UtcNow);
    public SharingFixture()
    {
        Directory.CreateDirectory(Cache);
        Roots = new CacheRoots([Cache]);
        Store = new SqliteArtifactStore(Path.Combine(Root, "state.db"));
        Leases = new ArtifactLeaseManager(Store, Clock);
        Clipboard = new ClipboardShareService(Api);
        var fs = new ArtifactFileSystem(Roots);
        Cleanup = new CleanupService(Store, Clock, Roots, new ClipboardState(Api), fs);
        Sharing = new SharingService(Store, Leases, Clock, fs, Roots, Clipboard, Dialog,
            new StreamingSaveFileOperations(Roots), Owner);
        Dialog.Selection = new(SavePath);
    }
    public async Task<MediaArtifact> AddAsync(ArtifactOwnership ownership = ArtifactOwnership.ManagedTemporary,
        ArtifactState state = ArtifactState.Ready, string extension = ".mp4", TimeSpan? retention = null)
    {
        var path = Path.Combine(ownership == ArtifactOwnership.ManagedTemporary ? Cache : Root, EntityId.New() + extension);
        // A tiny deterministic source treated as already verified by the upstream media boundary.
        await File.WriteAllTextAsync(path, "verified upstream MP4 fixture " + path);
        var artifact = new MediaArtifact(EntityId.New(), 1, path, ownership, Clock.UtcNow, state)
        {
            Kind = ArtifactKind.Video, Bytes = new FileInfo(path).Length, DurationUs = 30_000_000,
            Streams = [new MediaStreamInfo("video", "h264", 1280, 720)],
            IntegrityStatus = state == ArtifactState.Ready ? IntegrityStatus.Verified : IntegrityStatus.Unknown,
            RetainUntilUtc = Clock.UtcNow + (retention ?? TimeSpan.FromHours(24))
        };
        await Store.ExecuteAsync(s => { s.SaveArtifact(artifact); return Task.FromResult(true); });
        return artifact;
    }
    public Task<IReadOnlyList<OperationLease>> ActiveLeases(string id) => Store.ExecuteAsync(s => Task.FromResult(s.GetLeases(id)));
    public SharingService WithSaveOperations(ISaveFileOperations operations) => new(Store, Leases, Clock,
        new ArtifactFileSystem(Roots), Roots, Clipboard, Dialog, operations, Owner);
    public Task<IReadOnlyList<ClipboardPacket>> Packets(string id) => Store.ExecuteAsync(s => Task.FromResult(s.GetClipboardPackets(id)));
    public static NeveMedia.Desktop.Services.RecordingArtifact Desktop(MediaArtifact a) => new(a.Id, a.Path, a.DurationUs, a.Bytes, 1280, 720, false);
    public void Dispose()
    {
        Store.Dispose();
        // Only this test's explicitly named, unique temporary workspace.
        Directory.Delete(Root, recursive: true);
    }
    public async ValueTask DisposeAsync()
    {
        Store.Dispose();
        // Real clipboard listeners may still be inspecting the published file after revocation.
        // Retry only Windows sharing/lock violations, retaining all other teardown failures.
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(Root, recursive: true); return; }
            catch (IOException error) when (attempt < 8 && (error.HResult & 0xffff) is 32 or 33)
            { await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(25 << attempt, 200))); }
        }
    }
}
internal sealed class TestClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 26, 10, 30, 0, TimeSpan.Zero);
}
internal sealed class FakeSaveDialog : ISaveFileDialog
{
    public SaveSelection? Selection { get; set; }
    public string? Suggested { get; private set; }
    public Task<SaveSelection?> ChooseAsync(string suggestedFileName, CancellationToken cancellationToken = default)
    {
        Suggested = suggestedFileName;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Selection);
    }
}
internal sealed class FakeClipboardApi : IClipboardApi, IClipboardAccess
{
    public ClipboardContents Contents { get; set; } = new([], null);
    public string? Text { get; private set; }
    public bool Busy { get; set; }
    public int BusyCount { get; set; }
    public bool ThrowOnRead { get; set; }
    public bool ThrowOnPublish { get; set; }
    public int Opens { get; private set; }
    public int Clears { get; private set; }
    public int Publishes { get; private set; }
    public bool Locked { get; private set; }
    public Action<ClipboardPacket>? Publishing { get; set; }
    public Task<T> OnStaAsync<T>(Func<IClipboardAccess?, T> operation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Opens++;
        if (Busy || BusyCount-- > 0) return Task.FromResult(operation(null));
        Locked = true;
        try { return Task.FromResult(operation(this)); }
        finally { Locked = false; }
    }
    public ClipboardContents Read()
    {
        Assert.True(Locked);
        if (ThrowOnRead) throw new InvalidDataException("malformed foreign clipboard");
        return Contents;
    }
    public void Publish(ClipboardPacket packet)
    {
        Assert.True(Locked);
        Publishing?.Invoke(packet);
        Publishes++;
        Contents = new(packet.FilePaths, packet.Marker, 1, 0, 0, true);
        Text = null;
        if (ThrowOnPublish) throw new IOException("crash after clipboard mutation");
    }
    public void WriteText(string text) { Assert.True(Locked); Text = text; Contents = new([], null); }
    public void Clear() { Assert.True(Locked); Clears++; Contents = new([], null); }
}
