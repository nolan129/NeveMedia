using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Media;

namespace NeveMedia.Tests;

// The assigned scope excludes the test csproj. Load the solution-built infrastructure assembly at this
// single test boundary; all service calls use the real, statically referenced IMediaToolsService contract.
// Run `dotnet build NeveMedia.sln --no-restore ...` before these tests, as required by the F1 handoff.
internal static class MediaRuntime
{
    private static readonly Lazy<Assembly> Infrastructure = new(() =>
    {
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string path = Path.Combine(RepoRoot, "src", "Infrastructure.Media", "bin", configuration, "net10.0", "NeveMedia.Infrastructure.Media.dll");
        if (!File.Exists(path)) throw new FileNotFoundException("Build NeveMedia.sln before running the F1 infrastructure tests (test csproj is outside F1 scope).", path);
        return Assembly.LoadFrom(path);
    });
    public static string RepoRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "NeveMedia.sln"))) return d.FullName;
            throw new DirectoryNotFoundException("NeveMedia.sln");
        }
    }
    public static Type Type(string name) => Infrastructure.Value.GetType("NeveMedia.Infrastructure.Media.Ffmpeg." + name, throwOnError: true)!;
    public static object New(string name, params object?[] args) => Activator.CreateInstance(Type(name), args)!;
    public static object? Call(object target, string method, params object?[] args)
    {
        try { return target.GetType().GetMethod(method)!.Invoke(target, args); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    public static T Static<T>(string type, string method, params object?[] args)
    {
        try { return (T)Type(type).GetMethod(method)!.Invoke(null, args)!; }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    public static object FakeRunner(Func<MediaProcessCall, Action<string>?, CancellationToken, Task<object>> run)
    {
        var proxy = DispatchProxy.Create(Type("IProcessRunner"), typeof(MediaRunnerProxy));
        ((MediaRunnerProxy)proxy).Run = run;
        return proxy;
    }
    public static object Result(int exit = 0, string stdout = "", string stderr = "") => New("ProcessResult", exit, stdout, stderr);
    public static IMediaToolsService Service(StorageFixture f, object runner, QuotaPolicy? quota = null, object? tools = null,
        object? disk = null, IArtifactStore? storeOverride = null)
    {
        var store = storeOverride ?? f.Store;
        return (IMediaToolsService)New("FfmpegMediaToolsService", store, new ArtifactLeaseManager(store, f.Clock),
            new JobAdmissionService(store, f.Cleanup, quota ?? new()), f.Roots, f.Clock, quota ?? new(), f.Owner,
            tools ?? New("FfmpegTools", "ffmpeg.exe", "ffprobe.exe"), runner, disk);
    }
    public static object Disk(Func<string, long> freeBytes)
    {
        var proxy = DispatchProxy.Create(Type("IMediaDiskSpace"), typeof(MediaDiskProxy));
        ((MediaDiskProxy)proxy).Free = freeBytes; return proxy;
    }
    public static string Json(MediaProbeInfo info) => JsonSerializer.Serialize(new
    {
        format = new { duration = MediaEncodingPolicy.Seconds(info.DurationUs), format_name = info.Format, bit_rate = info.Bitrate.ToString() },
        streams = info.Streams.Select(s => s.Type == "video" ? (object)new
        {
            codec_type = "video", codec_name = info.VideoCodec, width = info.Width, height = info.Height,
            pix_fmt = info.PixelFormat, avg_frame_rate = info.FramesPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture),
            side_data_list = new[] { new { rotation = info.Rotation } }, color_transfer = info.IsHdr ? "smpte2084" : "bt709"
        } : new { codec_type = s.Type, codec_name = s.Codec, bit_rate = info.AudioBitrate.ToString(), sample_rate = "48000" })
    });
}

internal sealed record MediaProcessCall(string FileName, IReadOnlyList<string> Arguments)
{
    public string? WorkingDirectory { get; init; }
    public bool LowPriority { get; init; } = true;

    public object ToCommand()
    {
        var command = MediaRuntime.New("ProcessCommand", FileName, Arguments, LowPriority);
        command.GetType().GetProperty("WorkingDirectory")!.SetValue(command, WorkingDirectory);
        return command;
    }

    public string? Value(string option)
    { int index = Arguments.ToList().IndexOf(option); return index < 0 ? null : Arguments[index + 1]; }
}

public class MediaRunnerProxy : DispatchProxy
{
    internal Func<MediaProcessCall, Action<string>?, CancellationToken, Task<object>> Run { get; set; } = null!;
    protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var command = args![0]!;
        var call = new MediaProcessCall((string)command.GetType().GetProperty("FileName")!.GetValue(command)!,
            (IReadOnlyList<string>)command.GetType().GetProperty("Arguments")!.GetValue(command)!)
        {
            WorkingDirectory = (string?)command.GetType().GetProperty("WorkingDirectory")!.GetValue(command),
            LowPriority = (bool)command.GetType().GetProperty("LowPriority")!.GetValue(command)!
        };
        return GetType().BaseType!.GetMethod(nameof(RunTyped), BindingFlags.NonPublic | BindingFlags.Instance)!
            .MakeGenericMethod(targetMethod!.ReturnType.GenericTypeArguments[0]).Invoke(this, [call, args[1], args[2]])!;
    }
    private async Task<T> RunTyped<T>(MediaProcessCall call, Action<string>? stdout, CancellationToken ct) => (T)await Run(call, stdout, ct);
}

public class MediaDiskProxy : DispatchProxy
{
    internal Func<string, long> Free { get; set; } = null!;
    protected override object Invoke(MethodInfo? targetMethod, object?[]? args) => Free((string)args![0]!);
}

internal sealed class MediaFaultingStore(IArtifactStore inner, bool afterCommit) : IArtifactStore
{
    private bool armed = true;
    public async Task<T> ExecuteAsync<T>(Func<IArtifactStoreSession, Task<T>> action, CancellationToken cancellationToken = default)
    {
        bool sawReady = false;
        var result = await inner.ExecuteAsync(s =>
        {
            var proxy = DispatchProxy.Create<IArtifactStoreSession, MediaSessionProxy>();
            ((MediaSessionProxy)proxy).Inner = s;
            ((MediaSessionProxy)proxy).BeforeSave = a =>
            {
                if (!armed || a.ParentId is null || a.State != NeveMedia.Domain.ArtifactState.Ready) return;
                sawReady = true;
                if (!afterCommit) { armed = false; throw new IOException("Injected publish rollback"); }
            };
            return action(proxy);
        }, cancellationToken);
        if (afterCommit && sawReady && armed) { armed = false; throw new IOException("Injected post-commit manifest failure"); }
        return result;
    }
}

public class MediaSessionProxy : DispatchProxy
{
    internal IArtifactStoreSession Inner { get; set; } = null!;
    internal Action<NeveMedia.Domain.MediaArtifact> BeforeSave { get; set; } = null!;
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == "SaveArtifact") BeforeSave((NeveMedia.Domain.MediaArtifact)args![0]!);
        try { return targetMethod.Invoke(Inner, args); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
}

internal sealed class MediaFfmpegFixture : IDisposable
{
    public StorageFixture Storage { get; } = new();
    public MediaProbeInfo Info { get; set; } = MediaPolicyTests.Info() with { DurationUs = 10_000_000 };
    public Queue<long> OutputSizes { get; } = new([900_000]);
    public Func<long, long>? SizeFromVideoBitrate { get; set; }
    public List<MediaProcessCall> Calls { get; } = [];
    public bool NvencWorks { get; set; } = true;
    public bool FailOutputProbe { get; set; }
    public bool FailEncode { get; set; }
    public bool InvalidOutput { get; set; }
    public Func<string, CancellationToken, Task>? OnEncode { get; set; }
    public object Runner { get; }
    public IMediaToolsService Service { get; }
    private readonly Dictionary<string, MediaProbeInfo> outputs = new();
    public MediaFfmpegFixture(QuotaPolicy? quota = null)
    {
        Runner = MediaRuntime.FakeRunner(Run);
        Service = MediaRuntime.Service(Storage, Runner, quota);
    }
    public async Task<NeveMedia.Domain.MediaArtifact> Source()
    {
        string path = Path.Combine(Storage.DirectoryPath, "Nguồn tiếng Việt & 測試", "a b.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = File.Create(path)) stream.SetLength(10_000_000);
        var source = new NeveMedia.Domain.MediaArtifact(Guid.NewGuid().ToString(), 1, path,
            NeveMedia.Domain.ArtifactOwnership.ImportedReference, Storage.Clock.UtcNow, NeveMedia.Domain.ArtifactState.Ready)
        { Bytes = 10_000_000, DurationUs = Info.DurationUs, IntegrityStatus = NeveMedia.Domain.IntegrityStatus.Verified,
            Streams = Info.Streams, RetainUntilUtc = Storage.Clock.UtcNow.AddHours(24) };
        await Storage.Save(source);
        return source;
    }
    private async Task<object> Run(MediaProcessCall call, Action<string>? stdout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); Calls.Add(call);
        if (call.FileName.Contains("ffprobe", StringComparison.OrdinalIgnoreCase))
        {
            if (call.Arguments.Contains("-show_frames")) return MediaRuntime.Result(stdout: "{\"frames\":[{\"best_effort_timestamp_time\":\"1\"}]}");
            string path = call.Arguments[^1];
            if (outputs.TryGetValue(path, out var output))
                return FailOutputProbe ? MediaRuntime.Result(1, stderr: "invalid media") : MediaRuntime.Result(stdout: MediaRuntime.Json(output));
            return MediaRuntime.Result(stdout: MediaRuntime.Json(Info));
        }
        if (call.Arguments.Contains("-encoders")) return MediaRuntime.Result(stdout: " V..... h264_nvenc NVENC H264\n V..... hevc_nvenc NVENC HEVC\n V..... libx264 CPU H264\n V..... libx265 CPU HEVC\n");
        if (call.Value("-f") == "lavfi") return MediaRuntime.Result(NvencWorks || !call.Value("-c:v")!.EndsWith("nvenc") ? 0 : 1, stderr: "init failed");
        string destination = call.Arguments[^1];
        long outputBytes = SizeFromVideoBitrate is not null && call.Value("-b:v") is { } bps
            ? SizeFromVideoBitrate(long.Parse(bps, System.Globalization.CultureInfo.InvariantCulture))
            : OutputSizes.Count == 0 ? 900_000 : OutputSizes.Dequeue();
        using (var stream = File.Create(destination)) stream.SetLength(outputBytes);
        if (OnEncode is not null) await OnEncode(destination, ct);
        if (FailEncode) return MediaRuntime.Result(1, stderr: "encode failed");
        var size = call.Value("-vf")?.Split(',')[0].Split('=')[1].Split(':');
        bool image = call.Value("-c:v") == "png";
        bool gif = call.Value("-f") == "gif";
        string codec = gif ? "gif" : image ? "png" : call.Value("-c:v") is "hevc_nvenc" or "libx265" ? "hevc" : "h264";
        long duration = call.Value("-t") is { } seconds ? (long)(decimal.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture) * 1_000_000)
            : call.Value("-to") is { } end ? (long)((decimal.Parse(end, System.Globalization.CultureInfo.InvariantCulture) - decimal.Parse(call.Value("-ss")!, System.Globalization.CultureInfo.InvariantCulture)) * 1_000_000) : Info.DurationUs;
        outputs[destination] = Info with
        {
            DurationUs = image ? 0 : duration, Width = size is null ? Info.DisplayWidth : int.Parse(size[0]), Height = size is null ? Info.DisplayHeight : int.Parse(size[1]),
            Rotation = 0, VideoCodec = InvalidOutput ? "wrong" : codec, Format = image ? "image2" : call.Arguments.Contains("matroska") ? "matroska,webm" : "mov,mp4,m4a,3gp,3g2,mj2",
            Streams = image ? [new("video", "png")] : Info.HasAudio ? [new("video", codec), new("audio", "aac")] : [new("video", codec)]
        };
        if (gif) outputs[destination] = outputs[destination] with { Width = Math.Min(960, Info.DisplayWidth),
            Height = (int)(Info.DisplayHeight * Math.Min(1d, 960d / Info.DisplayWidth)), FramesPerSecond = 15,
            Format = "gif", Streams = [new("video", "gif")] };
        stdout?.Invoke("out_time_us=1000000"); stdout?.Invoke("speed=2.3x"); stdout?.Invoke("progress=continue");
        return MediaRuntime.Result();
    }
    public void Sizes(params long[] values) { OutputSizes.Clear(); foreach (long value in values) OutputSizes.Enqueue(value); }
    public void Dispose() => Storage.Dispose();
}
