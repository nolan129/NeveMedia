using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Windows.Tests.Ocr;

public sealed class TesseractDataTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "NeveMedia-Ocr-" + Guid.NewGuid().ToString("N"));
    public TesseractDataTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Fact]
    public void DefaultPathIsLocalAppDataAndCustomPathIsNormalized()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NeveMedia", "Ocr", "tessdata"), TesseractData.GetDefaultDirectory());
        Assert.Equal(Path.GetFullPath(directory), new TesseractData(directory).DataDirectory);
        Assert.Equal(new[] { "vie", "eng" }, TesseractData.RequiredFiles(OcrLanguage.Auto));
        Assert.Equal(new[] { "vie", "eng" }, TesseractData.RequiredFiles(OcrLanguage.Vietnamese));
        Assert.Equal(new[] { "eng" }, TesseractData.RequiredFiles(OcrLanguage.English));
        Assert.Empty(TesseractData.RequiredFiles(OcrLanguage.Chinese));
        Assert.Throws<ArgumentOutOfRangeException>(() => TesseractData.ExpectedHash("../bad"));
    }

    [Fact]
    public void FakeFileRequiresExactHashAndMissingOrCorruptFileIsNotReady()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("fake traineddata");
        string path = Path.Combine(directory, "eng.traineddata");
        Assert.False(TesseractData.HasValidHash(path, Hash(bytes)));
        File.WriteAllBytes(path, bytes);
        Assert.True(TesseractData.HasValidHash(path, Hash(bytes).ToLowerInvariant()));
        Assert.False(TesseractData.HasValidHash(path, new string('0', 64)));
        Assert.False(new TesseractData(directory).IsReady(OcrLanguage.English));
    }

    [Fact]
    public async Task VerifiedDownloadPublishesCompleteFileAndReportsBytes()
    {
        byte[] bytes = new byte[200_000]; Random.Shared.NextBytes(bytes);
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(bytes) })));
        var updates = new List<OcrProgress>();
        string path = Path.Combine(directory, "eng.traineddata");
        File.WriteAllText(path, "old version");
        await new TesseractData(directory, client).DownloadAsync("eng", path, Hash(bytes), new InlineProgress(updates.Add), default);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(0, updates[0].BytesReceived);
        Assert.Equal(bytes.Length, updates[^1].BytesReceived);
        Assert.Equal(bytes.Length, updates[^1].TotalBytes);
        Assert.True(updates.Zip(updates.Skip(1)).All(pair => pair.First.BytesReceived <= pair.Second.BytesReceived));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task HashMismatchPreservesDestinationAndRemovesTemporaryFile()
    {
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent([1, 2, 3]) })));
        string path = Path.Combine(directory, "eng.traineddata"); File.WriteAllText(path, "old version");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new TesseractData(directory, client)
            .DownloadAsync("eng", path, new string('0', 64), null, default));
        Assert.Contains("SHA-256", error.Message);
        Assert.Equal("old version", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task CancellationDuringDownloadPreservesDestinationAndRemovesTemporaryFile()
    {
        using var cts = new CancellationTokenSource();
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(new byte[200_000]) })));
        string path = Path.Combine(directory, "eng.traineddata"); File.WriteAllText(path, "old version");
        var progress = new InlineProgress(p => { if (p.BytesReceived > 0) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new TesseractData(directory, client)
            .DownloadAsync("eng", path, new string('0', 64), progress, cts.Token));
        Assert.Equal("old version", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task NetworkFailureHasActionableVietnameseMessage()
    {
        using var client = new HttpClient(new Handler((_, _) => throw new HttpRequestException("offline")));
        var error = await Assert.ThrowsAsync<IOException>(() => new TesseractData(directory, client).EnsureAsync(OcrLanguage.Vietnamese));
        Assert.Contains("Không thể tải dữ liệu OCR vie", error.Message);
        Assert.Contains("English/中文", error.Message);
        Assert.Empty(Directory.GetFiles(directory));
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class InlineProgress(Action<OcrProgress> report) : IProgress<OcrProgress>
    {
        public void Report(OcrProgress value) => report(value);
    }
}
