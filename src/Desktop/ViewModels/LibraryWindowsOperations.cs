using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using NeveMedia.Application.Library;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Views;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Desktop.ViewModels;

internal sealed class LibraryDiskFiles : ILibraryFiles
{
    public bool Exists(string path) => File.Exists(path);
    public long Length(string path) => new FileInfo(path).Length;
}

internal static class LibraryWindowsOperations
{
    public static async Task Recycle(LibraryService library, string id)
    {
        await using var clipboard = new NativeClipboardApi();
        await library.RecycleAsync(id, true, new LibraryRecycleBin(), new ClipboardState(clipboard));
    }
}
/// <summary>Library-owned adapter observes successful public player snapshots, including OpenFile/drop/activation.
/// One class handler, scoped by shell; excludes recorder previews. No Player source changes or private reflection.</summary>
internal static class LibraryPlayerObserver
{
    private static readonly ConditionalWeakTable<MainViewModel, LibraryService> services = new();
    private static readonly ConditionalWeakTable<PlayerPlaybackViewModel, Subscription> subscriptions = new();
    static LibraryPlayerObserver() => EventManager.RegisterClassHandler(typeof(PlayerSurface), FrameworkElement.LoadedEvent,
        new RoutedEventHandler(Loaded));
    public static void Register(MainViewModel shell, LibraryService service) { services.Remove(shell); services.Add(shell, service); }
    private static void Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not PlayerSurface { PreviewMode: false, DataContext: PlayerPlaybackViewModel player } surface ||
            Window.GetWindow(surface)?.DataContext is not MainViewModel shell || !services.TryGetValue(shell, out var library)) return;
        if (subscriptions.TryGetValue(player, out _)) return;
        var subscription = new Subscription(shell, library);
        subscriptions.Add(player, subscription);
        PropertyChangedEventManager.AddHandler(player, subscription.Changed, "");
        subscription.Changed(player, new PropertyChangedEventArgs(nameof(PlayerPlaybackViewModel.Snapshot)));
    }
    private sealed class Subscription(MainViewModel shell, LibraryService library)
    {
        private readonly WeakReference<MainViewModel> owner = new(shell);
        private bool pending = true;
        private string? observedPath;
        public async void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PlayerPlaybackViewModel.Title)) { pending = true; return; }
            if (e.PropertyName != nameof(PlayerPlaybackViewModel.Snapshot) || sender is not PlayerPlaybackViewModel player) return;
            var snapshot = player.Snapshot;
            if (snapshot.State == PlayerState.Loading) { pending = true; return; }
            if (snapshot.State is not (PlayerState.Playing or PlayerState.Paused or PlayerState.Ended) || snapshot.Path is null) return;
            // Position notifications for the previous media can already be queued when Open changes Title.
            // Always register a changed path even if such a notification consumed the pending flag.
            if (!pending && string.Equals(observedPath, snapshot.Path, StringComparison.OrdinalIgnoreCase)) return;
            pending = false; observedPath = snapshot.Path;
            try { await Task.Run(() => library.RecordOpenedAsync(snapshot.Path, snapshot.DurationUs)); }
            catch (Exception error) { if (owner.TryGetTarget(out var model)) model.ReportError(error); }
        }
    }
}
