using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class RecordingCaptureTests
{
    [Theory]
    [InlineData(100, 100, 300)]
    [InlineData(100, 850, 786)]
    public void Controls_flip_above_when_bottom_has_no_room(int x, int y, int expectedY)
    {
        var position = CaptureRecordingLayout.Controls(new(0, 0, 1920, 1080), new(x, y, 800, 192), 440, 56, 8);
        Assert.Equal(expectedY, position.Y); Assert.Equal(280, position.X);
    }
    [Fact]
    public void Controls_clamp_to_negative_monitor_without_crossing_another_screen()
    {
        var position = CaptureRecordingLayout.Controls(new(-1920, -1200, 1920, 1200), new(-1920, -1200, 100, 1200), 440, 56);
        Assert.Equal(new(-1920, -1200, 440, 56), position);
    }
    [Theory]
    [InlineData(0, "00:00:00 / 01:00:00")]
    [InlineData(23_000_000, "00:00:23 / 01:00:00")]
    [InlineData(3_599_999_999, "00:59:59 / 01:00:00")]
    [InlineData(3_601_000_000, "01:00:00 / 01:00:00")]
    public void Recording_timer_has_hours_and_one_hour_cap(long us, string expected) => Assert.Equal(expected, CaptureRecordingLayout.Time(us));
    [Fact]
    public void Monotonic_media_clock_stops_exactly_once_and_can_reset()
    {
        var limit = new CaptureRecordingLimit();
        long fakeClock = 0;
        Assert.False(limit.ShouldStop(new(RecordingState.Recording, fakeClock)));
        fakeClock = CaptureRecordingLayout.LimitUs - 1;
        Assert.False(limit.ShouldStop(new(RecordingState.Paused, fakeClock)));
        fakeClock++;
        Assert.True(limit.ShouldStop(new(RecordingState.Recording, fakeClock)));
        Assert.False(limit.ShouldStop(new(RecordingState.Recording, fakeClock + 100)));
        limit.Reset(); Assert.False(limit.ShouldStop(new(RecordingState.Finalizing, fakeClock)));
        Assert.True(limit.ShouldStop(new(RecordingState.Recording, fakeClock)));
    }
}
