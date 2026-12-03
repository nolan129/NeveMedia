namespace NeveMedia.Application.Ai;

// M3b-1 live subtitles (AI-01). Audio is captured by the HOST (WASAPI), normalised to PCM16 mono 16 kHz and streamed to the AI worker
// over a separate binary pipe (MTA1, spec 12.5). Live never blocks recording/playback: queues are bounded and drop-oldest with an
// explicit Gap. Text/audio from the model is DATA, never a command. Cloud engines only ever receive recognised TEXT.

public enum LiveAudioSourceKind { SystemLoopback, Microphone, Application }

/// <param name="DeviceId">null = default endpoint; Application requires a positive decimal PID. Never persisted.</param>
/// <param name="SourceLanguage">"auto" or ISO code.</param>
/// <param name="TargetLanguage">null = transcript only; "vi" = Vietnamese.</param>
/// <param name="TranslationEngine">nllb (worker), google-nmt or gemini-flash-lite (host, needs a key; missing key -> falls back to nllb with a notice).</param>
/// <param name="Profile">"balanced" (turbo GPU), "light" (small GPU), "cpu" (small int8).</param>
/// <param name="IncludeMicrophone">Mix the default microphone with the selected system/application source.</param>
public sealed record LiveSubtitleRequest(LiveAudioSourceKind Source, string? DeviceId, string SourceLanguage, string? TargetLanguage,
    string TranslationEngine, string Profile = "balanced", bool IncludeMicrophone = false);

/// <summary>State: starting | listening | speech | degraded | stopping | stopped | failed.</summary>
public sealed record LiveStatus(string State, double BacklogSeconds, string? Message);

/// <summary>Time is session time: microseconds on a monotonic clock that starts at 0 when capture starts (the same value is stamped on audio blocks and cues).</summary>
public sealed record LiveAudioBlock(long StartUs, ReadOnlyMemory<byte> Pcm16Mono16k);

public sealed record LiveAudioDevice(string Id, string Name, bool IsDefault, LiveAudioSourceKind Kind);

public interface ILiveAudioDevices
{
    bool SupportsApplicationAudio => false;
    IReadOnlyList<LiveAudioDevice> List();
}

/// <summary>Only the source kind is durable. PIDs and endpoint identifiers remain session-local.</summary>
public interface ILiveSourcePreferences
{
    Task<LiveAudioSourceKind> LoadAsync();
    Task SaveAsync(LiveAudioSourceKind source);
}

/// <summary>One capture at a time. Resamples/downmixes to PCM16 mono 16 kHz, blocks of 100-500 ms. Never throws from the audio thread; failures surface through <see cref="Faulted"/>.</summary>
public interface ILiveAudioCapture : IAsyncDisposable
{
    event Action<LiveAudioBlock>? BlockCaptured;
    event Action<string>? Faulted;
    Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default);
    Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default) => request.Source == LiveAudioSourceKind.Application
        ? Task.FromException(new NotSupportedException("Nguồn thu này chưa hỗ trợ âm thanh ứng dụng."))
        : request.IncludeMicrophone
        ? Task.FromException(new NotSupportedException("Nguồn thu này chưa hỗ trợ kết hợp micro."))
        : StartAsync(request.Source, request.DeviceId, cancellationToken);
    Task StopAsync();
}

public interface ILiveSubtitleService
{
    /// <summary>Best-effort worker warmup, skipped while live or file work is active. Does not load models.</summary>
    Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    bool IsRunning { get; }
    /// <summary>Partial cues share the Id of their final cue (revision increases). A translated final is a later revision of the same Id. Gap cues have status Gap and empty text.</summary>
    event Action<SubtitleCue>? CueChanged;
    event Action<LiveStatus>? StatusChanged;
    /// <summary>Fails fast with a Vietnamese message when AI runtime/models are missing or the AI worker is busy (file job running). Never touches recording.</summary>
    Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default);
    Task StopAsync();
    /// <summary>Final cues so far (latest revision per Id), session time. For later export / record-with-subtitles.</summary>
    IReadOnlyList<SubtitleCue> SnapshotFinalCues();
}
