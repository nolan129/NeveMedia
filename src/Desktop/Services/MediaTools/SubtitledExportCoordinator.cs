using System.IO;
using System.Runtime.CompilerServices;
using NeveMedia.Application;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using NeveMedia.Domain;

namespace NeveMedia.Desktop.Services.MediaTools;

/// <summary>Shared entry point. No AI activity gate or dependency on the compression editor session.</summary>
public sealed class SubtitledExportCoordinator(MainViewModel shell)
{
    private static readonly ConditionalWeakTable<MainViewModel, SubtitledExportCoordinator> instances = new();
    public static SubtitledExportCoordinator For(MainViewModel shell) => instances.GetValue(shell, s => new(s));
    private SubtitledExportWindow? window;
    private string? activeSourceId;
    private bool opening;
    // Optional presentation seam for headless entry-point checks; production always uses the window below.
    public Func<string, long?, long?, Task>? PresentOverride { get; set; }
    public async Task OpenAsync(string sourceArtifactId, long? startUs = null, long? endUs = null)
    {
        if (PresentOverride is { } present) { await present(sourceArtifactId, startUs, endUs); return; }
        if (window is { } existing)
        {
            if (activeSourceId == sourceArtifactId || existing.Export.IsBusy)
            {
                existing.Activate();
                if (activeSourceId != sourceArtifactId)
                    System.Windows.MessageBox.Show(existing, "Đang xuất một video khác. Hãy hoàn tất hoặc hủy tác vụ đó trước khi mở bản xuất mới.", "Xuất video có phụ đề");
                return;
            }
            existing.Close();
        }
        if (opening) return;
        opening = true;
        try
        {
            var media = MediaEditorGateway.For(shell);
            if (!media.Connected) throw new InvalidOperationException("Dịch vụ xuất video chưa sẵn sàng.");
            MediaEditorSource? input = null;
            async Task<SubtitledExportSnapshot> Load(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                input = await media.Resolve(sourceArtifactId);
                if (input.Artifact.Width <= 0 || input.Artifact.Height <= 0)
                    throw new InvalidOperationException("Media nguồn không có hình video sẵn sàng để xuất.");
                var storage = await RecordingStorage.Current;
                string? latest = await Task.Run(() => FindLatestSavedAsync(storage.Store, sourceArtifactId, ct), ct);
                var cues = latest is null ? [] : await SubtitleGateway.For(shell).Service.LoadCuesAsync(latest, ct);
                return new(sourceArtifactId, latest ?? "", cues, input.Artifact.DurationMicroseconds,
                    CueEditorCoordinator.For(shell).HasUnsavedChanges(sourceArtifactId));
            }
            var snapshot = await Load(CancellationToken.None);
            var vm = new SubtitledExportViewModel(media.Service, snapshot, Load, () => Task.FromResult(
                System.Windows.MessageBox.Show(window ?? System.Windows.Application.Current.MainWindow,
                    "Editor có thay đổi chưa lưu. Xuất bằng bản phụ đề đã lưu mới nhất?\nBản nháp vẫn được giữ nguyên. Muốn đưa thay đổi vào video, chọn Không rồi lưu trong editor.",
                    "Xuất bản đã lưu", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question,
                    System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes),
                async result => { await media.ValidateOutput(input!, result); },
                async (result, action) =>
                {
                    var output = await media.ValidateOutput(input!, result);
                    if (action == "player") { PlayerActivation.Open(shell, output.Artifact.Path); return; }
                    var sharing = media.Sharing ?? throw new InvalidOperationException("Dịch vụ chia sẻ chưa sẵn sàng.");
                    _ = action switch
                    {
                        "copy" => await sharing.CopyForSend(output.Artifact),
                        "save" => await sharing.SaveAs(output.Artifact),
                        "location" => await sharing.OpenLocation(output.Artifact),
                        _ => throw new ArgumentException("Thao tác bản xuất không hợp lệ.")
                    };
                }, startUs, endUs) { SourceName = Path.GetFileName(input!.Artifact.Path) };
            var created = new SubtitledExportWindow(vm) { Owner = System.Windows.Application.Current.MainWindow };
            window = created; activeSourceId = sourceArtifactId;
            var owner = created.Owner;
            void GuardOwner(object? sender, System.ComponentModel.CancelEventArgs args)
            {
                if (!vm.IsBusy) return;
                args.Cancel = true; created.Activate();
                shell.ReportMessage("Hãy hủy xuất video có phụ đề và đợi hoàn tất trước khi thoát.");
            }
            if (owner is not null) owner.Closing += GuardOwner;
            created.Closed += (_, _) =>
            {
                if (owner is not null) owner.Closing -= GuardOwner;
                if (ReferenceEquals(window, created)) window = null;
            };
            created.Show();
        }
        catch (Exception error) { shell.ReportMessage("Không thể mở xuất video có phụ đề. " + EditorOutcome.FriendlyError(error.Message)); }
        finally { opening = false; }
    }

    /// <summary>Read a whole saved version, including intentional deletions; never aggregate historical cue rows.</summary>
    public static Task<string?> FindLatestSavedAsync(IArtifactStore store, string sourceId, CancellationToken ct = default) =>
        store.ExecuteAsync(s =>
        {
            var candidates = new List<MediaArtifact>();
            for (int offset = 0; ; offset += 100)
            {
                var page = s.ListArtifacts(offset);
                candidates.AddRange(page.Where(a => a.ParentId == sourceId && a.Kind == ArtifactKind.Subtitle &&
                    a.State == ArtifactState.Ready && Path.GetExtension(a.Path).Equals(".json", StringComparison.OrdinalIgnoreCase)));
                if (page.Count < 100) break;
            }
            string? savedEdit = s.GetSetting("ai.subtitleEditSnapshot." + sourceId);
            return Task.FromResult(candidates.OrderByDescending(a => a.CreatedUtc).ThenByDescending(a => a.Id == savedEdit)
                .ThenByDescending(a => a.Id, StringComparer.Ordinal).FirstOrDefault()?.Id);
        }, ct);
}
