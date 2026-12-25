using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NeveMedia.Infrastructure.Media.Recorder;
using NeveMedia.Recorder.Protocol;
using ScreenRecorderLib;
using NativeRecorder = ScreenRecorderLib.Recorder;

namespace NeveMedia.Recorder.Worker;

internal sealed class ScreenRecorderBackend : IRecorderBackend
{
    private NativeRecorder? recorder;
    private FileStream? output;
    private StartCaptureRequest? request;
    private readonly ConcurrentQueue<RecorderNotice> notices = new();
    private readonly ConcurrentQueue<FinalizeTiming> timings = new();
    private FinalizeDiagnostics? diagnostics;
    private long finishingStarted;
    private TaskCompletionSource completion = NewSignal(), recording = NewSignal(), paused = NewSignal();
    private readonly Stopwatch clock = new();
    private readonly object clockLock = new();
    private string state = "Idle";
    private Exception? failure;
    private bool stopping;
    private readonly AudioPeakAccumulator audioPeaks = new();
    public bool AudioMeterAvailable => true;
    public RecorderAudioMeter? TakeAudioMeter() => audioPeaks.Take();
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public RecorderSnapshot Snapshot
    {
        get
        {
            if (failure is not null) throw new IOException("Native recorder failed", failure);
            lock (clockLock) return new(state, (long)((decimal)clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency), Finalize: diagnostics?.Current);
        }
    }
    public IReadOnlyList<RecorderNotice> DrainNotices()
    {
        var result = new List<RecorderNotice>();
        while (notices.TryDequeue(out var item)) result.Add(item);
        return result;
    }
    public IReadOnlyList<FinalizeTiming> DrainTimings()
    {
        var result = new List<FinalizeTiming>();
        while (timings.TryDequeue(out var item)) result.Add(item);
        return result;
    }
    private void EnsureDiagnostics() => diagnostics ??= new(timing =>
    {
        timings.Enqueue(timing);
        Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { type = "FinalizeTiming", timing }, RecorderProtocol.Json));
    });
    public object ProbeSources() => new
    {
        monitors = NativeRecorder.GetDisplays().Select(d => new { d.DeviceName }),
        windows = NativeRecorder.GetWindows().Select(w => new { windowHandle = w.Handle.ToInt64(), w.Title, w.Pid }),
        systemDevices = NativeRecorder.GetSystemAudioLoopbackDevices().Select(d => new { deviceId = d.DeviceName, d.FriendlyName, d.IsDefaultDevice }),
        microphoneDevices = NativeRecorder.GetSystemAudioCaptureDevices().Select(d => new { deviceId = d.DeviceName, d.FriendlyName, d.IsDefaultDevice }),
        cameraDevices = ProbeCameras()
    };

    private static object[] ProbeCameras()
    {
        try { return NativeRecorder.GetSystemVideoCaptureDevices().Select(d => (object)new { deviceId = d.DeviceName, d.FriendlyName }).ToArray(); }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
            Console.Error.WriteLine("Camera inventory unavailable: " + error.Message);
            return [];
        }
    }

    /// <summary>Runs during the countdown (worker is launched ahead of Start): loads native DLLs and enumerates devices once.</summary>
    public static void WarmUp()
    {
        try { _ = NativeRecorder.GetDisplays(); _ = NativeRecorder.GetSystemAudioLoopbackDevices(); _ = NativeRecorder.GetSystemAudioCaptureDevices(); }
        catch { /* best effort; StartAsync reports real errors */ }
    }

    public async Task StartAsync(StartCaptureRequest capture, CancellationToken ct)
    {
        var __sw = System.Diagnostics.Stopwatch.StartNew(); void T(string s) { try { if (Environment.GetEnvironmentVariable("NM_TRACE") == "1") File.AppendAllText(Path.Combine(Path.GetTempPath(), "nm-worker-trace.log"), $"{__sw.ElapsedMilliseconds,5}ms {s}\r\n"); } catch { } }
        capture.Validate();
        CapturePreflight.ValidateAudio(capture.Audio, ProcessAudioCapability.CurrentWindowsBuild);
        VerifySessionPaths(capture); T("validated");
        if (recorder is not null) throw new InvalidOperationException("Recorder already created");
        request = capture;
        List<RecordingSourceBase> captured = [];
        int width, height;
        if (capture.Source.Kind == CaptureSourceKind.Desktop)
        {
            var displays = NativeRecorder.GetDisplays().Select(d => d.DeviceName).ToHashSet();
            (width, height, var pieces) = DesktopCapturePlan.Create(capture.Source.Region!, GetMonitors());
            foreach (var piece in pieces)
            {
                if (!displays.Contains(piece.Device)) throw new InvalidOperationException("Monitor unavailable");
                var part = Display(piece.Device);
                part.SourceRect = new ScreenRect(piece.Crop.X, piece.Crop.Y, piece.Crop.Width, piece.Crop.Height);
                part.Position = new ScreenPoint(piece.X, piece.Y);
                captured.Add(part);
            }
        }
        else if (capture.Source.Kind == CaptureSourceKind.Window)
        {
            if (!GetWindowRect(new IntPtr(capture.Source.WindowHandle!.Value), out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                throw new InvalidOperationException("Window is unavailable");
            captured.Add(new WindowRecordingSource(new IntPtr(capture.Source.WindowHandle.Value)) { IsBorderRequired = false, IsCursorCaptureEnabled = capture.IncludeCursor });
            (width, height) = Size();
        }
        else
        {
            if (!NativeRecorder.GetDisplays().Any(d => d.DeviceName == capture.Source.MonitorDeviceName)) throw new InvalidOperationException("Monitor unavailable");
            var source = Display(capture.Source.MonitorDeviceName!);
            captured.Add(source);
            if (capture.Source.Kind == CaptureSourceKind.Region)
            {
                var monitor = GetMonitors().Where(m => m.Device == capture.Source.MonitorDeviceName).Select(m => m.Bounds).FirstOrDefault()
                    ?? throw new InvalidOperationException("Monitor geometry unavailable");
                var r = capture.Source.Region!;
                long right = (long)r.X + r.Width, bottom = (long)r.Y + r.Height;
                if (r.X < monitor.X || r.Y < monitor.Y || right > (long)monitor.X + monitor.Width || bottom > (long)monitor.Y + monitor.Height)
                    throw new InvalidOperationException("Region must be inside the selected monitor in physical desktop pixels");
                // ScreenRect is (left, top, WIDTH, HEIGHT) relative to the monitor; passing right/bottom recorded a larger area.
                // Crop must be set on the recording source; OutputOptions.SourceRect is ignored (verified: full screen was recorded).
                source.SourceRect = new ScreenRect(r.X - monitor.X, r.Y - monitor.Y, r.Width, r.Height);
                (width, height) = (r.Width, r.Height);
            }
            else (width, height) = Size();
        }
        T("sources built");
        DisplayRecordingSource Display(string device) => new(device)
        { RecorderApi = RecorderApi.WindowsGraphicsCapture, IsBorderRequired = false, IsCursorCaptureEnabled = capture.IncludeCursor };
        (int, int) Size()
        {
            var size = NativeRecorder.GetOutputDimensionsForRecordingSources(captured).CombinedOutputSize;
            return (checked((int)size.Width), checked((int)size.Height));
        }
        var fit = capture.Profile.Fit(width, height);
        var options = new RecorderOptions
        {
            SourceOptions = new SourceOptions { RecordingSources = captured },
            OutputOptions = new OutputOptions { RecorderMode = RecorderMode.Video, OutputFrameSize = new ScreenSize(fit.Width, fit.Height), Stretch = StretchMode.Uniform },
            VideoEncoderOptions = new VideoEncoderOptions
            {
                Encoder = new H264VideoEncoder { BitrateMode = H264BitrateControlMode.CBR, EncoderProfile = H264Profile.Main },
                Bitrate = capture.Profile.VideoBitrate, Framerate = capture.Profile.Fps, IsFixedFramerate = true,
                IsHardwareEncodingEnabled = true, IsFragmentedMp4Enabled = true, IsThrottlingDisabled = false
            },
            // Native API forwards this enum as AAC bytes/sec, including 8000 (64 kbps).
            AudioOptions = new AudioOptions { IsAudioEnabled = capture.Audio.Mode != CaptureAudioMode.Off,
                Bitrate = (AudioBitrate)(capture.Profile.AudioBitrate / 8), Channels = AudioChannels.Stereo },
            MouseOptions = new MouseOptions
            {
                IsMousePointerEnabled = capture.IncludeCursor,
                IsMouseClicksDetected = capture.IncludeCursor && capture.IncludeClickEffect,
                MouseClickDetectionMode = MouseDetectionMode.Polling,
                MouseLeftClickDetectionColor = "#FFD54F", MouseRightClickDetectionColor = "#64B5F6",
                MouseClickDetectionRadius = 18, MouseClickDetectionDuration = 250
            },
            SnapshotOptions = new SnapshotOptions { SnapshotsWithVideo = false },
            LogOptions = new LogOptions { IsLogEnabled = false }
        };
        if (capture.Audio.Mode is CaptureAudioMode.System or CaptureAudioMode.SystemAndMicrophone)
        {
            var device = NativeRecorder.GetSystemAudioLoopbackDevices().FirstOrDefault(d => capture.Audio.SystemDeviceId is { } id ? d.DeviceName == id : d.IsDefaultDevice)
                ?? throw new InvalidOperationException("Selected system audio device is unavailable");
            options.AudioOptions.AudioSources.Add(device);
        }
        if (capture.Audio.UsesApplication)
            options.AudioOptions.AudioSources.Add(new ProcessAudioSource(capture.Audio.ProcessId!.Value));
        if (capture.Audio.Mode is CaptureAudioMode.Microphone or CaptureAudioMode.SystemAndMicrophone or CaptureAudioMode.ApplicationAndMicrophone)
        {
            var device = NativeRecorder.GetSystemAudioCaptureDevices().FirstOrDefault(d => capture.Audio.MicrophoneDeviceId is { } id ? d.DeviceName == id : d.IsDefaultDevice)
                ?? throw new InvalidOperationException("Selected microphone is unavailable");
            options.AudioOptions.AudioSources.Add(device);
        }
        output = new FileStream(capture.PartialPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        // Gain is supplied even with PCM preview disabled. Match native source IDs, not list order.
        options.AudioOptions.IsAudioPacketPreviewEnabled = false;
        audioPeaks.Configure(options.AudioOptions.AudioSources.FirstOrDefault(s => s is not CaptureAudioSource)?.ID,
            options.AudioOptions.AudioSources.FirstOrDefault(s => s is CaptureAudioSource)?.ID);
        await CameraStartup.StartAsync(capture.Camera,
            () => NativeRecorder.GetSystemVideoCaptureDevices().Select(d => d.DeviceName).ToArray(),
            camera =>
            {
                options.OverlayOptions = new OverLayOptions();
                if (camera is null) return;
                var layout = CameraLayout.Fit(fit.Width, fit.Height, camera.Size);
                options.OverlayOptions.Overlays.Add(new VideoCaptureOverlay(camera.DeviceId!)
                {
                    Size = new ScreenSize(layout.Width, layout.Height), Offset = new ScreenSize(layout.Margin, layout.Margin),
                    AnchorPoint = camera.Corner switch
                    {
                        CameraCorner.TopLeft => Anchor.TopLeft, CameraCorner.TopRight => Anchor.TopRight,
                        CameraCorner.BottomLeft => Anchor.BottomLeft, _ => Anchor.BottomRight
                    },
                    Stretch = StretchMode.Uniform
                });
            }, token => StartNativeAsync(options, token), ResetStartup, notices.Enqueue, ct);
        T("status Recording");
    }

    private async Task StartNativeAsync(RecorderOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var attempt = NativeRecorder.CreateRecorder(options);
        recorder = attempt;
        attempt.OnAudioPacketRecorded += (_, e) =>
        {
            if (!ReferenceEquals(recorder, attempt) || e.AudioData?.Sources is not { } sources) return;
            foreach (var source in sources) audioPeaks.Add(source.Id, source.Gain);
        };
        attempt.OnStatusChanged += (_, e) =>
        {
            lock (clockLock)
            {
                if (!ReferenceEquals(recorder, attempt)) return;
                audioPeaks.SetActive(e.Status == RecorderStatus.Recording);
                if (e.Status == RecorderStatus.Recording) { state = "Recording"; clock.Start(); recording.TrySetResult(); }
                if (e.Status == RecorderStatus.Paused) { state = "Paused"; clock.Stop(); paused.TrySetResult(); }
                if (e.Status == RecorderStatus.Finishing) { state = "Finalizing"; clock.Stop(); finishingStarted = Stopwatch.GetTimestamp(); }
            }
        };
        attempt.OnRecordingFailed += (_, e) =>
        {
            if (!ReferenceEquals(recorder, attempt)) return;
            failure = new IOException(e.Error);
            audioPeaks.SetActive(false);
            lock (clockLock) { clock.Stop(); state = "Failed"; }
            completion.TrySetException(failure); recording.TrySetException(failure); paused.TrySetException(failure);
        };
        attempt.OnRecordingComplete += (_, _) =>
        {
            if (!ReferenceEquals(recorder, attempt)) return;
            audioPeaks.SetActive(false);
            if (finishingStarted != 0) diagnostics?.Record("nativeFinishing", finishingStarted);
            if (!stopping) failure = new IOException("Capture ended before StopCapture; recovery retained");
            completion.TrySetResult();
        };
        attempt.Record(output!);
        await recording.Task.WaitAsync(ct);
    }

    private void ResetStartup()
    {
        var abandoned = recorder;
        recorder = null; // Ignore late callbacks from the abandoned attempt.
        audioPeaks.SetActive(false);
        abandoned?.Dispose();
        if (completion.Task.IsFaulted) _ = completion.Task.Exception;
        if (paused.Task.IsFaulted) _ = paused.Task.Exception;
        completion = NewSignal(); recording = NewSignal(); paused = NewSignal();
        lock (clockLock) { failure = null; state = "Idle"; clock.Reset(); finishingStarted = 0; }
        output!.SetLength(0); output.Position = 0;
    }

    public async Task PauseAsync(CancellationToken ct)
    {
        paused = NewSignal(); recorder!.Pause(); await paused.Task.WaitAsync(ct);
    }
    public async Task ResumeAsync(CancellationToken ct)
    {
        recording = NewSignal(); recorder!.Resume(); await recording.Task.WaitAsync(ct);
    }
    private async Task FinishCaptureAsync(CancellationToken ct)
    {
        audioPeaks.SetActive(false);
        if (recorder is null) return;
        EnsureDiagnostics();
        await diagnostics!.MeasureAsync("nativeFinalize", async () =>
        {
            if (!stopping)
            {
                stopping = true;
                lock (clockLock) clock.Stop();
                long start = Stopwatch.GetTimestamp();
                recorder.Stop();
                diagnostics.Record("nativeStopCall", start);
            }
            await completion.Task.WaitAsync(ct);
        });
        diagnostics.Measure("nativeDispose", () => { recorder.Dispose(); recorder = null; return true; });
        if (output is not null)
            await diagnostics.MeasureAsync("fileFlush", async () => { await output.FlushAsync(ct); await output.DisposeAsync(); output = null; });
    }
    public async Task<RecorderArtifact> StopAsync(CancellationToken ct)
    {
        await FinishCaptureAsync(ct);
        var result = await RecordingFinalizer.FinalizeAsync(request!, ct, diagnostics: diagnostics);
        foreach (var notice in result.Notices) notices.Enqueue(notice);
        state = "Ready";
        diagnostics!.Complete();
        return result.Artifact;
    }
    public async Task CancelAsync(CancellationToken ct)
    {
        await FinishCaptureAsync(ct);
        if (state != "Ready") state = "Cancelled";
    }
    public ValueTask DisposeAsync()
    {
        audioPeaks.SetActive(false);
        recorder?.Dispose(); output?.Dispose(); return ValueTask.CompletedTask;
    }

    private static void VerifySessionPaths(StartCaptureRequest request)
    {
        if (!Directory.Exists(request.SessionDirectory)) throw new DirectoryNotFoundException("Host must create the session directory");
        for (var dir = new DirectoryInfo(request.SessionDirectory); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Session path cannot traverse reparse points");
        if (File.Exists(request.PartialPath) || File.Exists(request.OutputPath)) throw new IOException("Output paths must be unused");
    }
    private static List<(string Device, PixelRect Bounds)> GetMonitors()
    {
        List<(string, PixelRect)> found = [];
        MonitorEnum callback = (IntPtr monitor, IntPtr dc, ref NativeRect bounds, IntPtr data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
            if (GetMonitorInfo(monitor, ref info))
                found.Add((info.Device, new(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top)));
            return true;
        };
        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return found;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size; public NativeRect Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    private delegate bool MonitorEnum(IntPtr monitor, IntPtr dc, ref NativeRect rect, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnum callback, IntPtr data);
}


