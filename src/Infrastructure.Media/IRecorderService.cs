using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Infrastructure.Media;

public interface IRecorderService : IAsyncDisposable
{
    RecorderSnapshot Snapshot { get; }
    IAsyncEnumerable<ControlMessage> Events(CancellationToken cancellationToken = default);
    Task StartAsync(string sessionId, StartCaptureRequest request, CancellationToken cancellationToken = default);
    Task PauseAsync(CancellationToken cancellationToken = default);
    Task ResumeAsync(CancellationToken cancellationToken = default);
    Task<RecorderArtifact> StopAsync(CancellationToken cancellationToken = default);
    Task CancelAsync(CancellationToken cancellationToken = default);
}

public sealed record RecorderHostOptions(string WorkerPath)
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan FinalizeTimeout { get; init; } = TimeSpan.FromSeconds(130);
}

public sealed record WorkerLaunchContext(string PipeName, string Token);

/// <summary>Allows protocol integration tests to use an in-process pipe peer without capture.</summary>
public interface IRecorderWorkerProcess : IAsyncDisposable
{
    Task Completion { get; }
    void Terminate();
}
