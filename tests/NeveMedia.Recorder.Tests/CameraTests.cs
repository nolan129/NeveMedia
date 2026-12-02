using System.Text.Json;
using System.Text.Json.Nodes;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Recorder.Protocol;
using NeveMedia.Recorder.Worker;

namespace NeveMedia.Recorder.Tests;

public sealed class CameraTests
{
    private sealed class Startup
    {
        public CaptureCamera? Configured;
        public string[] Devices = ["camera-2"];
        public readonly List<bool> Starts = [];
        public readonly List<RecorderNotice> Warnings = [];
        public int Enumerations, Resets;
        public bool FailConfigure, FailInventory, FailCamera, FailScreen;
        public Func<CancellationToken, Task>? StartOverride;
        public Task Run(CaptureCamera? camera, CancellationToken ct = default, TimeSpan? timeout = null) => CameraStartup.StartAsync(camera,
            () => { Enumerations++; if (FailInventory) throw new IOException("enumeration failed"); return Devices; },
            value => { if (value is not null && FailConfigure) throw new IOException("overlay construction failed"); Configured = value; },
            async token =>
            {
                Starts.Add(Configured is not null);
                if (StartOverride is not null) { await StartOverride(token); return; }
                if (Configured is not null ? FailCamera : FailScreen) throw new IOException("native start failed");
            }, () => Resets++, Warnings.Add, ct, timeout);
    }

    [Fact] public async Task Camera_off_is_legacy_screen_capture_without_enumerating_devices()
    {
        var fake = new Startup { FailInventory = true };
        await fake.Run(new());
        Assert.Equal([false], fake.Starts); Assert.Equal(0, fake.Enumerations); Assert.Empty(fake.Warnings);
    }
    [Fact] public async Task Selected_device_and_layout_are_passed_to_overlay()
    {
        var fake = new Startup(); var camera = new CaptureCamera(true, "camera-2", CameraCorner.TopLeft, CameraSize.Large);
        await fake.Run(camera);
        Assert.Equal(camera, fake.Configured); Assert.Equal([true], fake.Starts); Assert.Empty(fake.Warnings);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Missing_camera_or_inventory_error_warns_and_starts_screen(bool failInventory)
    {
        var fake = new Startup { Devices = [], FailInventory = failInventory };
        await fake.Run(new(true, "camera-2"));
        Assert.Equal([false], fake.Starts); Assert.Equal(0, fake.Resets);
        Assert.Equal("CameraUnavailable", Assert.Single(fake.Warnings).Code);
    }
    [Fact] public async Task Overlay_construction_error_warns_without_retrying_native_start()
    {
        var fake = new Startup { FailConfigure = true };
        await fake.Run(new(true, "camera-2"));
        Assert.Equal([false], fake.Starts); Assert.Equal(0, fake.Resets); Assert.Single(fake.Warnings);
    }
    [Fact] public async Task Native_camera_start_error_resets_then_retries_once_without_overlay()
    {
        var fake = new Startup { FailCamera = true };
        await fake.Run(new(true, "camera-2"));
        Assert.Equal([true, false], fake.Starts); Assert.Equal(1, fake.Resets); Assert.Single(fake.Warnings);
    }
    [Fact] public async Task Failed_screen_retry_propagates_and_does_not_loop()
    {
        var fake = new Startup { FailCamera = true, FailScreen = true };
        await Assert.ThrowsAsync<IOException>(() => fake.Run(new(true, "camera-2")));
        Assert.Equal([true, false], fake.Starts); Assert.Equal(1, fake.Resets); Assert.Single(fake.Warnings);
    }
    [Fact] public async Task Caller_cancellation_does_not_turn_into_a_screen_recording()
    {
        using var cancel = new CancellationTokenSource();
        var fake = new Startup { StartOverride = token => { cancel.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fake.Run(new(true, "camera-2"), cancel.Token));
        Assert.Equal([true], fake.Starts); Assert.Equal(0, fake.Resets); Assert.Empty(fake.Warnings);
    }
    [Fact] public async Task Camera_start_deadline_retries_screen_using_original_token()
    {
        var fake = new Startup();
        fake.StartOverride = token => fake.Configured is not null ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;
        await fake.Run(new(true, "camera-2"), timeout: TimeSpan.Zero);
        Assert.Equal([true, false], fake.Starts); Assert.Single(fake.Warnings); Assert.Equal(1, fake.Resets);
    }
    [Theory]
    [InlineData(1280, 720)] [InlineData(240, 1080)] [InlineData(3840, 100)] [InlineData(2, 2)]
    public void Every_size_stays_inside_the_fitted_output(int width, int height)
    {
        foreach (var size in Enum.GetValues<CameraSize>())
        {
            var box = CameraLayout.Fit(width, height, size);
            Assert.InRange(box.Width, 2, width); Assert.InRange(box.Height, 2, height);
            Assert.True(box.Width + 2 * box.Margin <= width); Assert.True(box.Height + 2 * box.Margin <= height);
        }
    }
    [Fact] public void Sizes_are_distinct_for_normal_output()
    {
        Assert.Equal([256, 358, 460], Enum.GetValues<CameraSize>().Select(s => CameraLayout.Fit(1280, 720, s).Width));
    }
    [Theory] [InlineData(CameraCorner.TopLeft)] [InlineData(CameraCorner.TopRight)]
    [InlineData(CameraCorner.BottomLeft)] [InlineData(CameraCorner.BottomRight)]
    public void Camera_contract_roundtrips_schema_and_desktop_mapping(CameraCorner corner)
    {
        var camera = new CaptureCamera(true, "camera-2", corner, CameraSize.Large);
        var desktop = new RecordingRequest(ProtocolTests.Id(), new(ProtocolTests.Id(), "monitor", CaptureKind.Screen,
            new(-1920, 0, 1920, 1080), NativeTarget: "display"), null, 1280, 720, 30, 1000, 64, false, false, true, "default", "default", Camera: camera);
        var paths = ProtocolTests.Request();
        var mapped = RecorderBackend.Map(desktop, new(paths.SessionDirectory, paths.PartialPath, paths.OutputPath, paths.ArtifactId));
        Assert.Equal(camera, mapped.Camera);
        var message = ControlMessage.Create("StartCapture", mapped, ProtocolTests.Id(), 1);
        RecorderSchema.Validate(JsonSerializer.SerializeToElement(message, RecorderProtocol.Json));
        Assert.Equal(camera, message.ReadPayload<StartCaptureRequest>().Camera);
    }
    [Fact] public void Legacy_camera_omission_defaults_to_off()
    {
        var node = JsonSerializer.SerializeToNode(ProtocolTests.Request(), RecorderProtocol.Json)!.AsObject(); node.Remove("camera");
        Assert.Null(node.Deserialize<StartCaptureRequest>(RecorderProtocol.Json)!.Camera);
    }
    [Theory] [InlineData("corner", "sideways")] [InlineData("size", "huge")] [InlineData("unknown", "value")]
    public void Schema_rejects_invalid_camera_fields(string property, string value)
    {
        var node = JsonSerializer.SerializeToNode(ControlMessage.Create("StartCapture", ProtocolTests.Request() with { Camera = new(true, "camera-2") }, ProtocolTests.Id(), 1), RecorderProtocol.Json)!;
        node["payload"]!["camera"]![property] = value;
        Assert.Throws<ProtocolException>(() => RecorderSchema.Validate(JsonSerializer.SerializeToElement(node)));
    }
    [Fact] public void Validation_rejects_enabled_camera_without_device_and_invalid_enums()
    {
        Assert.Throws<ProtocolException>(() => (ProtocolTests.Request() with { Camera = new(true) }).Validate());
        Assert.Throws<ProtocolException>(() => (ProtocolTests.Request() with { Camera = new(Corner: (CameraCorner)99) }).Validate());
        Assert.Throws<ProtocolException>(() => (ProtocolTests.Request() with { Camera = new(Size: (CameraSize)99) }).Validate());
    }
}
