using System.ComponentModel;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Services.MediaTools;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class PlayerPlaybackViewModel
{
    private SubtitleGateway? aiGateway;
    private SubtitleJobViewModel? subtitleJob;
    private bool ownsSubtitleJob;
    private AsyncCommand? generateSubtitles;
    private RelayCommand? cancelSubtitles;
    private AsyncCommand? exportSubtitledVideo;
    public AsyncCommand ExportSubtitledVideoCommand => exportSubtitledVideo ??= new(async () =>
    {
        if (editorShell is null || !HasMedia) return;
        string path = filePath;
        var range = HasSelection ? (Start: SelectionIn, End: SelectionOut) : ((long Start, long End)?)null;
        var source = await MediaEditorGateway.For(editorShell).ResolvePlaying(path, Snapshot.DurationUs);
        if (!string.Equals(path, filePath, StringComparison.OrdinalIgnoreCase)) return;
        await SubtitledExportCoordinator.For(editorShell).OpenAsync(source.Artifact.Id, range?.Start, range?.End);
    }, Fail, () => HasMedia && editorShell is not null);
    private string? pendingGeneratedSubtitle;
    private long subtitleMediaGeneration;
    public SubtitleJobViewModel? SubtitleJob => subtitleJob;
    public AsyncCommand GenerateSubtitlesCommand => generateSubtitles ??= new(GeneratePlayerSubtitles, Fail,
        () => HasMedia && aiGateway?.Connected == true && subtitleJob?.CanEdit == true && !aiGateway.OtherFileJobBusy(subtitleJob) && !aiGateway.RecordedJobs.IsBusy);
    public RelayCommand CancelSubtitlesCommand => cancelSubtitles ??= new(_ => subtitleJob?.State.Cancel(), _ => ownsSubtitleJob && subtitleJob?.State.IsBusy == true);
    private void ConnectSubtitles(MainViewModel shell)
    {
        DisconnectSubtitles();
        aiGateway = SubtitleGateway.For(shell);
        cueEditorLink = CueEditorPlayerLink.For(shell); cueEditorLink.Register(this);
        subtitleJob = aiGateway.PlayerJob ?? new(shell, false);
        aiGateway.PlayerJob = subtitleJob;
        subtitleJob.PropertyChanged += SubtitlesChanged;
        Changed(nameof(SubtitleJob));
    }
    private void SubtitlesChanged(object? sender, PropertyChangedEventArgs args) { Changed(nameof(SubtitleJob)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    private async Task GeneratePlayerSubtitles()
    {
        if (subtitleJob is null || aiGateway is null || !HasMedia) return;
        var job = subtitleJob; var gateway = aiGateway;
        var originalPath = filePath;
        long originalGeneration = subtitleMediaGeneration;
        ownsSubtitleJob = true;
        try
        {
            await job.LoadPath(originalPath, Snapshot.DurationUs);
            if (originalGeneration != subtitleMediaGeneration || originalPath != filePath || !ReferenceEquals(gateway, aiGateway)) return;
            await job.GenerateAsync();
            if (originalGeneration != subtitleMediaGeneration || originalPath != filePath || !ReferenceEquals(gateway, aiGateway) || !job.HasOutput) return;
            foreach (var subtitle in job.Files.Where(f => f.Format.Equals("srt", StringComparison.OrdinalIgnoreCase)))
            {
                if (originalGeneration != subtitleMediaGeneration || originalPath != filePath || !ReferenceEquals(gateway, aiGateway)) return;
                await Required.AddSubtitle(subtitle.Path);
            }
            // AddSubtitle uses mpv sub-add. Never seek/reopen/pause/play the source during AI work.
        }
        finally { ownsSubtitleJob = false; }
    }
    public async Task LoadGeneratedSubtitle(string path)
    {
        pendingGeneratedSubtitle = path;
        await FlushGeneratedSubtitle();
    }
    private async Task FlushGeneratedSubtitle()
    {
        // The UI snapshot can still describe the previous clip until its Dispatcher event runs.
        // Consult the service snapshot before sub-add so a queued activation never targets that clip.
        if (player is null || player.Snapshot.State is not (PlayerState.Playing or PlayerState.Paused or PlayerState.Ended) ||
            !string.Equals(player.Snapshot.Path, filePath, StringComparison.OrdinalIgnoreCase) || pendingGeneratedSubtitle is not { } path) return;
        pendingGeneratedSubtitle = null;
        try { await Required.AddSubtitle(path); }
        catch (Exception error) { Fail(error); }
    }
    private void CancelPlayerSubtitleJob() { if (ownsSubtitleJob) subtitleJob?.State.Cancel(); }
    private void DisconnectSubtitles()
    {
        CancelPlayerSubtitleJob();
        cueEditorLink?.Unregister(this); cueEditorLink = null; pendingCueSeek = null;
        pendingGeneratedSubtitle = null;
        if (subtitleJob is not null) subtitleJob.PropertyChanged -= SubtitlesChanged;
        subtitleJob = null; aiGateway = null;
    }
}
