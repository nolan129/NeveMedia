using System.Security.Cryptography;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;
using Cue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Tests;

public class AiSubtitleServiceTests
{
    [Fact] public async Task Outputs_are_new_ready_managed_artifacts_with_parent_and_twenty_four_hour_retention()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", "balanced", true, true, true));
        Assert.True(result.Succeeded, result.Error); Assert.Equal(3, result.Files.Count);
        foreach (string id in result.Files.Select(x => x.ArtifactId).Prepend(result.CuesArtifactId!))
        { var a = await f.Storage.Get(id); Assert.Equal(source.Id, a.ParentId); Assert.Equal(ArtifactOwnership.ManagedTemporary, a.Ownership); Assert.Equal(ArtifactKind.Subtitle, a.Kind); Assert.Equal(ArtifactState.Ready, a.State); Assert.Equal(f.Storage.Clock.UtcNow.AddHours(24), a.RetainUntilUtc); Assert.NotEqual(source.Path, a.Path); Assert.True(File.Exists(a.Path)); }
        Assert.Equal(1, result.CueCount); Assert.Single(await f.Service.LoadCuesAsync(result.CuesArtifactId!));
    }
    [Theory] [InlineData(ArtifactOwnership.ManagedTemporary)] [InlineData(ArtifactOwnership.ImportedReference)] [InlineData(ArtifactOwnership.UserSaved)]
    public async Task Source_bytes_and_metadata_are_unchanged(ArtifactOwnership ownership)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(ownership: ownership, expired: false); byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(source.Path));
        Assert.True((await f.Generate(source)).Succeeded); Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(source.Path))); Assert.Equal(JsonSerializer.Serialize(source, AiMessage.Json), JsonSerializer.Serialize(await f.Storage.Get(source.Id), AiMessage.Json));
    }
    [Fact] public async Task Source_has_ai_lease_during_job_and_all_leases_are_released()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); bool observed = false; var original = f.Client.Handle!;
        f.Client.Handle = async (type, payload, events, ct) => { if (type == "TranscribeFile") { observed = true; Assert.Contains(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases(source.Id))), l => l.Kind == LeaseKind.Ai); } return await original(type, payload, events, ct); };
        Assert.True((await f.Generate(source)).Succeeded); Assert.True(observed); Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
    [Fact] public async Task Balanced_falls_back_turbo_float16_to_int8_then_small_then_cpu()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var attempts = new List<(string Id, string Device, string Compute)>(); var original = f.Client.Handle!;
        f.Client.Handle = (type, payload, events, ct) =>
        {
            if (type == "LoadModels")
            {
                var p = payload.GetProperty("asr"); attempts.Add((p.GetProperty("id").GetString()!, p.GetProperty("device").GetString()!, p.GetProperty("computeType").GetString()!));
                if (p.GetProperty("device").GetString() != "cpu") throw new AiWorkerException("OutOfMemory", "private details");
            }
            return original(type, payload, events, ct);
        };
        var warnings = new List<string>(); var service = f.Service; service.Warning += warnings.Add;
        Assert.True((await service.GenerateAsync(new(source.Id, "en", "vi", "balanced"))).Succeeded);
        Assert.Equal(new[] { (ModelManifest.Turbo, "cuda", "int8_float16"), (ModelManifest.Turbo, "cuda", "int8"), (ModelManifest.Small, "cuda", "int8_float16"), (ModelManifest.Small, "cuda", "int8"), (ModelManifest.Small, "cpu", "int8") }, attempts);
        Assert.Equal(4, warnings.Count); Assert.DoesNotContain(warnings, w => w.Contains("private details"));
    }
    [Theory] [InlineData("light", true, "small", "cuda")] [InlineData("balanced", false, "small", "cpu")] [InlineData("cpu", true, "small", "cpu")]
    public async Task Profiles_respect_runtime_capability(string profile, bool cuda, string model, string device)
    { using var f = new AiServiceFixture(); f.Probe.Status = f.Probe.Status with { CudaAvailable = cuda }; var s = await f.Storage.Artifact(expired: false); Assert.True((await f.Service.GenerateAsync(new(s.Id, "en", null, profile))).Succeeded); var a = f.Client.Commands.First(c => c.Type == "LoadModels").Payload.GetProperty("asr"); Assert.Equal(model, a.GetProperty("id").GetString()); Assert.Equal(device, a.GetProperty("device").GetString()); }
    [Theory] [InlineData(ModelManifest.Small, "cpu")] [InlineData(ModelManifest.Translator, "balanced")]
    public async Task Missing_model_returns_vietnamese_install_guidance_without_downloading(string missing, string profile)
    { using var f = new AiServiceFixture(); f.Models.Items.RemoveAll(m => m.Descriptor.Id == missing); var source = await f.Storage.Artifact(expired: false); var result = await f.Service.GenerateAsync(new(source.Id, "en", "vi", profile)); Assert.False(result.Succeeded); Assert.Contains("Cài đặt > Model & Tài nguyên", result.Error); Assert.DoesNotContain(f.Client.Commands, c => c.Type == "DownloadModel"); }
    [Fact] public async Task Missing_runtime_returns_guidance_and_never_runs_inference()
    { using var f = new AiServiceFixture(); f.Probe.Status = new(false, null, false, null, "Thiếu Python AI."); var source = await f.Storage.Artifact(expired: false); var result = await f.Generate(source); Assert.False(result.Succeeded); Assert.Contains("Cài đặt > Model & Tài nguyên", result.Error); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Quota_denial_never_starts_worker()
    { using var f = new AiServiceFixture(); f.Quota = new(100, 0); var source = await f.Storage.Artifact(expired: false); var r = await f.Generate(source); Assert.False(r.Succeeded); Assert.Contains("dung lượng", r.Error); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Disk_reserve_denial_never_starts_worker()
    { using var f = new AiServiceFixture(); f.Disk.Bytes = 16; var source = await f.Storage.Artifact(expired: false); Assert.False((await f.Generate(source)).Succeeded); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Transcription_streams_cues_in_increasing_media_time_and_preserves_text()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!;
        f.Client.Handle = (type, p, events, ct) => { if (type == "TranscribeFile") { foreach (var c in new[] { AiServiceFixture.Cue(), AiServiceFixture.Cue("b", 2_000_000, 3_000_000, "张伟 2026") }) AiServiceFixture.Emit(events, p, c); return Task.FromResult(AiFakeClient.Reply("JobDone", new { })); } return original(type, p, events, ct); };
        var cues = new List<Cue>(); var r = await f.Service.GenerateAsync(new(source.Id, "auto", "vi", "cpu"), cues: new AiProgress<Cue>(cues.Add)); Assert.True(r.Succeeded); Assert.Equal(2, cues.Count); Assert.Equal("张伟 2026", cues[1].SourceText); Assert.True(cues[1].StartUs > cues[0].StartUs);
    }
    [Fact] public async Task Duplicate_cue_revision_is_delivered_once()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!; f.Client.Handle = (t, p, e, ct) => { if (t == "TranscribeFile") AiServiceFixture.Emit(e, p, AiServiceFixture.Cue()); return original(t, p, e, ct); }; var cues = new List<Cue>(); var r = await f.Service.GenerateAsync(new(s.Id, "en", "vi", "cpu"), cues: new AiProgress<Cue>(cues.Add)); Assert.True(r.Succeeded); Assert.Single(cues); }
    [Fact] public async Task Cancellation_keeps_valid_partial_cues_and_marks_document()
    {
        using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); using var cts = new CancellationTokenSource(); var original = f.Client.Handle!;
        f.Client.Handle = (t, p, e, ct) => { if (t == "TranscribeFile") { AiServiceFixture.Emit(e, p, AiServiceFixture.Cue()); cts.Cancel(); ct.ThrowIfCancellationRequested(); } return original(t, p, e, ct); };
        var r = await f.Generate(s, cts.Token); Assert.False(r.Succeeded); Assert.Contains("một phần", r.Error); Assert.NotNull(r.CuesArtifactId); Assert.Single(await f.Service.LoadCuesAsync(r.CuesArtifactId!)); var a = await f.Storage.Get(r.CuesArtifactId!); using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(a.Path)); Assert.True(doc.RootElement.GetProperty("partial").GetBoolean()); Assert.Empty(await f.Storage.Store.ExecuteAsync(x => Task.FromResult(x.GetLeases()))); Assert.Equal(JobState.Cancelled, Assert.Single(await f.Storage.Store.ExecuteAsync(x => Task.FromResult(x.GetJobs()))).State);
    }
    [Fact] public async Task Cancellation_without_cues_creates_no_output()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); using var cts = new CancellationTokenSource(); f.Client.Handle = (_, _, _, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); throw new Exception(); }; var r = await f.Generate(s, cts.Token); Assert.False(r.Succeeded); Assert.Null(r.CuesArtifactId); Assert.Single(await f.Storage.Store.ExecuteAsync(x => Task.FromResult(x.ListArtifacts()))); }
    [Fact] public async Task Cancellation_before_start_is_a_result_not_a_crash()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var r = await f.Generate(s, new(true)); Assert.False(r.Succeeded); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Failed_job_releases_quota_reservation_and_lease()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); f.Client.Handle = (_, _, _, _) => throw new AiWorkerException("WorkerExited", "text never logged"); Assert.False((await f.Generate(s)).Succeeded); Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(x => Task.FromResult(x.GetSetting("storage.jobReservations.v1")))); Assert.Empty(await f.Storage.Store.ExecuteAsync(x => Task.FromResult(x.GetLeases()))); }
    [Fact] public async Task Success_releases_quota_reservation()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); Assert.True((await f.Generate(s)).Succeeded); Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(x => Task.FromResult(x.GetSetting("storage.jobReservations.v1")))); }
    [Fact] public async Task Edited_cues_survive_rerun_and_old_shared_artifact_is_unchanged()
    {
        using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var first = await f.Generate(s); var previous = await f.Storage.Get(first.CuesArtifactId!);
        var edit = AiServiceFixture.Cue("changed-id", text: "USER 张伟 2026") with { EditedByUser = true, Revision = 2 };
        await File.WriteAllTextAsync(previous.Path, JsonSerializer.Serialize(new SubtitleDocument(1, s.Id, false, [edit]), AiMessage.Json)); byte[] before = await File.ReadAllBytesAsync(previous.Path);
        var second = await f.Generate(s); Assert.True(second.Succeeded, second.Error); Assert.NotEqual(first.CuesArtifactId, second.CuesArtifactId); Assert.Equal("USER 张伟 2026", Assert.Single(await f.Service.LoadCuesAsync(second.CuesArtifactId!)).SourceText); Assert.Equal(before, await File.ReadAllBytesAsync(previous.Path)); Assert.NotEqual(first.Files[0].Path, second.Files[0].Path);
    }
    [Fact] public async Task Edits_made_while_worker_runs_are_reread_before_publication()
    {
        using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var first = await f.Generate(s); var previous = await f.Storage.Get(first.CuesArtifactId!); var original = f.Client.Handle!;
        f.Client.Handle = async (t, p, e, ct) => { if (t == "TranscribeFile") await File.WriteAllTextAsync(previous.Path, JsonSerializer.Serialize(new SubtitleDocument(1, s.Id, false, [AiServiceFixture.Cue(text: "late edit") with { EditedByUser = true }]), AiMessage.Json), ct); return await original(t, p, e, ct); };
        var result = await f.Generate(s); Assert.True(result.Succeeded); Assert.Equal("late edit", Assert.Single(await f.Service.LoadCuesAsync(result.CuesArtifactId!)).SourceText);
    }
    [Fact] public async Task Transcript_only_does_not_load_translator()
    { using var f = new AiServiceFixture(); f.Models.Items.RemoveAll(m => m.Descriptor.Kind == ModelKind.Translation); var s = await f.Storage.Artifact(expired: false); Assert.True((await f.Service.GenerateAsync(new(s.Id, "en", null, "cpu"))).Succeeded); Assert.Equal(JsonValueKind.Null, f.Client.Commands.First(c => c.Type == "LoadModels").Payload.GetProperty("translator").ValueKind); }
    [Fact] public async Task No_exports_still_publishes_cues_json()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var r = await f.Service.GenerateAsync(new(s.Id, "en", null, "cpu", false, false, false)); Assert.True(r.Succeeded); Assert.NotNull(r.CuesArtifactId); Assert.Empty(r.Files); }
    [Theory] [InlineData("bad", 0, 10)] [InlineData("cpu", -1, 10)] [InlineData("cpu", 10, 10)] [InlineData("cpu", 20, 10)]
    public async Task Invalid_request_never_starts_worker(string profile, long start, long end)
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var r = await f.Service.GenerateAsync(new(s.Id, "en", "vi", profile, StartUs: start, EndUs: end)); Assert.False(r.Succeeded); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Missing_source_is_a_clear_failure()
    { using var f = new AiServiceFixture(); var r = await f.Service.GenerateAsync(new(Guid.NewGuid().ToString(), "en", null, "cpu")); Assert.False(r.Succeeded); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Nonready_source_is_rejected()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(ArtifactState.Writing); Assert.False((await f.Generate(s)).Succeeded); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Malformed_worker_cue_fails_without_publishing()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!; f.Client.Handle = (t, p, e, ct) => { if (t == "TranscribeFile") AiServiceFixture.Emit(e, p, AiServiceFixture.Cue(end: -1)); return original(t, p, e, ct); }; var r = await f.Generate(s); Assert.False(r.Succeeded); Assert.Null(r.CuesArtifactId); }
    [Fact] public async Task Excessive_output_is_stopped_before_publication()
    { using var f = new AiServiceFixture(); f.Options = new() { OutputBudgetBytes = 200 }; var s = await f.Storage.Artifact(expired: false); var r = await f.Generate(s); Assert.False(r.Succeeded); Assert.Null(r.CuesArtifactId); }
    [Fact] public async Task Generic_model_load_error_from_G1_uses_next_compute_type()
    {
        using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!; int loads = 0;
        f.Client.Handle = (t, p, e, ct) => { if (t == "LoadModels" && ++loads == 1) throw new AiWorkerException("RuntimeError", "no float16"); return original(t, p, e, ct); };
        Assert.True((await f.Generate(s)).Succeeded); Assert.Equal(2, loads); Assert.Equal("int8", f.Client.Commands.Last(c => c.Type == "LoadModels").Payload.GetProperty("asr").GetProperty("computeType").GetString());
    }
    [Fact] public async Task All_load_profiles_failing_is_a_result_with_install_guidance()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!; f.Client.Handle = (t, p, e, ct) => t == "LoadModels" ? throw new AiWorkerException("OutOfMemory", "OOM") : original(t, p, e, ct); var r = await f.Generate(s); Assert.False(r.Succeeded); Assert.Contains("Cài đặt > Model & Tài nguyên", r.Error); Assert.Null(r.CuesArtifactId); }
    [Fact] public async Task Null_translation_is_preserved_as_pending()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); var original = f.Client.Handle!; f.Client.Handle = (t, p, e, ct) => { if (t == "TranscribeFile") { AiServiceFixture.Emit(e, p, AiServiceFixture.Cue(translation: null) with { Status = SubtitleCueStatus.TranslationPending }); return Task.FromResult(AiFakeClient.Reply("JobDone", new { })); } return original(t, p, e, ct); }; var r = await f.Generate(s); Assert.True(r.Succeeded); var cue = Assert.Single(await f.Service.LoadCuesAsync(r.CuesArtifactId!)); Assert.Null(cue.TranslatedText); Assert.Equal(SubtitleCueStatus.TranslationPending, cue.Status); }
    [Fact] public async Task Silence_produces_empty_subtitles_without_ghost_text()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); f.Client.Handle = (t, p, e, ct) => Task.FromResult(AiFakeClient.Reply(t == "TranscribeFile" ? "JobDone" : "ModelsLoaded", new { })); var r = await f.Generate(s); Assert.True(r.Succeeded); Assert.Equal(0, r.CueCount); Assert.Empty(await f.Service.LoadCuesAsync(r.CuesArtifactId!)); Assert.Empty(await File.ReadAllTextAsync(r.Files[0].Path)); }
    [Fact] public async Task Wrong_artifact_kind_cannot_be_loaded_as_json()
    { using var f = new AiServiceFixture(); var s = await f.Storage.Artifact(expired: false); await Assert.ThrowsAsync<ArgumentException>(() => f.Service.LoadCuesAsync(s.Id)); }
}
