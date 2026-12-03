using System.ComponentModel;
using System.Windows;
using NeveMedia.Desktop.ViewModels;
using Wpf.Ui.Controls;

namespace NeveMedia.Desktop.Views;

public partial class UpdatePromptWindow : FluentWindow
{
    public UpdatePromptWindow() { InitializeComponent(); Closing += CancelDownload; }
    private void Later(object sender, RoutedEventArgs e) => Close();
    private void CancelDownload(object? sender, CancelEventArgs e)
    {
        if (DataContext is UpdateViewModel model) model.CancelCommand.Execute(null);
    }
}
