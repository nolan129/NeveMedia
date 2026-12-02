using System.Reflection;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class CameraPreviewTests
{
    public static IEnumerable<object[]> Layouts()
    {
        foreach (var corner in Enum.GetValues<CameraCorner>())
            foreach (var size in Enum.GetValues<CameraSize>()) yield return [corner, size];
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Moving_and_resizing_area_keeps_camera_at_video_corner(CameraCorner corner, CameraSize size)
    {
        var preview = LiveUiDesktop.Type("Services.CameraPreviewWindow").GetMethod("PreviewRect", BindingFlags.Static | BindingFlags.NonPublic)!;
        object Area(int x, int y, int width, int height) => LiveUiDesktop.New("Services.PixelRect", x, y, width, height);
        var camera = new CaptureCamera(true, "cam", corner, size);
        dynamic initial = preview.Invoke(null, [Area(-1920, 100, 1920, 1080), camera])!;
        dynamic moved = preview.Invoke(null, [Area(-1500, -250, 1920, 1080), camera])!;
        Assert.Equal((int)initial.X + 420, (int)moved.X);
        Assert.Equal((int)initial.Y - 350, (int)moved.Y);
        Assert.Equal((int)initial.Width, (int)moved.Width);
        Assert.Equal((int)initial.Height, (int)moved.Height);

        dynamic resized = preview.Invoke(null, [Area(-1500, -250, 960, 540), camera])!;
        var fit = CameraLayout.Fit(960, 540, size);
        Assert.Equal(fit.Width, (int)resized.Width); Assert.Equal(fit.Height, (int)resized.Height);
        Assert.Equal(corner is CameraCorner.TopLeft or CameraCorner.BottomLeft ? -1500 + fit.Margin : -540 - fit.Margin - fit.Width, (int)resized.X);
        Assert.Equal(corner is CameraCorner.TopLeft or CameraCorner.TopRight ? -250 + fit.Margin : 290 - fit.Margin - fit.Height, (int)resized.Y);
    }

    public static IEnumerable<object?[]> VisibilityCases()
    {
        foreach (bool enabled in new[] { false, true })
            foreach (string state in new[] { "Idle", "Recording", "Paused", "Finalizing", "Ready", "Canceled" })
                foreach (bool? camera in new bool?[] { null, false, true })
                    foreach (string notice in new[] { "", "CAMERA unavailable" })
                        yield return [enabled, state, camera, notice, enabled && (state is "Recording" or "Paused") && camera == true && notice == ""];
    }

    [Theory]
    [MemberData(nameof(VisibilityCases))]
    public void Preview_requires_enabled_setting_active_recording_camera_and_no_fallback(bool enabled, string state, bool? camera, string notice, bool expected)
    {
        var policy = LiveUiDesktop.Type("Services.CameraPreviewController").GetMethod("ShouldShow", BindingFlags.Static | BindingFlags.NonPublic)!;
        object recordingState = Enum.Parse(LiveUiDesktop.Type("Services.RecordingState"), state);
        CaptureCamera? options = camera.HasValue ? new(camera.Value, "cam") : null;
        Assert.Equal(expected, (bool)policy.Invoke(null, [enabled, recordingState, options, notice])!);
    }
}
