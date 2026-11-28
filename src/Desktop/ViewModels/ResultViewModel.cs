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
        CreateSubtitlesCommand = new RelayCommand(_ => SubtitleGateway.For(Shell).RecordedJobs.Start(RequiredArtifact.Id),
            _ => Available && !SubtitlesBusy && subtitleJob?.HasAudio == true);
        CancelSubtitlesCommand = new RelayCommand(_ => SubtitleGateway.For(Shell).RecordedJobs.Cancel(RequiredArtifact.Id), _ => SubtitlesBusy);
        SubtitleModelsCommand = new RelayCommand(_ => SubtitleGateway.For(Shell).OpenModels());
        SubtitleGateway.For(Shell).RecordedJobs.Changed += id => { if (artifact?.Id == id) NotifySubtitles(); };
        SaveSrtCommand = SubtitleCommand(() => SaveSubtitles("srt"));
        SaveVttCommand = SubtitleCommand(() => SaveSubtitles("vtt"));
        SaveTxtCommand = SubtitleCommand(() => SaveSubtitles("txt"));
        EditSubtitlesCommand = SubtitleCommand(async () =>
        {
            var id = subtitleJob!.Result!.CuesArtifactId!;
            var source = await SubtitleGateway.For(Shell).Resolve(RequiredArtifact.Id);
            await CueEditorCoordinator.For(Shell).OpenAsync(source, id);
        });
        ExportSubtitledVideoCommand = SubtitleCommand(() => SubtitledExportCoordinator.For(Shell).OpenAsync(RequiredArtifact.Id));
    }
    private RecordedSubtitleJob? subtitleJob => artifact is null ? null : SubtitleGateway.For(Shell).RecordedJobs.Find(artifact.Id);
    public bool ShowSubtitles => artifact is not null;
    public bool HasSubtitles => !SubtitlesBusy && subtitleJob?.Result is { Succeeded: true, CuesArtifactId: not null };
    public bool SubtitlesBusy => subtitleJob?.IsBusy == true;
    public bool ShowCreateSubtitles => !SubtitlesBusy;
    public bool SubtitlesNeedSetup => !SubtitlesBusy && subtitleJob?.NeedsSetup == true;
    public string SubtitleStatus => subtitleJob?.Status ?? "Chưa tạo";
    public string CreateSubtitlesLabel => subtitleJob?.State switch
    {
        RecordedSubtitleState.Completed => "Tạo lại", RecordedSubtitleState.Failed or RecordedSubtitleState.Cancelled => "Thử lại", _ => "Tạo phụ đề"
    };
    public double SubtitleProgressPercent => (subtitleJob?.Progress?.Fraction ?? 0) * 100;
    public bool SubtitleIndeterminate => (subtitleJob?.Progress?.Fraction ?? 0) <= 0;
    public string SubtitleProgressText
    {
        get
        {
            string stage = subtitleJob?.Progress?.Stage ?? "";
            string phase = stage switch { "translate" => "Dịch", "asr" or "vad" or "decode" => "Nhận dạng giọng nói", _ => stage };
            return phase + (SubtitleIndeterminate ? " · đang chạy" : $" · {SubtitleProgressPercent:0}%");
        }
    }
    public string SubtitleElapsed => $"Thời gian đã chạy: {subtitleJob?.Elapsed.ToString(@"hh\:mm\:ss") ?? "00:00:00"}";
    public RelayCommand CreateSubtitlesCommand { get; }
    public RelayCommand CancelSubtitlesCommand { get; }
    public RelayCommand SubtitleModelsCommand { get; }
    public AsyncCommand SaveSrtCommand { get; }
    public AsyncCommand SaveVttCommand { get; }
    public AsyncCommand SaveTxtCommand { get; }
    public AsyncCommand EditSubtitlesCommand { get; }
    public AsyncCommand ExportSubtitledVideoCommand { get; }
    private AsyncCommand SubtitleCommand(Func<Task> action) => new(action, Shell.ReportError, () => Available && HasSubtitles);
    private async Task SaveSubtitles(string format)
    {
        var output = subtitleJob!.Result!.Files.Single(f => f.Format == format);
        var source = await SubtitleGateway.For(Shell).Resolve(RequiredArtifact.Id);
        await CueEditorCoordinator.For(Shell).SaveExportsAsync(source, [output]);
    }
    private void NotifySubtitles()
    {
        foreach (var name in new[] { nameof(ShowSubtitles), nameof(HasSubtitles), nameof(SubtitleStatus), nameof(SubtitlesBusy),
            nameof(ShowCreateSubtitles), nameof(SubtitlesNeedSetup), nameof(CreateSubtitlesLabel), nameof(SubtitleProgressPercent),
            nameof(SubtitleIndeterminate), nameof(SubtitleProgressText), nameof(SubtitleElapsed) }) Changed(name);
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
        SubtitleGateway.For(Shell).RecordedJobs.Register(value, true); NotifySubtitles();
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
