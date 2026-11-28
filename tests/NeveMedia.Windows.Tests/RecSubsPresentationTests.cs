using System.Reflection;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

public class RecSubsPresentationTests
{
    // Only application string resources are loaded. No App startup, Window, native player or GUI.
    private static readonly Lazy<System.Windows.Threading.Dispatcher> resourceDispatcher = new(() =>
    {
        var ready = new TaskCompletionSource<System.Windows.Threading.Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                var root = new DirectoryInfo(Path.GetDirectoryName(Ui("ViewModels.MainViewModel").Assembly.Location)!);
                while (!File.Exists(Path.Combine(root.FullName, "NeveMedia.sln"))) root = root.Parent!;
                var strings = System.Xml.Linq.XDocument.Load(Path.Combine(root.FullName, "src/Desktop/Resources/Strings.vi.xaml"));
                foreach (var value in strings.Root!.Elements())
                    app.Resources[value.Attribute(System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))!.Value] = value.Value;
                ready.TrySetResult(System.Windows.Threading.Dispatcher.CurrentDispatcher);
                System.Windows.Threading.Dispatcher.Run();
            }
            catch (Exception e) { ready.TrySetException(e); }
        }) { IsBackground = true, Name = "RecSubs headless resources" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });
    private static Task Headless(Func<Task> test, [System.Runtime.CompilerServices.CallerMemberName] string testName = "")
    {
        // Existing LibraryRenderTests owns the one WPF Application allowed per AppDomain.
        // Run these string-resource-only checks in their own testhost; never alter that old test.
        if (Environment.GetEnvironmentVariable("NEVEMEDIA_RECSUBS_CHILD") != "1") return Isolated(testName);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        resourceDispatcher.Value.BeginInvoke(new Action(async () =>
        {
            try { await test(); done.TrySetResult(); }
            catch (Exception e) { done.TrySetException(e); }
        }));
        return done.Task;
    }
    private static async Task Isolated(string testName)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("vstest"); start.ArgumentList.Add(typeof(RecSubsPresentationTests).Assembly.Location);
        start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName=NeveMedia.Windows.Tests.RecSubsPresentationTests." + testName);
        start.Environment["NEVEMEDIA_RECSUBS_CHILD"] = "1";
        using var process = System.Diagnostics.Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, await output + "\n" + await error);
    }
    private static Type Ui(string name) => SubtitledExportTests.Type(name);
    public class Stub : DispatchProxy
    {
        public Func<string, object?> Handler = _ => null;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!.Name);
    }
    private static object Proxy(string name, Func<string, object?> handler)
    {
        var proxy = DispatchProxy.Create(Ui("Services." + name), typeof(Stub)); ((Stub)proxy).Handler = handler; return proxy;
    }
    private sealed class Fixture : IDisposable
    {
        public long Now;
        public int Shows;
        public readonly dynamic Shell, Recorder;
        public Fixture()
        {
            var interaction = Proxy("IUserInteraction", method => method switch { "Confirm" => true, "ChooseSavePath" => "fake://saved", _ => Show() });
            var overlays = Proxy("IRecordingOverlays", _ => Task.FromResult(true));
            Recorder = Activator.CreateInstance(Ui("Services.FakeRecordingController"), new Func<long>(() => Now), false)!;
            var sharing = Activator.CreateInstance(Ui("Services.FakeSharingController"), interaction)!;
            Shell = Activator.CreateInstance(Ui("ViewModels.MainViewModel"), Recorder, sharing,
                Activator.CreateInstance(Ui("Services.FakeCaptureSourceProvider"))!, interaction, overlays, null)!;
            Shell.Record.CountdownIndex = 0;
        }
        private object? Show() { Shows++; return null; }
        public void Dispose() { ((IDisposable)Shell).Dispose(); ((IDisposable)Recorder).Dispose(); }
    }

    [Fact]
    public Task Switch_locks_without_audio_and_persists_last_preference_in_order() => Headless(async () =>
    {
        using var f = new Fixture(); dynamic record = f.Shell.Record;
        Assert.False((bool)record.RecordingSubtitlesEnabled); Assert.True((bool)record.CanUseRecordingSubtitles);
        record.SystemAudio = false; record.Microphone = false;
        Assert.False((bool)record.CanUseRecordingSubtitles); Assert.Contains("Bật âm thanh", (string)record.RecordingSubtitlesHint);
        record.Microphone = true; Assert.True((bool)record.CanUseRecordingSubtitles); Assert.Contains("microphone", (string)record.RecordingSubtitlesHint);
        var saved = new List<bool>(); var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        record.ConfigureSubtitles(false, new Func<bool, Task>(async enabled => { if (enabled) await pending.Task; saved.Add(enabled); }));
        record.RecordingSubtitlesEnabled = true; record.RecordingSubtitlesEnabled = false;
        Assert.Empty(saved); pending.TrySetResult(); await (Task)record.FlushSubtitleSettingsAsync();
        Assert.Equal(new[] { true, false }, saved);
    });

    [Theory] [InlineData(true, false, LiveAudioSourceKind.SystemLoopback)] [InlineData(false, true, LiveAudioSourceKind.Microphone)] [InlineData(true, true, LiveAudioSourceKind.SystemLoopback)]
    public async Task Recording_uses_default_audio_device_and_current_live_options(bool system, bool mic, LiveAudioSourceKind expected)
    {
        // Use the same existing LiveSubtitleViewModel constructor seam as the live unit tests.
        dynamic live = Activator.CreateInstance(Ui("ViewModels.LiveSubtitleViewModel"), new Service(), new Devices(),
            new Action<Action>(a => a()), new Func<Task<string?>>(() => Task.FromResult<string?>(null)), new Action(() => { }), new Action(() => { }))!;
        live.SourceIndex = 2; live.TargetIndex = 1; live.ProfileIndex = 2; live.UpdateEngine("gemini-flash-lite", true, true);
        var request = (LiveSubtitleRequest)live.RecordingRequest(system);
        Assert.Equal(expected, request.Source); Assert.Null(request.DeviceId); Assert.Equal("zh", request.SourceLanguage);
        Assert.Null(request.TargetLanguage); Assert.Equal("cpu", request.Profile); Assert.Equal("gemini-flash-lite", request.TranslationEngine);
        live.SetRecordingOwnership(true); Assert.False((bool)live.CanEdit); Assert.False((bool)live.CanStop);
        var service = new Service();
        dynamic owned = Activator.CreateInstance(Ui("ViewModels.LiveSubtitleViewModel"), service, new Devices(),
            new Action<Action>(a => a()), new Func<Task<string?>>(() => Task.FromResult<string?>(null)), new Action(() => { }), new Action(() => { }))!;
        owned.SetRecordingOwnership(true); await (Task)owned.StopForCloseAsync(); Assert.False(service.StopEntered.Task.IsCompleted);
        await (Task)owned.ShutdownAsync();
        _ = mic; await (Task)live.ShutdownAsync();
    }

    [Fact]
    public Task Result_states_never_disable_copy_save_and_ignore_another_video_completion() => Headless(async () =>
    {
        using var f = new Fixture();
        await (Task)f.Shell.StartCommand.ExecuteAsync(); f.Now = 5_000_000;
        await (Task)f.Shell.StopCommand.ExecuteAsync();
        dynamic result = f.Shell.Result; string id = result.Artifact.Id;
        Assert.True(f.Shows > 0); Assert.False((bool)result.ShowSubtitles);
        result.BeginSubtitles(); Assert.Equal("Đang hoàn tất…", (string)result.SubtitleStatus);
        Assert.True((bool)result.CopyCommand.CanExecute(null)); Assert.True((bool)result.SaveCommand.CanExecute(null));
        await (Task)result.CopyCommand.ExecuteAsync(); await (Task)result.SaveCommand.ExecuteAsync();
        result.SetSubtitles("another-video", new SubtitleResult(true, "wrong", [], 99, null));
        Assert.Equal("Đang hoàn tất…", (string)result.SubtitleStatus);
        result.SetSubtitles(id, new SubtitleResult(true, "cues", [], 3, null)); Assert.Equal("Đã có 3 câu", (string)result.SubtitleStatus);
        Assert.True((bool)result.EditSubtitlesCommand.CanExecute(null)); Assert.True((bool)result.ExportSubtitledVideoCommand.CanExecute(null));
        result.SetSubtitles(id, new SubtitleResult(true, null, [], 0, "Không nhận được lời thoại"));
        Assert.Equal("Không có lời thoại", (string)result.SubtitleStatus); Assert.False((bool)result.HasSubtitles);
        result.SetSubtitles(id, new SubtitleResult(false, null, [], 0, "Chưa cài model")); Assert.Equal("Lỗi: Chưa cài model", (string)result.SubtitleStatus);
        Assert.True((bool)result.CopyCommand.CanExecute(null)); Assert.True((bool)result.SaveCommand.CanExecute(null));
        result.Load(result.Artifact); Assert.False((bool)result.ShowSubtitles);
    });

    [Fact]
    public Task Enabled_but_unavailable_AI_leaves_start_stop_ready_copy_and_save_working() => Headless(async () =>
    {
        using var f = new Fixture(); f.Shell.Record.RecordingSubtitlesEnabled = true;
        await (Task)f.Shell.StartCommand.ExecuteAsync(); Assert.Equal("Recording", f.Recorder.Snapshot.State.ToString());
        Assert.Contains("bản quay vẫn bình thường", (string)f.Shell.Record.SubtitleWarning);
        f.Now = 4_000_000; await (Task)f.Shell.StopCommand.ExecuteAsync();
        Assert.Equal("Ready", f.Recorder.Snapshot.State.ToString()); Assert.True((bool)f.Shell.Result.CopyCommand.CanExecute(null));
        Assert.True((bool)f.Shell.Result.SaveCommand.CanExecute(null)); Assert.Contains("Lỗi:", (string)f.Shell.Result.SubtitleStatus);
    });

    private sealed class Devices : ILiveAudioDevices { public IReadOnlyList<LiveAudioDevice> List() => []; }
    private sealed class Service : ILiveSubtitleService
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource StopEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? PendingStop;
        public IReadOnlyList<SubtitleCue> Cues = [];
        public bool IsRunning => false;
        public event Action<SubtitleCue>? CueChanged { add { } remove { } }
        public event Action<LiveStatus>? StatusChanged { add { } remove { } }
        public Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default) { Entered.TrySetResult(); return Task.CompletedTask; }
        public Task StopAsync() { StopEntered.TrySetResult(); return PendingStop?.Task ?? Task.CompletedTask; }
        public IReadOnlyList<SubtitleCue> SnapshotFinalCues() => Cues;
    }
    private sealed class Capture : ILiveAudioCapture
    {
        public event Action<LiveAudioBlock>? BlockCaptured { add { } remove { } }
        public event Action<string>? Faulted { add { } remove { } }
        public Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Save : IRecordedSubtitleService
    {
        public Task<SubtitleResult> SaveRecordedCuesAsync(string mediaArtifactId, IReadOnlyList<SubtitleCue> cues, bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SubtitleResult(true, "json", [], cues.Count, null));
    }

    [Fact]
    public Task Main_ready_and_copy_save_finish_before_live_stop_with_final_cue_pending() => Headless(async () =>
    {
        using var f = new Fixture();
        var service = new Service { PendingStop = new(TaskCreationOptions.RunContinuationsAsynchronously),
            Cues = [new("one", 0, 1_000_000, "hello", null, "en", 1, SubtitleCueStatus.TranslationPending)] };
        dynamic live = Activator.CreateInstance(Ui("ViewModels.LiveSubtitleViewModel"), service, new Devices(),
            new Action<Action>(a => a()), new Func<Task<string?>>(() => Task.FromResult<string?>(null)), new Action(() => { }), new Action(() => { }))!;
        dynamic gateway = Ui("Services.Ai.SubtitleGateway").GetMethod("For")!.Invoke(null, [(object)f.Shell])!; gateway.Live = live;
        var capture = (ILiveAudioCapture)Activator.CreateInstance(Ui("Services.Ai.RecordingSubtitleCapture"), new Capture())!;
        // Queue result notifications for the test thread, mirroring the Dispatcher without opening a window.
        var callbacks = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        dynamic coordinator = Activator.CreateInstance(Ui("Services.Ai.RecordingSubtitleCoordinator"), (object)f.Recorder, service, new Save(), capture,
            new Func<bool>(() => false), new Action<Action>(callbacks.Enqueue), new Action<string>(_ => { }), new Action<bool>(_ => { }), new Func<long>(() => f.Now), TimeSpan.FromSeconds(10))!;
        f.Shell.ConfigureRecordingSubtitles(coordinator); f.Shell.Record.RecordingSubtitlesEnabled = true;
        await (Task)f.Shell.StartCommand.ExecuteAsync(); await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await capture.StartAsync(LiveAudioSourceKind.SystemLoopback, null); f.Now = 5_000_000;
        await ((Task)f.Shell.StopCommand.ExecuteAsync()).WaitAsync(TimeSpan.FromSeconds(5));
        await service.StopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same((object)f.Shell.Result, (object)f.Shell.CurrentPage);
        Assert.Equal("Đang hoàn tất…", (string)f.Shell.Result.SubtitleStatus); Assert.True(f.Shows > 0);
        await (Task)f.Shell.Result.CopyCommand.ExecuteAsync(); await (Task)f.Shell.Result.SaveCommand.ExecuteAsync();
        Assert.False(service.PendingStop.Task.IsCompleted);
        service.PendingStop.TrySetResult(); await ((Task)coordinator.Completion).WaitAsync(TimeSpan.FromSeconds(5));
        while (callbacks.TryDequeue(out var callback)) callback();
        Assert.Equal("Đã có 1 câu", (string)f.Shell.Result.SubtitleStatus);
        await (Task)live.ShutdownAsync(); await capture.DisposeAsync();
    });
}
