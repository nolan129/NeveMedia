using System.Reflection;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Windows.Tests;

public class RecSubsCoordinatorTests
{
    private static Type Ui(string name) => SubtitledExportTests.Type(name);
    private static SubtitleCue Cue(long start, long end, string id = "one") => new(id, start, end, id, null, "en", 1, SubtitleCueStatus.TranslationPending);
    private static readonly LiveSubtitleRequest Request = new(LiveAudioSourceKind.SystemLoopback, null, "auto", "vi", "nllb");

    [Theory]
    [InlineData("none", 2_000_000, 3_000_000)]
    [InlineData("one", 1_000_000, 2_000_000)]
    [InlineData("many", 500_000, 1_500_000)]
    [InlineData("before", 0, 500_000)]
    [InlineData("duration", 2_000_000, 2_500_000)]
    [InlineData("inside", -1, -1)]
    public void Maps_source_clock_to_video_clock_and_removes_pauses(string kind, long expectedStart, long expectedEnd)
    {
        var pauses = kind switch
        {
            "one" or "inside" => new[] { new PauseSpan(1_000_000, 2_000_000) },
            "many" => [new PauseSpan(0, 500_000), new PauseSpan(1_000_000, 2_000_000)], _ => []
        };
        long rec = 10_000_000, live = kind == "before" ? 9_000_000 : rec;
        var cue = kind switch { "before" => Cue(0, 1_500_000), "inside" => Cue(1_100_000, 1_900_000), _ => Cue(2_000_000, 3_000_000) };
        var mapped = (IReadOnlyList<SubtitleCue>)Ui("Services.Ai.RecordingSubtitleTimeline").GetMethod("Map")!.Invoke(null,
            [new[] { cue }, live, rec, 15_000_000L, pauses, kind == "duration" ? 2_500_000L : 5_000_000L])!;
        if (kind == "inside") Assert.Empty(mapped);
        else { var actual = Assert.Single(mapped); Assert.Equal(expectedStart, actual.StartUs); Assert.Equal(expectedEnd, actual.EndUs); Assert.Null(actual.TranslatedText); Assert.Equal(SubtitleCueStatus.TranslationPending, actual.Status); }
    }

    [Fact]
    public void Crossing_pause_splits_and_stopping_while_paused_clips_tail()
    {
        var map = Ui("Services.Ai.RecordingSubtitleTimeline").GetMethod("Map")!;
        var actual = (IReadOnlyList<SubtitleCue>)map.Invoke(null, [new[] { Cue(500_000, 4_500_000) }, 0L, 0L, 5_000_000L,
            new[] { new PauseSpan(1_000_000, 3_000_000), new PauseSpan(4_000_000, 5_000_000) }, 2_000_000L])!;
        Assert.Equal(new[] { (500_000L, 1_000_000L), (1_000_000L, 2_000_000L) }, actual.Select(c => (c.StartUs, c.EndUs)));
    }

    [Fact]
    public async Task Capture_anchor_does_not_include_model_loading_and_is_within_200ms()
    {
        using var f = new Fixture(); f.Live.PendingStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Now = 10_000_000; Assert.True((bool)f.Coordinator.Arm(Request)); f.Recorder.State("Recording");
        await f.Live.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Simulated 10 s model loading; cue zero is capture activation, never Start invocation.
        f.Now = 20_000_000; await f.Capture.StartAsync(Request.Source, null); f.Live.PendingStart.TrySetResult();
        f.Live.Add(Cue(0, 1_000_000)); f.Now = 22_000_000;
        f.Recorder.State("Finalizing"); Assert.True((bool)f.Coordinator.Complete(Artifact(12_000_000)));
        await f.Done;
        var cue = Assert.Single(f.Save.Cues!);
        Assert.InRange(Math.Abs(cue.StartUs - 10_000_000), 0, 200_000); Assert.Equal(11_000_000, cue.EndUs);
    }

    [Fact]
    public async Task Startup_runs_in_background_and_ready_does_not_wait_for_AI_stop_or_persistence()
    {
        using var f = new Fixture(); f.Live.PendingStart = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Live.PendingStop = new(TaskCreationOptions.RunContinuationsAsynchronously); f.Save.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True((bool)f.Coordinator.Arm(Request)); f.Recorder.State("Recording");
        await f.Live.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(f.Live.PendingStart.Task.IsCompleted);
        // Recorder transitions and Ready delivery complete synchronously despite pending live startup.
        f.Now = 1_000_000; await f.Capture.StartAsync(Request.Source, null); f.Live.Add(Cue(0, 500_000));
        f.Now = 3_000_000; f.Recorder.State("Finalizing"); f.Recorder.State("Ready");
        Assert.True((bool)f.Coordinator.Complete(Artifact())); Assert.False(f.Done.IsCompleted);
        await f.Save.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(f.Live.PendingStop.Task.IsCompleted); Assert.True(f.Owned);
        // A new recording cannot steal a draining live session.
        Assert.False((bool)f.Coordinator.Arm(Request));
        f.Save.Pending.TrySetResult(new(true, "json", [], 1, null));
        await f.Result.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(f.Done.IsCompleted); f.Live.PendingStop.TrySetResult(); f.Live.PendingStart.TrySetResult();
        await f.Done; Assert.False(f.Owned);
    }

    [Theory] [InlineData("live")] [InlineData("file")] [InlineData("admission")]
    public async Task Busy_AI_is_skipped_without_stopping_or_snapshotting_another_session(string kind)
    {
        using var f = new Fixture(); f.Busy = kind == "file"; f.Live.Running = kind == "live";
        if (kind == "admission") f.Live.Error = new IOException("AI đang bận");
        f.Coordinator.Arm(Request); f.Recorder.State("Recording");
        await f.WarningReached.Task.WaitAsync(TimeSpan.FromSeconds(5)); f.Now = 5_000_000; f.Recorder.State("Ready");
        f.Coordinator.Complete(Artifact()); await f.Done;
        Assert.Equal(0, f.Live.Stops); Assert.Equal(0, f.Live.Snapshots); Assert.Equal(0, f.Save.Calls);
        Assert.Contains(f.Warnings, w => w.Contains("AI đang bận") && w.Contains("bản quay vẫn bình thường"));
        Assert.False((await f.Result.Task).Succeeded);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Startup_failure_and_silence_leave_recording_ready(bool fail)
    {
        using var f = new Fixture(); if (fail) f.Live.Error = new IOException("Chưa cài model nhận diện");
        f.Coordinator.Arm(Request); f.Recorder.State("Recording"); await f.Live.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (!fail) await f.Capture.StartAsync(Request.Source, null);
        f.Now = 4_000_000; f.Recorder.State("Ready"); f.Coordinator.Complete(Artifact()); await f.Done;
        Assert.Equal("Ready", f.Recorder.StateName); Assert.Equal(0, f.Save.Calls);
        var result = await f.Result.Task; Assert.Equal(!fail, result.Succeeded); Assert.Null(result.CuesArtifactId);
        if (fail) Assert.Contains("model", result.Error); else Assert.Equal("Không nhận được lời thoại", result.Error);
    }

    [Fact]
    public async Task Pause_resume_and_repeated_recording_updates_use_first_anchor_and_keep_live_running()
    {
        using var f = new Fixture(); f.Now = 10_000_000; f.Coordinator.Arm(Request); f.Recorder.State("Recording");
        await f.Live.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); await f.Capture.StartAsync(Request.Source, null);
        f.Now = 11_000_000; f.Recorder.State("Paused"); f.Now = 13_000_000; f.Recorder.State("Recording");
        f.Now = 13_100_000; f.Recorder.State("Recording"); Assert.Equal(0, f.Live.Stops);
        f.Live.Add(Cue(1_200_000, 2_000_000, "paused")); f.Live.Add(Cue(3_000_000, 4_000_000, "kept"));
        f.Now = 14_000_000; f.Recorder.State("Ready"); f.Coordinator.Complete(Artifact(2_000_000)); await f.Done;
        var cue = Assert.Single(f.Save.Cues!); Assert.Equal("kept", cue.Id); Assert.Equal(1_000_000, cue.StartUs); Assert.Equal(2_000_000, cue.EndUs);
        Assert.Equal(1, f.Live.Starts); Assert.Equal("video", f.Save.MediaId);
    }

    [Fact]
    public async Task Late_final_revision_during_stop_is_saved_without_rewriting_pending_translation()
    {
        using var f = new Fixture(); f.Coordinator.Arm(Request); f.Recorder.State("Recording");
        await f.Live.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); await f.Capture.StartAsync(Request.Source, null);
        f.Live.Add(Cue(0, 1_000_000)); f.Live.OnStop = () => f.Live.Add(Cue(0, 1_000_000) with { Revision = 2, TranslatedText = "xong", Status = SubtitleCueStatus.Final });
        f.Now = 3_000_000; f.Recorder.State("Ready"); f.Coordinator.Complete(Artifact()); await f.Done;
        Assert.Equal(2, Assert.Single(f.Save.Cues!).Revision); Assert.Equal("xong", f.Save.Cues![0].TranslatedText);
    }

    [Fact]
    public async Task Cancel_without_ready_stops_only_owned_live_and_does_not_save()
    {
        using var f = new Fixture(); f.Coordinator.Arm(Request); f.Recorder.State("Recording");
        await f.Live.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); f.Recorder.State("Canceled"); await f.Done;
        Assert.Equal(1, f.Live.Stops); Assert.Equal(0, f.Save.Calls);
    }

    private static dynamic Artifact(long duration = 3_000_000) => Activator.CreateInstance(Ui("Services.RecordingArtifact"), "video", "fake://video.mp4", duration, 100L, 1280, 720, true)!;
    public class RecorderProxy : DispatchProxy
    {
        private Delegate? changed;
        public string StateName = "Idle";
        public object Instance = null!;
        private object Snapshot => Activator.CreateInstance(Ui("Services.RecordingSnapshot"), Enum.Parse(Ui("Services.RecordingState"), StateName), 0L, 0d, 0d)!;
        public void State(string name) { StateName = name; changed?.DynamicInvoke(Instance, Snapshot); }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
        {
            "add_Changed" => Add((Delegate)args![0]!), "remove_Changed" => Remove((Delegate)args![0]!),
            "get_Snapshot" => Snapshot, "get_AudioMeterAvailable" => false, "Dispose" => null, _ => Task.CompletedTask
        };
        private object? Add(Delegate value) { changed = Delegate.Combine(changed, value); return null; }
        private object? Remove(Delegate value) { changed = Delegate.Remove(changed, value); return null; }
    }
    private sealed class Capture : ILiveAudioCapture
    {
        public event Action<LiveAudioBlock>? BlockCaptured;
        public event Action<string>? Faulted;
        public Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() { BlockCaptured = null; Faulted = null; return ValueTask.CompletedTask; }
        public void Emit(LiveAudioBlock block) => BlockCaptured?.Invoke(block);
        public void Fail(string reason) => Faulted?.Invoke(reason);
    }
    private sealed class Live : ILiveSubtitleService
    {
        public bool Running;
        public int Starts, Stops, Snapshots;
        public Exception? Error;
        public Action? OnStop;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? PendingStart, PendingStop;
        private readonly Dictionary<string, SubtitleCue> cues = [];
        public bool IsRunning => Running;
        public event Action<SubtitleCue>? CueChanged;
        public event Action<LiveStatus>? StatusChanged;
        public Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default)
        {
            Starts++; Entered.TrySetResult(); if (Error is not null) throw Error;
            Running = true; StatusChanged?.Invoke(new("starting", 0, null));
            return PendingStart?.Task ?? Task.CompletedTask;
        }
        public async Task StopAsync() { Stops++; OnStop?.Invoke(); if (PendingStop is not null) await PendingStop.Task; Running = false; StatusChanged?.Invoke(new("stopped", 0, null)); }
        public void Add(SubtitleCue cue) { cues[cue.Id] = cue; CueChanged?.Invoke(cue); }
        public IReadOnlyList<SubtitleCue> SnapshotFinalCues() { Snapshots++; return cues.Values.ToArray(); }
    }
    private sealed class Save : IRecordedSubtitleService
    {
        public int Calls;
        public string? MediaId;
        public IReadOnlyList<SubtitleCue>? Cues;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SubtitleResult>? Pending;
        public Task<SubtitleResult> SaveRecordedCuesAsync(string mediaArtifactId, IReadOnlyList<SubtitleCue> cues, bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default)
        { Calls++; MediaId = mediaArtifactId; Cues = cues; Entered.TrySetResult(); return Pending?.Task ?? Task.FromResult(new SubtitleResult(true, "json", [], cues.Count, null)); }
    }
    private sealed class Fixture : IDisposable
    {
        public long Now;
        public bool Busy, Owned;
        public readonly Live Live = new();
        public readonly Save Save = new();
        public readonly RecorderProxy Recorder;
        public readonly dynamic Coordinator;
        public readonly ILiveAudioCapture Capture;
        public readonly List<string> Warnings = [];
        public readonly TaskCompletionSource WarningReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<SubtitleResult> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Done => ((Task)Coordinator.Completion).WaitAsync(TimeSpan.FromSeconds(10));
        public Fixture()
        {
            var recorder = DispatchProxy.Create(Ui("Services.IRecordingController"), typeof(RecorderProxy)); Recorder = (RecorderProxy)recorder; Recorder.Instance = recorder;
            Capture = (ILiveAudioCapture)Activator.CreateInstance(Ui("Services.Ai.RecordingSubtitleCapture"), new Capture())!;
            Coordinator = Activator.CreateInstance(Ui("Services.Ai.RecordingSubtitleCoordinator"), recorder, Live, Save, Capture,
                new Func<bool>(() => Busy), new Action<Action>(a => a()), new Action<string>(s => { Warnings.Add(s); WarningReached.TrySetResult(); }), new Action<bool>(v => Owned = v), new Func<long>(() => Now), TimeSpan.FromMilliseconds(30))!;
            Ui("Services.Ai.RecordingSubtitleCoordinator").GetEvent("Completed")!.AddEventHandler(Coordinator,
                new Action<string, SubtitleResult>((_, result) => Result.TrySetResult(result)));
        }
        public void Dispose() { ((IDisposable)Coordinator).Dispose(); }
    }

    [Fact]
    public async Task Settings_are_off_by_default_and_round_trip()
    {
        string root = Path.Combine(Path.GetTempPath(), "RecSubs-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(root, "db.sqlite")); await store.InitializeAsync();
            dynamic preferences = Activator.CreateInstance(Ui("Services.Ai.RecordingSubtitlePreferences"), store)!;
            Assert.False(await (Task<bool>)preferences.LoadAsync()); await (Task)preferences.SaveAsync(true);
            dynamic reloaded = Activator.CreateInstance(Ui("Services.Ai.RecordingSubtitlePreferences"), store)!;
            Assert.True(await (Task<bool>)reloaded.LoadAsync()); await (Task)reloaded.SaveAsync(false); Assert.False(await (Task<bool>)preferences.LoadAsync());
        }
        finally { Directory.Delete(root, true); }
    }
}
