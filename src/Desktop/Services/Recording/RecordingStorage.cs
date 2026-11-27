using System.IO;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Desktop.Services.Recording;

/// <summary>Shared metadata location for B1/B2. Creating a session never creates a second database.</summary>
public sealed class RecordingStorage : IDisposable
{
    private static readonly Lazy<Task<RecordingStorage>> instance = new(() => Task.Run(Open));
    public static Task<RecordingStorage> Current => instance.Value;
    public SqliteArtifactStore Store { get; }
    public CacheRoots Roots { get; }
    public IClock Clock { get; } = new SystemClock();
    private sealed record Policies(QuotaPolicy Quota, TimeSpan ReadyRetention);
    private Policies policies = new(new(), RetentionPolicy.ReadyRetention);
    public QuotaPolicy Quota => Volatile.Read(ref policies).Quota;
    public TimeSpan ReadyRetention => Volatile.Read(ref policies).ReadyRetention;
    public void ConfigureTemporaryStorage(TemporaryStorageOptions options)
    {
        options.Validate();
        Volatile.Write(ref policies, new(new QuotaPolicy(options.QuotaBytes), options.ReadyRetention));
    }
    public ArtifactLeaseManager Leases => new(Store, Clock);
    public ICleanupService? Cleanup { get; set; }
    public JobAdmissionService Admission => new(Store, Cleanup ?? new CleanupService(Store, Clock, Roots,
        new UnavailableClipboard(), new ArtifactFileSystem(Roots)), Quota);
    internal RecordingStorage(SqliteArtifactStore store, CacheRoots roots) { Store = store; Roots = roots; }
    private static async Task<RecordingStorage> Open()
    {
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia");
        string cache = Path.Combine(data, "Cache");
        Directory.CreateDirectory(cache);
        string database = Path.Combine(data, "metadata.sqlite");
        using var registration = new SqliteArtifactStore(database);
        var roots = await CacheRootRegistry.RegisterAsync(registration, cache).ConfigureAwait(false);
        var store = new SqliteArtifactStore(database, new SessionManifestStore(roots));
        await store.InitializeAsync().ConfigureAwait(false);
        return new(store, roots);
    }
    // B2 owns clipboard-aware cleanup. Until composed, admission is conservative and never deletes.
    private sealed class UnavailableClipboard : IClipboardState
    {
        public Task<ClipboardCleanupResult> PrepareForDeletionAsync(IReadOnlyList<string> paths,
            IReadOnlyList<NeveMedia.Domain.ClipboardPacket> expectedPackets, CancellationToken cancellationToken = default) =>
            Task.FromResult(ClipboardCleanupResult.Busy);
    }
    public void Dispose() => Store.Dispose();
}
