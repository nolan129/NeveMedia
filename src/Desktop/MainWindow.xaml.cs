using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.ViewModels;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace NeveMedia.Desktop;

public partial class MainWindow : FluentWindow
{
    private MainViewModel? model;
    internal ShellWindows? ToolWindows { get; private set; }
    private (WindowStyle Style, ResizeMode Resize, WindowState State, Rect Bounds)? restored;
    public MainWindow()
    {
        InitializeComponent();
        Loaded += LoadedWindow;
        Closed += (_, _) =>
        {
            PlayerActivation.FileRequested -= Requested;
            if (model is not null) model.Playback.PropertyChanged -= PlaybackChanged;
            ToolWindows?.Dispose();
        };
    }
    /// <summary>Started hidden, the application must be able to show a tool window although this window has never been shown.</summary>
    internal void CreateToolWindows(MainViewModel value) => ToolWindows ??= new(this, value);
    private async void LoadedWindow(object sender, RoutedEventArgs e)
    {
        if (model is not null || DataContext is not MainViewModel value) return;
        model = value;
        model.Playback.ConnectEditor(model);
        CreateToolWindows(model);
        ShellInputBindings.Install(this, model);
        model.Playback.PropertyChanged += PlaybackChanged;
        PlayerActivation.FileRequested += Requested;
        await ConsumeRequest();
    }
    private async void Requested(MainViewModel value) { if (ReferenceEquals(value, model)) await ConsumeRequest(); }
    private async Task ConsumeRequest()
    {
        if (model is null || PlayerActivation.Take(model) is not string path) return;
        try
        {
            await model.Playback.Open(path);
            if (CueEditorPlayerLink.For(model).Take(path) is { } position) await model.Playback.SeekCueWhenReady(path, position);
            if (PlayerSubtitleActivation.Take(model, path) is { } subtitle) await model.Playback.LoadGeneratedSubtitle(subtitle);
        }
        catch (Exception error) { model.Playback.Fail(error); }
    }
    private void PlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlayerPlaybackViewModel.Snapshot) || model is null) return;
        if (model.Playback.Snapshot.Fullscreen && restored is null)
        {
            restored = (WindowStyle, ResizeMode, WindowState, RestoreBounds);
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            PlayerTitleBar.Visibility = Visibility.Collapsed; PlayerMenu.Visibility = Visibility.Collapsed;
            ((Grid)Content).RowDefinitions[0].Height = new GridLength(0);
            FullscreenPlacement.CoverOwnerMonitor(this, this);
        }
        else if (!model.Playback.Snapshot.Fullscreen && restored is { } saved)
        {
            restored = null; WindowStyle = saved.Style; ResizeMode = saved.Resize;
            Left = saved.Bounds.Left; Top = saved.Bounds.Top; Width = saved.Bounds.Width; Height = saved.Bounds.Height;
            WindowState = saved.State;
            PlayerTitleBar.Visibility = Visibility.Visible; PlayerMenu.Visibility = Visibility.Visible;
            ((Grid)Content).RowDefinitions[0].Height = new GridLength(42);
        }
    }
    private async void RecentOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, RecentMenu) || model is null) return;
        RecentMenu.Items.Clear();
        try
        {
            var files = await model.Recent.GetMenuFiles();
            foreach (var file in files) RecentMenu.Items.Add(new MenuItem { Header = file.Name.Replace("_", "__"), ToolTip = file.Path, Command = file.OpenCommand });
            if (files.Count == 0) RecentMenu.Items.Add(new MenuItem { Header = "Chưa có file gần đây", IsEnabled = false });
        }
        catch (Exception error) { model.ReportError(error); RecentMenu.Items.Add(new MenuItem { Header = "Không tải được thư viện", IsEnabled = false }); }
        RecentMenu.Items.Add(new Separator());
        RecentMenu.Items.Add(new MenuItem { Header = "Xem tất cả file gần đây…", Command = model.OpenWindowCommand, CommandParameter = "recent" });
    }
}
