using Tesseract;
using Windows.Globalization;
using WindowsEngine = Windows.Media.Ocr.OcrEngine;

namespace NeveMedia.Infrastructure.Ocr;

/// <summary>Offline recognition after the first verified data installation. No UI framework dependency.</summary>
public sealed class OcrService : IOcrService
{
    private readonly TesseractData data;
    private readonly OcrEnginePreference preference;

    public OcrService(TesseractData? data = null, OcrEnginePreference preference = OcrEnginePreference.Auto)
    {
        if (!Enum.IsDefined(preference)) throw new ArgumentOutOfRangeException(nameof(preference));
        this.data = data ?? new TesseractData();
        this.preference = preference;
    }

    public bool IsLanguageReady(OcrLanguage language)
    {
        ValidateLanguage(language);
        if (preference == OcrEnginePreference.Tesseract && language == OcrLanguage.Chinese) return false;
        if (preference == OcrEnginePreference.Windows || language == OcrLanguage.Chinese)
            return WindowsTag(language) is not null;
        if (preference == OcrEnginePreference.Auto && language == OcrLanguage.English && WindowsTag(language) is not null)
            return true;
        return data.IsReady(language);
    }

    public Task EnsureDataAsync(OcrLanguage language, IProgress<OcrProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            ValidateLanguage(language);
            ValidateEngine(language);
            ct.ThrowIfCancellationRequested();
            if (preference == OcrEnginePreference.Windows || language == OcrLanguage.Chinese)
            {
                if (WindowsTag(language) is null) throw MissingWindows(language);
                return;
            }
            if (preference == OcrEnginePreference.Auto && language == OcrLanguage.English && WindowsTag(language) is not null) return;
            await data.EnsureAsync(language, progress, ct).ConfigureAwait(false);
        }, ct);

    public Task<OcrResult> RecognizeAsync(OcrImage image, OcrLanguage language,
        IProgress<OcrProgress>? progress = null, CancellationToken ct = default) => Task.Run(async () =>
    {
        ValidateLanguage(language);
        ValidateEngine(language);
        ct.ThrowIfCancellationRequested();
        progress?.Report(new(OcrStage.Preprocessing, "Đang chuẩn bị ảnh OCR…"));
        var prepared = await OcrPreprocessor.PrepareAsync(image, ct).ConfigureAwait(false);
        progress?.Report(new(OcrStage.Recognizing, "Đang nhận dạng văn bản…"));
        OcrResult result;
        if (preference == OcrEnginePreference.Windows || language == OcrLanguage.Chinese)
            result = await RecognizeWindowsAsync(prepared, language, ct).ConfigureAwait(false);
        else if (preference == OcrEnginePreference.Tesseract || language == OcrLanguage.Vietnamese)
            result = await RecognizeTesseractAsync(prepared, language, progress, ct).ConfigureAwait(false);
        else if (language == OcrLanguage.English)
            result = WindowsTag(language) is not null
                ? await RecognizeWindowsAsync(prepared, language, ct).ConfigureAwait(false)
                : await RecognizeTesseractAsync(prepared, language, progress, ct).ConfigureAwait(false);
        else
        {
            // Start both before awaiting either; a model download/failure must not prevent Windows OCR.
            var tessTask = CaptureAsync(() => RecognizeTesseractAsync(prepared, OcrLanguage.Auto, progress, ct), ct);
            var windowsTask = CaptureAsync(() => RecognizeWindowsAsync(prepared, OcrLanguage.Chinese, ct), ct);
            await Task.WhenAll(tessTask, windowsTask).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var tess = await tessTask.ConfigureAwait(false);
            var windows = await windowsTask.ConfigureAwait(false);
            if (tess.Result is null && windows.Result is null)
                throw new InvalidOperationException("Không thể nhận dạng OCR. " + tess.Error?.Message + " " + windows.Error?.Message,
                    new AggregateException(new[] { tess.Error, windows.Error }.OfType<Exception>()));
            result = OcrText.SelectAuto(tess.Result, windows.Result);
        }
        ct.ThrowIfCancellationRequested();
        progress?.Report(new(OcrStage.Completed, "Đã nhận dạng văn bản."));
        return result;
    }, ct);

    private async Task<OcrResult> RecognizeTesseractAsync(OcrImage image, OcrLanguage language,
        IProgress<OcrProgress>? progress, CancellationToken ct)
    {
        await data.EnsureAsync(language, progress, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            string languages = language == OcrLanguage.English ? "eng" : "vie+eng";
            // Engine + page + Pix belong to this invocation only; no native engine is shared across threads.
            using var engine = new TesseractEngine(data.DataDirectory, languages, EngineMode.LstmOnly);
            using var pix = Pix.LoadFromMemory(OcrPreprocessor.GrayscaleBmp(image, ct));
            // Auto handles screenshot regions with multiple blocks. SingleBlock assumes one text block.
            // Provisional until the opt-in multi-layout comparison can run outside the network sandbox.
            using var page = engine.Process(pix, PageSegMode.Auto);
            var lines = new List<string>();
            using var iterator = page.GetIterator();
            iterator.Begin();
            do
            {
                ct.ThrowIfCancellationRequested();
                string text = iterator.GetText(PageIteratorLevel.TextLine)?.Trim() ?? "";
                if (text.Length > 0) lines.Add(text);
            } while (iterator.Next(PageIteratorLevel.TextLine));
            // charlesw's native recognition has no managed cancellation token: cancellation is observed
            // before/after the native call and between lines, never dispose a running engine from another thread.
            ct.ThrowIfCancellationRequested();
            return new OcrResult(OcrText.JoinLines(lines), "tesseract", language == OcrLanguage.English ? "en" : "vi",
                page.GetMeanConfidence(), lines.AsReadOnly());
        }, ct).ConfigureAwait(false);
    }

    private static async Task<OcrResult> RecognizeWindowsAsync(OcrImage image, OcrLanguage language, CancellationToken ct)
    {
        string tag = WindowsTag(language) ?? throw MissingWindows(language);
        var engine = WindowsEngine.TryCreateFromLanguage(new Language(tag)) ?? throw MissingWindows(language);
        if (image.Width > WindowsEngine.MaxImageDimension || image.Height > WindowsEngine.MaxImageDimension)
            throw new ArgumentException($"Ảnh vượt giới hạn Windows OCR ({WindowsEngine.MaxImageDimension} px). Hãy chọn vùng nhỏ hơn.");
        using var bitmap = OcrPreprocessor.ToSoftwareBitmap(image);
        var recognized = await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
        var lines = recognized.Lines.Select(line => OcrText.JoinWords(line.Words.Select(word => word.Text))).ToArray();
        return new(OcrText.JoinLines(lines), "windows", engine.RecognizerLanguage.LanguageTag, null, Array.AsReadOnly(lines));
    }

    private static string? WindowsTag(OcrLanguage language)
    {
        string[] candidates = language switch
        {
            OcrLanguage.English => ["en-US"],
            OcrLanguage.Chinese or OcrLanguage.Auto => ["zh-Hans-CN", "zh-Hant", "zh-Hant-TW", "zh-TW"],
            _ => []
        };
        foreach (string tag in candidates)
            if (WindowsEngine.IsLanguageSupported(new Language(tag))) return tag;
        return null;
    }

    private static InvalidOperationException MissingWindows(OcrLanguage language) => new(
        $"Windows OCR chưa có ngôn ngữ {language}. Hãy cài gói ngôn ngữ OCR trong Cài đặt Windows, hoặc chọn Tiếng Việt/Tự động.");

    private static void ValidateLanguage(OcrLanguage language)
    {
        if (!Enum.IsDefined(language)) throw new ArgumentOutOfRangeException(nameof(language));
    }

    private void ValidateEngine(OcrLanguage language)
    {
        if (preference == OcrEnginePreference.Tesseract && language == OcrLanguage.Chinese)
            throw new NotSupportedException("Dữ liệu Tesseract chỉ hỗ trợ tiếng Việt/English. Hãy chọn Windows OCR cho tiếng Trung.");
    }

    private static async Task<(OcrResult? Result, Exception? Error)> CaptureAsync(Func<Task<OcrResult>> recognize, CancellationToken ct)
    {
        try { return (await recognize().ConfigureAwait(false), null); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return (null, ex); }
    }
}
