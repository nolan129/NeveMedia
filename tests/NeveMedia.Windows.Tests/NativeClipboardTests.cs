using System.Diagnostics;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

[CollectionDefinition("RealClipboard", DisableParallelization = true)]
public sealed class RealClipboardCollection;
public sealed class RealClipboardFactAttribute : FactAttribute
{
    public RealClipboardFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("NEVEMEDIA_REAL_CLIPBOARD") == "0")
            Skip = "Claude cần chạy bộ test clipboard thật (bỏ NEVEMEDIA_REAL_CLIPBOARD=0).";
    }
}
[Collection("RealClipboard")]
public sealed class NativeClipboardTests
{
    [RealClipboardFact]
    public async Task PublishReadBackFromAnotherProcessHasAllSixFormatsAndOneUnicodeFile()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        await using var api = new NativeClipboardApi(); var packet = ClipboardProcess.Packet(a.Path);
        Assert.Equal(ClipboardPublishStatus.Published, (await new ClipboardShareService(api).PublishAsync(packet)).Status);
        var read = await RunChild("--clipboard-read");
        var contents = JsonSerializer.Deserialize<ClipboardContents>(read)!;
        Assert.Equal([a.Path], contents.Paths); Assert.Equal(packet.Marker, contents.Marker);
        Assert.Equal(1u, contents.PreferredDropEffect); Assert.Equal(0u, contents.History);
        Assert.Equal(0u, contents.Cloud); Assert.True(contents.Exclude);
        await new ClipboardState(api).PrepareForDeletionAsync([a.Path], [packet]);
    }
    [RealClipboardFact]
    public async Task ImmediateFileClipboardSurvivesPublisherProcessExit()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync(); var packet = ClipboardProcess.Packet(a.Path);
        await RunChild("--clipboard-publish", a.Path, packet.Marker);
        await using var api = new NativeClipboardApi();
        var contents = await api.OnStaAsync(access => access!.Read());
        Assert.Equal([a.Path], contents.Paths); Assert.Equal(packet.Marker, contents.Marker);
        await new ClipboardState(api).PrepareForDeletionAsync([a.Path], [packet]);
    }
    [RealClipboardFact]
    public async Task RevokeOwnDoesNotClearDifferentPacket()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        await using var api = new NativeClipboardApi(); var packet = ClipboardProcess.Packet(a.Path);
        await new ClipboardShareService(api).PublishAsync(packet);
        var state = new ClipboardState(api);
        Assert.Equal(ClipboardCleanupResult.ForeignReference,
            await state.PrepareForDeletionAsync([a.Path], [ClipboardProcess.Packet(a.Path)]));
        Assert.Equal(ClipboardCleanupResult.AppPacketRevoked, await state.PrepareForDeletionAsync([a.Path], [packet]));
        Assert.Empty((await api.OnStaAsync(access => access!.Read())).Paths);
    }
    [RealClipboardFact]
    public async Task OtherProcessHoldingClipboardMakesPublishAndRevokeBusy()
    {
        using var f = new SharingFixture(); var a = await f.AddAsync();
        using var child = StartChild("--clipboard-hold");
        try
        {
            Assert.Equal("locked", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            await using var api = new NativeClipboardApi();
            var packet = ClipboardProcess.Packet(a.Path);
            var result = await new ClipboardShareService(api).PublishAsync(packet);
            Assert.Equal(ClipboardPublishStatus.Busy, result.Status); Assert.Equal(5, result.Attempts);
            Assert.Equal(ClipboardCleanupResult.Busy,
                await new ClipboardState(api).PrepareForDeletionAsync([a.Path], [packet]));
        }
        finally
        {
            await child.StandardInput.WriteLineAsync(); await child.StandardInput.FlushAsync();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
    private static Process StartChild(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(ClipboardProcess).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }
    private static async Task<string> RunChild(params string[] args)
    {
        using var child = StartChild(args);
        var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(child.ExitCode == 0, await error); return await output;
    }
}
