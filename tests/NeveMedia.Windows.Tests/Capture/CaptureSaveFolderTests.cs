namespace NeveMedia.Windows.Tests.Capture;

/// <summary>
/// Regression: Windows "Controlled folder access" blocked creating Pictures\NeveMedia, the exception was swallowed into an
/// invisible status-bar notice, and the Save dialog never opened. Preparing the folder must never prevent the dialog.
/// </summary>
public sealed class CaptureSaveFolderTests
{
    [Fact]
    public void Prepare_creates_a_missing_folder_and_returns_it()
    {
        string folder = Path.Combine(Path.GetTempPath(), "nm-save-" + Guid.NewGuid().ToString("N"), "nested");
        try
        {
            Assert.Equal(folder, CaptureCode.Call("CaptureImageOutput", "TryPrepareFolder", folder));
            Assert.True(Directory.Exists(folder));
        }
        finally { Directory.Delete(Directory.GetParent(folder)!.FullName, true); }
    }

    [Theory]
    [InlineData("Q:\\nm-no-such-drive\\captures")]
    [InlineData("bad\0name")]
    public void Prepare_returns_null_instead_of_throwing_when_the_folder_cannot_be_created(string folder) =>
        Assert.Null(CaptureCode.Call("CaptureImageOutput", "TryPrepareFolder", folder));

    [Fact]
    public void Prepare_returns_null_when_a_file_occupies_the_folder_path()
    {
        string file = Path.Combine(Path.GetTempPath(), "nm-save-file-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, "x");
        try { Assert.Null(CaptureCode.Call("CaptureImageOutput", "TryPrepareFolder", Path.Combine(file, "sub"))); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Blocked_writes_explain_controlled_folder_access_but_other_errors_do_not()
    {
        string blocked = (string)CaptureCode.Call("CaptureImageOutput", "DescribeSaveError", new UnauthorizedAccessException("Access to the path is denied."))!;
        Assert.Contains("Access to the path is denied.", blocked);
        Assert.Contains("Truy cập thư mục được kiểm soát", blocked);
        string other = (string)CaptureCode.Call("CaptureImageOutput", "DescribeSaveError", new IOException("Disk full."))!;
        Assert.Contains("Disk full.", other);
        Assert.DoesNotContain("Truy cập thư mục được kiểm soát", other);
    }
}
