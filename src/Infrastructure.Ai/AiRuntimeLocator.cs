using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

public sealed record AiRuntimeLocation(string? PythonPath, string? WorkerDirectory)
{
    public string? Error => PythonPath is null ? "Chưa tìm thấy Python AI. Mở Cài đặt > Model & Tài nguyên rồi bấm 'Cài / sửa runtime AI'."
        : WorkerDirectory is null ? "Thiếu workers\\ai\\neve_ai. Hãy cài lại NeveMedia (thư mục workers\\ai bị mất)." : null;
}

public sealed class AiRuntimeLocator(string? appDirectory = null, string? localAppData = null,
    Func<string, string?>? environment = null, string? repositoryDirectory = null)
{
    public AiRuntimeLocation Locate()
    {
        var roots = Ancestors(appDirectory ?? AppContext.BaseDirectory)
            .Concat(Ancestors(repositoryDirectory ?? Directory.GetCurrentDirectory())).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var candidates = new[] { (environment ?? Environment.GetEnvironmentVariable)("NM_AI_PYTHON"),
            Path.Combine(localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia", "Runtimes", "ai", "Scripts", "python.exe") }
            .Concat(roots.Select(p => Path.Combine(p, "poc", "PoC5-AI", "venv", "Scripts", "python.exe")));
        string? python = candidates.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Path.GetFullPath(p!)).FirstOrDefault(File.Exists);
        string? worker = roots.Select(p => Path.Combine(p, "workers", "ai")).FirstOrDefault(p => File.Exists(Path.Combine(p, "neve_ai", "__main__.py")));
        return new(python, worker);
    }
    private static IEnumerable<string> Ancestors(string start)
    { for (DirectoryInfo? d = new(Path.GetFullPath(start)); d is not null; d = d.Parent) yield return d.FullName; }
}

public sealed class AiRuntimeProbe(IAiWorkerClient worker, AiRuntimeLocator? locator = null) : IAiRuntimeProbe
{
    public async Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default)
    {
        var location = (locator ?? new AiRuntimeLocator()).Locate();
        if (location.Error is not null) return new(location.PythonPath is not null, location.PythonPath, false, null, location.Error);
        try
        {
            return await worker.RunExclusiveAsync(async (session, ct) =>
            {
                var reply = await session.CommandAsync("ProbeRuntime", new { }, cancellationToken: ct);
                var info = reply.Read<RuntimeInfo>();
                var missing = info.MissingPackages ?? [];
                var status = new AiRuntimeStatus(true, location.PythonPath, info.CudaAvailable, info.GpuName, null)
                {
                    MissingPackages = missing, PythonVersion = info.PythonVersion,
                    Packages = info.Packages ?? new Dictionary<string, string>(),
                    PackageRequirements = info.PackageRequirements ?? new Dictionary<string, string>(),
                    OutdatedPackages = info.OutdatedPackages ?? []
                };
                string? error = AiRuntimeHealth.PackageMessage(status) ??
                    (string.IsNullOrWhiteSpace(info.Ctranslate2) || string.IsNullOrWhiteSpace(info.FasterWhisper)
                    ? "Runtime thiếu ctranslate2/faster-whisper. Mở Cài đặt > Model & Tài nguyên để cài runtime."
                    : info.CudaAvailable ? null : "Không có CUDA khả dụng; AI dùng CPU. Kiểm tra driver/CUDA trong Cài đặt > Model & Tài nguyên.");
                return status with { Error = error };
            }, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return new(true, location.PythonPath, false, null, "Không khởi chạy được AI runtime (" + (e is AiWorkerException w ? w.Code : e.GetType().Name) + "). Mở Cài đặt > Model & Tài nguyên."); }
    }
    private sealed record RuntimeInfo(bool CudaAvailable, string? GpuName, string? Ctranslate2, string? FasterWhisper,
        string? PythonVersion, IReadOnlyList<string>? MissingPackages,
        IReadOnlyDictionary<string, string>? Packages, IReadOnlyDictionary<string, string>? PackageRequirements,
        IReadOnlyList<AiPackageMismatch>? OutdatedPackages);
}
