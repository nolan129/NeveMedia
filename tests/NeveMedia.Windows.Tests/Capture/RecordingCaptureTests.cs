using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class RecordingCaptureTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1152, 1596, 12)]        // taskbar at the bottom
    [InlineData(0, 48, 1920, 1152, 1596, 60)]       // taskbar at the top
    [InlineData(-1920, 116, 1920, 984, -324, 128)]  // second monitor left of the primary
    public void Controls_open_in_the_top_right_of_the_work_area(int x, int y, int width, int height, int expectedX, int expectedY) =>
        Assert.Equal(new(expectedX, expectedY, 312, 44), CaptureRecordingLayout.Controls(new(x, y, width, height), 312, 44, 12));
    [Fact]
    public void Controls_shrink_to_a_work_area_smaller_than_the_bar() =>
        Assert.Equal(new(10, 20, 200, 30), CaptureRecordingLayout.Controls(new(10, 20, 200, 30), 312, 44, 12));
    [Theory]
    [InlineData(-5000, 300, -1920, 300)]
    [InlineData(5000, 300, -312, 300)]
    [InlineData(-1000, -5000, -1000, 116)]
    [InlineData(-1000, 5000, -1000, 1056)]
    [InlineData(-1000, 300, -1000, 300)]
    public void Dragged_bar_never_leaves_the_work_area(int x, int y, int expectedX, int expectedY) =>
        Assert.Equal(new(expectedX, expectedY, 312, 44), CaptureRecordingLayout.Clamp(new(-1920, 116, 1920, 984), new(x, y, 312, 44)));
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
