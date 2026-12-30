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
    /// <summary>Opens the real overlay window; only for --screens-only, which runs on a private desktop.</summary>
    public static async Task ShowOverlayAsync(string output, Action<bool, string> check)
    {
        var settings = new LiveOverlaySettingsViewModel(() => Task.FromResult(new LiveOverlayPreferences()), _ => Task.CompletedTask,
            [new("", "Màn hình chính")], a => a());
        await settings.InitializeAsync();
        var text = new LiveSubtitlePresentation(TimeProvider.System);
        var window = new LiveSubtitleOverlayWindow(settings, text);
        try
        {
            NativeMethods.Rect Bounds()
            {
                NativeMethods.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var r); return r;
            }
            async Task Snapshot(string name)
            {
                window.Render(); await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                var visual = (FrameworkElement)window.Content;
                var image = new RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                var backdrop = new System.Windows.Media.DrawingVisual();
                using (var draw = backdrop.RenderOpen()) draw.DrawRectangle(System.Windows.Media.Brushes.SlateGray, null, new Rect(visual.RenderSize));
                image.Render(backdrop); image.Render(visual);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(output, $"live-overlay-{name}.png")); encoder.Save(file);
            }
            bool Whole() => Walk(window).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0).All(t =>
                t.TransformToAncestor(window).TransformBounds(new Rect(t.RenderSize)) is var r && r.Top >= 0 && r.Bottom <= window.ActualHeight + .5);
            text.Announce(new("Đang bật phụ đề trực tiếp… 8 s", "Đang nạp model nhận dạng và dịch (lần đầu có thể mất ~10–20 giây)…"));
            await Snapshot("starting"); check(Whole() && window.IsVisible, "live overlay says that live subtitles are starting");
            text.Announce(new("Chưa bật được phụ đề trực tiếp", new NeveMedia.Infrastructure.Ai.AiRuntimeLocation(null, null).Error!));
            await Snapshot("blocked"); check(Whole(), "live overlay says why live subtitles did not start");
            text.Announce(new("", Seconds: 0)); window.HideImmediately();
            text.Accept(new("one", 0, 2_000_000, "Yes, sir.", "Phải, thưa ngài.", "en", 1, SubtitleCueStatus.Final));
            await Snapshot("short"); var small = Bounds();
            check(Whole(), "live overlay shows a short line");
            text.Accept(new("two", 2_000_000, 4_000_000, "Nice little town, Albany.", "Albany là một thị trấn nhỏ xinh đẹp.", "en", 1, SubtitleCueStatus.Final));
            text.Accept(new("three", 4_000_000, 5_000_000, "They've got", null, "en", 1, SubtitleCueStatus.Partial));
            await Snapshot("two-lines"); check(Whole(), "live overlay keeps the previous translation while the next sentence is spoken");
            string words = string.Join(' ', Enumerable.Repeat("Cô ấy xứng đáng với tất cả hạnh phúc này", 5));
            text.Accept(new("four", 5_000_000, 9_000_000, string.Join(' ', Enumerable.Repeat("She deserves all this happiness", 9)), words, "en", 1, SubtitleCueStatus.Final));
            text.Accept(new("five", 9_000_000, 14_000_000, "All the things I couldn't give her.", words, "en", 1, SubtitleCueStatus.Partial));
            await Snapshot("long"); var tall = Bounds();
            check(Whole() && tall.Bottom - tall.Top > small.Bottom - small.Top, "live overlay grows instead of cutting long translations");
            check(tall.Bottom == small.Bottom && tall.Left == small.Left && tall.Right == small.Right, "live overlay keeps its bottom edge and width");
            settings.IsMoving = true; window.Configure(); text.Stop(); await Snapshot("moving"); var moving = Bounds();
            check(moving.Top == small.Top && moving.Bottom == small.Bottom, "live overlay returns to the saved size for moving");
        }
        finally { window.Close(); await settings.ShutdownAsync(); }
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
