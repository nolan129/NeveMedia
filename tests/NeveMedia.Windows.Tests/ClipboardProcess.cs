using System.Text.Json;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

// This executable is also a test assembly. Child processes exercise the real Windows clipboard boundary.
public static class ClipboardProcess
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            await using var api = new NativeClipboardApi();
            switch (args.FirstOrDefault())
            {
                case "--clipboard-read":
                    var contents = await ClipboardTestAccess.ReadAsync(api);
                    Console.WriteLine(JsonSerializer.Serialize(contents));
                    return contents is null ? 2 : 0;
                case "--clipboard-publish":
                    var result = await new ClipboardShareService(api).PublishAsync(Packet(args[1], args[2]));
                    Console.WriteLine(JsonSerializer.Serialize(result));
                    return result.Status == ClipboardPublishStatus.Published ? 0 : 3;
                case "--clipboard-hold":
                    return await api.OnStaAsync(a =>
                    {
                        Console.WriteLine(a is null ? "busy" : "locked"); Console.Out.Flush();
                        if (a is null) return 2;
                        // A separate process holds the OS lock until the test releases its stdin.
                        Console.ReadLine(); return 0;
                    });
                default: return 64;
            }
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    internal static ClipboardPacket Packet(string path, string? marker = null)
    {
        var id = marker ?? EntityId.New();
        return new(id, EntityId.New(), 1, [path], id, ClipboardPacketState.Published,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1));
    }
}
