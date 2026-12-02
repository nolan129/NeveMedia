using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Installed and disposed on the input dispatcher. The callback never captures, stitches, or consumes input.</summary>
internal sealed class ScrollMouseHook : IDisposable
{
    private readonly CaptureNative.LowLevelMouseCallback callback;
    private nint handle;
    internal long LastWheel { get; private set; }
    internal ScrollMouseHook(PixelRect region)
    {
        callback = (code, message, data) =>
        {
            if (code >= 0 && message == 0x020A)
            {
                var point = Marshal.PtrToStructure<CaptureNative.MouseHookData>(data).Point;
                if (CaptureGeometry.Contains(region, new(point.X, point.Y))) LastWheel = Stopwatch.GetTimestamp();
            }
            return CaptureNative.CallNextHookEx(handle, code, message, data);
        };
        handle = CaptureNative.SetWindowsHookExW(14, callback, CaptureNative.GetModuleHandleW(null), 0);
        if (handle == 0) throw CaptureNative.Error("SetWindowsHookEx(WH_MOUSE_LL)");
    }
    public void Dispose()
    {
        if (handle == 0) return;
        // Keep the delegate rooted until native code has stopped calling it.
        if (!CaptureNative.UnhookWindowsHookEx(handle)) Trace.WriteLine(CaptureNative.Error("UnhookWindowsHookEx"));
        handle = 0; GC.KeepAlive(callback);
    }
}
