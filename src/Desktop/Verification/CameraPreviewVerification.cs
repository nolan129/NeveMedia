using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Recorder.Protocol;
using Windows.Devices.Enumeration;
using PixelRect = NeveMedia.Desktop.Services.PixelRect;

namespace NeveMedia.Desktop.Verification;

internal static class CameraPreviewVerification
{
    public static async Task Run(Action<bool, string> check)
    {
        var area = new PixelRect(-1920, 100, 1920, 1080);
        var corners = new (CameraCorner Corner, bool Left, bool Top)[]
        { (CameraCorner.TopLeft, true, true), (CameraCorner.TopRight, false, true), (CameraCorner.BottomLeft, true, false), (CameraCorner.BottomRight, false, false) };
        foreach (var (corner, left, top) in corners)
        {
            var camera = new CaptureCamera(true, "cam", corner, CameraSize.Medium);
            var rect = CameraPreviewWindow.PreviewRect(area, camera);
            var layout = CameraLayout.Fit(area.Width, area.Height, CameraSize.Medium);
            bool x = left ? rect.X == area.X + layout.Margin : rect.X + rect.Width == area.X + area.Width - layout.Margin;
            bool y = top ? rect.Y == area.Y + layout.Margin : rect.Y + rect.Height == area.Y + area.Height - layout.Margin;
            check(x && y && rect.Width == layout.Width && rect.Height == layout.Height, $"CAM-PREVIEW {corner} sits at the PiP corner inside the recorded area");
        }
        check(CameraPreviewWindow.Normalize("\\\\?\\usb#vid_0c46&pid_6363&mi_00#7&31f908a6&2&0000#{e5323777}\\global") ==
              CameraPreviewWindow.Normalize("\\\\?\\USB#VID_0C46&PID_6363&MI_00#7&31f908a6&2&0000#{e5323777}\\GLOBAL"), "CAM-PREVIEW worker and WinRT device ids compare equal");
        var pip = new CaptureCamera(true, "cam", CameraCorner.BottomRight, CameraSize.Medium);
        var movedArea = new PixelRect(-1400, -300, 960, 540);
        var moved = CameraPreviewWindow.PreviewRect(movedArea, pip);
        var fit = CameraLayout.Fit(movedArea.Width, movedArea.Height, pip.Size);
        check(moved.Right == movedArea.Right - fit.Margin && moved.Bottom == movedArea.Bottom - fit.Margin &&
              moved.Width == fit.Width && moved.Height == fit.Height, "CAM-PREVIEW moving and resizing the capture area recomputes the PiP");
        check(CameraPreviewController.ShouldShow(true, RecordingState.Recording, pip, "") &&
              CameraPreviewController.ShouldShow(true, RecordingState.Paused, pip, ""), "CAM-PREVIEW enabled during recording and pause");
        check(!CameraPreviewController.ShouldShow(false, RecordingState.Recording, pip, "") &&
              !CameraPreviewController.ShouldShow(true, RecordingState.Finalizing, pip, "") &&
              !CameraPreviewController.ShouldShow(true, RecordingState.Recording, pip, "CAMERA fallback"), "CAM-PREVIEW setting, stop and fallback hide the preview");
        // Opt-in: needs a real webcam (NM_CAMERA_TESTS=1). Opens it shared/read-only like the live recording does.
        if (Environment.GetEnvironmentVariable("NM_CAMERA_TESTS") != "1") return;
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        if (devices.Count == 0) return;
        var real = new CaptureCamera(true, devices[0].Id, CameraCorner.BottomRight, CameraSize.Medium);
        var window = await CameraPreviewWindow.TryStartAsync(real, new PixelRect(100, 100, 1280, 720));
        check(window is not null, "CAM-PREVIEW real camera opens shared");
        if (window is null) return;
        try
        {
            for (int i = 0; i < 40 && window.FramesShown < 5; i++) await Task.Delay(100);
            check(window.FramesShown >= 5, $"CAM-PREVIEW real camera frames reach the window ({window.FramesShown})");
            check(window.ExcludedFromCapture, "CAM-PREVIEW window is excluded from capture");
        }
        finally { window.Dispose(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }
    }
}
