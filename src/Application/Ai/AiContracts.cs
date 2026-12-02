namespace NeveMedia.Application.Ai;

// M3a contracts: offline subtitles for a file/artifact (AI-03, AI-05 export, PLY-03 in the player, SYS-02 models).
// Live overlay / record-with-subtitles / burn-in are M3b and will extend these types, not replace them.
// Timestamps are SOURCE media time in integer microseconds (media PTS), never "time the model answered".

public enum SubtitleCueStatus { Partial, Final, TranslationPending, Gap }

public sealed record SubtitleCue(string Id, long StartUs, long EndUs, string SourceText, string? TranslatedText,
    string SourceLanguage, int Revision, SubtitleCueStatus Status, bool EditedByUser = false);

/// <param name="SourceLanguage">"auto" or an ISO code ("en", "zh", ...).</param>
/// <param name="TargetLanguage">null = transcript only; "vi" = Vietnamese translation.</param>
/// <param name="Profile">"balanced" (turbo, GPU), "light" (small, GPU/CPU), "cpu" (small int8 on CPU).</param>
public sealed record SubtitleRequest(string SourceArtifactId, string SourceLanguage, string? TargetLanguage, string Profile,
    bool ExportSrt = true, bool ExportVtt = false, bool ExportTxt = false, long? StartUs = null, long? EndUs = null,
    string TranslationEngine = TranslationEngines.Nllb);

public sealed record SubtitleProgress(double Fraction, long ProcessedUs, int CueCount, string Stage, double? RealtimeFactor = null);
public sealed record ExportedSubtitle(string Format, string ArtifactId, string Path);
/// <param name="CuesArtifactId">Derived artifact (kind Subtitle, ParentId = source) holding the cue list as JSON; SRT/VTT/TXT are separate derived artifacts.</param>
public sealed record SubtitleResult(bool Succeeded, string? CuesArtifactId, IReadOnlyList<ExportedSubtitle> Files, int CueCount, string? Error);

public interface ISubtitleService
{
    /// <summary>Never blocks recording/playback; cancellable; output are NEW derived artifacts (source untouched). Not available -> Succeeded=false with a Vietnamese reason (models/runtime missing).</summary>
    Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null,
        IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string cuesArtifactId, CancellationToken cancellationToken = default);
}

public enum ModelKind { Asr, Translation }
public enum ModelInstallState { NotInstalled, Downloading, Verifying, Installed, Failed }
public sealed record ModelDescriptor(string Id, string Name, ModelKind Kind, string Repository, string Revision,
    long DownloadBytes, long InstalledBytes, string License, string Languages, string Purpose);
public sealed record ModelStatus(ModelDescriptor Descriptor, ModelInstallState State, string? Path, double? DownloadFraction, string? Error);

public interface IModelManager
{
    /// <summary>Explicit full SHA-256 verification; never downloads, repairs or starts a worker.</summary>
    Task<ModelIntegrity> VerifyAsync(string modelId, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        => Task.FromResult(new ModelIntegrity(false, [], "Dịch vụ model chưa hỗ trợ kiểm tra toàn vẹn."));
    Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default);
    /// <summary>Downloads into the models root with progress; only reports Installed after every file is verified (size/hash). No remote code is ever executed.</summary>
    Task InstallAsync(string modelId, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default);
    /// <summary>Refuses while a job/worker is using the model.</summary>
    Task RemoveAsync(string modelId, CancellationToken cancellationToken = default);
}

/// <summary>Where models live. Changing it never moves existing files (the user copies them or downloads again); refused while a job uses a model.</summary>
public interface IModelLocation
{
    string ModelsRoot { get; }
    Task ChangeRootAsync(string absolutePath, CancellationToken cancellationToken = default);
}

public sealed record ModelIntegrity(bool Ok, IReadOnlyList<string> FailedFiles, string? Error);

public sealed record AiPackageMismatch(string Name, string RequiredVersion, string InstalledVersion);

public sealed record AiRuntimeStatus(bool PythonFound, string? PythonPath, bool CudaAvailable, string? GpuName, string? Error)
{
    public IReadOnlyList<string> MissingPackages { get; init; } = [];
    public IReadOnlyDictionary<string, string> Packages { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> PackageRequirements { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<AiPackageMismatch> OutdatedPackages { get; init; } = [];
    public bool HasPackageIssues => MissingPackages.Count > 0 || OutdatedPackages.Count > 0;
    public string? PythonVersion { get; init; }
}
public interface IAiRuntimeProbe { Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default); }
