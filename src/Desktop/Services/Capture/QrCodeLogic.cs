using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Common;

namespace NeveMedia.Desktop.Services.Capture;

public static class QrCodeLogic
{
    public static string? Decode(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[checked(image.PixelWidth * image.PixelHeight * 4)];
        converted.CopyPixels(pixels, image.PixelWidth * 4, 0);
        return DecodePixels(pixels, image.PixelWidth, image.PixelHeight, 1) ?? DecodePixels(pixels, image.PixelWidth, image.PixelHeight, 2);
    }
    public static string? DecodePixels(byte[] bgra, int width, int height, int scale)
    {
        if (scale is not (1 or 2) || width <= 0 || height <= 0 || bgra.Length != checked(width * height * 4)) throw new ArgumentException("Ảnh QR không hợp lệ.");
        byte[] pixels = bgra;
        if (scale == 2)
        {
            pixels = new byte[checked(bgra.Length * 4)];
            for (int y = 0; y < height * 2; y++) for (int x = 0; x < width * 2; x++)
                Buffer.BlockCopy(bgra, ((y / 2) * width + x / 2) * 4, pixels, (y * width * 2 + x) * 4, 4);
        }
        var reader = new BarcodeReaderGeneric { AutoRotate = true, Options = new DecodingOptions { TryHarder = true, PossibleFormats = [BarcodeFormat.QR_CODE] } };
        return reader.Decode(new RGBLuminanceSource(pixels, width * scale, height * scale, RGBLuminanceSource.BitmapFormat.BGRA32))?.Text;
    }
    public static bool IsWebLink(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
    public static void OpenWebLink(string text)
    {
        if (!IsWebLink(text)) throw new ArgumentException("Chỉ mở liên kết http/https.");
        Process.Start(new ProcessStartInfo(text) { UseShellExecute = true });
    }
}
