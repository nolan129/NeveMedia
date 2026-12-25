using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NeveMedia.Desktop.Views.Capture;

namespace NeveMedia.Desktop.Services.Capture;

public sealed class ScrollModeHandler(Func<CapturePreferences> preferences, Action<string> notice) : ICaptureModeHandler
{
    private ScrollCaptureSession? active;
    public CaptureMode Mode => CaptureMode.Scrolling;
    public CaptureModePresentation Present(CaptureModeContext context) =>
        new(false, context.Frame.Monitor.IsSeveral ? CreateNotice() : CreatePanel(() => Start(context)));

    // Keep all launch UI inside the handler; no overlay-specific scroll state is necessary.
    private void Start(CaptureModeContext context)
    {
        if (active is not null) { notice("Đang chụp cuộn. Chọn Xong hoặc Hủy trong bảng xem trước."); return; }
        context.Close();
        active = new(context.Region, context.Frame.Monitor, preferences(), notice, () => active = null);
        _ = active.StartAsync();
    }
    internal static FrameworkElement CreateNotice() => CaptureChrome.Frame(new TextBlock { Margin = new(16), MaxWidth = 340, TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.Gainsboro, Text = "Chụp cuộn chỉ làm việc trong một màn hình. Hãy thu vùng chọn về một màn hình, hoặc đổi sang chế độ khác." });
    internal static FrameworkElement CreatePanel(Action start)
    {
        var button = new Button { Content = "Bắt đầu chụp cuộn", Padding = new(20, 9, 20, 9),
            Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), Foreground = Brushes.White };
        button.Click += (_, _) => { button.IsEnabled = false; start(); };
        var body = new StackPanel { Margin = new(16) }; body.Children.Add(button);
        body.Children.Add(new TextBlock { Text = "Cuộn chuột trong vùng chọn để chụp dài thêm", Foreground = Brushes.Gainsboro,
            Margin = new(0, 9, 0, 0), TextWrapping = TextWrapping.Wrap });
        return CaptureChrome.Frame(body);
    }
}
