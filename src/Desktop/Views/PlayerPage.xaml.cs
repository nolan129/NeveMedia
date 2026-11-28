using System.Windows.Controls;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class PlayerPage : UserControl
{
    private readonly PlayerPlaybackViewModel playback = new();
    private MainViewModel? shell;
    public PlayerPage()
    {
        InitializeComponent(); Page.DataContext = playback;
        Loaded += async (_, _) =>
        {
            shell = (DataContext as PlayerViewModel)?.Shell;
            if (shell is not null) playback.ConnectEditor(shell);
            PlayerActivation.FileRequested += Requested;
            await ConsumeRequest();
        };
        Unloaded += (_, _) => { PlayerActivation.FileRequested -= Requested; shell = null; playback.Dispose(); };
    }
    private async void Requested(MainViewModel value) { if (ReferenceEquals(value, shell)) await ConsumeRequest(); }
    private async Task ConsumeRequest()
    {
        if (shell is not null && PlayerActivation.Take(shell) is string path)
        {
            try
            {
                await playback.Open(path);
                if (CueEditorPlayerLink.For(shell).Take(path) is { } position) await playback.SeekCueWhenReady(path, position);
                if (PlayerSubtitleActivation.Take(shell, path) is { } subtitle) await playback.LoadGeneratedSubtitle(subtitle);
            }
            catch (Exception error) { playback.Fail(error); }
        }
    }
}
