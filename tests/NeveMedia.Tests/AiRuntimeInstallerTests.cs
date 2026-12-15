using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

/// <summary>
/// The Models page used to say "open Settings > Model &amp; Tài nguyên to install the runtime" while that page had no such button, so a machine
/// without the AI venv could never download a model. The installer now does what Install-AiRuntime.ps1 did, from a button.
/// </summary>
public sealed class AiRuntimeInstallerTests
{
    private sealed class ScriptedRunner : IAiCommandRunner
    {
        public readonly List<(string File, string[] Args)> Calls = [];
        public Func<string, string[], (int Exit, string[] Lines)> Respond = (_, _) => (0, []);
        public Task<int>? Block;
        public async Task<int> RunAsync(string file, IReadOnlyList<string> arguments, string workingDirectory, Action<string> onLine, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var args = arguments.ToArray(); lock (Calls) Calls.Add((file, args));
            if (Block is not null) await Block;
            var (exit, lines) = Respond(file, args);
            foreach (string line in lines) onLine(line);
            return exit;
        }
    }

    private sealed class Rig : IDisposable
    {
        public readonly AiTemp Temp = new();
        public readonly ScriptedRunner Runner = new();
        public readonly string BasePython, Requirements;
        public Rig()
        {
            string worker = Path.Combine(Temp.Root, "workers", "ai");
            Directory.CreateDirectory(Path.Combine(worker, "neve_ai")); File.WriteAllText(Path.Combine(worker, "neve_ai", "__main__.py"), "");
            Requirements = Path.Combine(worker, "requirements.txt"); File.WriteAllText(Requirements, "jinja2==3.1.6\n");
            BasePython = Path.Combine(Temp.Root, "Python312", "python.exe"); Directory.CreateDirectory(Path.GetDirectoryName(BasePython)!); File.WriteAllText(BasePython, "");
            Runner.Respond = (file, args) =>
            {
                if (args.Length >= 2 && args[0] == "-m" && args[1] == "venv")
                {
                    string scripts = Path.Combine(args[2], "Scripts"); Directory.CreateDirectory(scripts); File.WriteAllText(Path.Combine(scripts, "python.exe"), "");
                    return (0, []);
                }
                if (args.Length >= 2 && args[0] == "-c" && args[1].Contains("sys.version_info")) return (0, ["3.12"]);
                return (0, []);
            };
        }
        public string VenvPython => Path.Combine(Temp.Root, "NeveMedia", "Runtimes", "ai", "Scripts", "python.exe");
        public AiRuntimeInstaller Installer(IAiWorkerClient? client = null, IReadOnlyList<string>? candidates = null) =>
            new(client, new AiRuntimeLocator(Temp.Root, Temp.Root, _ => null, Temp.Root), Runner, Temp.Root, candidates ?? [BasePython], ["jinja2"]);
        public void Dispose() => Temp.Dispose();
    }

    [Fact]
    public async Task Creates_the_venv_installs_the_pinned_requirements_and_verifies_the_imports_in_order()
    {
        using var rig = new Rig(); var progress = new List<string>();
        var result = await rig.Installer().InstallAsync(new AiProgress<string>(progress.Add));
        Assert.True(result.Succeeded, result.Message); Assert.Contains("Đã cài runtime AI", result.Message);
        Assert.True(File.Exists(rig.VenvPython));
        var calls = rig.Runner.Calls;
        Assert.Equal(5, calls.Count);
        Assert.Equal(rig.BasePython, calls[0].File); Assert.Contains("sys.version_info", calls[0].Args[1]);                 // is it 3.12 with venv?
        Assert.Equal(["-m", "venv", Path.GetDirectoryName(Path.GetDirectoryName(rig.VenvPython))!], calls[1].Args);          // venv in NeveMedia\Runtimes\ai
        Assert.Equal(rig.VenvPython, calls[2].File); Assert.Equal(["-m", "pip", "install", "--upgrade", "pip", "--progress-bar", "off"], calls[2].Args);
        Assert.Equal(["-m", "pip", "install", "-r", rig.Requirements, "--progress-bar", "off"], calls[3].Args);              // the SHIPPED pins
        Assert.Equal(["-c", "import jinja2; print('OK')"], calls[4].Args);
        Assert.Contains(progress, p => p.StartsWith("[1/4]")); Assert.Contains(progress, p => p.StartsWith("[4/4]"));
    }

    [Fact]
    public async Task An_existing_venv_is_reused_for_repair_without_looking_for_python_again()
    {
        using var rig = new Rig(); Directory.CreateDirectory(Path.GetDirectoryName(rig.VenvPython)!); File.WriteAllText(rig.VenvPython, "");
        var result = await rig.Installer(candidates: []).InstallAsync();
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(3, rig.Runner.Calls.Count); Assert.All(rig.Runner.Calls, c => Assert.Equal(rig.VenvPython, c.File));
    }

    [Fact]
    public async Task Without_python_312_it_explains_what_to_install_and_runs_nothing_else()
    {
        using var rig = new Rig();
        rig.Runner.Respond = (_, args) => args.Length >= 2 && args[0] == "-c" ? (0, ["3.11"]) : (0, []);
        var result = await rig.Installer().InstallAsync();
        Assert.False(result.Succeeded); Assert.Equal(AiRuntimeInstaller.PythonMissingMessage, result.Message);
        Assert.Contains("python.org", result.Message);
        Assert.Single(rig.Runner.Calls); Assert.False(File.Exists(rig.VenvPython));
    }

    [Fact]
    public async Task The_microsoft_store_python_alias_is_never_executed()
    {
        using var rig = new Rig(); string stub = Path.Combine(rig.Temp.Root, "Microsoft", "WindowsApps", "python.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(stub)!); File.WriteAllText(stub, "");
        var result = await rig.Installer(candidates: [stub]).InstallAsync();
        Assert.False(result.Succeeded); Assert.Empty(rig.Runner.Calls);
    }

    [Fact]
    public async Task A_failed_pip_install_reports_the_last_output_and_stops_before_verification()
    {
        using var rig = new Rig(); var inner = rig.Runner.Respond;
        rig.Runner.Respond = (file, args) => args.Contains("-r") ? (1, ["Collecting x", "ERROR: boom while downloading"]) : inner(file, args);
        var result = await rig.Installer().InstallAsync();
        Assert.False(result.Succeeded); Assert.Contains("Cài gói Python thất bại", result.Message); Assert.Contains("ERROR: boom while downloading", result.Message);
        Assert.DoesNotContain(rig.Runner.Calls, c => c.Args.Length > 0 && c.Args[0] == "-c" && c.Args[1].Contains("import jinja2"));
    }

    [Fact]
    public async Task Missing_requirements_file_is_a_clear_failure_not_a_crash()
    {
        using var rig = new Rig(); File.Delete(rig.Requirements);
        var result = await rig.Installer().InstallAsync();
        Assert.False(result.Succeeded); Assert.Contains("requirements.txt", result.Message); Assert.Empty(rig.Runner.Calls);
    }

    [Fact]
    public async Task Cancelling_before_the_first_command_throws_and_leaves_nothing_behind()
    {
        using var rig = new Rig(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Installer().InstallAsync(null, cts.Token));
        Assert.False(File.Exists(rig.VenvPython));
    }

    [Fact]
    public async Task It_refuses_while_ai_work_is_active_and_releases_the_gate_afterwards()
    {
        using var rig = new Rig(); var client = new AiFakeClient();
        using (client.Activities.TryEnter(false)!)
        {
            var busy = await rig.Installer(client).InstallAsync();
            Assert.False(busy.Succeeded); Assert.Contains("đang bận", busy.Message); Assert.Empty(rig.Runner.Calls);
        }
        var ok = await rig.Installer(client).InstallAsync();
        Assert.True(ok.Succeeded, ok.Message);
        using var again = client.Activities.TryEnterVerification();   // the installer must not keep the gate
        Assert.NotNull(again);
    }

    [Fact]
    public async Task A_second_install_while_one_is_running_is_refused()
    {
        using var rig = new Rig(); var release = new TaskCompletionSource<int>(); rig.Runner.Block = release.Task;
        var first = rig.Installer().InstallAsync();
        while (rig.Runner.Calls.Count == 0) await Task.Delay(10);
        var second = await rig.Installer().InstallAsync();
        Assert.False(second.Succeeded); Assert.Contains("Đang cài runtime AI", second.Message);
        release.SetResult(0); Assert.True((await first).Succeeded);
    }

    /// <summary>Real Python + PyPI (set NM_AI_TESTS=1). Uses a one-package requirements file so it stays small and never touches the real runtime.</summary>
    [Fact]
    public async Task Real_machine_creates_a_working_venv_when_opted_in()
    {
        if (Environment.GetEnvironmentVariable("NM_AI_TESTS") != "1") return;
        using var rig = new Rig();
        var installer = new AiRuntimeInstaller(null, new AiRuntimeLocator(rig.Temp.Root, rig.Temp.Root, _ => null, rig.Temp.Root), null, rig.Temp.Root, null, ["jinja2"]);
        var progress = new List<string>();
        var result = await installer.InstallAsync(new AiProgress<string>(progress.Add));
        Assert.True(result.Succeeded, result.Message + " | " + string.Join(" | ", progress.TakeLast(4)));
        Assert.True(File.Exists(rig.VenvPython));
    }
}
