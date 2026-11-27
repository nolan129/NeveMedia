using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeveMedia.Application.Recording;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Recorder.Protocol;
using NeveMedia.Recorder.Worker;
using CaptureSource = NeveMedia.Desktop.Services.CaptureSource;

namespace NeveMedia.Recorder.Tests;

public sealed class RecordingFeatureTests
{
    private static RecordingRequest DesktopRequest() => new(ProtocolTests.Id(),
        new CaptureSource(ProtocolTests.Id(), "Screen", CaptureKind.Screen, new(0, 0, 1920, 1080), NativeTarget: "display"), null,
        1280, 720, 30, 1000, 64, true, false, true, "default", "default");
    private static StartCaptureRequest Map(RecordingRequest request)
    {
        var paths = ProtocolTests.Request();
        return RecorderBackend.Map(request, new RecordingPaths(paths.SessionDirectory, paths.PartialPath, paths.OutputPath, paths.ArtifactId));
    }
    private static JsonObject Command(StartCaptureRequest request) => JsonSerializer.SerializeToNode(
        ControlMessage.Create("StartCapture", request, ProtocolTests.Id(), 1), RecorderProtocol.Json)!.AsObject();
    private static async Task<ControlMessage> Read(JsonObject command) => (await new NdjsonConnection(
        new MemoryStream(Encoding.UTF8.GetBytes(command.ToJsonString() + "\n"))).ReadAsync())!;

    [Fact]
    public async Task Legacy_command_without_new_fields_keeps_old_audio_and_click_defaults()
    {
        var command = Command(ProtocolTests.Request() with { Audio = new(CaptureAudioMode.System) });
        command["payload"]!.AsObject().Remove("includeClickEffect");
        command["payload"]!["audio"]!.AsObject().Remove("processId");
        var message = await Read(command);
        RecorderProtocol.ValidateCommand(message);
        var request = message.ReadPayload<StartCaptureRequest>();
        Assert.False(request.IncludeClickEffect);
        Assert.True(request.IncludeCursor);
        Assert.Equal(CaptureAudioMode.System, request.Audio.Mode);
        Assert.Null(request.Audio.ProcessId);
    }

    [Theory]
    [InlineData(CaptureAudioMode.Application)]
    [InlineData(CaptureAudioMode.ApplicationAndMicrophone)]
    public async Task New_modes_and_click_flag_roundtrip_through_schema(CaptureAudioMode mode)
    {
        var request = ProtocolTests.Request() with { IncludeClickEffect = true, Audio = new(mode, ProcessId: 123) };
        var message = await Read(Command(request));
        RecorderProtocol.ValidateCommand(message);
        Assert.Equal(request, message.ReadPayload<StartCaptureRequest>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Application_payload_requires_positive_process_id(int? pid)
    {
        var request = ProtocolTests.Request() with { Audio = new(CaptureAudioMode.Application, ProcessId: pid) };
        Assert.Equal("InvalidPayload", Assert.Throws<ProtocolException>(request.Validate).Code);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    [InlineData("\"123\"")]
    public async Task Schema_rejects_invalid_application_process_id(string value)
    {
        var command = Command(ProtocolTests.Request() with { Audio = new(CaptureAudioMode.Application) });
        command["payload"]!["audio"]!["processId"] = JsonNode.Parse(value);
        Assert.Equal("SchemaViolation", (await Assert.ThrowsAsync<ProtocolException>(() => Read(command))).Code);
    }

    [Fact]
    public async Task Schema_rejects_missing_application_process_id()
    {
        var command = Command(ProtocolTests.Request() with { Audio = new(CaptureAudioMode.ApplicationAndMicrophone, ProcessId: 123) });
        command["payload"]!["audio"]!.AsObject().Remove("processId");
        await Assert.ThrowsAsync<ProtocolException>(() => Read(command));
    }

    [Fact]
    public async Task Schema_rejects_non_boolean_click_flag()
    {
        var command = Command(ProtocolTests.Request());
        command["payload"]!["includeClickEffect"] = "true";
        await Assert.ThrowsAsync<ProtocolException>(() => Read(command));
    }

    [Fact]
    public void Desktop_optional_defaults_enable_clicks_and_keep_system_audio()
    {
        var request = DesktopRequest();
        Assert.True(request.ClickEffect);
        Assert.False(request.ApplicationAudio);
        Assert.Null(request.ProcessId);
        var mapped = Map(request);
        Assert.True(mapped.IncludeClickEffect);
        Assert.Equal(CaptureAudioMode.System, mapped.Audio.Mode);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Desktop_click_mapping_requires_cursor(bool cursor, bool click, bool expected) =>
        Assert.Equal(expected, Map(DesktopRequest() with { Cursor = cursor, ClickEffect = click }).IncludeClickEffect);

    [Theory]
    [InlineData(false, CaptureAudioMode.Application)]
    [InlineData(true, CaptureAudioMode.ApplicationAndMicrophone)]
    public void Desktop_maps_process_audio_without_system_device(bool mic, CaptureAudioMode expected)
    {
        var mapped = Map(DesktopRequest() with { ApplicationAudio = true, ProcessId = 123, Microphone = mic,
            OutputDeviceKey = "must-not-be-loopback", MicrophoneDeviceKey = "mic-1" });
        Assert.Equal(expected, mapped.Audio.Mode);
        Assert.Equal(123, mapped.Audio.ProcessId);
        Assert.Null(mapped.Audio.SystemDeviceId);
        Assert.Equal("mic-1", mapped.Audio.MicrophoneDeviceId);
    }

    [Fact]
    public void Desktop_rejects_process_audio_without_pid_instead_of_mapping_system() =>
        Assert.Equal("InvalidPayload", Assert.Throws<ProtocolException>(() => Map(DesktopRequest() with { ApplicationAudio = true })).Code);

    [Theory]
    [InlineData(false, false, CaptureAudioMode.Off)]
    [InlineData(true, false, CaptureAudioMode.System)]
    [InlineData(false, true, CaptureAudioMode.Microphone)]
    [InlineData(true, true, CaptureAudioMode.SystemAndMicrophone)]
    public void Legacy_desktop_audio_mapping_is_unchanged(bool system, bool mic, CaptureAudioMode expected)
    {
        var mapped = Map(DesktopRequest() with { SystemAudio = system, Microphone = mic, ProcessId = 123 });
        Assert.Equal(expected, mapped.Audio.Mode);
        Assert.Null(mapped.Audio.ProcessId);
    }

    [Theory]
    [InlineData(19045, false)]
    [InlineData(20347, false)]
    [InlineData(20348, true)]
    [InlineData(26100, true)]
    public void Application_audio_requires_build_20348(int build, bool supported) =>
        Assert.Equal(supported, ProcessAudioCapability.IsSupported(build));

    [Fact]
    public void Low_build_has_explanatory_ui_reason_and_rejects_before_process_probe()
    {
        Assert.Contains("20348", ProcessAudioCapability.UnavailableReason(19045, true));
        var error = Assert.Throws<ProtocolException>(() => CapturePreflight.ValidateAudio(
            new(CaptureAudioMode.Application, ProcessId: 123), 19045, _ => throw new InvalidOperationException("must not probe")));
        Assert.Equal("ApplicationAudioUnsupported", error.Code);
    }

    [Fact]
    public void Empty_application_inventory_disables_application_audio() =>
        Assert.Contains("Chưa có ứng dụng", ProcessAudioCapability.UnavailableReason(26100, false));

    [Theory]
    [InlineData(CaptureAudioMode.Application)]
    [InlineData(CaptureAudioMode.ApplicationAndMicrophone)]
    public void Missing_process_is_explicit_error_for_both_modes(CaptureAudioMode mode)
    {
        var error = Assert.Throws<ProtocolException>(() => CapturePreflight.ValidateAudio(new(mode, ProcessId: 123), 26100, _ => false));
        Assert.Equal("ApplicationProcessUnavailable", error.Code);
        Assert.Contains("123", error.Message);
        Assert.Contains("không chuyển", error.Message);
    }

    [Fact]
    public void Nonexistent_process_uses_real_liveness_check_without_native_capture() =>
        Assert.Equal("ApplicationProcessUnavailable", Assert.Throws<ProtocolException>(() =>
            CapturePreflight.ValidateAudio(new(CaptureAudioMode.Application, ProcessId: int.MaxValue), 26100)).Code);

    [Fact]
    public void Live_process_is_accepted_and_receives_exact_selected_pid()
    {
        int? observed = null;
        CapturePreflight.ValidateAudio(new(CaptureAudioMode.Application, ProcessId: 123), 20348, pid => { observed = pid; return true; });
        Assert.Equal(123, observed);
    }

    [Fact]
    public void System_audio_on_old_build_does_not_probe_process() => CapturePreflight.ValidateAudio(
        new(CaptureAudioMode.System), 19045, _ => throw new InvalidOperationException("must not probe"));

    [Fact]
    public void Probe_inventory_groups_windows_by_pid_and_excludes_own_process()
    {
        var windows = JsonSerializer.SerializeToElement(new[] {
            new { pid = 100, title = "Browser B" }, new { pid = 100, title = "Browser A" },
            new { pid = 200, title = "NeveMedia" }, new { pid = 0, title = "Invalid" }, new { pid = 300, title = "Music" } });
        var apps = ApplicationSourceInventory.FromProbe(windows, 200);
        Assert.Equal(2, apps.Count);
        Assert.Equal(new CaptureAudioApplication(100, "Browser A (PID 100)"), apps[0]);
        Assert.Equal(300, apps[1].ProcessId);
    }
}
