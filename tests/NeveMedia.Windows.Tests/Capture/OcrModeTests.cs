using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services;
using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class OcrModeTests
{
    [Theory]
    [InlineData("vi", OcrLanguage.Vietnamese)] [InlineData("en", OcrLanguage.English)] [InlineData("zh", OcrLanguage.Chinese)]
    [InlineData("auto", OcrLanguage.Auto)] [InlineData(null, OcrLanguage.Auto)] [InlineData("xx", OcrLanguage.Auto)]
    public void Setting_maps_to_ocr_language(string? setting, OcrLanguage expected) =>
        Assert.Equal(expected.ToString(), CaptureCode.Call("OcrModeLogic", "Language", setting)!.ToString());

    [Fact]
    public void Crop_rect_is_relative_to_monitor_including_negative_desktop_coordinates()
    {
        var rect = (Int32Rect)CaptureCode.Call("OcrModeLogic", "CropRect", CaptureCode.Rect(new(-1600, 380, 250, 220)),
            CaptureCode.Rect(new(-1920, 116, 1920, 1080)), 1920, 1080)!;
        Assert.Equal(new Int32Rect(320, 264, 250, 220), rect);
        // Clipped to the monitor image; fully outside is rejected.
        var clipped = (Int32Rect)CaptureCode.Call("OcrModeLogic", "CropRect", CaptureCode.Rect(new(1800, 1100, 300, 300)),
            CaptureCode.Rect(new(0, 0, 1920, 1200)), 1920, 1200)!;
        Assert.Equal(new Int32Rect(1800, 1100, 120, 100), clipped);
        var outside = Assert.Throws<TargetInvocationException>(() => CaptureCode.Call("OcrModeLogic", "CropRect",
            CaptureCode.Rect(new(5000, 0, 10, 10)), CaptureCode.Rect(new(0, 0, 1920, 1200)), 1920, 1200));
        Assert.IsType<ArgumentException>(outside.InnerException);
    }

    [Fact]
    public void Crop_returns_top_down_bgra_pixels_of_the_region()
    {
        // 4x2 image, unique blue per pixel; crop the 2x1 block at (1,1) in a monitor placed at (-4,0).
        var pixels = new byte[4 * 2 * 4];
        for (int i = 0; i < 8; i++) { pixels[i * 4] = (byte)(10 * i); pixels[i * 4 + 3] = 255; }
        var image = BitmapSource.Create(4, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 16);
        var result = (OcrImage)CaptureCode.Call("OcrModeLogic", "Crop", image, CaptureCode.Rect(new(-4, 0, 4, 2)), CaptureCode.Rect(new(-3, 1, 2, 1)))!;
        Assert.Equal(2, result.Width); Assert.Equal(1, result.Height); Assert.Equal(8, result.Stride);
        Assert.Equal(50, result.Bytes[0]); Assert.Equal(60, result.Bytes[4]);
    }

    [Fact]
    public void Progress_and_error_texts_are_vietnamese_and_actionable()
    {
        Assert.Equal("Đang tải dữ liệu nhận dạng… 50%", CaptureCode.Call("OcrModeLogic", "ProgressText",
            new OcrProgress(OcrStage.Downloading, "", "vie.traineddata", 50, 100)));
        Assert.Equal("Đang nhận dạng…", CaptureCode.Call("OcrModeLogic", "ProgressText", new OcrProgress(OcrStage.Recognizing, "")));
        Assert.Contains("Cài đặt > Chụp màn hình", (string)CaptureCode.Call("OcrModeLogic", "ErrorText", new InvalidOperationException("x"))!);
    }
}
