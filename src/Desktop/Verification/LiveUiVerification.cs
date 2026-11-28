using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Ai;

namespace NeveMedia.Desktop.Verification;

internal static class LiveUiVerification
{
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
