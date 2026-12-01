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
        root.Dispose();
        base.OnExit(e);
    }
}
