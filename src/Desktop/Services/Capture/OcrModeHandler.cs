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
    private static readonly Brush PanelBrush = new SolidColorBrush(Color.FromRgb(31, 34, 40));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
    public CaptureMode Mode => CaptureMode.Ocr;

    public CaptureModePresentation Present(CaptureModeContext context)
    {
        var cancel = new CancellationTokenSource();
        var title = new TextBlock { Text = "Ảnh thành văn bản", FontSize = 15, Foreground = Brushes.Gainsboro, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "✕", ToolTip = "Đóng", Width = 28, Height = 28, Background = Brushes.Transparent, BorderThickness = new(0),
            Foreground = Brushes.Gainsboro, Cursor = System.Windows.Input.Cursors.Hand };
        close.Click += (_, _) => context.Close();
        var header = new DockPanel { Margin = new(0, 0, 0, 10) };
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close); header.Children.Add(title);

        var ring = new Wpf.Ui.Controls.ProgressRing { IsIndeterminate = true, Width = 18, Height = 18, Margin = new(0, 0, 10, 0) };
        var statusText = new TextBlock { Text = "Đang nhận dạng…", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var status = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 12) };
        status.Children.Add(ring); status.Children.Add(statusText);

        var text = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 60, MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent, Foreground = Brushes.White,
            BorderThickness = new(0), FontSize = 14, Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(text, "Văn bản nhận dạng được");

        var edit = new Button { Content = "Chỉnh sửa", Padding = new(14, 6, 14, 6), Margin = new(0, 0, 8, 0), IsEnabled = false };
        var copy = new Button { Content = "Sao chép", Padding = new(14, 6, 14, 6), Background = Accent, Foreground = Brushes.White, BorderThickness = new(0), IsEnabled = false };
        edit.Click += (_, _) => { text.IsReadOnly = false; text.BorderThickness = new(1); text.Focus(); text.CaretIndex = text.Text.Length; edit.IsEnabled = false; };
        copy.Click += async (_, _) =>
        {
            try
            {
                CaptureTextOutput.Copy(text.Text);
                copy.Content = "Đã sao chép"; await Task.Delay(1500); copy.Content = "Sao chép";
            }
            catch (Exception error) { statusText.Text = "Không sao chép được: " + error.Message; status.Visibility = Visibility.Visible; ring.Visibility = Visibility.Collapsed; }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        buttons.Children.Add(edit); buttons.Children.Add(copy);

        var body = new StackPanel { Margin = new(16, 12, 16, 14), Width = 380 };
        body.Children.Add(header); body.Children.Add(status); body.Children.Add(text); body.Children.Add(buttons);
        var panel = new Border { Child = body, CornerRadius = new(10), Background = PanelBrush, BorderBrush = Brushes.DimGray, BorderThickness = new(1) };
        // Re-selecting a region (right click) or closing removes the panel: stop the pending recognition.
        panel.Unloaded += (_, _) => cancel.Cancel();

        _ = RecognizeAsync();
        return new(false, panel);

        async Task RecognizeAsync()
        {
            try
            {
                var image = OcrModeLogic.Crop(context.Frame.Image, context.Frame.Monitor.Bounds, context.Region);
                var language = OcrModeLogic.Language(preferences().OcrLanguage);
                var progress = new Progress<OcrProgress>(p => statusText.Text = OcrModeLogic.ProgressText(p));
                var token = cancel.Token;
                var result = await Task.Run(() => ocr.RecognizeAsync(image, language, progress, token), token);
                if (token.IsCancellationRequested) return;
                status.Visibility = Visibility.Collapsed;
                text.Text = result.Text.Trim(); text.Visibility = Visibility.Visible;
                if (text.Text.Length == 0) { status.Visibility = Visibility.Visible; ring.Visibility = Visibility.Collapsed; statusText.Text = "Không tìm thấy chữ trong vùng chọn."; }
                edit.IsEnabled = copy.IsEnabled = text.Text.Length > 0;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception error)
            {
                ring.Visibility = Visibility.Collapsed; statusText.Text = OcrModeLogic.ErrorText(error);
            }
        }
    }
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
