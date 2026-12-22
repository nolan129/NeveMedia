namespace NeveMedia.Infrastructure.Media.Recorder;

/// <summary>Finds the bundled media tools first. The recorder worker runs from &lt;app&gt;\Recorder, so the app's Tools folder is its sibling.</summary>
public static class MediaToolLocator
{
    public static string? Find(string fileName) => Find(fileName, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));

    public static string? Find(string fileName, string baseDirectory, string? searchPath)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        var directories = new List<string> { Path.Combine(root, "Tools"), root };
        if (Path.GetDirectoryName(root) is { } parent && Path.GetFileName(root).Equals("Recorder", StringComparison.OrdinalIgnoreCase))
        { directories.Add(Path.Combine(parent, "Tools")); directories.Add(parent); }
        directories.AddRange((searchPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim().Trim('"')));
        foreach (string directory in directories)
        {
            // Empty/relative PATH components must not accidentally execute tools from the working directory.
            if (!Path.IsPathFullyQualified(directory)) continue;
            string candidate = Path.Combine(directory, fileName);
            if (File.Exists(candidate) && ResolveLink(candidate) is { } path) return path;
        }
        return null;
    }

    /// <summary>WinGet publishes tools as symbolic links. A process started by an installer can inherit Windows' RedirectionGuard,
    /// which refuses to traverse them (error 448), so always hand out the real file. Null when the link is broken.</summary>
    public static string? ResolveLink(string path)
    {
        try
        {
            string current = Path.GetFullPath(path);
            // Read one hop at a time: asking for the final target traverses the link, which is exactly what the guard blocks.
            for (int hop = 0; hop < 8; hop++)
            {
                if (File.ResolveLinkTarget(current, returnFinalTarget: false) is not { } target) return File.Exists(current) ? current : null;
                current = target.FullName;
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
