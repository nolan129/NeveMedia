using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class LiveSubtitleView : UserControl
{
    private readonly LiveTranscriptScroll follow = new();
    private LiveSubtitleViewModel? subscribed;
    public LiveSubtitleView()
    {
        InitializeComponent(); Loaded += LoadedView; Unloaded += (_, _) => Detach();
        DataContextChanged += (_, _) => { if (IsLoaded) Attach(); };
        IsVisibleChanged += async (_, _) =>
        {
            if (subscribed is not { } live) return;
            if (IsVisible) await live.OnOpenedAsync(); else live.OnClosed();
        };
    }
    private async void LoadedView(object sender, RoutedEventArgs e)
    {
        Attach();
        if (subscribed is { CanEdit: true } live) await live.RefreshCommand.ExecuteAsync();
        QueueScroll();
    }
    private void Attach()
    {
        Detach(); subscribed = DataContext as LiveSubtitleViewModel;
        if (subscribed is not null)
        {
            subscribed.Cues.CollectionChanged += CuesChanged;
            if (IsVisible) _ = subscribed.OnOpenedAsync();
        }
    }
    private void Detach()
    {
        if (subscribed is not null) { subscribed.Cues.CollectionChanged -= CuesChanged; subscribed.OnClosed(); }
        subscribed = null;
    }
    private void CuesChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueScroll();
    private void QueueScroll()
    {
        if (!follow.Follow) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (IsLoaded && follow.Follow) Transcript.ScrollToEnd(); }));
    }
    private void TranscriptScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0) follow.UserScrolled(Transcript.VerticalOffset, Transcript.ScrollableHeight);
        else QueueScroll();
    }
    private void FollowClicked(object sender, RoutedEventArgs e) { follow.Resume(); QueueScroll(); }
}
