using NeveMedia.Desktop.ViewModels;
using Wpf.Ui.Controls;

namespace NeveMedia.Desktop.Views;

public partial class SettingsWindow : FluentWindow
{
    public SettingsWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachCaptureSettings();
        AttachCaptureSettings();
    }
    private void AttachCaptureSettings()
    {
        // Capture settings live in their own module; host them here when the capture service is attached to the shell.
        if (DataContext is SettingsViewModel model && Services.Capture.CaptureGateway.For(model.Shell) is { } capture)
            CaptureSettingsHost.Content = new Capture.CaptureSettingsView { DataContext = capture.Settings };
        else CaptureSettingsHost.Content = null;
    }
    public void OpenTab(string? tab)
    {
        if (DataContext is SettingsViewModel model) model.SelectTab(tab);
    }
    private async void UpdateSourceLostFocus(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel { Update: { } update }) await update.SaveSourceAsync();
    }
}
