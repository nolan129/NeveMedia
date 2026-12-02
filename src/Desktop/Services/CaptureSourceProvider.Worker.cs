using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Infrastructure.Media;

namespace NeveMedia.Desktop.Services;

public sealed record CaptureAudioDevice(string Id, string Label);

/// <summary>Worker supplies supported sources; Win32 supplies current physical bounds and DPI.</summary>
public sealed class WorkerCaptureSourceProvider : ICaptureSourceProvider
{
    private readonly SemaphoreSlim refresh = new(1);
    private string[] monitors = [];
    private HashSet<long> windows = [];
    public IReadOnlyList<CaptureAudioDevice> SystemDevices { get; private set; } = [];
    public IReadOnlyList<CaptureAudioDevice> MicrophoneDevices { get; private set; } = [];
    private IReadOnlyList<CaptureCameraDevice> cameras = [];
    public IReadOnlyList<CaptureCameraDevice> GetCameras() => cameras;
    public IReadOnlyList<CaptureAudioApplication> Applications { get; private set; } = [];
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await refresh.WaitAsync(ct);
        try
        {
            await using var host = new RecorderProcessHost(new(RecordingController.WorkerPath));
            var response = await host.ProbeSourcesAsync(Guid.NewGuid().ToString(), ct).ConfigureAwait(false);
            var sources = response.Payload.GetProperty("sources");
            var newMonitors = sources.GetProperty("monitors").EnumerateArray().Select(m => m.GetProperty("deviceName").GetString()!).ToArray();
            var newWindows = sources.GetProperty("windows").EnumerateArray().Select(w => w.GetProperty("windowHandle").GetInt64()).ToHashSet();
            var system = Devices(sources.GetProperty("systemDevices"));
            var microphones = Devices(sources.GetProperty("microphoneDevices"));
            var newCameras = sources.TryGetProperty("cameraDevices", out var cameraDevices)
                ? cameraDevices.EnumerateArray().Select(d => new CaptureCameraDevice(d.GetProperty("deviceId").GetString()!,
                    d.GetProperty("friendlyName").GetString()!)).ToArray() : [];
            var applications = ApplicationSourceInventory.FromProbe(sources.GetProperty("windows"), Environment.ProcessId);
            monitors = newMonitors; windows = newWindows; SystemDevices = system; MicrophoneDevices = microphones; Applications = applications;
            cameras = newCameras;
        }
        finally { refresh.Release(); }
    }
    private static CaptureAudioDevice[] Devices(JsonElement array) => array.EnumerateArray()
        .Select(d => new CaptureAudioDevice(d.GetProperty("deviceId").GetString()!, d.GetProperty("friendlyName").GetString()!)).ToArray();
    public IReadOnlyList<CaptureSource> GetScreens()
    {
        List<CaptureSource> result = [];
        MonitorCallback callback = (nint monitor, nint dc, ref Rect rectangle, nint data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
            if (!GetMonitorInfo(monitor, ref info) || !monitors.Contains(info.Device, StringComparer.OrdinalIgnoreCase)) return true;
            uint dpi = 96;
            if (GetDpiForMonitor(monitor, 0, out uint x, out _) == 0) dpi = x;
            var bounds = info.Bounds;
            var dimensions = new PixelRect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            result.Add(new(SourceId(info.Device), $"{info.Device} · {dimensions.Width} × {dimensions.Height} · {dpi} DPI",
                CaptureKind.Screen, dimensions, dpi, info.Device));
            return true;
        };
        if (!EnumDisplayMonitors(0, 0, callback, 0)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return result;
    }
    public IReadOnlyList<CaptureSource> GetWindows() => new WindowsCaptureSourceProvider().GetWindows()
        .Where(w => long.TryParse(w.NativeTarget, out long handle) && windows.Contains(handle)).ToArray();
    private static string SourceId(string key) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString();
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo { public int Size; public Rect Bounds, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    private delegate bool MonitorCallback(nint monitor, nint dc, ref Rect rectangle, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
}
