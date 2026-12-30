using System.Windows.Threading;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services;

internal sealed class LiveSubtitleOverlayController : IDisposable
{
    private readonly LiveSubtitleViewModel live;
    private readonly LiveOverlaySettingsViewModel settings;
    private readonly LiveSubtitlePresentation presentation = new(TimeProvider.System);
    private readonly DispatcherTimer timer;
    private LiveSubtitleOverlayWindow? window;
    public LiveSubtitleOverlayController(LiveSubtitleViewModel live, LiveOverlaySettingsViewModel settings)
    {
        this.live = live; this.settings = settings;
        live.CuePresented += Cue; live.Stopped += Stop; live.Announced += Announce; settings.PresentationChanged += Configure;
        timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += Tick;
    }
    private void EnsureWindow() { window ??= new(settings, presentation); timer.Start(); }
    private void Cue(SubtitleCue cue) { presentation.Accept(cue); EnsureWindow(); window!.Render(); }
    private void Announce(LiveNotice notice) { presentation.Announce(notice); EnsureWindow(); window!.Render(); }
    private void Configure()
    {
        if (settings.IsMoving) EnsureWindow();
        window?.Configure();
    }
    private void Tick(object? sender, EventArgs e)
    {
        window?.Render();
        // The last message of an ended session has faded out.
        if (window is not { IsVisible: true } && !live.IsRunning && !live.IsTransitioning && !settings.IsMoving) timer.Stop();
    }
    private void Stop()
    {
        presentation.Stop();
        if (presentation.IsVisible) { window?.Render(); return; }
        window?.HideImmediately(); if (!settings.IsMoving) timer.Stop();
    }
    public void Dispose()
    {
        timer.Stop(); timer.Tick -= Tick;
        live.CuePresented -= Cue; live.Stopped -= Stop; live.Announced -= Announce; settings.PresentationChanged -= Configure;
        window?.Close(); window = null;
    }
}
