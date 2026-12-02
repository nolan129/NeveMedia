using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class PhaseTwoCaptureTests
{
    [Theory]
    [InlineData("Xin chào, đây là tiếng Việt", "vi", "vi", "en")]
    [InlineData("Hello world", "vi", "en", "vi")]
    [InlineData("你好世界", "zh-Hans-CN", "zh", "vi")]
    [InlineData("Xin chao ban", "vi", "vi", "en")]
    [InlineData("Bonjour, le café est prêt", "vi", "en", "vi")]
    public void Translation_direction_uses_text_not_vie_eng_model_tag(string text, string tag, string source, string target)
    {
        Assert.Equal(source, CaptureCode.Call("CaptureTranslationDirection", "Source", text, tag));
        Assert.Equal(target, CaptureCode.Call("CaptureTranslationDirection", "Target", source));
    }

    [Theory]
    [InlineData(1, -120000, 0.1)] [InlineData(1, 120000, 4)]
    [InlineData(1, 120, 1.1)] [InlineData(0.1, -120, 0.1)] [InlineData(4, 120, 4)]
    public void Pin_zoom_is_clamped(double current, int delta, double expected) =>
        Assert.Equal(expected, (double)CaptureCode.Call("PinnedImageLogic", "Zoom", current, delta)!, 6);

    [Theory]
    [InlineData(100, 100, 200, 200, 308)]
    [InlineData(100, 600, 200, 180, 172)]
    [InlineData(0, 0, 1200, 800, 372)]
    public void Ocr_panel_geometry_prefers_below_above_inside(int x, int y, int width, int height, int expectedY)
    {
        var result = CaptureCode.Pixels(CaptureCode.Call("CaptureGeometry", "PlaceToolbar", CaptureCode.Rect(new(0, 0, 1200, 800)), CaptureCode.Rect(new(x, y, width, height)), 414, 420, 8));
        Assert.Equal(expectedY, result.Y);
        Assert.InRange(result.X, 0, 786); Assert.InRange(result.Bottom, 1, 800);
    }

    [Theory]
    [InlineData("https://example.com", true)] [InlineData("http://example.com/path", true)]
    [InlineData("file:///C:/Windows", false)] [InlineData("javascript:alert(1)", false)] [InlineData("example.com", false)]
    public void Qr_only_opens_http_https(string text, bool expected) => Assert.Equal(expected, CaptureCode.Call("QrCodeLogic", "IsWebLink", text));

    [Theory]
    [InlineData(1)] [InlineData(2)]
    public void Zxing_generated_qr_decodes_original_and_enlarged(int scale)
    {
        var zxing = Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(CaptureCode.Type("QrCodeLogic").Assembly.Location)!, "zxing.dll"));
        object writer = Activator.CreateInstance(zxing.GetType("ZXing.BarcodeWriterPixelData", true)!)!;
        writer.GetType().GetProperty("Format")!.SetValue(writer, Enum.Parse(zxing.GetType("ZXing.BarcodeFormat", true)!, "QR_CODE"));
        var options = Activator.CreateInstance(zxing.GetType("ZXing.Common.EncodingOptions", true)!)!;
        foreach (var (property, value) in new[] { ("Width", 96), ("Height", 96), ("Margin", 2) }) options.GetType().GetProperty(property)!.SetValue(options, value);
        writer.GetType().GetProperty("Options")!.SetValue(writer, options);
        var data = writer.GetType().GetMethod("Write", [typeof(string)])!.Invoke(writer, ["https://example.com/QR?value=42"])!;
        var pixels = (byte[])data.GetType().GetProperty("Pixels")!.GetValue(data)!;
        int width = (int)data.GetType().GetProperty("Width")!.GetValue(data)!, height = (int)data.GetType().GetProperty("Height")!.GetValue(data)!;
        Assert.Equal("https://example.com/QR?value=42", CaptureCode.Call("QrCodeLogic", "DecodePixels", pixels, width, height, scale));
    }
    [Fact] public void Blank_qr_image_has_no_result()
    {
        var pixels = Enumerable.Repeat((byte)255, 64 * 64 * 4).ToArray();
        Assert.Null(CaptureCode.Call("QrCodeLogic", "DecodePixels", pixels, 64, 64, 1));
        Assert.Null(CaptureCode.Call("QrCodeLogic", "DecodePixels", pixels, 64, 64, 2));
    }

    [Fact] public async Task Ocr_state_reports_busy_then_result_and_passes_selected_image()
    {
        var fake = new PendingOcr(); var image = new OcrImage(new byte[24], 3, 2, 12);
        using var state = (IDisposable)CaptureCode.New("OcrPanelState", fake, null, false);
        Assert.Equal(true, CaptureCode.Get(state, "Busy"));
        Assert.Equal("Đang nhận dạng…", CaptureCode.Get(state, "Status"));
        var run = (Task)CaptureCode.Invoke(state, "RunAsync", image, OcrLanguage.English)!;
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(image, fake.Image); Assert.Equal(OcrLanguage.English, fake.Language);
        fake.Complete("Hello world"); await run;
        Assert.Equal(false, CaptureCode.Get(state, "Busy")); Assert.Equal("Hello world", CaptureCode.Get(state, "SourceText"));
        Assert.Equal("", CaptureCode.Get(state, "Status"));
    }
    [Fact] public async Task Reselection_cancels_previous_ocr_and_ignores_late_result()
    {
        var fake = new PendingOcr();
        var state = CaptureCode.New("OcrPanelState", fake, null, false);
        var run = (Task)CaptureCode.Invoke(state, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ((IDisposable)state).Dispose(); Assert.True(fake.Token.IsCancellationRequested);
        fake.Complete("obsolete result"); await run;
        Assert.Equal("", CaptureCode.Get(state, "SourceText")); Assert.Equal(false, CaptureCode.Get(state, "Busy"));
        using var replacement = (IDisposable)CaptureCode.New("OcrPanelState", new ImmediateOcr("new region"), null, false);
        await (Task)CaptureCode.Invoke(replacement, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        Assert.Equal("new region", CaptureCode.Get(replacement, "SourceText"));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Ocr_empty_or_error_has_actionable_status(bool error)
    {
        var fake = new PendingOcr(); using var state = (IDisposable)CaptureCode.New("OcrPanelState", fake, null, false);
        var run = (Task)CaptureCode.Invoke(state, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (error) fake.Result.SetException(new InvalidOperationException("test OCR unavailable")); else fake.Complete("");
        await run;
        Assert.Equal(false, CaptureCode.Get(state, "Busy"));
        Assert.Contains(error ? "Cài đặt > Chụp màn hình" : "Không tìm thấy chữ", (string)CaptureCode.Get(state, "Status")!);
    }
    [Fact] public async Task Translation_uses_current_file_cloud_engine_and_text_only()
    {
        var google = new TextTranslator(TranslationEngines.GoogleNmt); var gemini = new TextTranslator(TranslationEngines.Gemini);
        string selected = TranslationEngines.GoogleNmt;
        var translation = CaptureCode.New("CaptureTranslationService", (Func<string>)(() => selected), new ITextTranslator[] { google, gemini });
        using var state = (IDisposable)CaptureCode.New("OcrPanelState", new ImmediateOcr("Hello world"), translation, true);
        await (Task)CaptureCode.Invoke(state, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        Assert.Equal("Hello world", google.Text); Assert.Equal("en", google.Source); Assert.Equal("vi", google.Target);
        Assert.Equal("Bản dịch", CaptureCode.Get(state, "TranslatedText")); Assert.Null(gemini.Text);
        selected = TranslationEngines.Gemini;
        Assert.Equal("Bản dịch", await (Task<string>)CaptureCode.Invoke(translation, "TranslateAsync", "Xin chào", "vi", "en", CancellationToken.None)!);
        Assert.Equal("en", gemini.Target);
    }
    [Fact] public async Task Local_worker_unavailable_keeps_source_and_reports_no_text_command()
    {
        var translation = CaptureCode.New("CaptureTranslationService", (Func<string>)(() => TranslationEngines.Nllb), Array.Empty<ITextTranslator>());
        using var state = (IDisposable)CaptureCode.New("OcrPanelState", new ImmediateOcr("Xin chào"), translation, true);
        await (Task)CaptureCode.Invoke(state, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        Assert.Equal("Xin chào", CaptureCode.Get(state, "SourceText")); Assert.Equal("", CaptureCode.Get(state, "TranslatedText"));
        Assert.Contains("worker AI", (string)CaptureCode.Get(state, "Status")!);
    }
    [Fact] public async Task Missing_cloud_key_is_shown_in_panel_with_source_preserved()
    {
        var translator = new TextTranslator(TranslationEngines.GoogleNmt) { Error = new TranslationException("NoKey", "Chưa thêm API key") };
        var translation = CaptureCode.New("CaptureTranslationService", (Func<string>)(() => TranslationEngines.GoogleNmt), new ITextTranslator[] { translator });
        using var state = (IDisposable)CaptureCode.New("OcrPanelState", new ImmediateOcr("Hello"), translation, true);
        await (Task)CaptureCode.Invoke(state, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        Assert.Equal("Hello", CaptureCode.Get(state, "SourceText")); Assert.Contains("API key", (string)CaptureCode.Get(state, "Status")!);
    }
    [Fact] public async Task Closing_translation_panel_cancels_request_and_ignores_late_translation()
    {
        var translator = new TextTranslator(TranslationEngines.GoogleNmt) { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var translation = CaptureCode.New("CaptureTranslationService", (Func<string>)(() => TranslationEngines.GoogleNmt), new ITextTranslator[] { translator });
        var state = CaptureCode.New("OcrPanelState", new ImmediateOcr("Hello"), translation, true);
        var run = (Task)CaptureCode.Invoke(state, "RunAsync", new OcrImage(new byte[4], 1, 1, 4), OcrLanguage.Auto)!;
        await translator.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Đang dịch…", CaptureCode.Get(state, "Status")); Assert.Equal("Hello", CaptureCode.Get(state, "SourceText"));
        ((IDisposable)state).Dispose(); await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(translator.Token.IsCancellationRequested); translator.Pending.SetResult("late translation");
        Assert.Equal("", CaptureCode.Get(state, "TranslatedText"));
    }
    [Fact] public void Highlighter_and_watermark_render_and_change_pixels()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var pixels = Enumerable.Repeat((byte)255, 300 * 200 * 4).ToArray();
                var bitmap = BitmapSource.Create(300, 200, 96, 96, PixelFormats.Bgra32, null, pixels, 1200);
                var doc = CaptureCode.New("AnnotationDocument"); var renderer = CaptureCode.New("AnnotationRenderer", bitmap);
                var shape = CaptureCode.New("AnnotationObject", CaptureCode.Tool("Highlighter"), CaptureCode.Array("CapturePoint", CaptureCode.Point(20, 100), CaptureCode.Point(280, 100)), CaptureCode.New("AnnotationStyle", 0xFFFFD542u, 20.0, 24.0, 12), "", 0);
                CaptureCode.Invoke(doc, "Add", shape);
                var marked = (BitmapSource)CaptureCode.Invoke(renderer, "Compose", doc)!;
                var data = new byte[pixels.Length]; marked.CopyPixels(data, 1200, 0);
                // White base + 40% yellow: blue near 179, with red still 255.
                Assert.InRange(data[(100 * 300 + 150) * 4], (byte)170, (byte)190);
                doc.GetType().GetProperty("WatermarkText")!.SetValue(doc, "Máy thử nghiệm");
                var watermarked = (BitmapSource)CaptureCode.Invoke(renderer, "Compose", doc)!;
                Assert.Equal(300, watermarked.PixelWidth); Assert.Equal(200, watermarked.PixelHeight);
                var watermarkPixels = new byte[pixels.Length]; watermarked.CopyPixels(watermarkPixels, 1200, 0);
                Assert.False(data.SequenceEqual(watermarkPixels));
                CaptureCode.Invoke(doc, "Clear"); Assert.Null(CaptureCode.Get(doc, "WatermarkText"));
            }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(10))); Assert.Null(failure);
    }

    private class ImmediateOcr(string text) : IOcrService
    {
        public bool IsLanguageReady(OcrLanguage language) => true;
        public Task EnsureDataAsync(OcrLanguage language, IProgress<OcrProgress>? progress = null, CancellationToken ct = default) => Task.CompletedTask;
        public virtual Task<OcrResult> RecognizeAsync(OcrImage image, OcrLanguage language, IProgress<OcrProgress>? progress = null, CancellationToken ct = default) => Task.FromResult(new OcrResult(text, "fake", "vi", 1, [text]));
    }
    private sealed class PendingOcr() : ImmediateOcr("")
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<OcrResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public OcrImage? Image; public OcrLanguage Language; public CancellationToken Token;
        public override Task<OcrResult> RecognizeAsync(OcrImage image, OcrLanguage language, IProgress<OcrProgress>? progress = null, CancellationToken ct = default)
        { Image = image; Language = language; Token = ct; Started.SetResult(); return Result.Task; }
        public void Complete(string text) => Result.SetResult(new(text, "fake", "vi", 1, [text]));
    }
    private sealed class TextTranslator(string engine) : ITextTranslator
    {
        public string EngineId => engine; public string DisplayName => engine; public bool SendsTextOffDevice => true;
        public string? Text, Source, Target; public Exception? Error;
        public TaskCompletionSource<string>? Pending;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token;
        public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
        { Text = text; Source = sourceLanguage; Target = targetLanguage; Token = cancellationToken; Started.TrySetResult(); return Pending?.Task ?? (Error is null ? Task.FromResult("Bản dịch") : Task.FromException<string>(Error)); }
    }
}
