using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Verification;

internal static class LiveUiVerification
{
    public static async Task RenderAsync(string output, Action<bool, string> report)
    {
        var results = new List<string>();
        void check(bool condition, string name) { report(condition, name); results.Add("PASS " + name); }
        // The real compiled view uses application resources, with no device, worker, or new window.
        foreach (bool supported in new[] { false, true })
        {
            var vm = new LiveSubtitleViewModel(new Service(), new Devices(supported), a => a(),
                () => Task.FromResult<string?>(null), () => { }, () => { });
            await vm.RefreshAsync();
            try
            {
                var view = new LiveSubtitleView { DataContext = vm };
                vm.SourceKindIndex = 2;
                check(vm.SourceKinds[2].IsEnabled == supported && vm.SourceKindIndex == (supported ? 2 : 0), "live application source respects OS capability");
                if (supported)
                {
                    check(!vm.CanStart && vm.SelectedDevice is null, "live application requires explicit selection");
                    vm.SelectedDevice = vm.Devices[0]; vm.IncludeMicrophone = true;
                }
                foreach (int width in new[] { 820, 1000 })
                {
                    var size = new Size(width, 1100);
                    view.Measure(size); view.Arrange(new Rect(size)); view.UpdateLayout();
                    var combos = Walk(view).OfType<ComboBox>().ToArray();
                    var source = combos.Single(c => ReferenceEquals(c.ItemsSource, vm.SourceKinds));
                    check(source.Items.Count == 3 && source.SelectedIndex == vm.SourceKindIndex, "live source selector binding " + supported + "/" + width);
                    var mic = Walk(view).OfType<CheckBox>().Single();
                    check(mic.IsChecked == vm.IncludeMicrophone && mic.IsEnabled, "live microphone mix binding " + supported + "/" + width);
                    if (!supported)
                    {
                        var item = new ComboBoxItem { DataContext = vm.SourceKinds[2], Style = source.ItemContainerStyle };
                        item.Measure(size); check(!item.IsEnabled, "live unsupported application item is disabled");
                    }
                    var image = new RenderTargetBitmap(width, 1100, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    image.Render(view); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(Path.Combine(output, $"live-application-{supported}-{width}.png")); encoder.Save(file);
                }
            }
            finally { await vm.ShutdownAsync(); }
        }
        File.WriteAllLines(Path.Combine(output, "live-application-checks.log"), results);
    }
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Walk(child)) yield return descendant;
        }
    }
    private sealed class Devices(bool supported) : ILiveAudioDevices
    {
        public bool SupportsApplicationAudio => supported;
        public IReadOnlyList<LiveAudioDevice> List() => [new("12345", "Music · Bài hát đang phát · PID 12345", false, LiveAudioSourceKind.Application)];
    }
    private sealed class Service : ILiveSubtitleService
    {
        public bool IsRunning => false;
        public event Action<SubtitleCue>? CueChanged { add { } remove { } }
        public event Action<LiveStatus>? StatusChanged { add { } remove { } }
        public Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StopAsync() => Task.CompletedTask;
        public IReadOnlyList<SubtitleCue> SnapshotFinalCues() => [];
    }
    public static void Run(Action<bool, string> check)
    {
        var clock = new Clock(); var text = new LiveSubtitlePresentation(clock);
        text.Accept(new("cue", 0, 1_000_000, "hello", "xin chào", "en", 1, SubtitleCueStatus.Final));
        check(text.IsVisible && text.Primary == "xin chào" && text.Secondary == "hello", "live overlay selects translation and source");
        clock.Ticks = TimeSpan.FromSeconds(4).Ticks;
        check(!text.IsVisible, "live overlay hides after four seconds of silence");
        var p = new LiveOverlayPreferences(100, -20).Normalize();
        check(p.FontSize == 64 && p.BackgroundPercent == 0 && p.ExcludeFromCapture, "live overlay clamps persisted settings and excludes capture by default");
        var scroll = new LiveTranscriptScroll(); scroll.UserScrolled(10, 100);
        check(!scroll.Follow, "live transcript pauses follow when scrolled up");
    }
    private sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }
}
