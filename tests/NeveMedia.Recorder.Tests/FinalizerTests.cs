using System.Buffers.Binary;
using System.Text;
using NeveMedia.Infrastructure.Media.Recorder;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Recorder.Tests;

public sealed class FinalizerTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "NeveMedia.Recorder.Tests", ProtocolTests.Id());
    public FinalizerTests() => Directory.CreateDirectory(directory);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Probe_reads_regular_and_fragmented_mp4_with_integer_microseconds(bool fragmented)
    {
        string path = Path.Combine(directory, "sample.partial");
        File.WriteAllBytes(path, Mp4(fragmented));
        var result = Mp4Probe.Read(path);
        Assert.Equal(2_000_000, result.DurationUs);
        Assert.Equal(new FileInfo(path).Length, result.SizeBytes);
        Assert.Equal(fragmented, result.Fragmented);
    }

    [Fact]
    public async Task Missing_tools_keep_fragmented_file_and_recovery_and_report_phase_timings()
    {
        var request = ProtocolTests.Request(directory);
        var timings = new List<FinalizeTiming>();
        byte[] bytes = Mp4(true);
        await File.WriteAllBytesAsync(request.PartialPath, bytes);
        var result = await RecordingFinalizer.FinalizeAsync(request, CancellationToken.None, _ => null, new(timings.Add));
        Assert.True(result.Artifact.Fragmented);
        Assert.Equal(2_000_000, result.Artifact.DurationUs);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(request.PartialPath));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(request.OutputPath));
        Assert.Contains(result.Notices, n => n.Code == "FfmpegUnavailable");
        Assert.Contains(result.Notices, n => n.Code == "FfprobeUnavailable");
        Assert.Equal(new[] { "inputProbe", "copyFragmented", "outputProbe", "openArtifact" }, timings.Select(t => t.Stage));
        Assert.All(timings, t => { Assert.True(t.Completed); Assert.True(t.Succeeded); Assert.True(t.ElapsedUs >= 0); });
        Assert.True(timings.Zip(timings.Skip(1)).All(p => p.First.TotalElapsedUs <= p.Second.TotalElapsedUs));
    }

    [Fact]
    public async Task Tool_that_cannot_start_never_loses_the_recording()
    {
        var request = ProtocolTests.Request(directory);
        byte[] bytes = Mp4(true);
        await File.WriteAllBytesAsync(request.PartialPath, bytes);
        string broken = Path.Combine(directory, "ffmpeg.exe"); await File.WriteAllTextAsync(broken, "not an executable");
        var result = await RecordingFinalizer.FinalizeAsync(request, CancellationToken.None, _ => broken);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(request.OutputPath));
        Assert.Contains(result.Notices, n => n.Code == "FfmpegUnavailable" && n.Message.Contains("Cannot start ffmpeg.exe"));
    }

    [Fact]
    public void Worker_uses_the_tools_bundled_with_the_app_before_path()
    {
        string app = Path.Combine(directory, "app"), worker = Path.Combine(app, "Recorder"), path = Path.Combine(directory, "path");
        try
        {
            foreach (string folder in new[] { worker, Path.Combine(app, "Tools"), path }) Directory.CreateDirectory(folder);
            string bundled = Path.Combine(app, "Tools", "ffmpeg.exe"), external = Path.Combine(path, "ffmpeg.exe");
            File.WriteAllText(bundled, ""); File.WriteAllText(external, "");
            Assert.Equal(bundled, MediaToolLocator.Find("ffmpeg.exe", worker + Path.DirectorySeparatorChar, path));
            File.Delete(bundled);
            Assert.Equal(external, MediaToolLocator.Find("ffmpeg.exe", worker, "relative;" + path));
            File.Delete(external);
            Assert.Null(MediaToolLocator.Find("ffmpeg.exe", worker, path));
        }
        finally { Directory.Delete(app, true); Directory.Delete(path, true); }
    }

    [Fact]
    public void Linked_tool_is_resolved_to_the_real_file_and_a_broken_link_is_skipped()
    {
        string links = Path.Combine(directory, "links"), real = Path.Combine(directory, "real.exe");
        Directory.CreateDirectory(links);
        try
        {
            File.WriteAllText(real, "");
            try
            {
                File.CreateSymbolicLink(Path.Combine(links, "hop.exe"), real);
                File.CreateSymbolicLink(Path.Combine(links, "ffmpeg.exe"), Path.Combine(links, "hop.exe"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; } // needs Developer Mode or admin
            Assert.Equal(real, MediaToolLocator.Find("ffmpeg.exe", directory, links));
            File.Delete(real);
            Assert.Null(MediaToolLocator.ResolveLink(Path.Combine(links, "ffmpeg.exe")));
            Assert.Null(MediaToolLocator.Find("ffmpeg.exe", directory, links));
        }
        finally { Directory.Delete(links, true); }
    }

    [Fact]
    public async Task Existing_artifact_is_never_overwritten()
    {
        var request = ProtocolTests.Request(directory);
        await File.WriteAllBytesAsync(request.PartialPath, Mp4(true));
        await File.WriteAllTextAsync(request.OutputPath, "shared artifact");
        await Assert.ThrowsAsync<IOException>(() => RecordingFinalizer.FinalizeAsync(request, CancellationToken.None, _ => null));
        Assert.Equal("shared artifact", await File.ReadAllTextAsync(request.OutputPath));
        Assert.True(File.Exists(request.PartialPath));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(32)]
    public async Task Truncated_media_never_becomes_ready(int removeBytes)
    {
        var request = ProtocolTests.Request(directory);
        byte[] bytes = removeBytes == 0 ? "not mp4"u8.ToArray() : Mp4(true)[..^removeBytes];
        await File.WriteAllBytesAsync(request.PartialPath, bytes);
        await Assert.ThrowsAnyAsync<Exception>(() => RecordingFinalizer.FinalizeAsync(request, CancellationToken.None, _ => null));
        Assert.False(File.Exists(request.OutputPath));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(request.PartialPath));
    }

    [Fact]
    public async Task Cancelled_finalize_keeps_recovery_without_creating_output()
    {
        var request = ProtocolTests.Request(directory);
        await File.WriteAllBytesAsync(request.PartialPath, Mp4(true));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RecordingFinalizer.FinalizeAsync(request, cancel.Token, _ => null));
        Assert.True(File.Exists(request.PartialPath));
        Assert.False(File.Exists(request.OutputPath));
    }

    [Fact]
    public void Failed_phase_is_timed_and_does_not_hide_error()
    {
        var timings = new List<FinalizeTiming>();
        var diagnostics = new FinalizeDiagnostics(timings.Add);
        Assert.Throws<IOException>(() => diagnostics.Measure<int>("test", () => throw new IOException("failure")));
        Assert.False(Assert.Single(timings).Succeeded);
        Assert.Null(diagnostics.Current);
    }

    // Minimal BMFF metadata fixtures exercise the fallback parser, not decode/playback quality.
    private static byte[] Mp4(bool fragmented)
    {
        var tkhd = new byte[24]; Put(tkhd, 12, 1);
        var mdhd = new byte[24]; Put(mdhd, 12, 1000); Put(mdhd, 16, fragmented ? 0u : 2000u);
        var hdlr = new byte[24]; "vide"u8.CopyTo(hdlr.AsSpan(8));
        byte[] track = Box("trak", Box("tkhd", tkhd), Box("mdia", Box("mdhd", mdhd), Box("hdlr", hdlr)));
        var trex = new byte[24]; Put(trex, 4, 1); Put(trex, 12, 1000);
        byte[] moov = fragmented ? Box("moov", track, Box("mvex", Box("trex", trex))) : Box("moov", track);
        byte[] ftyp = Box("ftyp", "isom\0\0\0\0isom"u8.ToArray());
        byte[] mdat = Box("mdat", new byte[32]);
        if (!fragmented) return [..ftyp, ..moov, ..mdat];
        var tfhd = new byte[8]; Put(tfhd, 4, 1);
        var tfdt = new byte[8];
        var trun = new byte[8]; Put(trun, 4, 2);
        return [..ftyp, ..moov, ..Box("moof", Box("traf", Box("tfhd", tfhd), Box("tfdt", tfdt), Box("trun", trun))), ..mdat];
    }
    private static byte[] Box(string type, params byte[][] parts)
    {
        int length = 8 + parts.Sum(p => p.Length);
        byte[] result = new byte[length]; Put(result, 0, (uint)length); Encoding.ASCII.GetBytes(type).CopyTo(result, 4);
        int offset = 8;
        foreach (var part in parts) { part.CopyTo(result, offset); offset += part.Length; }
        return result;
    }
    private static void Put(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
    public void Dispose()
    {
        // Only files created by this test instance, in its unique test directory.
        foreach (string path in Directory.EnumerateFiles(directory)) File.Delete(path);
        Directory.Delete(directory);
    }
}
