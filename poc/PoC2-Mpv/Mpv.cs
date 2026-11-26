using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PoC2;

// All calls are confined to the WPF dispatcher, including disposal.
sealed class Mpv : IDisposable
{
    sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Handle() : base(true) { SetHandle(Native.mpv_create()); }
        protected override bool ReleaseHandle() { Native.mpv_terminate_destroy(handle); return true; }
    }

    readonly Handle handle = new();
    public Mpv(nint window, string log)
    {
        try
        {
            if (handle.IsInvalid) throw new InvalidOperationException("mpv_create failed");
            Option("config", "no");
            Option("terminal", "no");
            Option("input-default-bindings", "no");
            Option("input-vo-keyboard", "no");
            Option("osc", "no");
            Option("wid", window.ToInt64().ToString(CultureInfo.InvariantCulture));
            Option("vo", "gpu");
            Option("gpu-api", "d3d11");
            Option("hwdec", "auto-safe");
            Option("idle", "yes");
            Option("keep-open", "yes");
            Option("log-file", log);
            Check(Native.mpv_initialize(handle));
        }
        catch { handle.Dispose(); throw; }
    }
    void Option(string name, string value) => Check(Native.mpv_set_option_string(handle, name, value));
    public void Set(string name, string value) => Check(Native.mpv_set_property_string(handle, name, value));
    public string? Get(string name)
    {
        nint value = Native.mpv_get_property_string(handle, name);
        if (value == 0) return null;
        try { return Marshal.PtrToStringUTF8(value); }
        finally { Native.mpv_free(value); }
    }
    public double Number(string name) => double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN;
    public void Command(params string[] args)
    {
        var strings = new nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) strings[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            Check(Native.mpv_command(handle, strings));
        }
        finally { foreach (var p in strings) if (p != 0) Marshal.FreeCoTaskMem(p); }
    }
    public List<Track> Tracks()
    {
        var result = new List<Track>();
        int count = (int)(double.IsNaN(Number("track-list/count")) ? 0 : Number("track-list/count"));
        for (int i = 0; i < count; i++)
            result.Add(new(Get($"track-list/{i}/type") ?? "?", Get($"track-list/{i}/id") ?? "?",
                Get($"track-list/{i}/title") ?? "", Get($"track-list/{i}/lang") ?? ""));
        return result;
    }
    public void DrainEvents()
    {
        // No worker callbacks or use-after-free races; drain to avoid event queue overflow.
        for (int i = 0; i < 256; i++)
            if (Marshal.ReadInt32(Native.mpv_wait_event(handle, 0)) == 0) break;
    }
    public void Dispose() => handle.Dispose();
    static void Check(int code)
    {
        if (code < 0) throw new InvalidOperationException($"mpv {code}: {Marshal.PtrToStringUTF8(Native.mpv_error_string(code))}");
    }
    static class Native
    {
        const string Dll = "libmpv-2.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_create();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_initialize(Handle h);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void mpv_terminate_destroy(nint h);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_set_option_string(Handle h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_set_property_string(Handle h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_get_property_string(Handle h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_command(Handle h, [In] nint[] args);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_wait_event(Handle h, double timeout);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void mpv_free(nint p);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_error_string(int code);
    }
}
sealed record Track(string Type, string Id, string Title, string Language)
{
    public override string ToString() => $"{Type} #{Id} {Title} {Language}";
}
