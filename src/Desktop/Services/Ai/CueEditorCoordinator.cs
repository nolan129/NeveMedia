using System.Runtime.CompilerServices;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Desktop.Services.Sharing;
using NeveMedia.Infrastructure.Storage;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Desktop.Services.Ai;

public sealed class CueEditorCoordinator(MainViewModel shell)
{
    private static readonly ConditionalWeakTable<MainViewModel, CueEditorCoordinator> instances = new();
    public static CueEditorCoordinator For(MainViewModel shell) => instances.GetValue(shell, s => new(s));
    private CueEditorWindow? window;
    private readonly Dictionary<string, string> savedVersions = new(StringComparer.Ordinal);
    private bool opening;
    private string? sourceArtifactId;
    public bool HasUnsavedChanges(string sourceId) => sourceArtifactId == sourceId && window?.Editor.HasUnsavedChanges == true;
    public void BindVideoExport(CueEditorViewModel editor, MediaEditorSource source, Action commitPendingEdits)
    {
        editor.ExportVideoRequested += async () =>
        {
            commitPendingEdits();
            var range = CueEditorPlayerLink.For(shell).SelectedRange(source.Artifact.Path);
            await SubtitledExportCoordinator.For(shell).OpenAsync(source.Artifact.Id, range?.Start, range?.End);
        };
    }
    public async Task OpenAsync(MediaEditorSource source, string cuesArtifactId)
    {
        if (opening) return;
        opening = true;
        try
        {
            while (savedVersions.TryGetValue(cuesArtifactId, out var latest)) cuesArtifactId = latest;
            if (window is { } existing && existing.Editor.BaseCuesArtifactId == cuesArtifactId) { existing.Activate(); return; }
            if (!await TryCloseAsync()) return;
            var gateway = SubtitleGateway.For(shell);
            if (gateway.Service is not ISubtitleEditService edits) throw new InvalidOperationException("Dịch vụ chưa hỗ trợ lưu chỉnh sửa phụ đề.");
            var cues = await gateway.Service.LoadCuesAsync(cuesArtifactId);
            var editor = new CueEditorViewModel(edits, cuesArtifactId, cues, source.Artifact.DurationMicroseconds);
            string lastVersion = cuesArtifactId;
            editor.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName != nameof(CueEditorViewModel.LastResult) || editor.LastResult?.CuesArtifactId is not { } savedId || savedId == lastVersion) return;
                savedVersions[lastVersion] = savedId; lastVersion = savedId;
            };
            editor.SeekRequested += async position =>
            {
                try
                {
                    if (!await CueEditorPlayerLink.For(shell).SeekAsync(source.Artifact.Path, position))
                        shell.ReportMessage("Chọn ‘Mở trong player’ trong trình sửa phụ đề để mở video và tua tới cue.");
                }
                catch (Exception error) { shell.ReportError(error); }
            };
            editor.OpenPlayerRequested += async position =>
            {
                try { await CueEditorPlayerLink.For(shell).OpenAsync(shell, source.Artifact.Path, position); }
                catch (Exception error) { shell.ReportError(error); }
            };
            editor.ExportRequested += async files => await SaveExportsAsync(source, files);
            var created = new CueEditorWindow(editor) { Owner = System.Windows.Application.Current.MainWindow };
            BindVideoExport(editor, source, created.CommitPendingEdits);
            window = created; sourceArtifactId = source.Artifact.Id;
            created.Closed += (_, _) => { if (ReferenceEquals(window, created)) window = null; };
            created.Show();
        }
        finally { opening = false; }
    }
    public Task<bool> TryCloseAsync() => window?.TryCloseAsync() ?? Task.FromResult(true);
    public async Task SaveExportsAsync(MediaEditorSource source, IReadOnlyList<ExportedSubtitle> files)
    {
        var storage = await RecordingStorage.Current;
        var exporter = new CueEditorExportService(storage.Store, storage.Leases, storage.Roots, storage.Clock,
            ProcessLivenessProbe.Current, new NativeSaveFileDialog(), new StreamingSaveFileOperations(storage.Roots));
        foreach (var file in files)
        {
            await SubtitleGateway.For(shell).ValidateOutput(source, file);
            if (!await Task.Run(() => exporter.ExportAsync(file))) break;
        }
    }
}
