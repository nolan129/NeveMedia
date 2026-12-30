using System.ComponentModel;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

public sealed class LiveUiViewModelTests
{
    private static dynamic Create(LiveUiFakeService service, LiveUiFakeDevices? devices = null, string? unavailable = null,
        Action? models = null, Action? translation = null) => LiveUiDesktop.New("ViewModels.LiveSubtitleViewModel", service,
            devices ?? new LiveUiFakeDevices(), LiveUiDesktop.Dispatch, (Func<Task<string?>>)(() => Task.FromResult(unavailable)),
            models ?? (() => { }), translation ?? (() => { }));

    [Fact] public Task Start_stop_lock_commands_and_call_interfaces_off_dispatcher() => LiveUiDesktop.Sta(async () =>
    {
        int ui = Environment.CurrentManagedThreadId;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LiveUiFakeService { StartGate = start.Task, StopGate = stop.Task };
        var devices = new LiveUiFakeDevices(); dynamic vm = Create(service, devices);
        await (Task)vm.RefreshAsync(); Assert.NotEqual(ui, devices.ListThread);
        Task starting = (Task)vm.StartAsync(); await service.StartEntered.Task; await LiveUiDesktop.Drain();
        Assert.False((bool)vm.StartCommand.CanExecute(null)); Assert.True((bool)vm.StopCommand.CanExecute(null));
        Assert.False((bool)vm.CanEdit); Assert.Contains("Đang khởi động", (string)vm.Status);
        await (Task)vm.StartAsync(); Assert.Equal(1, service.Starts);
        start.SetResult(); await starting; await LiveUiDesktop.Drain();
        Assert.True((bool)vm.CanStop); Assert.Equal("Đang nghe", (string)vm.Status);
        Task stopping = (Task)vm.StopAsync(); await service.StopEntered.Task;
        Assert.False((bool)vm.CanStart); Assert.False((bool)vm.CanStop);
        stop.SetResult(); await stopping; await LiveUiDesktop.Drain();
        Assert.True((bool)vm.CanStart); Assert.False((bool)vm.IsRunning);
        Assert.NotEqual(ui, service.StartThread); Assert.NotEqual(ui, service.StopThread);
        await (Task)vm.ShutdownAsync();
    });

    private static List<string> Announcements(object vm)
    {
        var said = new List<string>();
        vm.GetType().GetEvent("Announced")!.AddEventHandler(vm, (Action<object>)(n => { dynamic notice = n; said.Add((string)notice.Title + "|" + (string)notice.Detail); }));
        return said;
    }

    [Fact] public Task Toggle_finds_a_runtime_installed_after_the_first_look_and_announces_every_outcome() => LiveUiDesktop.Sta(async () =>
    {
        string? missing = "Chưa tìm thấy Python AI."; int looks = 0;
        var service = new LiveUiFakeService(); dynamic vm = LiveUiDesktop.New("ViewModels.LiveSubtitleViewModel", service, new LiveUiFakeDevices(),
            LiveUiDesktop.Dispatch, (Func<Task<string?>>)(() => { looks++; return Task.FromResult<string?>(missing); }), () => { }, () => { });
        var said = Announcements((object)vm);
        await (Task)vm.ToggleAsync(); await LiveUiDesktop.Drain(); // Also before anything has asked for the runtime.
        Assert.Equal(0, service.Starts); Assert.Equal("Chưa bật được phụ đề trực tiếp|Chưa tìm thấy Python AI.", said[^1]);
        missing = null; await (Task)vm.ToggleAsync(); await LiveUiDesktop.Drain();
        Assert.Equal(1, service.Starts); Assert.Equal(2, looks); Assert.True((bool)vm.IsRunning);
        Assert.Contains(said, s => s.StartsWith("Đang bật phụ đề trực tiếp… 0 s"));
        Assert.StartsWith("Phụ đề trực tiếp đang nghe|", said[^1]);
        service.Status(new("speech", 0, null)); service.Status(new("listening", 0, null)); await LiveUiDesktop.Drain();
        Assert.Single(said, s => s.StartsWith("Phụ đề trực tiếp đang nghe"));
        await (Task)vm.ToggleAsync(); await LiveUiDesktop.Drain();
        Assert.Equal(1, service.Stops); Assert.False((bool)vm.IsRunning); Assert.Equal("Đã tắt phụ đề trực tiếp|", said[^1]);
        await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Toggle_waits_for_the_first_look_and_ignores_impatient_presses() => LiveUiDesktop.Sta(async () =>
    {
        var look = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LiveUiFakeService { StartGate = start.Task };
        dynamic vm = LiveUiDesktop.New("ViewModels.LiveSubtitleViewModel", service, new LiveUiFakeDevices(),
            LiveUiDesktop.Dispatch, (Func<Task<string?>>)(() => look.Task), () => { }, () => { });
        Task idle = (Task)vm.RefreshAsync(), toggle = (Task)vm.ToggleAsync();
        await (Task)vm.ToggleAsync(); Assert.Equal(0, service.Starts);
        look.SetResult(null); await idle; await service.StartEntered.Task; await LiveUiDesktop.Drain();
        await (Task)vm.ToggleAsync(); Assert.Equal(1, service.Starts); Assert.Equal(0, service.Stops);
        start.SetResult(); await toggle; await LiveUiDesktop.Drain(); Assert.True((bool)vm.IsRunning);
        await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Failures_are_announced_with_their_reason() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService { StartError = new InvalidOperationException("Chưa cài model nhận diện phù hợp.") };
        dynamic vm = Create(service); var said = Announcements((object)vm);
        await (Task)vm.ToggleAsync(); await LiveUiDesktop.Drain();
        Assert.Equal("Chưa bật được phụ đề trực tiếp|Chưa cài model nhận diện phù hợp.", said[^1]);
        service.StartError = null; await (Task)vm.ToggleAsync(); await LiveUiDesktop.Drain();
        service.Status(new("failed", 0, "Thiết bị âm thanh đã ngắt.")); await LiveUiDesktop.Drain();
        Assert.Equal("Phụ đề trực tiếp đã dừng|Thiết bị âm thanh đã ngắt.", said[^1]);
        await (Task)vm.ShutdownAsync();
    });

    [Theory]
    [InlineData("speech", 0, "Có tiếng nói")]
    [InlineData("degraded", 2.5, "Chậm (backlog 2")]
    [InlineData("failed", 0, "Lỗi")]
    [InlineData("stopped", 0, "Đã dừng")]
    public Task Status_is_marshaled_and_uses_Vietnamese(string state, double backlog, string label) => LiveUiDesktop.Sta(async () =>
    {
        int ui = Environment.CurrentManagedThreadId, notification = 0;
        var service = new LiveUiFakeService(); dynamic vm = Create(service);
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => { if (e.PropertyName == "Status") notification = Environment.CurrentManagedThreadId; };
        await Task.Run(() => service.Status(new(state, backlog, "Thông điệp từ service"))); await LiveUiDesktop.Drain();
        Assert.StartsWith(label, (string)vm.Status); Assert.Contains("Thông điệp từ service", (string)vm.Status);
        Assert.Equal(ui, notification); await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Cue_revisions_replace_in_place_partial_is_dim_and_gap_is_explicit() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService(); dynamic vm = Create(service);
        await (Task)vm.RefreshAsync(); await (Task)vm.StartAsync(); await LiveUiDesktop.Drain();
        var partial = new SubtitleCue("one", 0, 1_000_000, "hello", null, "en", 1, SubtitleCueStatus.Partial);
        await Task.Run(() => service.Cue(partial)); await LiveUiDesktop.Drain();
        Assert.Equal(1, (int)vm.Cues.Count); Assert.True((bool)vm.Cues[0].IsPartial); Assert.True((double)vm.Cues[0].Opacity < 1);
        await Task.Run(() => service.Cue(partial with { Revision = 2, Status = SubtitleCueStatus.Final, TranslatedText = "xin chào" }));
        await LiveUiDesktop.Drain();
        Assert.Equal(1, (int)vm.Cues.Count); Assert.False((bool)vm.Cues[0].IsPartial); Assert.Equal(1d, (double)vm.Cues[0].Opacity);
        Assert.Contains("xin chào", (string)vm.Cues[0].Text);
        service.Cue(partial); service.Cue(new("gap", 1_000_000, 2_000_000, "", null, "und", 1, SubtitleCueStatus.Gap));
        await LiveUiDesktop.Drain();
        Assert.Equal(2, (int)vm.Cues.Count); Assert.Contains("xin chào", (string)vm.Cues[0].Text);
        Assert.Equal("— bỏ qua đoạn do quá tải —", (string)vm.Cues[1].Text);
        await (Task)vm.ShutdownAsync(); service.Cue(partial with { Id = "after-close" }); await LiveUiDesktop.Drain();
        Assert.Equal(2, (int)vm.Cues.Count);
    });

    [Theory]
    [InlineData("Chưa cài model nhận diện phù hợp. Mở Cài đặt > Model & Tài nguyên.", true)]
    [InlineData("AI đang bận xử lý phụ đề file. Hãy chờ hoặc hủy job file trước.", false)]
    [InlineData("Chưa cài runtime AI. Mở Cài đặt > Model & Tài nguyên.", true)]
    public Task Start_error_is_preserved_and_never_fakes_running(string message, bool needsModels) => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService { StartError = new InvalidOperationException(message) }; dynamic vm = Create(service);
        await (Task)vm.RefreshAsync(); await (Task)vm.StartAsync(); await LiveUiDesktop.Drain();
        Assert.Equal("Lỗi · " + message, (string)vm.Status); Assert.False((bool)vm.IsRunning);
        Assert.Equal(needsModels, (bool)vm.NeedsModels); Assert.Equal(0, (int)vm.Cues.Count);
        await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Missing_runtime_disables_start_and_navigation_is_real_callback() => LiveUiDesktop.Sta(async () =>
    {
        int models = 0, translation = 0;
        var service = new LiveUiFakeService(); dynamic vm = Create(service, unavailable: "Chưa cài runtime AI.",
            models: () => models++, translation: () => translation++);
        await (Task)vm.RefreshAsync(); await (Task)vm.StartAsync();
        Assert.False((bool)vm.CanStart); Assert.Contains("runtime", (string)vm.UnavailableReason); Assert.Equal(0, service.Starts);
        vm.ModelsCommand.Execute(null); vm.TranslationCommand.Execute(null); Assert.Equal(1, models); Assert.Equal(1, translation);
        await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Device_defaults_filter_and_language_profile_map_to_contract() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService(); dynamic vm = Create(service); await (Task)vm.RefreshAsync();
        Assert.Null((string?)vm.SelectedDevice.Id); Assert.Equal(2, (int)vm.Devices.Count);
        vm.SelectedDevice = vm.Devices[1]; vm.SourceKindIndex = 1;
        Assert.Null((string?)vm.SelectedDevice.Id); Assert.Equal("mic", (string)vm.Devices[1].Id);
        vm.SelectedDevice = vm.Devices[1]; vm.SourceIndex = 2; vm.TargetIndex = 1; vm.ProfileIndex = 2;
        await (Task)vm.StartAsync();
        Assert.Equal(new LiveSubtitleRequest(LiveAudioSourceKind.Microphone, "mic", "zh", null, TranslationEngines.GoogleNmt, "cpu"), service.Request);
        await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Service_stop_locks_buttons_and_setup_notice_survives_listening_status() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService(); dynamic vm = Create(service);
        await (Task)vm.RefreshAsync(); await (Task)vm.StartAsync(); await LiveUiDesktop.Drain();
        service.Status(new("starting", 0, "Chưa cài model NLLB; chỉ chép chữ."));
        service.Status(new("listening", 0, null)); await LiveUiDesktop.Drain();
        Assert.Equal("Đang nghe", (string)vm.Status); Assert.Contains("NLLB", (string)vm.ServiceNotice); Assert.True((bool)vm.NeedsModels);
        service.Status(new("stopping", 0, null)); await LiveUiDesktop.Drain();
        Assert.True((bool)vm.IsTransitioning); Assert.False((bool)vm.CanStop); Assert.False((bool)vm.CanStart);
        await (Task)vm.ShutdownAsync();
    });

    [Theory]
    [InlineData("google-nmt", false, "Google NMT — chưa có key", true)]
    [InlineData("google-nmt", true, "Google NMT — đã có key", true)]
    [InlineData("gemini-flash-lite", true, "Gemini 3.5 Flash-Lite — đã có key", true)]
    [InlineData("nllb", false, "NLLB — offline", false)]
    public Task Engine_key_labels_and_privacy_are_explicit(string engine, bool key, string label, bool cloud) => LiveUiDesktop.Sta(async () =>
    {
        dynamic vm = Create(new LiveUiFakeService()); vm.UpdateEngine(engine, key, true);
        Assert.StartsWith(label, (string)vm.EngineLabel); Assert.Equal(cloud, ((string)vm.PrivacyWarning).Contains("gửi tới Google"));
        if (cloud && !key) Assert.Contains("NLLB offline", (string)vm.EngineLabel);
        vm.TargetIndex = 1; Assert.DoesNotContain("gửi tới Google", (string)vm.PrivacyWarning);
        await (Task)vm.ShutdownAsync();
    });

    [Fact] public Task Shutdown_during_start_cancels_then_releases_without_dispatcher_deadlock() => LiveUiDesktop.Sta(async () =>
    {
        var service = new LiveUiFakeService { StartGate = new TaskCompletionSource().Task }; dynamic vm = Create(service);
        await (Task)vm.RefreshAsync(); Task start = (Task)vm.StartAsync(); await service.StartEntered.Task;
        Task stop = (Task)vm.ShutdownAsync(); await stop; await start;
        Assert.False(service.IsRunning); Assert.Equal(1, service.Stops); Assert.False((bool)vm.CanStart);
    });

    [Fact] public Task Closing_to_tray_during_start_stops_but_allows_later_restart() => LiveUiDesktop.Sta(async () =>
    {
        var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new LiveUiFakeService { StartGate = new TaskCompletionSource().Task, StopGate = stopGate.Task }; dynamic vm = Create(service);
        await (Task)vm.RefreshAsync(); Task start = (Task)vm.StartAsync(); await service.StartEntered.Task;
        Task closing = (Task)vm.StopForCloseAsync(); await service.StopEntered.Task; await start; await LiveUiDesktop.Drain();
        Assert.True((bool)vm.IsTransitioning); Assert.False((bool)vm.CanStart); Assert.False((bool)vm.CanStop);
        stopGate.SetResult(); await closing; await LiveUiDesktop.Drain();
        Assert.False(service.IsRunning); Assert.True((bool)vm.CanStart);
        service.StartGate = Task.CompletedTask; await (Task)vm.StartAsync(); await LiveUiDesktop.Drain();
        Assert.True((bool)vm.IsRunning); await (Task)vm.ShutdownAsync();
    });
}
