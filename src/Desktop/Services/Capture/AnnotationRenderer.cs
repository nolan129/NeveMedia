using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Reusable physical-pixel renderer, independent of any Window, control or dispatcher input.</summary>
public sealed class AnnotationRenderer
{
    private readonly BitmapSource original;
    private byte[]? pixels;
    private readonly Dictionary<(int X, int Y, int Size), Brush> mosaicColors = [];
    public AnnotationRenderer(BitmapSource original) => this.original = original;

    public void Draw(DrawingContext dc, IEnumerable<AnnotationObject> objects)
    {
        foreach (var item in objects) Draw(dc, item);
    }
    public void Draw(DrawingContext dc, AnnotationObject item)
    {
        if (item.Points.Count == 0) return;
        var a = Point(item.Points[0]); var b = Point(item.Points[^1]);
        var brush = new SolidColorBrush(Color.FromArgb((byte)(item.Style.Argb >> 24), (byte)(item.Style.Argb >> 16), (byte)(item.Style.Argb >> 8), (byte)item.Style.Argb));
        var pen = new Pen(brush, item.Style.Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var bounds = new Rect(a, b);
        switch (item.Tool)
        {
            case AnnotationTool.Rectangle: dc.DrawRectangle(null, pen, bounds); break;
            case AnnotationTool.Oval: dc.DrawEllipse(null, pen, new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), bounds.Width / 2, bounds.Height / 2); break;
            case AnnotationTool.Line: dc.DrawLine(pen, a, b); break;
            case AnnotationTool.Arrow:
                dc.DrawLine(pen, a, b);
                var v = a - b; if (v.Length < 0.01) break; v.Normalize(); var normal = new Vector(-v.Y, v.X);
                double head = Math.Max(12, item.Style.Width * 4);
                dc.DrawLine(pen, b, b + v * head + normal * head * 0.5); dc.DrawLine(pen, b, b + v * head - normal * head * 0.5); break;
            case AnnotationTool.Highlighter:
                brush = new SolidColorBrush(Color.FromArgb(102, brush.Color.R, brush.Color.G, brush.Color.B));
                pen = new Pen(brush, item.Style.Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                goto case AnnotationTool.Freehand;
            case AnnotationTool.Freehand:
                if (item.Points.Count == 1) dc.DrawEllipse(brush, null, a, item.Style.Width / 2, item.Style.Width / 2);
                else
                {
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open()) { g.BeginFigure(a, false, false); g.PolyLineTo(item.Points.Skip(1).Select(Point).ToArray(), true, false); }
                    dc.DrawGeometry(null, pen, geometry);
                }
                break;
            case AnnotationTool.Text:
                var caption = Text(item.Text, item.Style.FontSize, brush);
                if (item.TextWrapWidth > 0) caption.MaxTextWidth = item.TextWrapWidth;
                dc.DrawText(caption, a); break;
            case AnnotationTool.NumberTag:
                double radius = Math.Max(12, item.Style.FontSize * 0.65);
                dc.DrawEllipse(brush, null, a, radius, radius);
                var c = brush.Color;
                var text = Text(item.Number.ToString(CultureInfo.InvariantCulture), item.Style.FontSize,
                    0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 180 ? Brushes.Black : Brushes.White);
                dc.DrawText(text, new(a.X - text.Width / 2, a.Y - text.Height / 2)); break;
            case AnnotationTool.Mosaic: Mosaic(dc, item); break;
        }
    }
    private static Point Point(CapturePoint p) => new(p.X, p.Y);
    private static FormattedText Text(string value, double size, Brush brush) => new(value, CultureInfo.GetCultureInfo("vi-VN"), FlowDirection.LeftToRight,
        new Typeface("Segoe UI"), size, brush, 1);

    private void Mosaic(DrawingContext dc, AnnotationObject item)
    {
        if (pixels is null)
        {
            var converted = new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
            pixels = new byte[checked(original.PixelWidth * original.PixelHeight * 4)]; converted.CopyPixels(pixels, original.PixelWidth * 4, 0);
        }
        int size = Math.Clamp(item.Style.MosaicSize, 4, 64), radius = Math.Max(size, (int)item.Style.Width);
        HashSet<(int X, int Y)> cells = [];
        var last = item.Points[0];
        foreach (var p in item.Points)
        {
            int steps = Math.Max(1, Math.Max(Math.Abs(p.X - last.X), Math.Abs(p.Y - last.Y)) / Math.Max(1, size / 2));
            for (int i = 0; i <= steps; i++)
            {
                int x = last.X + (p.X - last.X) * i / steps, y = last.Y + (p.Y - last.Y) * i / steps;
                for (int yy = Math.Max(0, y - radius) / size * size; yy < Math.Min(original.PixelHeight, y + radius); yy += size)
                    for (int xx = Math.Max(0, x - radius) / size * size; xx < Math.Min(original.PixelWidth, x + radius); xx += size) cells.Add((xx, yy));
            }
            last = p;
        }
        foreach (var (x, y) in cells)
        {
            var key = (x, y, size);
            int w = Math.Min(size, original.PixelWidth - x), h = Math.Min(size, original.PixelHeight - y);
            if (!mosaicColors.TryGetValue(key, out var color))
            {
                long red = 0, green = 0, blue = 0;
                for (int yy = y; yy < y + h; yy++) for (int xx = x; xx < x + w; xx++)
                { int offset = (yy * original.PixelWidth + xx) * 4; blue += pixels[offset]; green += pixels[offset + 1]; red += pixels[offset + 2]; }
                int count = w * h; color = new SolidColorBrush(Color.FromRgb((byte)(red / count), (byte)(green / count), (byte)(blue / count)));
                color.Freeze(); mosaicColors[key] = color;
            }
            dc.DrawRectangle(color, null, new(x, y, w, h));
        }
    }

    public BitmapSource Compose(AnnotationDocument document)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(new(0, 0, original.PixelWidth, original.PixelHeight)));
            dc.DrawImage(original, new(0, 0, original.PixelWidth, original.PixelHeight)); Draw(dc, document.Objects);
            DrawWatermark(dc, document.WatermarkText); dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(original.PixelWidth, original.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze(); return bitmap;
    }

    public void DrawWatermark(DrawingContext dc, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var text = Text(value, 24, new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)));
        var shadow = Text(value, 24, new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)));
        double diagonal = Math.Sqrt((double)original.PixelWidth * original.PixelWidth + (double)original.PixelHeight * original.PixelHeight);
        dc.PushClip(new RectangleGeometry(new(0, 0, original.PixelWidth, original.PixelHeight)));
        dc.PushTransform(new RotateTransform(-30, original.PixelWidth / 2.0, original.PixelHeight / 2.0));
        for (double y = -diagonal; y < diagonal * 2; y += 100)
            for (double x = -diagonal; x < diagonal * 2; x += Math.Max(180, text.Width + 70))
            { dc.DrawText(shadow, new(x + 1, y + 1)); dc.DrawText(text, new(x, y)); }
        dc.Pop(); dc.Pop();
    }
}
