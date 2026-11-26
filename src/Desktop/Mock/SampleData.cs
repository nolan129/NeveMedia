namespace NeveMedia.Desktop.Mock;

// All values are illustrative UI fixtures. No file is read or written.
public sealed record RecentFile(string Name, string Kind, string Size, string Date, string Status, string Expiry)
{
    public bool IsSelected { get; set; }
}

public static class SampleData
{
    public const string RecordingName = "Screen_2026-11-26_10-34.mp4";
    public const string VideoName = "AI Product Demo.mp4";
    public const string Duration = "03:27";
    public const string RecordingSize = "24.8 MB";
    public const string Resolution = "1920 × 1080";
    public const string VideoDetails = "06:20 · 1920 × 1080 · 86.4 MB";
    public const string RetainUntil = "14:30 · 27/11/2026";
    public const string RecordingTime = "00:03:27";
    public const string Timeline = "02:14 / 06:20";
    public const string RecordingTimeline = "0:00 / 03:27";
    public const string SaveFolder = @"C:\Users\Demo\Videos\NeveMedia";
    public const string TrimStart = "00:00:12";
    public const string TrimEnd = "00:02:14";
    public const string ScreenSource = "Màn hình 1 · 1920 × 1080";
    public const string WindowSource = "Cửa sổ mẫu · Media Toolkit";
    public const string RegionSource = "Vùng mẫu · 1280 × 720";
    public const double RecordingProgress = 0;
    public const double SubtitleProgress = 42;
    public const double AudioLevel = 48;
    public const double PlaybackProgress = 32;
    public const string SubtitleOriginal = "This new model significantly improves performance\nwhile keeping a smaller size.";
    public const string SubtitleTranslated = "Mô hình mới này cải thiện đáng kể hiệu năng\ntrong khi vẫn giữ kích thước nhỏ hơn.";
    public const string Estimate = "≈ 7.2 MB / phút";
    public const string CompressionEstimate = "≈ 9.6 MB (−61%)";
    public const string Progress = "42% · 00:48 / 01:54";
    public static IReadOnlyList<RecentFile> Files { get; } =
    [
        new(RecordingName, "Video", "24.8 MB", "10:27", "Bản tạm", "27/11 · 14:30"),
        new(VideoName, "Video", "86.4 MB", "Hôm qua", "Đã lưu", "—"),
        new("Meeting_Clip.mp4", "Video", "12.1 MB", "24/11", "Bản tạm", "27/11 · 09:00"),
        new("Subtitles_AI.srt", "SRT", "95 KB", "24/11", "Đã lưu", "—"),
        new("Reference.mp4", "Video", "8.2 MB", "23/11", "Đã mở", "—")
    ];
}
