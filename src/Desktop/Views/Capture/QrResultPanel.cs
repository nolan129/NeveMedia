using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Views.Capture;

internal sealed class QrResultPanel : Border, IDisposable
{
    private readonly CancellationTokenSource life = new();
    private bool disposed;
    internal QrResultPanel(BitmapSource image, Action close)
    {
        var body = new StackPanel { Width = 380, Margin = new(16) };
        var header = new DockPanel();
        var dismiss = new Button { Content = "✕", ToolTip = "Đóng", Width = 28, Height = 28 };
        dismiss.Click += (_, _) => { Dispose(); close(); };
        DockPanel.SetDock(dismiss, Dock.Right); header.Children.Add(dismiss);
        header.Children.Add(new TextBlock { Text = "Đọc mã QR", Foreground = Brushes.White, FontSize = 15 }); body.Children.Add(header);
        var status = new TextBlock { Text = "Đang đọc mã QR…", Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 10) }; body.Children.Add(status);
        var text = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 200, MinHeight = 60,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(text, "Nội dung mã QR"); body.Children.Add(text);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 0, 0) };
        var copy = new Button { Content = "Sao chép", Padding = new(12, 6, 12, 6), IsEnabled = false };
        var open = new Button { Content = "Mở liên kết", Padding = new(12, 6, 12, 6), Margin = new(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        copy.Click += (_, _) => Act(() => CaptureTextOutput.Copy(text.Text));
        open.Click += (_, _) => Act(() => QrCodeLogic.OpenWebLink(text.Text));
        row.Children.Add(copy); row.Children.Add(open); body.Children.Add(row);
        Child = CaptureChrome.Frame(body); Unloaded += (_, _) => Dispose();
        _ = Decode();
        void Act(Action action) { try { action(); } catch (Exception e) { status.Text = e.Message; status.Visibility = Visibility.Visible; } }
        async Task Decode()
        {
            try
            {
                var result = await Task.Run(() => QrCodeLogic.Decode(image), life.Token).WaitAsync(life.Token);
                if (disposed) return;
                status.Text = result is null ? "Không tìm thấy mã QR" : "";
                status.Visibility = result is null ? Visibility.Visible : Visibility.Collapsed;
                text.Text = result ?? ""; text.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
                copy.IsEnabled = result is not null; open.Visibility = QrCodeLogic.IsWebLink(result) ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (OperationCanceledException) when (disposed) { }
            catch (Exception e) { if (!disposed) status.Text = "Không đọc được mã QR: " + e.Message; }
        }
    }
    public void Dispose() { if (disposed) return; disposed = true; life.Cancel(); }
}
