using NeveMedia.Desktop.Services;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class ScrollStitchTests
{
    private static byte[] Noise(int width, int height, int seed = 617)
    {
        var pixels = new byte[width * height * 4]; new Random(seed).NextBytes(pixels);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return pixels;
    }
    private static object Frame(int width, byte[] pixels) => CaptureCode.New("ScrollFrame", width, pixels.Length / (width * 4), pixels);
    private static byte[] Crop(byte[] pixels, int width, int start, int count) => pixels.AsSpan(start * width * 4, count * width * 4).ToArray();
    private static object Start(object frame, int limit = 30000) => CaptureCode.Call("ScrollStitcher", "Start", frame, limit)!;
    private static object Append(object state, object frame) => CaptureCode.Call("ScrollStitcher", "Append", state, frame)!;
    private static object State(object result) => CaptureCode.Get(result, "State")!;
    private static int Height(object state) => (int)CaptureCode.Get(state, "Height")!;
    private static byte[] Compose(object state) => (byte[])CaptureCode.Get(CaptureCode.Call("ScrollStitcher", "Compose", state)!, "Pixels")!;
    private static bool Appended(object result) => (bool)CaptureCode.Get(result, "Appended")!;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(13, 0)]
    [InlineData(0, 17)]
    [InlineData(13, 17)]
    public void Variable_shifts_restore_every_source_pixel_and_keep_sticky_bands_once(int header, int footer)
    {
        const int width = 79, viewport = 190;
        var source = Noise(width, 1300); var head = Noise(width, header, 71); var foot = Noise(width, footer, 72);
        object View(int offset) => Frame(width, head.Concat(Crop(source, width, offset, viewport)).Concat(foot).ToArray());
        var state = Start(View(0)); var original = state; int offset = 0;
        foreach (int dy in new[] { 1, 47, 11, 93, 2, 71, 33, 120, 17 })
        {
            offset += dy; var result = Append(state, View(offset));
            Assert.True(Appended(result)); Assert.Equal(dy, CaptureCode.Get(result, "Shift"));
            Assert.Equal(header, CaptureCode.Get(result, "Header")); Assert.Equal(footer, CaptureCode.Get(result, "Footer"));
            state = State(result);
        }
        var expected = head.Concat(Crop(source, width, 0, viewport + offset)).Concat(foot).ToArray();
        Assert.Equal(expected, Compose(state)); Assert.Equal(viewport + offset + header + footer, Height(state));
        Assert.Equal(head.Concat(Crop(source, width, 0, viewport)).Concat(foot), Compose(original)); // Prior states stay unchanged.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Small_pixel_noise_and_blinking_caret_do_not_change_displacement(bool sticky)
    {
        const int width = 83, height = 220, dy = 61;
        int header = sticky ? 12 : 0, footer = sticky ? 14 : 0;
        var source = Noise(width, 700); var head = Noise(width, header, 8); var foot = Noise(width, footer, 9);
        var first = head.Concat(Crop(source, width, 0, height)).Concat(foot).ToArray();
        var next = head.Concat(Crop(source, width, dy, height)).Concat(foot).ToArray();
        for (int i = header * width * 4; i < (header + height) * width * 4; i++)
            if (i % 4 != 3) next[i] = (byte)Math.Clamp(next[i] + (i % 3 - 1), 0, 255);
        for (int y = header + 50; y < header + 65; y++)
            for (int c = 0; c < 3; c++) next[(y * width + 7) * 4 + c] = 255;
        var result = Append(Start(Frame(width, first)), Frame(width, next));
        Assert.True(Appended(result)); Assert.Equal(dy, CaptureCode.Get(result, "Shift"));
        Assert.Equal(height + header + footer + dy, Height(State(result)));
    }

    [Fact]
    public void Upward_unchanged_unmatched_and_ambiguous_frames_are_dropped_without_changing_reference()
    {
        const int width = 51, height = 140;
        var source = Noise(width, 900); object View(int y) => Frame(width, Crop(source, width, y, height));
        var state = Start(View(90));
        foreach (var frame in new[] { View(90), View(40), View(600), Frame(width, Noise(width, height, 99)) })
        {
            var result = Append(state, frame); Assert.False(Appended(result)); Assert.Same(state, State(result));
        }
        // A dropped upward frame must not become the new anchor.
        var down = Append(state, View(120)); Assert.True(Appended(down)); Assert.Equal(30, CaptureCode.Get(down, "Shift"));
        var flat = new byte[width * height * 4]; var flat2 = (byte[])flat.Clone(); flat2[50] = 1;
        Assert.False(Appended(Append(Start(Frame(width, flat)), Frame(width, flat2))));
    }

    [Fact]
    public void Exact_30000_pixel_limit_truncates_only_new_content_and_retains_one_footer()
    {
        const int width = 9, height = 380, footer = 11, dy = 223;
        var source = Noise(width, 31000); var foot = Noise(width, footer, 12);
        object View(int y) => Frame(width, Crop(source, width, y, height).Concat(foot).ToArray());
        var state = Start(View(0)); int offset = 0;
        while (!(bool)CaptureCode.Get(state, "AtLimit")!)
        {
            offset += dy; var result = Append(state, View(offset)); Assert.True(Appended(result)); state = State(result);
        }
        Assert.Equal(30000, Height(state));
        Assert.Equal(Crop(source, width, 0, 30000 - footer).Concat(foot), Compose(state));
        Assert.False(Appended(Append(state, View(offset + dy))));
    }

    [Fact]
    public void Preview_samples_whole_image_without_changing_source_or_height_limit()
    {
        const int width = 85;
        var pixels = Noise(width, 300); var state = Start(Frame(width, pixels), 201);
        var preview = CaptureCode.Call("ScrollStitcher", "Preview", state, 17)!;
        Assert.Equal(17, CaptureCode.Get(preview, "Width")); Assert.Equal(41, CaptureCode.Get(preview, "Height"));
        Assert.Equal(Crop(pixels, width, 0, 201), Compose(state));
        Assert.True((bool)CaptureCode.Get(state, "AtLimit")!);
    }

    [Fact]
    public void Preview_matches_the_per_pixel_reference_across_stitched_slices()
    {
        const int width = 97, viewport = 240, dy = 53;
        var source = Noise(width, viewport + dy * 6);
        byte[] View(int offset) => Crop(source, width, offset, viewport);
        var state = Start(Frame(width, View(0)));
        for (int i = 1; i <= 6; i++) state = CaptureCode.Get(Append(state, Frame(width, View(i * dy))), "State")!;
        int total = (int)CaptureCode.Get(state, "Height")!;
        Assert.Equal(viewport + dy * 6, total);
        var preview = CaptureCode.Call("ScrollStitcher", "Preview", state, 31)!;
        int pw = (int)CaptureCode.Get(preview, "Width")!, ph = (int)CaptureCode.Get(preview, "Height")!;
        var actual = (byte[])CaptureCode.Get(preview, "Pixels")!;
        var composed = Compose(state); double scale = (double)pw / width;
        Assert.Equal(31, pw);
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
            {
                int sy = Math.Min(total - 1, (int)(y / scale)), sx = Math.Min(width - 1, (int)(x / scale));
                Assert.Equal(composed.AsSpan((sy * width + sx) * 4, 4).ToArray(), actual.AsSpan((y * pw + x) * 4, 4).ToArray());
            }
    }

    [Fact]
    public void Text_like_content_with_repeated_blank_rows_still_has_unique_alignment()
    {
        const int width = 167, viewport = 320;
        var random = new Random(81); var source = Enumerable.Repeat((byte)255, width * 1200 * 4).ToArray();
        for (int y = 0; y < 1200; y++)
            if (y % 23 is > 5 and < 19)
                for (int x = 20; x < width - 20; x++)
                    if (random.Next(3) == 0)
                        for (int c = 0; c < 3; c++) source[(y * width + x) * 4 + c] = 30;
        var state = Start(Frame(width, Crop(source, width, 0, viewport))); int offset = 0;
        foreach (int dy in new[] { 23, 47, 61, 115 })
        {
            offset += dy; var result = Append(state, Frame(width, Crop(source, width, offset, viewport)));
            Assert.True(Appended(result)); Assert.Equal(dy, CaptureCode.Get(result, "Shift")); state = State(result);
        }
        Assert.Equal(Crop(source, width, 0, viewport + offset), Compose(state));
    }

    [Fact]
    public void Dense_small_steps_on_text_like_content_stay_pixel_exact()
    {
        // The live session now samples back-to-back while the wheel moves, so most steps are only a few pixels. Ambiguous
        // steps may be skipped (the previous frame stays the reference) but whatever is composed must be exact.
        const int width = 167, viewport = 320, total = 2400;
        var random = new Random(5); var source = Enumerable.Repeat((byte)255, width * (total + viewport) * 4).ToArray();
        for (int y = 0; y < total + viewport; y++)
            if (y % 23 is > 5 and < 19)
                for (int x = 20; x < width - 20; x++)
                    if (random.Next(3) == 0)
                        for (int c = 0; c < 3; c++) source[(y * width + x) * 4 + c] = 30;
        var state = Start(Frame(width, Crop(source, width, 0, viewport))); int offset = 0, appended = 0;
        var steps = new[] { 3, 5, 2, 9, 4, 7, 1, 6, 8 }; int index = 0;
        while (offset + viewport + 9 < total + viewport)
        {
            offset += steps[index++ % steps.Length];
            var result = Append(state, Frame(width, Crop(source, width, offset, viewport)));
            if (Appended(result)) { state = State(result); appended++; }
        }
        int height = Height(state);
        Assert.True(appended > 100, "dense sampling should still append most of the time");
        Assert.True(height > viewport + (offset - 40), "the stitched height must follow the scroll position closely");
        Assert.Equal(Crop(source, width, 0, height), Compose(state));
    }

    [Fact]
    public void Many_one_pixel_scrolls_retain_rows_proportional_to_output_instead_of_full_viewports()
    {
        const int width = 37, height = 130;
        var source = Noise(width, 300);
        var state = Start(Frame(width, Crop(source, width, 0, height)));
        for (int offset = 1; offset <= 60; offset++)
        {
            var result = Append(state, Frame(width, Crop(source, width, offset, height)));
            Assert.True(Appended(result)); state = State(result);
        }
        int retainedRows = 0;
        foreach (var slice in (System.Collections.IEnumerable)CaptureCode.Get(state, "Slices")!)
            retainedRows += (int)CaptureCode.Get(CaptureCode.Get(slice, "Frame")!, "Height")!;
        Assert.Equal(190, retainedRows); Assert.Equal(Crop(source, width, 0, 190), Compose(state));
    }

    [Theory]
    [InlineData(800, 100, 200, 1008)]
    [InlineData(1700, 100, 200, 1392)]
    [InlineData(100, 100, 1700, 1492)]
    public void Preview_placement_prefers_right_then_left_then_inside(int x, int y, int width, int expectedX)
    {
        var screen = new PixelRect(0, 0, 1920, 1080); var region = new PixelRect(x, y, width, 600);
        var result = CaptureCode.Pixels(CaptureCode.Call("ScrollPreviewLayout", "Place", CaptureCode.Rect(screen), CaptureCode.Rect(region), 300, 500, 8));
        Assert.Equal(expectedX, result.X); Assert.Equal(y, result.Y); Assert.Equal(300, result.Width); Assert.Equal(500, result.Height);
    }

    [Fact]
    public void Preview_and_borders_support_negative_desktop_coordinates_and_never_cover_region_with_border()
    {
        var screen = new PixelRect(-1920, -120, 1920, 1080); var region = new PixelRect(-600, 700, 500, 200);
        var placed = CaptureCode.Pixels(CaptureCode.Call("ScrollPreviewLayout", "Place", CaptureCode.Rect(screen), CaptureCode.Rect(region), 300, 600, 8));
        Assert.Equal(-908, placed.X); Assert.Equal(360, placed.Y);
        var borders = (System.Collections.IEnumerable)CaptureCode.Call("ScrollPreviewLayout", "Borders", CaptureCode.Rect(region), 2)!;
        int count = 0;
        foreach (var border in borders)
        {
            var b = CaptureCode.Pixels(border); count++;
            Assert.True(b.Right <= region.X || b.X >= region.Right || b.Bottom <= region.Y || b.Y >= region.Bottom);
        }
        Assert.Equal(4, count);
    }
}
