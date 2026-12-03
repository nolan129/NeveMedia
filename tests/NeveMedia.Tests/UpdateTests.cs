using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeveMedia.Application.Update;
using NeveMedia.Infrastructure.Storage.Update;

namespace NeveMedia.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string root = Path.Combine(Path.GetTempPath(), "NeveMedia-UpdateTests-" + Guid.NewGuid().ToString("N"));
    private byte[] Zip(string? entry = null)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (string name in new[] { "NeveMedia.Desktop.exe", "Apply-Update.ps1", entry ?? "Tools/ffmpeg.exe" })
            { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write("test payload"); }
        }
        return stream.ToArray();
    }
    private JsonObject Body(byte[] zip, string version = "2.0.0") => new()
    {
        ["schema"] = UpdateManifestVerifier.Schema, ["version"] = version, ["releasedAt"] = "2026-12-03T00:00:00Z",
        ["notes"] = "Bản mới tiếng Việt + 中文 <b>",
        ["packages"] = new JsonArray(new JsonObject { ["arch"] = "win-x64", ["url"] = "https://updates.invalid/app.zip",
            ["sha256"] = Convert.ToHexString(SHA256.HashData(zip)), ["size"] = zip.LongLength })
    };
    private byte[] Sign(JsonObject body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        body["signature"] = Convert.ToBase64String(key.SignData(UpdateManifestVerifier.CanonicalBody(bytes), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        return Encoding.UTF8.GetBytes(body.ToJsonString());
    }
    private PortableUpdateService Service(HttpMessageHandler handler, long free = long.MaxValue) =>
        new(new HttpClient(handler), key.ExportSubjectPublicKeyInfoPem(), "1.0.0", root, _ => free);
    [Fact]
    public void UpdateSignatureRoundtripAndTampering()
    {
        var body = Body(Zip()); byte[] signed = Sign(body);
        Assert.Equal("2.0.0", UpdateManifestVerifier.Verify(signed, key.ExportSubjectPublicKeyInfoPem(), "1.0.0").Version);
        body["notes"] = "tampered";
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(Encoding.UTF8.GetBytes(body.ToJsonString()), key.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(signed, other.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(signed, "", "1.0.0"));
    }
    [Theory]
    [InlineData("0.9.9")]
    [InlineData("1.0.0-alpha")]
    public void UpdateDowngradeRejected(string version) => Assert.Throws<InvalidDataException>(() =>
        UpdateManifestVerifier.Verify(Sign(Body(Zip(), version)), key.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
    [Theory]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.2", "1.0.0-alpha.10")]
    [InlineData("1.0.0-999", "1.0.0-beta")]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("2.9.0", "2.10.0")]
    public void UpdateSemverOrdering(string a, string b) => Assert.True(UpdateVersion.Parse(a).CompareTo(UpdateVersion.Parse(b)) < 0);
    [Fact]
    public void UpdateSemverBuildAndMalformed()
    {
        Assert.Equal(0, UpdateVersion.Parse("1.0.0+abc").CompareTo(UpdateVersion.Parse("1.0.0+def")));
        foreach (string v in new[] { "1.0", "1.00.0", "1.0.0-01", "../1.0.0", "1.0.0.0" }) Assert.Throws<InvalidDataException>(() => UpdateVersion.Parse(v));
    }
    [Theory]
    [InlineData("http://example.org/app.json")]
    [InlineData("file:///C:/app.json")]
    [InlineData("https://user:pass@example.org/app.json")]
    public async Task UpdateNonHttpsNeverRequested(string url)
    {
        var handler = new Handler(_ => throw new Exception("No request expected"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler).CheckAsync(url));
        Assert.Equal(0, handler.Calls);
    }
    [Fact]
    public async Task UpdateCheckAndDownloadAndPrepareUseOnlyFakeNetwork()
    {
        byte[] zip = Zip(), manifest = Sign(Body(zip));
        var handler = new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith("json") ? manifest : zip) });
        var service = Service(handler);
        var release = await service.CheckAsync("https://updates.invalid/app.json");
        Assert.NotNull(release); Assert.Single(handler.Requests);
        await service.DownloadAsync(release, null);
        string prepared = await service.PrepareApplyAsync();
        Assert.True(File.Exists(Path.Combine(prepared, "payload", "NeveMedia.Desktop.exe")));
        Assert.Contains("WaitForExit", await File.ReadAllTextAsync(Path.Combine(prepared, "Apply-Update.ps1")));
        Assert.All(handler.Requests, r => Assert.Equal("GET NeveMedia-Updater/1.0.0", r));
        Assert.Equal(2, handler.Calls);
        // A modified cached ZIP cannot be used for install.
        string cached = Directory.GetFiles(root, "package.zip", SearchOption.AllDirectories).Single();
        await File.WriteAllBytesAsync(cached, zip.Select(b => (byte)(b ^ 1)).ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareApplyAsync());
    }
    [Fact]
    public async Task UpdateBadSignatureNeverFetchesPackage()
    {
        var b = Body(Zip()); Sign(b); b["signature"] = Convert.ToBase64String(new byte[64]);
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(b.ToJsonString()) });
        var service = Service(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync("https://updates.invalid/app.json"));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(new("2.0.0", "", 1), null));
        Assert.Equal(1, handler.Calls);
    }
    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    public async Task UpdateBadHashOrSizeIsRejected(string error)
    {
        byte[] zip = Zip(), manifest = Sign(Body(zip));
        byte[] bad = error switch { "short" => zip[..^1], "long" => [.. zip, 0], _ => zip.Select(b => (byte)(b ^ 1)).ToArray() };
        var service = Service(new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith("json") ? manifest : bad) }));
        var release = await service.CheckAsync("https://updates.invalid/app.json");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release!, null));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareApplyAsync());
        Assert.Empty(Directory.GetFiles(root, "package.zip", SearchOption.AllDirectories));
    }
    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/absolute.txt")]
    [InlineData("Tools/../../escape.txt")]
    [InlineData("Tools/file:stream")]
    [InlineData("Tools/CON.txt")]
    [InlineData("Tools/bad. ")]
    [InlineData("nevemedia.desktop.EXE")]
    public async Task UpdateUnsafeZipRejected(string entry)
    {
        byte[] zip = Zip(entry), manifest = Sign(Body(zip));
        var service = Service(new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith("json") ? manifest : zip) }));
        var release = await service.CheckAsync("https://updates.invalid/app.json");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release!, null));
        Assert.False(File.Exists(Path.Combine(root, "escape.txt")));
    }
    [Fact]
    public async Task UpdateManifestAndPackageLimitsAndMinimumVersion()
    {
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[UpdateManifestVerifier.ManifestLimit + 1]) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler).CheckAsync("https://updates.invalid/app.json"));
        foreach (long size in new[] { 0L, UpdateManifestVerifier.PackageLimit + 1 })
        {
            var b = Body(Zip()); b["packages"]![0]!["size"] = size;
            Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(Sign(b), key.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
        }
        var minimum = Body(Zip()); minimum["minimumVersion"] = "1.5.0";
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(Sign(minimum), key.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
        var http = Body(Zip()); http["packages"]![0]!["url"] = "http://updates.invalid/a.zip";
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(Sign(http), key.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.CanonicalBody(Encoding.UTF8.GetBytes("{\"version\":\"1\",\"version\":\"2\"}")));
    }
    [Fact]
    public async Task UpdateEqualOrDisabledDoesNotDownloadAndQuotaIsCheckedBeforeNetwork()
    {
        byte[] zip = Zip(); int packageCalls = 0;
        byte[] manifest = Sign(Body(zip, "1.0.0+build"));
        var handler = new Handler(r => { if (!r.RequestUri!.AbsolutePath.EndsWith("json")) packageCalls++; return new(HttpStatusCode.OK) { Content = new ByteArrayContent(manifest) }; });
        var service = Service(handler, 0);
        Assert.Null(await service.CheckAsync("")); Assert.Equal(0, handler.Calls);
        Assert.Null(await service.CheckAsync("https://updates.invalid/app.json"));
        manifest = Sign(Body(zip));
        var release = await service.CheckAsync("https://updates.invalid/app.json");
        await Assert.ThrowsAsync<IOException>(() => service.DownloadAsync(release!, null));
        Assert.Equal(0, packageCalls);
    }
    [Fact]
    public async Task UpdateRedirectToHttpRejectedAndCancellationPropagated()
    {
        var handler = new Handler(_ => { var r = new HttpResponseMessage(HttpStatusCode.Redirect); r.Headers.Location = new("http://updates.invalid/x"); return r; });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler).CheckAsync("https://updates.invalid/app.json"));
        Assert.Equal(1, handler.Calls);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(handler).CheckAsync("https://updates.invalid/app.json", cts.Token));
    }
    [Fact]
    public async Task UpdateChunkedManifestLimitAndDownloadCancellation()
    {
        var oversized = new Handler(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekStream(new byte[UpdateManifestVerifier.ManifestLimit + 1])) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(oversized).CheckAsync("https://updates.invalid/app.json"));
        byte[] zip = Zip(), signed = Sign(Body(zip));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(r => new(HttpStatusCode.OK) { Content = r.RequestUri!.AbsolutePath.EndsWith("json")
            ? new ByteArrayContent(signed) : new StreamContent(new WaitingStream(started)) });
        var service = Service(handler); var release = await service.CheckAsync("https://updates.invalid/app.json");
        using var cts = new CancellationTokenSource();
        var task = service.DownloadAsync(release!, null, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10)); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.PrepareApplyAsync());
        Assert.Empty(Directory.GetFiles(root, "package.zip", SearchOption.AllDirectories));
    }
    [Fact]
    public async Task UpdateSymlinkAndExpandedZipLimitAreRejected()
    {
        foreach (bool symlink in new[] { true, false })
        {
            byte[] zip = Zip();
            using (var stream = new MemoryStream())
            {
                stream.Write(zip);
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, true))
                { var entry = archive.CreateEntry("link"); entry.ExternalAttributes = symlink ? unchecked((int)0xA1FF0000) : 0; using var output = entry.Open(); output.WriteByte(1); }
                zip = stream.ToArray();
            }
            if (!symlink)
            {
                // Change central-directory uncompressed length; validation must reject before decompression.
                for (int i = 0; i + 28 < zip.Length; i++)
                    if (BitConverter.ToUInt32(zip, i) == 0x02014b50) { BitConverter.GetBytes((uint)int.MaxValue).CopyTo(zip, i + 24); break; }
            }
            byte[] signed = Sign(Body(zip));
            var service = Service(new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith("json") ? signed : zip) }));
            var release = await service.CheckAsync("https://updates.invalid/app.json");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release!, null));
        }
    }
    private sealed class NonSeekStream(byte[] data) : MemoryStream(data)
    { public override bool CanSeek => false; }
    private sealed class WaitingStream(TaskCompletionSource started) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { started.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); return 0; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    [Theory]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, true, false, false, false, false)]
    [InlineData(false, false, true, false, false, false)]
    [InlineData(false, false, false, true, false, false)]
    [InlineData(false, false, false, false, true, false)]
    [InlineData(false, false, false, false, false, true)]
    public void UpdateActivityRefusesEveryProtectedTask(bool recording, bool media, bool ai, bool live, bool queue, bool edit)
    {
        Assert.NotNull(UpdateActivityPolicy.Reason(recording, media, ai, live, queue, edit));
        Assert.Null(UpdateActivityPolicy.Reason(false, false, false, false, false));
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Calls++; Requests.Add(request.Method + " " + request.Headers.UserAgent); return Task.FromResult(respond(request)); }
    }
    public void Dispose()
    {
        key.Dispose();
        var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(root).StartsWith(temp, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(root).StartsWith("NeveMedia-UpdateTests-", StringComparison.Ordinal) && Directory.Exists(root)) Directory.Delete(root, true);
    }
}
