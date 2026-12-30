using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;
using NeveMedia.Infrastructure.Ai.Live;

namespace NeveMedia.Tests;

public class LiveSubtitleServiceTests
{
    [Fact] public async Task Process_exit_during_activation_keeps_notice_when_router_cancels_startup()
    {
        await using var f = new LiveFixture();
        f.Capture.OnStart = () => { f.Capture.Fail("Ứng dụng đã đóng"); throw new OperationCanceledException(); };
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => f.Service.StartAsync(LiveFixture.Request() with { Source = LiveAudioSourceKind.Application, DeviceId = "12345" }));
        Assert.Equal("Ứng dụng đã đóng", error.Message); Assert.False(f.Service.IsRunning); Assert.False(AiActivityGate.For(f.Worker).IsBusy);
    }
    [Fact] public async Task Process_activation_failure_preserves_actionable_message_and_releases_worker()
    {
        await using var f = new LiveFixture(); f.Capture.OnStart = () => throw new IOException("Không truy cập được ứng dụng đã chọn. Kiểm tra quyền của ứng dụng.");
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => f.Service.StartAsync(LiveFixture.Request() with { Source = LiveAudioSourceKind.Application, DeviceId = "12345" }));
        Assert.Contains("Kiểm tra quyền", error.Message); Assert.False(f.Service.IsRunning);
        Assert.False(AiActivityGate.For(f.Worker).IsBusy); Assert.Contains(f.Worker.Commands, c => c.Type == "StopLive");
    }
    [Fact] public async Task Process_exit_closes_MTA1_stops_worker_releases_gate_and_keeps_the_notice()
    {
        await using var f = new LiveFixture();
        var request = LiveFixture.Request(target: null) with { Source = LiveAudioSourceKind.Application, DeviceId = "12345", IncludeMicrophone = true };
        await f.Service.StartAsync(request);
        Assert.Equal(request, f.Capture.Request);
        Assert.Null(AiActivityGate.For(f.Worker).TryEnter(false));
        f.Capture.Fail("Ứng dụng đã đóng");
        var status = await f.WaitStatus(s => s.State == "failed");
        Assert.Equal("Ứng dụng đã đóng", status.Message); Assert.False(f.Service.IsRunning);
        await f.Worker.Eof.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Contains(f.Worker.Commands, c => c.Type == "StopLive");
        Assert.Equal(1, f.Capture.Stops);
        using var file = AiActivityGate.For(f.Worker).TryEnter(false); Assert.NotNull(file);
    }
    [Theory] [InlineData(null)] [InlineData("0")] [InlineData("not-a-pid")]
    public async Task Invalid_process_selection_is_rejected_before_worker_admission(string? pid)
    {
        await using var f = new LiveFixture();
        await Assert.ThrowsAsync<ArgumentException>(() => f.Service.StartAsync(LiveFixture.Request() with { Source = LiveAudioSourceKind.Application, DeviceId = pid }));
        Assert.Empty(f.Worker.Commands); Assert.Equal(0, f.Capture.Starts); Assert.False(AiActivityGate.For(f.Worker).IsBusy);
    }
    [Fact] public async Task Partial_then_final_retains_latest_revision_and_streams_audio()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request(target: null));
        Assert.True(f.Service.IsRunning); f.Worker.Emit(LiveFixture.Cue(status: SubtitleCueStatus.Partial));
        await f.WaitCue(c => c.Status == SubtitleCueStatus.Partial); Assert.Empty(f.Service.SnapshotFinalCues());
        f.Worker.Emit(LiveFixture.Cue(revision: 2)); await f.WaitCue(c => c.Revision == 2);
        Assert.Equal(2, Assert.Single(f.Service.SnapshotFinalCues()).Revision);
        f.Capture.Emit(0); var block = await f.Worker.Blocks.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("MTA1"u8.ToArray(), block.Header[..4]); Assert.Equal(6400, block.Payload.Length);
        Assert.Equal(0, BinaryPrimitives.ReadInt64LittleEndian(block.Header.AsSpan(24)));
        Assert.Equal(JsonValueKind.Null, f.Worker.Commands.First(c => c.Type == "LoadModels").Payload.GetProperty("translator").ValueKind);
    }
    [Fact] public async Task Cloud_translates_only_finals_at_next_revision_with_two_prior_source_lines()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt));
        f.Worker.Emit(LiveFixture.Cue(status: SubtitleCueStatus.Partial)); await f.WaitCue(c => c.Status == SubtitleCueStatus.Partial);
        Assert.Empty(f.Translator.Calls);
        for (int i = 0; i < 4; i++)
        {
            f.Worker.Emit(LiveFixture.Cue("id" + i, revision: 2, start: i * 1_000_000));
            var cue = await f.WaitCue(c => c.Id == "id" + i && c.Status == SubtitleCueStatus.Final);
            Assert.Equal(3, cue.Revision); Assert.Equal("Dịch Source id" + i, cue.TranslatedText);
        }
        Assert.Equal(new[] { "Source id1", "Source id2" }, f.Translator.Calls.Last().Context);
        Assert.Equal(JsonValueKind.Null, f.Worker.Commands.First(c => c.Type == "StartLive").Payload.GetProperty("targetLanguage").ValueKind);
        Assert.Equal(JsonValueKind.Null, f.Worker.Commands.First(c => c.Type == "LoadModels").Payload.GetProperty("translator").ValueKind);
    }
    [Theory] [InlineData("Network", false)] [InlineData("QuotaExceeded", true)] [InlineData("NoKey", true)] [InlineData("InvalidKey", true)]
    public async Task Cloud_failure_preserves_pending_and_disables_only_fatal_engine_errors(string code, bool disables)
    {
        await using var f = new LiveFixture(); f.Translator.Translate = (_, _) => throw new TranslationException(code, "secret cue/key must not leak");
        await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt));
        f.Worker.Emit(LiveFixture.Cue()); await f.WaitStatus(s => s.State == "degraded");
        Assert.Equal(SubtitleCueStatus.TranslationPending, Assert.Single(f.Service.SnapshotFinalCues()).Status);
        f.Worker.Emit(LiveFixture.Cue("two", start: 2_000_000)); await f.WaitCue(c => c.Id == "two");
        await f.Service.StopAsync();
        Assert.Equal(disables ? 1 : 2, f.Translator.Calls.Count);
        Assert.DoesNotContain(f.AllStatuses, s => s.Message?.Contains("secret") == true);
        Assert.Equal(1, f.Worker.Commands.Count(c => c.Type == "LoadModels"));
        if (disables) Assert.Contains(f.AllStatuses, s => s.Message?.Contains("Đã tắt dịch cloud") == true);
    }
    [Fact] public async Task Cloud_timeout_does_not_block_event_reader_and_keeps_pending()
    {
        var time = new AiManualTime(); await using var f = new LiveFixture(time);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Translator.Translate = async (_, ct) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
        await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt)); f.Worker.Emit(LiveFixture.Cue());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Worker.Emit(LiveFixture.Cue("partial", status: SubtitleCueStatus.Partial)); await f.WaitCue(c => c.Id == "partial");
        time.Advance(TimeSpan.FromSeconds(3)); await f.WaitStatus(s => s.Message?.Contains("quá 3 giây") == true);
        Assert.Null(Assert.Single(f.Service.SnapshotFinalCues()).TranslatedText);
    }
    [Fact] public async Task Worker_revision_after_host_translation_still_increases_the_public_revision()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt));
        f.Worker.Emit(LiveFixture.Cue()); await f.WaitCue(c => c.Status == SubtitleCueStatus.Final && c.Revision == 2);
        f.Worker.Emit(LiveFixture.Cue(revision: 2) with { SourceText = "Revised source" });
        var pending = await f.WaitCue(c => c.SourceText == "Revised source" && c.Status == SubtitleCueStatus.TranslationPending);
        Assert.Equal(3, pending.Revision);
        var final = await f.WaitCue(c => c.SourceText == "Revised source" && c.Status == SubtitleCueStatus.Final);
        Assert.Equal(4, final.Revision); Assert.Empty(f.Translator.Calls.Last().Context);
    }
    [Fact] public async Task Slow_cloud_result_cannot_overwrite_a_newer_worker_revision()
    {
        await using var f = new LiveFixture(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Translator.Translate = (text, ct) => { if (text == "Source one") { entered.TrySetResult(); return finish.Task.WaitAsync(ct); } return Task.FromResult("New translation"); };
        await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt)); f.Worker.Emit(LiveFixture.Cue());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Worker.Emit(LiveFixture.Cue(revision: 2) with { SourceText = "New source" });
        await f.WaitCue(c => c.SourceText == "New source"); finish.TrySetResult("Stale translation");
        var final = await f.WaitCue(c => c.Status == SubtitleCueStatus.Final); Assert.Equal("New translation", final.TranslatedText);
        Assert.Equal("New source", Assert.Single(f.Service.SnapshotFinalCues()).SourceText);
    }
    [Theory] [InlineData(false, true)] [InlineData(true, false)]
    public async Task Missing_key_or_translator_falls_back_to_nllb_with_notice(bool key, bool translator)
    {
        await using var f = new LiveFixture(translator: translator); f.Keys.HasKey = key;
        await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt));
        await f.WaitStatus(s => s.Message?.Contains("đang dùng NLLB offline") == true);
        var trans = f.Worker.Commands.First(c => c.Type == "LoadModels").Payload.GetProperty("translator");
        Assert.Equal("nllb", trans.GetProperty("kind").GetString()); Assert.Equal("cuda", trans.GetProperty("device").GetString());
        Assert.Equal("vi", f.Worker.Commands.First(c => c.Type == "StartLive").Payload.GetProperty("targetLanguage").GetString());
    }
    [Fact] public async Task Missing_key_and_nllb_runs_transcript_only_with_notice()
    {
        await using var f = new LiveFixture(); f.Keys.HasKey = false; f.Models.Items.RemoveAll(m => m.Descriptor.Kind == ModelKind.Translation);
        await f.Service.StartAsync(LiveFixture.Request(TranslationEngines.GoogleNmt));
        await f.WaitStatus(s => s.Message?.Contains("chỉ chép lời") == true);
        Assert.Equal(JsonValueKind.Null, f.Worker.Commands.First(c => c.Type == "StartLive").Payload.GetProperty("targetLanguage").ValueKind);
        Assert.Equal(JsonValueKind.Null, f.Worker.Commands.First(c => c.Type == "LoadModels").Payload.GetProperty("translator").ValueKind);
    }
    [Fact] public async Task Full_audio_queue_drops_oldest_emits_gap_while_pipe_stalled_and_never_blocks_capture()
    {
        await using var f = new LiveFixture(options: new() { AudioQueueBytes = 320_000, StopTimeout = TimeSpan.FromMilliseconds(100) });
        f.Worker.ReadAudio = false; await f.Service.StartAsync(LiveFixture.Request());
        var emit = Task.Run(() => { for (int i = 0; i < 300; i++) f.Capture.Emit(i); });
        await emit.WaitAsync(TimeSpan.FromSeconds(2));
        var gap = await f.WaitCue(c => c.Status == SubtitleCueStatus.Gap);
        Assert.Empty(gap.SourceText); Assert.True(gap.EndUs > gap.StartUs);
        await f.WaitStatus(s => s.State == "degraded" && s.Message?.Contains("block cũ nhất") == true);
        await f.Service.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)); Assert.False(f.Capture.Running);
    }
    [Fact] public async Task Stop_is_idempotent_closes_audio_before_stop_command_and_releases_admission()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request()); f.Capture.Emit(0);
        await f.Worker.Blocks.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        await Task.WhenAll(f.Service.StopAsync(), f.Service.StopAsync()); await f.Service.StopAsync();
        Assert.True(f.Worker.Eof.Task.IsCompletedSuccessfully); Assert.Equal(1, f.Capture.Stops);
        Assert.Equal(1, f.Worker.Commands.Count(c => c.Type == "StopLive")); Assert.False(f.Service.IsRunning);
        using var lease = ((IAiWorkerClient)f.Worker).Activities.TryEnter(false); Assert.NotNull(lease);
        Assert.Equal("stopped", f.AllStatuses.Last().State);
    }
    [Fact] public async Task Stop_timeout_unloads_models_with_bounded_wait()
    {
        var time = new AiManualTime(); await using var f = new LiveFixture(time); f.Worker.HangStop = true;
        await f.Service.StartAsync(LiveFixture.Request()); var stop = f.Service.StopAsync();
        await f.Worker.StopCalled.Task.WaitAsync(TimeSpan.FromSeconds(5)); time.Advance(TimeSpan.FromSeconds(3));
        await stop.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Contains(f.Worker.Commands, c => c.Type == "UnloadModels");
        Assert.Contains(f.AllStatuses, s => s.Message?.Contains("không xác nhận") == true);
    }
    [Fact] public async Task Capture_fault_stops_and_reports_failed_as_terminal_state()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request()); f.Capture.Fail();
        var failure = await f.WaitStatus(s => s.State == "failed"); Assert.Contains("Micro", failure.Message);
        Assert.False(f.Service.IsRunning); Assert.False(f.Capture.Running); Assert.Contains(f.Worker.Commands, c => c.Type == "StopLive");
    }
    [Fact] public async Task Capture_fault_during_start_fails_and_cleans_up()
    {
        await using var f = new LiveFixture(); f.Capture.OnStart = f.Capture.Fail;
        var e = await Assert.ThrowsAsync<AiWorkerException>(() => f.Service.StartAsync(LiveFixture.Request()));
        Assert.Contains("Micro", e.Message); await f.Service.StopAsync(); Assert.False(f.Capture.Running);
        Assert.Equal("failed", f.AllStatuses.Last().State);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task Missing_runtime_or_models_fails_with_vietnamese_guidance(bool runtime)
    {
        await using var f = new LiveFixture();
        if (runtime) f.Probe.Status = new(false, null, false, null, "private"); else f.Models.Items.Clear();
        var e = await Assert.ThrowsAsync<AiWorkerException>(() => f.Service.StartAsync(LiveFixture.Request()));
        Assert.Contains("Mở Cài đặt > Model & Tài nguyên", e.Message); Assert.False(f.Service.IsRunning); await f.Service.StopAsync();
        Assert.Empty(f.Worker.Commands); Assert.Equal(0, f.Capture.Starts);
    }
    [Fact] public async Task Model_load_falls_back_through_cuda_compute_types_to_cpu()
    {
        await using var f = new LiveFixture(); f.Worker.Load = p => p.GetProperty("asr").GetProperty("device").GetString() == "cuda"
            ? throw new AiWorkerException("OutOfMemory", "private") : Task.CompletedTask;
        await f.Service.StartAsync(LiveFixture.Request());
        var attempts = f.Worker.Commands.Where(c => c.Type == "LoadModels").ToArray(); Assert.Equal(5, attempts.Length);
        Assert.Equal("cpu", attempts.Last().Payload.GetProperty("asr").GetProperty("device").GetString());
        Assert.Equal("cpu", attempts.Last().Payload.GetProperty("translator").GetProperty("device").GetString());
    }
    [Theory] [InlineData("time")] [InlineData("text")] [InlineData("revision")] [InlineData("id")] [InlineData("status")] [InlineData("length")]
    public async Task Invalid_cues_are_rejected_and_fail_the_session(string invalid)
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request());
        var cue = LiveFixture.Cue(); cue = invalid switch
        {
            "time" => cue with { EndUs = 0 }, "text" => cue with { SourceText = " " }, "revision" => cue with { Revision = 0 },
            "id" => cue with { Id = "" }, "status" => cue with { Status = (SubtitleCueStatus)99 }, _ => cue with { SourceText = new string('x', 17000) }
        };
        f.Worker.Emit(cue); await f.WaitStatus(s => s.State == "failed"); Assert.Empty(f.Service.SnapshotFinalCues());
    }
    [Fact] public async Task Snapshot_has_no_two_hundred_cue_cap_and_is_sorted_by_session_time()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request());
        for (int i = 210; i >= 0; i--) { f.Worker.Emit(LiveFixture.Cue("cue" + i, start: i * 1_000_000)); await f.WaitCue(c => c.Id == "cue" + i); }
        var all = f.Service.SnapshotFinalCues(); Assert.Equal(211, all.Count); Assert.Equal(0, all[0].StartUs); Assert.Equal(210_000_000, all[^1].StartUs);
    }
    [Fact] public async Task Cue_memory_budget_is_enforced()
    {
        await using var f = new LiveFixture(options: new() { CueBudgetBytes = 100 }); await f.Service.StartAsync(LiveFixture.Request());
        f.Worker.Emit(LiveFixture.Cue()); var s = await f.WaitStatus(s => s.State == "failed"); Assert.Contains("bộ nhớ", s.Message);
    }
    [Fact] public async Task Worker_may_translate_a_partial_and_the_session_goes_on()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request());
        f.Worker.Emit(LiveFixture.Cue(status: SubtitleCueStatus.Partial) with { TranslatedText = " Bản nháp " });
        Assert.Equal("Bản nháp", (await f.WaitCue(c => c.Status == SubtitleCueStatus.Partial)).TranslatedText);
        f.Worker.Emit(LiveFixture.Cue(revision: 2) with { TranslatedText = "Bản dịch" });
        Assert.Equal("Bản dịch", (await f.WaitCue(c => c.Status == SubtitleCueStatus.Final)).TranslatedText);
        Assert.Single(f.Service.SnapshotFinalCues());
    }
    [Fact] public async Task Duplicate_and_older_revisions_and_wrong_live_id_are_ignored()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request());
        f.Worker.Emit(LiveFixture.Cue(revision: 3)); await f.WaitCue(c => c.Revision == 3);
        f.Worker.Emit(LiveFixture.Cue(revision: 1)); f.Worker.Emit(LiveFixture.Cue(revision: 3));
        f.Worker.Event("LiveCue", new { liveId = "wrong", cue = LiveFixture.Cue("wrong") });
        await f.Service.StopAsync(); Assert.Equal(3, Assert.Single(f.Service.SnapshotFinalCues()).Revision); Assert.False(f.Cues.Reader.TryRead(out _));
    }
    [Fact] public async Task Bad_audio_token_prevents_capture_and_releases_worker()
    {
        await using var f = new LiveFixture(); f.Worker.RejectToken = true;
        await Assert.ThrowsAsync<AiWorkerException>(() => f.Service.StartAsync(LiveFixture.Request())); await f.Service.StopAsync(); Assert.Equal(0, f.Capture.Starts);
    }
    [Fact] public async Task Worker_failure_is_terminal_and_does_not_echo_worker_text()
    {
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request());
        f.Worker.Event("JobFailed", new { liveId = f.Worker.LiveId, terminal = true, code = "Oops", message = "private recognized text" });
        var s = await f.WaitStatus(s => s.State == "failed"); Assert.DoesNotContain("private", s.Message);
    }
    [Fact] public async Task Live_refuses_while_file_is_running_and_file_refuses_while_live_runs()
    {
        using var file = new AiServiceFixture(); var source = await file.Storage.Artifact(expired: false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = file.Client.Handle!;
        file.Client.Handle = async (t, p, e, ct) => { if (t == "TranscribeFile") { entered.TrySetResult(); await release.Task; } return await original(t, p, e, ct); };
        var job = file.Generate(source); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var live = new LiveSubtitleService(file.Probe, file.Models, file.Client, new LiveCapture(), [], new LiveKeys());
        try { var e = await Assert.ThrowsAsync<AiWorkerException>(() => live.StartAsync(LiveFixture.Request())); Assert.Contains("AI đang bận", e.Message); }
        finally { release.TrySetResult(); }
        Assert.True((await job).Succeeded);
        await using var f = new LiveFixture(); await f.Service.StartAsync(LiveFixture.Request());
        var service = new SubtitleService(file.Storage.Store, file.Storage.Leases, new(file.Storage.Store, file.Storage.Cleanup, file.Quota),
            file.Storage.Roots, file.Storage.Clock, file.Quota, file.Storage.Owner, f.Probe, f.Models, f.Worker);
        var result = await service.GenerateAsync(new(source.Id, "en", null, "cpu")).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(result.Succeeded); Assert.Equal("AI đang bận phụ đề trực tiếp. Hãy dừng phụ đề trực tiếp trước.", result.Error);
        await Assert.ThrowsAsync<AiWorkerException>(() => f.Service.StartAsync(LiveFixture.Request()));
    }
}
