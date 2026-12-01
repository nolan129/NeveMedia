using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Infrastructure.Ocr;
using Tesseract;
using Xunit.Abstractions;

namespace NeveMedia.Windows.Tests.Ocr;

public sealed class OcrIntegrationFactAttribute : FactAttribute
{
    public OcrIntegrationFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("NM_OCR_TESTS") != "1")
            Skip = "Đặt NM_OCR_TESTS=1 để tải dữ liệu và chạy Windows/Tesseract OCR thật.";
    }
}

public sealed class OcrIntegrationTests(ITestOutputHelper output)
{
    [OcrIntegrationFact]
    public async Task RenderedVietnameseChineseAndEnglishAreRecognizedByRealEngines()
    {
        var elapsed = Stopwatch.StartNew();
        var service = new OcrService();
        var vietnamese = Render("Xin chào thế giới, phụ đề tiếng Việt", "Segoe UI");
        var chinese = Render("字幕全部在本地生成", "Microsoft YaHei");
        var english = Render("Hello OCR world", "Segoe UI");
        await Check(service, vietnamese, OcrLanguage.Vietnamese, "tesseract", ["chào", "Việt"]);
        await Check(service, chinese, OcrLanguage.Chinese, "windows", ["字幕", "本地"]);
        await Check(service, english, OcrLanguage.English, "windows", ["Hello", "world"]);
        await Check(service, chinese, OcrLanguage.Auto, "windows", ["字幕", "本地"]);
        await Check(service, vietnamese, OcrLanguage.Auto, "tesseract", ["chào", "Việt"]);
        await Check(new OcrService(preference: OcrEnginePreference.Tesseract), english,
            OcrLanguage.English, "tesseract", ["Hello", "world"]);

        // Compare both modes on a screenshot-like multi-line region, preserving the text/timing evidence.
        var prepared = await OcrPreprocessor.PrepareAsync(Render("Hello OCR world\nXin chào thế giới, phụ đề tiếng Việt", "Segoe UI"), default);
        using var pix = Pix.LoadFromMemory(OcrPreprocessor.GrayscaleBmp(prepared, default));
        using var engine = new TesseractEngine(TesseractData.GetDefaultDirectory(), "vie+eng", EngineMode.LstmOnly);
        foreach (var mode in new[] { PageSegMode.Auto, PageSegMode.SingleBlock })
        {
            var timer = Stopwatch.StartNew();
            using var page = engine.Process(pix, mode);
            string text = page.GetText();
            output.WriteLine($"PSM {mode}: {timer.Elapsed.TotalSeconds:F3}s | {text.Trim()}");
            if (mode == PageSegMode.Auto)
            {
                Assert.Contains("Hello", text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Việt", text, StringComparison.OrdinalIgnoreCase);
            }
        }
        output.WriteLine($"Total real OCR (including initial download and PSM comparison): {elapsed.Elapsed.TotalSeconds:F3}s");
    }

    private async Task Check(IOcrService service, OcrImage image, OcrLanguage language, string engine, string[] keywords)
    {
        var timer = Stopwatch.StartNew();
        var result = await service.RecognizeAsync(image, language);
        output.WriteLine($"{language}/{result.Engine}/{result.LanguageTag}: {timer.Elapsed.TotalSeconds:F3}s | {result.Text}");
        Assert.Equal(engine, result.Engine);
        foreach (string keyword in keywords) Assert.Contains(keyword, result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(result.Lines);
        Assert.Equal(result.Text, OcrText.JoinLines(result.Lines));
    }

    private static OcrImage Render(string text, string fontName)
    {
        OcrImage? image = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(fontName), 34, Brushes.Black, 1);
                int width = (int)Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 80;
                int height = (int)Math.Ceiling(formatted.Height) + 80;
                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    context.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, width, height));
                    context.DrawText(formatted, new System.Windows.Point(40, 40));
                }
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                byte[] pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                // Opaque white background makes premultiplied BGRA identical to straight BGRA.
                image = new(pixels, width, height, width * 4);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure is not null) throw new InvalidOperationException("Không render được ảnh OCR thử nghiệm.", failure);
        return image!;
    }
}
