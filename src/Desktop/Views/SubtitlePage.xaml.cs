using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class SubtitlePage : UserControl
{
    public SubtitleJobViewModel? Job { get; private set; }
    private bool fileOpen;
    public SubtitlePage()
    {
        InitializeComponent();
        SubtitleTabs.SelectionChanged += async (sender, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, SubtitleTabs) && IsLoaded) await PrepareFileTabAsync();
        };
        Unloaded += (_, _) => fileOpen = false;
        Loaded += async (_, _) =>
        {
            if (Job is null && DataContext is SubtitlesViewModel page)
                Bind(SubtitleGateway.For(page.Shell).Job ?? new SubtitleJobViewModel(page.Shell));
            if (DataContext is SubtitlesViewModel subtitles)
            {
                LiveView.DataContext = SubtitleGateway.For(subtitles.Shell).Live;
                LiveUnavailable.Visibility = LiveView.DataContext is null ? Visibility.Visible : Visibility.Collapsed;
                LiveView.Visibility = LiveView.DataContext is null ? Visibility.Collapsed : Visibility.Visible;
                SubtitleTabs.SetBinding(TabControl.SelectedIndexProperty, new System.Windows.Data.Binding(nameof(SubtitlesViewModel.TabIndex)) { Source = subtitles, Mode = System.Windows.Data.BindingMode.TwoWay });
            }
            if (SubtitleTabs.SelectedIndex == 0 && LiveView.DataContext is not LiveSubtitleViewModel { IsRunning: true } && Job is { State.IsBusy: false })
                await Job.State.RefreshAvailability();
            await PrepareFileTabAsync();
        };
    }
    private async Task PrepareFileTabAsync()
    {
        if (SubtitleTabs.SelectedIndex != 0) { fileOpen = false; return; }
        if (fileOpen) return;
        fileOpen = true;
        if (LiveView.DataContext is LiveSubtitleViewModel live && Job is { State.IsBusy: false }) await live.PrepareAsync();
    }
    public void Bind(SubtitleJobViewModel job) { Job = job; Page.DataContext = job; }
    private void FileDragOver(object sender, DragEventArgs e)
    { e.Effects = Job?.CanEdit == true && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    private async void FileDropped(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Job is null || !Job.CanEdit || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths) return;
        try { await Job.LoadPath(paths[0]); } catch (Exception error) { Job.Fail(error); }
    }
}
