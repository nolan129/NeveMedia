using System.Windows.Threading;

namespace NeveMedia.Desktop.Services;

/// <summary>
/// Ends the application when it has had no window and no work for a while. Only used when the tray process keeps the icon and the hotkeys;
/// it starts this application again on demand.
/// </summary>
internal sealed class IdleExit : IDisposable
{
    /// <summary>Long enough that several captures in a row do not each start the application.</summary>
    public static readonly TimeSpan Normal = TimeSpan.FromMinutes(5);
    /// <summary>Started only to tidy up (--maintenance).</summary>
    public static readonly TimeSpan Maintenance = TimeSpan.FromSeconds(10);
    private readonly DispatcherTimer timer;
    private readonly Func<bool> idle;
    private readonly Func<Task<bool>> leave;
    private readonly Countdown countdown;
    private bool leaving;
    public TimeSpan Grace { get => countdown.Grace; set => countdown.Grace = value; }

    public IdleExit(TimeSpan grace, Func<bool> idle, Func<Task<bool>> leave)
    {
        this.idle = idle; this.leave = leave;
        countdown = new(grace, Environment.TickCount64);
        timer = new(TimeSpan.FromSeconds(2), DispatcherPriority.Background, Tick, Dispatcher.CurrentDispatcher);
        timer.Start();
    }
    private async void Tick(object? sender, EventArgs e)
    {
        if (leaving || !countdown.Due(idle(), Environment.TickCount64)) return;
        leaving = true;
        try { if (!await leave()) countdown.Restart(Environment.TickCount64); }
        finally { leaving = false; }
    }
    public void Dispose() { timer.Stop(); timer.Tick -= Tick; }

    internal sealed class Countdown(TimeSpan grace, long now)
    {
        private long since = now;
        public TimeSpan Grace { get; set; } = grace;
        public void Restart(long now) => since = now;
        public bool Due(bool idle, long now)
        {
            if (!idle) since = now;
            return now - since >= Grace.TotalMilliseconds && idle;
        }
    }
}
