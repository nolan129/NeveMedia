using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.Views.Capture;

internal sealed class PinnedImageWindow : Window
{
    private double zoom = 1;
    internal PinnedImageWindow(BitmapSource bitmap, PixelRect region, CapturePreferences preferences, Action<string> notice)
    {
        Title = "NeveMedia · Ảnh ghim"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var image = new Image { Source = bitmap, Stretch = Stretch.Fill };
        var border = new Border { Child = image, BorderBrush = Brushes.Silver, BorderThickness = new(1), Margin = new(8),
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = 0.65 } };
        Content = border;
        SourceInitialized += (_, _) => PlaceAtRegion();
        Loaded += (_, _) => PlaceAtRegion();
        void PlaceAtRegion()
        {
            var dpi = VisualTreeHelper.GetDpi(this); Resize();
            using var scope = new CaptureNative.PhysicalDpiScope();
            if (!NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, new(-1), region.X - (int)Math.Round(9 * dpi.DpiScaleX),
                region.Y - (int)Math.Round(9 * dpi.DpiScaleY), (int)Math.Round(Width * dpi.DpiScaleX), (int)Math.Round(Height * dpi.DpiScaleY), 0x0010))
                notice("Không đặt được vị trí ảnh ghim: " + CaptureNative.Error().Message);
        }
        DpiChanged += (_, _) => Resize();
        MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Close(); else DragMove(); e.Handled = true; };
        MouseWheel += (_, e) => { zoom = PinnedImageLogic.Zoom(zoom, e.Delta); Resize(); e.Handled = true; };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        var menu = new ContextMenu();
        Add("Sao chép", () => CaptureImageOutput.CopyImageAsync(new WindowInteropHelper(this).Handle, bitmap));
        Add("Lưu…", () => PinnedImageOutput.SaveAsync(this, bitmap, preferences));
        Add("Đóng", () => { Close(); return Task.CompletedTask; });
        border.ContextMenu = menu; Resize();
        void Resize()
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            image.Width = bitmap.PixelWidth * zoom / dpi.DpiScaleX; image.Height = bitmap.PixelHeight * zoom / dpi.DpiScaleY;
            Width = image.Width + 18; Height = image.Height + 18;
        }
        void Add(string label, Func<Task> action)
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => { try { await action(); } catch (Exception e) { notice("Ảnh ghim: " + e.Message); } };
            menu.Items.Add(item);
        }
    }
}
