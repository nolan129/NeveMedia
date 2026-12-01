using System.Reflection;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

public class PostRecSubsPresentationTests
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
        }) { IsBackground = true, Name = "PostRecSubs headless resources" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });
    private static Task Headless(Func<Task> test, [System.Runtime.CompilerServices.CallerMemberName] string testName = "")
    {
        // Existing LibraryRenderTests owns the one WPF Application allowed per AppDomain.
        // Run these string-resource-only checks in their own testhost; never alter that old test.
        if (Environment.GetEnvironmentVariable("NEVEMEDIA_POSTRECSUBS_CHILD") != "1") return Isolated(testName);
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
        start.ArgumentList.Add("vstest"); start.ArgumentList.Add(typeof(PostRecSubsPresentationTests).Assembly.Location);
        start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName=NeveMedia.Windows.Tests.PostRecSubsPresentationTests." + testName);
        start.Environment["NEVEMEDIA_POSTRECSUBS_CHILD"] = "1";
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
        public readonly object Sharing;
        public Fixture()
        {
            var interaction = Proxy("IUserInteraction", method => method switch { "Confirm" => true, "ChooseSavePath" => "fake://saved", _ => Show() });
            var overlays = Proxy("IRecordingOverlays", _ => Task.FromResult(true));
            Recorder = Activator.CreateInstance(Ui("Services.FakeRecordingController"), new Func<long>(() => Now), false)!;
            var sharing = Activator.CreateInstance(Ui("Services.FakeSharingController"), interaction)!;
            Sharing = sharing;
            Shell = Activator.CreateInstance(Ui("ViewModels.MainViewModel"), Recorder, sharing,
                Activator.CreateInstance(Ui("Services.FakeCaptureSourceProvider"))!, interaction, overlays, null)!;
            Shell.Record.CountdownIndex = 0;
        }
        private object? Show() { Shows++; return null; }
        public void Dispose() { ((IDisposable)Shell).Dispose(); ((IDisposable)Recorder).Dispose(); }
    }


    private sealed class Engine : ISubtitleService
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<SubtitleResult> Output = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SubtitleRequest? Request;
        public int Calls;
        public IProgress<SubtitleProgress>? Progress;
        public async Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null,
            IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default)
        {
            Request = request; Progress = progress; Calls++; Entered.TrySetResult();
            return await Output.Task.WaitAsync(cancellationToken);
        }
        public Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SubtitleCue>>([SubtitleFixture.Cue("one")]);
        public void Complete(int count = 3, string? warning = null) => Output.TrySetResult(new(true, "cues",
            [new("srt", "srt-child", "fixture.srt"), new("vtt", "vtt-child", "fixture.vtt"), new("txt", "txt-child", "fixture.txt")], count, warning));
    }
    [Fact]
    public Task Shell_windows_and_settings_do_not_replace_player_or_interrupt_recording() => Headless(async () =>
    {
        using var f = new Fixture();
        var requests = new List<(string Key, string? Tab)>();
        Action<string, string?> requested = (key, tab) => requests.Add((key, tab));
        ((object)f.Shell).GetType().GetEvent("WindowRequested")!.AddEventHandler(f.Shell, requested);
        int launches = 0;
        f.Shell.CaptureLauncher = new Action(() => launches++);
        Assert.True((bool)f.Shell.OpenCaptureCommand.CanExecute(null));
        f.Shell.OpenCaptureCommand.Execute(null); Assert.Equal(1, launches);
        object playback = f.Shell.Playback;
        await (Task)f.Shell.StartCommand.ExecuteAsync();
        Assert.False((bool)f.Shell.OpenCaptureCommand.CanExecute(null));
        f.Shell.OpenCaptureCommand.Execute(null); Assert.Equal(1, launches);
        f.Shell.OpenWindow("recent"); f.Shell.OpenWindow("editor:trim"); f.Shell.OpenWindow("subtitles");
        f.Shell.OpenSettings("models");
        Assert.Equal(("settings", "models"), requests[^1]);
        Assert.Equal(5, (int)f.Shell.Settings.SelectedTabIndex);
        Assert.Equal(1, (int)f.Shell.Editor.TabIndex);
        Assert.True((bool)f.Shell.IsRecordingActive); Assert.Same(playback, (object)f.Shell.Playback);
        f.Now = 3_000_000; await (Task)f.Shell.StopCommand.ExecuteAsync();
        Assert.Equal("recording-edit", requests[^1].Key);
        Assert.True((bool)f.Shell.OpenCaptureCommand.CanExecute(null));
        f.Shell.OpenSettings("translation");
        Assert.Equal(4, (int)f.Shell.Settings.SelectedTabIndex); Assert.Equal(2, (int)f.Shell.Settings.SubtitleTabIndex);
    });
    private static dynamic Connect(Fixture f, Engine engine, bool installed = true, bool gpu = true, IAiRuntimeProbe? runtime = null)
    {
        dynamic gateway = Ui("Services.Ai.SubtitleGateway").GetMethod("For")!.Invoke(null, [(object)f.Shell])!;
        var models = new SubtitleFixture.Models();
        models.Values.Add(SubtitleFixture.Model("qwen", ModelKind.Translation));
        if (!installed) models.Values.Clear();
        var probe = new SubtitleFixture.Probe { Value = new(true, "fixture", gpu, null, null) };
        gateway.Configure(engine, models, runtime ?? probe, (dynamic)f.Sharing, "fixture://models");
        return gateway;
    }
    private static async Task Ready(Fixture f, bool audio = true, bool auto = false)
    {
        f.Shell.Record.SystemAudio = audio; f.Shell.Record.Microphone = false; f.Shell.Record.AutoSubtitlesEnabled = auto;
        await (Task)f.Shell.StartCommand.ExecuteAsync(); f.Now += 5_000_000;
        await (Task)f.Shell.StopCommand.ExecuteAsync();
    }
    private static async Task Drain() => await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    private static async Task Done(Fixture f, string? id = null)
    {
        await ((Task)f.Shell.RecordedSubtitles.Completion(id ?? (string)f.Shell.Result.Artifact.Id)).WaitAsync(TimeSpan.FromSeconds(10));
        await Drain();
    }
    [Fact]
    public Task Create_uses_video_auto_Vietnamese_file_engine_balanced_and_all_exports() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine);
        await Ready(f); dynamic result = f.Shell.Result;
        Assert.Equal("Chưa tạo", (string)result.SubtitleStatus); Assert.True((bool)result.ShowSubtitles);
        result.CreateSubtitlesCommand.Execute(null); await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((string)result.Artifact.Id, engine.Request!.SourceArtifactId);
        Assert.Equal("auto", engine.Request.SourceLanguage); Assert.Equal("vi", engine.Request.TargetLanguage);
        Assert.Equal("balanced", engine.Request.Profile); Assert.Equal(TranslationEngines.Qwen, engine.Request.TranslationEngine);
        Assert.True(engine.Request.ExportSrt && engine.Request.ExportVtt && engine.Request.ExportTxt);
        Assert.True((bool)result.SubtitlesBusy); Assert.False((bool)result.CreateSubtitlesCommand.CanExecute(null));
        engine.Progress!.Report(new(.4, 2_000_000, 1, "asr")); await Drain();
        Assert.Equal(40d, (double)result.SubtitleProgressPercent); Assert.Contains("Nhận dạng giọng nói", (string)result.SubtitleProgressText);
        engine.Progress.Report(new(.7, 3_000_000, 2, "translate")); await Drain();
        Assert.Contains("Dịch", (string)result.SubtitleProgressText); Assert.Contains("Thời gian", (string)result.SubtitleElapsed);
        engine.Complete(); await Done(f);
        Assert.Contains("3 câu", (string)result.SubtitleStatus); Assert.Equal("Tạo lại", (string)result.CreateSubtitlesLabel);
        foreach (string name in new[] { "SaveSrtCommand", "SaveVttCommand", "SaveTxtCommand", "EditSubtitlesCommand", "ExportSubtitledVideoCommand" })
            Assert.True(((System.Windows.Input.ICommand)((object)result).GetType().GetProperty(name)!.GetValue(result)!).CanExecute(null));
    });
    [Fact]
    public Task Pending_job_allows_copy_save_navigation_and_next_recording_and_preserves_both_artifacts() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine);
        await Ready(f); dynamic result = f.Shell.Result; object first = result.Artifact; string firstId = result.Artifact.Id;
        result.CreateSubtitlesCommand.Execute(null); await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((bool)result.CopyCommand.CanExecute(null)); Assert.True((bool)result.SaveCommand.CanExecute(null));
        await (Task)result.CopyCommand.ExecuteAsync(); await (Task)result.SaveCommand.ExecuteAsync();
        Assert.False(engine.Output.Task.IsCompleted);
        f.Shell.OpenWindow("player"); f.Shell.OpenWindow("result"); Assert.True((bool)result.SubtitlesBusy);
        await Ready(f); string secondId = result.Artifact.Id; Assert.NotEqual(firstId, secondId);
        Assert.Equal("Chưa tạo", (string)result.SubtitleStatus);
        f.Shell.OpenWindow("player"); engine.Complete(7); await Done(f, firstId);
        Assert.Contains("Đã tạo xong phụ đề cho bản quay (7 câu)", (string)f.Shell.Notice);
        Assert.Equal(1, (int)f.Shell.SubtitleNotices.Count);
        f.Shell.SubtitleNotices[0].OpenCommand.Execute(null);
        Assert.Same(first, (object)result.Artifact); Assert.Contains("7 câu", (string)result.SubtitleStatus);
        result.Load(result.Artifact); Assert.Contains("7 câu", (string)result.SubtitleStatus);
        Assert.Equal("NotCreated", f.Shell.RecordedSubtitles.Find(secondId).State.ToString());
    });
    [Fact]
    public Task Cancel_keeps_video_shareable_and_retry_available() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine); await Ready(f);
        dynamic result = f.Shell.Result; result.CreateSubtitlesCommand.Execute(null);
        await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        result.CancelSubtitlesCommand.Execute(null); await Done(f);
        Assert.Equal("Đã hủy tạo phụ đề", (string)result.SubtitleStatus);
        Assert.Equal("Thử lại", (string)result.CreateSubtitlesLabel); Assert.False((bool)result.HasSubtitles);
        Assert.True((bool)result.CopyCommand.CanExecute(null)); Assert.True((bool)result.SaveCommand.CanExecute(null));
        Assert.Equal(0, (int)f.Shell.SubtitleNotices.Count);
        engine.Complete(); result.CreateSubtitlesCommand.Execute(null); await Done(f);
        Assert.Equal(2, engine.Calls); Assert.True((bool)result.HasSubtitles);
    });
    [Fact]
    public Task Missing_models_opens_setup_and_retry_uses_current_configuration() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); dynamic gateway = Connect(f, engine, installed: false);
        await Ready(f); dynamic result = f.Shell.Result; result.CreateSubtitlesCommand.Execute(null); await Done(f);
        Assert.Equal(0, engine.Calls); Assert.True((bool)result.SubtitlesNeedSetup); Assert.Contains("Còn thiếu", (string)result.SubtitleStatus);
        Assert.Contains("thất bại", (string)f.Shell.Notice); result.SubtitleModelsCommand.Execute(null);
        Assert.True((bool)gateway.ModelsRequested); Assert.Equal("settings", (string)f.Shell.LastOpenedWindow); Assert.Equal("models", (string)f.Shell.SettingsTab);
        Connect(f, engine); engine.Complete(); result.CreateSubtitlesCommand.Execute(null); await Done(f);
        Assert.True((bool)result.HasSubtitles); Assert.False((bool)result.SubtitlesNeedSetup);
    });
    [Fact]
    public Task Busy_live_or_other_file_returns_clear_reason_without_calling_AI() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); dynamic gateway = Connect(f, engine);
        gateway.AdditionalAiBusy = new Func<bool>(() => true); await Ready(f);
        dynamic result = f.Shell.Result; result.CreateSubtitlesCommand.Execute(null); await Drain();
        Assert.Contains("AI đang bận", (string)result.SubtitleStatus); Assert.False((bool)result.SubtitlesBusy);
        Assert.Equal(0, engine.Calls); Assert.False((bool)result.SubtitlesNeedSetup);
        Assert.True((bool)result.CopyCommand.CanExecute(null)); Assert.True((bool)result.SaveCommand.CanExecute(null));
        gateway.AdditionalAiBusy = new Func<bool>(() => false); result.CreateSubtitlesCommand.Execute(null);
        await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        string firstId = result.Artifact.Id; await Ready(f); string secondId = result.Artifact.Id;
        result.CreateSubtitlesCommand.Execute(null); Assert.Contains("AI đang bận", (string)result.SubtitleStatus);
        Assert.Equal(1, engine.Calls); Assert.True((bool)f.Shell.RecordedSubtitles.Find(firstId).IsBusy);
        engine.Complete(); await Done(f, firstId);
        Assert.Contains("AI đang bận", (string)result.SubtitleStatus); Assert.Equal(secondId, (string)result.Artifact.Id);
    });
    [Fact]
    public Task Backend_failure_and_no_speech_are_reported_and_retriable() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine); await Ready(f);
        dynamic result = f.Shell.Result; result.CreateSubtitlesCommand.Execute(null);
        await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); engine.Output.TrySetException(new IOException("Mất kết nối AI")); await Done(f);
        Assert.Contains("Mất kết nối AI", (string)result.SubtitleStatus); Assert.Equal("Thử lại", (string)result.CreateSubtitlesLabel);
        Assert.False((bool)result.HasSubtitles); Assert.Contains("thất bại", (string)f.Shell.Notice);
        var empty = new Engine(); Connect(f, empty); empty.Complete(0, "Không nhận được lời thoại");
        result.CreateSubtitlesCommand.Execute(null); await Done(f);
        Assert.Contains("0 câu", (string)result.SubtitleStatus); Assert.Contains("Không nhận được lời thoại", (string)result.SubtitleStatus);
    });
    [Fact]
    public Task Auto_runs_only_after_ready_when_enabled_and_audio_exists() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine);
        f.Shell.Record.AutoSubtitlesEnabled = true;
        await (Task)f.Shell.StartCommand.ExecuteAsync(); Assert.Equal(0, engine.Calls);
        f.Now = 5_000_000; await (Task)f.Shell.StopCommand.ExecuteAsync();
        await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Ready", f.Recorder.Snapshot.State.ToString());
        Assert.True((bool)f.Shell.Result.CopyCommand.CanExecute(null));
        string id = f.Shell.Result.Artifact.Id; await (Task)f.Shell.HandleReady(f.Shell.Result.Artifact);
        Assert.Equal(1, engine.Calls); engine.Complete(); await Done(f, id);
        await Ready(f, auto: false); Assert.Equal(1, engine.Calls);
        await Ready(f, audio: false, auto: true); Assert.Equal(1, engine.Calls);
        Assert.Equal("Bản quay không có âm thanh nên không tạo được phụ đề", (string)f.Shell.Result.SubtitleStatus);
        Assert.False((bool)f.Shell.Result.CreateSubtitlesCommand.CanExecute(null));
    });
    [Fact]
    public Task Switch_defaults_off_locks_without_audio_and_persists_in_order() => Headless(async () =>
    {
        using var f = new Fixture(); dynamic record = f.Shell.Record;
        Assert.False((bool)record.AutoSubtitlesEnabled); record.SystemAudio = false;
        Assert.False((bool)record.CanAutoSubtitles); Assert.Contains("Bật âm thanh", (string)record.AutoSubtitlesHint);
        record.Microphone = true; Assert.True((bool)record.CanAutoSubtitles); Assert.Contains("không ảnh hưởng", (string)record.AutoSubtitlesHint);
        var saved = new List<bool>(); var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        record.ConfigureAutoSubtitles(false, new Func<bool, Task>(async enabled => { if (enabled) await pending.Task; saved.Add(enabled); }));
        record.AutoSubtitlesEnabled = true; record.AutoSubtitlesEnabled = false; Assert.Empty(saved);
        pending.TrySetResult(); await (Task)record.FlushSubtitleSettingsAsync(); Assert.Equal(new[] { true, false }, saved);
    });
    [Fact]
    public Task CPU_uses_small_profile_and_shutdown_cancels_background_job() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine, gpu: false); await Ready(f);
        f.Shell.Result.CreateSubtitlesCommand.Execute(null); await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cpu", engine.Request!.Profile);
        await ((Task)f.Shell.RecordedSubtitles.ShutdownAsync()).WaitAsync(TimeSpan.FromSeconds(5)); await Drain();
        Assert.False((bool)f.Shell.Result.SubtitlesBusy); Assert.Equal("Đã hủy tạo phụ đề", (string)f.Shell.Result.SubtitleStatus);
    });
    [Fact]
    public Task File_engine_setting_is_NLLB_independent_of_live_choice() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); dynamic gateway = Connect(f, engine);
        dynamic translation = TranslationUiFixture.Settings(new(), new(), saved: new(TranslationEngines.Nllb, TranslationEngines.GoogleNmt));
        using var lifetime = (IDisposable)translation;
        await (Task)translation.InitializeAsync(); gateway.TranslationSettings = translation;
        await Ready(f); f.Shell.Result.CreateSubtitlesCommand.Execute(null);
        await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TranslationEngines.Nllb, engine.Request!.TranslationEngine);
        engine.Complete(); await Done(f);
    });
    [Fact]
    public Task Reservation_rejection_is_busy_and_success_releases_reservation_after_cancel() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine); await Ready(f);
        f.Shell.RecordedSubtitles.ReserveAi = new Func<IDisposable?>(() => null);
        f.Shell.Result.CreateSubtitlesCommand.Execute(null); await Drain();
        Assert.Contains("AI đang bận", (string)f.Shell.Result.SubtitleStatus); Assert.Equal(0, engine.Calls);
        var reservation = new Reservation();
        f.Shell.RecordedSubtitles.ReserveAi = new Func<IDisposable?>(() => reservation);
        f.Shell.Result.CreateSubtitlesCommand.Execute(null); await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(reservation.Released); f.Shell.Result.CancelSubtitlesCommand.Execute(null); await Done(f);
        Assert.True(reservation.Released);
    });
    private sealed class Reservation : IDisposable { public bool Released; public void Dispose() => Released = true; }

    private sealed class BlockingProbe : IAiRuntimeProbe
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult(); await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable");
        }
    }
    [Fact]
    public Task Cancel_during_runtime_preflight_finishes_without_starting_AI_and_allows_sharing() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); var probe = new BlockingProbe();
        Connect(f, engine, runtime: probe); await Ready(f);
        f.Shell.Result.CreateSubtitlesCommand.Execute(null); await probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((bool)f.Shell.Result.SubtitleIndeterminate);
        f.Shell.OpenWindow("player"); f.Shell.Result.CancelSubtitlesCommand.Execute(null); await Done(f);
        Assert.Equal(0, engine.Calls); Assert.Equal("Đã hủy tạo phụ đề", (string)f.Shell.Result.SubtitleStatus);
        Assert.True((bool)f.Shell.Result.CopyCommand.CanExecute(null)); Assert.True((bool)f.Shell.Result.SaveCommand.CanExecute(null));
    });
    [Fact]
    public Task Backend_model_disappearing_after_preflight_offers_model_settings() => Headless(async () =>
    {
        using var f = new Fixture(); var engine = new Engine(); Connect(f, engine); await Ready(f);
        f.Shell.Result.CreateSubtitlesCommand.Execute(null); await engine.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        engine.Output.TrySetResult(new(false, null, [], 0, "Chưa cài model dịch Qwen3-4B.")); await Done(f);
        Assert.True((bool)f.Shell.Result.SubtitlesNeedSetup); Assert.False((bool)f.Shell.Result.HasSubtitles);
        Assert.Equal("Thử lại", (string)f.Shell.Result.CreateSubtitlesLabel);
    });

}
