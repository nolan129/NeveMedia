using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class ResultViewModel : PageViewModel, IDragPayloadProvider
{
    private readonly ISharingController sharing;
    private readonly ResultActions actions;
    private readonly ResultPreviewLease? previewLease;
    private RecordingArtifact? artifact;
    private RetentionInfo? retention;
    private bool visible, working;
    public ResultViewModel(MainViewModel shell, ISharingController sharing, IUserInteraction interaction,
        Func<RecordingArtifact, Task<IDisposable>>? acquirePreview = null) : base(shell)
    {
        this.sharing = sharing;
        MediaEditorGateway.For(shell).RegisterSharing(sharing, acquirePreview);
        actions = new(sharing, interaction);
        if (acquirePreview is not null) previewLease = new(acquirePreview);
        CopyCommand = Command(async () => ReportReceipt(await sharing.CopyForSend(RequiredArtifact), "Copied", "FakeCopied"));
        SaveCommand = Command(async () => ReportReceipt(await sharing.SaveAs(RequiredArtifact), "Saved", "FakeSaved"));
        CopyAndSaveCommand = Command(async () => ReportReceipt(await actions.CopyAndSave(RequiredArtifact), "Copied", "FakeSaved"));
        ExtendCommand = Command(() => Extend(TimeSpan.FromHours(24)), true);
        ExtendSevenDaysCommand = Command(() => Extend(TimeSpan.FromDays(7)), true);
        DeleteCommand = Command(async () =>
        {
            if (await actions.Delete(RequiredArtifact, ClosePreview)) Shell.Report("TemporaryDeleted");
        }, true);
        CopyPathCommand = Command(async () => ReportReceipt(await sharing.CopyPath(RequiredArtifact), "PathCopied", "FakePathCopied"));
        OpenLocationCommand = Command(async () =>
        {
            var receipt = await sharing.OpenLocation(RequiredArtifact);
            if (receipt.Completed && receipt.IsSimulated) Shell.Report("FakeOpenLocation");
        });
        CompressCommand = Command(() => OpenEditor(0));
        TrimCommand = Command(() => OpenEditor(1));
        SaveSrtCommand = SubtitleCommand(() => SaveSubtitles("srt"));
        SaveVttCommand = SubtitleCommand(() => SaveSubtitles("vtt"));
        SaveTxtCommand = SubtitleCommand(() => SaveSubtitles("txt"));
        EditSubtitlesCommand = SubtitleCommand(async () =>
        {
            var id = subtitles!.CuesArtifactId!;
            var source = await SubtitleGateway.For(Shell).Resolve(RequiredArtifact.Id);
            await CueEditorCoordinator.For(Shell).OpenAsync(source, id);
        });
        ExportSubtitledVideoCommand = SubtitleCommand(() => SubtitledExportCoordinator.For(Shell).OpenAsync(RequiredArtifact.Id));
    }
    private SubtitleResult? subtitles;
    private bool showSubtitles, subtitlesFinishing;
    public bool ShowSubtitles => showSubtitles;
    public bool HasSubtitles => subtitles?.CuesArtifactId is not null;
    public string SubtitleStatus => subtitlesFinishing ? "Đang hoàn tất…" : subtitles is null ? "" :
        !subtitles.Succeeded ? "Lỗi: " + subtitles.Error : subtitles.CueCount == 0 ? "Không có lời thoại" : $"Đã có {subtitles.CueCount} câu";
    public AsyncCommand SaveSrtCommand { get; }
    public AsyncCommand SaveVttCommand { get; }
    public AsyncCommand SaveTxtCommand { get; }
    public AsyncCommand EditSubtitlesCommand { get; }
    public AsyncCommand ExportSubtitledVideoCommand { get; }
    private AsyncCommand SubtitleCommand(Func<Task> action) => new(action, Shell.ReportError, () => Available && HasSubtitles);
    private async Task SaveSubtitles(string format)
    {
        var output = subtitles!.Files.Single(f => f.Format == format);
        var source = await SubtitleGateway.For(Shell).Resolve(RequiredArtifact.Id);
        await CueEditorCoordinator.For(Shell).SaveExportsAsync(source, [output]);
    }
    public void BeginSubtitles() { subtitles = null; showSubtitles = subtitlesFinishing = true; NotifySubtitles(); }
    public void SetSubtitles(string mediaId, SubtitleResult result)
    {
        if (artifact?.Id != mediaId) return;
        subtitles = result; showSubtitles = true; subtitlesFinishing = false; NotifySubtitles();
    }
    private void NotifySubtitles()
    {
        Changed(nameof(ShowSubtitles)); Changed(nameof(HasSubtitles)); Changed(nameof(SubtitleStatus));
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public AsyncCommand CompressCommand { get; }
    public AsyncCommand TrimCommand { get; }
    private async Task OpenEditor(int tab)
    {
        var source = RequiredArtifact;
        if (source.IsSimulated) MediaEditorGateway.Open(Shell, new MediaEditorSource(source, "H.264 / AAC · dữ liệu giả lập"), tab);
        else await MediaEditorGateway.Open(Shell, source.Id, tab);
    }
    private AsyncCommand Command(Func<Task> action, bool temporaryOnly = false) => new(async () =>
    {
        working = true; Refresh(); Shell.SharingActivityChanged();
        try { await action(); }
        finally
        {
            working = false;
            RefreshRetention(); Shell.SharingActivityChanged();
            if (visible && Available && previewLease?.IsHeld == false) Enter();
        }
    }, Shell.ReportError, () => Available && !IsWorking && (!temporaryOnly || retention?.IsTemporary == true));
    private void ReportReceipt(ShareReceipt receipt, string realKey, string fakeKey)
    { if (receipt.Completed) Shell.Report(receipt.IsSimulated ? fakeKey : realKey); }
    private async Task Extend(TimeSpan extension)
    { retention = await actions.Extend(RequiredArtifact, extension); Refresh(); Shell.Report("Extended"); }
    public RecordingArtifact? Artifact => artifact;
    public PlayerPlaybackViewModel Preview { get; } = new();
    public string? PreviewPath => visible && Available && artifact is { IsSimulated: false } && previewLease?.IsHeld == true ? artifact.Path : null;
    private RecordingArtifact RequiredArtifact => artifact ?? throw new InvalidOperationException("No result.");
    public bool IsWorking => working || MediaEditorGateway.IsBusy(Shell);
    public bool Available => artifact is not null && retention?.IsDeleted == false;
    public string Duration => artifact is null ? "—" : RecordingMath.FormatDuration(artifact.DurationMicroseconds);
    public string Size => artifact is null ? "—" : UiText.Format(artifact.IsSimulated ? "SimulatedSizeFormat" : "SizeFormat", artifact.Bytes / 1_000_000m);
    public string Resolution => artifact is null ? "—" : $"{artifact.Width} × {artifact.Height}";
    public string KeepUntil => retention is null ? "—" : retention.IsDeleted ? UiText.Get("TemporaryDeleted") :
        !retention.IsTemporary ? UiText.Get("PermanentlySaved") : UiText.Format("KeepUntilFormat", retention.KeepUntil.LocalDateTime);
    public AsyncCommand CopyCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand CopyAndSaveCommand { get; }
    public AsyncCommand ExtendCommand { get; }
    public AsyncCommand ExtendSevenDaysCommand { get; }
    public AsyncCommand DeleteCommand { get; }
    public AsyncCommand CopyPathCommand { get; }
    public AsyncCommand OpenLocationCommand { get; }
    public void Load(RecordingArtifact value)
    {
        ClosePreview(); artifact = value;
        subtitles = null; showSubtitles = subtitlesFinishing = false; NotifySubtitles();
        retention = sharing.GetRetention(value); Refresh();
        if (visible) Enter();
    }
    public void RefreshRetention()
    {
        if (artifact is not null) retention = sharing.GetRetention(artifact);
        Refresh();
    }
    public void Enter()
    {
        visible = true;
        try { RefreshRetention(); _ = OpenPreview(); }
        catch (Exception error) { Shell.ReportError(error); }
    }
    private async Task OpenPreview()
    {
        if (!Available || artifact is not { IsSimulated: false } value || previewLease is null || previewLease.IsHeld) return;
        try { if (await previewLease.Open(value) && visible && artifact?.Id == value.Id) Refresh(); }
        catch (Exception error) { if (visible && artifact?.Id == value.Id) Shell.ReportError(error); }
    }
    public void Leave() { visible = false; ClosePreview(); }
    private void ClosePreview()
    {
        // Close the decoder before dropping the file's operation lease.
        Preview.Dispose(); previewLease?.Dispose(); Refresh();
    }
    private void Refresh()
    {
        foreach (string name in new[] { nameof(Artifact), nameof(Available), nameof(Duration), nameof(Size), nameof(Resolution), nameof(KeepUntil), nameof(PreviewPath), nameof(IsWorking) }) Changed(name);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public ShareDragPayload? PrepareDrag()
    {
        if (!Available || working) return null;
        try { var payload = sharing.DragPayload(RequiredArtifact); if (payload.IsSimulated) Shell.Report("FakeDrag"); return payload; }
        catch (Exception error) { Shell.ReportError(error); return null; }
    }
    public void ReportDragFailure(Exception error) => Shell.ReportError(error);
}
