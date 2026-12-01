using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Windows.Tests.Ocr;

public class OcrTextTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData(" \r\n\t", 0)]
    [InlineData("Hello OCR world", 0)]
    [InlineData("字幕全部在本地生成", 1)]
    [InlineData("中 文 a b", 0.5)]
    [InlineData("中文,ab", 0.4)]
    [InlineData("𠀀a", 0.5)]
    [InlineData("𰀀a", 0.5)]
    public void CjkRatioCountsScalarsExcludingOnlyWhitespace(string text, double ratio) =>
        Assert.Equal(ratio, OcrText.CjkRatio(text), 8);

    private static OcrResult Result(string text, string engine) => new(text, engine, "test", null, [text]);

    [Theory]
    [InlineData("中文中abcdefg", true)] // exactly 30%
    [InlineData("中文abcdefgh", false)]
    [InlineData("字幕全部在本地生成", true)]
    [InlineData("Hello world", false)]
    [InlineData("", false)]
    public void AutoUsesThirtyPercentThreshold(string windowsText, bool useWindows)
    {
        var tess = Result("Xin chào thế giới", "tesseract");
        var windows = Result(windowsText, "windows");
        Assert.Same(useWindows ? windows : tess, OcrText.SelectAuto(tess, windows));
    }

    [Fact]
    public void AutoFallsBackToSurvivingEngineIncludingNonChineseWindows()
    {
        var tess = Result("Xin chào", "tesseract"); var windows = Result("Hello", "windows");
        Assert.Same(tess, OcrText.SelectAuto(tess, null));
        Assert.Same(windows, OcrText.SelectAuto(null, windows));
        Assert.Throws<InvalidOperationException>(() => OcrText.SelectAuto(null, null));
    }

    [Fact]
    public void ChineseWordsJoinWithoutSpacesWhileLatinAndLineBoundariesRemain()
    {
        Assert.Equal("字幕全部在本地生成", OcrText.JoinWords(["字", "幕", "全部", "在", "本地", "生成"]));
        Assert.Equal("Hello OCR world", OcrText.JoinWords(["Hello", "OCR", "world"]));
        Assert.Equal("字幕 Hello world 中文", OcrText.JoinWords(["字", "幕", "Hello", "world", "中", "文"]));
        Assert.Equal("𠀀中", OcrText.JoinWords(["𠀀", "中"]));
        Assert.Equal("Hello world", OcrText.JoinWords([" ", " Hello ", "", "world"]));
        Assert.Equal("字幕" + Environment.NewLine + "Hello", OcrText.JoinLines(["字幕", "Hello"]));
    }
}
