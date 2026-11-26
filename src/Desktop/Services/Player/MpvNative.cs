using System.Runtime.InteropServices;

namespace NeveMedia.Desktop.Services.Player;

internal static class MpvNative
{
    private const string Dll = "libmpv-2.dll";
    [StructLayout(LayoutKind.Sequential)] internal struct Event { public int Id, Error; public ulong UserData; public nint Data; }
    [StructLayout(LayoutKind.Sequential)] internal struct EndFile { public int Reason, Error; }
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_create();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_initialize(nint h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void mpv_terminate_destroy(nint h);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_set_option_string(nint h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_set_property_string(nint h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_get_property_string(nint h, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_observe_property(nint h, ulong data, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int mpv_command(nint h, [In] nint[] args);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_wait_event(nint h, double timeout);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void mpv_free(nint p);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint mpv_error_string(int code);
}
