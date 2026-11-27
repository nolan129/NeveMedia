using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class SubtitlePage : UserControl
{
    public SubtitleJobViewModel? Job { get; private set; }
    public SubtitlePage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (Job is null && DataContext is SubtitlesViewModel page)
                Bind(SubtitleGateway.For(page.Shell).Job ?? new SubtitleJobViewModel(page.Shell));
            if (Job is not null && !Job.State.IsBusy) await Job.State.RefreshAvailability();
        };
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
