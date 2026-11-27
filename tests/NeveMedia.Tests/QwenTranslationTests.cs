using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;
using Cue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Tests;

public class QwenTranslationTests
{
    [Fact] public void Manifest_pins_all_six_qwen_files_and_the_exact_descriptor()
    {
        var qwen = Assert.Single(ModelManifest.LoadDefault().Models, m => m.Descriptor.Id == ModelManifest.TranslatorQwen);
        Assert.Equal(new ModelDescriptor("qwen3-4b-instruct-2507-ct2-int8", "Qwen3-4B-Instruct-2507 CT2 int8 (dịch chất lượng cao)",
            ModelKind.Translation, "jncraton/Qwen3-4B-Instruct-2507-ct2-int8", "ab26c167dd687295980bbfc9f6b696f455b794c4",
            4050000000, 4043029177, "apache-2.0", "en, zh -> vi (offline, file có sẵn)",
            "Dịch local chất lượng cao cho file có sẵn; cần ~4,5 GB VRAM, chạy sau nhận dạng"), qwen.Descriptor);
        Assert.Equal(new ModelFile[]
        {
            new("config.json", 147, "3361b85af004d8990d67a351aded9c60c3ef30bcd386a809b0c1dd80f93198ef"),
            new("generation_config.json", 238, "835fffe355c9438e7a25be099b3fccaa98350b83451f9fd2d99512e74f1ade48"),
            new("model.bin", 4027735607, "4307805dc2a0f2b7a10e2d514e4627db153924ad2d4a808dc9a3ea593c1d2083"),
            new("tokenizer.json", 11422654, "aeb13307a71acd8fe81861d94ad54ab689df773318809eed3cbe794b4492dae4"),
            new("tokenizer_config.json", 9377, "a62ff0a2472a0fa1b8eaabcb57c59b58afa42a22831dc141400b6e0cf2b65ce3"),
            new("vocabulary.json", 3861154, "bc2e9b64c2cacad6982f9fe1a13f947e145889d19119ad0ccd3f72e809cedd10")
        }, qwen.Files);
    }

    [Theory] [InlineData(true, "cuda", "int8_float16")] [InlineData(false, "cpu", "int8")]
    public async Task Qwen_spec_uses_runtime_cuda_independently_of_asr_profile(bool cuda, string device, string compute)
    {
        using var f = new AiServiceFixture(); f.Probe.Status = f.Probe.Status with { CudaAvailable = cuda };
        f.Models.Items.RemoveAll(m => m.Descriptor.Id == ModelManifest.Translator);
        var source = await f.Storage.Artifact(expired: false);
        var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: TranslationEngines.Qwen));
        Assert.True(result.Succeeded, result.Error);
        var translator = Assert.Single(f.Client.Commands, c => c.Type == "LoadModels").Payload.GetProperty("translator");
        Assert.Equal(ModelManifest.TranslatorQwen, translator.GetProperty("id").GetString());
        Assert.Equal("test-model/" + ModelManifest.TranslatorQwen, translator.GetProperty("path").GetString());
        Assert.Equal("qwen", translator.GetProperty("kind").GetString());
        Assert.Equal(device, translator.GetProperty("device").GetString()); Assert.Equal(compute, translator.GetProperty("computeType").GetString());
    }

    [Fact] public async Task Nllb_spec_keeps_cpu_int8_and_adds_explicit_kind()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        Assert.True((await f.Generate(source)).Succeeded);
        var translator = Assert.Single(f.Client.Commands, c => c.Type == "LoadModels").Payload.GetProperty("translator");
        Assert.Equal(ModelManifest.Translator, translator.GetProperty("id").GetString());
        Assert.Equal("nllb", translator.GetProperty("kind").GetString()); Assert.Equal("cpu", translator.GetProperty("device").GetString());
        Assert.Equal("int8", translator.GetProperty("computeType").GetString());
    }

    [Fact] public async Task Missing_qwen_has_specific_install_guidance_and_never_loads_or_downloads()
    {
        using var f = new AiServiceFixture(); f.Models.Items.RemoveAll(m => m.Descriptor.Id == ModelManifest.TranslatorQwen);
        var source = await f.Storage.Artifact(expired: false);
        var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: TranslationEngines.Qwen));
        Assert.False(result.Succeeded); Assert.Contains("Chưa cài model dịch Qwen3-4B", result.Error);
        Assert.Contains("Mở Cài đặt > Model & Tài nguyên", result.Error); Assert.Empty(f.Client.Commands);
    }

    [Theory] [InlineData("google-nmt")] [InlineData("gemini-flash-lite")]
    public async Task Cloud_engine_for_file_is_rejected_with_host_guidance(string engine)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: engine));
        Assert.False(result.Succeeded); Assert.Contains("Engine cloud xử lý ở bước host sau, chưa hỗ trợ cho job file", result.Error);
        Assert.Contains("ArgumentException", result.Error); Assert.Empty(f.Client.Commands);
    }

    [Fact] public async Task Unknown_engine_is_rejected_without_worker_commands()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        Assert.False((await f.Service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: "unknown"))).Succeeded);
        Assert.Empty(f.Client.Commands);
    }

    [Fact] public async Task Transcript_only_needs_no_qwen_model_and_sends_no_translator()
    {
        using var f = new AiServiceFixture(); f.Models.Items.RemoveAll(m => m.Descriptor.Kind == ModelKind.Translation);
        var source = await f.Storage.Artifact(expired: false);
        Assert.True((await f.Service.GenerateAsync(new(source.Id, "en", null, "cpu", TranslationEngine: TranslationEngines.Qwen))).Succeeded);
        Assert.Equal(JsonValueKind.Null, Assert.Single(f.Client.Commands, c => c.Type == "LoadModels").Payload.GetProperty("translator").ValueKind);
    }

    private static Cue Pending(string id = "one", long start = 0) => AiServiceFixture.Cue(id, start, start + 1_000_000, translation: null)
        with { Status = SubtitleCueStatus.TranslationPending };

    [Fact] public async Task Revision_two_is_streamed_even_before_last_emitted_time_and_replaces_revision_one_in_output()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!;
        Cue first = Pending(), second = Pending("two", 2_000_000);
        var translated = first with { Revision = 2, Status = SubtitleCueStatus.Final, TranslatedText = "Neve 2026 tiếng Việt" };
        f.Client.Handle = (type, p, events, ct) =>
        {
            if (type != "TranscribeFile") return original(type, p, events, ct);
            foreach (var cue in new[] { first, second, translated, translated, first }) AiServiceFixture.Emit(events, p, cue);
            return Task.FromResult(AiFakeClient.Reply("JobDone", new { }));
        };
        var streamed = new List<Cue>();
        var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: TranslationEngines.Qwen),
            cues: new AiProgress<Cue>(streamed.Add));
        Assert.True(result.Succeeded, result.Error); Assert.Equal(3, streamed.Count); Assert.Equal(translated, streamed[2]);
        var saved = await f.Service.LoadCuesAsync(result.CuesArtifactId!);
        Assert.Equal(2, saved.Count); Assert.Equal(translated, saved[0]); Assert.Equal(second, saved[1]);
    }

    [Fact] public async Task Deferred_qwen_oom_keeps_original_cues_publishes_partial_and_succeeds_without_asr_retry()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!;
        f.Client.Handle = (type, p, events, ct) =>
        {
            if (type != "TranscribeFile") return original(type, p, events, ct);
            AiServiceFixture.Emit(events, p, Pending()); AiServiceFixture.Emit(events, p, Pending("two", 2_000_000));
            throw new AiWorkerException("OutOfMemory", "private worker detail");
        };
        var service = f.Service; var warnings = new List<string>(); service.Warning += warnings.Add;
        var result = await service.GenerateAsync(new(source.Id, "en", "vi", "balanced", TranslationEngine: TranslationEngines.Qwen));
        const string expected = "Không đủ VRAM để dịch bằng Qwen; đã giữ phụ đề gốc. Thử NLLB hoặc đóng ứng dụng nặng.";
        Assert.True(result.Succeeded, result.Error); Assert.Equal(expected, Assert.Single(warnings)); Assert.Equal(expected, result.Error);
        Assert.Equal(2, result.CueCount); Assert.Single(f.Client.Commands, c => c.Type == "TranscribeFile");
        Assert.Single(f.Client.Commands, c => c.Type == "LoadModels");
        var saved = await service.LoadCuesAsync(result.CuesArtifactId!);
        Assert.All(saved, c => { Assert.Equal(1, c.Revision); Assert.Null(c.TranslatedText); Assert.Equal(SubtitleCueStatus.TranslationPending, c.Status); });
        var artifact = await f.Storage.Get(result.CuesArtifactId!);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(artifact.Path)); Assert.True(json.RootElement.GetProperty("partial").GetBoolean());
        Assert.Equal(JobState.Succeeded, Assert.Single(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs()))).State);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("storage.jobReservations.v1"))));
        Assert.DoesNotContain("private worker detail", result.Error);
    }

    [Fact] public async Task Oom_during_initial_load_still_uses_existing_profile_fallback()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!;
        int loads = 0;
        f.Client.Handle = (type, p, events, ct) =>
        {
            if (type == "LoadModels" && ++loads == 1) throw new AiWorkerException("OutOfMemory", "private detail");
            return original(type, p, events, ct);
        };
        var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", "balanced", TranslationEngine: TranslationEngines.Qwen));
        Assert.True(result.Succeeded, result.Error); Assert.Equal(2, loads); Assert.Null(result.Error);
        Assert.Single(f.Client.Commands, c => c.Type == "UnloadModels");
    }

    [Fact] public async Task Qwen_cancellation_during_phase_two_keeps_pending_and_translated_revisions()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!;
        using var cancel = new CancellationTokenSource();
        f.Client.Handle = (type, p, events, ct) =>
        {
            if (type != "TranscribeFile") return original(type, p, events, ct);
            AiServiceFixture.Emit(events, p, Pending()); AiServiceFixture.Emit(events, p, Pending("two", 2_000_000));
            AiServiceFixture.Emit(events, p, Pending() with { Revision = 2, Status = SubtitleCueStatus.Final, TranslatedText = "Neve 2026 tiếng Việt" });
            cancel.Cancel(); ct.ThrowIfCancellationRequested(); throw new InvalidOperationException();
        };
        var service = f.Service;
        var result = await service.GenerateAsync(new(source.Id, "en", "vi", "cpu", TranslationEngine: TranslationEngines.Qwen), cancellationToken: cancel.Token);
        Assert.False(result.Succeeded); var saved = await service.LoadCuesAsync(result.CuesArtifactId!);
        Assert.Equal(2, saved.Count); Assert.Equal(2, saved[0].Revision); Assert.Equal(SubtitleCueStatus.TranslationPending, saved[1].Status);
    }
}
