using System.IO;
using System.Runtime.CompilerServices;
using NeveMedia.Application;
using NeveMedia.Application.Library;
using NeveMedia.Application.Media;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Domain;

namespace NeveMedia.Desktop.Services.MediaTools;

public sealed record MediaEditorSource(RecordingArtifact Artifact, string Codec = "Chưa đọc codec", MediaArtifact? Metadata = null);

/// <summary>F2 integration seam. Configure once per shell from the composition owner, without changing M2 contracts.</summary>
public sealed class MediaEditorGateway
{
    private static readonly ConditionalWeakTable<MainViewModel, MediaEditorGateway> instances = new();
    public static MediaEditorGateway For(MainViewModel shell) => instances.GetValue(shell, _ => new());
    public IMediaToolsService Service { get; private set; } = new FakeMediaToolsService();
    public bool Connected { get; private set; }
    public ISharingController? Sharing { get; private set; }
    public Func<string, Task<MediaEditorSource>>? ResolveSource { get; private set; }
    public Func<RecordingArtifact, Task<IDisposable>>? AcquirePreview { get; private set; }
    private Func<string, long, Task<MediaEditorSource>>? resolvePlaying;
    public MediaEditorViewModel? Editor { get; set; }
    public MediaEditorSource? PendingSource { get; set; }
    public (long Start, long End)? PendingRange { get; set; }
    public void Configure(IMediaToolsService service, ISharingController sharing,
        Func<string, Task<MediaEditorSource>>? resolveSource = null,
        Func<RecordingArtifact, Task<IDisposable>>? acquirePreview = null,
        Func<string, long, Task<MediaEditorSource>>? resolvePlaying = null)
    {
        if (Editor?.IsBusy == true) throw new InvalidOperationException("Đợi tác vụ hiện tại kết thúc trước khi đổi dịch vụ.");
        Service = service; Sharing = sharing; Connected = service is not FakeMediaToolsService;
        ResolveSource = resolveSource; if (acquirePreview is not null) AcquirePreview = acquirePreview;
        this.resolvePlaying = resolvePlaying;
        Editor?.ConnectionChanged();
    }
    public void RegisterSharing(ISharingController sharing, Func<RecordingArtifact, Task<IDisposable>>? preview)
    { Sharing ??= sharing; AcquirePreview ??= preview; }
    public async Task<MediaEditorSource> Resolve(string artifactId)
    {
        if (ResolveSource is not null) return await ResolveSource(artifactId);
        var storage = await RecordingStorage.Current;
        var artifact = await Task.Run(() => storage.Store.ExecuteAsync(s =>
        {
            var a = s.FindArtifact(artifactId) ?? throw new InvalidOperationException("Không tìm thấy video nguồn.");
            a.EnsureReady();
            if (!File.Exists(a.Path)) throw new FileNotFoundException("Không còn file video nguồn.");
            return Task.FromResult(a);
        }));
        return Map(artifact);
    }
    public async Task<MediaEditorSource> ResolvePlaying(string path, long durationUs)
    {
        if (resolvePlaying is not null) return await resolvePlaying(path, durationUs);
        var storage = await RecordingStorage.Current;
        var library = new LibraryService(storage.Store, storage.Clock, new DiskFiles());
        var artifact = await Task.Run(() => library.RecordOpenedAsync(path, durationUs));
        var source = await Resolve(artifact.Id);
        return source.Artifact.DurationMicroseconds > 0 ? source : source with { Artifact = source.Artifact with { DurationMicroseconds = durationUs } };
    }
    public static MediaEditorSource Map(MediaArtifact artifact)
    {
        var video = artifact.Streams.FirstOrDefault(s => s.Type == "video");
        return new(new(artifact.Id, artifact.Path, artifact.DurationUs, artifact.Bytes, video?.Width ?? 0, video?.Height ?? 0, false),
            string.Join(" / ", artifact.Streams.Select(s => s.Codec).DefaultIfEmpty("Chưa đọc codec")), artifact);
    }
    public static async Task Open(MainViewModel shell, string artifactId, int tab = 0, long? startUs = null, long? endUs = null)
    {
        var gateway = For(shell);
        if (gateway.Editor?.IsBusy == true) throw new InvalidOperationException("Đang xử lý video. Hãy đợi hoặc hủy tác vụ trước.");
        var source = await gateway.Resolve(artifactId);
        Open(shell, source, tab, startUs, endUs);
    }
    public async Task<MediaEditorSource> ValidateOutput(MediaEditorSource input, MediaJobResult result)
    {
        if (string.IsNullOrEmpty(result.OutputArtifactId) || result.OutputArtifactId == input.Artifact.Id ||
            string.IsNullOrEmpty(result.OutputPath) || result.ActualBytes <= 0 ||
            string.Equals(Path.GetFullPath(result.OutputPath), Path.GetFullPath(input.Artifact.Path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Dịch vụ trả về bản xuất không hợp lệ; chưa cho phép chia sẻ.");
        var resolved = await Resolve(result.OutputArtifactId);
        var a = resolved.Metadata;
        if (a is null || a.Id != result.OutputArtifactId || resolved.Artifact.Id != a.Id || resolved.Artifact.Path != a.Path ||
            resolved.Artifact.Bytes != a.Bytes || a.ParentId != input.Artifact.Id || a.Ownership != ArtifactOwnership.ManagedTemporary ||
            a.State != ArtifactState.Ready || a.IntegrityStatus != IntegrityStatus.Verified ||
            a.RetainUntilUtc < a.CreatedUtc.AddHours(24) || a.RetainUntilUtc is null ||
            !string.Equals(Path.GetFullPath(a.Path), Path.GetFullPath(result.OutputPath), StringComparison.OrdinalIgnoreCase) || a.Bytes != result.ActualBytes ||
            !File.Exists(a.Path) || new FileInfo(a.Path).Length != result.ActualBytes)
            throw new InvalidOperationException("Chưa xác minh được artifact mới (Ready, ParentId, byte thực, giữ 24 giờ). Chưa cho phép chia sẻ.");
        return resolved;
    }
    private System.Windows.Window? owner;
    public void GuardWindow(System.Windows.Window window)
    {
        if (owner is not null) return;
        owner = window;
        window.Closed += (_, _) => { if (ReferenceEquals(owner, window)) owner = null; };
        window.Closing += (_, args) =>
        {
            if (Editor?.IsBusy != true) return;
            args.Cancel = true; window.Show();
            if (System.Windows.MessageBox.Show(window,
                "Tác vụ video đang chạy. Hủy tác vụ an toàn? Sau khi hủy xong, bạn có thể thoát lại.",
                "Chỉnh sửa video", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes)
                Editor.CancelCommand.Execute(null);
        };
    }
    public static void Open(MainViewModel shell, MediaEditorSource source, int tab = 0, long? startUs = null, long? endUs = null)
    {
        var gateway = For(shell);
        if (gateway.Editor?.IsBusy == true) throw new InvalidOperationException("Đang xử lý video. Hãy đợi hoặc hủy tác vụ trước.");
        if (startUs.HasValue && endUs.HasValue) EditorTime.ValidateRange(startUs.Value, endUs.Value, source.Artifact.DurationMicroseconds);
        (long Start, long End)? range = startUs.HasValue && endUs.HasValue ? (startUs.Value, endUs.Value) : null;
        gateway.PendingSource = source; gateway.PendingRange = range;
        shell.OpenWindow(tab == 1 ? "editor:trim" : "editor:compress");
        if (gateway.Editor is { } editor)
        {
            editor.TabIndex = tab; editor.Load(source, range); // a view created just now has already consumed PendingRange
            gateway.PendingSource = null; gateway.PendingRange = null;
        }
    }
    public static bool IsBusy(MainViewModel shell) => For(shell).Editor?.IsBusy == true;
    private sealed class DiskFiles : ILibraryFiles
    {
        public bool Exists(string path) => File.Exists(path);
        public long Length(string path) => new FileInfo(path).Length;
    }
}
