namespace NeveMedia.Infrastructure.Ocr;

public enum OcrLanguage { Auto, Vietnamese, English, Chinese }
public enum OcrEnginePreference { Auto, Windows, Tesseract }
public enum OcrStage { Downloading, Preprocessing, Recognizing, Completed }

/// <summary>Top-down BGRA32, straight alpha. Do not mutate Bytes until recognition completes.</summary>
public sealed record OcrImage(byte[] Bytes, int Width, int Height, int Stride);
public sealed record OcrProgress(OcrStage Stage, string Message, string? FileName = null,
    long BytesReceived = 0, long? TotalBytes = null);
/// <summary>Confidence is in [0,1]; Windows does not expose it.</summary>
public sealed record OcrResult(string Text, string Engine, string LanguageTag,
    float? Confidence, IReadOnlyList<string> Lines);

public interface IOcrService
{
    bool IsLanguageReady(OcrLanguage language);
    Task EnsureDataAsync(OcrLanguage language, IProgress<OcrProgress>? progress = null,
        CancellationToken ct = default);
    Task<OcrResult> RecognizeAsync(OcrImage image, OcrLanguage language,
        IProgress<OcrProgress>? progress = null, CancellationToken ct = default);
}
