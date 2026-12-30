using System.Collections.Concurrent;
using System.Security.Cryptography;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;
using NeveMedia.Infrastructure.Ai.Live;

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
    /// <summary>Real worker, real pipe, speech played at its own speed: every sentence arrives translated, some before it ends.</summary>
    [AiIntegrationTheory] [InlineData("en")] [InlineData("zh")]
    public async Task Real_live_session_translates_while_speech_goes_on(string language)
    {
        string? repo = FindRepo(); Assert.NotNull(repo);
        string models = Path.Combine(repo, "poc", "PoC5-AI", "models");
        var installed = new AiModels(); installed.Items.Clear();
        foreach (var model in ModelManifest.LoadDefault().Models.Where(m => m.Descriptor.Id is ModelManifest.Turbo or ModelManifest.Translator))
            installed.Items.Add(new(model.Descriptor, ModelInstallState.Installed, model.Descriptor.Kind == ModelKind.Translation ? Path.Combine(models, "nllb600m-ct2-int8")
                : Path.Combine(models, "models--" + model.Descriptor.Repository.Replace("/", "--"), "snapshots", model.Descriptor.Revision), 1, null));
        var locator = new AiRuntimeLocator(repositoryDirectory: repo);
        await using var worker = new AiWorkerHost(locator);
        await using var capture = new WavCapture(Path.Combine(repo, "poc", "PoC5-AI", "out", language + ".wav"));
        var service = new LiveSubtitleService(new AiRuntimeProbe(worker, locator), installed, worker, capture, [], new LiveKeys());
        var cues = new ConcurrentQueue<NeveMedia.Application.Ai.SubtitleCue>(); var statuses = new ConcurrentQueue<LiveStatus>();
        service.CueChanged += cues.Enqueue; service.StatusChanged += statuses.Enqueue;
        await service.StartAsync(LiveFixture.Request()).WaitAsync(TimeSpan.FromMinutes(3));
        await capture.Played.WaitAsync(TimeSpan.FromMinutes(2));
        await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
        string log = string.Join('\n', cues.Select(c => $"{c.StartUs / 1e6:F1}-{c.EndUs / 1e6:F1} [{c.Status}] {c.SourceText} => {c.TranslatedText}").Concat(statuses.Select(s => s.ToString())));
        if (Environment.GetEnvironmentVariable("NM_AI_DUMP") is { Length: > 0 } dump) File.WriteAllText(Path.Combine(dump, $"ai-live-{language}.txt"), log);
        Assert.DoesNotContain(statuses, s => s.State == "failed");
        Assert.Contains(cues, c => c.Status == SubtitleCueStatus.Partial && !string.IsNullOrWhiteSpace(c.TranslatedText));
        var finals = service.SnapshotFinalCues();
        Assert.True(finals.Count >= 2, log);
        Assert.All(finals, c => Assert.True(c.Status == SubtitleCueStatus.Final && !string.IsNullOrWhiteSpace(c.TranslatedText), log));
    }

    /// <summary>Plays a 16-bit mono WAV in 200 ms blocks at normal speed, then a second of silence.</summary>
    private sealed class WavCapture(string path) : ILiveAudioCapture
    {
        private readonly CancellationTokenSource stop = new();
        private readonly TaskCompletionSource played = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Played => played.Task;
        public event Action<LiveAudioBlock>? BlockCaptured;
        public event Action<string>? Faulted { add { } remove { } }
        public Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default) { _ = PlayAsync(); return Task.CompletedTask; }
        private async Task PlayAsync()
        {
            try
            {
                byte[] wav = File.ReadAllBytes(path); int rate = BitConverter.ToInt32(wav, 24), data = wav.AsSpan().IndexOf("data"u8) + 8;
                Assert.Equal(1, BitConverter.ToInt16(wav, 22)); Assert.Equal(16, BitConverter.ToInt16(wav, 34));
                var input = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(wav.AsSpan(data, (wav.Length - data) / 2 * 2)).ToArray();
                var pcm = new short[(int)((long)input.Length * 16000 / rate) + 16000];
                for (int i = 0; i < pcm.Length - 16000; i++)
                {
                    double at = (double)i * rate / 16000; int left = Math.Min((int)at, input.Length - 1), right = Math.Min(left + 1, input.Length - 1);
                    pcm[i] = (short)(input[left] + (input[right] - input[left]) * (at - left));
                }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int at = 0; at + 3200 <= pcm.Length; at += 3200)
                {
                    var wait = TimeSpan.FromSeconds((at + 3200) / 16000d) - clock.Elapsed;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, stop.Token);
                    BlockCaptured?.Invoke(new(at * 1_000_000L / 16000, System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan(at, 3200)).ToArray()));
                }
                played.TrySetResult();
            }
            catch (Exception e) { played.TrySetException(e); }
        }
        public Task StopAsync() { stop.Cancel(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { stop.Cancel(); return ValueTask.CompletedTask; }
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
