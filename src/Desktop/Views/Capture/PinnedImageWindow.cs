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
    private bool closed;
    internal PinnedImageWindow(BitmapSource bitmap, PixelRect region, CapturePreferences preferences, Action<string> notice)
    {
        Title = "NeveMedia · Ảnh ghim"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var image = new Image { Source = bitmap, Stretch = Stretch.Fill };
        var border = new Border { Child = image, BorderBrush = Brushes.Silver, BorderThickness = new(1), Margin = new(8),
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = 0.65 } };
        Content = border;
        CaptureDisplayWatch? displays = null;
        SourceInitialized += (_, _) => PlaceAtRegion();
        Loaded += (_, _) =>
        {
            PlaceAtRegion();
            try { displays = new(DesktopSnapshot.GetMonitors(), Refit); Refit(); }
            catch (Exception error) { notice("Ảnh ghim: " + error.Message); }
        };
        Closed += (_, _) => { closed = true; displays?.Dispose(); };
        void PlaceAtRegion()
        {
            try
            {
                CaptureWindowPlacement.Place(this, region); // Acquire the destination DPI before sizing the image/chrome.
                var dpi = VisualTreeHelper.GetDpi(this);
                var bounds = CaptureDpiLayout.PinBounds(region, zoom, dpi.DpiScaleX, dpi.DpiScaleY);
                Resize(); CaptureWindowPlacement.Place(this, bounds);
            }
            catch (Exception error) { notice("Không đặt được vị trí ảnh ghim: " + error.Message); }
        }
        // WPF applies its suggested DPI rectangle after this event. Restore physical image size afterwards.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (!closed) { Resize(); Refit(); } });
        MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Close(); else DragMove(); e.Handled = true; };
        MouseWheel += (_, e) => { zoom = PinnedImageLogic.Zoom(zoom, e.Delta); Resize(); Refit(); e.Handled = true; };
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
        void Refit()
        {
            if (closed) return;
            try
            {
                using var scope = new CaptureNative.PhysicalDpiScope();
                var hwnd = new WindowInteropHelper(this).Handle;
                if (!NativeMethods.GetWindowRect(hwnd, out var rect)) throw CaptureNative.Error("GetWindowRect");
                var dpi = VisualTreeHelper.GetDpi(this);
                var size = CaptureDpiLayout.PinBounds(new(0, 0, bitmap.PixelWidth, bitmap.PixelHeight), zoom, dpi.DpiScaleX, dpi.DpiScaleY);
                var placed = CaptureDpiLayout.Reachable(new(rect.Left, rect.Top, size.Width, size.Height), DesktopSnapshot.GetMonitors());
                CaptureWindowPlacement.Place(this, placed);
            }
            catch (Exception error) { notice("Ảnh ghim: " + error.Message); }
        }
        void Add(string label, Func<Task> action)
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => { try { await action(); } catch (Exception e) { notice("Ảnh ghim: " + e.Message); } };
            menu.Items.Add(item);
        }
    }
}
