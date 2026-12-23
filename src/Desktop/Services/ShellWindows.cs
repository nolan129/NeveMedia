using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using Wpf.Ui.Controls;

namespace NeveMedia.Desktop.Services;

internal sealed class ShellWindows : IDisposable
{
    private readonly MainWindow owner;
    private readonly MainViewModel model;
    private readonly Dictionary<string, Window> windows = [];
    private readonly HashSet<Window> hiddenWithOwner = [];
    internal IReadOnlyDictionary<string, Window> Windows => windows;
    public ShellWindows(MainWindow owner, MainViewModel model)
    {
        this.owner = owner; this.model = model;
        model.WindowRequested += Open;
        owner.IsVisibleChanged += OwnerVisibilityChanged;
    }
    private void OwnerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!owner.IsVisible)
        {
            foreach (var window in windows.Values.Where(w => w.IsVisible && w.Owner == owner)) { hiddenWithOwner.Add(window); window.Hide(); }
        }
        else
        {
            foreach (var window in hiddenWithOwner.ToArray()) window.Show();
            hiddenWithOwner.Clear();
        }
    }
    /// <summary>
    /// With the main window out of sight (in the tray, minimized) a tool window opens on its own: asking for one from the player or the
    /// tray must not bring the main window up. Such a window stays independent until it is closed.
    /// </summary>
    internal void Open(string key, string? tab)
    {
        if (key == "recording-edit") key += ":" + model.RecordingEdit.Artifact!.Id;
        bool alone = !owner.IsVisible || owner.WindowState == WindowState.Minimized;
        if (!windows.TryGetValue(key, out var window))
        {
            window = key == "settings" ? new SettingsWindow { DataContext = model.Settings }
                : key.StartsWith("recording-edit:", StringComparison.Ordinal) ? new Views.Capture.RecordingEditWindow(model.RecordingEdit) : CreateTool(key);
            if (alone) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            else window.Owner = owner;
            windows.Add(key, window);
            window.Closed += (_, _) => { windows.Remove(key); hiddenWithOwner.Remove(window); if (key == "result") model.Result.Leave(); };
            if (key == "result") window.IsVisibleChanged += (_, _) => { if (window.IsVisible) model.Result.Enter(); else model.Result.Leave(); };
            // Mirror hidden verification windows without flashing an interactive tool window.
            window.ShowActivated = owner.ShowActivated; window.Opacity = owner.Opacity;
        }
        else if (alone && window.Owner is not null) { window.Owner = null; hiddenWithOwner.Remove(window); }
        if (window is SettingsWindow settings) settings.OpenTab(tab);
        if (key == "recent") _ = model.Recent.RefreshFiles();
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (window.ShowActivated) window.Activate();
    }
    private Window CreateTool(string key)
    {
        (string title, object content) = key switch
        {
            "recent" => ("File gần đây", new ContentControl { Content = model.Recent }),
            "batch" => ("Hàng đợi hàng loạt", new BatchView { DataContext = model.Batch }),
            "editor" => ("Nén / Cắt / Chuyển đổi", new ContentControl { Content = model.Editor }),
            "subtitles" => ("Phụ đề cho file khác · Trực tiếp", new ContentControl { Content = model.Subtitles }),
            "player-subtitles" => ("Phụ đề AI · Video đang phát", new PlayerSubtitlesView { DataContext = model.Playback }),
            "result" => ("Kết quả sau khi quay", new ContentControl { Content = model.Result }),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        var window = new FluentWindow
        {
            Title = title, Width = key == "player-subtitles" ? 620 : 1000, Height = 760,
            MinWidth = key == "player-subtitles" ? 480 : 820, MinHeight = key == "batch" ? 680 : 540,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowBackdropType = WindowBackdropType.None,
            Background = (System.Windows.Media.Brush)owner.FindResource("WindowBrush"),
            Foreground = (System.Windows.Media.Brush)owner.FindResource("ForegroundBrush"),
            Content = new Border { Background = (System.Windows.Media.Brush)owner.FindResource("WindowBrush"),
                Padding = key == "batch" ? new Thickness(24) : new Thickness(0),
                Child = key == "batch" ? (UIElement)content : new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = (System.Windows.Media.Brush)owner.FindResource("WindowBrush"),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(24) } }
        };
        // FluentWindow draws no caption buttons by itself: add the title bar (minimize / maximize / close).
        var body = (UIElement)window.Content; window.Content = null;
        var chrome = new Grid(); chrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); chrome.RowDefinitions.Add(new RowDefinition());
        chrome.Children.Add(new Wpf.Ui.Controls.TitleBar { Title = title }); Grid.SetRow(body, 1); chrome.Children.Add(body);
        window.Content = chrome;
        return window;
    }
    public void Dispose()
    {
        model.WindowRequested -= Open; owner.IsVisibleChanged -= OwnerVisibilityChanged;
        foreach (var window in windows.Values.ToArray()) window.Close();
        windows.Clear(); hiddenWithOwner.Clear();
    }
}
