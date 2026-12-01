using System.Security.Cryptography;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public sealed class AiIntegrationTheoryAttribute : TheoryAttribute
{
    public AiIntegrationTheoryAttribute()
    { if (Environment.GetEnvironmentVariable("NM_AI_TESTS") != "1") Skip = "Claude cần kiểm thật: NM_AI_TESTS=1, Python venv, worker thật và model PoC5 đã tải. Không tải model trong test."; }
}

public class AiIntegrationTests
{
    [AiIntegrationTheory] [InlineData("en")] [InlineData("zh")] [InlineData("auto")]
    public async Task Real_worker_transcribes_sample_and_translates_to_Vietnamese(string language)
    {
        string? repo = FindRepo(); Assert.NotNull(repo);
        using var storage = new StorageFixture();
        string? userFile = Environment.GetEnvironmentVariable("NM_AI_FILE");
        if (language == "auto" && (userFile is null || !File.Exists(userFile))) return;      // only with NM_AI_FILE=<wav/video>
        string original = language == "auto" ? userFile! : Path.Combine(repo, "poc", "PoC5-AI", "out", language + ".wav"); Assert.True(File.Exists(original), "Thiếu WAV PoC5: " + original);
        string clip = Path.Combine(storage.DirectoryPath, "sample-" + language + Path.GetExtension(original)); File.Copy(original, clip, false);
        byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(clip));
        var source = new MediaArtifact(EntityId.New(), 1, clip, ArtifactOwnership.ImportedReference, storage.Clock.UtcNow, ArtifactState.Ready)
        { Kind = ArtifactKind.Audio, IntegrityStatus = IntegrityStatus.Verified, Bytes = new FileInfo(clip).Length };
        await storage.Save(source);
        var catalog = ModelManifest.LoadDefault(); var installed = new AiModels(); installed.Items.Clear();
        string profile = Environment.GetEnvironmentVariable("NM_AI_PROFILE") ?? "cpu";
        string asrId = profile == "balanced" ? ModelManifest.Turbo : ModelManifest.Small;
        foreach (var model in catalog.Models.Where(m => m.Descriptor.Id == asrId || m.Descriptor.Id == ModelManifest.Translator))
        {
            string path = model.Descriptor.Kind == ModelKind.Translation ? Path.Combine(repo, "poc", "PoC5-AI", "models", "nllb600m-ct2-int8")
                : Path.Combine(repo, "poc", "PoC5-AI", "models", "models--" + model.Descriptor.Repository.Replace("/", "--"), "snapshots", model.Descriptor.Revision);
            await VerifyCachedModelAsync(model, path, Path.Combine(repo, "poc", "PoC5-AI", "models"));
            installed.Items.Add(new(model.Descriptor, ModelInstallState.Installed, path, 1, null));
        }
        var locator = new AiRuntimeLocator(repositoryDirectory: repo);
        await using var worker = new AiWorkerHost(locator);
        var quota = new QuotaPolicy();
        var service = new SubtitleService(storage.Store, storage.Leases, new(storage.Store, storage.Cleanup, quota), storage.Roots, storage.Clock,
            quota, storage.Owner, new AiRuntimeProbe(worker, locator), installed, worker);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var result = await service.GenerateAsync(new(source.Id, language, "vi", profile, true, true, true,
            TranslationEngine: TranslationEngines.Nllb), cancellationToken: timeout.Token);
        Assert.True(result.Succeeded, result.Error); var cues = await service.LoadCuesAsync(result.CuesArtifactId!); Assert.NotEmpty(cues);
        if (Environment.GetEnvironmentVariable("NM_AI_DUMP") is { Length: > 0 } dump)
            File.WriteAllLines(Path.Combine(dump, $"ai-cues-{language}-{Environment.GetEnvironmentVariable("NM_AI_PROFILE") ?? "cpu"}.txt"),
                cues.Select(c => $"{c.StartUs / 1e6:F2}-{c.EndUs / 1e6:F2} [{c.Status}] {c.SourceText} => {c.TranslatedText}"));
        Assert.All(cues, c => { Assert.True(c.EndUs > c.StartUs && c.StartUs >= 0); Assert.False(string.IsNullOrWhiteSpace(c.TranslatedText)); });
        Assert.True(cues.Zip(cues.Skip(1)).All(p => p.First.StartUs <= p.Second.StartUs));
        Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(clip)));
    }
    /// <summary>Opt-in (NM_AI_TESTS=1 and NM_AI_DOWNLOAD=1): real download of the small ASR model (~0.45 GB) into a temp root through the real worker.</summary>
    [AiIntegrationTheory] [InlineData(0)]
    public async Task Real_model_download_installs_small_model_and_verifies_hashes(int unused)
    {
        Assert.Equal(0, unused);
        if (Environment.GetEnvironmentVariable("NM_AI_DOWNLOAD") != "1") return;
        string? repo = FindRepo(); Assert.NotNull(repo);
        string root = Path.Combine(Path.GetTempPath(), "nm-model-dl-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var worker = new AiWorkerHost(new AiRuntimeLocator(repositoryDirectory: repo));
            var manager = new ModelManager(worker, root);
            var all = await manager.ListAsync();
            var small = all.Single(s => s.Descriptor.Id.Contains("small", StringComparison.OrdinalIgnoreCase) && s.Descriptor.Kind == ModelKind.Asr);
            Assert.Equal(ModelInstallState.NotInstalled, small.State);
            var states = new List<ModelStatus>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            await manager.InstallAsync(small.Descriptor.Id, new Progress<ModelStatus>(states.Add), timeout.Token);
            var after = (await manager.ListAsync()).Single(s => s.Descriptor.Id == small.Descriptor.Id);
            Assert.Equal(ModelInstallState.Installed, after.State);
            Assert.True(Directory.Exists(after.Path));
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "claude", "ff-exp", "ai-download.txt"),
                $"{DateTime.Now:HH:mm:ss} installed {small.Descriptor.Id} path={after.Path} progressEvents={states.Count}{Environment.NewLine}");
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }
    private static string? FindRepo()
    { for (DirectoryInfo? dir = new(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent) if (Directory.Exists(Path.Combine(dir.FullName, "poc", "PoC5-AI"))) return dir.FullName; return null; }

    private static async Task VerifyCachedModelAsync(ModelManifestEntry model, string path, string cacheRoot)
    {
        foreach (var expected in model.Files)
        {
            var file = new FileInfo(Path.Combine(path, expected.Name));
            // HF snapshot entries intentionally link to immutable blobs. Resolve them read-only inside this cache.
            string resolved = file.LinkTarget is null ? file.FullName : file.ResolveLinkTarget(true)!.FullName;
            Assert.StartsWith(Path.GetFullPath(cacheRoot) + Path.DirectorySeparatorChar, resolved, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(expected.Bytes, new FileInfo(resolved).Length);
            await using var stream = File.OpenRead(resolved);
            Assert.Equal(expected.Sha256.ToLowerInvariant(), Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant());
        }
    }
}
