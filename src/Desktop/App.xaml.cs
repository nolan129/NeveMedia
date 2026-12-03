using System.Windows;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop;

public partial class App : System.Windows.Application
{
    private readonly CompositionRoot root = new();
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark,
            Wpf.Ui.Controls.WindowBackdropType.None, false);
        await root.Start(e.Args);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        // Safety net: a teardown that hangs must never leave a window-less process behind. It would keep the single-instance lock
        // and make the installer fail with "could not be shut down". Child workers are in a kill-on-close job object.
        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(15));
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }) { IsBackground = true, Name = "NeveMedia shutdown watchdog" }.Start();
        root.Dispose();
        base.OnExit(e);
    }
}
