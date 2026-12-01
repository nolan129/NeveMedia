using NeveMedia.Domain;

namespace NeveMedia.Application.Sharing;

/// <summary>Owns sharing transactions. All participants must use the same artifact coordinator.</summary>
public sealed class SharingService(IArtifactStore store, IArtifactLeaseManager leases, IClock clock,
    IArtifactFileSystem files, ICacheRoots roots, IFileClipboard clipboard, ISaveFileDialog saveDialog,
    ISaveFileOperations saveFiles, ProcessIdentity owner)
{
    public const string AutoSaveDirectorySetting = "sharing.autoSaveDirectory";
    public Task<MediaArtifact> GetArtifactAsync(string id, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(s => Task.FromResult(Find(s, id)), cancellationToken);

    public async Task<bool> CopyAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var lease = await AcquireAsync(id, LeaseKind.Clipboard, cancellationToken).ConfigureAwait(false);
        return await store.ExecuteAsync(async session =>
        {
            var artifact = Validate(session, id);
            var packetId = EntityId.New();
            var until = clock.UtcNow + RetentionPolicy.ReadyRetention;
            if (artifact.RetainUntilUtc > until) until = artifact.RetainUntilUtc.Value;
            var packet = new ClipboardPacket(packetId, artifact.Id, artifact.Revision, [artifact.Path], packetId,
                ClipboardPacketState.Publishing, clock.UtcNow, null, until);
            // Commit before touching Windows. Any uncertain publication already has a durable deadline.
            await session.AtomicAsync(() =>
            {
                session.SaveArtifact(new RetentionPolicy(clock).OnShared(artifact));
                session.SaveClipboardPacket(packet);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            var result = await clipboard.PublishAsync(packet, cancellationToken).ConfigureAwait(false);
            if (result.Status == ClipboardPublishStatus.Published)
            {
                var retained = new RetentionPolicy(clock).OnShared(Find(session, id));
                await session.AtomicAsync(() =>
                {
                    session.SaveArtifact(retained);
                    session.SaveClipboardPacket(packet.TransitionTo(ClipboardPacketState.Published) with
                    { PublishedUtc = clock.UtcNow, RetainUntilUtc = retained.RetainUntilUtc ?? until });
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                return true;
            }
            if (result.Status == ClipboardPublishStatus.Busy)
                session.SaveClipboardPacket(packet.TransitionTo(ClipboardPacketState.Failed));
            // Uncertain stays Publishing, for startup reconciliation. Never shorten retention on failure.
            throw new IOException(result.Status == ClipboardPublishStatus.Busy
                ? "Clipboard đang bận. Video vẫn được giữ; hãy thử lại."
                : "Chưa xác nhận được clipboard. Video được giữ để đối soát khi khởi động.");
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<MediaArtifact?> SaveAsAsync(string id, CancellationToken cancellationToken = default) =>
        SaveWithSelectionAsync(id, (source, token) => saveDialog.ChooseAsync(SuggestedName(ShareExtension(source.Path)), token), cancellationToken);

    // Recordings are MP4; the capture tool's recording editor can also export GIF.
    private static readonly string[] ShareableExtensions = [".mp4", ".gif"];
    private static string ShareExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return ShareableExtensions.FirstOrDefault(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase)) ?? ".mp4";
    }
    private static bool IsShareable(string path) =>
        ShareableExtensions.Any(e => string.Equals(e, Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));

    public Task ConfigureAutoSaveDirectoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        ValidateAutoSaveDirectory(directory);
        return store.ExecuteAsync(s =>
        {
            s.SetSetting(AutoSaveDirectorySetting, Path.GetFullPath(directory));
            return Task.FromResult(true);
        }, cancellationToken);
    }

    private async Task<MediaArtifact?> SaveWithSelectionAsync(string id,
        Func<MediaArtifact, CancellationToken, Task<SaveSelection?>> select, CancellationToken cancellationToken)
    {
        await using var lease = await AcquireAsync(id, LeaseKind.Save, cancellationToken).ConfigureAwait(false);
        var choice = await select(lease.Artifact, cancellationToken).ConfigureAwait(false);
        if (choice is null) return null;
        if (!Path.IsPathFullyQualified(choice.Path)) throw new ArgumentException("Save requires an absolute destination path.");
        var destination = Path.GetFullPath(choice.Path);
        await store.ExecuteAsync(s =>
        {
            Validate(s, id);
            ValidateDestination(s, lease.Artifact, destination);
            return Task.FromResult(true);
        }, cancellationToken).ConfigureAwait(false);
        // Streaming and hashing run outside the coordinator while the source lease remains alive.
        using var staged = await saveFiles.StageAsync(lease.Artifact, destination, cancellationToken).ConfigureAwait(false);
        return await store.ExecuteAsync(s =>
        {
            var source = Validate(s, id);
            ValidateDestination(s, source, destination);
            cancellationToken.ThrowIfCancellationRequested();
            staged.Commit(choice.OverwriteConfirmed);
            var saved = new MediaArtifact(EntityId.New(), 1, destination, ArtifactOwnership.UserSaved, clock.UtcNow,
                ArtifactState.Ready)
            {
                ParentId = source.Id, Kind = source.Kind, Bytes = source.Bytes, DurationUs = source.DurationUs,
                Streams = source.Streams, IntegrityStatus = IntegrityStatus.Verified
            };
            // A crash after rename can leave an unindexed user file, never a cache file eligible for deletion.
            s.SaveArtifact(saved);
            return Task.FromResult(saved);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SharingLease> PrepareDragAsync(string id, CancellationToken cancellationToken = default)
    {
        var lease = await AcquireAsync(id, LeaseKind.Drag, cancellationToken).ConfigureAwait(false);
        try
        {
            await GrantShareRetentionAsync(id, cancellationToken).ConfigureAwait(false);
            return lease;
        }
        catch { await lease.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public async Task CopyPathAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var lease = await AcquireAsync(id, LeaseKind.Clipboard, cancellationToken).ConfigureAwait(false);
        await GrantShareRetentionAsync(id, cancellationToken).ConfigureAwait(false);
        await clipboard.CopyTextAsync(lease.Artifact.Path, cancellationToken).ConfigureAwait(false);
    }

    public Task<MediaArtifact> ExtendAsync(string id, TimeSpan extension, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(s =>
        {
            var artifact = Find(s, id);
            if (artifact.Ownership != ArtifactOwnership.ManagedTemporary)
                throw new InvalidOperationException("Chỉ gia hạn bản tạm; bản đã lưu không có TTL.");
            var extended = new RetentionPolicy(clock).Extend(artifact, extension);
            s.SaveArtifact(extended);
            return Task.FromResult(extended);
        }, cancellationToken);

    public async Task<AfterRecordingResult> AfterRecordingAsync(string id, AfterRecordingAction action,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        await using (var validation = await AcquireAsync(id, LeaseKind.Save, cancellationToken).ConfigureAwait(false)) { }
        MediaArtifact? saved = null;
        if (action is AfterRecordingAction.AutoSave or AfterRecordingAction.AutoCopyAndSave)
        {
            saved = await SaveWithSelectionAsync(id, AutoSaveSelectionAsync, cancellationToken).ConfigureAwait(false);
            if (saved is null) return new(false, null);
        }
        var copy = action is AfterRecordingAction.AutoCopy or AfterRecordingAction.AutoCopyAndSave;
        if (copy) await CopyAsync(saved?.Id ?? id, cancellationToken).ConfigureAwait(false);
        return new(copy, saved);
    }

    private Task<SaveSelection?> AutoSaveSelectionAsync(MediaArtifact source, CancellationToken cancellationToken) =>
        store.ExecuteAsync(s =>
        {
            var directory = s.GetSetting(AutoSaveDirectorySetting) ??
                throw new InvalidOperationException("Phải cấu hình thư mục lưu trước khi bật AutoSave/AutoCopyAndSave.");
            ValidateAutoSaveDirectory(directory);
            var registered = AllArtifacts(s).SelectMany(a => s.GetFiles(a.Id).Select(f => f.Path).Append(a.Path))
                .Concat(s.GetJobs().Where(j => j.IsActive).SelectMany(j => j.OwnedPaths ?? []))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var extension = ShareExtension(source.Path);
            var stem = Path.GetFileNameWithoutExtension(SuggestedName(extension));
            for (var suffix = 0; suffix < 10000; suffix++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = Path.Combine(directory, stem + (suffix == 0 ? "" : "_" + suffix) + extension);
                if (!files.Exists(path) && !Directory.Exists(path) && !registered.Contains(path))
                    return Task.FromResult<SaveSelection?>(new(path));
            }
            throw new IOException("Không tìm được tên AutoSave còn trống; video tạm vẫn được giữ.");
        }, cancellationToken);

    private string SuggestedName(string extension) => $"Recording_{clock.UtcNow.LocalDateTime:yyyy-MM-dd_HHmmss}{extension}";
    private void ValidateAutoSaveDirectory(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("AutoSave requires an absolute directory.");
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        roots.EnsureSaveDestination(Path.Combine(directory, "Recording.mp4"));
    }

    /// <summary>Call after dead-process lease recovery and before cleanup. Busy/active packets stay uncertain.</summary>
    public Task<int> ReconcilePublishingAsync(CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(async s =>
        {
            var observation = await clipboard.InspectAsync(cancellationToken).ConfigureAwait(false);
            if (observation.Busy) return 0;
            var count = 0;
            foreach (var artifact in AllArtifacts(s))
            {
                if (s.GetLeases(artifact.Id).Any(l => l.Kind == LeaseKind.Clipboard)) continue;
                foreach (var packet in s.GetClipboardPackets(artifact.Id).Where(p => p.State == ClipboardPacketState.Publishing))
                {
                    var matches = observation.Marker == packet.Marker && observation.Paths.Count == 1 &&
                        packet.FilePaths.Count == 1 && SamePath(observation.Paths[0], packet.FilePaths[0]);
                    await s.AtomicAsync(() =>
                    {
                        s.SaveClipboardPacket(packet.TransitionTo(matches ? ClipboardPacketState.Published : ClipboardPacketState.Failed)
                            with { PublishedUtc = matches ? packet.PublishingUtc : null });
                        // The Publishing transaction granted this deadline before Windows publication.
                        var current = Find(s, artifact.Id);
                        if (current.State == ArtifactState.Ready &&
                            (current.RetainUntilUtc is null || packet.RetainUntilUtc > current.RetainUntilUtc))
                            s.SaveArtifact(current with { RetainUntilUtc = packet.RetainUntilUtc, HasBeenShared = true });
                        return Task.CompletedTask;
                    }).ConfigureAwait(false);
                    count++;
                }
            }
            return count;
        }, cancellationToken);

    public async Task<SharingLease> AcquireAsync(string id, LeaseKind kind, CancellationToken cancellationToken = default)
    {
        var artifact = await GetArtifactAsync(id, cancellationToken).ConfigureAwait(false);
        var lease = await leases.AcquireAsync(id, artifact.Revision, kind, owner, cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            artifact = await store.ExecuteAsync(s => Task.FromResult(Validate(s, id)), cancellationToken).ConfigureAwait(false);
            return new SharingLease(artifact, () => leases.ReleaseAsync(lease.Id, owner));
        }
        catch { await leases.ReleaseAsync(lease.Id, owner).ConfigureAwait(false); throw; }
    }

    private Task<MediaArtifact> GrantShareRetentionAsync(string id, CancellationToken cancellationToken) =>
        store.ExecuteAsync(s =>
        {
            var artifact = new RetentionPolicy(clock).OnShared(Validate(s, id));
            s.SaveArtifact(artifact);
            return Task.FromResult(artifact);
        }, cancellationToken);

    private MediaArtifact Validate(IArtifactStoreSession session, string id)
    {
        var artifact = Find(session, id);
        artifact.EnsureReady();
        if (!Path.IsPathFullyQualified(artifact.Path) || !IsShareable(artifact.Path))
            throw new InvalidOperationException("Chỉ chia sẻ MP4/GIF đã hoàn tất, không dùng .partial.");
        if (!files.Exists(artifact.Path))
        {
            session.SaveArtifact(artifact.TransitionTo(ArtifactState.Missing));
            throw new FileNotFoundException("Video không còn tồn tại.", artifact.Path);
        }
        if (artifact.Bytes <= 0 || files.Length(artifact.Path) != artifact.Bytes || artifact.DurationUs < 0)
            throw new InvalidDataException("Metadata video không khớp với file đã hoàn tất.");
        return artifact;
    }

    private void ValidateDestination(IArtifactStoreSession session, MediaArtifact source, string destination)
    {
        roots.EnsureSaveDestination(destination);
        if (!string.Equals(Path.GetExtension(destination), ShareExtension(source.Path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(ShareExtension(source.Path) == ".gif" ? "Bản lưu phải là GIF." : "Bản lưu phải là MP4.");
        if (SamePath(source.Path, destination) || AllArtifacts(session).Any(a => SamePath(a.Path, destination) ||
            session.GetFiles(a.Id).Any(f => SamePath(f.Path, destination)) ||
            session.GetClipboardPackets(a.Id).Any(p => p.FilePaths.Any(pth => SamePath(pth, destination)))))
            throw new InvalidOperationException("Không được ghi đè source hoặc đường dẫn artifact đã đăng ký/chia sẻ.");
        if (session.GetJobs().Any(j => j.IsActive && (j.OwnedPaths ?? []).Any(p => SamePath(p, destination))))
            throw new InvalidOperationException("Đích đang được một tác vụ sử dụng.");
    }

    internal static IReadOnlyList<MediaArtifact> AllArtifacts(IArtifactStoreSession session)
    {
        var result = new List<MediaArtifact>();
        for (var offset = 0; ; offset += 100)
        {
            var page = session.ListArtifacts(offset);
            result.AddRange(page);
            if (page.Count < 100) return result;
        }
    }
    private static MediaArtifact Find(IArtifactStoreSession s, string id) => s.FindArtifact(id) ?? throw new KeyNotFoundException(id);
    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
}
