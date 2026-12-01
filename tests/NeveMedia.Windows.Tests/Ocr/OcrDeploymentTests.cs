namespace NeveMedia.Windows.Tests.Ocr;

public class OcrDeploymentTests
{
    [Fact]
    public void DesktopOutputContainsTransitiveX64TesseractLibraries()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "NeveMedia.sln"))) root = root.Parent;
        Assert.NotNull(root);
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string output = Path.Combine(root.FullName, "src", "Desktop", "bin", configuration, "net10.0-windows10.0.19041.0");
        foreach (string file in new[] { "NeveMedia.Desktop.dll", "Tesseract.dll", "x64/tesseract50.dll", "x64/leptonica-1.82.0.dll" })
            Assert.True(File.Exists(Path.Combine(output, file)), $"Thiếu {file} trong {output}; chạy dotnet build NeveMedia.sln trước.");
    }
}
