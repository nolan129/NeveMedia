using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

public sealed class WarmLiveViewModelTests
{
    private static dynamic Create(WarmUiService service, WarmUiTime time) => LiveUiDesktop.New("ViewModels.LiveSubtitleViewModel",
        service, new LiveUiFakeDevices(), LiveUiDesktop.Dispatch, (Func<Task<string?>>)(() => Task.FromResult<string?>(null)),
        (Action)(() => { }), (Action)(() => { }), time);

    [Fact]
    public Task Prepare_runs_off_ui_once_per_open_with_two_second_debounce() => LiveUiDesktop.Sta(async () =>
    {
        int ui = Environment.CurrentManagedThreadId;
        var service = new WarmUiService(); var time = new WarmUiTime(); dynamic vm = Create(service, time);
        await (Task)vm.OnOpenedAsync(); await (Task)vm.OnOpenedAsync();
        Assert.Equal(1, service.Prepares); Assert.NotEqual(ui, service.PrepareThread);
        vm.OnClosed(); await (Task)vm.OnOpenedAsync(); Assert.Equal(1, service.Prepares);
        time.Advance(2); vm.OnClosed(); await (Task)vm.OnOpenedAsync(); Assert.Equal(2, service.Prepares);
        time.Advance(2); await (Task)vm.PrepareAsync(); Assert.Equal(3, service.Prepares); // File-tab seam.
        await (Task)vm.RefreshAsync(); await (Task)vm.StartAsync(); await LiveUiDesktop.Drain();
        time.Advance(2); vm.OnClosed(); await (Task)vm.OnOpenedAsync(); Assert.Equal(3, service.Prepares);
        await (Task)vm.ShutdownAsync();
        time.Advance(2); vm.OnClosed(); await (Task)vm.OnOpenedAsync(); Assert.Equal(3, service.Prepares);
    });

    [Fact]
    public Task Prepare_failure_is_silent_and_does_not_disable_start() => LiveUiDesktop.Sta(async () =>
    {
        var service = new WarmUiService { FailPrepare = true }; dynamic vm = Create(service, new WarmUiTime());
        await (Task)vm.OnOpenedAsync(); await (Task)vm.RefreshAsync();
        Assert.True((bool)vm.CanStart); Assert.Equal("Đã dừng", (string)vm.Status);
        await (Task)vm.ShutdownAsync();
    });

    [Fact]
    public Task Elapsed_time_survives_step_changes_warns_after_sixty_seconds_and_stops_on_listening() => LiveUiDesktop.Sta(async () =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new WarmUiService(); service.Live.StartGate = release.Task;
        var time = new WarmUiTime(); dynamic vm = Create(service, time);
        await (Task)vm.RefreshAsync(); Task start = (Task)vm.StartAsync(); await service.Live.StartEntered.Task;
        await LiveUiDesktop.Drain();
        Assert.True((bool)vm.CanStop); Assert.False((bool)vm.CanStart);
        time.Advance(12); await LiveUiDesktop.Drain(); Assert.Equal("Đang khởi động… 12 s", (string)vm.Status);
        service.Live.Status(new("starting", 0, "Đang nạp model nhận dạng…")); await LiveUiDesktop.Drain();
        Assert.Equal("Đang khởi động… 12 s", (string)vm.Status); Assert.Contains("Đang nạp model", (string)vm.ServiceNotice);
        time.Advance(48); await LiveUiDesktop.Drain(); Assert.DoesNotContain("lâu bất thường", (string)vm.ServiceNotice);
        time.Advance(1); await LiveUiDesktop.Drain();
        Assert.Equal("Đang khởi động… 61 s", (string)vm.Status);
        Assert.Contains("Khởi động lâu bất thường; kiểm tra Cài đặt > Model & Tài nguyên", (string)vm.ServiceNotice);
        Assert.Equal(0, service.Live.Stops); Assert.True((bool)vm.NeedsModels);
        release.SetResult(); await start; await LiveUiDesktop.Drain();
        Assert.Equal("Đang nghe", (string)vm.Status); Assert.Equal(0, time.ActiveTimers);
        Assert.DoesNotContain("lâu bất thường", (string)vm.ServiceNotice);
        time.Advance(100); await LiveUiDesktop.Drain(); Assert.Equal("Đang nghe", (string)vm.Status);
        await (Task)vm.ShutdownAsync();
    });

    [Fact]
    public Task Stop_cancels_startup_locks_start_and_releases_timer() => LiveUiDesktop.Sta(async () =>
    {
        var service = new WarmUiService(); service.Live.StartGate = new TaskCompletionSource().Task;
        var time = new WarmUiTime(); dynamic vm = Create(service, time);
        await (Task)vm.RefreshAsync(); Task start = (Task)vm.StartAsync(); await service.Live.StartEntered.Task;
        await LiveUiDesktop.Drain(); Assert.True((bool)vm.StopCommand.CanExecute(null));
        Task stop = (Task)vm.StopAsync(); Assert.False((bool)vm.CanStart); Assert.False((bool)vm.CanStop);
        await stop; await start; await LiveUiDesktop.Drain();
        Assert.Equal(1, service.Live.Stops); Assert.False(service.IsRunning);
        Assert.Equal(0, time.ActiveTimers); Assert.True((bool)vm.CanStart);
        time.Advance(100); await LiveUiDesktop.Drain(); Assert.Equal("Đã dừng", (string)vm.Status);
        await (Task)vm.ShutdownAsync();
    });

    [Fact]
    public Task Stop_waits_for_cancelled_preparation_to_finish_cleanup() => LiveUiDesktop.Sta(async () =>
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new WarmUiService
        {
            Prepare = async ct =>
            {
                entered.SetResult();
                try { await Task.Delay(Timeout.Infinite, ct); }
                finally { cancelling.SetResult(); await cleanup.Task; }
            }
        };
        service.Live.StartGate = new TaskCompletionSource().Task;
        dynamic vm = Create(service, new WarmUiTime());
        Task prepare = (Task)vm.OnOpenedAsync(); await entered.Task;
        await (Task)vm.RefreshAsync(); Task start = (Task)vm.StartAsync(); await service.Live.StartEntered.Task;
        Task stop = (Task)vm.StopAsync();
        try
        {
            await cancelling.Task; await service.Live.StopEntered.Task; await LiveUiDesktop.Drain();
            Assert.False(stop.IsCompleted); Assert.False((bool)vm.CanStart);
        }
        finally { cleanup.SetResult(); }
        await prepare; await start; await stop; await (Task)vm.ShutdownAsync();
    });

    [Fact]
    public Task Shutdown_during_startup_disposes_timer_and_ignores_queued_ticks() => LiveUiDesktop.Sta(async () =>
    {
        var service = new WarmUiService(); service.Live.StartGate = new TaskCompletionSource().Task;
        var time = new WarmUiTime(); dynamic vm = Create(service, time);
        await (Task)vm.RefreshAsync(); Task start = (Task)vm.StartAsync(); await service.Live.StartEntered.Task;
        time.Advance(12); await (Task)vm.ShutdownAsync(); await start; await LiveUiDesktop.Drain();
        Assert.Equal(0, time.ActiveTimers); Assert.False((bool)vm.CanStart);
    });
}

internal sealed class WarmUiService : ILiveSubtitleService
{
    public LiveUiFakeService Live { get; } = new();
    public int Prepares, PrepareThread;
    public bool FailPrepare;
    public Func<CancellationToken, Task>? Prepare;
    public bool IsRunning => Live.IsRunning;
    public event Action<SubtitleCue>? CueChanged { add => Live.CueChanged += value; remove => Live.CueChanged -= value; }
    public event Action<LiveStatus>? StatusChanged { add => Live.StatusChanged += value; remove => Live.StatusChanged -= value; }
    public Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Prepares); PrepareThread = Environment.CurrentManagedThreadId;
        return Prepare?.Invoke(cancellationToken) ?? (FailPrepare ? Task.FromException(new InvalidOperationException("optional")) : Task.CompletedTask);
    }
    public Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default) => Live.StartAsync(request, cancellationToken);
    public Task StopAsync() => Live.StopAsync();
    public IReadOnlyList<SubtitleCue> SnapshotFinalCues() => [];
}

internal sealed class WarmUiTime : TimeProvider
{
    private long ticks;
    private readonly List<ClockTimer> timers = [];
    public int ActiveTimers => timers.Count(t => !t.Disposed);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => ticks;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ClockTimer(this, callback, state); timers.Add(timer); timer.Change(dueTime, period); return timer;
    }
    public void Advance(double seconds)
    {
        ticks += TimeSpan.FromSeconds(seconds).Ticks;
        foreach (var t in timers.Where(t => !t.Disposed && t.Due <= ticks).ToArray())
        { t.Due = t.Period < 0 ? long.MaxValue : ticks + t.Period; t.Callback(t.State); }
    }
    private sealed class ClockTimer(WarmUiTime clock, TimerCallback callback, object? state) : ITimer
    {
        public TimerCallback Callback { get; } = callback;
        public object? State { get; } = state;
        public long Due, Period;
        public bool Disposed;
        public bool Change(TimeSpan dueTime, TimeSpan period)
        { Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.ticks + dueTime.Ticks; Period = period.Ticks; return !Disposed; }
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
