using System.IO.Pipes;
using System.Runtime.InteropServices;
using NeveMedia.Recorder.Protocol;
using NeveMedia.Recorder.Worker;

internal static class Program
{
    public static int Main(string[] args)
    {
        int hr = RoInitialize(1);
        try
        {
            Marshal.ThrowExceptionForHR(hr);
            if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("Recorder requires x64");
            if (args.Length != 4 || args[0] != "--pipe" || args[2] != "--token" ||
                string.IsNullOrWhiteSpace(args[1]) || args[3].Length != 64)
                throw new ArgumentException("Expected --pipe <name> --token <64-character token>");
            WorkerEventLoop.Run(() => RunAsync(args[1], args[3]));
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { if (hr >= 0) RoUninitialize(); }
    }

    private static async Task RunAsync(string pipeName, string token)
    {
        if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Cannot enable per-monitor DPI awareness");
        _ = Task.Run(ScreenRecorderBackend.WarmUp);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        using var connect = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await client.ConnectAsync(connect.Token);
        await using var pipe = new NdjsonConnection(client);
        var auth = await RecorderHandshake.ConnectAsync(pipe, token, connect.Token);
        await using var backend = new ScreenRecorderBackend();
        await new WorkerControlSession(pipe, backend, auth.SessionId).RunAsync(auth.CorrelationId, CancellationToken.None);
    }

    [DllImport("combase.dll")] private static extern int RoInitialize(uint type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}
