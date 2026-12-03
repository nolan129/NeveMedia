using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using NeveMedia.Application;
using NeveMedia.Application.Update;

namespace NeveMedia.Infrastructure.Storage.Update;

/// <summary>Network and disk work only. The desktop owns the final activity check, helper launch and exit.</summary>
public sealed class PortableUpdateService(HttpClient http, string publicKeyPem, string currentVersion, string stagingRoot,
    Func<string, long>? freeBytes = null) : IUpdateService
{
    public string CurrentVersion { get; } = currentVersion;
    private readonly SemaphoreSlim gate = new(1, 1);
    private UpdateRelease? verifiedRelease;
    private UpdateManifest? manifest;
    private string? packagePath;
    private string? preparedPath;
    private const long ExpandedLimit = 2L * 1024 * 1024 * 1024;
    private const long StagingQuota = 4L * 1024 * 1024 * 1024;
    public async Task<UpdateRelease?> CheckAsync(string manifestUrl, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            manifest = null; verifiedRelease = null; packagePath = null;
            if (string.IsNullOrWhiteSpace(manifestUrl)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await Get(UpdateManifestVerifier.Https(manifestUrl), timeout.Token).ConfigureAwait(false);
            using var memory = new MemoryStream();
            await CopyLimited(response, memory, UpdateManifestVerifier.ManifestLimit, null, timeout.Token).ConfigureAwait(false);
            manifest = UpdateManifestVerifier.Verify(memory.ToArray(), publicKeyPem, CurrentVersion);
            if (UpdateVersion.Parse(manifest.Version).CompareTo(UpdateVersion.Parse(CurrentVersion)) == 0) return null;
            var p = manifest.Packages.Single();
            return verifiedRelease = new(manifest.Version, manifest.Notes, p.Size);
        }
        finally { gate.Release(); }
    }
    public async Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? attempt = null;
        try
        {
            if (!ReferenceEquals(release, verifiedRelease) || manifest is null)
                throw new InvalidDataException("Hãy kiểm tra và xác minh chữ ký trước khi tải cập nhật.");
            packagePath = null;
            var p = manifest.Packages.Single();
            await Task.Run(() => EnsureSpace(p.Size + ExpandedLimit), cancellationToken).ConfigureAwait(false);
            attempt = Path.Combine(Path.GetFullPath(stagingRoot), manifest.Version, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(attempt);
            RejectReparseAncestors(attempt);
            string zip = Path.Combine(attempt, "package.zip");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            using (var response = await Get(UpdateManifestVerifier.Https(p.Url), timeout.Token).ConfigureAwait(false))
            await using (var file = new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await CopyLimited(response, file, p.Size, progress, timeout.Token).ConfigureAwait(false);
            await VerifyPackage(zip, p, cancellationToken).ConfigureAwait(false);
            // Validate every archive entry before advertising an installable update.
            await Task.Run(() =>
            {
                string validation = Path.Combine(attempt, "validated");
                Extract(zip, validation, cancellationToken);
                DeleteAttempt(validation);
            }, cancellationToken).ConfigureAwait(false);
            packagePath = zip;
        }
        catch
        {
            if (attempt is not null) DeleteAttempt(attempt);
            throw;
        }
        finally { gate.Release(); }
    }
    public async Task<string> PrepareApplyAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (packagePath is null || manifest is null) throw new InvalidDataException("Chưa có bản cập nhật đã tải và xác minh.");
            if (preparedPath is not null)
            {
                await Task.Run(() => DeleteAttempt(preparedPath), cancellationToken).ConfigureAwait(false);
                preparedPath = null;
            }
            RejectReparseAncestors(packagePath);
            await VerifyPackage(packagePath, manifest.Packages.Single(), cancellationToken).ConfigureAwait(false);
            await Task.Run(() => EnsureSpace(ExpandedLimit), cancellationToken).ConfigureAwait(false);
            var prepared = Path.Combine(Path.GetDirectoryName(packagePath)!, "apply-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(prepared);
            try
            {
                await Task.Run(() => Extract(packagePath, Path.Combine(prepared, "payload"), cancellationToken), cancellationToken).ConfigureAwait(false);
                using var resource = typeof(PortableUpdateService).Assembly.GetManifestResourceStream("NeveMedia.Apply-Update.ps1")
                    ?? throw new InvalidDataException("Thiếu helper cập nhật trong ứng dụng.");
                await using var helper = new FileStream(Path.Combine(prepared, "Apply-Update.ps1"), FileMode.CreateNew);
                await resource.CopyToAsync(helper, cancellationToken).ConfigureAwait(false);
                preparedPath = prepared;
                return prepared;
            }
            catch { DeleteAttempt(prepared); throw; }
        }
        finally { gate.Release(); }
    }
    private async Task<HttpResponseMessage> Get(Uri uri, CancellationToken ct)
    {
        for (int hop = 0; hop <= 5; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("NeveMedia-Updater", CurrentVersion));
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                Uri? location = response.Headers.Location;
                response.Dispose();
                if (location is null || hop == 5) throw new HttpRequestException("Nguồn cập nhật chuyển hướng quá nhiều hoặc thiếu địa chỉ.");
                uri = UpdateManifestVerifier.Https(new Uri(uri, location).AbsoluteUri);
                continue;
            }
            if (!response.IsSuccessStatusCode)
            { var status = response.StatusCode; response.Dispose(); throw new HttpRequestException($"Máy chủ cập nhật trả lỗi HTTP {(int)status}."); }
            if (response.RequestMessage?.RequestUri is { } final) UpdateManifestVerifier.Https(final.AbsoluteUri);
            return response;
        }
        throw new HttpRequestException("Không mở được nguồn cập nhật.");
    }
    private static async Task CopyLimited(HttpResponseMessage response, Stream output, long limit, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is { } size && size > limit) throw new InvalidDataException("Dữ liệu cập nhật vượt kích thước cho phép.");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[81920]; long received = 0; var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            int n = await input.ReadAsync(buffer, ct).ConfigureAwait(false); if (n == 0) break;
            received += n;
            if (received > limit) throw new InvalidDataException("Dữ liệu cập nhật vượt kích thước cho phép.");
            await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            if (timer.ElapsedMilliseconds >= 100) { progress?.Report(new(received, limit)); timer.Restart(); }
        }
        progress?.Report(new(received, limit));
    }
    private static async Task VerifyPackage(string path, UpdatePackage p, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        if (file.Length != p.Size || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false), Convert.FromHexString(p.Sha256)))
            throw new InvalidDataException("Gói cập nhật sai kích thước hoặc SHA-256. Không cài đặt.");
    }
    private void EnsureSpace(long additional)
    {
        string root = Path.GetFullPath(stagingRoot);
        RejectReparseAncestors(root);
        long used = Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => new FileInfo(f).Length) : 0;
        var quota = new QuotaPolicy(StagingQuota, QuotaPolicy.DefaultReserveBytes);
        if (used + additional > quota.QuotaBytes || (freeBytes?.Invoke(root) ?? new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace) < additional + quota.MinimumFreeBytes)
            throw new IOException("Không đủ dung lượng cho cập nhật (quota staging 4 GB, dự phòng ổ đĩa 1 GB). Hãy dọn các lần tải cũ trong thư mục Updates rồi thử lại.");
    }
    internal static void RejectReparseAncestors(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if ((Directory.Exists(p) || File.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Không cập nhật qua thư mục hoặc tệp liên kết.");
    }
    private static void Extract(string zip, string destination, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count > 30000) throw new InvalidDataException("Gói zip có quá nhiều tệp.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(ZipArchiveEntry Entry, string Target)>(); long total = 0;
        foreach (var e in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string name = e.FullName.Replace('\\', '/');
            string[] parts = name.TrimEnd('/').Split('/');
            if (name.Length > 220 || parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ') ||
                p.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) || IsDeviceName(p)) ||
                ((e.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (e.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                !names.Add(string.Join('/', parts))) throw new InvalidDataException("Gói zip chứa đường dẫn không an toàn hoặc trùng tên.");
            total = checked(total + e.Length);
            if (total > ExpandedLimit) throw new InvalidDataException("Gói zip giải nén vượt giới hạn 2 GB.");
            string target = Path.GetFullPath(Path.Combine(destination, Path.Combine(parts)));
            if (!target.StartsWith(Path.GetFullPath(destination) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Gói zip chứa đường dẫn ra ngoài staging.");
            entries.Add((e, target));
        }
        if (!entries.Any(e => e.Entry.FullName == "NeveMedia.Desktop.exe") || !entries.Any(e => e.Entry.FullName == "Apply-Update.ps1"))
            throw new InvalidDataException("Gói portable phải chứa NeveMedia.Desktop.exe và Apply-Update.ps1 ngay tại gốc.");
        Directory.CreateDirectory(destination); RejectReparseAncestors(destination);
        foreach (var (entry, target) in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open(); using var output = new FileStream(target, FileMode.CreateNew);
            byte[] buffer = new byte[81920]; long written = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested(); int n = input.Read(buffer); if (n == 0) break;
                written += n; if (written > entry.Length) throw new InvalidDataException("Kích thước tệp zip không hợp lệ.");
                output.Write(buffer, 0, n);
            }
            if (written != entry.Length) throw new InvalidDataException("Tệp zip bị thiếu dữ liệu.");
        }
    }
    private static bool IsDeviceName(string value)
    {
        string name = value.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" || name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) && (name[3] is >= '0' and <= '9' or '¹' or '²' or '³');
    }
    private void DeleteAttempt(string path)
    {
        string full = Path.GetFullPath(path), root = Path.GetFullPath(stagingRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Từ chối xóa ngoài staging cập nhật.");
        RejectReparseAncestors(full);
        if (Directory.Exists(full)) Directory.Delete(full, true);
    }
}
