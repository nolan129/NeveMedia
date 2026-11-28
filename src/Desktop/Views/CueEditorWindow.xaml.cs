using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class CueEditorWindow : Window
{
    public CueEditorViewModel Editor { get; }
    private bool allowClose, closing;
    public CueEditorWindow(CueEditorViewModel editor)
    {
        Editor = editor; InitializeComponent(); DataContext = editor;
        Closing += OnClosing;
    }
    private void CommitGrid()
    {
        CuesGrid.CommitEdit(DataGridEditingUnit.Cell, true); CuesGrid.CommitEdit(DataGridEditingUnit.Row, true); Editor.CommitEdit();
    }
    public void CommitPendingEdits() => CommitGrid();
    public async Task<bool> TryCloseAsync()
    {
        if (closing || Editor.IsBusy) return false;
        closing = true;
        try
        {
            CommitGrid();
            if (Editor.HasUnsavedChanges)
            {
                var prompt = new CueEditorCloseDialog { Owner = this };
                prompt.ShowDialog();
                if (!await Editor.ConfirmCloseAsync(prompt.Choice)) return false;
            }
            allowClose = true; Close(); return true;
        }
        finally { closing = false; }
    }
    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (allowClose) return;
        args.Cancel = true;
        // Close only after WPF has completed this Closing event, even if no await actually yields.
        Dispatcher.BeginInvoke(new Action(async () => await TryCloseAsync()));
    }
    private void SelectedCuesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, CuesGrid)) return;
        Editor.CommitEdit(); Editor.Select(CuesGrid.SelectedItems.Cast<CueEditorRow>().Select(r => r.Id));
    }
    private void BeginningEdit(object sender, DataGridBeginningEditEventArgs e) => Editor.BeginEdit();
    private void CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    { Dispatcher.BeginInvoke(() => { if (e.EditAction == DataGridEditAction.Cancel) Editor.CancelEdit(); else Editor.CommitEdit(); }); }
    private void CaretChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { IsKeyboardFocusWithin: true, DataContext: CueEditorRow row } box || Editor.SelectedRow?.Id != row.Id) return;
        if (box.Tag as string == "Source") Editor.SourceSplitIndex = box.CaretIndex;
        else Editor.TranslationSplitIndex = box.CaretIndex;
    }
    private void CueClicked(object sender, MouseButtonEventArgs e)
    {
        var node = e.OriginalSource as DependencyObject;
        while (node is not null && node is not DataGridRow)
        { if (node is TextBox) return; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node); }
        if (node is DataGridRow { Item: CueEditorRow row }) Editor.RequestSeek(row.Id);
    }
}

internal sealed class CueEditorCloseDialog : Window
{
    public string Choice { get; private set; } = "cancel";
    public CueEditorCloseDialog()
    {
        Title = "Phụ đề chưa lưu"; Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("PanelBrush");
        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Lưu các thay đổi thành bản phụ đề mới trước khi đóng?", TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var (label, choice) in new[] { ("Lưu", "save"), ("Bỏ", "discard"), ("Hủy", "cancel") })
        {
            var button = new Button { Content = label, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(6, 0, 0, 0), IsCancel = choice == "cancel" };
            button.Click += (_, _) => { Choice = choice; DialogResult = choice != "cancel"; }; buttons.Children.Add(button);
        }
        content.Children.Add(buttons); Content = content;
    }
}
