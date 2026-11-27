using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class AiRuntimeTests
{
    private static string Python(string root, params string[] parts)
    { string path = Path.Combine(new[] { root }.Concat(parts).ToArray()); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, ""); return path; }
    private static void Worker(string root) => Python(root, "workers", "ai", "neve_ai", "__main__.py");
    [Fact] public void Environment_python_has_highest_priority()
    { using var f = new AiTemp(); string env = Python(f.Root, "env", "python.exe"); Python(f.Root, "NeveMedia", "Runtimes", "ai", "Scripts", "python.exe"); Worker(f.Root); var r = new AiRuntimeLocator(f.Root, f.Root, _ => env, f.Root).Locate(); Assert.Equal(env, r.PythonPath); Assert.Null(r.Error); }
    [Fact] public void Managed_python_precedes_dev_venv()
    { using var f = new AiTemp(); string managed = Python(f.Root, "NeveMedia", "Runtimes", "ai", "Scripts", "python.exe"); Python(f.Root, "poc", "PoC5-AI", "venv", "Scripts", "python.exe"); Assert.Equal(managed, new AiRuntimeLocator(f.Root, f.Root, _ => null, f.Root).Locate().PythonPath); }
    [Fact] public void Dev_runtime_and_worker_are_found_upward_from_app()
    { using var f = new AiTemp(); var python = Python(f.Root, "poc", "PoC5-AI", "venv", "Scripts", "python.exe"); Worker(f.Root); var r = new AiRuntimeLocator(Path.Combine(f.Root, "src", "app", "bin"), f.Root, _ => null, f.Root).Locate(); Assert.Equal(python, r.PythonPath); Assert.Equal(Path.Combine(f.Root, "workers", "ai"), r.WorkerDirectory); }
    [Fact] public void Invalid_environment_candidate_falls_back_to_valid_managed_python()
    { using var f = new AiTemp(); string managed = Python(f.Root, "NeveMedia", "Runtimes", "ai", "Scripts", "python.exe"); Assert.Equal(managed, new AiRuntimeLocator(f.Root, f.Root, _ => Path.Combine(f.Root, "missing"), f.Root).Locate().PythonPath); }
    [Fact] public async Task Missing_runtime_returns_install_guidance_without_launching()
    { using var f = new AiTemp(); var client = new AiFakeClient(); /* Isolate all ancestors from the real repository using a temp system root. */ var locator = new AiRuntimeLocator(Path.GetPathRoot(f.Root), f.Root, _ => null, Path.GetPathRoot(f.Root)); var result = await new AiRuntimeProbe(client, locator).ProbeAsync(); Assert.False(result.PythonFound); Assert.Contains("Cài đặt > Model & Tài nguyên", result.Error); Assert.Empty(client.Commands); }
    [Fact] public async Task Missing_cuda_is_explained_while_cpu_remains_available()
    { using var f = new AiTemp(); string python = Python(f.Root, "python.exe"); Worker(f.Root); var client = new AiFakeClient { Handle = (_, _, _, _) => Task.FromResult(AiFakeClient.Reply("RuntimeInfo", new { cudaAvailable = false, ctranslate2 = "4.9.1", fasterWhisper = "1.2.1" })) }; var result = await new AiRuntimeProbe(client, new(f.Root, f.Root, _ => python, f.Root)).ProbeAsync(); Assert.True(result.PythonFound); Assert.False(result.CudaAvailable); Assert.Contains("CPU", result.Error); }
    [Fact] public async Task Missing_packages_are_explained()
    { using var f = new AiTemp(); string python = Python(f.Root, "python.exe"); Worker(f.Root); var client = new AiFakeClient(); var r = await new AiRuntimeProbe(client, new(f.Root, f.Root, _ => python, f.Root)).ProbeAsync(); Assert.Contains("ctranslate2/faster-whisper", r.Error); }
}
