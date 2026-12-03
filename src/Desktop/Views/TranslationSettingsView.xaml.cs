using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Text;
using Microsoft.Win32;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class TranslationSettingsView : UserControl
{
    public TranslationSettingsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is not TranslationSettingsViewModel model) return;
            if (model.Glossary is not null) await model.Glossary.InitializeAsync();
            await model.RefreshAsync();
        };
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
    private static GlossaryViewModel? GlossaryModel(object sender) => (sender as FrameworkElement)?.DataContext as GlossaryViewModel;
    private void NewGlossary(object sender, RoutedEventArgs e) => GlossaryModel(sender)?.NewEntry();
    private async void SaveGlossary(object sender, RoutedEventArgs e)
    { if (GlossaryModel(sender) is { } model) await model.SaveEntryAsync(); }
    private async void DeleteGlossary(object sender, RoutedEventArgs e)
    {
        if (GlossaryModel(sender) is not { CanEdit: true } model) return;
        var selected = GlossaryTable.SelectedItems.Cast<GlossaryEntry>().ToArray();
        if (selected.Length == 0) return;
        if (selected.Length > 1 && MessageBox.Show(Window.GetWindow(this), $"Xóa {selected.Length} thuật ngữ đã chọn?",
            "Xóa thuật ngữ", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await model.DeleteAsync(selected);
    }
    private async void ImportGlossary(object sender, RoutedEventArgs e)
    {
        if (GlossaryModel(sender) is not { CanEdit: true } model) return;
        var dialog = new OpenFileDialog { Filter = "CSV UTF-8 (*.csv)|*.csv", Title = "Nhập thuật ngữ" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 4 * 1024 * 1024) { model.ReportFileError(); return; }
            await model.ImportAsync(await File.ReadAllTextAsync(dialog.FileName, new UTF8Encoding(false, true)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException) { model.ReportFileError(); }
    }
    private async void ExportGlossary(object sender, RoutedEventArgs e)
    {
        if (GlossaryModel(sender) is not { CanEdit: true } model) return;
        var dialog = new SaveFileDialog { Filter = "CSV UTF-8 (*.csv)|*.csv", FileName = "thuat-ngu.csv", Title = "Xuất thuật ngữ" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { await File.WriteAllTextAsync(dialog.FileName, model.ExportCsv(), new UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { model.ReportFileError(); }
    }
}
