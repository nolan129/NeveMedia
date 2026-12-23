using System.IO;
using System.Runtime.CompilerServices;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Domain;
using SubtitleCue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>G3 composition seam. Configure on the UI thread; no fake success in normal startup.</summary>
public sealed class SubtitleGateway
{
    private static readonly ConditionalWeakTable<MainViewModel, SubtitleGateway> instances = new();
    public static SubtitleGateway For(MainViewModel shell) => instances.GetValue(shell, s => new(s));
    private readonly MainViewModel shell;
    private SubtitleGateway(MainViewModel shell)
    {
        this.shell = shell;
        var context = SynchronizationContext.Current;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        RecordedJobs = new(() => new SubtitleSession(Service, Models, Runtime), ct => Runtime.ProbeAsync(ct),
            () => Job?.State.IsBusy == true || PlayerJob?.State.IsBusy == true || Live?.IsRunning == true || Live?.IsTransitioning == true || AdditionalAiBusy?.Invoke() == true,
            () => TranslationSettings?.FileEngine ?? TranslationEngineChoice.Default.FileEngine,
            action =>
            {
                if (dispatcher is not null) { if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action); }
                else if (context is not null) context.Post(_ => action(), null);
                else action();
            });
    }
    public RecordedSubtitleJobs RecordedJobs { get; }
    public Func<bool>? AdditionalAiBusy { get; set; }
    public event Action? ConnectionChanged;
    public bool Connected { get; private set; }
    public TranslationSettingsViewModel? TranslationSettings { get; set; }
    public LiveSubtitleViewModel? Live { get; set; }
    /// <summary>Ends once the audio devices have been listed the first time, which start-up leaves for idle time.</summary>
    public Func<Task>? EnsureLiveReady { get; set; }
    public bool TranslationRequested { get; set; }
    public static event Action<MainViewModel>? TranslationSettingsRequested;
    public void OpenTranslation()
    {
        TranslationRequested = true; shell.OpenSettings("translation"); TranslationSettingsRequested?.Invoke(shell);
    }
    public ISubtitleService Service { get; private set; } = new UnavailableAi();
    public IModelManager Models { get; private set; } = new UnavailableAi();
    public IAiRuntimeProbe Runtime { get; private set; } = new UnavailableAi();
    /// <summary>Optional: set before <see cref="Configure"/>. Null when the host cannot set up the runtime (tests, fake AI).</summary>
    public IAiRuntimeInstaller? RuntimeInstaller { get; set; }
    public ISharingController? Sharing { get; private set; }
    public Func<string, Task<MediaEditorSource>>? ResolveSource { get; private set; }
    public Func<string, long, Task<MediaEditorSource>>? ResolveFile { get; private set; }
    public string ModelDirectory { get; private set; } = "AI chưa kết nối";
    public IModelLocation? Location { get; private set; }
    private Func<string, Task>? persistDirectory;
    public bool CanChangeModelDirectory => Connected && Location is not null;
    public async Task ChangeModelDirectoryAsync(string path)
    {
        if (Location is null) throw new InvalidOperationException("AI chưa kết nối; không đổi được thư mục model.");
        await Location.ChangeRootAsync(path);
        ModelDirectory = Location.ModelsRoot;
        if (persistDirectory is not null) await persistDirectory(ModelDirectory);   // remembered for the next start
    }
    public SubtitleJobViewModel? Job { get; internal set; }
    internal SubtitleJobViewModel? PlayerJob { get; set; }
    internal bool OtherFileJobBusy(SubtitleJobViewModel current) =>
        (!ReferenceEquals(Job, current) && Job?.State.IsBusy == true) || (!ReferenceEquals(PlayerJob, current) && PlayerJob?.State.IsBusy == true);
    internal AiModelsViewModel? ModelsPage { get; set; }
    public MediaEditorSource? PendingSource { get; private set; }
    public void Configure(ISubtitleService service, IModelManager models, IAiRuntimeProbe runtime, ISharingController sharing,
        string modelDirectory, Func<string, Task<MediaEditorSource>>? resolveSource = null,
        Func<string, long, Task<MediaEditorSource>>? resolveFile = null,
        IModelLocation? location = null, Func<string, Task>? persistModelDirectory = null)
    {
        if (RecordedJobs.IsBusy || Job?.State.IsBusy == true || PlayerJob?.State.IsBusy == true || ModelsPage?.State.IsBusy == true) throw new InvalidOperationException("Hủy hoặc chờ tác vụ AI kết thúc trước khi đổi dịch vụ.");
        Service = service; Models = models; Runtime = runtime; Sharing = sharing;
        ModelDirectory = modelDirectory; ResolveSource = resolveSource; ResolveFile = resolveFile;
        Location = location; persistDirectory = persistModelDirectory;
        Connected = true; ConnectionChanged?.Invoke();
    }
    public Task<MediaEditorSource> Resolve(string id) => ResolveSource?.Invoke(id) ?? MediaEditorGateway.For(shell).Resolve(id);
    public Task<MediaEditorSource> ResolvePath(string path, long duration = 0) => ResolveFile?.Invoke(path, duration) ?? MediaEditorGateway.For(shell).ResolvePlaying(path, duration);
    public async Task Open(string artifactId)
    {
        if (Job?.State.IsBusy == true) throw new InvalidOperationException("Đang tạo phụ đề; hãy hủy hoặc chờ hoàn tất.");
        var source = await Resolve(artifactId);
        if (Job?.State.IsBusy == true) throw new InvalidOperationException("Đang tạo phụ đề.");
        PendingSource = source; shell.OpenWindow("subtitles");
        Job?.Load(source);
    }
    internal MediaEditorSource? TakeSource() { var source = PendingSource; PendingSource = null; return source; }
    public void OpenModels()
    {
        ModelsRequested = true;
        shell.OpenSettings("models");
        ModelSettingsRequested?.Invoke(shell);
    }
    public static event Action<MainViewModel>? ModelSettingsRequested;
    public bool ModelsRequested { get; set; }
    internal async Task<RecordingArtifact> ValidateOutput(MediaEditorSource input, ExportedSubtitle output)
    {
        string format = output.Format.ToLowerInvariant();
        if (format is not ("srt" or "vtt" or "txt") || !Path.GetExtension(output.Path).Equals("." + format, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Định dạng bản xuất phụ đề không hợp lệ.");
        if (output.ArtifactId == input.Artifact.Id || string.IsNullOrWhiteSpace(output.ArtifactId)) throw new InvalidOperationException("Bản xuất phải là artifact mới.");
        // Subtitle exports are not media inputs: ffprobe cannot resolve a plain TXT artifact.
        var resolved = ResolveSource is { } resolver ? await resolver(output.ArtifactId) :
            MediaEditorGateway.Map(await (await RecordingStorage.Current).Store.ExecuteAsync(s =>
                Task.FromResult(s.FindArtifact(output.ArtifactId) ?? throw new InvalidOperationException("Không tìm thấy bản xuất phụ đề."))));
        var a = resolved.Metadata;
        if (a is null || a.Id != output.ArtifactId || a.Kind != ArtifactKind.Subtitle || a.ParentId != input.Artifact.Id || a.Ownership != ArtifactOwnership.ManagedTemporary ||
            a.State != ArtifactState.Ready || a.IntegrityStatus != IntegrityStatus.Verified || a.RetainUntilUtc is null || a.RetainUntilUtc < a.CreatedUtc.AddHours(24) ||
            a.Path != resolved.Artifact.Path || a.Bytes != resolved.Artifact.Bytes ||
            !string.Equals(Path.GetFullPath(a.Path), Path.GetFullPath(output.Path), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFullPath(a.Path), Path.GetFullPath(input.Artifact.Path), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(a.Path) || new FileInfo(a.Path).Length != a.Bytes)
            throw new InvalidOperationException("Chưa xác minh bản xuất mới, ParentId, Ready và thời hạn giữ 24 giờ. Chưa cho phép chia sẻ.");
        return resolved.Artifact;
    }
    public async Task OpenInPlayer(MediaEditorSource source, ExportedSubtitle subtitle)
    {
        await ValidateOutput(source, subtitle);
        PlayerSubtitleActivation.Set(shell, source.Artifact.Path, subtitle.Path);
        PlayerActivation.Open(shell, source.Artifact.Path);
    }
    private sealed class UnavailableAi : ISubtitleService, IModelManager, IAiRuntimeProbe
    {
        public Task<SubtitleResult> GenerateAsync(SubtitleRequest request, IProgress<SubtitleProgress>? progress = null, IProgress<SubtitleCue>? cues = null, CancellationToken cancellationToken = default) => Task.FromResult(new SubtitleResult(false, null, [], 0, "AI chưa kết nối"));
        public Task<IReadOnlyList<SubtitleCue>> LoadCuesAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SubtitleCue>>([]);
        public Task<IReadOnlyList<ModelStatus>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelStatus>>([]);
        public Task InstallAsync(string id, IProgress<ModelStatus>? progress = null, CancellationToken cancellationToken = default) => Task.FromException(new InvalidOperationException("AI chưa kết nối"));
        public Task RemoveAsync(string id, CancellationToken cancellationToken = default) => Task.FromException(new InvalidOperationException("AI chưa kết nối"));
        public Task<AiRuntimeStatus> ProbeAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AiRuntimeStatus(false, null, false, null, "AI chưa kết nối"));
    }
}

public static class PlayerSubtitleActivation
{
    private sealed class Pending { public string? Video, Subtitle; }
    private static readonly ConditionalWeakTable<MainViewModel, Pending> values = new();
    public static void Set(MainViewModel shell, string video, string subtitle) { var p = values.GetOrCreateValue(shell); p.Video = video; p.Subtitle = subtitle; }
    public static string? Take(MainViewModel shell, string video)
    {
        var p = values.GetOrCreateValue(shell); var result = string.Equals(p.Video, video, StringComparison.OrdinalIgnoreCase) ? p.Subtitle : null;
        p.Video = p.Subtitle = null; return result;
    }
}
