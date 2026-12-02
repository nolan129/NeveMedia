using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>One recognition per region. Late OCR/progress/translation results never update a removed panel.</summary>
public sealed class OcrPanelState(IOcrService ocr, ICaptureTranslationService? translation = null, bool translate = false) : IDisposable
{
    private readonly CancellationTokenSource life = new();
    private bool disposed, started;
    public bool Busy { get; private set; } = true;
    public string Status { get; private set; } = "Đang nhận dạng…";
    public string SourceText { get; private set; } = "";
    public string TranslatedText { get; private set; } = "";
    public event Action? Changed;
    public async Task RunAsync(OcrImage image, OcrLanguage language)
    {
        if (started) throw new InvalidOperationException("Mỗi bảng chỉ nhận dạng một vùng.");
        started = true;
        var ct = life.Token;
        if (disposed) return;
        try
        {
            var progress = new Progress<OcrProgress>(p => { if (!disposed && Busy && SourceText.Length == 0) { Status = OcrModeLogic.ProgressText(p); Changed?.Invoke(); } });
            var result = await Task.Run(() => ocr.RecognizeAsync(image, language, progress, ct), ct);
            if (disposed) return;
            SourceText = result.Text.Trim();
            Status = SourceText.Length == 0 ? "Không tìm thấy chữ trong vùng chọn." : "";
            if (translate && SourceText.Length > 0)
            {
                Status = "Đang dịch…"; Changed?.Invoke();
                if (translation is null) throw new InvalidOperationException("Dịch vụ dịch chưa khả dụng. Kiểm tra Cài đặt > Phụ đề AI.");
                string source = CaptureTranslationDirection.Source(SourceText, result.LanguageTag);
                var translated = await translation.TranslateAsync(SourceText, source, CaptureTranslationDirection.Target(source), ct).WaitAsync(ct);
                if (disposed) return;
                if (string.IsNullOrWhiteSpace(translated)) throw new InvalidOperationException("Engine không trả về bản dịch.");
                TranslatedText = translated.Trim(); Status = "";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            if (disposed) return;
            Status = SourceText.Length > 0 && translate ? "Không dịch được: " + error.Message : OcrModeLogic.ErrorText(error);
        }
        finally { if (!disposed) { Busy = false; Changed?.Invoke(); } }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; Busy = false; life.Cancel(); Changed = null;
        // Native OCR may still observe its token after cancellation; keep its source alive until completion.
    }
}
