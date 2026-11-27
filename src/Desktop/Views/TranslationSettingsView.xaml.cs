using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class TranslationSettingsView : UserControl
{
    public TranslationSettingsView()
    {
        InitializeComponent();
        Loaded += async (_, _) => { if (DataContext is TranslationSettingsViewModel model) await model.RefreshAsync(); };
    }
    private async void SaveKey(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CloudTranslationEngineViewModel model, Tag: PasswordBox input } || model.IsBusy) return;
        try
        {
            var write = model.SaveKeyAsync(input.Password);
            input.Clear();
            await write;
        }
        finally { input.Clear(); }
    }
    private void ClearPassword(object sender, RoutedEventArgs e) => ((PasswordBox)sender).Clear();
}
