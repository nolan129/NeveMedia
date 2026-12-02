using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Pure helpers for the "Ảnh thành văn bản" mode (CAP-40/41), kept WPF-light for tests.</summary>
public static class OcrModeLogic
{
    public static OcrLanguage Language(string? setting) => setting switch
    {
        "vi" => OcrLanguage.Vietnamese, "en" => OcrLanguage.English, "zh" => OcrLanguage.Chinese, _ => OcrLanguage.Auto
    };
    /// <summary>Region (desktop physical pixels) relative to the monitor image, clipped to it.</summary>
    public static Int32Rect CropRect(PixelRect region, PixelRect monitor, int imageWidth, int imageHeight)
    {
        int x = Math.Clamp(region.X - monitor.X, 0, imageWidth), y = Math.Clamp(region.Y - monitor.Y, 0, imageHeight);
        int right = Math.Clamp(region.Right - monitor.X, x, imageWidth), bottom = Math.Clamp(region.Bottom - monitor.Y, y, imageHeight);
        if (right - x < 1 || bottom - y < 1) throw new ArgumentException("Vùng chọn nằm ngoài ảnh màn hình.");
        return new(x, y, right - x, bottom - y);
    }
    public static OcrImage Crop(BitmapSource monitorImage, PixelRect monitorBounds, PixelRect region)
    {
        var rect = CropRect(region, monitorBounds, monitorImage.PixelWidth, monitorImage.PixelHeight);
        BitmapSource source = new CroppedBitmap(monitorImage, rect);
        if (source.Format != PixelFormats.Bgra32) source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = rect.Width * 4; var bytes = new byte[checked(stride * rect.Height)];
        source.CopyPixels(bytes, stride, 0);
        return new(bytes, rect.Width, rect.Height, stride);
    }
    public static string ProgressText(OcrProgress progress) => progress.Stage switch
    {
        OcrStage.Downloading when progress.TotalBytes is > 0 =>
            $"Đang tải dữ liệu nhận dạng… {Math.Min(100, progress.BytesReceived * 100 / progress.TotalBytes.Value)}%",
        OcrStage.Downloading => "Đang tải dữ liệu nhận dạng…",
        _ => "Đang nhận dạng…"
    };
    public static string ErrorText(Exception error) =>
        "Không nhận dạng được: " + error.Message + "\nCó thể đổi ngôn ngữ nhận dạng trong Cài đặt > Chụp màn hình.";
}

public sealed class OcrModeHandler(IOcrService ocr, Func<CapturePreferences> preferences) : ICaptureModeHandler
{
    public CaptureMode Mode => CaptureMode.Ocr;
    public CaptureModePresentation Present(CaptureModeContext context) => Present(context, null);
    public CaptureModePresentation PresentTranslation(CaptureModeContext context, ICaptureTranslationService? translation) =>
        Present(context, translation, true);

    private CaptureModePresentation Present(CaptureModeContext context, ICaptureTranslationService? translation, bool translate = false)
    {
        var state = new OcrPanelState(ocr, translation, translate);
        var panel = new CaptureResultPanel(state);
        var body = new StackPanel { Margin = new(16, 12, 16, 14), Width = 380 };
        var header = new DockPanel { Margin = new(0, 0, 0, 10) };
        var close = new Button { Content = "✕", Width = 28, Height = 28, ToolTip = "Đóng" };
        close.Click += (_, _) => { panel.Dispose(); context.Close(); };
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = translate ? "Dịch" : "Ảnh thành văn bản", FontSize = 15, Foreground = Brushes.White });
        body.Children.Add(header);
        if (translate) body.Children.Add(new TextBlock { Text = translation?.Description ?? "Dịch vụ dịch chưa khả dụng.",
            Foreground = Brushes.Silver, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) });
        var ring = new Wpf.Ui.Controls.ProgressRing { IsIndeterminate = true, Width = 18, Height = 18, Margin = new(0, 0, 8, 0) };
        var statusText = new TextBlock { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
        var status = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) };
        status.Children.Add(ring); status.Children.Add(statusText); body.Children.Add(status);
        if (translate) body.Children.Add(new TextBlock { Text = "Gốc", Foreground = Brushes.Silver });
        var text = TextBox("Văn bản nhận dạng được"); body.Children.Add(text);
        TextBox? translated = null;
        if (translate)
        {
            body.Children.Add(new TextBlock { Text = "Bản dịch", Foreground = Brushes.Silver, Margin = new(0, 8, 0, 0) });
            translated = TextBox("Bản dịch"); body.Children.Add(translated);
        }
        var edit = new Button { Content = "Chỉnh sửa", Padding = new(12, 6, 12, 6), Margin = new(0, 0, 8, 0), IsEnabled = false };
        var copy = new Button { Content = translate ? "Sao chép bản dịch" : "Sao chép", Padding = new(12, 6, 12, 6), IsEnabled = false };
        edit.Click += (_, _) => { text.IsReadOnly = false; text.Focus(); text.CaretIndex = text.Text.Length; edit.IsEnabled = false; };
        copy.Click += (_, _) =>
        {
            try { CaptureTextOutput.Copy(translated?.Text ?? text.Text); copy.Content = "Đã sao chép"; }
            catch (Exception error) { statusText.Text = "Không sao chép được: " + error.Message; status.Visibility = Visibility.Visible; ring.Visibility = Visibility.Collapsed; }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        if (!translate) buttons.Children.Add(edit);
        buttons.Children.Add(copy); body.Children.Add(buttons); panel.Child = body;
        state.Changed += Refresh;
        Refresh();
        _ = state.RunAsync(OcrModeLogic.Crop(context.Frame.Image, context.Frame.Monitor.Bounds, context.Region), OcrModeLogic.Language(preferences().OcrLanguage));
        return new(false, panel);

        void Refresh()
        {
            statusText.Text = state.Status;
            status.Visibility = state.Status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ring.Visibility = state.Busy ? Visibility.Visible : Visibility.Collapsed;
            text.Text = state.SourceText;
            if (translated is not null) translated.Text = state.TranslatedText;
            edit.IsEnabled = !state.Busy && state.SourceText.Length > 0;
            copy.IsEnabled = !state.Busy && (translate ? state.TranslatedText : state.SourceText).Length > 0;
        }
        static TextBox TextBox(string name)
        {
            var box = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 60, MaxHeight = 170,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent, Foreground = Brushes.White, FontSize = 14 };
            System.Windows.Automation.AutomationProperties.SetName(box, name); return box;
        }
    }
}

/// <summary>Panel lifetime ends immediately on reselection, including when it has not been loaded yet.</summary>
internal sealed class CaptureResultPanel : Border, IDisposable
{
    private readonly IDisposable lifetime;
    internal CaptureResultPanel(IDisposable lifetime)
    {
        this.lifetime = lifetime; Background = new SolidColorBrush(Color.FromRgb(31, 34, 40)); CornerRadius = new(10);
        BorderBrush = Brushes.DimGray; BorderThickness = new(1);
        Unloaded += (_, _) => Dispose();
    }
    public void Dispose() => lifetime.Dispose();
}

/// <summary>Text clipboard for capture panels; retries briefly because another process may hold the clipboard.</summary>
internal static class CaptureTextOutput
{
    public static void Copy(string text)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { System.Windows.Clipboard.SetDataObject(text, true); return; }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 5) { Thread.Sleep(60); }
        }
    }
}
