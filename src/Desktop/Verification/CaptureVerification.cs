using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.Views.Capture;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Desktop.Verification;

internal static class CaptureVerification
{
    internal static async Task Run(string output, bool render, Action<bool, string> check)
    {
        if (Environment.GetEnvironmentVariable("NM_CAPTURE_BENCHMARK") == "1")
        {
            // Explicit opt-in: captures stills only, never creates or displays an overlay.
            var measurements = new List<string>();
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    var snapshot = await Task.Run(() => DesktopSnapshot.Take(requireCursor: false));
                    measurements.Add($"sample {i + 1}: {snapshot.CaptureTime.TotalMilliseconds:F2} ms; " +
                        string.Join("; ", snapshot.Frames.Select(f => $"{f.Monitor.Device} {f.Monitor.Bounds} DPI {f.Monitor.DpiX}/{f.Monitor.DpiY}")));
                }
            }
            catch (Exception error) { measurements.Add("UNAVAILABLE: " + error); }
            await File.WriteAllLinesAsync(Path.Combine(output, "capture-benchmark.log"), measurements);
        }
        check(CaptureHotkey.TryParse("shift+ctrl+a", out var key) && key.ToString() == "Ctrl+Shift+A", "capture canonical hotkey");
        check(!CaptureHotkey.TryParse("A", out _) && CaptureHotkey.TryParse("F1", out _), "capture requires modifiers except F-keys");
        var events = new List<string>(); bool canRegister = true;
        using (var hotkey = new CaptureHotkeyService(() => { }, _ => events.Add("notice"),
            (_, id, _, _) => { events.Add("register" + id); return canRegister; }, (_, id) => events.Add("unregister" + id)))
        {
            check(hotkey.TryChange("Alt+A", out _), "capture private message HWND initializes");
            canRegister = false;
            check(!hotkey.TryChange("Ctrl+A", out var conflict) && hotkey.Current?.ToString() == "Alt+A" && conflict == CaptureHotkey.ConflictMessage("Ctrl+A"), "capture failed replacement retains old hotkey and exact notice");
            canRegister = true; hotkey.TryChange("Ctrl+A", out _);
            check(events.SequenceEqual(new[] { "register1", "register2", "notice", "register2", "unregister1" }), "capture registers replacement before releasing old hotkey");
        }

        string db = Path.Combine(output, "capture-settings-" + Guid.NewGuid().ToString("N") + ".sqlite");
        using (var store = new SqliteArtifactStore(db))
        {
            var preferences = await CapturePreferences.LoadAsync(store);
            check(preferences.Hotkey == "Ctrl+Shift+A" && preferences.OcrLanguage == "auto" && preferences.ImageFormat == "png" && preferences.Folder.EndsWith("NeveMedia", StringComparison.Ordinal), "capture settings defaults");
            preferences = preferences with { Hotkey = "Ctrl+Alt+F1", OcrLanguage = "vi", SaveFolder = output, ImageFormat = "jpg" };
            await preferences.SaveAsync(store);
            check(await CapturePreferences.LoadAsync(store) == preferences, "capture four settings persist atomically");
        }
        using (var store = new SqliteArtifactStore(db))
            check((await CapturePreferences.LoadAsync(store)).Hotkey == "Ctrl+Alt+F1", "capture settings survive reopen");
        using (var store = new SqliteArtifactStore(db))
        {
            string? notice = null;
            using var service = new CaptureService(store, message => notice = message) { IsRecordingActive = () => true };
            service.Open();
            check(!service.IsOpen && notice == "Đang quay", "capture recording guard runs before snapshot or overlay");
            check(!service.Settings.RecordHotkey("A") && service.HotkeyText == "Ctrl+Shift+A", "capture settings reject invalid key without changing current text");
            if (render)
            {
                var view = new CaptureSettingsView { DataContext = service.Settings };
                view.Measure(new(720, 600)); view.Arrange(new(0, 0, 720, 600)); view.UpdateLayout();
                Save(view, Path.Combine(output, "capture-settings.png"));
                check(view.ActualWidth == 720, "capture settings tab renders without shell integration");
                var labels = Descendants(view).OfType<TextBlock>().Select(t => t.Text).ToArray();
                check(labels.Contains("Tự động") && labels.Contains("PNG"), "capture settings render selected OCR and image format labels");
            }
        }

        var pixels = new byte[73 * 51 * 4];
        for (int y = 0; y < 51; y++) for (int x = 0; x < 73; x++)
        { int i = (y * 73 + x) * 4; pixels[i] = (byte)(x * 3); pixels[i + 1] = (byte)(y * 5); pixels[i + 2] = 70; pixels[i + 3] = 255; }
        var original = BitmapSource.Create(73, 51, 96, 96, PixelFormats.Bgra32, null, pixels, 73 * 4); original.Freeze();
        var document = new AnnotationDocument();
        document.Add(new(AnnotationTool.Rectangle, [new(2, 2), new(30, 25)], new(0xFFFF4040, 2, 16, 8)));
        document.Add(new(AnnotationTool.Mosaic, [new(50, 30), new(60, 35)], new(0xFFFF4040, 8, 16, 8)));
        var renderer = new AnnotationRenderer(original); var image = renderer.Compose(document);
        check(image.PixelWidth == 73 && image.PixelHeight == 51, "capture preserves odd physical dimensions without video even-rounding");
        var dib = CaptureImageOutput.EncodeDib(image);
        check(BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4)) == 73 && BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8)) == 51 && dib.Length == 40 + 73 * 51 * 4, "capture CF_DIB dimensions and payload");
        check(dib[41] == 250 && dib[40 + 50 * 73 * 4 + 1] == 0, "capture CF_DIB rows are bottom-up");
        var png = CaptureImageOutput.Encode(image, "png");
        using (var stream = new MemoryStream(png))
        { var decoded = BitmapFrame.Create(stream); check(decoded.PixelWidth == 73 && decoded.PixelHeight == 51, "capture PNG decode physical dimensions"); }
        using (var stream = new MemoryStream(CaptureImageOutput.Encode(image, "jpg")))
        { var decoded = BitmapFrame.Create(stream); check(decoded.PixelWidth == 73 && decoded.PixelHeight == 51, "capture JPEG decode physical dimensions"); }
        byte[] composedPixels = new byte[pixels.Length]; image.CopyPixels(composedPixels, 73 * 4, 0);
        int firstCell = (28 * 73 + 50) * 4, sameCell = (30 * 73 + 54) * 4;
        check(composedPixels[firstCell] == composedPixels[sameCell] && composedPixels[firstCell + 1] == composedPixels[sameCell + 1], "capture mosaic produces flat cells sampled from original");
        check(document.Undo() && document.Objects.Count == 1 && document.NextNumber == 1, "capture undo removes one command");
        foreach (var tool in new[] { AnnotationTool.Oval, AnnotationTool.Line, AnnotationTool.Arrow, AnnotationTool.Freehand, AnnotationTool.Text, AnnotationTool.NumberTag })
        {
            var sample = new AnnotationDocument(); sample.Add(new(tool, [new(10, 10), new(40, 30)], new(0xFFFF4040, 2, 16, 8), "Chữ\nxuống dòng", 1));
            var rendered = renderer.Compose(sample);
            check(rendered.PixelWidth == 73 && rendered.PixelHeight == 51, "capture renderer " + tool);
        }
        var wrapped = new AnnotationDocument();
        wrapped.Add(new(AnnotationTool.Text, [new(1, 1)], new(0xFFFF4040, 2, 12, 8), "AAAA AAAA") { TextWrapWidth = 28 });
        byte[] wrappedPixels = new byte[pixels.Length]; renderer.Compose(wrapped).CopyPixels(wrappedPixels, 73 * 4, 0);
        check(Enumerable.Range(20, 25).Any(y => Enumerable.Range(1, 28).Any(x => wrappedPixels[(y * 73 + x) * 4 + 2] > 150)),
            "capture exported text keeps editor wrap width");

        // CAP-30..33: synthetic pixels only. These checks never call BitBlt or install a mouse hook.
        var scrollPixels = new byte[73 * 550 * 4]; new Random(811).NextBytes(scrollPixels);
        for (int i = 3; i < scrollPixels.Length; i += 4) scrollPixels[i] = 255;
        ScrollFrame ScrollCrop(int y) => new(73, 180, scrollPixels.AsSpan(y * 73 * 4, 180 * 73 * 4).ToArray());
        var scrollStart = ScrollStitcher.Start(ScrollCrop(0));
        var scrollResult = ScrollStitcher.Append(scrollStart, ScrollCrop(71));
        check(scrollResult.Appended && scrollResult.Shift == 71 && scrollResult.State.Height == 251, "scroll positive displacement appends new rows");
        check(ScrollStitcher.Compose(scrollResult.State).Pixels.AsSpan().SequenceEqual(scrollPixels.AsSpan(0, 251 * 73 * 4)), "scroll composition is pixel-exact");
        check(!ScrollStitcher.Append(scrollResult.State, ScrollCrop(71)).Appended && !ScrollStitcher.Append(scrollResult.State, ScrollCrop(30)).Appended,
            "scroll unchanged and upward frames are rejected");
        var scrollImage = ScrollScreenCapture.Bitmap(ScrollStitcher.Compose(scrollResult.State));
        var longDocument = new AnnotationDocument();
        longDocument.Add(new(AnnotationTool.Rectangle, [new(2, 220), new(30, 245)], new(0xFFFF4040, 2, 16, 8)));
        var longAnnotated = new AnnotationRenderer(scrollImage).Compose(longDocument);
        check(longAnnotated.PixelWidth == 73 && longAnnotated.PixelHeight == 251, "scroll annotation exports original dimensions");
        byte[] longPixels = new byte[73 * 251 * 4]; longAnnotated.CopyPixels(longPixels, 73 * 4, 0);
        check(longPixels[(230 * 73 + 2) * 4 + 2] == 255, "scroll annotation retains coordinates below first viewport");
        using (var stream = new MemoryStream(CaptureImageOutput.Encode(longAnnotated, "png")))
            check(BitmapFrame.Create(stream).PixelHeight == 251, "scroll PNG export retains long-image height");
        var maximumPixels = new byte[17 * ScrollStitcher.MaximumHeight * 4];
        for (int i = 3; i < maximumPixels.Length; i += 4) maximumPixels[i] = 255;
        var maximumDocument = new AnnotationDocument();
        maximumDocument.Add(new(AnnotationTool.Line, [new(1, 29995), new(15, 29995)], new(0xFFFF4040, 2, 16, 8)));
        var maximumImage = new AnnotationRenderer(ScrollScreenCapture.Bitmap(new(17, 30000, maximumPixels))).Compose(maximumDocument);
        var lastRows = new byte[17 * 10 * 4]; maximumImage.CopyPixels(new(0, 29990, 17, 10), lastRows, 17 * 4, 0);
        check(maximumImage.PixelHeight == 30000 && lastRows[(5 * 17 + 8) * 4 + 2] == 255, "scroll renderer reaches annotated 30000px bottom");
        check(ScrollPreviewLayout.Place(new(0, 0, 1920, 1080), new(1700, 100, 200, 600), 300, 500).X == 1392,
            "scroll preview falls back to left of region");

        if (!render) return;
        var scrollPanel = ScrollModeHandler.CreatePanel(() => { });
        scrollPanel.Measure(new(720, 180)); scrollPanel.Arrange(new Rect(new Point(), scrollPanel.DesiredSize)); scrollPanel.UpdateLayout();
        Save(scrollPanel, Path.Combine(output, "scroll-start.png"));
        check(Descendants(scrollPanel).OfType<TextBlock>().Any(t => t.Text == "Cuộn chuột trong vùng chọn để chụp dài thêm") &&
            Descendants(scrollPanel).OfType<Button>().Any(b => Equals(b.Content, "Bắt đầu chụp cuộn")), "scroll start action and hint render");
        var scrollPreview = new ScrollPreviewPanel(300);
        scrollPreview.Update(ScrollScreenCapture.Bitmap(ScrollStitcher.Preview(scrollResult.State)), 251);
        scrollPreview.Measure(new(300, 450)); scrollPreview.Arrange(new(0, 0, 300, 450)); scrollPreview.UpdateLayout();
        Save(scrollPreview, Path.Combine(output, "scroll-preview.png"));
        check(Descendants(scrollPreview).OfType<TextBlock>().Any(t => t.Text == "Cao: 251 px"), "scroll preview shows physical height");
        var scrollEditor = new ScrollAnnotationWindow(scrollImage, new());
        var scrollBody = (FrameworkElement)scrollEditor.Content; scrollEditor.Content = null;
        // Render an un-margined host so the content's outer margin does not crop its output buttons.
        var scrollContent = new Border { Child = scrollBody };
        scrollContent.Measure(new(940, 700)); scrollContent.Arrange(new(0, 0, 940, 700)); scrollContent.UpdateLayout();
        Save(scrollContent, Path.Combine(output, "scroll-editor.png"));
        check(scrollEditor is Wpf.Ui.Controls.FluentWindow && scrollEditor.Title == "Ảnh chụp cuộn" &&
            Descendants(scrollContent).OfType<ScrollViewer>().Any(), "scroll editor uses themed regular window and scroll viewer");
        check(Descendants(scrollContent).OfType<Button>().Any(b => Equals(b.Content, "Lưu vào clipboard")) &&
            Descendants(scrollContent).OfType<Button>().Any(b => Equals(b.Content, "Đóng")), "scroll editor exposes output and close actions");
        scrollEditor.Close();
        // Offscreen control rendering only: never take desktop screenshots or show a capture overlay during verification.
        var tools = new CaptureAnnotationToolbar();
        check(tools.ToolButtonCount == 8 && tools.UpcomingButtonCount == 7, "capture toolbar phase-one and disabled phase-two tools");
        foreach (var tool in new[] { AnnotationTool.None, AnnotationTool.Rectangle, AnnotationTool.Text, AnnotationTool.Mosaic })
        {
            var toolbar = new CaptureAnnotationToolbar(); toolbar.Select(tool); toolbar.SetCanUndo(true);
            var size = new Size(720, 160); toolbar.Measure(size); toolbar.Arrange(new Rect(new Point(), toolbar.DesiredSize)); toolbar.UpdateLayout();
            check(toolbar.ActualWidth is > 500 and <= 720 && toolbar.ActualHeight is > 30 and < 160, "capture toolbar layout " + tool);
            Save(toolbar, Path.Combine(output, "capture-toolbar-" + tool + ".png"));
        }
        var modes = new CaptureModeToolbar(); modes.Measure(new(720, 100)); modes.Arrange(new Rect(new Point(), modes.DesiredSize)); modes.UpdateLayout();
        Save(modes, Path.Combine(output, "capture-modes.png"));
        check(modes.ActualWidth is > 400 and < 720, "capture four-mode pill layout");
        await File.WriteAllBytesAsync(Path.Combine(output, "capture-composite.png"), png);
    }
    private static void Save(FrameworkElement element, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element); using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(stream);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
