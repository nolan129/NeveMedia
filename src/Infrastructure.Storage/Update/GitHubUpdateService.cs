using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Update;

namespace NeveMedia.Infrastructure.Storage.Update;

/// <summary>Fixed public release source; downloaded executables require a signed manifest and a locked hash check.</summary>
public sealed class GitHubUpdateService(HttpClient http, string publicKeyPem, string currentVersion, string stagingRoot,
    Func<string, long>? freeBytes = null) : IUpdateService
{
    public string CurrentVersion { get; } = UpdateVersion.FromInformationalVersion(currentVersion);
    public string CheckStatus { get; private set; } = "Chưa kiểm tra cập nhật.";
    private readonly SemaphoreSlim gate = new(1, 1);
    private UpdateRelease? verifiedRelease;
    private UpdateManifest? manifest;
    private string? packagePath;
    private const long StagingQuota = 4L * 1024 * 1024 * 1024;

    public async Task<UpdateRelease?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            manifest = null; verifiedRelease = null; packagePath = null;
            using var response = await Get(new(GitHubUpdateSource.LatestUrl), true, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            { CheckStatus = "Chưa có bản phát hành."; return null; }
            using var doc = JsonDocument.Parse(await ReadLimited(response, 1024 * 1024, timeout.Token).ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            { CheckStatus = "Chưa có bản phát hành ổn định mới."; return null; }
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith('v')) throw new InvalidDataException("Tag phát hành phải có dạng v<version>.");
            string version = tag[1..];
            if (UpdateVersion.Parse(version).CompareTo(UpdateVersion.Parse(CurrentVersion)) <= 0)
            { CheckStatus = "Bạn đang dùng phiên bản mới nhất."; return null; }
            string installerName = GitHubUpdateSource.InstallerName(version);
            var assets = root.GetProperty("assets").EnumerateArray().ToArray();
            string Asset(string name)
            {
                var matches = assets.Where(a => a.GetProperty("name").GetString() == name).ToArray();
                if (matches.Length != 1) throw new InvalidDataException($"Bản phát hành thiếu hoặc trùng asset {name}.");
                string url = matches[0].GetProperty("browser_download_url").GetString() ?? "";
                UpdateManifestVerifier.ReleaseAssetUrl(url);
                if (url != GitHubUpdateSource.DownloadPrefix + tag + "/" + name)
                    throw new InvalidDataException("Địa chỉ asset không khớp tag phát hành.");
                return url;
            }
            string manifestUrl = Asset("update-manifest.json"), installerUrl = Asset(installerName);
            using var manifestResponse = await Get(new(manifestUrl), false, timeout.Token).ConfigureAwait(false);
            byte[] bytes = await ReadLimited(manifestResponse, UpdateManifestVerifier.ManifestLimit, timeout.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(publicKeyPem))
            {
                CheckStatus = "Bản này chưa cấu hình khóa phát hành";
                string notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() ?? "" : "";
                return new(version, Truncate(notes), 0, false);
            }
            var verified = UpdateManifestVerifier.Verify(bytes, publicKeyPem, CurrentVersion);
            if (verified.Version != version) throw new InvalidDataException("Phiên bản manifest không khớp tag phát hành.");
            var package = verified.Packages.Single();
            if (package.Url != installerUrl) throw new InvalidDataException("Gói trong manifest không khớp bộ cài của bản phát hành.");
            manifest = verified;
            CheckStatus = $"Có bản {version}. Chữ ký phát hành hợp lệ.";
            return verifiedRelease = new(version, verified.Notes, package.Size);
        }
        catch (JsonException ex) { throw new InvalidDataException("Dữ liệu GitHub Releases không hợp lệ.", ex); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        { throw new InvalidDataException("Dữ liệu GitHub Releases thiếu trường hoặc sai định dạng.", ex); }
        finally { gate.Release(); }
    }

    private static string Truncate(string value) => value.Length > 4000 ? value[..3999] + "…" : value;

    public async Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? attempt = null;
        try
        {
            if (!ReferenceEquals(release, verifiedRelease) || manifest is null || !release.IsVerified)
                throw new InvalidDataException("Hãy kiểm tra và xác minh chữ ký trước khi tải cập nhật.");
            packagePath = null;
            var p = manifest.Packages.Single();
            await Task.Run(() => EnsureSpace(p.Size), cancellationToken).ConfigureAwait(false);
            attempt = Path.Combine(Path.GetFullPath(stagingRoot), manifest.Version, Guid.NewGuid().ToString("N"));
            RejectReparseAncestors(attempt);
            Directory.CreateDirectory(attempt); RejectReparseAncestors(attempt);
            string installer = Path.Combine(attempt, GitHubUpdateSource.InstallerName(manifest.Version));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            using (var response = await Get(UpdateManifestVerifier.ReleaseAssetUrl(p.Url), false, timeout.Token).ConfigureAwait(false))
            await using (var file = new FileStream(installer, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await CopyLimited(response, file, p.Size, progress, timeout.Token).ConfigureAwait(false);
            await using (var file = OpenLocked(installer)) await VerifyPackage(file, p, cancellationToken).ConfigureAwait(false);
            packagePath = installer;
        }
        catch
        {
            if (attempt is not null) DeleteAttempt(attempt);
            throw;
        }
        finally { gate.Release(); }
    }

    public async Task<FileStream> OpenInstallerAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (packagePath is null || manifest is null) throw new InvalidDataException("Chưa có bộ cài đã tải và xác minh.");
            RejectReparseAncestors(packagePath);
            var file = OpenLocked(packagePath);
            try { await VerifyPackage(file, manifest.Packages.Single(), cancellationToken).ConfigureAwait(false); return file; }
            catch { await file.DisposeAsync().ConfigureAwait(false); throw; }
        }
        finally { gate.Release(); }
    }

    private static FileStream OpenLocked(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
    private async Task<HttpResponseMessage> Get(Uri uri, bool api, CancellationToken ct)
    {
        for (int hop = 0; hop <= 5; hop++)
        {
            ValidateDestination(uri, api);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("NeveMedia-Updater", CurrentVersion));
            if (api)
            {
                request.Headers.Accept.Add(new("application/vnd.github+json"));
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            }
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            try
            {
                if (response.RequestMessage?.RequestUri is { } final) ValidateDestination(final, api);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    var location = response.Headers.Location;
                    if (location is null || hop == 5) throw new HttpRequestException("Nguồn cập nhật chuyển hướng quá nhiều hoặc thiếu địa chỉ.");
                    uri = new(uri, location); response.Dispose(); continue;
                }
                if (api && response.StatusCode == HttpStatusCode.NotFound) return response;
                if ((int)response.StatusCode is 403 or 429)
                {
                    string reset = "";
                    if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values) && long.TryParse(values.FirstOrDefault(), out long seconds))
                    {
                        try { reset = $" Thử lại sau {DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime():HH:mm dd/MM/yyyy zzz}."; }
                        catch (ArgumentOutOfRangeException) { /* Ignore malformed remote timestamps. */ }
                    }
                    throw new HttpRequestException("GitHub đang giới hạn lượt truy cập hoặc từ chối yêu cầu (HTTP " + (int)response.StatusCode + ")." + reset);
                }
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Máy chủ cập nhật trả lỗi HTTP {(int)response.StatusCode}.");
                return response;
            }
            catch { response.Dispose(); throw; }
        }
        throw new HttpRequestException("Không mở được nguồn cập nhật.");
    }

    private static void ValidateDestination(Uri uri, bool api)
    {
        UpdateManifestVerifier.Https(uri.AbsoluteUri);
        bool allowed = api ? uri.AbsoluteUri == GitHubUpdateSource.LatestUrl :
            uri.AbsoluteUri.StartsWith(GitHubUpdateSource.DownloadPrefix, StringComparison.Ordinal) ||
            uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        if (!allowed || !uri.IsDefaultPort) throw new InvalidDataException("Từ chối chuyển hướng cập nhật ra ngoài GitHub.");
    }

    private static async Task<byte[]> ReadLimited(HttpResponseMessage response, long limit, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        await CopyLimited(response, memory, limit, null, ct).ConfigureAwait(false);
        return memory.ToArray();
    }
    private static async Task CopyLimited(HttpResponseMessage response, Stream output, long limit, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is { } size && size > limit) throw new InvalidDataException("Dữ liệu cập nhật vượt kích thước cho phép.");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[81920]; long received = 0; var timer = Stopwatch.StartNew();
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
    private static async Task VerifyPackage(FileStream file, UpdatePackage p, CancellationToken ct)
    {
        if (file.Length != p.Size || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false), Convert.FromHexString(p.Sha256)))
            throw new InvalidDataException("Bộ cài sai kích thước hoặc SHA-256. Không cài đặt.");
        file.Position = 0;
    }
    private void EnsureSpace(long additional)
    {
        string root = Path.GetFullPath(stagingRoot); RejectReparseAncestors(root);
        long used = Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => new FileInfo(f).Length) : 0;
        var quota = new QuotaPolicy(StagingQuota, QuotaPolicy.DefaultReserveBytes);
        if (used + additional > quota.QuotaBytes || (freeBytes?.Invoke(root) ?? new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace) < additional + quota.MinimumFreeBytes)
            throw new IOException("Không đủ dung lượng cho cập nhật (quota staging 4 GB, dự phòng ổ đĩa 1 GB). Hãy dọn các lần tải cũ trong Updates rồi thử lại.");
    }
    internal static void RejectReparseAncestors(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if (File.Exists(p) || Directory.Exists(p))
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new IOException("Không cập nhật qua thư mục hoặc tệp liên kết.");
    }
    private void DeleteAttempt(string path)
    {
        string full = Path.GetFullPath(path), root = Path.GetFullPath(stagingRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Từ chối xóa ngoài staging cập nhật.");
        RejectReparseAncestors(full);
        if (!Directory.Exists(full)) return;
        // Check the entire tree before recursive deletion; never traverse a junction supplied locally.
        foreach (string entry in Directory.EnumerateFileSystemEntries(full))
        {
            RejectReparseAncestors(entry);
            if (Directory.Exists(entry)) DeleteAttempt(entry); else File.Delete(entry);
        }
        Directory.Delete(full);
    }
    public async Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                RejectReparseAncestors(stagingRoot);
                if (!Directory.Exists(stagingRoot)) return;
                foreach (string versionDir in Directory.EnumerateDirectories(stagingRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested(); RejectReparseAncestors(versionDir);
                    bool old;
                    try { old = UpdateVersion.Parse(Path.GetFileName(versionDir)).CompareTo(UpdateVersion.Parse(CurrentVersion)) < 0; }
                    catch (InvalidDataException) { continue; }
                    foreach (string attempt in Directory.EnumerateDirectories(versionDir))
                    {
                        cancellationToken.ThrowIfCancellationRequested(); RejectReparseAncestors(attempt);
                        string marker = Path.Combine(attempt, "installer-running.pid"); RejectReparseAncestors(marker);
                        if (File.Exists(marker) && int.TryParse(File.ReadAllText(marker), out int pid))
                        {
                            // Inno Setup can hand off to a child process. Keep a fresh launch marker even
                            // after the original bootstrap PID exits; the next app may already be newer.
                            if (now - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromDays(7)) continue;
                            try { using var process = Process.GetProcessById(pid); if (!process.HasExited) continue; }
                            catch (ArgumentException) { /* The installer has exited. */ }
                        }
                        if (old || now - Directory.GetLastWriteTimeUtc(attempt) >= TimeSpan.FromDays(7)) DeleteAttempt(attempt);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
