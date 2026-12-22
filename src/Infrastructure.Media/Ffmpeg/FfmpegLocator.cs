namespace NeveMedia.Infrastructure.Media.Ffmpeg;

public sealed record FfmpegTools(string FfmpegPath, string FfprobePath);

public sealed class FfmpegLocator(string? appDirectory = null, string? executableDirectory = null, string? searchPath = null)
{
    public FfmpegTools Locate() => new(Find("ffmpeg.exe"), Find("ffprobe.exe"));

    private string Find(string name)
    {
        string app = appDirectory ?? AppContext.BaseDirectory;
        string exe = executableDirectory ?? Path.GetDirectoryName(Environment.ProcessPath) ?? app;
        string path = searchPath ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        var directories = new[] { Path.Combine(app, "Tools"), app, exe }
            .Concat(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().Trim('"')));
        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Empty/relative PATH components must not accidentally execute tools from the working directory.
            if (!Path.IsPathFullyQualified(directory)) continue;
            string candidate = Path.Combine(directory, name);
            if (File.Exists(candidate) && Recorder.MediaToolLocator.ResolveLink(candidate) is { } resolved) return resolved;
        }
        throw new FileNotFoundException($"Thiếu {name}. Đặt ffmpeg.exe và ffprobe.exe trong Tools cạnh ứng dụng, cạnh exe hoặc PATH.", name);
    }
}
