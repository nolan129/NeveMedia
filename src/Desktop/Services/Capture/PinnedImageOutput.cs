using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Services.Capture;

public static class PinnedImageLogic
{
    public static double ClampZoom(double zoom) => double.IsNaN(zoom) ? 1 : Math.Clamp(zoom, 0.1, 4);
    public static double Zoom(double current, int delta) => ClampZoom(current * Math.Pow(1.1, delta / 120.0));
}

internal static class PinnedImageOutput
{
    internal static async Task SaveAsync(Window owner, BitmapSource image, CapturePreferences preferences)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Lưu ảnh ghim", InitialDirectory = await Task.Run(() => CaptureImageOutput.TryPrepareFolder(preferences.Folder)) ?? "",
            FileName = CaptureFileName.Create(DateTime.Now, preferences.ImageFormat), DefaultExt = "." + preferences.ImageFormat,
            Filter = "Ảnh PNG (*.png)|*.png|Ảnh JPG (*.jpg)|*.jpg", FilterIndex = preferences.ImageFormat == "jpg" ? 2 : 1, AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog(owner) != true) return;
        string path = dialog.FileName;
        string format = Path.GetExtension(path).ToLowerInvariant() switch { ".png" => "png", ".jpg" or ".jpeg" => "jpg", _ => throw new IOException("Chọn đuôi .png hoặc .jpg.") };
        await Task.Run(async () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { await File.WriteAllBytesAsync(staging, CaptureImageOutput.Encode(image, format)); File.Move(staging, path, true); }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        });
    }
}
