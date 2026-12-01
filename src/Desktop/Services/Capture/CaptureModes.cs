using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NeveMedia.Desktop.Services.Capture;

public enum CaptureMode { Screenshot, Scrolling, Recording, Ocr }
public sealed record CaptureModeContext(PixelRect Region, CaptureFrame Frame, Action Close);
public sealed record CaptureModePresentation(bool Annotations, FrameworkElement? Panel = null, bool Centered = false);

/// <summary>Called only after a region is committed. A future handler can supply its own start/result panel.</summary>
public interface ICaptureModeHandler
{
    CaptureMode Mode { get; }
    CaptureModePresentation Present(CaptureModeContext context);
}

internal sealed class ScreenshotModeHandler : ICaptureModeHandler
{
    public CaptureMode Mode => CaptureMode.Screenshot;
    public CaptureModePresentation Present(CaptureModeContext context) => new(true);
}

internal sealed class UpcomingCaptureModeHandler(CaptureMode mode) : ICaptureModeHandler
{
    public CaptureMode Mode => mode;
    public CaptureModePresentation Present(CaptureModeContext context) => new(false, new Border
    {
        Background = new SolidColorBrush(Color.FromRgb(31, 34, 40)), CornerRadius = new(8), Padding = new(18, 12, 18, 12),
        Child = new TextBlock { Text = "Chế độ này sắp có", Foreground = Brushes.White, FontSize = 14 }
    });
}
