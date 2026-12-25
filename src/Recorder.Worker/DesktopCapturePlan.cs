using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Recorder.Worker;

/// <summary>One monitor's share of the video: what to crop from that monitor, and where it goes in the picture.</summary>
internal sealed record DesktopPiece(string Device, PixelRect Crop, int X, int Y);

/// <summary>Splits a rectangle of the desktop over the monitors it touches. Places without a monitor stay black.</summary>
internal static class DesktopCapturePlan
{
    internal static (int Width, int Height, IReadOnlyList<DesktopPiece> Pieces) Create(PixelRect area, IReadOnlyList<(string Device, PixelRect Bounds)> monitors)
    {
        // The recorder rounds an odd picture up and then rescales it, which blurs text; losing one pixel does not.
        int width = area.Width & ~1, height = area.Height & ~1;
        List<DesktopPiece> pieces = [];
        foreach (var (device, bounds) in monitors)
        {
            int left = Math.Max(area.X, bounds.X), top = Math.Max(area.Y, bounds.Y);
            int right = Math.Min(area.X + width, bounds.X + bounds.Width), bottom = Math.Min(area.Y + height, bounds.Y + bounds.Height);
            if (right > left && bottom > top)
                pieces.Add(new(device, new(left - bounds.X, top - bounds.Y, right - left, bottom - top), left - area.X, top - area.Y));
        }
        if (pieces.Count == 0) throw new InvalidOperationException("The region is outside every monitor");
        return (width, height, pieces);
    }
}
