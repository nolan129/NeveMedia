using System.Security.Cryptography;

namespace NeveMedia.Infrastructure.Ocr;

public sealed class TesseractData
{
    // Source: https://github.com/tesseract-ocr/tessdata_fast/raw/main/{vie,eng}.traineddata
    // 2026-12-02: sandbox denied the required upstream download. Pins below were read from
    // LM-Kit's tessdata-fast mirror (commit 83ff76b97461395f257255720bf7f3957606dbb5),
    // NOT computed from an upstream download in this session. Verify upstream before release:
    // https://huggingface.co/lm-kit/tessdata-fast/commit/83ff76b97461395f257255720bf7f3957606dbb5
    public const string VietnameseSha256 = "79df64caf7bcfb2a27df5042ecb6121e196eada34da774956995747636d5bfa1";
    public const string EnglishSha256 = "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2";
    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    private readonly HttpClient client;
    public string DataDirectory { get; }

    public TesseractData(string? dataDirectory = null, HttpClient? client = null)
    {
        DataDirectory = Path.GetFullPath(dataDirectory ?? GetDefaultDirectory());
        this.client = client ?? SharedClient;
    }

    public static string GetDefaultDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia", "Ocr", "tessdata");

    public static string[] RequiredFiles(OcrLanguage language) => language switch
    {
        OcrLanguage.Auto or OcrLanguage.Vietnamese => ["vie", "eng"],
        OcrLanguage.English => ["eng"],
        OcrLanguage.Chinese => [],
        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    public static string ExpectedHash(string name) => name switch
    {
        "vie" => VietnameseSha256,
        "eng" => EnglishSha256,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    public bool IsReady(OcrLanguage language) => RequiredFiles(language).All(name =>
        HasValidHash(Path.Combine(DataDirectory, name + ".traineddata"), ExpectedHash(name)));

    public static bool HasValidHash(string path, string expectedHash)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(input)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public Task EnsureAsync(OcrLanguage language, IProgress<OcrProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            var files = RequiredFiles(language);
            await InstallGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                foreach (string name in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string path = Path.Combine(DataDirectory, name + ".traineddata");
                    if (HasValidHash(path, ExpectedHash(name))) continue;
                    Directory.CreateDirectory(DataDirectory);
                    await DownloadAsync(name, path, ExpectedHash(name), progress, ct).ConfigureAwait(false);
                }
            }
            finally { InstallGate.Release(); }
        }, ct);

    internal async Task DownloadAsync(string name, string destination, string expectedHash, IProgress<OcrProgress>? progress, CancellationToken ct)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var response = await client.GetAsync(
                $"https://github.com/tesseract-ocr/tessdata_fast/raw/main/{name}.traineddata",
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;
            long received = 0;
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int count;
                progress?.Report(new(OcrStage.Downloading, $"Đang tải dữ liệu OCR {name}…", name, 0, total));
                while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                    received += count;
                    // Fixed models are < 5 MB. Bound an unexpected/malicious response.
                    if (received > 16 * 1024 * 1024) throw new InvalidDataException("Dữ liệu OCR tải về lớn bất thường.");
                    progress?.Report(new(OcrStage.Downloading, $"Đang tải dữ liệu OCR {name}…", name, received, total));
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (!HasValidHash(temporary, expectedHash))
                throw new InvalidDataException($"Dữ liệu OCR {name} không khớp SHA-256. Hãy thử tải lại.");
            ct.ThrowIfCancellationRequested();
            // Same-volume rename publishes only a complete, verified file; a failed download preserves the old file.
            File.Move(temporary, destination, overwrite: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            throw new IOException($"Không thể tải dữ liệu OCR {name}. Kiểm tra kết nối mạng rồi thử lại, hoặc chọn English/中文 để dùng Windows OCR. {ex.Message}", ex);
        }
        finally { File.Delete(temporary); }
    }
}
