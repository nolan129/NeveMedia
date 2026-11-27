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
        await using var f = new SharingFixture(); var a = await f.AddAsync();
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
        await using var f = new SharingFixture(); var a = await f.AddAsync(); var packet = ClipboardProcess.Packet(a.Path);
        var published = JsonSerializer.Deserialize<ClipboardPublishResult>(await RunChild("--clipboard-publish", a.Path, packet.Marker));
        Assert.NotNull(published);
        Assert.Equal(ClipboardPublishStatus.Published, published.Status);
        await using var api = new NativeClipboardApi();
        var contents = await ClipboardTestAccess.ReadAsync(api);
        Assert.Equal([a.Path], contents.Paths); Assert.Equal(packet.Marker, contents.Marker);
        await new ClipboardState(api).PrepareForDeletionAsync([a.Path], [packet]);
    }
    [RealClipboardFact]
    public async Task RevokeOwnDoesNotClearDifferentPacket()
    {
        await using var f = new SharingFixture(); var a = await f.AddAsync();
        await using var api = new NativeClipboardApi(); var packet = ClipboardProcess.Packet(a.Path);
        await new ClipboardShareService(api).PublishAsync(packet);
        var state = new ClipboardState(api);
        Assert.Equal(ClipboardCleanupResult.ForeignReference,
            await state.PrepareForDeletionAsync([a.Path], [ClipboardProcess.Packet(a.Path)]));
        Assert.Equal(ClipboardCleanupResult.AppPacketRevoked, await state.PrepareForDeletionAsync([a.Path], [packet]));
        Assert.Empty((await ClipboardTestAccess.ReadAsync(api)).Paths);
    }
    [RealClipboardFact]
    public async Task OtherProcessHoldingClipboardMakesPublishAndRevokeBusy()
    {
        await using var f = new SharingFixture(); var a = await f.AddAsync();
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
    [RealClipboardFact]
    public async Task ReadRetriesAfterConfirmedContentionWithoutLosingPublishedContents()
    {
        await using var f = new SharingFixture(); var a = await f.AddAsync();
        await using var api = new NativeClipboardApi(); var packet = ClipboardProcess.Packet(a.Path);
        Assert.Equal(ClipboardPublishStatus.Published, (await new ClipboardShareService(api).PublishAsync(packet)).Status);
        using var child = StartChild("--clipboard-hold");
        var released = false;
        try
        {
            Assert.Equal("locked", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            var contents = await ClipboardTestAccess.ReadAsync(api, async (delay, ct) =>
            {
                if (!released)
                {
                    await child.StandardInput.WriteLineAsync();
                    await child.StandardInput.FlushAsync();
                    await child.WaitForExitAsync(ct);
                    released = true;
                }
                else await Task.Delay(delay, ct);
            });
            Assert.True(released, "The read must observe the lock before retrying.");
            Assert.Equal([a.Path], contents.Paths);
            Assert.Equal(packet.Marker, contents.Marker);
        }
        finally
        {
            if (!released)
            {
                await child.StandardInput.WriteLineAsync();
                await child.StandardInput.FlushAsync();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            await new ClipboardState(api).PrepareForDeletionAsync([a.Path], [packet]);
        }
    }
    private static Process StartChild(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(ClipboardProcess).Assembly.Location);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("Could not start the clipboard test process.");
    }
    private static async Task<string> RunChild(params string[] args)
    {
        using var child = StartChild(args);
        var output = child.StandardOutput.ReadToEndAsync(); var error = child.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            var streams = await Task.WhenAll(output, error).WaitAsync(timeout.Token);
            Assert.True(child.ExitCode == 0, $"Child exit={child.ExitCode}; stdout={streams[0]}; stderr={streams[1]}");
            return streams[0];
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }
}
