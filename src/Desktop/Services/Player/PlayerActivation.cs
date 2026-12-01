using System.Runtime.CompilerServices;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services.Player;

// Integration seam: the current SingleInstance protocol has no file payload.
// Call on the UI dispatcher after validating an activation path. No IPC format changes here.
public static class PlayerActivation
{
    private sealed class Pending { public string? Path; }
    private static readonly ConditionalWeakTable<MainViewModel, Pending> paths = new();
    public static event Action<MainViewModel>? FileRequested;
    public static void Open(MainViewModel shell, string path)
    {
        System.Windows.Application.Current.Dispatcher.VerifyAccess();
        paths.GetOrCreateValue(shell).Path = System.IO.Path.GetFullPath(path);
        shell.OpenWindow("player"); FileRequested?.Invoke(shell);
    }
    public static string? Take(MainViewModel shell)
    {
        var pending = paths.GetOrCreateValue(shell); string? path = pending.Path; pending.Path = null; return path;
    }
}
