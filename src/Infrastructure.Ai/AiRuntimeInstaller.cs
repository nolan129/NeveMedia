using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>Runs one external command and streams its output lines. Kept behind an interface so the installer is testable without Python.</summary>
public interface IAiCommandRunner
{
    /// <returns>The exit code, or -1 when the program could not be started.</returns>
    Task<int> RunAsync(string file, IReadOnlyList<string> arguments, string workingDirectory, Action<string> onLine, CancellationToken cancellationToken);
}

public sealed class ProcessCommandRunner : IAiCommandRunner
{
    public async Task<int> RunAsync(string file, IReadOnlyList<string> arguments, string workingDirectory, Action<string> onLine, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["PYTHONUTF8"] = "1"; start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["PIP_DISABLE_PIP_VERSION_CHECK"] = "1"; start.Environment["PIP_NO_INPUT"] = "1";
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception error) { onLine("Không chạy được " + Path.GetFileName(file) + ": " + error.Message); return -1; }
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        // Cancel kills the whole tree (pip spawns children); a half-finished pip run is resumable by pressing the button again.
        using var registration = cancellationToken.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        process.WaitForExit();   // flushes the asynchronous output readers
        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode;
    }
}

/// <summary>
/// Sets up <c>%LOCALAPPDATA%\NeveMedia\Runtimes\ai</c>: finds a Python 3.12 already on the machine, creates the venv, installs the pinned
/// <c>workers\ai\requirements.txt</c> and verifies the imports. It reuses an existing venv (a repair/update run), never deletes anything,
/// and refuses to run while any AI work is active.
/// </summary>
public sealed class AiRuntimeInstaller(IAiWorkerClient? worker = null, AiRuntimeLocator? locator = null, IAiCommandRunner? runner = null,
    string? localAppData = null, IReadOnlyList<string>? pythonCandidates = null, IReadOnlyList<string>? verifyModules = null) : IAiRuntimeInstaller
{
    public const string PythonMissingMessage = "Chưa thấy Python 3.12 trên máy. Hãy cài Python 3.12 từ https://www.python.org/downloads/windows/ " +
        "(chọn bản 3.12.x, giữ tùy chọn py launcher), rồi bấm lại nút này.";
    private static readonly SemaphoreSlim Single = new(1, 1);
    private readonly IAiCommandRunner commands = runner ?? new ProcessCommandRunner();
    private readonly string[] modules = verifyModules is { Count: > 0 } ? [.. verifyModules] : ["faster_whisper", "ctranslate2", "jinja2"];

    public string TargetDirectory => Path.Combine(localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia", "Runtimes", "ai");

    public async Task<AiRuntimeInstallResult> InstallAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!await Single.WaitAsync(0, CancellationToken.None).ConfigureAwait(false)) return Fail("Đang cài runtime AI. Hãy chờ lần cài hiện tại xong.");
        IDisposable? gate = null;
        try
        {
            if (worker is not null)
            {
                gate = worker.Activities.TryEnterVerification();
                if (gate is null) return Fail("AI đang bận (phụ đề, dịch hoặc xác minh model). Hãy chờ xong rồi cài runtime.");
            }
            string? workerDirectory = (locator ?? new AiRuntimeLocator()).Locate().WorkerDirectory;
            string requirements = workerDirectory is null ? "" : Path.Combine(workerDirectory, "requirements.txt");
            if (workerDirectory is null || !File.Exists(requirements))
                return Fail("Thiếu workers\\ai\\requirements.txt của ứng dụng. Hãy cài lại NeveMedia rồi thử lại.");

            string target = TargetDirectory, venvPython = Path.Combine(target, "Scripts", "python.exe");
            var tail = new Queue<string>();
            void Capture(string line)
            {
                line = line.Trim(); if (line.Length == 0) return;
                lock (tail) { tail.Enqueue(line); while (tail.Count > 6) tail.Dequeue(); }
                progress?.Report(Shorten(line));
            }
            string Tail() { lock (tail) return string.Join(" | ", tail.TakeLast(3)); }

            if (!File.Exists(venvPython))
            {
                progress?.Report("[1/4] Đang tìm Python 3.12…");
                string? basePython = await FindBasePythonAsync(cancellationToken).ConfigureAwait(false);
                if (basePython is null) return Fail(PythonMissingMessage);
                progress?.Report("[1/4] Đang tạo môi trường Python…");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (await commands.RunAsync(basePython, ["-m", "venv", target], Path.GetDirectoryName(target)!, Capture, cancellationToken).ConfigureAwait(false) != 0 || !File.Exists(venvPython))
                    return Fail("Không tạo được môi trường Python tại " + target + ". " + Tail());
            }
            else progress?.Report("[1/4] Đã có môi trường Python, dùng lại để sửa/cập nhật.");

            progress?.Report("[2/4] Đang cập nhật pip…");
            if (await commands.RunAsync(venvPython, ["-m", "pip", "install", "--upgrade", "pip", "--progress-bar", "off"], target, Capture, cancellationToken).ConfigureAwait(false) != 0)
                return Fail("Không cập nhật được pip (cần Internet). " + Tail());

            progress?.Report("[3/4] Đang cài các gói Python (khoảng 2,3 GB, có thể mất vài phút)…");
            if (await commands.RunAsync(venvPython, ["-m", "pip", "install", "-r", requirements, "--progress-bar", "off"], workerDirectory, Capture, cancellationToken).ConfigureAwait(false) != 0)
                return Fail("Cài gói Python thất bại (cần Internet và đủ dung lượng đĩa; nếu báo file đang bị dùng, hãy đợi 1 phút cho AI nghỉ rồi bấm lại). " + Tail());

            progress?.Report("[4/4] Đang kiểm tra runtime…");
            string imports = string.Join(", ", modules);
            if (await commands.RunAsync(venvPython, ["-c", $"import {imports}; print('OK')"], target, Capture, cancellationToken).ConfigureAwait(false) != 0)
                return Fail("Đã cài nhưng không nạp được thư viện AI. " + Tail());
            return new(true, "Đã cài runtime AI tại " + target + ". Bấm \"Kiểm tra runtime\" để xác nhận, rồi tải model.");
        }
        finally { gate?.Dispose(); Single.Release(); }
    }

    /// <summary>The py launcher, the registry and the default install folders, in that order. Must be 3.12 with venv + ensurepip.</summary>
    internal async Task<string?> FindBasePythonAsync(CancellationToken cancellationToken)
    {
        foreach (string candidate in pythonCandidates ?? await DiscoverAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate)) continue;
            // The Microsoft Store "python.exe" alias is a stub that opens the Store instead of running Python.
            if (candidate.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue;
            var lines = new List<string>();
            int exit = await commands.RunAsync(candidate, ["-c", "import sys, venv, ensurepip; print('%d.%d' % sys.version_info[:2])"], Path.GetDirectoryName(candidate)!,
                line => { lock (lines) lines.Add(line.Trim()); }, cancellationToken).ConfigureAwait(false);
            if (exit == 0 && lines.Contains("3.12")) return candidate;
        }
        return null;
    }

    private async Task<IReadOnlyList<string>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var found = new List<string>();
        var lines = new List<string>();
        // py -3.12 prints the real interpreter path; a missing launcher simply yields no output.
        if (await commands.RunAsync("py.exe", ["-3.12", "-c", "import sys; print(sys.executable)"], Environment.CurrentDirectory,
                line => { lock (lines) lines.Add(line.Trim()); }, cancellationToken).ConfigureAwait(false) == 0)
            found.AddRange(lines.Where(l => l.EndsWith("python.exe", StringComparison.OrdinalIgnoreCase)));
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\Python\PythonCore\3.12\InstallPath");
                if (key?.GetValue("ExecutablePath") is string exe) found.Add(exe);
                if (key?.GetValue(null) is string dir) found.Add(Path.Combine(dir, "python.exe"));
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        found.Add(Path.Combine(local, "Programs", "Python", "Python312", "python.exe"));
        found.Add(Path.Combine(programs, "Python312", "python.exe"));
        found.Add(Path.Combine(programs, "Python", "Python312", "python.exe"));
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static AiRuntimeInstallResult Fail(string message) => new(false, message);
    private static string Shorten(string line) => line.Length <= 140 ? line : line[..137] + "…";
}
