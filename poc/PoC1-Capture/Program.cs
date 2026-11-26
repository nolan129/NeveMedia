using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using ScreenRecorderLib;

internal static class Program
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object LogLock = new();

    public static int Main(string[] args)
    {
        int initialization = RoInitialize(1);
        try
        {
            Log(new { kind = "worker", pid = Environment.ProcessId, runtime = Environment.Version.ToString(),
                x64 = Environment.Is64BitProcess, session = Process.GetCurrentProcess().SessionId,
                winrtInitialization = $"0x{initialization:X8}" });
            Marshal.ThrowExceptionForHR(initialization);
            if (args.Contains("--diagnose"))
            {
                foreach (string className in new[] { "Windows.Foundation.Metadata.ApiInformation", "Windows.Graphics.Capture.GraphicsCaptureSession" })
                {
                    Marshal.ThrowExceptionForHR(WindowsCreateString(className, className.Length, out var hstring));
                    try
                    {
                        bool isCaptureSession = className.EndsWith("GraphicsCaptureSession", StringComparison.Ordinal);
                        // Interface IDs and vtable layout come from Windows SDK 10.0.26100.0 headers.
                        var iid = new Guid(isCaptureSession ? "2224A540-5974-49AA-B232-0882536F4CB5" : "AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
                        int hr = RoGetActivationFactory(hstring, ref iid, out var factory);
                        Log(new { kind = "winrt-factory", className, hresult = $"0x{hr:X8}" });
                        if (factory != IntPtr.Zero)
                        {
                            try
                            {
                                if (hr >= 0 && isCaptureSession)
                                {
                                    var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 6 * IntPtr.Size);
                                    var isSupported = Marshal.GetDelegateForFunctionPointer<CaptureIsSupported>(method);
                                    int supportedHr = isSupported(factory, out byte supported);
                                    Log(new { kind = "wgc-supported", hresult = $"0x{supportedHr:X8}", supported = supported != 0 });
                                }
                            }
                            finally { Marshal.Release(factory); }
                        }
                    }
                    finally { WindowsDeleteString(hstring); }
                }
                var desktop = OpenInputDesktop(0, false, 1); // DESKTOP_READOBJECTS
                int error = desktop == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                Log(new { kind = "input-desktop", available = desktop != IntPtr.Zero, win32Error = error });
                if (desktop != IntPtr.Zero) CloseDesktop(desktop);
                return 0;
            }
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally { if (initialization >= 0) RoUninitialize(); }
    }

    // Keep native assembly loading inside Main's exception boundary.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        if (args.Contains("--inspect"))
        {
            var assembly = typeof(Recorder).Assembly;
            foreach (var type in assembly.GetExportedTypes().Where(t => t.Namespace == "ScreenRecorderLib"))
            {
                Console.WriteLine(type.FullName);
                foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance |
                    BindingFlags.Static | BindingFlags.DeclaredOnly))
                    Console.WriteLine("  " + member);
            }
            return 0;
        }
        if (args.Length == 0 || args.Contains("--help"))
        {
            Console.WriteLine("--list | --inspect | --out FILE [--seconds 10] [--pause-at 5 --pause-seconds 3] " +
                "[--fragmented] [--rect x,y,width,height | --window HWND] [--border] [--no-audio] [--no-mic]");
            return 0;
        }
        if (args.Contains("--list"))
        {
            foreach (var display in Recorder.GetDisplays()) Log(new { kind = "display", display.DeviceName });
            var windows = Recorder.GetWindows();
            Log(new { kind = "window-count", count = windows.Count });
            foreach (var window in windows) Log(new { kind = "window", handle = window.Handle.ToInt64(), window.Title, window.Pid });
            foreach (var device in Recorder.GetSystemAudioLoopbackDevices()) Log(new { kind = "loopback", device.IsDefaultDevice, device.FriendlyName });
            foreach (var device in Recorder.GetSystemAudioCaptureDevices()) Log(new { kind = "mic", device.IsDefaultDevice, device.FriendlyName });
            return 0;
        }

        string? Value(string key)
        {
            int index = Array.IndexOf(args, key);
            if (index < 0) return null;
            if (index + 1 >= args.Length) throw new ArgumentException($"Missing value for {key}");
            return args[index + 1];
        }
        double Number(string key, double fallback) => Value(key) is { } value
            ? double.Parse(value, CultureInfo.InvariantCulture) : fallback;
        var output = Path.GetFullPath(Value("--out") ?? throw new ArgumentException("--out is required"));
        if (File.Exists(output)) throw new IOException("Refusing to overwrite an existing recording: " + output);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        double seconds = Number("--seconds", 10);
        double pauseAt = Number("--pause-at", -1);
        double pauseSeconds = Number("--pause-seconds", 3);
        if (!double.IsFinite(seconds) || !double.IsFinite(pauseAt) || !double.IsFinite(pauseSeconds) ||
            seconds <= 0 || pauseSeconds < 0 || (pauseAt >= 0 && pauseAt >= seconds))
            throw new ArgumentException("Invalid recording/pause duration");
        if (Value("--rect") != null && Value("--window") != null)
            throw new ArgumentException("Select either --rect or --window");

        bool border = args.Contains("--border");
        RecordingSourceBase source;
        if (Value("--window") is { } handleText)
        {
            long handle = handleText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToInt64(handleText[2..], 16) : long.Parse(handleText, CultureInfo.InvariantCulture);
            source = new WindowRecordingSource(new IntPtr(handle)) { IsBorderRequired = border };
        }
        else
        {
            var display = DisplayRecordingSource.MainMonitor ?? throw new InvalidOperationException("No main monitor available");
            source = new DisplayRecordingSource(display)
            {
                RecorderApi = RecorderApi.WindowsGraphicsCapture,
                IsBorderRequired = border
            };
        }
        var options = new RecorderOptions
        {
            SourceOptions = new SourceOptions { RecordingSources = new List<RecordingSourceBase> { source } },
            OutputOptions = new OutputOptions { RecorderMode = RecorderMode.Video },
            VideoEncoderOptions = new VideoEncoderOptions
            {
                Encoder = new H264VideoEncoder { BitrateMode = H264BitrateControlMode.CBR, EncoderProfile = H264Profile.Main },
                Bitrate = 3_000_000, Framerate = 30, IsFixedFramerate = true,
                IsHardwareEncodingEnabled = true, IsFragmentedMp4Enabled = args.Contains("--fragmented")
            },
            AudioOptions = new AudioOptions { IsAudioEnabled = !args.Contains("--no-audio"),
                Bitrate = AudioBitrate.bitrate_96kbps, Channels = AudioChannels.Stereo },
            LogOptions = new LogOptions { IsLogEnabled = true, LogFilePath = output + ".native.log", LogSeverityLevel = LogLevel.Debug }
        };
        if (Value("--rect") is { } rectText)
        {
            var rect = rectText.Split(',').Select(int.Parse).ToArray();
            if (rect.Length != 4 || rect[0] < 0 || rect[1] < 0 || rect[2] <= 0 || rect[3] <= 0)
                throw new ArgumentException("--rect expects nonnegative x,y and positive width,height");
            options.OutputOptions.SourceRect = new ScreenRect { Left = rect[0], Top = rect[1], Right = checked(rect[0] + rect[2]), Bottom = checked(rect[1] + rect[3]) };
        }
        if (options.AudioOptions.IsAudioEnabled == true)
        {
            var loopback = Recorder.GetSystemAudioLoopbackDevices().FirstOrDefault(d => d.IsDefaultDevice)
                ?? throw new InvalidOperationException("No default system audio output device");
            options.AudioOptions.AudioSources.Add(loopback);
            var mic = Recorder.GetSystemAudioCaptureDevices().FirstOrDefault(d => d.IsDefaultDevice);
            if (mic != null && !args.Contains("--no-mic")) options.AudioOptions.AudioSources.Add(mic);
            Log(new { kind = "audio", loopback = loopback.FriendlyName, mic = mic?.FriendlyName, micEnabled = mic != null && !args.Contains("--no-mic") });
        }

        using var recording = new ManualResetEventSlim();
        using var paused = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        using var recorder = Recorder.CreateRecorder(options);
        string? failure = null;
        recorder.OnStatusChanged += (_, e) =>
        {
            Log(new { kind = "status", status = e.Status.ToString() });
            if (e.Status == RecorderStatus.Recording) { paused.Reset(); recording.Set(); }
            if (e.Status == RecorderStatus.Paused) { recording.Reset(); paused.Set(); }
        };
        recorder.OnRecordingFailed += (_, e) => { failure = e.Error; Log(new { kind = "error", e.Error }); completed.Set(); recording.Set(); paused.Set(); };
        recorder.OnRecordingComplete += (_, e) => { Log(new { kind = "complete", e.FilePath }); completed.Set(); };
        Log(new { kind = "config", output, seconds, pauseAt, pauseSeconds, fragmented = args.Contains("--fragmented"), borderRequired = border });
        recorder.Record(output);
        if (!recording.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Recording start timed out");
        if (failure != null) throw new InvalidOperationException(failure);
        var active = Stopwatch.StartNew();
        double pauseMeasured = 0;
        var workingSets = new List<long>();
        bool didPause = false;
        while (active.Elapsed.TotalSeconds < seconds)
        {
            if (completed.IsSet) throw new InvalidOperationException(failure ?? "Recording ended early");
            if (!didPause && pauseAt >= 0 && active.Elapsed.TotalSeconds >= pauseAt)
            {
                recorder.Pause();
                if (!paused.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Pause timed out");
                active.Stop();
                var pauseClock = Stopwatch.StartNew();
                if (completed.Wait(TimeSpan.FromSeconds(pauseSeconds))) throw new InvalidOperationException(failure ?? "Ended during pause");
                recorder.Resume();
                if (!recording.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Resume timed out");
                pauseMeasured = pauseClock.Elapsed.TotalSeconds;
                active.Start();
                didPause = true;
                Log(new { kind = "pause-span", seconds = pauseMeasured });
            }
            using var process = Process.GetCurrentProcess();
            long bytes = process.WorkingSet64;
            workingSets.Add(bytes);
            Log(new { kind = "ram", activeSeconds = active.Elapsed.TotalSeconds, workingSetBytes = bytes });
            Thread.Sleep(250);
        }
        active.Stop();
        recorder.Stop();
        if (!completed.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Finalization timed out");
        if (failure != null) throw new InvalidOperationException(failure);
        Log(new { kind = "result", activeSeconds = active.Elapsed.TotalSeconds, pauseSeconds = pauseMeasured,
            workingSetMeanBytes = workingSets.Average(), workingSetMaxBytes = workingSets.Max(), fileBytes = new FileInfo(output).Length });
        return 0;
    }

    private static void Log(object message)
    {
        lock (LogLock) Console.WriteLine(JsonSerializer.Serialize(new { monotonicSeconds = Clock.Elapsed.TotalSeconds, data = message }));
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(uint type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, int length, out IntPtr handle);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr handle);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseDesktop(IntPtr desktop);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CaptureIsSupported(IntPtr instance, out byte result);
}
