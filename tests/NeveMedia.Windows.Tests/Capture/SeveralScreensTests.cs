using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Windows.Tests.Capture;

/// <summary>Regions over more than one screen. Layout of the reference PC: a 1920x1080 screen left of and 116 px below the primary's top.</summary>
public sealed class SeveralScreensTests
{
    private static readonly PixelRect Right = new(0, 0, 1920, 1200), Left = new(-1920, 116, 1920, 1080), All = new(-1920, 0, 3840, 1200);
    private static Array Rects(params PixelRect[] values)
    {
        var array = Array.CreateInstance(CaptureCode.Rect(default).GetType(), values.Length);
        for (int i = 0; i < values.Length; i++) array.SetValue(CaptureCode.Rect(values[i]), i);
        return array;
    }
    private static readonly Array Both = Rects(Right, Left);
    private static PixelRect Area(string method, params object?[] args) => CaptureCode.Pixels(CaptureCode.Call("DesktopArea", method, args));
    private static PixelRect Drag(int x1, int y1, int x2, int y2) => Area("Drag", Both, CaptureCode.Point(x1, y1), CaptureCode.Point(x2, y2));
    private static PixelRect Reshape(PixelRect origin, RegionHandle handle, int dx, int dy, int snap = 16) =>
        Area("Reshape", Both, CaptureCode.Rect(origin), CaptureCode.Handle(handle), dx, dy, snap);
    private static PixelRect[] Parts(PixelRect r) => ((System.Collections.IEnumerable)CaptureCode.Call("DesktopArea", "Parts", Both, CaptureCode.Rect(r))!).Cast<object>().Select(CaptureCode.Pixels).ToArray();

    [Fact] public void All_screens_are_their_bounding_rectangle() => Assert.Equal(All, Area("Union", Both));
    [Fact] public void A_drag_that_goes_on_to_the_next_screen_covers_both() => Assert.Equal(new(-700, 200, 1200, 600), Drag(-700, 200, 500, 800));
    [Fact] public void A_drag_works_in_either_direction() => Assert.Equal(new(-700, 200, 1200, 600), Drag(500, 800, -700, 200));
    [Theory]
    [InlineData(-700, 200, 9, 900, -700, 200, 700, 700)]     // just past the seam: stops at the screen's edge
    [InlineData(300, 200, -16, 900, 0, 200, 300, 700)]
    [InlineData(-700, 200, 17, 900, -700, 200, 717, 700)]    // clearly past it: goes on
    public void A_drag_sticks_to_the_edge_of_its_screen(int x1, int y1, int x2, int y2, int x, int y, int w, int h) =>
        Assert.Equal(new(x, y, w, h), Drag(x1, y1, x2, y2));
    [Fact] public void A_region_on_one_screen_never_reaches_into_the_gap() => Assert.Equal(new(-900, 116, 400, 284), Drag(-900, 400, -500, 20));
    [Fact] public void A_region_on_two_screens_may_cover_the_gap() => Assert.Equal(new(-900, 20, 1400, 380), Drag(-900, 400, 500, 20));

    [Fact]
    public void Moving_crosses_the_seam_and_keeps_the_size()
    {
        var origin = new PixelRect(-600, 300, 500, 400);
        Assert.Equal(new(-200, 300, 500, 400), Reshape(origin, RegionHandle.Move, 400, 0));
        Assert.Equal(new(-500, 300, 500, 400), Reshape(origin, RegionHandle.Move, 110, 0)); // sticks to the inner edge
        Assert.Equal(new(-490, 300, 500, 400), Reshape(origin, RegionHandle.Move, 110, 0, snap: 0)); // arrow keys do not stick
        Assert.Equal(new(700, 300, 500, 400), Reshape(origin, RegionHandle.Move, 1300, 0));
        Assert.Equal(origin with { Y = 116 }, Reshape(origin, RegionHandle.Move, 0, -900));
        Assert.Equal(new(1420, 800, 500, 400), Reshape(origin, RegionHandle.Move, 9000, 9000));
    }
    [Fact]
    public void Resizing_crosses_the_seam_and_leaves_the_other_edges()
    {
        var origin = new PixelRect(-600, 300, 500, 400);
        Assert.Equal(new(-600, 300, 900, 400), Reshape(origin, RegionHandle.E, 400, 0));
        Assert.Equal(new(-600, 300, 600, 400), Reshape(origin, RegionHandle.E, 105, 0));
        Assert.Equal(new(-600, 116, 500, 584), Reshape(origin, RegionHandle.N, 0, -300));
        Assert.Equal(new(-1920, 300, 1820, 896), Reshape(origin, RegionHandle.SW, -9000, 9000));
    }
    [Fact]
    public void Invariants_hold_for_any_gesture()
    {
        var random = new Random(7);
        for (int i = 0; i < 3000; i++)
        {
            var home = i % 2 == 0 ? Right : Left;
            int px() => random.Next(-2300, 2300); int py() => random.Next(-300, 1500);
            var r = Drag(home.X + random.Next(home.Width), home.Y + random.Next(home.Height), px(), py());
            Check(r);
            var handle = (RegionHandle)random.Next(1, 10);
            Check(Reshape(r, handle, px(), py(), i % 3 == 0 ? 0 : 16));
        }
        static void Check(PixelRect r)
        {
            Assert.True(r.Width >= 1 && r.Height >= 1);
            var parts = Parts(r);
            Assert.NotEmpty(parts);
            if (parts.Length == 1) Assert.Equal(r, parts[0]);
            else Assert.True(r.X >= All.X && r.Y >= All.Y && r.Right <= All.Right && r.Bottom <= All.Bottom);
        }
    }
    [Fact]
    public void A_window_across_the_seam_is_picked_whole_and_a_slight_overhang_is_not()
    {
        PixelRect Pick(PixelRect window) => CaptureCode.Pixels(CaptureCode.Call("CaptureGeometry", "DetectAcross",
            CaptureCode.Array("CaptureWindow", CaptureCode.New("CaptureWindow", (nint)1, CaptureCode.Rect(window))), Both, CaptureCode.Rect(Left), CaptureCode.Point(-100, 500)));
        Assert.Equal(new(-800, 200, 1500, 700), Pick(new(-800, 200, 1500, 700)));
        Assert.Equal(new(-800, 200, 800, 700), Pick(new(-800, 200, 807, 700)));
        Assert.Equal(Left, Pick(new(-3000, -3000, 10, 10)));
    }
    [Fact]
    public void Only_the_sides_that_no_other_screen_continues_are_edges()
    {
        var parts = Rects(Right, Left);
        Assert.Equal((false, true, true, true), ((bool, bool, bool, bool))CaptureCode.Call("DesktopArea", "OuterEdges", CaptureCode.Rect(Right), parts)!);
        Assert.Equal((true, true, false, true), ((bool, bool, bool, bool))CaptureCode.Call("DesktopArea", "OuterEdges", CaptureCode.Rect(Left), parts)!);
    }
    [Fact]
    public void Several_screens_keep_the_scale_of_one_and_get_more_bitrate()
    {
        (int, int, int) Size(PixelRect r, int w, int h, int kbps) => ((int, int, int))CaptureCode.Call("DesktopArea", "VideoSize", Both, CaptureCode.Rect(r), w, h, kbps)!;
        Assert.Equal((1280, 720, 1000), Size(new(10, 10, 800, 600), 1280, 720, 1000));
        Assert.Equal((2304, 720, 2000), Size(All, 1280, 720, 1000));
        Assert.Equal((3456, 1080, 6000), Size(All, 1920, 1080, 3000));
        Assert.Equal((3840, 1200, 6000), Size(All, 3840, 2160, 3000));
        var (width, height, kbps) = Size(new(-300, 200, 600, 300), 1280, 720, 1000); // small regions are not shrunk
        Assert.Equal((600, 300, 1000), (width, height, kbps));
    }
    [Fact]
    public void Video_of_many_screens_stays_within_what_the_encoder_takes()
    {
        var wide = Rects(new(0, 0, 2560, 1440), new(2560, 0, 2560, 1440), new(5120, 0, 2560, 1440));
        var (width, height, _) = ((int, int, int))CaptureCode.Call("DesktopArea", "VideoSize", wide, CaptureCode.Rect(new(0, 0, 7680, 1440)), 3840, 2160, 3000)!;
        Assert.Equal((4096, 768), (width, height));
    }

    [Fact]
    public void Still_of_a_region_joins_screens_at_the_right_pixels_and_leaves_gaps_black()
    {
        var snapshot = Snapshot();
        var region = new PixelRect(-3, 114, 8, 6);
        var image = (BitmapSource)CaptureCode.Invoke(snapshot, "Crop", CaptureCode.Rect(region))!;
        Assert.Equal((8, 6), (image.PixelWidth, image.PixelHeight));
        var pixels = new byte[8 * 6 * 4]; new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 32, 0);
        for (int y = 0; y < 6; y++)
        for (int x = 0; x < 8; x++)
        {
            int dx = region.X + x, dy = region.Y + y, at = y * 32 + x * 4;
            byte[] expected = dx >= 0 ? Pixel(Right, dx, dy) : dy >= 116 ? Pixel(Left, dx, dy) : [0, 0, 0];
            Assert.Equal(expected, pixels[at..(at + 3)]);
        }
        var frame = CaptureCode.Invoke(snapshot, "FrameFor", CaptureCode.Rect(region))!; var monitor = CaptureCode.Get(frame, "Monitor")!;
        Assert.True((bool)CaptureCode.Get(monitor, "IsSeveral")!); Assert.Equal(region, CaptureCode.Pixels(CaptureCode.Get(monitor, "Bounds")));
        var single = CaptureCode.Get(CaptureCode.Invoke(snapshot, "FrameFor", CaptureCode.Rect(new(-50, 200, 50, 50)))!, "Monitor")!;
        Assert.Equal("left", CaptureCode.Get(single, "Device"));
    }
    private static byte[] Pixel(PixelRect screen, int x, int y) => [(byte)((x - screen.X) * 7), (byte)((y - screen.Y) * 11), screen == Right ? (byte)200 : (byte)90];
    private static object Snapshot()
    {
        object Frame(string device, PixelRect r)
        {
            var bytes = new byte[r.Width * r.Height * 4];
            for (int y = 0, i = 0; y < r.Height; y++) for (int x = 0; x < r.Width; x++, i += 4) Pixel(r, r.X + x, r.Y + y).CopyTo(bytes, i);
            var image = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, bytes, r.Width * 4); image.Freeze();
            return CaptureCode.New("CaptureFrame", CaptureCode.New("CaptureMonitor", device, CaptureCode.Rect(r), 96u, 96u), image);
        }
        return CaptureCode.New("DesktopSnapshot", CaptureCode.Array("CaptureFrame", Frame("right", Right), Frame("left", Left)),
            CaptureCode.Array("CaptureWindow"), CaptureCode.Point(0, 0), TimeSpan.Zero);
    }

    [Fact]
    public void Border_follows_all_screens_only_while_their_layout_is_unchanged()
    {
        object Request(CaptureKind kind, PixelRect? region) => NeveMedia.Tests.BorderCode.Request(kind, All, region, "*");
        object[] monitors = [NeveMedia.Tests.BorderCode.Monitor("right", Right), NeveMedia.Tests.BorderCode.Monitor("left", Left, 120, 120)];
        Assert.Equal((All, 96u), NeveMedia.Tests.BorderCode.Source(Request(CaptureKind.Screen, null), monitors));
        var region = new PixelRect(-700, 60, 900, 500);
        Assert.Equal((region, 120u), NeveMedia.Tests.BorderCode.Source(Request(CaptureKind.Region, region), monitors));
        Assert.Null(NeveMedia.Tests.BorderCode.Source(Request(CaptureKind.Region, region), monitors[0]));
    }
}
