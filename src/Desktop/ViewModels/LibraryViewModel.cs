using System.IO;
using System.Windows.Input;
using NeveMedia.Application;
using NeveMedia.Application.Library;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Domain;

using NeveMedia.Desktop.Services.MediaTools;

namespace NeveMedia.Desktop.ViewModels;

public sealed class LibraryFileItem : ObservableObject
{
    private bool selected;
    private readonly RecentViewModel owner;
    public LibraryFileItem(LibraryRow row, RecentViewModel owner)
    {
        Row = row; this.owner = owner;
        EditCommand = owner.RowCommand(this, LibraryAction.Edit, () => IsReady);
        OpenCommand = owner.RowCommand(this, LibraryAction.Play, () => IsReady);
        CopyCommand = owner.RowCommand(this, LibraryAction.Copy, () => IsReady);
        SaveCommand = owner.RowCommand(this, LibraryAction.Save, () => IsReady && IsTemporary);
        LocationCommand = owner.RowCommand(this, LibraryAction.Location, () => IsReady);
        PathCommand = owner.RowCommand(this, LibraryAction.Path, () => IsReady);
        ExtendDayCommand = owner.RowCommand(this, LibraryAction.ExtendDay, () => IsReady && IsTemporary);
        ExtendWeekCommand = owner.RowCommand(this, LibraryAction.ExtendWeek, () => IsReady && IsTemporary);
        DeleteCommand = owner.RowCommand(this, LibraryAction.Delete, () => true);
        RecycleCommand = owner.RowCommand(this, LibraryAction.Recycle, () => !Row.Missing);
    }
    public LibraryRow Row { get; }
    public string Id => Row.Artifact.Id;
    public string Path => Row.Artifact.Path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Kind => UiText.Get(Row.Artifact.Kind switch
    { ArtifactKind.Video => "LibraryVideo", ArtifactKind.Audio => "LibraryAudio", ArtifactKind.Subtitle => "LibrarySubtitle", _ => "LibraryOther" });
    public string Size => RecentViewModel.FormatBytes(Row.Artifact.Bytes);
    public string Date => Row.Time.LocalDateTime.ToString("dd/MM HH:mm");
    public string Status => Row.Status;
    public string Expiry => Row.Expiry(DateTimeOffset.UtcNow);
    public bool IsReady => Row.Available;
    public bool IsTemporary => Row.Temporary;
    public bool IsSelected { get => selected; set { if (Set(ref selected, value)) owner.SelectionChanged(); } }
    public AsyncCommand EditCommand { get; }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand CopyCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand LocationCommand { get; }
    public AsyncCommand PathCommand { get; }
    public AsyncCommand ExtendDayCommand { get; }
    public AsyncCommand ExtendWeekCommand { get; }
    public AsyncCommand DeleteCommand { get; }
    public AsyncCommand RecycleCommand { get; }
}
public enum LibraryAction { Edit, Play, Copy, Save, Location, Path, ExtendDay, ExtendWeek, Delete, Recycle }

public sealed class RecentViewModel : PageViewModel
{
    private readonly LibraryService? library;
    private readonly ISharingController? sharing;
    private readonly IUserInteraction? interaction;
    private readonly Func<Task>? cleanup;
    private readonly List<LibraryCursor?> history = [null];
    private LibraryPage? page;
    private IReadOnlyList<LibraryFileItem> files = [];
    private LibraryFileItem? selectedFile;
    private CancellationTokenSource? query;
    private int filterIndex, pageIndex;
    private string search = "", status = "";
    private bool loading, acting;
    public RecentViewModel(MainViewModel shell, IArtifactStore? store = null, ISharingController? sharing = null,
        IUserInteraction? interaction = null, Func<Task>? cleanup = null) : base(shell)
    {
        this.sharing = sharing; this.interaction = interaction; this.cleanup = cleanup;
        if (store is not null)
        {
            library = new(store, new SystemClock(), new LibraryDiskFiles());
            LibraryPlayerObserver.Register(shell, library);
        }
        EditCommand = SelectedCommand(LibraryAction.Edit, f => f.IsReady);
        OpenCommand = SelectedCommand(LibraryAction.Play, f => f.IsReady);
        CopyCommand = SelectedCommand(LibraryAction.Copy, f => f.IsReady);
        SaveCommand = SelectedCommand(LibraryAction.Save, f => f.IsReady && f.IsTemporary);
        LocationCommand = SelectedCommand(LibraryAction.Location, f => f.IsReady);
        PathCommand = SelectedCommand(LibraryAction.Path, f => f.IsReady);
        ExtendDayCommand = SelectedCommand(LibraryAction.ExtendDay, f => f.IsReady && f.IsTemporary);
        ExtendWeekCommand = SelectedCommand(LibraryAction.ExtendWeek, f => f.IsReady && f.IsTemporary);
        RecycleCommand = SelectedCommand(LibraryAction.Recycle, f => !f.Row.Missing);
        RecycleCheckedCommand = new(RecycleChecked, Fail, () => CanAct && files.Any(f => f.IsSelected && !f.Row.Missing));
        DeleteCommand = new(DeleteSelected, Fail, () => CanAct && files.Any(f => f.IsSelected));
        RefreshCommand = new(() => RefreshFiles(), Fail, () => !IsWorking && library is not null);
        NextCommand = new(async () =>
        {
            if (page?.Next is not { } next) return;
            if (history.Count > pageIndex + 1) history.RemoveRange(pageIndex + 1, history.Count - pageIndex - 1);
            history.Add(next); pageIndex++; await Load(false);
        }, Fail, () => !IsWorking && page?.Next is not null);
        PreviousCommand = new(async () => { pageIndex--; await Load(false); }, Fail, () => !IsWorking && pageIndex > 0);
        CleanupCommand = new(async () =>
        {
            acting = true; Notify();
            try { await cleanup!(); await RefreshFiles(); }
            finally { acting = false; Notify(); }
        }, Fail, () => CanAct && cleanup is not null && page?.CleanupCount > 0);
    }
    private bool CanAct => library is not null && sharing is not null && !IsWorking;
    public bool IsWorking => loading || acting;
    public bool IsEmpty => !loading && files.Count == 0;
    public IReadOnlyList<LibraryFileItem> Files => files;
    public LibraryFileItem? SelectedFile
    {
        get => selectedFile;
        set { if (Set(ref selectedFile, value)) { Changed(nameof(ShowPlaybackActions)); CommandManager.InvalidateRequerySuggested(); } }
    }
    public bool ShowPlaybackActions => SelectedFile?.Row.Missing != true;
    public int FilterIndex { get => filterIndex; set { if (value is >= 0 and <= 3 && Set(ref filterIndex, value)) _ = Load(true); } }
    public string SearchText { get => search; set { if (Set(ref search, value)) _ = Load(true, debounce: true); } }
    public string Status { get => status; private set => Set(ref status, value); }
    public string AllLabel => UiText.Format("LibraryAllCount", page?.All ?? 0);
    public string SavedLabel => UiText.Format("LibrarySavedCount", page?.Saved ?? 0);
    public string TemporaryLabel => UiText.Format("LibraryTemporaryCount", page?.Temporary ?? 0);
    public string OpenedLabel => UiText.Format("LibraryOpenedCount", page?.Opened ?? 0);
    public string PageLabel => UiText.Format("LibraryPage", pageIndex + 1, page?.Matching ?? 0);
    public string CleanupLabel => UiText.Format("LibraryCleanupCount", page?.CleanupCount ?? 0, FormatBytes(page?.CleanupBytes ?? 0));
    public AsyncCommand EditCommand { get; }
    public AsyncCommand OpenCommand { get; }
    public AsyncCommand CopyCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand LocationCommand { get; }
    public AsyncCommand PathCommand { get; }
    public AsyncCommand ExtendDayCommand { get; }
    public AsyncCommand ExtendWeekCommand { get; }
    public AsyncCommand RecycleCommand { get; }
    public AsyncCommand DeleteCommand { get; }
    public AsyncCommand RecycleCheckedCommand { get; }
    // Header check box: tick = select every row on the page, untick = clear. Mixed selection reads as unchecked, so one click selects all.
    public bool AllSelected
    {
        get => files.Count > 0 && files.All(f => f.IsSelected);
        set { foreach (var f in files) f.IsSelected = value; }
    }
    internal void SelectionChanged() { Changed(nameof(AllSelected)); CommandManager.InvalidateRequerySuggested(); }
    public AsyncCommand RefreshCommand { get; }
    public AsyncCommand NextCommand { get; }
    public AsyncCommand PreviousCommand { get; }
    public AsyncCommand CleanupCommand { get; }
    public Task RefreshFiles() => Load(true);
    public async Task<IReadOnlyList<LibraryFileItem>> GetMenuFiles()
    {
        if (library is null) return [];
        var latest = await Task.Run(() => library.QueryAsync());
        return latest.Rows.Take(10).Select(row => new LibraryFileItem(row, this)).ToArray();
    }
    private async Task Load(bool reset, bool debounce = false)
    {
        query?.Cancel();
        var request = new CancellationTokenSource(); query = request;
        if (reset) { history.Clear(); history.Add(null); pageIndex = 0; }
        loading = true; Notify();
        try
        {
            if (debounce) await Task.Delay(300, request.Token);
            if (library is null) { files = []; page = null; return; }
            var tab = (LibraryTab)filterIndex; var term = search; var cursor = history[pageIndex];
            var result = await Task.Run(() => library.QueryAsync(tab, term, cursor, request.Token), request.Token);
            if (request.IsCancellationRequested) return;
            page = result; files = result.Rows.Select(r => new LibraryFileItem(r, this)).ToArray(); SelectedFile = null;
            Status = "";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { if (!request.IsCancellationRequested) Fail(error); }
        finally
        {
            if (ReferenceEquals(query, request)) { query = null; loading = false; Notify(); }
            request.Dispose();
        }
    }
    internal AsyncCommand RowCommand(LibraryFileItem item, LibraryAction action, Func<bool> enabled) =>
        new(() => Execute(item, action), Fail, () => CanAct && enabled());
    private AsyncCommand SelectedCommand(LibraryAction action, Func<LibraryFileItem, bool> enabled) =>
        new(() => Execute(SelectedFile!, action), Fail, () => CanAct && SelectedFile is { } f && enabled(f));
    private async Task Execute(LibraryFileItem item, LibraryAction action)
    {
        if (action == LibraryAction.Delete) { await DeleteItems([item]); return; }
        if (action == LibraryAction.Recycle && interaction?.Confirm("LibraryConfirmRecycle") != true) return;
        acting = true; Notify();
        string? message = null;
        try
        {
            if (action == LibraryAction.Recycle)
            {
                await RecycleOne(item);
                message = UiText.Get("LibraryRecycled");
            }
            else
            {
                var a = await Task.Run(() => library!.GetAvailableAsync(item.Id));
                var video = a.Streams.FirstOrDefault(s => s.Type == "video");
                var artifact = new RecordingArtifact(a.Id, a.Path, a.DurationUs, a.Bytes, video?.Width ?? 0, video?.Height ?? 0, false);
                ShareReceipt? receipt = null;
                switch (action)
                {
                    case LibraryAction.Edit: await MediaEditorGateway.Open(Shell, a.Id); break;
                    case LibraryAction.Play: PlayerActivation.Open(Shell, a.Path); break;
                    case LibraryAction.Copy: receipt = await sharing!.CopyForSend(artifact); break;
                    case LibraryAction.Save: receipt = await sharing!.SaveAs(artifact); break;
                    case LibraryAction.Location: receipt = await sharing!.OpenLocation(artifact); break;
                    case LibraryAction.Path: receipt = await sharing!.CopyPath(artifact); break;
                    case LibraryAction.ExtendDay: await sharing!.ExtendRetention(artifact, TimeSpan.FromHours(24)); break;
                    case LibraryAction.ExtendWeek: await sharing!.ExtendRetention(artifact, TimeSpan.FromDays(7)); break;
                }
                if (receipt?.Completed == false && action != LibraryAction.Save) throw new InvalidOperationException(UiText.Get("LibraryActionFailed"));
                if (receipt is null || receipt.Completed) message = UiText.Get("LibraryActionDone");
            }
        }
        finally { await RefreshFiles(); acting = false; Notify(); }
        if (message is not null) { Status = message; Shell.ReportMessage(message); }
    }
    private Task RecycleOne(LibraryFileItem f)
    {
        if (f.IsTemporary)
        {   // managed temporary clip: delete through the share/cleanup service (respects leases and the clipboard)
            var a = f.Row.Artifact;
            return sharing!.DeleteTemporary(new(a.Id, a.Path, a.DurationUs, a.Bytes, 0, 0, false));
        }
        return Task.Run(() => LibraryWindowsOperations.Recycle(library!, f.Id));
    }
    private async Task RecycleChecked()
    {
        var items = files.Where(f => f.IsSelected && !f.Row.Missing).ToArray();
        if (items.Length == 0 || interaction?.Confirm("LibraryConfirmRecycle") != true) return;
        acting = true; Notify();
        var errors = new List<string>(); int done = 0;
        try
        {
            foreach (var f in items)
            {
                try { await RecycleOne(f); done++; }
                catch (Exception error) { errors.Add(f.Name + ": " + error.Message); }
            }
        }
        finally { await RefreshFiles(); acting = false; Notify(); }
        Status = UiText.Format("LibraryDeleteSummary", done, errors.Count) + (errors.Count == 0 ? "" : " " + string.Join("; ", errors));
        Shell.ReportMessage(Status);
    }
    private Task DeleteSelected() => DeleteItems(files.Where(f => f.IsSelected).ToArray());
    private async Task DeleteItems(IReadOnlyList<LibraryFileItem> items)
    {
        if (items.Count == 0 || interaction?.Confirm("LibraryConfirmDelete") != true) return;
        acting = true; Notify();
        var errors = new List<string>(); int removed = 0;
        try
        {
            foreach (var f in items)
            {
                try
                {
                    if (f.IsTemporary && !f.Row.Missing)
                    {
                        var a = f.Row.Artifact;
                        await sharing!.DeleteTemporary(new(a.Id, a.Path, a.DurationUs, a.Bytes, 0, 0, false));
                    }
                    else await Task.Run(() => library!.RemoveFromListAsync(f.Id));
                    removed++;
                }
                catch (Exception error) { errors.Add(f.Name + ": " + error.Message); }
            }
        }
        finally { await RefreshFiles(); acting = false; Notify(); }
        Status = UiText.Format("LibraryDeleteSummary", removed, errors.Count) + (errors.Count == 0 ? "" : " " + string.Join("; ", errors));
        Shell.ReportMessage(Status);
    }
    private void Fail(Exception error) { Status = error.Message; Shell.ReportError(error); }
    private void Notify()
    {
        foreach (string name in new[] { nameof(Files), nameof(AllSelected), nameof(IsWorking), nameof(IsEmpty), nameof(AllLabel), nameof(SavedLabel),
            nameof(TemporaryLabel), nameof(OpenedLabel), nameof(PageLabel), nameof(CleanupLabel) }) Changed(name);
        CommandManager.InvalidateRequerySuggested();
    }
    public static string FormatBytes(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000m:N2} GB" :
        bytes >= 1_000_000 ? $"{bytes / 1_000_000m:N2} MB" : bytes >= 1000 ? $"{bytes / 1000m:N1} KB" : $"{bytes} B";
}
