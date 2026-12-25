using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NeveMedia.Recorder.Protocol;

public sealed record ControlMessage(int ProtocolVersion, string MessageId, string CorrelationId,
    string SessionId, long Sequence, string Type, JsonElement Payload)
{
    public static ControlMessage Create(string type, object payload, string sessionId, long sequence,
        string? correlationId = null) => new(1, Guid.NewGuid().ToString(), correlationId ?? Guid.NewGuid().ToString(),
            sessionId, sequence, type, JsonSerializer.SerializeToElement(payload, RecorderProtocol.Json));
    public T ReadPayload<T>() => Payload.Deserialize<T>(RecorderProtocol.Json)
        ?? throw new ProtocolException("InvalidPayload", "Missing payload");
}

public sealed class ProtocolException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

public static partial class RecorderProtocol
{
    public const int MaxMessageBytes = 256 * 1024;
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };
    public static readonly HashSet<string> Commands = ["StartCapture", "PauseCapture", "ResumeCapture", "StopCapture", "CancelJob", "ProbeSources"];
    public static readonly HashSet<string> Events = ["WorkerReady", "CaptureStarted", "CapturePaused", "CaptureResumed", "CaptureStopped",
        "ArtifactFinalizing", "ArtifactReady", "Progress", "Warning", "AudioMeter", "AudioGap", "JobFailed"];
    [GeneratedRegex("^[0-7][0-9A-HJKMNP-TV-Z]{25}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UlidPattern();
    public static bool IsId(string? value) => value is not null && (Guid.TryParseExact(value, "D", out _) || UlidPattern().IsMatch(value));

    public static void Validate(ControlMessage message)
    {
        if (message.ProtocolVersion != 1) throw new ProtocolException("UnsupportedVersion", "Expected protocolVersion 1");
        if (!IsId(message.MessageId) || !IsId(message.CorrelationId) || !IsId(message.SessionId) || message.Sequence < 0 ||
            string.IsNullOrWhiteSpace(message.Type) || message.Payload.ValueKind != JsonValueKind.Object)
            throw new ProtocolException("InvalidEnvelope", "Invalid message envelope");
    }

    public static void ValidateCommand(ControlMessage message)
    {
        Validate(message);
        if (!Commands.Contains(message.Type)) throw new ProtocolException("UnknownCommand", "Unsupported command: " + message.Type);
        if (message.Type == "StartCapture")
        {
            foreach (string name in new[] { "sessionDirectory", "partialPath", "outputPath", "artifactId", "source", "audio" })
                if (!message.Payload.TryGetProperty(name, out _)) throw new ProtocolException("InvalidPayload", "Missing " + name);
            if (!message.Payload.GetProperty("source").TryGetProperty("kind", out _) ||
                !message.Payload.GetProperty("audio").TryGetProperty("mode", out _))
                throw new ProtocolException("InvalidPayload", "Missing source kind or audio mode");
            message.ReadPayload<StartCaptureRequest>().Validate();
        }
        else if (message.Payload.EnumerateObject().Any()) throw new ProtocolException("InvalidPayload", "Command payload must be empty");
    }

    public static bool TokenMatches(string expected, string supplied) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(supplied)));
}

/// <summary>Desktop: Region is a rectangle of the whole desktop and may lie on several monitors.</summary>
public enum CaptureSourceKind { Monitor, Window, Region, Desktop }
public enum CaptureAudioMode { Off, System, Microphone, SystemAndMicrophone, Application, ApplicationAndMicrophone }
public enum CapturePreset { VerySmall, QuickSend, ReadableText, Motion }
public sealed record PixelRect(int X, int Y, int Width, int Height);
public sealed record CaptureSource(CaptureSourceKind Kind, string? MonitorDeviceName = null, long? WindowHandle = null, PixelRect? Region = null);
public sealed record CaptureAudio(CaptureAudioMode Mode = CaptureAudioMode.System, string? SystemDeviceId = null, string? MicrophoneDeviceId = null,
    int? ProcessId = null)
{
    [JsonIgnore] public bool UsesApplication => Mode is CaptureAudioMode.Application or CaptureAudioMode.ApplicationAndMicrophone;
}
public sealed record EncodingProfile(int MaxWidth, int MaxHeight, int Fps, int VideoBitrate, int AudioBitrate)
{
    public static EncodingProfile For(CapturePreset preset) => preset switch
    {
        CapturePreset.VerySmall => new(854, 480, 15, 500_000, 64_000),
        CapturePreset.QuickSend => new(1280, 720, 30, 1_000_000, 64_000),
        CapturePreset.ReadableText => new(1920, 1080, 15, 1_600_000, 64_000),
        CapturePreset.Motion => new(1920, 1080, 30, 3_000_000, 96_000),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };
    public long EstimatedBytesPerMinute(bool audioEnabled) => checked((VideoBitrate + (audioEnabled ? AudioBitrate : 0L)) * 60 / 8);
    public (int Width, int Height) Fit(int width, int height)
    {
        if (width < 2 || height < 2) throw new ArgumentOutOfRangeException(nameof(width));
        double scale = Math.Min(1, Math.Min((double)MaxWidth / width, (double)MaxHeight / height));
        int w = (int)(width * scale) & ~1, h = (int)(height * scale) & ~1;
        if (w < 2 || h < 2) throw new ArgumentException("Source aspect ratio cannot fit an even frame");
        return (w, h);
    }
}
public sealed record StartCaptureRequest(string SessionDirectory, string PartialPath, string OutputPath, string ArtifactId,
    CaptureSource Source, CaptureAudio Audio, CapturePreset Preset = CapturePreset.QuickSend,
    EncodingProfile? CustomProfile = null, bool IncludeCursor = true, bool IncludeClickEffect = false, CaptureCamera? Camera = null)
{
    [JsonIgnore] public EncodingProfile Profile => CustomProfile ?? EncodingProfile.For(Preset);
    public void Validate()
    {
        Camera?.Validate();
        if (!RecorderProtocol.IsId(ArtifactId) || Source is null || Audio is null ||
            !Enum.IsDefined(Source.Kind) || !Enum.IsDefined(Audio.Mode) || !Enum.IsDefined(Preset))
            throw new ProtocolException("InvalidPayload", "Invalid capture selection or artifact ID");
        if (Audio.UsesApplication && Audio.ProcessId is not > 0)
            throw new ProtocolException("InvalidPayload", "Thu âm ứng dụng cần processId nguyên dương.");
        var p = Profile;
        if (p.MaxWidth < 2 || p.MaxHeight < 2 || p.MaxWidth > 7680 || p.MaxHeight > 7680 ||
            p.Fps is < 1 or > 60 || p.VideoBitrate is < 100_000 or > 100_000_000 || p.AudioBitrate is not (64_000 or 96_000))
            throw new ProtocolException("InvalidPayload", "Invalid encoding profile");
        if (Source.Kind == CaptureSourceKind.Window && Source.WindowHandle is not > 0 ||
            Source.Kind is CaptureSourceKind.Monitor or CaptureSourceKind.Region && string.IsNullOrWhiteSpace(Source.MonitorDeviceName) ||
            Source.Kind is CaptureSourceKind.Region or CaptureSourceKind.Desktop && (Source.Region is not { Width: >= 2, Height: >= 2 }))
            throw new ProtocolException("InvalidPayload", "Missing source coordinates or device");
        if (string.IsNullOrWhiteSpace(SessionDirectory) || string.IsNullOrWhiteSpace(PartialPath) || string.IsNullOrWhiteSpace(OutputPath) ||
            !Path.IsPathFullyQualified(SessionDirectory) || !Path.IsPathFullyQualified(PartialPath) || !Path.IsPathFullyQualified(OutputPath) ||
            !PartialPath.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) || !OutputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ProtocolException("InvalidPath", "Absolute session, .partial and .mp4 paths are required");
        foreach (string path in new[] { PartialPath, OutputPath })
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(SessionDirectory)), StringComparison.OrdinalIgnoreCase))
                throw new ProtocolException("InvalidPath", "Outputs must be direct children of the supplied session directory");
    }
}
public sealed record FinalizeTiming(string Stage, long ElapsedUs, long TotalElapsedUs, bool Completed, bool Succeeded = true);
public sealed record RecorderSnapshot(string State, long DurationUs = 0, double? AudioPeak = null, FinalizeTiming? Finalize = null);
public sealed record RecorderArtifact(string ArtifactId, string Path, long DurationUs, long SizeBytes, bool Fragmented);
public sealed record RecorderNotice(string Code, string Message, string? RecoveryPath = null);
public sealed record RecorderFailure(string Code, string Message, string? RecoveryPath, bool Terminal);
public sealed record HelloPayload(string Token);
