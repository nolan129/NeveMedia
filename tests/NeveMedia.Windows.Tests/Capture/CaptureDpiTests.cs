using System.Collections;
using System.Windows;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class CaptureDpiTests
{
    private static object Monitor(string device, PixelRect bounds, uint dpiX = 96, uint dpiY = 96) =>
        CaptureCode.New("CaptureMonitor", device, CaptureCode.Rect(bounds), dpiX, dpiY);
    private static PixelRect Rect(string method, params object[] args) => CaptureCode.Pixels(CaptureCode.Call("CaptureDpiLayout", method, args));

    [Theory]
    [InlineData(1.0)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(1.75)] [InlineData(2.0)]
    public void Scrim_and_input_round_trip_odd_physical_pixels_on_offset_negative_monitor(double scale)
    {
        var screen = new PixelRect(-2560, -317, 2560, 1440);
        var region = new PixelRect(-2501, -281, 1001, 777);
        var local = (Rect)CaptureCode.Call("CaptureDpiLayout", "LocalRect", CaptureCode.Rect(screen), CaptureCode.Rect(region), scale, scale)!;
        Assert.Equal(59, local.X * scale, 8); Assert.Equal(36, local.Y * scale, 8);
        Assert.Equal(1001, local.Width * scale, 8); Assert.Equal(777, local.Height * scale, 8);
        foreach (var point in new[] { new Point(local.X, local.Y), new Point(local.Right, local.Bottom) })
        {
            var pixel = CaptureCode.Call("CaptureDpiLayout", "FromLocal", CaptureCode.Rect(screen), point.X, point.Y, scale, scale)!;
            Assert.Equal(point.X == local.X ? region.X : region.Right, CaptureCode.Get(pixel, "X"));
            Assert.Equal(point.Y == local.Y ? region.Y : region.Bottom, CaptureCode.Get(pixel, "Y"));
        }
        // Reverse motion must round symmetrically, even on a negative desktop.
        Assert.Equal(-1, CaptureCode.Call("CaptureDpiLayout", "Pixel", -0.5 / scale, scale));
        Assert.Equal(1, CaptureCode.Call("CaptureDpiLayout", "Pixel", 0.5 / scale, scale));
        Assert.Equal(102, CaptureCode.Call("CaptureDpiLayout", "Extent", 101.1 / scale, scale));
    }

    [Theory]
    [InlineData(1.0)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(1.75)] [InlineData(2.0)]
    public void Panels_and_controls_stay_inside_start_screen_at_all_four_edges(double scale)
    {
        var screen = new PixelRect(-1280, -417, 1280, 720);
        int width = (int)Math.Ceiling(440 * scale), height = (int)Math.Ceiling(90 * scale), gap = (int)Math.Ceiling(8 * scale);
        foreach (var region in new[] { new PixelRect(-1280, -417, 51, 37), new(-51, -417, 51, 37),
            new(-1280, 266, 51, 37), new(-51, 266, 51, 37), screen })
        {
            var recording = CaptureRecordingLayout.Controls(screen, region, width, height, gap);
            var annotation = CaptureCode.Pixels(CaptureCode.Call("CaptureGeometry", "PlaceToolbar", CaptureCode.Rect(screen), CaptureCode.Rect(region), width, height, gap));
            var scroll = CaptureCode.Pixels(CaptureCode.Call("ScrollPreviewLayout", "Place", CaptureCode.Rect(screen), CaptureCode.Rect(region), width, height, gap));
            foreach (var placed in new[] { recording, annotation, scroll })
            {
                Assert.InRange(placed.X, screen.X, screen.Right - placed.Width);
                Assert.InRange(placed.Y, screen.Y, screen.Bottom - placed.Height);
                Assert.Equal(width, placed.Width); Assert.Equal(height, placed.Height);
            }
        }
    }

    [Theory]
    [InlineData(1.0, 9, 479, 325)]
    [InlineData(1.25, 11, 484, 330)]
    [InlineData(1.5, 14, 488, 334)]
    [InlineData(1.75, 16, 493, 339)]
    [InlineData(2.0, 18, 497, 343)]
    public void Pin_keeps_original_pixels_and_uses_destination_dpi_for_chrome(double scale, int inset, int width, int height)
    {
        var region = new PixelRect(-1651, -231, 461, 307);
        Assert.Equal(new(region.X - inset, region.Y - inset, width, height),
            Rect("PinBounds", CaptureCode.Rect(region), 1.0, scale, scale));
        var zoomed = Rect("PinBounds", CaptureCode.Rect(region), 1.1, scale, scale);
        Assert.Equal(508 + (int)Math.Ceiling(18 * scale), zoomed.Width);
        Assert.Equal(338 + (int)Math.Ceiling(18 * scale), zoomed.Height);
    }

    [Theory]
    [InlineData(1.0, -285, 651, 260, 224)]
    [InlineData(1.25, -356, 589, 325, 280)]
    [InlineData(1.5, -427, 527, 390, 336)]
    [InlineData(1.75, -498, 465, 455, 392)]
    [InlineData(2.0, -569, 403, 520, 448)]
    public void Magnifier_flips_at_negative_monitor_bottom_right(double scale, int x, int y, int width, int height) =>
        Assert.Equal(new(x, y, width, height), Rect("Magnifier", CaptureCode.Rect(new(-1920, -300, 1920, 1200)), CaptureCode.Point(-1, 899), scale));

    [Fact]
    public void Magnifier_clips_to_a_screen_smaller_than_its_scaled_chrome() =>
        Assert.Equal(new(-260, -224, 260, 224), Rect("Magnifier", CaptureCode.Rect(new(-260, -224, 260, 224)), CaptureCode.Point(-1, -1), 2.0));

    [Fact]
    public void Display_map_detects_dpi_origin_resolution_device_and_detach_changes_but_not_enumeration_order()
    {
        var left = Monitor("left", new(-1920, -200, 1920, 1200), 120, 120);
        var right = Monitor("right", new(0, 0, 2560, 1440), 168, 168);
        var baseline = CaptureCode.Array("CaptureMonitor", left, right);
        bool Same(params object[] items) => (bool)CaptureCode.Call("CaptureDpiLayout", "SameDisplays", baseline, CaptureCode.Array("CaptureMonitor", items))!;
        Assert.True(Same(right, left)); Assert.False(Same(right));
        foreach (var changed in new[] { Monitor("left", new(-1920, -200, 1920, 1200), 144, 120),
            Monitor("left", new(-1920, -200, 1920, 1200), 120, 144), Monitor("left", new(-1920, -201, 1920, 1200), 120, 120),
            Monitor("left", new(-1920, -200, 1920, 1080), 120, 120), Monitor("replacement", new(-1920, -200, 1920, 1200), 120, 120) })
            Assert.False(Same(changed, right));
    }

    [Fact]
    public void Detached_pin_returns_to_a_reachable_screen_and_oversized_pin_retains_drag_surface()
    {
        var screens = CaptureCode.Array("CaptureMonitor", Monitor("remaining", new(400, -120, 1280, 720), 192, 192));
        Assert.Equal(new(400, -120, 461, 307), Rect("Reachable", CaptureCode.Rect(new(-1651, -231, 461, 307)), screens));
        Assert.Equal(new(400, -120, 4000, 3000), Rect("Reachable", CaptureCode.Rect(new(9000, 9000, 4000, 3000)), screens));
    }

    [Theory]
    [InlineData(1.0)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(1.75)] [InlineData(2.0)]
    public void Crossing_into_an_offset_monitor_cannot_expand_selection_beyond_its_start_screen(double scale)
    {
        var screen = new PixelRect(-1920, -317, 1920, 1200);
        var end = CaptureCode.Call("CaptureDpiLayout", "FromLocal", CaptureCode.Rect(screen), 2100 / scale, 1600 / scale, scale, scale)!;
        var selection = CaptureCode.Pixels(CaptureCode.Call("CaptureGeometry", "FromDrag", CaptureCode.Rect(screen), CaptureCode.Point(-501, -201), end));
        Assert.Equal(new(-501, -201, 501, 1084), selection);
    }

    [Fact]
    public void Scrim_uses_independent_axis_scales_without_scaling_the_desktop_origin()
    {
        var local = (Rect)CaptureCode.Call("CaptureDpiLayout", "LocalRect", CaptureCode.Rect(new(-1920, -317, 1920, 1200)),
            CaptureCode.Rect(new(-1800, -200, 501, 301)), 1.25, 1.75)!;
        Assert.Equal(120, local.X * 1.25, 8); Assert.Equal(117, local.Y * 1.75, 8);
        Assert.Equal(501, local.Width * 1.25, 8); Assert.Equal(301, local.Height * 1.75, 8);
    }

    [Fact]
    public void Scroll_borders_are_split_at_mixed_dpi_seam_and_remain_outside_capture()
    {
        var left = new PixelRect(-1920, -200, 1920, 1200); var right = new PixelRect(0, 0, 2560, 1440);
        var region = new PixelRect(-300, 50, 299, 201);
        var monitors = CaptureCode.Array("CaptureMonitor", Monitor("left", left, 120, 120), Monitor("right", right, 192, 192));
        var pieces = ((IEnumerable)CaptureCode.Call("ScrollPreviewLayout", "BordersOnDisplays", CaptureCode.Rect(region), monitors)!).Cast<object>().Select(CaptureCode.Pixels).ToArray();
        Assert.Contains(new PixelRect(-1, 50, 1, 201), pieces); Assert.Contains(new PixelRect(0, 50, 1, 201), pieces);
        Assert.Equal(7, pieces.Length);
        foreach (var piece in pieces)
        {
            Assert.True(piece.X >= left.X && piece.Right <= left.Right || piece.X >= right.X && piece.Right <= right.Right);
            Assert.True(piece.Right <= region.X || piece.X >= region.Right || piece.Bottom <= region.Y || piece.Y >= region.Bottom);
        }
    }
}
