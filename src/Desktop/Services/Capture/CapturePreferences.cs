using System.Globalization;
using System.IO;
using NeveMedia.Application;

namespace NeveMedia.Desktop.Services.Capture;

public sealed record CapturePreferences(string Hotkey = "Ctrl+Shift+A", string OcrLanguage = "auto", string? SaveFolder = null, string ImageFormat = "png")
{
    public string WatermarkText { get; init; } = Environment.MachineName + " / " + Environment.UserName;
    public string Folder => SaveFolder ?? DefaultFolder;
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify), "NeveMedia");
    public static Task<CapturePreferences> LoadAsync(IArtifactStore store) => store.ExecuteAsync(s =>
    {
        string hotkey = s.GetSetting("capture.hotkey") ?? "Ctrl+Shift+A";
        string language = s.GetSetting("capture.ocrLanguage") ?? "auto";
        string? folder = s.GetSetting("capture.saveFolder");
        string format = s.GetSetting("capture.imageFormat") ?? "png";
        return Task.FromResult(new CapturePreferences(CaptureHotkey.TryParse(hotkey, out var key) ? key.ToString() : "Ctrl+Shift+A",
            language is "auto" or "vi" or "en" or "zh" ? language : "auto",
            folder is not null && Path.IsPathFullyQualified(folder) ? folder : null, format is "png" or "jpg" ? format : "png")
            { WatermarkText = s.GetSetting("capture.watermarkText") ?? Environment.MachineName + " / " + Environment.UserName });
    });
    public Task SaveAsync(IArtifactStore store) => store.ExecuteAsync(async s =>
    {
        await s.AtomicAsync(() =>
        {
            s.SetSetting("capture.hotkey", Hotkey); s.SetSetting("capture.ocrLanguage", OcrLanguage);
            s.SetSetting("capture.saveFolder", Folder); s.SetSetting("capture.imageFormat", ImageFormat);
            s.SetSetting("capture.watermarkText", WatermarkText);
            return Task.CompletedTask;
        });
        return true;
    });
}

public static class CaptureFileName
{
    public static string Create(DateTime localTime, string format) => "NeveMedia_" + localTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) +
        (format.ToLowerInvariant() switch { "png" => ".png", "jpg" => ".jpg", _ => throw new ArgumentException("Định dạng ảnh không hợp lệ.", nameof(format)) });
}
