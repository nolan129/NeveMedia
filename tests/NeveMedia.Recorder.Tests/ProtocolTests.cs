using System.Text;
using System.Text.Json;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Recorder.Tests;

public sealed class ProtocolTests
{
    internal static string Id() => Guid.NewGuid().ToString();
    internal static StartCaptureRequest Request(string? directory = null)
    {
        directory ??= Path.Combine(Path.GetTempPath(), "NeveMedia.Recorder.Tests", Id());
        return new(directory, Path.Combine(directory, "capture.partial"), Path.Combine(directory, "capture.mp4"), Id(),
            new(CaptureSourceKind.Monitor, "\\\\.\\DISPLAY1"), new(CaptureAudioMode.Off));
    }

    [Fact]
    public async Task Start_roundtrips_and_validates_schema()
    {
        var request = Request();
        var command = ControlMessage.Create("StartCapture", request, Id(), 1);
        using var memory = new MemoryStream();
        var writer = new NdjsonConnection(memory);
        await writer.WriteAsync(command);
        memory.Position = 0;
        var result = await new NdjsonConnection(memory).ReadAsync();
        Assert.NotNull(result);
        RecorderProtocol.ValidateCommand(result);
        Assert.Equal(request, result.ReadPayload<StartCaptureRequest>());
        Assert.Equal(command.MessageId, result.MessageId);
    }

    [Theory]
    [InlineData("WorkerReady")]
    [InlineData("CaptureStarted")]
    [InlineData("CapturePaused")]
    [InlineData("CaptureResumed")]
    [InlineData("CaptureStopped")]
    [InlineData("ArtifactFinalizing")]
    [InlineData("ArtifactReady")]
    [InlineData("Progress")]
    [InlineData("Warning")]
    [InlineData("AudioGap")]
    [InlineData("JobFailed")]
    public async Task All_events_match_schema(string type)
    {
        object payload = type switch
        {
            "WorkerReady" => new { state = "Idle", audioMeterAvailable = false },
            "ArtifactReady" => new RecorderArtifact(Id(), "C:\\session\\result.mp4", 1_234_567, 1234, true),
            "Warning" => new RecorderNotice("Test", "Warning"),
            "AudioGap" => new { sourceId = "device", startUs = 10L, durationUs = 20L, reason = "Disconnected" },
            "JobFailed" => new RecorderFailure("Test", "Failed", null, true),
            _ => new RecorderSnapshot("Recording", 1_234_567, Finalize: new("nativeFinalize", 100, 200, true))
        };
        using var memory = new MemoryStream();
        await new NdjsonConnection(memory).WriteAsync(ControlMessage.Create(type, payload, Id(), 1));
        memory.Position = 0;
        Assert.Equal(type, (await new NdjsonConnection(memory).ReadAsync())!.Type);
    }

    [Theory]
    [InlineData("protocolVersion", "2")]
    [InlineData("sequence", "-1")]
    [InlineData("sequence", "1.5")]
    [InlineData("messageId", "\"not-an-id\"")]
    [InlineData("payload", "[]")]
    public async Task Invalid_envelope_fails_schema(string property, string value)
    {
        var message = ControlMessage.Create("PauseCapture", new { }, Id(), 1);
        var json = JsonSerializer.SerializeToNode(message, RecorderProtocol.Json)!.AsObject();
        json[property] = System.Text.Json.Nodes.JsonNode.Parse(value);
        await Assert.ThrowsAsync<ProtocolException>(() => ReadRawAsync(json.ToJsonString() + "\n"));
    }

    [Fact]
    public async Task Schema_rejects_missing_start_audio_mode()
    {
        var message = JsonSerializer.SerializeToNode(ControlMessage.Create("StartCapture", Request(), Id(), 1), RecorderProtocol.Json)!;
        message["payload"]!["audio"]!.AsObject().Remove("mode");
        var error = await Assert.ThrowsAsync<ProtocolException>(() => ReadRawAsync(message.ToJsonString() + "\n"));
        Assert.Equal("SchemaViolation", error.Code);
    }

    [Fact]
    public async Task Exact_byte_limit_is_accepted_but_one_extra_byte_is_rejected()
    {
        var message = ControlMessage.Create("FutureEvent", new { text = "" }, Id(), 1);
        int overhead = JsonSerializer.SerializeToUtf8Bytes(message, RecorderProtocol.Json).Length;
        var exact = message with { Payload = JsonSerializer.SerializeToElement(new { text = new string('x', RecorderProtocol.MaxMessageBytes - overhead) }) };
        using var memory = new MemoryStream();
        await new NdjsonConnection(memory).WriteAsync(exact);
        Assert.Equal(RecorderProtocol.MaxMessageBytes + 1, memory.Length);
        memory.Position = 0;
        Assert.NotNull(await new NdjsonConnection(memory).ReadAsync());
        var oversized = exact with { Payload = JsonSerializer.SerializeToElement(new { text = new string('x', RecorderProtocol.MaxMessageBytes - overhead + 1) }) };
        var error = await Assert.ThrowsAsync<ProtocolException>(() => new NdjsonConnection(new MemoryStream()).WriteAsync(oversized).AsTask());
        Assert.Equal("MessageTooLarge", error.Code);
        await Assert.ThrowsAsync<ProtocolException>(() => ReadRawAsync(JsonSerializer.Serialize(oversized, RecorderProtocol.Json) + "\n"));
    }

    [Fact]
    public async Task Duplicate_properties_truncated_lines_and_bad_utf8_are_rejected()
    {
        string json = JsonSerializer.Serialize(ControlMessage.Create("FutureEvent", new { }, Id(), 1), RecorderProtocol.Json);
        await Assert.ThrowsAsync<ProtocolException>(() => ReadRawAsync(json.Replace("\"sequence\":1", "\"sequence\":1,\"sequence\":2") + "\n"));
        await Assert.ThrowsAsync<ProtocolException>(() => ReadRawAsync(json));
        byte[] bytes = Encoding.UTF8.GetBytes(json.Replace("FutureEvent", "X") + "\n");
        bytes[Array.IndexOf(bytes, (byte)'X')] = 0xFF;
        await Assert.ThrowsAsync<ProtocolException>(() => new NdjsonConnection(new MemoryStream(bytes)).ReadAsync().AsTask());
    }

    [Fact]
    public void Unknown_command_is_rejected_but_event_is_forward_compatible()
    {
        var message = ControlMessage.Create("FutureEvent", new { }, Id(), 1);
        RecorderProtocol.Validate(message);
        Assert.DoesNotContain(message.Type, RecorderProtocol.Events);
        Assert.Equal("UnknownCommand", Assert.Throws<ProtocolException>(() => RecorderProtocol.ValidateCommand(message)).Code);
    }

    [Theory]
    [InlineData(1920, 1200, 1152, 720)]
    [InlineData(640, 360, 640, 360)]
    [InlineData(720, 1280, 404, 720)]
    [InlineData(1001, 1001, 720, 720)]
    public void Preset_fits_without_upscale_and_uses_even_dimensions(int width, int height, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), EncodingProfile.For(CapturePreset.QuickSend).Fit(width, height));

    [Fact]
    public void Preset_estimates_use_integer_bytes_and_optional_audio()
    {
        Assert.Equal(7_980_000, EncodingProfile.For(CapturePreset.QuickSend).EstimatedBytesPerMinute(true));
        Assert.Equal(7_500_000, EncodingProfile.For(CapturePreset.QuickSend).EstimatedBytesPerMinute(false));
        Assert.Equal(4_230_000, EncodingProfile.For(CapturePreset.VerySmall).EstimatedBytesPerMinute(true));
        Assert.Equal(12_480_000, EncodingProfile.For(CapturePreset.ReadableText).EstimatedBytesPerMinute(true));
        Assert.Equal(23_220_000, EncodingProfile.For(CapturePreset.Motion).EstimatedBytesPerMinute(true));
    }

    [Fact]
    public void Paths_outside_session_and_invalid_rectangles_are_rejected()
    {
        var request = Request();
        Assert.Throws<ProtocolException>(() => (request with { OutputPath = Path.Combine(Path.GetTempPath(), "foreign.mp4") }).Validate());
        Assert.Throws<ProtocolException>(() => (request with { Source = new(CaptureSourceKind.Region, "display", Region: new(0, 0, -1, 50)) }).Validate());
    }

    private static async Task ReadRawAsync(string text) => _ = await new NdjsonConnection(new MemoryStream(Encoding.UTF8.GetBytes(text))).ReadAsync();
}
