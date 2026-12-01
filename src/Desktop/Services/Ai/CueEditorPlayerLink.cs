using System.Runtime.CompilerServices;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Per-shell bridge: never seek a different clip or an old player generation.</summary>
public sealed class CueEditorPlayerLink
{
    private static readonly ConditionalWeakTable<MainViewModel, CueEditorPlayerLink> instances = new();
    public static CueEditorPlayerLink For(MainViewModel shell) => instances.GetValue(shell, _ => new());
    private WeakReference<PlayerPlaybackViewModel>? current;
    private (string Path, long Position)? pending;
    public (long Start, long End)? SelectedRange(string path) => current?.TryGetTarget(out var target) == true &&
        string.Equals(target.Snapshot.Path, path, StringComparison.OrdinalIgnoreCase) && target.HasSelection
        ? (target.SelectionIn, target.SelectionOut) : null;
    internal void Register(PlayerPlaybackViewModel player) => current = new(player);
    internal void Unregister(PlayerPlaybackViewModel player)
    { if (current?.TryGetTarget(out var target) == true && ReferenceEquals(target, player)) current = null; }
    public async Task<bool> SeekAsync(string path, long positionUs) => current?.TryGetTarget(out var target) == true && await target.SeekCueAsync(path, positionUs);
    public async Task OpenAsync(MainViewModel shell, string path, long positionUs)
    {
        if (await SeekAsync(path, positionUs)) { shell.OpenWindow("player"); return; }
        pending = (path, positionUs); PlayerActivation.Open(shell, path);
    }
    internal long? Take(string path)
    {
        var value = pending; pending = null;
        return value is { } p && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase) ? p.Position : null;
    }
}
