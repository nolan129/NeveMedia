using System.Windows;
using System.Windows.Input;
using PoC4_UI.Mock;
using PoC4_UI.Services;

namespace PoC4_UI.ViewModels;

public sealed class NavigationItem(string key, string labelKey, string icon) : ObservableObject
{
    public string Key { get; } = key;
    public string Label => (string)Application.Current.FindResource(labelKey);
    public string Icon { get; } = icon;
    private bool selected;
    public bool IsSelected { get => selected; set => Set(ref selected, value); }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly PreviewWindowService preview = new();
    private readonly Dictionary<string, PageViewModel> pages;
    private PageViewModel currentPage;
    private string noticeKey = "DemoNotice";
    public MainViewModel()
    {
        Navigation = [new("home", "Home", "Home24"), new("record", "Record", "Record24"),
            new("player", "Player", "Play24"), new("subtitles", "Subtitles", "TextFont24"),
            new("recent", "Recent", "History24"), new("settings", "Settings", "Settings24")];
        pages = new()
        {
            ["home"] = new HomeViewModel(this), ["record"] = new RecordViewModel(this),
            ["result"] = new ResultViewModel(this), ["player"] = new PlayerViewModel(this),
            ["subtitles"] = new SubtitlesViewModel(this), ["editor"] = new EditorViewModel(this),
            ["recent"] = new RecentViewModel(this), ["settings"] = new SettingsViewModel(this)
        };
        currentPage = pages["home"];
        Navigation[0].IsSelected = true;
        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? "home"));
        PreviewRecordingCommand = new RelayCommand(_ => preview.Show(this));
        DemoCommand = new RelayCommand(_ => { noticeKey = "StaticActionNotice"; Changed(nameof(Notice)); });
    }
    public IReadOnlyList<NavigationItem> Navigation { get; }
    public PageViewModel CurrentPage { get => currentPage; private set => Set(ref currentPage, value); }
    public string Notice => (string)Application.Current.FindResource(noticeKey);
    public ICommand NavigateCommand { get; }
    public ICommand PreviewRecordingCommand { get; }
    public ICommand DemoCommand { get; }
    public void Navigate(string key)
    {
        if (key is "editor:trim" or "editor:compress")
        {
            ((EditorViewModel)pages["editor"]).TabIndex = key == "editor:trim" ? 1 : 0;
            key = "editor";
        }
        if (!pages.TryGetValue(key, out var page)) return;
        CurrentPage = page;
        string section = key switch { "result" => "record", "editor" => "player", _ => key };
        foreach (var item in Navigation) item.IsSelected = item.Key == section;
    }
}

public abstract class PageViewModel(MainViewModel shell) : ObservableObject
{
    public MainViewModel Shell { get; } = shell;
}
public sealed class HomeViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class ResultViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class PlayerViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class EditorViewModel(MainViewModel shell) : PageViewModel(shell)
{
    private int tabIndex;
    public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); }
}
public sealed class SettingsViewModel(MainViewModel shell) : PageViewModel(shell);
public sealed class RecordViewModel(MainViewModel shell) : PageViewModel(shell)
{
    private int sourceIndex;
    private bool systemAudio = true, microphone = true, cursor = true, clicks = true;
    public int SourceIndex { get => sourceIndex; set { if (Set(ref sourceIndex, value)) Changed(nameof(SourceDescription)); } }
    public string SourceDescription => SourceIndex switch
    {
        1 => SampleData.WindowSource, 2 => SampleData.RegionSource, _ => SampleData.ScreenSource
    };
    public bool SystemAudio { get => systemAudio; set => Set(ref systemAudio, value); }
    public bool Microphone { get => microphone; set => Set(ref microphone, value); }
    public bool Cursor { get => cursor; set => Set(ref cursor, value); }
    public bool Clicks { get => clicks; set => Set(ref clicks, value); }
}
public sealed class SubtitlesViewModel(MainViewModel shell) : PageViewModel(shell)
{
    private int tabIndex;
    public int TabIndex { get => tabIndex; set => Set(ref tabIndex, value); }
}
public sealed class RecentViewModel : PageViewModel
{
    private int filterIndex;
    public RecentViewModel(MainViewModel shell) : base(shell) => OpenCommand = new RelayCommand(_ => Shell.Navigate("player"));
    public int FilterIndex { get => filterIndex; set { if (Set(ref filterIndex, value)) Changed(nameof(Files)); } }
    public IReadOnlyList<RecentFile> Files => filterIndex switch
    {
        1 => SampleData.Files.Where(f => f.Status == "Đã lưu").ToArray(),
        2 => SampleData.Files.Where(f => f.Status == "Bản tạm").ToArray(),
        3 => SampleData.Files.Where(f => f.Status == "Đã mở").ToArray(),
        _ => SampleData.Files
    };
    public ICommand OpenCommand { get; }
}
