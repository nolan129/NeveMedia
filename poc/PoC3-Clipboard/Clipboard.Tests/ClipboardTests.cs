using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NeveMedia.PoC3;
using Xunit;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NeveMedia.PoC3.Tests;

public sealed class ClipboardTests(ITestOutputHelper output)
{
    private static readonly string Root = FindRoot();
    private static readonly string Configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.Name;
    private static readonly string Probe = Path.Combine(Root, "Clipboard.Probe", "bin", Configuration, "net10.0-windows", "Clipboard.Probe.exe");

    [Fact]
    public async Task OwnPacketIsRevokedUnderOneOpen()
    {
        var packet = NewFile();
        await using var service = await ClipboardService.StartAsync();
        Assert.Equal("Published", (await service.PublishAsync(packet)).Status);
        var before = await ClipboardInspector.ReadAsync();
        Assert.Equal(packet.Id.ToString("D"), before.PacketId);
        Assert.Equal(new[] { packet.FilePath }, before.Files);
        var result = await service.RevokeAsync(packet);
        Assert.Equal(new RevokeResult("Revoked", 1, 0), result);
        var after = await ClipboardInspector.ReadAsync();
        Assert.Empty(after.Files);
        Assert.Null(after.PacketId);
        output.WriteLine(JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("other-file")]
    [InlineData("same-file-no-marker")]
    [InlineData("same-file-other-marker")]
    [InlineData("mixed-list-same-marker")]
    [InlineData("different-file-same-marker")]
    public async Task ForeignClipboardIsNeverChanged(string kind)
    {
        var packet = NewFile();
        var other = NewFile();
        string[] args = kind switch
        {
            "text" => ["test-foreign", "text"],
            "other-file" => ["test-foreign", "files", other.FilePath],
            "same-file-no-marker" => ["test-foreign", "files", packet.FilePath],
            "same-file-other-marker" => ["test-foreign", "marked", Guid.NewGuid().ToString(), packet.FilePath],
            "mixed-list-same-marker" => ["test-foreign", "marked", packet.Id.ToString(), packet.FilePath, other.FilePath],
            _ => ["test-foreign", "marked", packet.Id.ToString(), other.FilePath]
        };
        await RunProbe(args);
        var before = await ClipboardInspector.ReadAsync();
        await using var service = await ClipboardService.StartAsync();
        var result = await service.RevokeAsync(packet);
        var after = await ClipboardInspector.ReadAsync();
        Assert.Equal(new RevokeResult("Foreign", 1, 0), result);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
        output.WriteLine($"{kind}: sequence unchanged ({after.Sequence}); {result}");
    }

    [Fact]
    public async Task BusyRevokeDefersAndBusyPublishRetriesWithoutBlockingDispatcher()
    {
        var packet = NewFile();
        await using var service = await ClipboardService.StartAsync();
        Assert.Equal("Published", (await service.PublishAsync(packet)).Status);
        var before = await ClipboardInspector.ReadAsync();
        using var holder = StartProbe("test-lock");
        try
        {
            Assert.Equal("LOCKED", await holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            var revoke = await service.RevokeAsync(packet);
            Assert.Equal("Busy", revoke.Status);
            Assert.Equal(1, revoke.OpenAttempts);
            var clock = Stopwatch.StartNew();
            var pendingPublish = service.PublishAsync(packet);
            await Task.Delay(20);
            var heartbeat = await service.ReadStatusAsync().WaitAsync(TimeSpan.FromMilliseconds(300));
            Assert.Equal("STA", heartbeat.Apartment);
            Assert.False(pendingPublish.IsCompleted);
            var publish = await pendingPublish;
            Assert.Equal("Busy", publish.Status);
            Assert.Equal(5, publish.Attempts);
            Assert.True(clock.Elapsed.TotalMilliseconds < 1500, $"Busy publish: {clock.Elapsed.TotalMilliseconds:F2} ms");
            output.WriteLine(JsonSerializer.Serialize(new { Revoke = revoke, Publish = publish }));
        }
        finally
        {
            await holder.StandardInput.WriteLineAsync("release");
            await holder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(0, holder.ExitCode);
        var after = await ClipboardInspector.ReadAsync();
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
    }

    [Fact]
    public async Task File200MiBSurvivesPublisherExitAndListenerOnlyReportsStatus()
    {
        var packet = NewFile(200L * 1024 * 1024);
        var reports = new List<JsonElement>();
        await using var listener = await ClipboardService.StartAsync();
        for (var iteration = 0; iteration < 5; iteration++)
        {
            using var report = JsonDocument.Parse(await RunProbe("test-publish", packet.FilePath, packet.Id.ToString()));
            var root = report.RootElement.Clone();
            reports.Add(root);
            var publish = root.GetProperty("Publish");
            Assert.Equal("Published", publish.GetProperty("Status").GetString());
            Assert.Equal(1, publish.GetProperty("Attempts").GetInt32());
            Assert.True(root.GetProperty("TotalPublishMs").GetDouble() < 500, root.ToString());
            Assert.Equal(200L * 1024 * 1024, root.GetProperty("FileBytes").GetInt64());
            Assert.True(root.GetProperty("UpdateCount").GetInt64() > 0);
            Assert.Equal("STA", root.GetProperty("Worker").GetProperty("Apartment").GetString());
            // RunProbe waits for full exit before starting an independent native reader.
            using var read = JsonDocument.Parse(await RunProbe("read"));
            var snapshot = read.RootElement.Deserialize<ClipboardSnapshot>()!;
            Assert.Equal(new[] { packet.FilePath }, snapshot.Files);
            Assert.Equal(packet.Id.ToString("D"), snapshot.PacketId);
            Assert.Equal(1u, snapshot.DropEffect);
            Assert.Equal(0u, snapshot.History);
            Assert.Equal(0u, snapshot.Cloud);
            Assert.True(snapshot.Excluded);
            Assert.Contains("CF_HDROP", snapshot.Formats);
            Assert.Contains(ClipboardFormats.Marker, snapshot.Formats);
            Assert.DoesNotContain("CF_1", snapshot.Formats); // CF_TEXT
            Assert.DoesNotContain("CF_13", snapshot.Formats); // CF_UNICODETEXT
            var sequence = snapshot.Sequence;
            await Task.Delay(100);
            Assert.Equal(sequence, (await ClipboardInspector.ReadAsync()).Sequence);
            output.WriteLine($"Run {iteration + 1}: {root}");
            output.WriteLine($"Read after exit: {read.RootElement}");
        }
        Assert.True(listener.UpdateCount >= 5);
        var evidence = Path.Combine(Root, "artifacts", "publish-200MiB.json");
        await File.WriteAllTextAsync(evidence, JsonSerializer.Serialize(new
        {
            Packet = packet, FileBytes = new FileInfo(packet.FilePath).Length,
            Reports = reports, ListenerUpdates = listener.UpdateCount, listener.LastSequence,
            Snapshot = await ClipboardInspector.ReadAsync()
        }, new JsonSerializerOptions { WriteIndented = true }));
        output.WriteLine($"Evidence: {evidence}");
        // Keep the source: a clipboard path is useful only while its file exists.
    }

    private static ClipboardPacket NewFile(long length = 1024)
    {
        var directory = Path.Combine(Root, "artifacts", "files");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.mp4");
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) file.SetLength(length);
        return ClipboardPacket.Create(path);
    }

    private static Process StartProbe(params string[] args)
    {
        var info = new ProcessStartInfo(Probe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start probe.");
    }

    private async Task<string> RunProbe(params string[] args)
    {
        using var process = StartProbe(args);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        var result = await stdout;
        var error = await stderr;
        Assert.True(process.ExitCode == 0, $"Probe exit {process.ExitCode}: {result} {error}");
        output.WriteLine($"Probe {string.Join(' ', args)} -> exit {process.ExitCode}");
        return result.Trim();
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(directory.FullName, "Clipboard.Probe"))) return directory.FullName;
        throw new DirectoryNotFoundException("Cannot find PoC3 root.");
    }
}
