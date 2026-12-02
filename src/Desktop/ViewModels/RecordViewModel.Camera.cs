using NeveMedia.Desktop.Services;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class RecordViewModel
{
    private CaptureCamera camera = new();
    private IReadOnlyList<CaptureCameraDevice> cameraDevices = [];
    public IReadOnlyList<CaptureCameraDevice> CameraDevices => cameraDevices;
    public string[] CameraCorners { get; } = ["Trên trái", "Trên phải", "Dưới trái", "Dưới phải"];
    public string[] CameraSizes { get; } = ["Nhỏ", "Vừa", "Lớn"];
    public bool CanUseCamera => cameraDevices.Count > 0;
    public bool CameraEnabled
    {
        get => CanUseCamera && camera.Enabled;
        set
        {
            if (!Shell.CanConfigure || value && !CanUseCamera || camera.Enabled == value) return;
            camera = camera with { Enabled = value }; Changed();
        }
    }
    public string? CameraDeviceId
    {
        get => camera.DeviceId;
        set
        {
            // A ComboBox clears selection during inventory refresh; retain the user's device identity.
            if (!Shell.CanConfigure || value is null || !cameraDevices.Any(d => d.Id == value) || camera.DeviceId == value) return;
            camera = camera with { DeviceId = value }; Changed(); Changed(nameof(CameraHint));
        }
    }
    public int CameraCornerIndex
    {
        get => (int)camera.Corner;
        set
        {
            if (!Shell.CanConfigure || value is < 0 or > 3 || (int)camera.Corner == value) return;
            camera = camera with { Corner = (CameraCorner)value }; Changed();
        }
    }
    public int CameraSizeIndex
    {
        get => (int)camera.Size;
        set
        {
            if (!Shell.CanConfigure || value is < 0 or > 2 || (int)camera.Size == value) return;
            camera = camera with { Size = (CameraSize)value }; Changed();
        }
    }
    public string CameraHint => !CanUseCamera ? "Không tìm thấy camera. Kết nối camera rồi bấm làm mới." :
        camera.DeviceId is not null && !cameraDevices.Any(d => d.Id == camera.DeviceId)
            ? "Camera đã chọn không còn kết nối. Chọn lại thiết bị; nếu không, bản quay chỉ có màn hình."
            : "Camera được ghép vào video. Mất hình giữa lúc quay có thể không được phát hiện.";

    private void ApplyCameraDevices()
    {
        bool previous = restoringCapture; restoringCapture = true;
        try
        {
            cameraDevices = sources.GetCameras();
            if (camera.DeviceId is null && cameraDevices.Count > 0) camera = camera with { DeviceId = cameraDevices[0].Id };
            Changed(nameof(CameraDevices)); Changed(nameof(CameraDeviceId)); Changed(nameof(CanUseCamera));
            Changed(nameof(CameraEnabled)); Changed(nameof(CameraHint));
        }
        finally { restoringCapture = previous; }
    }

    private void RestoreCamera(CaptureCamera? saved)
    {
        camera = saved ?? new();
        try { camera.Validate(); }
        catch (ProtocolException error) { camera = new(); Shell.ReportError(error); }
        ApplyCameraDevices(); Changed(nameof(CameraCornerIndex)); Changed(nameof(CameraSizeIndex));
    }
}
