using System.IO;
using System.Windows.Input;
using NeveMedia.Application;
using NeveMedia.Desktop.Mock;
using NeveMedia.Desktop.Services;
using NeveMedia.Domain;

namespace NeveMedia.Desktop.ViewModels;

public sealed record LibraryFileItem(string Id, string Path, string Name, string Kind, string Size,
    string Date, string Status, string Expiry, bool IsReady, DateTimeOffset CreatedUtc = default)
{
    public bool IsSelected { get; set; }
}
public sealed class RecentViewModel : PageViewModel
{
    private readonly IArtifactStore? store;
    private IReadOnlyList<LibraryFileItem> files = [];
    private int filterIndex;
    public RecentViewModel(MainViewModel shell, IArtifactStore? store = null) : base(shell)
    {
        this.store = store;
        if (shell.IsSimulated)
            files = SampleData.Files.Select(f => new LibraryFileItem("", "", f.Name, f.Kind, f.Size, f.Date, f.Status, f.Expiry, false)).ToArray();
        OpenCommand = new RelayCommand(parameter =>
        {
            if (Shell.IsSimulated) { Shell.Navigate("player"); return; }
            try
            {
                var file = parameter as LibraryFileItem ?? files.FirstOrDefault(f => f.IsSelected);
                if (file is null) throw new InvalidOperationException("Chọn một video trong danh sách trước khi mở.");
                if (!file.IsReady) throw new InvalidOperationException("Video chưa Ready hoặc cần khôi phục.");
                Shell.OpenMedia(file.Path);
            }
            catch (Exception error) { Shell.ReportError(error); }
        });
    }
    public int FilterIndex { get => filterIndex; set { if (Set(ref filterIndex, value)) Changed(nameof(Files)); } }
    public IReadOnlyList<LibraryFileItem> Files => filterIndex switch
    {
        1 => files.Where(f => f.Status == "Đã lưu").ToArray(),
        2 => files.Where(f => f.Status == "Bản tạm").ToArray(),
        3 => files.Where(f => f.Status == "Đã mở").ToArray(), _ => files
    };
    public ICommand OpenCommand { get; }
    public async Task RefreshFiles()
    {
        if (store is null) return;
        try
        {
            files = await Task.Run(() => store.ExecuteAsync(s =>
            {
                var result = new List<LibraryFileItem>();
                for (var offset = 0; ; offset += 100)
                {
                    var page = s.ListArtifacts(offset);
                    result.AddRange(page.Where(a => a.State != ArtifactState.Deleted).Select(a => new LibraryFileItem(
                        a.Id, a.Path, Path.GetFileName(a.Path), a.Kind.ToString(), $"{a.Bytes / 1_000_000m:N2} MB",
                        a.CreatedUtc.LocalDateTime.ToString("dd/MM HH:mm"), a.State == ArtifactState.Missing ? "Không còn file" :
                        a.State == ArtifactState.Recoverable ? "Cần khôi phục" : a.Ownership switch
                        { ArtifactOwnership.UserSaved => "Đã lưu", ArtifactOwnership.ImportedReference => "Đã mở", _ => "Bản tạm" },
                        a.Ownership == ArtifactOwnership.ManagedTemporary ? a.RetainUntilUtc?.LocalDateTime.ToString("dd/MM HH:mm") ?? "—" : "—",
                        a.State == ArtifactState.Ready && a.IntegrityStatus == IntegrityStatus.Verified, a.CreatedUtc)));
                    if (page.Count < 100) break;
                }
                return Task.FromResult<IReadOnlyList<LibraryFileItem>>(result.OrderByDescending(f => f.CreatedUtc).ToArray());
            }));
            Changed(nameof(Files));
        }
        catch (Exception error) { Shell.ReportError(error); }
    }
}
