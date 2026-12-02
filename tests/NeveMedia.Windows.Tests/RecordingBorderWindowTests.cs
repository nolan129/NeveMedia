using System.Windows.Interop;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Tests;

public class RecordingBorderWindowTests
{
    [Theory]
    [InlineData(120u)] [InlineData(144u)]
    public void Border_layout_and_pause_can_be_verified_without_showing_a_window(uint dpi) => OnSta(() =>
    {
        var rect = new PixelRect(-1600, -200, 640, 360);
        var window = BorderCode.Window(rect, "Đang quay · negative monitor", dpi);
        try
        {
            Assert.Equal(rect.Width / RegionGeometry.ScaleOf(dpi), window.Width);
            Assert.Equal(rect.Height / RegionGeometry.ScaleOf(dpi), window.Height);
            Assert.Equal(rect, BorderCode.Pixels(BorderCode.Get(window, "Rectangle")!));
            Assert.Equal(System.Windows.Media.Color.FromRgb(0xE5, 0x39, 0x35), BorderCode.Get(window, "FrameColor"));
            BorderCode.Invoke(window, "SetPaused", true);
            Assert.Equal(System.Windows.Media.Color.FromRgb(0xF5, 0xA6, 0x23), BorderCode.Get(window, "FrameColor"));
            BorderCode.Invoke(window, "SetPaused", false);
            Assert.Equal(System.Windows.Media.Color.FromRgb(0xE5, 0x39, 0x35), BorderCode.Get(window, "FrameColor"));
        }
        finally { window.Close(); }
        return 0;
    });

    private static T OnSta<T>(Func<T> work)
    {
        T result = default!; Exception? error = null;
        var thread = new Thread(() => { try { result = work(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error is not null) throw new Exception("STA failure", error);
        return result;
    }

    [Fact] public void Border_is_click_through_noactivate_and_excluded_from_capture()
    {
        var (excluded, affinity, style) = OnSta(() =>
        {
            var window = BorderCode.Window(new PixelRect(100, 100, 640, 360), "Đang quay · test");
            BorderCode.Invoke(window, "Show");
            nint h = new WindowInteropHelper(window).Handle;
            NativeMethods.GetWindowDisplayAffinity(h, out uint a);
            long ex = NativeMethods.GetWindowLongPtr(h, -20).ToInt64();
            bool flag = (bool)BorderCode.Get(window, "ExcludedFromCapture")!; window.Close();
            return (flag, a, ex);
        });
        Assert.True(excluded); Assert.Equal(0x11u, affinity);
        Assert.NotEqual(0, style & 0x20);        // WS_EX_TRANSPARENT: clicks pass through
        Assert.NotEqual(0, style & 0x08000000);  // WS_EX_NOACTIVATE
        Assert.NotEqual(0, style & 0x80);        // WS_EX_TOOLWINDOW
    }

    [Fact] public void Border_pause_and_update_do_not_throw() => OnSta(() =>
    {
        var window = BorderCode.Window(new PixelRect(0, 0, 200, 200), "Đang quay · x");
        BorderCode.Invoke(window, "Show"); BorderCode.Invoke(window, "SetPaused", true);
        BorderCode.Invoke(window, "Update", BorderCode.Rect(new PixelRect(10, 10, 300, 300)));
        BorderCode.Invoke(window, "SetPaused", false); window.Close(); return 0;
    });
}
