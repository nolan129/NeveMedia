using System.Diagnostics;
using System.Text;

namespace NeveMedia.Infrastructure.Media.Ffmpeg;

public sealed record ProcessCommand(string FileName, IReadOnlyList<string> Arguments, bool LowPriority = true)
{
    public string? WorkingDirectory { get; init; }
}
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessCommand command, Action<string>? stdoutLine = null, CancellationToken cancellationToken = default);
}

/// <summary>Owns the child until both streams are drained; cancellation kills and waits for its entire tree.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    public static ProcessStartInfo CreateStartInfo(ProcessCommand command)
    {
        var info = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (command.WorkingDirectory is { } directory) info.WorkingDirectory = directory;
        foreach (string argument in command.Arguments) info.ArgumentList.Add(argument);
        return info;
    }

    public async Task<ProcessResult> RunAsync(ProcessCommand command, Action<string>? stdoutLine = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = CreateStartInfo(command) };
        try { if (!process.Start()) throw new IOException($"Không thể khởi chạy {command.FileName}."); }
        catch (System.ComponentModel.Win32Exception error)
        { throw new IOException($"Không thể khởi chạy {command.FileName}: {error.Message}", error); }
        if (command.LowPriority && !process.HasExited)
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (System.ComponentModel.Win32Exception) { /* Priority is best-effort; process ownership is unchanged. */ }
        }
        using var registration = cancellationToken.Register(() => Kill(process));
        var output = new StringBuilder();
        var errors = new StringBuilder();
        Task stdout = DrainAsync(process.StandardOutput, output, stdoutLine, process);
        Task stderr = DrainAsync(process.StandardError, errors, null, process);
        try
        {
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
            cancellationToken.ThrowIfCancellationRequested();
            return new(process.ExitCode, output.ToString(), errors.ToString());
        }
        catch
        {
            Kill(process);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    private static async Task DrainAsync(StreamReader reader, StringBuilder capture, Action<string>? callback, Process process)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                // Retain bounded diagnostics; progress is delivered even after the capture limit.
                if (capture.Length + line.Length < 4 * 1024 * 1024) capture.AppendLine(line);
                callback?.Invoke(line);
            }
        }
        catch { Kill(process); throw; }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }
}
