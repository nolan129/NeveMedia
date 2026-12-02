using System.IO;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Services.Capture;

internal static class ScrollImageOutput
{
    internal static Task SaveAsync(BitmapSource image, string path) => Task.Run(async () =>
    {
        string format = Path.GetExtension(path).ToLowerInvariant() switch
        { ".png" => "png", ".jpg" or ".jpeg" => "jpg", _ => throw new IOException("Chọn đuôi .png hoặc .jpg.") };
        var bytes = CaptureImageOutput.Encode(image, format);
        string? directory = Path.GetDirectoryName(path); if (directory is not null) Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllBytesAsync(temporary, bytes); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    });
}
