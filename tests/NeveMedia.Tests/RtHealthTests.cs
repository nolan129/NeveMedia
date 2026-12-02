using System.Security.Cryptography;
using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class RtHealthTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Live_start_rejects_package_health_before_worker_or_audio_capture(bool outdated)
    {
        await using var fixture = new LiveFixture();
        fixture.Probe.Status = fixture.Probe.Status with
        {
            MissingPackages = outdated ? [] : ["av"],
            PackageRequirements = new Dictionary<string, string> { ["av"] = "==16.0.1" },
            OutdatedPackages = outdated ? [new("av", "==16.0.1", "17.0.0")] : []
        };
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => fixture.Service.StartAsync(LiveFixture.Request()));
        Assert.Contains(outdated ? "av (cần ==16.0.1, đang có 17.0.0)" : "av (cần ==16.0.1, chưa cài)", error.Message);
        Assert.Contains(AiRuntimeHealth.UpdateCommand, error.Message);
        Assert.Empty(fixture.Worker.Commands); Assert.Equal(0, fixture.Capture.Starts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Probe_reads_version_health_and_accepts_old_worker(bool modern)
    {
        using var temp = new AiTemp();
        string python = Path.Combine(temp.Root, "python.exe"); File.WriteAllText(python, "");
        string worker = Path.Combine(temp.Root, "workers", "ai", "neve_ai"); Directory.CreateDirectory(worker);
        File.WriteAllText(Path.Combine(worker, "__main__.py"), "");
        object payload = modern ? new
        {
            pythonVersion = "3.12.8", cudaAvailable = true, ctranslate2 = "4.9.1", fasterWhisper = "1.2.1",
            packages = new Dictionary<string, string> { ["transformers"] = "5.0.0" },
            packageRequirements = new Dictionary<string, string> { ["transformers"] = "==5.24.1", ["jinja2"] = ">=3.1.6" },
            missingPackages = new[] { "jinja2" },
            outdatedPackages = new[] { new AiPackageMismatch("transformers", "==5.24.1", "5.0.0") }
        } : new { cudaAvailable = true, ctranslate2 = "4.9.1", fasterWhisper = "1.2.1" };
        var client = new AiFakeClient { Handle = (_, _, _, _) => Task.FromResult(AiFakeClient.Reply("RuntimeInfo", payload)) };
        var status = await new AiRuntimeProbe(client, new(temp.Root, temp.Root, _ => python, temp.Root)).ProbeAsync();
        Assert.Equal(modern, status.HasPackageIssues);
        if (modern)
        {
            Assert.Equal("5.0.0", status.Packages["transformers"]);
            Assert.Equal("==5.24.1", status.OutdatedPackages.Single().RequiredVersion);
            Assert.Contains("jinja2 (cần >=3.1.6, chưa cài)", status.Error);
            Assert.Contains("transformers (cần ==5.24.1, đang có 5.0.0)", status.Error);
            Assert.Null(AiRuntimeHealth.StartError(status, TranslationEngines.Nllb, true));
        }
        else
        {
            Assert.Null(status.Error); Assert.Empty(status.OutdatedPackages);
            Assert.Empty(status.PackageRequirements); Assert.Empty(status.Packages);
        }
    }

    [Theory]
    [InlineData("av", TranslationEngines.Nllb, false, true)]
    [InlineData("transformers", TranslationEngines.Qwen, true, true)]
    [InlineData("transformers", TranslationEngines.Nllb, true, false)]
    [InlineData("jinja2", TranslationEngines.Qwen, false, false)]
    [InlineData("nvidia-cudnn-cu12", TranslationEngines.Nllb, false, false)]
    [InlineData("sentencepiece", TranslationEngines.Nllb, true, true)]
    [InlineData("future-core", TranslationEngines.Nllb, false, true)]
    public void Version_health_blocks_only_required_engine_packages(string name, string engine, bool translate, bool blocked)
    {
        var status = new AiRuntimeStatus(true, "python", false, null, null)
        { OutdatedPackages = [new(name, ">=9.0", "1.0")] };
        var error = AiRuntimeHealth.StartError(status, engine, translate);
        Assert.Equal(blocked, error is not null);
        if (blocked) { Assert.Contains("cần >=9.0, đang có 1.0", error); Assert.Contains(AiRuntimeHealth.UpdateCommand, error); }
    }

    [Fact]
    public async Task Subtitle_service_rejects_wrong_version_before_loading_models()
    {
        using var fixture = new AiServiceFixture();
        fixture.Probe.Status = fixture.Probe.Status with { OutdatedPackages = [new("av", "==16.0.1", "17.0.0")] };
        var source = await fixture.Storage.Artifact(expired: false);
        var result = await fixture.Generate(source);
        Assert.False(result.Succeeded); Assert.Contains("av (cần ==16.0.1, đang có 17.0.0)", result.Error);
        Assert.Empty(fixture.Client.Commands);
    }

    [Fact]
    public async Task Probe_preserves_missing_packages_and_gives_exact_update_message()
    {
        using var temp = new AiTemp();
        string python = Path.Combine(temp.Root, "python.exe"); File.WriteAllText(python, "");
        string worker = Path.Combine(temp.Root, "workers", "ai", "neve_ai"); Directory.CreateDirectory(worker);
        File.WriteAllText(Path.Combine(worker, "__main__.py"), "");
        var client = new AiFakeClient { Handle = (_, _, _, _) => Task.FromResult(AiFakeClient.Reply("RuntimeInfo",
            new { pythonVersion = "3.12.8", cudaAvailable = true, gpuName = "GPU", ctranslate2 = "4.9", fasterWhisper = "1.2", packages = new { }, missingPackages = new[] { "jinja2" } })) };
        var result = await new AiRuntimeProbe(client, new(temp.Root, temp.Root, _ => python, temp.Root)).ProbeAsync();
        Assert.Equal(new[] { "jinja2" }, result.MissingPackages);
        Assert.Equal("3.12.8", result.PythonVersion);
        Assert.Equal(@"Runtime AI thiếu gói: jinja2. Chạy workers\ai\Install-AiRuntime.ps1 để cập nhật.", result.Error);
        Assert.True(result.CudaAvailable);
    }

    [Theory]
    [InlineData("jinja2", TranslationEngines.Qwen, true, true)]
    [InlineData("transformers", TranslationEngines.Qwen, true, true)]
    [InlineData("jinja2", TranslationEngines.Nllb, true, false)]
    [InlineData("jinja2", TranslationEngines.Qwen, false, false)]
    [InlineData("faster-whisper", TranslationEngines.Nllb, false, true)]
    [InlineData("ctranslate2", TranslationEngines.Qwen, true, true)]
    [InlineData("tokenizers", TranslationEngines.Nllb, true, true)]
    public void Runtime_requirements_follow_engine(string package, string engine, bool translate, bool blocked)
    {
        var status = new AiRuntimeStatus(true, "python", true, null, null) { MissingPackages = [package] };
        Assert.Equal(blocked, AiRuntimeHealth.StartError(status, engine, translate) is not null);
    }

    [Fact]
    public async Task Subtitle_service_rejects_missing_runtime_before_loading_models()
    {
        using var fixture = new AiServiceFixture();
        fixture.Probe.Status = fixture.Probe.Status with { MissingPackages = ["jinja2"] };
        var source = await fixture.Storage.Artifact(expired: false);
        var result = await fixture.Service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: TranslationEngines.Qwen));
        Assert.False(result.Succeeded);
        Assert.Contains(AiRuntimeHealth.MissingMessage(["jinja2"]), result.Error);
        Assert.Empty(fixture.Client.Commands);
    }

    private sealed class Fixture : IDisposable
    {
        public readonly AiTemp Temp = new();
        public readonly NoWorker Worker = new();
        public readonly ModelManifestEntry Entry;
        public readonly ModelManager Manager;
        public string DirectoryPath => Path.Combine(Temp.Root, Entry.Descriptor.Id, Entry.Descriptor.Revision);
        public Fixture()
        {
            byte[] bytes = new byte[3 * 1024 * 1024 + 19]; bytes[0] = 42;
            var files = new[] { new ModelFile("model.bin", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))),
                new ModelFile("config.json", 2, Convert.ToHexString(SHA256.HashData("{}"u8))) };
            Entry = new(new("small", "Test", ModelKind.Asr, "test/model", new string('a', 40), files.Sum(f => f.Bytes),
                files.Sum(f => f.Bytes), "MIT", "en", "test"), files);
            Manager = new(Worker, Temp.Root, new([Entry]));
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllBytes(Path.Combine(DirectoryPath, "model.bin"), bytes);
            File.WriteAllText(Path.Combine(DirectoryPath, "config.json"), "{}");
            File.WriteAllText(Path.Combine(DirectoryPath, "installation.json"), JsonSerializer.Serialize(Entry, AiMessage.Json));
        }
        public void Dispose() => Temp.Dispose();
    }
    private sealed class NoWorker : IAiWorkerClient
    {
        public bool InUse;
        public bool IsModelInUse(string modelId) => InUse;
        public Task<T> RunExclusiveAsync<T>(Func<IAiWorkerSession, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Verification must never enter the worker.");
    }

    [Fact]
    public async Task Full_verification_hashes_all_files_and_reports_byte_progress_without_worker()
    {
        using var fixture = new Fixture(); var values = new List<double>();
        var result = await fixture.Manager.VerifyAsync("small", new AiProgress<double>(values.Add));
        Assert.True(result.Ok); Assert.Empty(result.FailedFiles); Assert.Null(result.Error);
        Assert.Equal(0, values[0]); Assert.Equal(1, values[^1]);
        Assert.Contains(values, v => v > 0 && v < 1);
        Assert.True(values.Zip(values.Skip(1)).All(p => p.First <= p.Second));
        Assert.All(values, v => Assert.InRange(v, 0, 1));
    }

    [Fact]
    public async Task Same_size_corruption_survives_fast_list_but_full_hash_finds_every_bad_file_without_changes()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(Path.Combine(fixture.DirectoryPath, "config.json"), "[]");
        using (var stream = File.OpenWrite(Path.Combine(fixture.DirectoryPath, "model.bin"))) stream.WriteByte(99);
        Assert.Equal(ModelInstallState.Installed, Assert.Single(await fixture.Manager.ListAsync()).State);
        var result = await fixture.Manager.VerifyAsync("small");
        Assert.False(result.Ok); Assert.Equal(new[] { "model.bin", "config.json" }, result.FailedFiles);
        Assert.Contains("Xóa rồi Tải lại", result.Error);
        Assert.Equal("[]", await File.ReadAllTextAsync(Path.Combine(fixture.DirectoryPath, "config.json")));
        Assert.Equal(ModelInstallState.Installed, Assert.Single(await fixture.Manager.ListAsync()).State);
    }

    [Fact]
    public async Task Verification_refuses_loaded_model_without_reporting_progress()
    {
        using var fixture = new Fixture(); fixture.Worker.InUse = true;
        var result = await fixture.Manager.VerifyAsync("small", new AiProgress<double>(_ => Assert.Fail("Should not hash")));
        Assert.False(result.Ok); Assert.Empty(result.FailedFiles); Assert.Contains("worker sử dụng", result.Error);
    }

    [Fact]
    public async Task Cancellation_during_hash_releases_gate_and_preserves_files()
    {
        using var fixture = new Fixture(); using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Manager.VerifyAsync("small",
            new AiProgress<double>(fraction => { if (fraction > 0 && fraction < 1) cancel.Cancel(); }), cancel.Token));
        Assert.True(File.Exists(Path.Combine(fixture.DirectoryPath, "installation.json")));
        Assert.True((await fixture.Manager.VerifyAsync("small")).Ok);
    }

    [Fact]
    public async Task Verification_does_not_queue_behind_ai_and_blocks_new_jobs_during_hash()
    {
        using var fixture = new Fixture();
        var activities = ((IAiWorkerClient)fixture.Worker).Activities;
        using (activities.TryEnter(false))
        {
            var refused = await fixture.Manager.VerifyAsync("small");
            Assert.False(refused.Ok); Assert.Contains("AI đang bận", refused.Error);
        }
        bool blocked = false;
        var result = await fixture.Manager.VerifyAsync("small", new AiProgress<double>(_ =>
        {
            using var job = activities.TryEnter(false); Assert.Null(job); blocked = true;
        }));
        Assert.True(result.Ok); Assert.True(blocked);
        using var after = activities.TryEnter(false); Assert.NotNull(after);
    }

    [Fact]
    public async Task Only_one_verification_runs_and_waiting_request_is_refused()
    {
        using var fixture = new Fixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var first = fixture.Manager.VerifyAsync("small", new AiProgress<double>(fraction =>
        {
            if (fraction == 0) { entered.TrySetResult(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); }
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var second = await fixture.Manager.VerifyAsync("small");
            Assert.False(second.Ok); Assert.Contains("Đang thao tác", second.Error);
        }
        finally { release.Set(); await first; }
    }
}
