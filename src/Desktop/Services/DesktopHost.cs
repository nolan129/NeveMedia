using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services;

internal sealed class DesktopHost : IDisposable
{
    private readonly MainWindow window;
    private readonly MainViewModel model;
    private readonly IUserInteraction interaction;
    private Forms.NotifyIcon? tray;
    private bool disposed;
    private GlobalHotkeys? hotkeys;
    private FloatingRecorderWindow? floating;
    private Capture.RegionRecordingWindows? regionControls;
    private readonly RecordingBorderController border = new();
    private readonly CameraPreviewController cameraPreview = new();
    private bool exiting, exitRequested, trayHintShown;
    private readonly Func<bool, Task> stopLive;
    public DesktopHost(MainWindow window, MainViewModel model, IUserInteraction interaction, Func<bool, Task>? stopLive = null)
    {
        this.window = window; this.model = model; this.interaction = interaction;
        this.stopLive = stopLive ?? (_ => Task.CompletedTask);
        // Loading Windows Forms takes about half a second: let the window appear first.
        window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => { if (!disposed) Tray(); });
        window.SourceInitialized += Initialized; window.Closing += Closing;
        if (System.Windows.Application.Current is { } app) app.SessionEnding += SessionEnding;
        model.PropertyChanged += ModelChanged;
        model.Settings.PropertyChanged += BorderSettingChanged;
        model.ExitRequested += Exit;
        model.PlatformNoticeRaised += PlatformNoticeRaised;
    }
    private Forms.NotifyIcon Tray()
    {
        if (tray is not null) return tray;
        Forms.ContextMenuStrip menu = new();
        menu.Items.Add(UiText.Get("OpenApp"), null, (_, _) => window.Dispatcher.Invoke(interaction.ShowMain));
        var captureItem = menu.Items.Add("Chụp / quay màn hình", null, (_, _) => window.Dispatcher.Invoke(() => model.OpenCaptureCommand.Execute(null)));
        menu.Opening += (_, _) => captureItem.Enabled = model.OpenCaptureCommand.CanExecute(null);
        menu.Items.Add(UiText.Get("ExitCompletely"), null, (_, _) => window.Dispatcher.Invoke(Exit));
        tray = new() { Icon = AppIcons.Tray(), Text = TrayText, Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => window.Dispatcher.Invoke(interaction.ShowMain);
        return tray;
    }
    private string TrayText => UiText.Get(model.IsRecordingActive ? "TrayRecording" : "AppName");
    // With the window hidden in the tray the status bar is invisible; surface problems (e.g. a blocked save) as a tray balloon.
    private void PlatformNoticeRaised(string message)
    {
        if (window.IsVisible || string.IsNullOrWhiteSpace(message)) return;
        string text = message.Length > 240 ? message[..240] + "…" : message;
        window.Dispatcher.BeginInvoke(() => { if (!disposed) Tray().ShowBalloonTip(5000, UiText.Get("AppName"), text, Forms.ToolTipIcon.Warning); });
    }
    private void Initialized(object? sender, EventArgs e) => hotkeys = new(new WindowInteropHelper(window).Handle, model);
    // Windows logoff/shutdown and the installer's Restart Manager (silent update) ask the app to end; never veto those by hiding to the tray.
    private void SessionEnding(object? sender, SessionEndingCancelEventArgs e) => exiting = true;
    private async Task HideToTrayAsync()
    {
        if (window.IsVisible)
        {
            // A hidden window must not keep playing audio the user can no longer stop.
            if (window.MainPlayer.DataContext is PlayerPlaybackViewModel { Snapshot.State: Player.PlayerState.Playing } player)
                _ = player.PlayPauseCommand.ExecuteAsync();
            window.Hide();
            if (!trayHintShown)
            {
                trayHintShown = true;
                Tray().ShowBalloonTip(2500, UiText.Get("AppName"), UiText.Get("TrayHidden"), Forms.ToolTipIcon.Info);
            }
        }
        await stopLive(false);
    }
    private async void Closing(object? sender, CancelEventArgs e)
    {
        if (exiting) return;
        e.Cancel = true;
        if (exitRequested) return;
        if (model.Settings.CloseToTray)
        {
            exitRequested = true;
            try { await HideToTrayAsync(); }
            catch (Exception error) { model.ReportError(error); }
            finally { exitRequested = false; }
            return;
        }
        exitRequested = true;
        try
        {
            if (!await NeveMedia.Desktop.Services.Ai.CueEditorCoordinator.For(model).TryCloseAsync()) return;
            var ai = Ai.SubtitleGateway.For(model);
            if (model.IsBusy || model.Batch.IsBusy || Capture.RecordingEditorSessions.IsBusy(model) || MediaTools.MediaEditorGateway.IsBusy(model) || ai.RecordedJobs.IsBusy ||
                ai.Job?.State.IsBusy == true || ai.PlayerJob?.State.IsBusy == true)
            {
                window.Hide(); model.Report("TrayHidden");
                Tray().ShowBalloonTip(2500, UiText.Get("AppName"), UiText.Get("TrayHidden"), Forms.ToolTipIcon.Info);
                await stopLive(false);
            }
            else
            {
                await stopLive(true); await model.Settings.FlushAsync();
                exiting = true; System.Windows.Application.Current.Shutdown();
            }
        }
        catch (Exception error) { model.ReportError(error); }
        finally { exitRequested = false; }
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.State) or nameof(MainViewModel.IsStarting) or nameof(MainViewModel.PlatformNotice))) return;
        UpdateBorder();
        cameraPreview.Sync(model);
        if (tray is not null) tray.Text = TrayText;
        bool showBar = model.IsRecordingActive || model.IsStarting;
        if (showBar && model.IsCaptureRecording && regionControls is null) regionControls = new(model);
        if (!showBar && regionControls is not null) { regionControls.Dispose(); regionControls = null; }
        if (showBar && !model.IsCaptureRecording && floating is null) ShowFloating();
        else if (!showBar && model.State != RecordingState.Finalizing && floating is not null)
        { floating.Close(); floating = null; }
    }
    private void BorderSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ShowRecordingBorder)) UpdateBorder();
        if (e.PropertyName == nameof(SettingsViewModel.ShowCameraPreview)) cameraPreview.Sync(model);
    }
    private void UpdateBorder()
    {
        bool visible = (model.IsCaptureRecording || model.Settings.ShowRecordingBorder) && (model.IsRecordingActive || model.IsStarting);
        if (visible && model.ActiveRequest is { } active) { border.Show(active); border.SetPaused(model.State == RecordingState.Paused); }
        else border.Hide();
    }
    private void ShowFloating()
    {
        floating = new() { DataContext = new FloatingRecorderViewModel(model), ShowActivated = false };
        FloatingRecorderInterop.Attach(floating, window, model.AddPlatformNotice);
        floating.Show();
    }
    private async void Exit()
    {
        if (exitRequested) return;
        exitRequested = true;
        try
        {
            if (!await NeveMedia.Desktop.Services.Ai.CueEditorCoordinator.For(model).TryCloseAsync()) return;
            if (model.IsBusy || model.Batch.IsBusy || Capture.RecordingEditorSessions.IsBusy(model) || MediaTools.MediaEditorGateway.IsBusy(model))
            {
                if (!interaction.Confirm("ConfirmExit")) return;
                await model.Batch.CancelAndWaitAsync();
                await Capture.RecordingEditorSessions.CancelAndWait(model);
                if (model.IsRecordingActive) await model.StopCommand.ExecuteAsync();
                else if (model.IsPreparing)
                {
                    model.CancelPreparation();
                    for (int i = 0; model.IsPreparing && i < 100; i++) await Task.Delay(20);
                }
                if (model.IsBusy || model.Batch.IsBusy || MediaTools.MediaEditorGateway.IsBusy(model)) return;
            }
            await stopLive(true); await model.Settings.FlushAsync();
            exiting = true; System.Windows.Application.Current.Shutdown();
        }
        catch (Exception error) { model.ReportError(error); }
        finally { exitRequested = false; }
    }
    public void Dispose()
    {
        exiting = disposed = true;
        if (System.Windows.Application.Current is { } app) app.SessionEnding -= SessionEnding;
        model.PropertyChanged -= ModelChanged; window.Closing -= Closing; window.SourceInitialized -= Initialized;
        model.Settings.PropertyChanged -= BorderSettingChanged;
        model.ExitRequested -= Exit; model.PlatformNoticeRaised -= PlatformNoticeRaised;
        model.Settings.FlushOverlayWrites();
        hotkeys?.Dispose(); border.Dispose(); cameraPreview.Dispose(); regionControls?.Dispose(); floating?.Close();
        if (tray is null) return;
        tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose();
    }
}

