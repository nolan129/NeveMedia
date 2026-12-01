using System.Runtime.CompilerServices;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.ViewModels.Capture;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Owned editor windows may outlive subsequent recordings. Shutdown drains their media jobs.</summary>
internal static class RecordingEditorSessions
{
    private static readonly ConditionalWeakTable<MainViewModel, HashSet<RecordingEditViewModel>> sessions = new();
    public static HashSet<RecordingEditViewModel> For(MainViewModel shell) => sessions.GetValue(shell, _ => []);
    public static bool IsBusy(MainViewModel shell) => For(shell).Any(s => s.IsBusy);
    public static async Task CancelAndWait(MainViewModel shell)
    {
        var pending = For(shell).Where(s => s.IsBusy).ToArray();
        foreach (var session in pending) session.CancelCommand.Execute(null);
        while (pending.Any(s => s.IsBusy)) await Task.Delay(25);
    }
}
