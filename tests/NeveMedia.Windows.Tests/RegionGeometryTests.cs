using NeveMedia.Desktop.Services;

namespace NeveMedia.Tests;

public class RegionGeometryTests
{
    private static readonly PixelRect Screen = new(0, 0, 1920, 1200);
    private static readonly PixelRect Secondary = new(-1920, 100, 1920, 1080);   // negative origin monitor

    [Fact] public void MakeEven_rounds_down_and_keeps_minimum() =>
        Assert.Equal(new PixelRect(5, 7, 100, 50), RegionGeometry.MakeEven(new(5, 7, 101, 51)));

    [Theory]
    [InlineData(-50, -50, 300, 200, 0, 0, 300, 200)]          // position clamped into the monitor
    [InlineData(1900, 1190, 300, 200, 1620, 1000, 300, 200)]  // pushed back so the whole region fits
    [InlineData(10, 10, 20, 20, 10, 10, 64, 64)]              // minimum size
    [InlineData(10, 10, 5000, 5000, 0, 0, 1920, 1200)]        // never larger than the monitor
    public void Fit_clamps_position_and_size(int x, int y, int w, int h, int ex, int ey, int ew, int eh) =>
        Assert.Equal(new PixelRect(ex, ey, ew, eh), RegionGeometry.Fit(Screen, new(x, y, w, h)));

    [Fact] public void Move_stays_inside_bounds()
    {
        var r = new PixelRect(100, 100, 400, 300);
        Assert.Equal(new PixelRect(0, 0, 400, 300), RegionGeometry.Move(Screen, r, -500, -500));
        Assert.Equal(new PixelRect(1520, 900, 400, 300), RegionGeometry.Move(Screen, r, 5000, 5000));
        Assert.Equal(new PixelRect(110, 99, 400, 300), RegionGeometry.Move(Screen, r, 10, -1));
    }

    [Theory]
    [InlineData(RegionHandle.E, 50, 0, 100, 100, 450, 300)]
    [InlineData(RegionHandle.W, 50, 0, 150, 100, 350, 300)]
    [InlineData(RegionHandle.S, 0, 40, 100, 100, 400, 340)]
    [InlineData(RegionHandle.N, 0, -40, 100, 60, 400, 340)]
    [InlineData(RegionHandle.SE, 20, 20, 100, 100, 420, 320)]
    [InlineData(RegionHandle.NW, -20, -20, 80, 80, 420, 320)]
    public void Resize_moves_only_the_dragged_edges(RegionHandle h, int dx, int dy, int ex, int ey, int ew, int eh) =>
        Assert.Equal(new PixelRect(ex, ey, ew, eh), RegionGeometry.Resize(Screen, new(100, 100, 400, 300), h, dx, dy));

    [Fact] public void Resize_cannot_invert_or_go_below_minimum()
    {
        var r = new PixelRect(100, 100, 400, 300);
        var shrunk = RegionGeometry.Resize(Screen, r, RegionHandle.E, -5000, 0);
        Assert.Equal(RegionGeometry.MinSize, shrunk.Width); Assert.Equal(100, shrunk.X);
        var cornered = RegionGeometry.Resize(Screen, r, RegionHandle.NW, 5000, 5000);
        Assert.True(cornered.Width >= RegionGeometry.MinSize && cornered.Height >= RegionGeometry.MinSize);
        Assert.Equal(r.Right, cornered.Right); Assert.Equal(r.Bottom, cornered.Bottom);
    }

    [Fact] public void Resize_clamps_to_monitor_with_negative_origin()
    {
        var r = new PixelRect(-1000, 200, 400, 300);
        var grown = RegionGeometry.Resize(Secondary, r, RegionHandle.W, -5000, 0);
        Assert.Equal(Secondary.X, grown.X);
        var right = RegionGeometry.Resize(Secondary, r, RegionHandle.E, 5000, 0);
        Assert.Equal(Secondary.Right, right.Right);
    }

    [Fact] public void Resize_move_handle_behaves_like_move() =>
        Assert.Equal(RegionGeometry.Move(Screen, new(10, 10, 200, 200), 30, 40),
            RegionGeometry.Resize(Screen, new(10, 10, 200, 200), RegionHandle.Move, 30, 40));

    [Theory]
    [InlineData(100, 100, RegionHandle.NW)] [InlineData(300, 100, RegionHandle.N)] [InlineData(500, 100, RegionHandle.NE)]
    [InlineData(500, 250, RegionHandle.E)] [InlineData(500, 400, RegionHandle.SE)] [InlineData(300, 400, RegionHandle.S)]
    [InlineData(100, 400, RegionHandle.SW)] [InlineData(100, 250, RegionHandle.W)] [InlineData(300, 250, RegionHandle.Move)]
    [InlineData(20, 20, RegionHandle.None)]
    public void HitTest_finds_handles(double x, double y, RegionHandle expected) =>
        Assert.Equal(expected, RegionGeometry.HitTest(x, y, 100, 100, 500, 400, 8));

    [Fact] public void Restore_clamps_remembered_region_to_a_smaller_monitor()
    {
        var small = new PixelRect(0, 0, 1280, 720);
        Assert.Equal(new PixelRect(880, 520, 400, 200), RegionGeometry.Restore(small, new PixelRect(1500, 900, 400, 200)));
        Assert.Null(RegionGeometry.Restore(small, null));
    }

    [Theory] [InlineData(96u, 1.0)] [InlineData(144u, 1.5)] [InlineData(192u, 2.0)] [InlineData(0u, 1.0)]
    public void ScaleOf_converts_dpi(uint dpi, double expected) => Assert.Equal(expected, RegionGeometry.ScaleOf(dpi));

    [Theory] [InlineData(120u, 1.25)] [InlineData(144u, 1.5)]
    public void Restore_remains_physical_pixels_independently_of_dpi(uint dpi, double scale)
    {
        var bounds = new PixelRect(-1600, -900, 1600, 900);
        var remembered = new PixelRect(-1700, -1000, 2001, 999);
        Assert.Equal(new PixelRect(-1600, -900, 1600, 900), RegionGeometry.Restore(bounds, remembered));
        Assert.Equal(scale, RegionGeometry.ScaleOf(dpi));
    }

    [Fact] public void Restore_discards_unusable_monitor_bounds()
    {
        Assert.Null(RegionGeometry.Restore(new(-100, 0, 0, 900), new PixelRect(-80, 20, 200, 200)));
        Assert.Null(RegionGeometry.Restore(new(-100, 0, 900, 1), new PixelRect(-80, 20, 200, 200)));
    }

    [Theory]
    [InlineData(RegionHandle.W, 1)] [InlineData(RegionHandle.W, 3)] [InlineData(RegionHandle.NW, 1)] [InlineData(RegionHandle.SW, 5)]
    public void Resize_with_odd_delta_keeps_the_opposite_edge_fixed_on_left_handles(RegionHandle h, int dx)
    {
        var start = new PixelRect(100, 100, 400, 300);
        var r = RegionGeometry.Resize(Screen, start, h, dx, 0);
        Assert.Equal(start.Right, r.Right);                       // anchor (right) edge never moves
        Assert.Equal(0, r.Width % 2);
    }

    [Theory]
    [InlineData(RegionHandle.E, 1)] [InlineData(RegionHandle.SE, 3)] [InlineData(RegionHandle.NE, 5)]
    public void Resize_with_odd_delta_keeps_the_left_edge_fixed_on_right_handles(RegionHandle h, int dx)
    {
        var start = new PixelRect(100, 100, 400, 300);
        var r = RegionGeometry.Resize(Screen, start, h, dx, 0);
        Assert.Equal(start.X, r.X); Assert.Equal(0, r.Width % 2);
    }

    [Fact] public void Resize_with_odd_vertical_delta_keeps_the_bottom_edge_fixed_on_top_handles()
    {
        var start = new PixelRect(100, 100, 400, 300);
        var r = RegionGeometry.Resize(Screen, start, RegionHandle.N, 0, 3);
        Assert.Equal(start.Bottom, r.Bottom); Assert.Equal(0, r.Height % 2);
    }}
