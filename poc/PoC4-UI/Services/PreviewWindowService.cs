using System.Windows;
using PoC4_UI.ViewModels;
using PoC4_UI.Views;

namespace PoC4_UI.Services;

// UI-only window lifetime. No recorder, clipboard or file operations.
public sealed class PreviewWindowService
{
    private FloatingRecorderWindow? window;
    public void Show(MainViewModel shell)
    {
        if (window is not null) { window.Activate(); return; }
        var owner = Application.Current.MainWindow;
        var overlay = new FloatingRecorderWindow { Owner = owner };
        overlay.DataContext = new FloatingRecorderViewModel(
            () => overlay.Close(),
            () => { overlay.Close(); shell.Navigate("result"); owner.Activate(); },
            () => { owner.Show(); owner.Activate(); });
        overlay.Closed += (_, _) => window = null;
        window = overlay;
        overlay.Show();
    }
}
