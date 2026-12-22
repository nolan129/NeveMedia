using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Infrastructure.Media.Recorder;

public static class RecordingFinalizer
{
    public static async Task<(RecorderArtifact Artifact, IReadOnlyList<RecorderNotice> Notices)> FinalizeAsync(
        StartCaptureRequest request, CancellationToken ct, Func<string, string?>? findTool = null, FinalizeDiagnostics? diagnostics = null)
    {
        request.Validate();
        diagnostics ??= new();
        ct.ThrowIfCancellationRequested();
        findTool ??= MediaToolLocator.Find;
        var notices = new List<RecorderNotice>();
        _ = diagnostics.Measure("inputProbe", () => Mp4Probe.Read(request.PartialPath));
        if (File.Exists(request.OutputPath)) throw new IOException("Refusing to overwrite output artifact");
        string? ffmpeg = findTool("ffmpeg.exe");
        string unavailable = "FFmpeg not found";
        if (ffmpeg is not null)
            try
            {
                await diagnostics.MeasureAsync("remuxFaststart", () => RunAsync(ffmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-n", "-i", request.PartialPath,
                    "-map", "0", "-c", "copy", "-movflags", "+faststart", "-f", "mp4", request.OutputPath], ct));
            }
            catch (ToolStartException error) { ffmpeg = null; unavailable = error.Message; }
        if (ffmpeg is null)
        {
            // Remuxing only improves seeking. A tool that cannot start must never cost the user the recording.
            notices.Add(new("FfmpegUnavailable", unavailable + "; published MP4 retains fragmentation", request.PartialPath));
            await diagnostics.MeasureAsync("copyFragmented", async () =>
            {
                await using var input = new FileStream(request.PartialPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                await using var output = new FileStream(request.OutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await input.CopyToAsync(output, ct);
                await output.FlushAsync(ct);
            });
        }
        ct.ThrowIfCancellationRequested();
        var info = diagnostics.Measure("outputProbe", () => Mp4Probe.Read(request.OutputPath));
        string? ffprobe = findTool("ffprobe.exe");
        long duration = info.DurationUs;
        string? result = null;
        if (ffprobe is not null)
            try { result = await diagnostics.MeasureAsync("ffprobe", () => RunAsync(ffprobe, ["-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "json", request.OutputPath], ct)); }
            catch (ToolStartException) { }
        if (result is not null)
        {
            using var json = JsonDocument.Parse(result);
            if (!json.RootElement.GetProperty("streams").EnumerateArray().Any(s => s.GetProperty("codec_type").GetString() == "video"))
                throw new InvalidDataException("ffprobe found no video stream");
            string? seconds = json.RootElement.GetProperty("format").GetProperty("duration").GetString();
            if (!decimal.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed) || parsed <= 0)
                throw new InvalidDataException("ffprobe duration is invalid");
            duration = checked((long)(parsed * 1_000_000));
        }
        else notices.Add(new("FfprobeUnavailable", "Duration and size verified by bounded ISO BMFF parser", request.PartialPath));
        // Verify the finished file can be opened after all external tools have released it.
        diagnostics.Measure("openArtifact", () =>
        {
            using var file = new FileStream(request.OutputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != info.SizeBytes || file.ReadByte() < 0) throw new IOException("Artifact changed during finalization");
            return true;
        });
        return (new(request.ArtifactId, request.OutputPath, duration, info.SizeBytes, info.Fragmented), notices);
    }

    private sealed class ToolStartException(string message, Exception inner) : IOException(message, inner);

    private static async Task<string> RunAsync(string executable, string[] arguments, CancellationToken ct)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        Process? started;
        try { started = Process.Start(info); }
        catch (System.ComponentModel.Win32Exception failure) { throw new ToolStartException($"Cannot start {Path.GetFileName(executable)} ({failure.NativeErrorCode})", failure); }
        using var process = started ?? throw new IOException("Cannot start media tool");
        using var kill = ct.Register(() => { if (!process.HasExited) process.Kill(entireProcessTree: true); });
        Task<string> output = ReadBoundedAsync(process.StandardOutput, ct);
        Task<string> error = ReadBoundedAsync(process.StandardError, ct);
        await process.WaitForExitAsync(ct);
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0) throw new IOException(Path.GetFileName(executable) + " failed: " + await error);
        return await output;
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationToken ct)
    {
        char[] buffer = new char[4096];
        var text = new System.Text.StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
            if (text.Length < 65536) text.Append(buffer, 0, Math.Min(count, 65536 - text.Length));
        return text.ToString();
    }
}
