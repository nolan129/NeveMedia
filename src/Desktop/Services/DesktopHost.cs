using System.ComponentModel;
using System.Runtime.InteropServices;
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
    private readonly Forms.NotifyIcon tray;
    private GlobalHotkeys? hotkeys;
    private FloatingRecorderWindow? floating;
    private bool exiting, exitRequested;
    public DesktopHost(MainWindow window, MainViewModel model, IUserInteraction interaction)
    {
        this.window = window; this.model = model; this.interaction = interaction;
        Forms.ContextMenuStrip menu = new();
        menu.Items.Add(UiText.Get("OpenApp"), null, (_, _) => window.Dispatcher.Invoke(interaction.ShowMain));
        menu.Items.Add(UiText.Get("ExitCompletely"), null, (_, _) => window.Dispatcher.Invoke(Exit));
        tray = new() { Icon = System.Drawing.SystemIcons.Application, Text = UiText.Get("AppName"), Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => window.Dispatcher.Invoke(interaction.ShowMain);
        window.SourceInitialized += Initialized; window.Closing += Closing;
        model.PropertyChanged += ModelChanged;
    }
    private void Initialized(object? sender, EventArgs e) => hotkeys = new(new WindowInteropHelper(window).Handle, model);
    private void Closing(object? sender, CancelEventArgs e)
    {
        if (exiting) return;
        if (model.IsBusy)
        {
            e.Cancel = true; window.Hide(); model.Report("TrayHidden");
            tray.ShowBalloonTip(2500, UiText.Get("AppName"), UiText.Get("TrayHidden"), Forms.ToolTipIcon.Info);
        }
        else { exiting = true; Application.Current.Shutdown(); }
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.State)) return;
        tray.Text = UiText.Get(model.IsRecordingActive ? "TrayRecording" : "AppName");
        if (model.IsRecordingActive && floating is null) ShowFloating();
        else if (!model.IsRecordingActive && model.State != RecordingState.Finalizing && floating is not null)
        { floating.Close(); floating = null; }
    }
    private void ShowFloating()
    {
        floating = new() { DataContext = new FloatingRecorderViewModel(model), ShowActivated = false };
        floating.SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(floating).Handle;
            var extendedStyle = NativeMethods.GetWindowLongPtr(handle, -20);
            NativeMethods.SetWindowLongPtr(handle, -20, new(extendedStyle.ToInt64() | 0x08000000L | 0x80L)); // NOACTIVATE, TOOLWINDOW
            HwndSource.FromHwnd(handle)!.AddHook(FloatingHook);
            bool excluded = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && NativeMethods.SetWindowDisplayAffinity(handle, 0x11);
            int error = Marshal.GetLastWin32Error();
            if (!excluded || !NativeMethods.GetWindowDisplayAffinity(handle, out uint affinity) || affinity != 0x11)
                model.AddPlatformNotice(UiText.Format("CaptureExclusionFallback", error));
            var area = Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea;
            uint dpi = NativeMethods.GetDpiForWindow(handle);
            int width = (int)Math.Round(floating.Width * dpi / 96d), height = (int)Math.Round(floating.Height * dpi / 96d);
            NativeMethods.SetWindowPos(handle, new(-1), area.Right - width - 20, area.Top + 20, width, height, 0x0010 | 0x0040);
        };
        floating.Show();
    }
    private static nint FloatingHook(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return 3; } // MA_NOACTIVATE: clicks still reach buttons.
        if (message == 0x0084 && NativeMethods.GetWindowRect(window, out var rect))
        {
            int screenY = unchecked((short)((lParam.ToInt64() >> 16) & 0xffff));
            int dragHeight = (int)(30 * NativeMethods.GetDpiForWindow(window) / 96);
            if (screenY < rect.Top + dragHeight) { handled = true; return 2; } // Caption drag strip.
        }
        return 0;
    }
    private async void Exit()
    {
        if (exitRequested) return;
        exitRequested = true;
        try
        {
            if (model.IsBusy)
            {
                if (!interaction.Confirm("ConfirmExit")) return;
                if (model.IsRecordingActive) await model.StopCommand.ExecuteAsync();
                else if (model.IsPreparing)
                {
                    model.CancelPreparation();
                    for (int i = 0; model.IsPreparing && i < 100; i++) await Task.Delay(20);
                }
                if (model.IsBusy) return;
            }
            exiting = true; Application.Current.Shutdown();
        }
        catch (Exception error) { model.ReportError(error); }
        finally { exitRequested = false; }
    }
    public void Dispose()
    {
        exiting = true;
        model.PropertyChanged -= ModelChanged; window.Closing -= Closing; window.SourceInitialized -= Initialized;
        hotkeys?.Dispose(); floating?.Close(); tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose();
    }
}
