using System.Security.Cryptography;
using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>Explicit downloads only. Atomic install marker plus pinned file hashes are the source of installation truth.</summary>
public sealed class ModelManager : IModelManager, IModelLocation
{
    private const string Marker = "installation.json";
    private string root;
    private readonly ModelManifest manifest;
    private readonly IAiWorkerClient worker;
    private readonly IAiDiskSpace disk;
    private readonly SemaphoreSlim gate = new(1);
    public ModelManager(IAiWorkerClient worker, string? modelsRoot = null, ModelManifest? manifest = null, IAiDiskSpace? disk = null)
    {
        this.worker = worker; this.manifest = manifest ?? ModelManifest.LoadDefault(); this.disk = disk ?? new AiDiskSpace();
        root = Path.GetFullPath(modelsRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia", "Models"));
    }
    public string ModelsRoot => root;
    public async Task ChangeRootAsync(string absolutePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(absolutePath) || !Path.IsPathFullyQualified(absolutePath))
            throw new ArgumentException("Cần đường dẫn đầy đủ tới một thư mục.", nameof(absolutePath));
        string full = Path.GetFullPath(absolutePath);
        if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Không dùng thư mục gốc của ổ đĩa; hãy chọn hoặc tạo một thư mục riêng cho model.", nameof(absolutePath));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (manifest.Models.Any(model => worker.IsModelInUse(model.Descriptor.Id)))
                throw new InvalidOperationException("Một model đang được dùng; hãy chờ tác vụ AI kết thúc rồi đổi thư mục.");
            Directory.CreateDirectory(full); EnsureNoLinks(full);
            string probe = Path.Combine(full, ".nm-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x"); File.Delete(probe);          // must be writable
            root = full;
        }
        finally { gate.Release(); }
    }
    private ModelManifestEntry Find(string id) => manifest.Models.SingleOrDefault(m => m.Descriptor.Id == id) ?? throw new ArgumentException("Model không có trong manifest.", nameof(id));
    private string Target(ModelManifestEntry m) => Path.Combine(root, m.Descriptor.Id, m.Descriptor.Revision);
    private static void EnsureNoLinks(string path)
    {
        for (DirectoryInfo? d = new(Path.GetFullPath(path)); d is not null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Thư mục model chứa reparse point; từ chối ghi/xóa.");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("File model là liên kết; từ chối ghi/xóa.");
    }
    private static void DeleteOwned(string directory)
    {
        EnsureNoLinks(directory);
        if (!Directory.Exists(directory)) return;
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            EnsureNoLinks(entry);
            if (Directory.Exists(entry)) DeleteOwned(entry); else File.Delete(entry);
        }
        Directory.Delete(directory);
    }
    public async Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Listing must not wait for (or start) the AI worker: a live session holds the exclusive worker session for hours.
            // Deleting leftovers is still guarded by IsModelInUse and the install gate.
            var result = new List<ModelStatus>();
            foreach (var m in manifest.Models)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = Target(m);
                if (await InstalledAsync(m, target, cancellationToken)) result.Add(new(m.Descriptor, ModelInstallState.Installed, target, 1, null));
                else
                {
                    if (!worker.IsModelInUse(m.Descriptor.Id)) { DeleteOwned(target); DeleteOwned(target + ".installing"); }
                    result.Add(new(m.Descriptor, ModelInstallState.NotInstalled, null, null, null));
                }
            }
            return result;
        }
        finally { gate.Release(); }
    }

    public async Task InstallAsync(string modelId, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default)
    {
        var m = Find(modelId);
        await gate.WaitAsync(cancellationToken);
        string target = Target(m), staging = target + ".installing";
        try
        {
            if (await InstalledAsync(m, target, cancellationToken)) { Report(ModelInstallState.Installed, 1); return; }
            if (worker.IsModelInUse(modelId)) throw new InvalidOperationException("Model đang được worker sử dụng; hãy tắt AI rồi thử lại.");
            EnsureNoLinks(staging); EnsureNoLinks(target);
            long required = checked(m.Descriptor.InstalledBytes + 256L * 1024 * 1024);
            if (disk.FreeBytes(root) < required) throw new IOException("Không đủ chỗ cài model; cần thêm dung lượng model và 256 MiB dự trữ.");
            await worker.RunExclusiveAsync(async (session, ct) =>
            {
                if (worker.IsModelInUse(modelId)) throw new InvalidOperationException("Model đang được worker sử dụng.");
                DeleteOwned(staging); DeleteOwned(target); Directory.CreateDirectory(staging);
                Report(ModelInstallState.Downloading, 0);
                var reply = await session.CommandAsync("DownloadModel", new { jobId = modelId, modelId, repository = m.Descriptor.Repository,
                    revision = m.Descriptor.Revision, targetDir = staging, allowPatterns = m.Files.Select(f => f.Name).ToArray() }, e =>
                {
                    if (e.Type == "DownloadProgress" && e.Payload.TryGetProperty("fraction", out var f) && f.TryGetDouble(out double fraction) && double.IsFinite(fraction))
                        Report(ModelInstallState.Downloading, Math.Clamp(fraction, 0, 1));
                }, cancellationToken: ct);
                var done = reply.Read<DownloadDone>();
                if (done.ModelId != modelId || done.Files is null || done.Files.Count != m.Files.Count ||
                    done.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != done.Files.Count ||
                    m.Files.Any(f => !done.Files.Any(d => d.Name == f.Name && d.Bytes == f.Bytes && string.Equals(d.Sha256, f.Sha256, StringComparison.OrdinalIgnoreCase))))
                    throw new IOException("Danh sách file tải về không khớp manifest model đã ghim.");
                Report(ModelInstallState.Verifying, 1);
                if (!await VerifyFilesAsync(m, staging, ct)) throw new IOException("Model thiếu file hoặc sai kích thước/SHA256.");
                // A complete marker is written only after hashing every required file, then directory rename commits.
                await File.WriteAllTextAsync(Path.Combine(staging, Marker), JsonSerializer.Serialize(m, AiMessage.Json), ct);
                ct.ThrowIfCancellationRequested(); EnsureNoLinks(target); Directory.Move(staging, target);
                Report(ModelInstallState.Installed, 1);
                return true;
            }, cancellationToken);
        }
        catch (Exception e)
        {
            DeleteOwned(staging);
            progress?.Report(new(m.Descriptor, e is OperationCanceledException ? ModelInstallState.NotInstalled : ModelInstallState.Failed, null, null,
                e is OperationCanceledException ? "Đã hủy cài model." : "Cài model thất bại: kiểm tra dung lượng, file và runtime trong Cài đặt > Model & Tài nguyên."));
            throw;
        }
        finally { gate.Release(); }
        void Report(ModelInstallState state, double fraction) => progress?.Report(new(m.Descriptor, state, state == ModelInstallState.Installed ? target : null, fraction, null));
    }

    public Task<ModelIntegrity> VerifyAsync(string modelId, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        => Task.Run(() => VerifyCoreAsync(modelId, progress, cancellationToken), cancellationToken);

    private async Task<ModelIntegrity> VerifyCoreAsync(string modelId, IProgress<double>? progress, CancellationToken ct)
    {
        var model = Find(modelId);
        if (!await gate.WaitAsync(0, ct)) return new(false, [], "Đang thao tác model khác; hãy chờ hoàn tất.");
        try
        {
            // Admission is independent of the worker session: never wait for or start Python.
            using var reservation = worker.Activities.TryEnterVerification();
            if (reservation is null || worker.IsModelInUse(modelId))
                return new(false, [], "Model đang được worker sử dụng hoặc AI đang bận; hãy dừng AI rồi kiểm tra lại.");
            var failed = new List<string>();
            long processed = 0, total = model.Files.Sum(f => f.Bytes);
            byte[] buffer = new byte[1024 * 1024];
            progress?.Report(0);
            foreach (var file in model.Files)
            {
                ct.ThrowIfCancellationRequested();
                long readBytes = 0;
                try
                {
                    string path = Path.Combine(Target(model), file.Name);
                    EnsureNoLinks(path);
                    await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int count;
                    while ((count = await input.ReadAsync(buffer, ct)) != 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (worker.IsModelInUse(modelId))
                            return new(false, [], "Model đang được worker sử dụng; hãy dừng AI rồi kiểm tra lại.");
                        hash.AppendData(buffer, 0, count); readBytes += count;
                        progress?.Report(Math.Min(1, (processed + Math.Min(readBytes, file.Bytes)) / (double)total));
                    }
                    if (readBytes != file.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                        failed.Add(file.Name);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed.Add(file.Name); }
                processed += file.Bytes;
                progress?.Report(processed / (double)total);
            }
            ct.ThrowIfCancellationRequested();
            return new(failed.Count == 0, failed, failed.Count == 0 ? null :
                $"Hỏng: file {string.Join(", ", failed)} — nên Xóa rồi Tải lại.");
        }
        finally { gate.Release(); }
    }

    public async Task RemoveAsync(string modelId, CancellationToken cancellationToken = default)
    {
        var m = Find(modelId);
        if (worker.IsModelInUse(modelId)) throw new InvalidOperationException("Model đang được worker sử dụng; tắt AI và đợi worker đóng trước khi gỡ.");
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Serialize removal with a job that may have loaded the model since the initial check.
            await worker.RunExclusiveAsync((_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (worker.IsModelInUse(modelId)) throw new InvalidOperationException("Model đang được worker sử dụng.");
                DeleteOwned(Target(m)); DeleteOwned(Target(m) + ".installing");
                return Task.FromResult(true);
            }, cancellationToken);
        }
        finally { gate.Release(); }
    }

    private static async Task<bool> InstalledAsync(ModelManifestEntry m, string directory, CancellationToken ct)
    {
        EnsureNoLinks(directory);
        string marker = Path.Combine(directory, Marker);
        if (!File.Exists(marker)) return false;
        EnsureNoLinks(marker);
        try
        {
            var installed = JsonSerializer.Deserialize<ModelManifestEntry>(await File.ReadAllTextAsync(marker, ct), AiMessage.Json);
            if (installed is null || installed.Descriptor != m.Descriptor || !installed.Files.SequenceEqual(m.Files)) return false;
            // The marker is only written after a full SHA-256 pass at install time. Re-hashing several GB on every list/start
            // took minutes on slow disks (live subtitles appeared to hang), so listing only checks presence and exact size.
            return await VerifyFilesAsync(m, directory, ct, hashContents: false);
        }
        catch (JsonException) { return false; }
    }
    public static async Task<bool> VerifyFilesAsync(ModelManifestEntry model, string directory, CancellationToken ct = default,
        bool hashContents = true)
    {
        foreach (var file in model.Files)
        {
            string path = Path.Combine(directory, file.Name); EnsureNoLinks(path);
            if (!File.Exists(path) || new FileInfo(path).Length != file.Bytes) return false;
            if (!hashContents) continue;
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
    private sealed record DownloadDone(string ModelId, IReadOnlyList<ModelFile>? Files);
}
