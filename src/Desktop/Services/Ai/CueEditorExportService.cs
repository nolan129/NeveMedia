using System.IO;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Subtitle-specific save adapter. The recorder's SharingService intentionally accepts MP4 only.</summary>
public sealed class CueEditorExportService(IArtifactStore store, IArtifactLeaseManager leases, ICacheRoots roots,
    IClock clock, ProcessIdentity owner, ISaveFileDialog dialog, ISaveFileOperations files)
{
    public async Task<bool> ExportAsync(ExportedSubtitle output, CancellationToken ct = default)
    {
        var source = await store.ExecuteAsync(s => Task.FromResult(Validate(s)), ct).ConfigureAwait(false);
        var lease = await leases.AcquireAsync(source.Id, source.Revision, LeaseKind.Save, owner, cancellationToken: ct).ConfigureAwait(false);
        try
        {
            string suggested = $"Subtitles_{clock.UtcNow:yyyyMMdd-HHmmss}.{output.Format.ToLowerInvariant()}";
            var choice = await dialog.ChooseAsync(suggested, ct).ConfigureAwait(false);
            if (choice is null) return false;
            if (!Path.IsPathFullyQualified(choice.Path)) throw new ArgumentException("Chọn đường dẫn xuất tuyệt đối.");
            string destination = Path.GetFullPath(choice.Path);
            await store.ExecuteAsync(s => { ValidateDestination(s, destination); return Task.FromResult(true); }, ct).ConfigureAwait(false);
            using var staged = source.Bytes == 0 ? await EmptySaveAsync(destination, ct).ConfigureAwait(false) :
                await files.StageAsync(source, destination, ct).ConfigureAwait(false);
            await store.ExecuteAsync(s =>
            {
                Validate(s); ValidateDestination(s, destination); ct.ThrowIfCancellationRequested();
                staged.Commit(choice.OverwriteConfirmed);
                s.SaveArtifact(new MediaArtifact(EntityId.New(), 1, destination, ArtifactOwnership.UserSaved, clock.UtcNow, ArtifactState.Ready)
                { Kind = ArtifactKind.Subtitle, ParentId = source.Id, Bytes = source.Bytes, IntegrityStatus = IntegrityStatus.Verified });
                return Task.FromResult(true);
            }, ct).ConfigureAwait(false);
            return true;
        }
        finally { await leases.ReleaseAsync(lease.Id, owner).ConfigureAwait(false); }

        MediaArtifact Validate(IArtifactStoreSession session)
        {
            var artifact = session.FindArtifact(output.ArtifactId) ?? throw new KeyNotFoundException("Không tìm thấy bản xuất phụ đề.");
            artifact.EnsureReady();
            string format = output.Format.ToLowerInvariant();
            if (format is not ("srt" or "vtt" or "txt") || artifact.Kind != ArtifactKind.Subtitle || artifact.IntegrityStatus != IntegrityStatus.Verified ||
                !Path.GetExtension(artifact.Path).Equals("." + format, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFullPath(output.Path), Path.GetFullPath(artifact.Path), StringComparison.OrdinalIgnoreCase) ||
                artifact.Bytes < 0 || !File.Exists(artifact.Path) || new FileInfo(artifact.Path).Length != artifact.Bytes)
                throw new InvalidOperationException("Bản xuất phụ đề chưa được xác minh.");
            return artifact;
        }
        void ValidateDestination(IArtifactStoreSession session, string destination)
        {
            roots.EnsureSaveDestination(destination);
            if (!Path.GetExtension(destination).Equals("." + output.Format, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Đuôi file phải khớp định dạng phụ đề đã chọn.");
            for (int offset = 0; ; offset += 100)
            {
                var page = session.ListArtifacts(offset);
                if (page.Any(a => SamePath(a.Path, destination) || session.GetFiles(a.Id).Any(f => SamePath(f.Path, destination)) ||
                    session.GetClipboardPackets(a.Id).Any(p => p.FilePaths.Any(path => SamePath(path, destination)))))
                    throw new InvalidOperationException("Không ghi đè file nguồn hoặc artifact đã đăng ký / chia sẻ.");
                if (page.Count < 100) break;
            }
            if (session.GetJobs().Any(j => j.IsActive && (j.OwnedPaths ?? []).Any(p => SamePath(p, destination))))
                throw new InvalidOperationException("Đích đang được tác vụ khác sử dụng.");
        }
    }
    private static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    private async Task<IStagedSave> EmptySaveAsync(string destination, CancellationToken ct)
    {
        roots.EnsureSaveDestination(destination);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".cue-" + Guid.NewGuid().ToString("N") + ".partial");
        roots.EnsureSaveDestination(temporary);
        bool created = false;
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { created = true; await output.FlushAsync(ct).ConfigureAwait(false); output.Flush(true); }
            return new EmptyStagedSave(roots, temporary, destination);
        }
        catch { if (created) { roots.EnsureSaveDestination(temporary); File.Delete(temporary); } throw; }
    }
    private sealed class EmptyStagedSave(ICacheRoots roots, string temporary, string destination) : IStagedSave
    {
        private bool committed;
        public void Commit(bool overwriteConfirmed)
        { roots.EnsureSaveDestination(destination); File.Move(temporary, destination, overwriteConfirmed); committed = true; }
        public void Dispose() { if (!committed) { roots.EnsureSaveDestination(temporary); File.Delete(temporary); } }
    }
}
