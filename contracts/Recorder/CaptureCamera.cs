namespace NeveMedia.Recorder.Protocol;

public enum CameraCorner { TopLeft, TopRight, BottomLeft, BottomRight }
public enum CameraSize { Small, Medium, Large }

public sealed record CaptureCamera(bool Enabled = false, string? DeviceId = null,
    CameraCorner Corner = CameraCorner.BottomRight, CameraSize Size = CameraSize.Medium)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Corner) || !Enum.IsDefined(Size) ||
            DeviceId is { Length: > 4096 } || Enabled && string.IsNullOrWhiteSpace(DeviceId))
            throw new ProtocolException("InvalidPayload", "Tùy chọn camera không hợp lệ.");
    }
}

/// <summary>Physical output pixels. SRL composes overlays on the fitted output canvas.</summary>
public sealed record CameraLayout(int Width, int Height, int Margin)
{
    public static CameraLayout Fit(int width, int height, CameraSize size)
    {
        if (width < 2 || height < 2 || !Enum.IsDefined(size)) throw new ArgumentOutOfRangeException(nameof(width));
        int margin = Math.Min(16, Math.Min(width, height) / 50);
        int percent = size switch { CameraSize.Small => 20, CameraSize.Large => 36, _ => 28 };
        int w = Math.Max(2, width * percent / 100);
        int h = Math.Max(2, w * 3 / 4);
        if (h > height - 2 * margin) { h = height - 2 * margin; w = Math.Max(2, h * 4 / 3); }
        return new(Math.Min(w, width - 2 * margin), h, margin);
    }
}
