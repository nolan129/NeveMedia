using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace NeveMedia.Infrastructure.Ocr;

internal static class OcrPreprocessor
{
    internal static void Validate(OcrImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(image.Bytes);
        if (image.Width <= 0 || image.Height <= 0 || image.Stride < (long)image.Width * 4 ||
            (long)image.Stride * image.Height > image.Bytes.Length)
            throw new ArgumentException("Ảnh OCR phải là BGRA32 hợp lệ với width, height và stride dương.", nameof(image));
    }

    internal static async Task<OcrImage> PrepareAsync(OcrImage image, CancellationToken ct)
    {
        Validate(image);
        int stride = checked(image.Width * 4);
        var pixels = new byte[checked(stride * image.Height)];
        // Pack padded rows and composite straight alpha over white; transparent RGB is undefined.
        for (int y = 0; y < image.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < image.Width; x++)
            {
                int source = y * image.Stride + x * 4, target = y * stride + x * 4;
                int alpha = image.Bytes[source + 3];
                for (int c = 0; c < 3; c++)
                    pixels[target + c] = (byte)((image.Bytes[source + c] * alpha + 255 * (255 - alpha) + 127) / 255);
                pixels[target + 3] = 255;
            }
        }
        var packed = new OcrImage(pixels, image.Width, image.Height, stride);
        if (image.Height >= 600 && !HasSmallText(packed, ct)) return packed;

        using var bitmap = ToSoftwareBitmap(packed);
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, stream).AsTask(ct).ConfigureAwait(false);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
        var transform = new BitmapTransform
        {
            ScaledWidth = checked((uint)image.Width * 2),
            ScaledHeight = checked((uint)image.Height * 2),
            InterpolationMode = BitmapInterpolationMode.Cubic
        };
        var output = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask(ct).ConfigureAwait(false);
        return new(output.DetachPixelData(), checked(image.Width * 2), checked(image.Height * 2), checked(stride * 2));
    }

    // A conservative horizontal edge projection: median text-band height < 20px suggests small UI text.
    // Wide flat-color UI blocks produce few edges and do not trigger enlargement.
    private static bool HasSmallText(OcrImage image, CancellationToken ct)
    {
        var bands = new List<int>();
        int run = 0;
        for (int y = 0; y < image.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int edges = 0;
            for (int x = 1; x < image.Width; x++)
            {
                int offset = y * image.Stride + x * 4;
                if (Math.Abs(Gray(image.Bytes, offset) - Gray(image.Bytes, offset - 4)) > 60) edges++;
            }
            if (edges >= 8) run++;
            else if (run > 0) { if (run >= 3) bands.Add(run); run = 0; }
        }
        if (run >= 3) bands.Add(run);
        if (bands.Count == 0) return false;
        bands.Sort();
        return bands[bands.Count / 2] < 20;
    }

    internal static SoftwareBitmap ToSoftwareBitmap(OcrImage image)
    {
        var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Ignore);
        try { bitmap.CopyFromBuffer(image.Bytes.AsBuffer()); return bitmap; }
        catch { bitmap.Dispose(); throw; }
    }

    private static byte Gray(byte[] data, int i) => (byte)((29 * data[i] + 150 * data[i + 1] + 77 * data[i + 2] + 128) >> 8);

    // Uncompressed 8-bit grayscale BMP for Leptonica, independent of System.Drawing/WPF.
    internal static byte[] GrayscaleBmp(OcrImage image, CancellationToken ct)
    {
        int row = checked((image.Width + 3) / 4 * 4), length = checked(row * image.Height);
        const int header = 14 + 40 + 256 * 4;
        using var stream = new MemoryStream(checked(header + length));
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0x4D42); writer.Write(header + length); writer.Write(0); writer.Write(header);
        writer.Write(40); writer.Write(image.Width); writer.Write(image.Height);
        writer.Write((ushort)1); writer.Write((ushort)8); writer.Write(0); writer.Write(length);
        writer.Write(11811); writer.Write(11811); writer.Write(256); writer.Write(256);
        for (int i = 0; i < 256; i++) { writer.Write((byte)i); writer.Write((byte)i); writer.Write((byte)i); writer.Write((byte)0); }
        for (int y = image.Height - 1; y >= 0; y--)
        {
            ct.ThrowIfCancellationRequested();
            for (int x = 0; x < image.Width; x++) writer.Write(Gray(image.Bytes, y * image.Stride + x * 4));
            for (int x = image.Width; x < row; x++) writer.Write((byte)0);
        }
        return stream.ToArray();
    }
}
