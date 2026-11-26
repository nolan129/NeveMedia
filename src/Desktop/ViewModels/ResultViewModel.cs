using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed class ResultViewModel : PageViewModel, IDragPayloadProvider
{
    private readonly ISharingController sharing;
    private readonly IUserInteraction interaction;
    private RecordingArtifact? artifact;
    private RetentionInfo? retention;
    public ResultViewModel(MainViewModel shell, ISharingController sharing, IUserInteraction interaction) : base(shell)
    {
        this.sharing = sharing; this.interaction = interaction;
        CopyCommand = new(async () => { var receipt = await sharing.CopyForSend(RequiredArtifact); if (receipt.Completed) Shell.Report(receipt.IsSimulated ? "FakeCopied" : "Copied"); }, Shell.ReportError, () => Available);
        SaveCommand = new(async () => { var receipt = await sharing.SaveAs(RequiredArtifact); if (receipt.Completed) Shell.Report(receipt.IsSimulated ? "FakeSaved" : "Saved"); }, Shell.ReportError, () => Available);
        ExtendCommand = new(async () => { retention = await sharing.ExtendRetention(RequiredArtifact); Refresh(); Shell.Report("Extended"); }, Shell.ReportError, () => Available);
        DeleteCommand = new(async () => {
            if (!interaction.Confirm("ConfirmDeleteTemporary")) return;
            await sharing.DeleteTemporary(RequiredArtifact); retention = sharing.GetRetention(RequiredArtifact); Refresh(); Shell.Report("TemporaryDeleted");
        }, Shell.ReportError, () => Available && retention?.IsTemporary == true);
        CopyPathCommand = new(async () => { var receipt = await sharing.CopyPath(RequiredArtifact); if (receipt.Completed) Shell.Report(receipt.IsSimulated ? "FakePathCopied" : "PathCopied"); }, Shell.ReportError, () => Available);
        OpenLocationCommand = new(async () => { var receipt = await sharing.OpenLocation(RequiredArtifact); if (receipt.Completed && receipt.IsSimulated) Shell.Report("FakeOpenLocation"); }, Shell.ReportError, () => Available);
    }
    public RecordingArtifact? Artifact => artifact;
    // Only the finalized, available result may enter the decoder; fake artifacts are never opened.
    public PlayerPlaybackViewModel Preview { get; } = new();
    public string? PreviewPath => retention?.IsDeleted == false && artifact is { IsSimulated: false } && Shell.State == RecordingState.Ready ? artifact.Path : null;
    private RecordingArtifact RequiredArtifact => artifact ?? throw new InvalidOperationException("No result.");
    public bool Available => artifact is not null && retention?.IsDeleted == false &&
        (artifact.IsSimulated || sharing is not FakeSharingController);
    public string Duration => artifact is null ? "—" : RecordingMath.FormatDuration(artifact.DurationMicroseconds);
    public string Size => artifact is null ? "—" : UiText.Format(artifact.IsSimulated ? "SimulatedSizeFormat" : "SizeFormat", artifact.Bytes / 1_000_000m);
    public string Resolution => artifact is null ? "—" : $"{artifact.Width} × {artifact.Height}";
    public string KeepUntil => retention is null ? "—" : retention.IsDeleted ? UiText.Get("TemporaryDeleted") : UiText.Format("KeepUntilFormat", retention.KeepUntil.LocalDateTime);
    public AsyncCommand CopyCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand ExtendCommand { get; }
    public AsyncCommand DeleteCommand { get; }
    public AsyncCommand CopyPathCommand { get; }
    public AsyncCommand OpenLocationCommand { get; }
    public void Load(RecordingArtifact value)
    {
        artifact = value;
        if (!value.IsSimulated && sharing is FakeSharingController)
        {
            retention = null; Refresh(); _ = LoadRecordingRetention(value); return;
        }
        retention = sharing.GetRetention(value); Refresh();
    }
    private async Task LoadRecordingRetention(RecordingArtifact value)
    {
        try
        {
            var storage = await Services.Recording.RecordingStorage.Current;
            var stored = await storage.Store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(value.Id)));
            if (artifact?.Id != value.Id) return;
            if (stored?.State != NeveMedia.Domain.ArtifactState.Ready || stored.RetainUntilUtc is null)
                throw new InvalidOperationException("Bản quay chưa sẵn sàng.");
            retention = new(stored.RetainUntilUtc.Value, true); Refresh();
        }
        catch (Exception error) { Shell.ReportError(error); }
    }
    private void Refresh()
    {
        foreach (string name in new[] { nameof(Artifact), nameof(Available), nameof(Duration), nameof(Size), nameof(Resolution), nameof(KeepUntil), nameof(PreviewPath) }) Changed(name);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public ShareDragPayload? PrepareDrag()
    {
        if (!Available) return null;
        try { var payload = sharing.DragPayload(RequiredArtifact); if (payload.IsSimulated) Shell.Report("FakeDrag"); return payload; }
        catch (Exception error) { Shell.ReportError(error); return null; }
    }
    public void ReportDragFailure(Exception error) => Shell.ReportError(error);
}
