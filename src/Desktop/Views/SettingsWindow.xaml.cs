using NeveMedia.Desktop.ViewModels;
using Wpf.Ui.Controls;

namespace NeveMedia.Desktop.Views;

public partial class SettingsWindow : FluentWindow
{
    public SettingsWindow() => InitializeComponent();
    public void OpenTab(string? tab)
    {
        if (DataContext is SettingsViewModel model) model.SelectTab(tab);
    }
}
