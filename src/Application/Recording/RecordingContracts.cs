using NeveMedia.Domain;

namespace NeveMedia.Application.Recording;

public sealed record RecordingPlan(string SessionId, string SourceId, string Preset, long BytesPerSecond);
public sealed record RecordingPaths(string SessionDirectory, string PartialPath, string OutputPath, string ArtifactId);
public sealed record RecordingOutput(string ArtifactId, string Path);
public sealed record RecordingMediaInfo(long DurationUs, long Bytes, int Width, int Height);
public sealed record RecordingUpdate(RecordingState State, long DurationUs = 0, double? AudioPeak = null,
    string? Message = null, string? RecoveryPath = null, bool TerminalFailure = false);

/// <summary>One backend per session. Stop returns only after the worker publishes ArtifactReady.</summary>
public interface IRecordingBackend : IAsyncDisposable
{
    Task StartAsync(RecordingPaths paths, CancellationToken cancellationToken);
    Task PauseAsync();
    Task ResumeAsync();
    Task<RecordingOutput> StopAsync();
    Task CancelAsync();
    IAsyncEnumerable<RecordingUpdate> Events(CancellationToken cancellationToken);
}

public interface IRecordingOutputProbe
{
    RecordingMediaInfo Read(string path);
}

public interface IRecordingDisk
{
    long FreeBytes(string path);
    long LengthIfPresent(string path);
}

public sealed class RecordingDisk : IRecordingDisk
{
    public long FreeBytes(string path) => new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    public long LengthIfPresent(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (FileNotFoundException) { return 0; }
        catch (DirectoryNotFoundException) { return 0; }
    }
}
