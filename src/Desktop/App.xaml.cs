using System.Windows;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop;

public partial class App : System.Windows.Application
{
    private readonly CompositionRoot root = new();
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        await root.Start(e.Args);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        root.Dispose();
        base.OnExit(e);
    }
}
