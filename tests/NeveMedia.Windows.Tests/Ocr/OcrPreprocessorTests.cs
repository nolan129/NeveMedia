using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Windows.Tests.Ocr;

public class OcrPreprocessorTests
{
    [Fact]
    public async Task SmallPaddedTransparentImageIsDoubledAndFlattened()
    {
        var image = new OcrImage([0, 0, 0, 0, 12, 34, 56, 0], 1, 1, 8);
        var result = await OcrPreprocessor.PrepareAsync(image, default);
        Assert.Equal((2, 2, 8), (result.Width, result.Height, result.Stride));
        Assert.All(result.Bytes, value => Assert.Equal(255, value));
    }

    [Fact]
    public async Task SmallTextOnTallImageTriggersDoubling()
    {
        var bytes = Enumerable.Repeat((byte)255, 100 * 650 * 4).ToArray();
        for (int y = 100; y < 112; y++)
            for (int x = 10; x < 90; x += 4)
                for (int c = 0; c < 3; c++) bytes[(y * 100 + x) * 4 + c] = 0;
        var output = await OcrPreprocessor.PrepareAsync(new(bytes, 100, 650, 400), default);
        Assert.Equal((200, 1300), (output.Width, output.Height));
    }

    [Fact]
    public async Task TallBlankImageKeepsSizeAndInvalidBuffersAreRejected()
    {
        var image = new OcrImage(Enumerable.Repeat((byte)255, 4 * 600).ToArray(), 1, 600, 4);
        Assert.Equal(600, (await OcrPreprocessor.PrepareAsync(image, default)).Height);
        Assert.Throws<ArgumentException>(() => OcrPreprocessor.Validate(new([], 1, 1, 4)));
        Assert.Throws<ArgumentException>(() => OcrPreprocessor.Validate(new(new byte[8], 2, 1, 4)));
        Assert.Throws<ArgumentException>(() => OcrPreprocessor.Validate(new([], int.MaxValue, 1, int.MaxValue)));
    }

    [Fact]
    public void GrayscaleBmpHasPalettePaddedRowsAndBottomUpPixels()
    {
        var image = new OcrImage([0, 0, 255, 255, 255, 0, 0, 255], 1, 2, 4);
        byte[] bmp = OcrPreprocessor.GrayscaleBmp(image, default);
        Assert.Equal((byte)'B', bmp[0]); Assert.Equal((byte)'M', bmp[1]);
        int offset = BitConverter.ToInt32(bmp, 10);
        Assert.Equal(8, BitConverter.ToInt16(bmp, 28));
        Assert.Equal(29, bmp[offset]); // blue bottom row
        Assert.Equal(77, bmp[offset + 4]); // red top row
    }
}
