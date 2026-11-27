using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class LiveWorkerHostTests
{
    [Fact] public async Task Real_host_routes_live_events_after_start_reply_even_with_new_correlation()
    {
        await using var f = new AiHostFixture(); var cue = new TaskCompletionSource<AiMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        string liveId = Guid.NewGuid().ToString();
        f.Configure = w => w.Handle = (m, worker) => m.Type switch
        {
            "StartLive" => worker.SendAsync("LiveStarted", new { liveId }, m.MessageId),
            "StopLive" => worker.SendAsync("LiveStopped", new { liveId }, m.MessageId),
            _ => worker.DefaultAsync(m)
        };
        await f.Host.RunExclusiveAsync(async (s, ct) =>
        {
            await s.CommandAsync("StartLive", new { liveId }, m => { if (m.Type == "LiveCue") cue.TrySetResult(m); }, cancellationToken: ct);
            await f.Workers[0].SendAsync("LiveCue", new { liveId, cue = LiveFixture.Cue() }, Guid.NewGuid().ToString());
            Assert.Equal("LiveCue", (await cue.Task.WaitAsync(TimeSpan.FromSeconds(5))).Type);
            Assert.Equal("LiveStopped", (await s.CommandAsync("StopLive", new { liveId }, cancellationToken: ct)).Type);
            return true;
        });
    }
    [Fact] public async Task Host_worker_death_notifies_live_after_start_has_completed()
    {
        await using var f = new AiHostFixture(); var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string liveId = Guid.NewGuid().ToString();
        f.Configure = w => w.Handle = (m, worker) => m.Type == "StartLive" ? worker.SendAsync("LiveStarted", new { liveId }, m.MessageId) : worker.DefaultAsync(m);
        await f.Host.RunExclusiveAsync(async (s, ct) =>
        {
            await s.CommandAsync("StartLive", new { liveId }, m => { if (m.Type == "JobFailed") failed.TrySetResult(); }, cancellationToken: ct);
            f.Workers[0].Terminate(); await failed.Task.WaitAsync(TimeSpan.FromSeconds(5)); return true;
        });
    }
}
