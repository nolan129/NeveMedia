using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Services.Capture;

public static class CaptureImageOutput
{
    /// <summary>
    /// Prepares the folder offered by a Save dialog. Failing to create it (for example Windows "Controlled folder access" blocking
    /// writes into Pictures) must never stop the dialog from opening: the user can still choose another folder.
    /// </summary>
    public static string? TryPrepareFolder(string folder)
    {
        try { Directory.CreateDirectory(folder); return folder; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>Explains a failed save in plain Vietnamese, including the Windows protection that commonly blocks writes into Pictures.</summary>
    public static string DescribeSaveError(Exception error)
    {
        string text = "Không lưu được ảnh: " + error.Message;
        if (error is UnauthorizedAccessException)
            text += "\n\nWindows có thể đang chặn NeveMedia ghi vào thư mục này (Bảo mật Windows > Bảo vệ khỏi ransomware > Truy cập thư mục được kiểm soát). " +
                "Hãy chọn thư mục khác, hoặc cho phép NeveMedia.Desktop.exe trong mục đó.";
        return text;
    }
    public static byte[] Encode(BitmapSource image, string format)
    {
        BitmapEncoder encoder = format switch { "png" => new PngBitmapEncoder(), "jpg" => new JpegBitmapEncoder { QualityLevel = 95 }, _ => throw new ArgumentException("Định dạng ảnh không hợp lệ.") };
        encoder.Frames.Add(BitmapFrame.Create(image)); using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    public static byte[] EncodeDib(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        int stride = checked(image.PixelWidth * 4);
        byte[] topDown = new byte[checked(stride * image.PixelHeight)], dib = new byte[checked(40 + topDown.Length)];
        converted.CopyPixels(topDown, stride, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), image.PixelWidth);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), image.PixelHeight);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20), topDown.Length);
        for (int y = 0; y < image.PixelHeight; y++) Buffer.BlockCopy(topDown, y * stride, dib, 40 + (image.PixelHeight - 1 - y) * stride, stride);
        return dib;
    }

    public static Task CopyColorAsync(nint owner, string text) => PublishAsync(owner, () => new Dictionary<uint, byte[]> { [13] = Encoding.Unicode.GetBytes(text + "\0") });
    public static Task CopyImageAsync(nint owner, BitmapSource image) => PublishAsync(owner, () =>
    {
        uint png = CaptureNative.RegisterClipboardFormat("PNG"); if (png == 0) throw CaptureNative.Error();
        return new Dictionary<uint, byte[]> { [8] = EncodeDib(image), [png] = Encode(image, "png") };
    });

    private static async Task PublishAsync(nint owner, Func<Dictionary<uint, byte[]>> payload)
    {
        // Encode frozen bitmaps off the input dispatcher. Allocate before replacing existing clipboard content.
        var formats = await Task.Run(payload);
        var handles = new Dictionary<uint, nint>();
        try
        {
            foreach (var (format, bytes) in formats)
            {
                var memory = CaptureNative.GlobalAlloc(0x42, (nuint)bytes.Length); if (memory == 0) throw CaptureNative.Error();
                handles.Add(format, memory); var p = CaptureNative.GlobalLock(memory); if (p == 0) throw CaptureNative.Error();
                try { Marshal.Copy(bytes, 0, p, bytes.Length); } finally { CaptureNative.GlobalUnlock(memory); }
            }
            bool opened = false;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (CaptureNative.OpenClipboard(owner)) { opened = true; break; }
                await Task.Delay(25);
            }
            if (!opened) throw new IOException("Clipboard đang bận. Hãy thử lại.");
            try
            {
                if (!CaptureNative.EmptyClipboard()) throw CaptureNative.Error();
                foreach (var format in handles.Keys.ToArray())
                {
                    if (CaptureNative.SetClipboardData(format, handles[format]) == 0) throw CaptureNative.Error();
                    handles[format] = 0; // Ownership transfers to Windows, surviving overlay/application shutdown.
                }
            }
            finally { CaptureNative.CloseClipboard(); }
        }
        finally { foreach (var memory in handles.Values) if (memory != 0) CaptureNative.GlobalFree(memory); }
    }
}
