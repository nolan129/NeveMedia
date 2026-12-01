using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace NeveMedia.Desktop.Services.Player;

// Every native call, including wait_event and destroy, belongs to this one thread.
public sealed class MpvPlayer : IPlayerService
{
    private readonly ConcurrentQueue<(Action Action, TaskCompletionSource Completion)> commands = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly object gate = new();
    private readonly Thread thread;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool disposing;
    private nint handle;
    private PlayerSnapshot snapshot = new();
    private IReadOnlyList<PlayerTrack> tracks = Array.Empty<PlayerTrack>();
    private bool loaded;
    public PlayerSnapshot Snapshot => Volatile.Read(ref snapshot);
    public IReadOnlyList<PlayerTrack> Tracks => Volatile.Read(ref tracks);
    public event EventHandler<PlayerSnapshot>? Changed;
    public MpvPlayer(nint window, bool headless = false)
    {
        thread = new Thread(() => Run(window, headless)) { IsBackground = true, Name = "NeveMedia libmpv" };
        thread.Start();
        try { started.Task.GetAwaiter().GetResult(); }
        catch { thread.Join(); wake.Dispose(); throw; }
    }
    private void Run(nint window, bool headless)
    {
        try
        {
            handle = MpvNative.mpv_create();
            if (handle == 0) throw new InvalidOperationException("mpv_create failed.");
            Option("config", "no"); Option("terminal", "no"); Option("input-default-bindings", "no");
            Option("input-vo-keyboard", "no"); Option("osc", "no"); Option("idle", "yes");
            Option("keep-open", "yes"); Option("pause", "yes"); Option("hwdec", "auto-safe");
            if (headless) { Option("vo", "null"); Option("ao", "null"); }
            else
            {
                if (window == 0) throw new ArgumentException("A video HWND is required.", nameof(window));
                Option("wid", window.ToInt64().ToString(CultureInfo.InvariantCulture));
                Option("vo", "gpu"); Option("gpu-api", "d3d11");
            }
            Check(MpvNative.mpv_initialize(handle));
            Check(MpvNative.mpv_observe_property(handle, 1, "track-list", 0));
            started.SetResult();
            while (!disposing)
            {
                while (!disposing && commands.TryDequeue(out var work))
                {
                    try { work.Action(); work.Completion.SetResult(); }
                    catch (Exception error) { work.Completion.SetException(error); }
                }
                for (int i = 0; i < 256 && !disposing; i++)
                {
                    var ev = Marshal.PtrToStructure<MpvNative.Event>(MpvNative.mpv_wait_event(handle, 0));
                    if (ev.Id == 0) break;
                    if (ev.Id == 8) { loaded = true; ReadTracks(); Publish(Snapshot with { State = Get("pause") == "yes" ? PlayerState.Paused : PlayerState.Playing }); }
                    if (ev.Id == 22) ReadTracks();
                    if (ev.Id == 7 && ev.Data != 0)
                    {
                        var end = Marshal.PtrToStructure<MpvNative.EndFile>(ev.Data);
                        if (end.Error < 0) { loaded = false; Publish(Snapshot with { State = PlayerState.Failed, Error = ErrorText(end.Error) }); }
                    }
                }
                if (loaded)
                {
                    var state = Get("eof-reached") == "yes" ? PlayerState.Ended : Get("pause") == "yes" ? PlayerState.Paused : PlayerState.Playing;
                    Publish(Snapshot with { State = state, PositionUs = ToMicroseconds(Number("time-pos")),
                        DurationUs = ToMicroseconds(Number("duration")), AudioId = Get("aid") ?? "no", SubtitleId = Get("sid") ?? "no" });
                }
                wake.WaitOne(50);
            }
        }
        catch (Exception error)
        {
            started.TrySetException(error);
            Publish(Snapshot with { State = PlayerState.Failed, Error = error.Message });
        }
        finally
        {
            lock (gate) disposing = true;
            while (commands.TryDequeue(out var work)) work.Completion.TrySetException(new ObjectDisposedException(nameof(MpvPlayer)));
            if (handle != 0) { MpvNative.mpv_terminate_destroy(handle); handle = 0; }
            // No callbacks after shutdown: UI owners can safely release their HWND next.
            Volatile.Write(ref snapshot, Snapshot with { State = PlayerState.Disposed });
        }
    }
    private Task Enqueue(Action action)
    {
        lock (gate)
        {
            if (disposing) return Task.FromException(new ObjectDisposedException(nameof(MpvPlayer)));
            if (commands.Count >= 128) return Task.FromException(new InvalidOperationException("Player command queue is full."));
            TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            commands.Enqueue((action, completion)); wake.Set(); return completion.Task;
        }
    }
    private void Publish(PlayerSnapshot value)
    {
        if (value == Snapshot) return;
        Volatile.Write(ref snapshot, value); Changed?.Invoke(this, value);
    }
    public Task Open(string path, bool autoplay = true)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) return Task.FromException(new FileNotFoundException("Video file not found.", path));
        return Enqueue(() =>
        {
            loaded = false; Volatile.Write(ref tracks, Array.Empty<PlayerTrack>());
            Command("stop"); Set("pause", autoplay ? "no" : "yes");
            Publish(Snapshot with { State = PlayerState.Loading, Path = path, PositionUs = 0, DurationUs = 0,
                Generation = Snapshot.Generation + 1, Error = null, AudioId = "no", SubtitleId = "no" });
            Command("loadfile", path, "replace");
        });
    }
    private void RequireLoaded() { if (!loaded) throw new InvalidOperationException("No decoded media is open."); }
    public Task Close() => Enqueue(() =>
    {
        loaded = false; Command("stop"); Volatile.Write(ref tracks, Array.Empty<PlayerTrack>());
        Publish(Snapshot with { State = PlayerState.Empty, Path = null, PositionUs = 0, DurationUs = 0,
            Fullscreen = false, AudioId = "no", SubtitleId = "no", Generation = Snapshot.Generation + 1, Error = null });
    });
    public Task SetLoop(bool loop) => Enqueue(() => { Set("loop-file", loop ? "inf" : "no"); Publish(Snapshot with { Loop = loop }); });
    public Task StepFrame(bool forward) => Enqueue(() =>
    {
        RequireLoaded(); Set("pause", "yes"); Command(forward ? "frame-step" : "frame-back-step");
        Publish(Snapshot with { State = PlayerState.Paused, Generation = Snapshot.Generation + 1 });
    });
    public Task SetAspectRatio(string ratio) => Enqueue(() =>
    {
        if (ratio is not ("-1" or "16:9" or "4:3" or "21:9")) throw new ArgumentOutOfRangeException(nameof(ratio));
        Set("video-aspect-override", ratio); Publish(Snapshot with { AspectRatio = ratio });
    });
    public Task Play() => Enqueue(() => { RequireLoaded(); if (Snapshot.State == PlayerState.Ended) Command("seek", "0", "absolute+exact"); Set("pause", "no"); });
    public Task Pause() => Enqueue(() => { RequireLoaded(); Set("pause", "yes"); });
    public Task Stop() => Enqueue(() => { RequireLoaded(); Set("pause", "yes"); Command("seek", "0", "absolute+exact"); Publish(Snapshot with { Generation = Snapshot.Generation + 1 }); });
    public Task Seek(long microseconds) => Enqueue(() => { RequireLoaded(); Command("seek", Seconds(Math.Clamp(microseconds, 0, Snapshot.DurationUs)), "absolute+exact"); Publish(Snapshot with { Generation = Snapshot.Generation + 1 }); });
    public Task SetVolume(double volume) => Enqueue(() => { Range(volume, 0, 100); Set("volume", Numeric(volume)); Publish(Snapshot with { Volume = volume }); });
    public Task SetMute(bool mute) => Enqueue(() => { Set("mute", mute ? "yes" : "no"); Publish(Snapshot with { Mute = mute }); });
    public Task SetSpeed(double speed) => Enqueue(() => { if (!new[] { .5, .75, 1, 1.25, 1.5, 2 }.Contains(speed)) throw new ArgumentOutOfRangeException(nameof(speed)); Set("speed", Numeric(speed)); Publish(Snapshot with { Speed = speed }); });
    public Task SetFullscreen(bool fullscreen) => Enqueue(() => Publish(Snapshot with { Fullscreen = fullscreen }));
    public Task SelectAudio(string id) => Enqueue(() => { Select("audio", "aid", id); Publish(Snapshot with { AudioId = id, Generation = Snapshot.Generation + 1 }); });
    public Task SelectSubtitle(string id) => Enqueue(() => { Select("sub", "sid", id); Publish(Snapshot with { SubtitleId = id }); });
    private void Select(string type, string property, string id)
    {
        RequireLoaded();
        if (id != "no" && !Tracks.Any(t => t.Type == type && t.Id == id)) throw new ArgumentException("Unknown track.", nameof(id));
        Set(property, id);
    }
    public Task AddSubtitle(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path) || !new[] { ".srt", ".ass", ".vtt" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
            return Task.FromException(new ArgumentException("An existing SRT, ASS or VTT file is required.", nameof(path)));
        return Enqueue(() => { RequireLoaded(); Command("sub-add", path, "select"); ReadTracks(); });
    }
    public Task SetSubtitleDelay(long microseconds) => Enqueue(() => { Set("sub-delay", Seconds(microseconds)); Publish(Snapshot with { SubtitleDelayUs = microseconds }); });
    public Task SetSubtitleFontSize(double size) => Enqueue(() => { Range(size, 12, 96); Set("sub-font-size", Numeric(size)); Publish(Snapshot with { SubtitleFontSize = size }); });
    public Task CaptureFrame(string newPngPath)
    {
        string path = Path.GetFullPath(newPngPath);
        if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase)) return Task.FromException(new ArgumentException("PNG output is required."));
        return Enqueue(() =>
        {
            RequireLoaded();
            // Reserve a new output, never overwrite an imported or shared artifact.
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            Command("screenshot-to-file", path, "subtitles");
        });
    }
    private void ReadTracks()
    {
        int count = (int)Math.Clamp(Number("track-list/count"), 0, 256);
        List<PlayerTrack> result = [];
        for (int i = 0; i < count; i++)
            result.Add(new(Get($"track-list/{i}/id") ?? "", Get($"track-list/{i}/type") ?? "", Get($"track-list/{i}/title") ?? "", Get($"track-list/{i}/lang") ?? ""));
        if (!Tracks.SequenceEqual(result))
        {
            Volatile.Write(ref tracks, result.AsReadOnly());
            Publish(Snapshot with { TracksRevision = Snapshot.TracksRevision + 1 });
        }
    }
    private string? Get(string name)
    {
        nint value = MpvNative.mpv_get_property_string(handle, name);
        if (value == 0) return null;
        try { return Marshal.PtrToStringUTF8(value); } finally { MpvNative.mpv_free(value); }
    }
    private double Number(string name) => double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : 0;
    internal static long ToMicroseconds(double seconds) => double.IsFinite(seconds) && seconds > 0 ? (long)Math.Min(Math.Round(seconds * 1_000_000), long.MaxValue - 1024d) : 0;
    private static string Seconds(long us) => (us / 1_000_000m).ToString(CultureInfo.InvariantCulture);
    private static string Numeric(double value) => value.ToString(CultureInfo.InvariantCulture);
    private static void Range(double value, double min, double max) { if (!double.IsFinite(value) || value < min || value > max) throw new ArgumentOutOfRangeException(nameof(value)); }
    private void Option(string key, string value) => Check(MpvNative.mpv_set_option_string(handle, key, value));
    private void Set(string key, string value) => Check(MpvNative.mpv_set_property_string(handle, key, value));
    private static string ErrorText(int code) => Marshal.PtrToStringUTF8(MpvNative.mpv_error_string(code)) ?? $"mpv {code}";
    private static void Check(int code) { if (code < 0) throw new InvalidOperationException(ErrorText(code)); }
    private void Command(params string[] args)
    {
        var values = new nint[args.Length + 1];
        try { for (int i = 0; i < args.Length; i++) values[i] = Marshal.StringToCoTaskMemUTF8(args[i]); Check(MpvNative.mpv_command(handle, values)); }
        finally { foreach (nint value in values) if (value != 0) Marshal.FreeCoTaskMem(value); }
    }
    public void Dispose()
    {
        if (Thread.CurrentThread == thread) throw new InvalidOperationException("Dispose player from its owner, not an event callback.");
        lock (gate) { if (!disposing) { disposing = true; wake.Set(); } }
        thread.Join();
        // Leave the wait handle alive until no concurrent Dispose can signal it.
        lock (gate) { if (!wake.SafeWaitHandle.IsClosed) wake.Dispose(); }
    }
}
