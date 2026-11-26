using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using NeveMedia.PoC3;

namespace NeveMedia.PoC3.Probe;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0) throw new ArgumentException("Commands: read | diagnose | test-publish <mp4> <id> | test-lock | test-foreign <text|files|marked> [id] [paths...]");
            if (args[0].StartsWith("test-", StringComparison.Ordinal))
                Console.Error.WriteLine("WARNING: clipboard tests overwrite the current Windows clipboard.");
            switch (args[0])
            {
                case "read":
                    Print(ClipboardInspector.ReadAsync().GetAwaiter().GetResult());
                    return 0;
                case "diagnose":
                    for (var attempt = 1; attempt <= 5; attempt++)
                    {
                        var opened = OpenClipboard(0);
                        var error = opened ? 0 : Marshal.GetLastWin32Error();
                        Print(new { Attempt = attempt, Opened = opened, Win32Error = error,
                            LockWindow = GetOpenClipboardWindow().ToInt64(), Process.GetCurrentProcess().SessionId });
                        if (opened) { CloseClipboard(); return 0; }
                        Task.Delay(100 * attempt).GetAwaiter().GetResult();
                    }
                    return 2;
                case "test-publish":
                    return PublishAsync(args[1], Guid.Parse(args[2])).GetAwaiter().GetResult();
                case "test-lock":
                    using (var window = new HwndSource(new HwndSourceParameters("PoC3 lock test")
                        { ParentWindow = new nint(-3), Width = 1, Height = 1, WindowStyle = 0 }))
                    {
                        if (!OpenClipboard(window.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
                        try
                        {
                            Console.WriteLine("LOCKED");
                            // Watchdog releases the test lock even if the parent forgets to send a line.
                            Console.In.ReadLineAsync().Wait(TimeSpan.FromSeconds(15));
                        }
                        finally { CloseClipboard(); }
                    }
                    return 0;
                case "test-foreign":
                    var data = new DataObject();
                    if (args[1] == "text") data.SetText("PoC3 foreign clipboard sentinel");
                    else
                    {
                        var start = args[1] == "marked" ? 3 : 2;
                        data.SetData(DataFormats.FileDrop, args[start..]);
                        if (args[1] == "marked")
                            data.SetData(ClipboardFormats.Marker, new MemoryStream(Guid.Parse(args[2]).ToByteArray()), false);
                    }
                    // Test setup only. Production publish uses explicit OLE calls with bounded retries.
                    System.Windows.Clipboard.SetDataObject(data, true);
                    Print(new { Status = "ForeignPublished" });
                    return 0;
                default: throw new ArgumentException("Unknown command.");
            }
        }
        catch (Exception error)
        {
            Print(new { Status = "Error", Type = error.GetType().Name, error.Message, error.HResult });
            return 1;
        }
    }

    private static async Task<int> PublishAsync(string path, Guid id)
    {
        var packet = ClipboardPacket.Create(path, id);
        await using var service = await ClipboardService.StartAsync();
        var clock = Stopwatch.StartNew();
        var result = await service.PublishAsync(packet);
        var totalMs = clock.Elapsed.TotalMilliseconds;
        await Task.Delay(100);
        Print(new { ProcessId = Environment.ProcessId, FileBytes = new FileInfo(path).Length,
            Publish = result, TotalPublishMs = totalMs, service.UpdateCount, service.LastSequence,
            Worker = await service.ReadStatusAsync() });
        return result.Status == "Published" ? 0 : 3;
    }

    private static void Print<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value));

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetOpenClipboardWindow();
}
