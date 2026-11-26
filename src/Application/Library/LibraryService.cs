using System.Globalization;
using NeveMedia.Domain;

namespace NeveMedia.Application.Library;

public enum LibraryTab { All, Saved, Temporary, Opened }
public sealed record LibraryCursor(DateTimeOffset Time, string Id);
public sealed record LibraryRow(MediaArtifact Artifact, DateTimeOffset Time, bool Missing)
{
    public bool Available => !Missing && Artifact.State == ArtifactState.Ready && Artifact.IntegrityStatus == IntegrityStatus.Verified;
    public bool Temporary => Artifact.Ownership == ArtifactOwnership.ManagedTemporary;
    public string Status => Missing ? "Thiếu file" : Artifact.Ownership switch
    { ArtifactOwnership.UserSaved => "Đã lưu", ArtifactOwnership.ImportedReference => "Đã mở", _ => "Bản tạm" };
    public string Expiry(DateTimeOffset now)
    {
        if (!Temporary || Artifact.RetainUntilUtc is not { } until) return "—";
        var left = until - now;
        return left <= TimeSpan.Zero ? "Đã hết hạn" : left.TotalHours >= 24 ? $"còn {(int)Math.Ceiling(left.TotalDays)} ngày" :
            left.TotalHours >= 1 ? $"còn {(int)Math.Ceiling(left.TotalHours)} giờ" : $"còn {Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} phút";
    }
}
public sealed record LibraryPage(IReadOnlyList<LibraryRow> Rows, int All, int Saved, int Temporary, int Opened,
    int Matching, LibraryCursor? Next, int CleanupCount, long CleanupBytes);
public interface ILibraryFiles { bool Exists(string path); long Length(string path); }
public interface ILibraryRecycleBin { Task RecycleAsync(string path, CancellationToken cancellationToken = default); }

/// <summary>Bounded scans of the A1 store. No library-wide artifact collection or WPF dependency.
/// ListArtifacts orders by ID, so each query retains only the newest 51 matching rows.
/// Hidden records remain available to A1 leases/recovery; hiding never means deleting a file.</summary>
public sealed class LibraryService(IArtifactStore store, IClock clock, ILibraryFiles files)
{
    public const int PageSize = 50;
    private static string Hidden(string id) => "library.hidden." + id;
    private static string Opened(string id) => "library.opened." + id;
    private static readonly IComparer<LibraryRow> Newest = Comparer<LibraryRow>.Create((a, b) =>
    {
        int time = b.Time.CompareTo(a.Time);
        return time != 0 ? time : string.CompareOrdinal(b.Artifact.Id, a.Artifact.Id);
    });

    public Task<LibraryPage> QueryAsync(LibraryTab tab = LibraryTab.All, string? search = null,
        LibraryCursor? after = null, CancellationToken cancellationToken = default) => store.ExecuteAsync(s =>
    {
        if (!Enum.IsDefined(tab)) throw new ArgumentOutOfRangeException(nameof(tab));
        var top = new SortedSet<LibraryRow>(Newest);
        int all = 0, saved = 0, temporary = 0, opened = 0, matching = 0, cleanupCount = 0;
        long cleanupBytes = 0;
        string term = search?.Trim() ?? "";
        foreach (var original in Scan(s, cancellationToken))
        {
            if (original.State == ArtifactState.Deleted) continue;
            var a = Reconcile(s, original);
            // Cleanup is independent of tab/search and matches CleanupCoordinator.PreviewAsync.
            if (a.Ownership == ArtifactOwnership.ManagedTemporary &&
                a.State is ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Expiring or ArtifactState.DeletePending)
            { cleanupCount++; cleanupBytes += a.Bytes; }
            if (s.GetSetting(Hidden(a.Id)) == "1") continue;
            all++;
            switch (a.Ownership)
            {
                case ArtifactOwnership.UserSaved: saved++; break;
                case ArtifactOwnership.ManagedTemporary: temporary++; break;
                case ArtifactOwnership.ImportedReference: opened++; break;
            }
            if (!InTab(a.Ownership, tab) || !Path.GetFileName(a.Path).Contains(term, StringComparison.CurrentCultureIgnoreCase)) continue;
            matching++;
            var time = DateTimeOffset.TryParse(s.GetSetting(Opened(a.Id)), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                ? last : a.CreatedUtc;
            if (after is not null && (time > after.Time || time == after.Time && string.CompareOrdinal(a.Id, after.Id) >= 0)) continue;
            top.Add(new(a, time, a.State == ArtifactState.Missing || !files.Exists(a.Path)));
            if (top.Count > PageSize + 1) top.Remove(top.Max!);
        }
        var rows = top.Take(PageSize).ToArray();
        LibraryCursor? next = top.Count > PageSize ? new(rows[^1].Time, rows[^1].Artifact.Id) : null;
        return Task.FromResult(new LibraryPage(rows, all, saved, temporary, opened, matching, next, cleanupCount, cleanupBytes));
    }, cancellationToken);

    public static bool InTab(ArtifactOwnership ownership, LibraryTab tab) => tab == LibraryTab.All || (ownership, tab) switch
    {
        (ArtifactOwnership.UserSaved, LibraryTab.Saved) => true,
        (ArtifactOwnership.ManagedTemporary, LibraryTab.Temporary) => true,
        (ArtifactOwnership.ImportedReference, LibraryTab.Opened) => true,
        _ => false
    };

    public Task RemoveFromListAsync(string id, CancellationToken cancellationToken = default) => store.ExecuteAsync(s =>
    {
        var a = Find(s, id);
        if (a.Ownership == ArtifactOwnership.ManagedTemporary && a.State != ArtifactState.Missing)
            throw new InvalidOperationException("Bản tạm phải được xóa qua DeleteTemporary để tôn trọng lease và clipboard.");
        s.SetSetting(Hidden(id), "1");
        return Task.FromResult(true);
    }, cancellationToken);

    public Task<MediaArtifact> GetAvailableAsync(string id, CancellationToken cancellationToken = default) => store.ExecuteAsync(s =>
    {
        var a = Reconcile(s, Find(s, id));
        a.EnsureReady();
        if (!files.Exists(a.Path)) throw new FileNotFoundException("Thiếu file.", a.Path);
        return Task.FromResult(a);
    }, cancellationToken);

    /// <summary>Called only after the player successfully opens a file, never copies the input.
    /// Existing managed/saved artifacts keep ownership. An import is unique by normalized Windows path.</summary>
    public Task<MediaArtifact> RecordOpenedAsync(string path, long durationUs = 0, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(s =>
        {
            path = Path.GetFullPath(path);
            if (!files.Exists(path)) throw new FileNotFoundException("Thiếu file.", path);
            MediaArtifact? existing = null;
            foreach (var a in Scan(s, cancellationToken))
            {
                if (string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    if (a.Ownership != ArtifactOwnership.ImportedReference) return Task.FromResult(a);
                    if (a.State != ArtifactState.Deleted) { existing = a; break; }
                }
                if (s.GetFiles(a.Id).Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Không đăng ký file phụ của artifact như file ngoài.");
            }
            if (existing is null)
            {
                existing = new MediaArtifact(EntityId.New(), 1, path, ArtifactOwnership.ImportedReference, clock.UtcNow, ArtifactState.Ready)
                {
                    Kind = ArtifactKind.Video, Bytes = files.Length(path), DurationUs = Math.Max(0, durationUs),
                    IntegrityStatus = IntegrityStatus.Verified
                };
                s.SaveArtifact(existing);
            }
            else if (existing.State == ArtifactState.Missing)
            {
                // Successful decoding is the validation boundary; restore using A1's permitted transitions.
                existing = existing.TransitionTo(ArtifactState.Recoverable); s.SaveArtifact(existing);
                existing = existing.TransitionTo(ArtifactState.Finalizing); s.SaveArtifact(existing);
                existing = existing.TransitionTo(ArtifactState.Ready); s.SaveArtifact(existing);
            }
            s.SetSetting(Hidden(existing.Id), "0");
            s.SetSetting(Opened(existing.Id), clock.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            return Task.FromResult(existing);
        }, cancellationToken);

    /// <summary>Separate explicit confirmation. Never uses the temporary-file cleanup deletion path.
    /// Coordinator serialization prevents concurrent app lease acquisition between preflight and recycling.</summary>
    public Task RecycleAsync(string id, bool confirmed, ILibraryRecycleBin recycle, IClipboardState clipboard,
        CancellationToken cancellationToken = default) => store.ExecuteAsync(async s =>
    {
        if (!confirmed) throw new InvalidOperationException("Cần xác nhận riêng trước khi chuyển file vào Thùng rác.");
        var a = Find(s, id);
        if (a.Ownership == ArtifactOwnership.ManagedTemporary) throw new InvalidOperationException("Bản tạm dùng DeleteTemporary.");
        if (a.State is not (ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Missing))
            throw new InvalidOperationException("File đang được xử lý hoặc đang xóa.");
        // Check every alias without collecting the whole library.
        foreach (var other in Scan(s, cancellationToken))
        {
            if (other.State == ArtifactState.Deleted || !s.GetFiles(other.Id).Any(f => string.Equals(f.Path, a.Path, StringComparison.OrdinalIgnoreCase))) continue;
            if (s.GetLeases(other.Id).Count > 0 || s.GetJobs().Any(j => j.IsActive &&
                (j.OutputId == other.Id || j.InputIds.Contains(other.Id) || (j.OwnedPaths ?? []).Contains(a.Path, StringComparer.OrdinalIgnoreCase))))
                throw new InvalidOperationException("Hoãn xóa: file đang có lease hoặc tác vụ sử dụng.");
            // An unexpired sharing promise survives clipboard replacement.
            if (other.HasBeenShared && other.RetainUntilUtc > clock.UtcNow)
                throw new InvalidOperationException("Hoãn xóa: file còn trong thời hạn đã cấp khi chia sẻ.");
        }
        var result = await clipboard.PrepareForDeletionAsync([a.Path], [], cancellationToken).ConfigureAwait(false);
        // No clipboard packet is revoked here; conservatively defer any referenced path.
        if (result is ClipboardCleanupResult.Busy or ClipboardCleanupResult.ForeignReference)
            throw new InvalidOperationException("Hoãn xóa: clipboard đang bận hoặc còn tham chiếu file.");
        if (files.Exists(a.Path)) await recycle.RecycleAsync(a.Path, cancellationToken).ConfigureAwait(false);
        if (StateTransitions.CanTransition(a.State, ArtifactState.Missing)) s.SaveArtifact(a.TransitionTo(ArtifactState.Missing));
        s.SetSetting(Hidden(id), "1");
        return true;
    }, cancellationToken);

    private MediaArtifact Reconcile(IArtifactStoreSession s, MediaArtifact a)
    {
        // Writing/finalizing may not have published their primary path yet. A1 owns those transitions.
        if (a.State is ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Expiring && !files.Exists(a.Path))
        { a = a.TransitionTo(ArtifactState.Missing); s.SaveArtifact(a); }
        return a;
    }
    private static MediaArtifact Find(IArtifactStoreSession s, string id) => s.FindArtifact(id) ?? throw new KeyNotFoundException(id);
    private static IEnumerable<MediaArtifact> Scan(IArtifactStoreSession s, CancellationToken token)
    {
        for (int offset = 0; ; offset += PageSize)
        {
            token.ThrowIfCancellationRequested();
            var batch = s.ListArtifacts(offset, PageSize);
            foreach (var a in batch) { token.ThrowIfCancellationRequested(); yield return a; }
            if (batch.Count < PageSize) yield break;
        }
    }
}
