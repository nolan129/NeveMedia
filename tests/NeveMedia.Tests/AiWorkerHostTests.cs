using System.Text;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class AiWorkerHostTests
{
    [Fact] public async Task Handshake_and_runtime_roundtrip_use_one_worker()
    { await using var f = new AiHostFixture(); Assert.Equal("RuntimeInfo", (await f.Command()).Type); await f.Command(); Assert.Single(f.Workers); }
    [Theory] [InlineData("token")] [InlineData("session")] [InlineData("ready")]
    public async Task Invalid_handshake_is_rejected_and_child_reaped(string invalid)
    {
        await using var f = new AiHostFixture(); f.Configure = w => { w.BadToken = invalid == "token"; w.BadSession = invalid == "session"; w.BadReady = invalid == "ready"; };
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => f.Command());
        Assert.Contains(error.Code, new[] { "AuthenticationFailed", "InvalidHandshake" }); Assert.True(f.Workers[0].Completion.IsCompleted); Assert.True(f.Workers[0].Terminations > 0);
    }
    [Fact] public async Task Same_message_id_returns_cached_result_without_resending()
    { await using var f = new AiHostFixture(); string id = Guid.NewGuid().ToString(); var a = await f.Command(id: id); var b = await f.Command(id: id); Assert.Equal(a, b); Assert.Equal(1, f.Workers[0].Commands); }
    [Fact] public async Task Conflicting_message_id_is_rejected()
    { await using var f = new AiHostFixture(); string id = Guid.NewGuid().ToString(); await f.Command(id: id); Assert.Equal("MessageIdConflict", (await Assert.ThrowsAsync<AiWorkerException>(() => f.Command(payload: new { different = true }, id: id))).Code); }
    [Fact] public async Task Oversize_event_fails_job_and_stops_worker()
    { await using var f = new AiHostFixture(); f.Configure = w => w.Handle = (_, worker) => worker.OversizeAsync(); var e = await Assert.ThrowsAsync<AiWorkerException>(() => f.Command().WaitAsync(TimeSpan.FromSeconds(5))); Assert.Equal("MessageTooLarge", e.Code); Assert.True(f.Workers[0].Completion.IsCompleted); }
    [Fact] public async Task Worker_death_during_job_fails_clearly()
    { await using var f = new AiHostFixture(); f.Configure = w => w.Handle = (_, worker) => { worker.Terminate(); return Task.CompletedTask; }; var e = await Assert.ThrowsAsync<AiWorkerException>(() => f.Command().WaitAsync(TimeSpan.FromSeconds(5))); Assert.Contains(e.Code, new[] { "WorkerDisconnected", "WorkerExited" }); }
    [Fact] public async Task Cancel_sends_cancel_job_and_reaps_child()
    {
        await using var f = new AiHostFixture(); f.Configure = w => w.Handle = (m, worker) => m.Type == "TranscribeFile" ? Task.CompletedTask : worker.DefaultAsync(m);
        using var cts = new CancellationTokenSource(); var work = f.Command("TranscribeFile", new { jobId = "job" }, ct: cts.Token);
        await f.Workers[0].Transcribe.Task.WaitAsync(TimeSpan.FromSeconds(5)); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(f.Workers[0].Commands >= 2); Assert.True(f.Workers[0].Completion.IsCompleted);
    }
    [Fact] public async Task Idle_shutdown_occurs_at_sixty_seconds_with_fake_clock()
    {
        await using var f = new AiHostFixture(); await f.Command(); f.Time.Advance(TimeSpan.FromSeconds(59)); Assert.False(f.Workers[0].Shutdown.Task.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(1)); await f.Workers[0].Shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5)); await f.Workers[0].Completion;
    }
    [Fact] public async Task Busy_worker_is_never_closed_by_idle_timer()
    {
        await using var f = new AiHostFixture(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = f.Host.RunExclusiveAsync(async (s, ct) => { await s.CommandAsync("ProbeRuntime", new { }, cancellationToken: ct); entered.SetResult(); await finish.Task; return true; });
        await entered.Task; f.Time.Advance(TimeSpan.FromMinutes(10)); Assert.False(f.Workers[0].Completion.IsCompleted); finish.SetResult(); await task;
    }
    [Fact] public async Task Exclusive_scope_serializes_whole_load_and_transcribe_job()
    {
        await using var f = new AiHostFixture(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = f.Host.RunExclusiveAsync(async (s, ct) => { await s.CommandAsync("ProbeRuntime", new { }, cancellationToken: ct); entered.SetResult(); await finish.Task; return true; });
        await entered.Task; var second = f.Command(); Assert.False(second.IsCompleted); finish.SetResult(); await first; await second; Assert.Single(f.Workers);
    }
    [Fact] public async Task Waiting_job_can_be_cancelled_without_interrupting_active_job()
    {
        await using var f = new AiHostFixture(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = f.Host.RunExclusiveAsync(async (_, ct) => { entered.SetResult(); await finish.Task; return true; }); await entered.Task;
        using var cts = new CancellationTokenSource(); var next = f.Command(ct: cts.Token); cts.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        finish.SetResult(); Assert.True(await first); Assert.Empty(f.Workers);
    }
    [Fact] public async Task Loaded_models_are_in_use_until_unload()
    {
        await using var f = new AiHostFixture(); await f.Command("LoadModels", new { asr = new { id = "small" }, translator = new { id = "nllb" } }); Assert.True(f.Host.IsModelInUse("small")); Assert.True(f.Host.IsModelInUse("nllb"));
        await f.Command("UnloadModels"); Assert.False(f.Host.IsModelInUse("small")); Assert.False(f.Host.IsModelInUse("nllb"));
    }
    [Fact] public async Task Unknown_event_is_ignored_and_valid_reply_completes()
    { await using var f = new AiHostFixture(); f.Configure = w => w.Handle = async (m, worker) => { await worker.SendAsync("FutureEvent", new { }, m.MessageId); await worker.DefaultAsync(m); }; Assert.Equal("RuntimeInfo", (await f.Command()).Type); }
    [Fact] public async Task Duplicate_event_message_id_is_idempotent()
    {
        await using var f = new AiHostFixture(); int count = 0;
        f.Configure = w => w.Handle = async (m, worker) => { string id = Guid.NewGuid().ToString(); await worker.SendAsync("CueFinal", new { }, m.MessageId, id); await worker.SendAsync("CueFinal", new { }, m.MessageId, id); await worker.DefaultAsync(m); };
        await f.Host.RunExclusiveAsync((s, ct) => s.CommandAsync("TranscribeFile", new { jobId = "job" }, _ => count++, cancellationToken: ct)); Assert.Equal(1, count);
    }
    [Fact] public async Task Nonincreasing_sequence_fails_protocol()
    { await using var f = new AiHostFixture(); f.Configure = w => w.Handle = (m, worker) => worker.SendAsync("RuntimeInfo", new { }, m.MessageId, overrideSequence: 1); Assert.Equal("InvalidSequence", (await Assert.ThrowsAsync<AiWorkerException>(() => f.Command())).Code); }
    [Fact] public async Task Worker_error_does_not_leak_transcript()
    { await using var f = new AiHostFixture(); var e = await Assert.ThrowsAsync<AiWorkerException>(() => f.Command("Unknown")); Assert.Equal("UnknownCommand", e.Code); Assert.DoesNotContain("private transcript", e.Message); }
    [Fact] public async Task Session_cannot_escape_exclusive_scope()
    { await using var f = new AiHostFixture(); IAiWorkerSession? session = null; await f.Host.RunExclusiveAsync((s, ct) => { session = s; return Task.FromResult(true); }); await Assert.ThrowsAsync<ObjectDisposedException>(() => session!.CommandAsync("ProbeRuntime", new { })); }
    [Fact] public async Task Dispose_reaps_active_child_and_is_idempotent()
    { var f = new AiHostFixture(); await f.Command(); await f.DisposeAsync(); await f.DisposeAsync(); Assert.True(f.Workers[0].Completion.IsCompleted); await Assert.ThrowsAsync<ObjectDisposedException>(() => f.Command()); }
    [Fact] public async Task New_job_restarts_worker_after_idle_shutdown()
    { await using var f = new AiHostFixture(); await f.Command(); f.Time.Advance(TimeSpan.FromSeconds(60)); await f.Workers[0].Shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5)); await f.Command(); Assert.Equal(2, f.Workers.Count); }
    [Fact] public async Task New_job_resets_idle_timeout()
    { await using var f = new AiHostFixture(); await f.Command(); f.Time.Advance(TimeSpan.FromSeconds(59)); await f.Command(); f.Time.Advance(TimeSpan.FromSeconds(1)); Assert.False(f.Workers[0].Completion.IsCompleted); f.Time.Advance(TimeSpan.FromSeconds(59)); await f.Workers[0].Shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
    [Fact] public async Task Explicit_shutdown_unloads_models_and_host_can_restart()
    { await using var f = new AiHostFixture(); await f.Command("LoadModels", new { asr = new { id = "small" } }); await f.Host.ShutdownAsync(); Assert.False(f.Host.IsModelInUse("small")); Assert.True(f.Workers[0].Completion.IsCompleted); await f.Command(); Assert.Equal(2, f.Workers.Count); }
    [Fact] public async Task Command_timeout_uses_fake_clock_and_reaps_worker()
    {
        await using var f = new AiHostFixture(); var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); f.Configure = w => w.Handle = (_, _) => { seen.TrySetResult(); return Task.CompletedTask; };
        var task = f.Command(); await seen.Task; f.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("WorkerTimeout", (await Assert.ThrowsAsync<AiWorkerException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)))).Code); Assert.True(f.Workers[0].Completion.IsCompleted);
    }
    [Fact] public async Task Disposal_cancels_active_job_and_reaps_worker()
    {
        var f = new AiHostFixture(); f.Configure = w => w.Handle = (m, worker) => m.Type == "TranscribeFile" ? Task.CompletedTask : worker.DefaultAsync(m);
        var task = f.Command("TranscribeFile", new { jobId = "active" }); await f.Workers[0].Transcribe.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.DisposeAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task); Assert.True(f.Workers[0].Completion.IsCompleted);
    }
    [Fact] public async Task Unresponsive_cancel_is_forcibly_stopped_using_fake_clock()
    {
        await using var f = new AiHostFixture(); var cancelSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Configure = w => w.Handle = (m, _) => { if (m.Type == "CancelJob") cancelSeen.TrySetResult(); return Task.CompletedTask; };
        using var cts = new CancellationTokenSource(); var task = f.Command("TranscribeFile", new { jobId = "blocked" }, ct: cts.Token);
        await f.Workers[0].Transcribe.Task.WaitAsync(TimeSpan.FromSeconds(5)); cts.Cancel(); await cancelSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Time.Advance(TimeSpan.FromSeconds(2)); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(5))); Assert.True(f.Workers[0].Completion.IsCompleted);
    }
    [Theory] [InlineData("{\"protocolVersion\":1}\n")] [InlineData("{}\n")] [InlineData("null\n")] [InlineData("{\"x\":1,\"x\":2}\n")]
    public async Task Invalid_envelope_is_rejected(string data)
    { await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(data)); await using var pipe = new AiNdjsonConnection(stream); await Assert.ThrowsAsync<AiWorkerException>(() => pipe.ReadAsync()); }
    [Fact] public async Task Invalid_utf8_is_rejected()
    { await using var stream = new MemoryStream([0xff, 0x0a]); await using var pipe = new AiNdjsonConnection(stream); await Assert.ThrowsAsync<AiWorkerException>(() => pipe.ReadAsync()); }
    [Fact] public async Task Truncated_line_is_rejected()
    { await using var stream = new MemoryStream("{"u8.ToArray()); await using var pipe = new AiNdjsonConnection(stream); Assert.Equal("TruncatedMessage", (await Assert.ThrowsAsync<AiWorkerException>(() => pipe.ReadAsync())).Code); }
    [Fact] public async Task Outgoing_oversize_is_rejected_before_write()
    { await using var stream = new MemoryStream(); await using var pipe = new AiNdjsonConnection(stream); await Assert.ThrowsAsync<AiWorkerException>(() => pipe.WriteAsync(AiMessage.Create("Hello", new { token = new string('a', 256 * 1024) }, Guid.Empty.ToString(), 0))); Assert.Equal(0, stream.Length); }
}
