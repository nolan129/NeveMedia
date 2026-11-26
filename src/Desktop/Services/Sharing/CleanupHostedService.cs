using System.Threading.Channels;
using Microsoft.Win32;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;

namespace NeveMedia.Desktop.Services.Sharing;

public interface IResumeNotifications
{
    event EventHandler? Resumed;
}
public sealed class WindowsResumeNotifications : IResumeNotifications, IDisposable
{
    public event EventHandler? Resumed;
    public WindowsResumeNotifications() => SystemEvents.PowerModeChanged += OnPowerModeChanged;
    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    { if (e.Mode == PowerModes.Resume) Resumed?.Invoke(this, EventArgs.Empty); }
    public void Dispose() => SystemEvents.PowerModeChanged -= OnPowerModeChanged;
}
public sealed record CleanupRunStatus(CleanupReport? Report, IReadOnlyList<CleanupCandidate> Candidates, string? Error);

/// <summary>Explicit desktop lifetime; no new hosting package. Start once, DisposeAsync on full app exit.</summary>
public sealed class CleanupHostedService(ICleanupService cleanup, SharingService sharing, CleanupCoordinator coordinator,
    IResumeNotifications resume, TimeSpan? interval = null) : IAsyncDisposable
{
    private readonly Channel<bool> triggers = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? pump;
    private Timer? timer;
    private int disposed;
    public CleanupRunStatus Status { get; private set; } = new(null, [], null);
    // Raised on a background thread. UI subscribers must marshal to their dispatcher.
    public event EventHandler<CleanupRunStatus>? Changed;

    public Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (pump is not null) return started.Task;
        var period = interval ?? RetentionPolicy.CleanupInterval;
        if (period <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        resume.Resumed += OnResume;
        pump = Task.Run(RunAsync);
        timer = new Timer(_ => triggers.Writer.TryWrite(true), null, period, period);
        triggers.Writer.TryWrite(true); // Startup is mandatory, including when the window opens into tray.
        return started.Task;
    }
    public void RequestCleanup() => triggers.Writer.TryWrite(true);
    private void OnResume(object? sender, EventArgs args) => RequestCleanup();
    private async Task RunAsync()
    {
        try
        {
            await foreach (var _ in triggers.Reader.ReadAllAsync(stop.Token))
            {
                try
                {
                    await sharing.ReconcilePublishingAsync(stop.Token).ConfigureAwait(false);
                    var report = await cleanup.RunAsync(stop.Token).ConfigureAwait(false);
                    var candidates = await coordinator.PreviewAsync(stop.Token).ConfigureAwait(false);
                    Status = new(report, candidates, null);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception error) { Status = new(null, Status.Candidates, error.Message); }
                started.TrySetResult();
                try { Changed?.Invoke(this, Status); }
                catch (Exception error) { Status = Status with { Error = "Cleanup observer: " + error.Message }; }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { started.TrySetResult(); }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        resume.Resumed -= OnResume;
        if (timer is not null) await timer.DisposeAsync().ConfigureAwait(false);
        stop.Cancel();
        triggers.Writer.TryComplete();
        if (pump is not null) await pump.ConfigureAwait(false);
        stop.Dispose();
    }
}
