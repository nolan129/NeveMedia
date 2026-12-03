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
    private readonly byte[] installer = Encoding.UTF8.GetBytes("fake installer bytes - never executed");
    private const string Tag = "v2.0.0";
    private static string AssetUrl(string name) => GitHubUpdateSource.DownloadPrefix + Tag + "/" + name;
    private JsonObject Body(string version = "2.0.0") => new()
    {
        ["schema"] = UpdateManifestVerifier.Schema, ["version"] = version, ["releasedAt"] = "2026-12-03T00:00:00Z",
        ["notes"] = "Bản mới tiếng Việt + 中文 <b>",
        ["packages"] = new JsonArray(new JsonObject { ["arch"] = "win-x64", ["kind"] = "installer",
            ["url"] = AssetUrl("NeveMedia-Setup-2.0.0.exe"),
            ["sha256"] = Convert.ToHexString(SHA256.HashData(installer)), ["size"] = installer.LongLength })
    };
    private byte[] Sign(JsonObject body)
    {
        body["signature"] = Convert.ToBase64String(key.SignData(UpdateManifestVerifier.CanonicalBody(Encoding.UTF8.GetBytes(body.ToJsonString())),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        return Encoding.UTF8.GetBytes(body.ToJsonString());
    }
    private static JsonObject Release(string tag = Tag, bool draft = false, bool prerelease = false) => new()
    {
        ["tag_name"] = tag, ["draft"] = draft, ["prerelease"] = prerelease, ["body"] = new string('x', 6000),
        ["assets"] = new JsonArray(new JsonObject { ["name"] = "update-manifest.json", ["browser_download_url"] = AssetUrl("update-manifest.json") },
            new JsonObject { ["name"] = "NeveMedia-Setup-2.0.0.exe", ["browser_download_url"] = AssetUrl("NeveMedia-Setup-2.0.0.exe") })
    };
    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private Handler Network(JsonObject? release = null, byte[]? manifest = null, byte[]? payload = null) =>
        new(r => r.RequestUri!.AbsoluteUri == GitHubUpdateSource.LatestUrl ? Ok(Encoding.UTF8.GetBytes((release ?? Release()).ToJsonString())) :
            Ok(r.RequestUri.AbsolutePath.EndsWith(".json") ? manifest ?? Sign(Body()) : payload ?? installer));
    private GitHubUpdateService Service(HttpMessageHandler handler, long free = long.MaxValue, string? publicKey = null, string version = "1.0.0") =>
        new(new HttpClient(handler), publicKey ?? key.ExportSubjectPublicKeyInfoPem(), version, root, _ => free);

    [Fact]
    public async Task UpdateValidReleaseDownloadAndLockedReverification()
    {
        var handler = Network(); var service = Service(handler);
        var release = await service.CheckAsync();
        Assert.NotNull(release); Assert.True(release.IsVerified); Assert.Equal(2, handler.Calls);
        await service.DownloadAsync(release, null);
        await using (var file = await service.OpenInstallerAsync())
        {
            Assert.EndsWith("NeveMedia-Setup-2.0.0.exe", file.Name);
            Assert.Equal(installer, await File.ReadAllBytesAsync(file.Name));
            Assert.Throws<IOException>(() => File.OpenWrite(file.Name));
        }
        string cached = Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories).Single();
        await File.WriteAllBytesAsync(cached, installer.Select(b => (byte)(b ^ 1)).ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => service.OpenInstallerAsync());
        Assert.Equal(3, handler.Calls);
        Assert.All(handler.Methods, m => Assert.Equal("GET", m));
        Assert.All(handler.UserAgents, ua => Assert.Equal("NeveMedia-Updater/1.0.0", ua));
        Assert.Equal("application/vnd.github+json", handler.Accept);
        Assert.Equal("2022-11-28", handler.ApiVersion);
        Assert.False(handler.HadPrivateHeaders);
    }
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task UpdateDraftAndPrereleaseIgnored(bool draft, bool prerelease)
    {
        var handler = Network(Release(draft: draft, prerelease: prerelease));
        Assert.Null(await Service(handler).CheckAsync()); Assert.Equal(1, handler.Calls);
    }
    [Fact]
    public async Task Update404IsNoRelease()
    {
        var service = Service(new Handler(_ => new(HttpStatusCode.NotFound)));
        Assert.Null(await service.CheckAsync()); Assert.Contains("Chưa có bản phát hành", service.CheckStatus);
    }
    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    public async Task UpdateRateLimitIncludesReset(int status)
    {
        var handler = new Handler(_ =>
        {
            var r = new HttpResponseMessage((HttpStatusCode)status);
            r.Headers.Add("X-RateLimit-Reset", "1796259600"); return r;
        });
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Service(handler).CheckAsync());
        Assert.Contains("giới hạn", error.Message); Assert.Contains("Thử lại sau", error.Message);
    }
    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("v0.9.9")]
    [InlineData("v1.0.0+commit")]
    public async Task UpdateEqualAndOlderTagsNeverFetchManifestOrInstaller(string tag)
    {
        var handler = Network(Release(tag));
        Assert.Null(await Service(handler).CheckAsync()); Assert.Equal(1, handler.Calls);
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task UpdateMissingAssetRefusedBeforeManifest(int index)
    {
        var release = Release(); release["assets"]!.AsArray().RemoveAt(index);
        var handler = Network(release);
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler).CheckAsync()); Assert.Equal(1, handler.Calls);
    }
    [Theory]
    [InlineData("http://github.com/nolan129/NeveMedia/releases/download/v2.0.0/update-manifest.json")]
    [InlineData("https://github.com/other/project/releases/download/v2.0.0/update-manifest.json")]
    [InlineData("https://github.com.evil.invalid/nolan129/NeveMedia/releases/download/v2.0.0/update-manifest.json")]
    [InlineData("https://github.com/nolan129/NeveMedia/releases/download/v3.0.0/update-manifest.json")]
    public async Task UpdateAssetOutsideFixedReleaseRejected(string url)
    {
        var release = Release(); release["assets"]![0]!["browser_download_url"] = url;
        var handler = Network(release);
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler).CheckAsync()); Assert.Equal(1, handler.Calls);
    }
    [Theory]
    [InlineData("version")]
    [InlineData("url")]
    [InlineData("signature")]
    [InlineData("missing-signature")]
    [InlineData("size")]
    [InlineData("kind")]
    public async Task UpdateInvalidManifestNeverDownloadsInstaller(string defect)
    {
        var body = Body();
        if (defect == "version") body["version"] = "3.0.0";
        if (defect == "url") body["packages"]![0]!["url"] = "https://evil.invalid/app.exe";
        if (defect == "size") body["packages"]![0]!["size"] = UpdateManifestVerifier.PackageLimit + 1;
        if (defect == "kind") body["packages"]![0]!["kind"] = "portable";
        var signed = Sign(body);
        if (defect == "signature") { body["notes"] = "tampered"; signed = Encoding.UTF8.GetBytes(body.ToJsonString()); }
        if (defect == "missing-signature") { body.Remove("signature"); signed = Encoding.UTF8.GetBytes(body.ToJsonString()); }
        var handler = Network(manifest: signed); var service = Service(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(new("2.0.0", "", 1), null));
        Assert.Equal(2, handler.Calls);
    }
    [Fact]
    public async Task UpdateEmptyKeyStillChecksButCannotDownload()
    {
        var handler = Network(); var service = Service(handler, publicKey: "");
        var release = await service.CheckAsync();
        Assert.NotNull(release); Assert.False(release.IsVerified); Assert.True(release.Notes.Length <= 4000);
        Assert.Equal("Bản này chưa cấu hình khóa phát hành", service.CheckStatus);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release, null));
        Assert.Equal(2, handler.Calls);
    }
    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    public async Task UpdateBadHashOrSizeRefused(string defect)
    {
        byte[] bad = defect switch { "short" => installer[..^1], "long" => [.. installer, 0], _ => installer.Select(b => (byte)(b ^ 1)).ToArray() };
        var service = Service(Network(payload: bad)); var release = await service.CheckAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release!, null));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.OpenInstallerAsync());
        Assert.Empty(Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories));
    }
    [Fact]
    public async Task UpdateQuotaBeforeInstallerRequest()
    {
        var handler = Network(); var service = Service(handler, free: 0);
        var release = await service.CheckAsync();
        await Assert.ThrowsAsync<IOException>(() => service.DownloadAsync(release!, null));
        Assert.Equal(2, handler.Calls);
    }
    [Theory]
    [InlineData("http://objects.githubusercontent.com/package")]
    [InlineData("https://evil.invalid/package")]
    [InlineData("https://objects.githubusercontent.com.evil.invalid/package")]
    public async Task UpdateUntrustedRedirectNeverRequested(string target)
    {
        var handler = new Handler(r => r.RequestUri!.AbsoluteUri == GitHubUpdateSource.LatestUrl ? Ok(Encoding.UTF8.GetBytes(Release().ToJsonString())) :
            new(HttpStatusCode.Redirect) { Headers = { Location = new(target) } });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(handler).CheckAsync()); Assert.Equal(2, handler.Calls);
    }
    [Fact]
    public async Task UpdateTrustedGitHubRedirectAllowed()
    {
        var handler = new Handler(r =>
        {
            string url = r.RequestUri!.AbsoluteUri;
            if (url == GitHubUpdateSource.LatestUrl) return Ok(Encoding.UTF8.GetBytes(Release().ToJsonString()));
            if (url == AssetUrl("update-manifest.json"))
                return new(HttpStatusCode.Redirect) { Headers = { Location = new("https://release-assets.githubusercontent.com/manifest") } };
            return Ok(Sign(Body()));
        });
        Assert.NotNull(await Service(handler).CheckAsync()); Assert.Equal(3, handler.Calls);
    }
    [Fact]
    public async Task UpdateStreamingLimitCancellationAndOffline()
    {
        var oversized = new Handler(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekStream(new byte[1024 * 1024 + 1])) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(oversized).CheckAsync());
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(Network()).CheckAsync(cts.Token));
        await Assert.ThrowsAsync<HttpRequestException>(() => Service(new Handler(_ => throw new HttpRequestException("offline"))).CheckAsync());
    }
    [Fact]
    public async Task UpdateChunkedManifestLimitAndCancelableInstallerDownload()
    {
        var oversized = new Handler(r => r.RequestUri!.AbsoluteUri == GitHubUpdateSource.LatestUrl
            ? Ok(Encoding.UTF8.GetBytes(Release().ToJsonString()))
            : new(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekStream(new byte[UpdateManifestVerifier.ManifestLimit + 1])) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Service(oversized).CheckAsync());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(r => r.RequestUri!.AbsoluteUri == GitHubUpdateSource.LatestUrl
            ? Ok(Encoding.UTF8.GetBytes(Release().ToJsonString())) : r.RequestUri.AbsolutePath.EndsWith(".json")
            ? Ok(Sign(Body())) : new(HttpStatusCode.OK) { Content = new StreamContent(new WaitingStream(started)) });
        var service = Service(handler); var release = await service.CheckAsync();
        using var cts = new CancellationTokenSource();
        Task download = service.DownloadAsync(release!, null, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.OpenInstallerAsync());
        Assert.Empty(Directory.GetFiles(root, "*.exe", SearchOption.AllDirectories));
    }
    [Fact]
    public async Task UpdateReparseStagingRejectedWithoutTouchingTarget()
    {
        if (!OperatingSystem.IsWindows()) return;
        string target = root + "-target";
        Directory.CreateDirectory(target);
        string sentinel = Path.Combine(target, "user.txt"); File.WriteAllText(sentinel, "preserve");
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        { UseShellExecute = false, CreateNoWindow = true, Arguments = $"/d /c mklink /J \"{root}\" \"{target}\"", RedirectStandardOutput = true, RedirectStandardError = true };
        try
        {
            using var process = System.Diagnostics.Process.Start(start)!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            var service = Service(Network()); var release = await service.CheckAsync();
            await Assert.ThrowsAsync<IOException>(() => service.DownloadAsync(release!, null));
            await Assert.ThrowsAsync<IOException>(() => service.CleanupAsync(DateTimeOffset.UtcNow));
            Assert.Equal("preserve", File.ReadAllText(sentinel));
        }
        finally
        {
            // Remove only the junction itself, never recurse into its target.
            if (Directory.Exists(root)) Directory.Delete(root);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
            File.Delete(sentinel); Directory.Delete(target);
        }
    }
    [Fact]
    public async Task UpdateCleanupOnlyExpiredOrOlderAndProtectsLiveInstaller()
    {
        Directory.CreateDirectory(root);
        string Make(string version, string name, int days)
        {
            string path = Path.Combine(root, version, name); Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "fixture.exe"), "test"); Directory.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days)); return path;
        }
        string old = Make("0.9.0", "old", 0), expired = Make("3.0.0", "expired", 8), fresh = Make("2.0.0", "fresh", 0);
        string active = Make("0.8.0", "active", 8);
        File.WriteAllText(Path.Combine(active, "installer-running.pid"), Environment.ProcessId.ToString());
        Directory.SetLastWriteTimeUtc(active, DateTime.UtcNow.AddDays(-8));
        await Service(Network()).CleanupAsync(DateTimeOffset.UtcNow);
        Assert.False(Directory.Exists(old)); Assert.False(Directory.Exists(expired));
        Assert.True(Directory.Exists(fresh)); Assert.True(Directory.Exists(active));
    }
    [Theory]
    [InlineData("0.9.9")]
    [InlineData("1.0.0")]
    [InlineData("1.0.0-alpha")]
    public void UpdateSignedDowngradeAndEqualRefused(string version) =>
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(Sign(Body(version)), key.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
    [Fact]
    public void UpdateOptionalKindAndCanonicalSignature()
    {
        var b = Body(); b["packages"]![0]!.AsObject().Remove("kind");
        var signed = Sign(b);
        Assert.Null(UpdateManifestVerifier.Verify(signed, key.ExportSubjectPublicKeyInfoPem(), "1.0.0").Packages[0].Kind);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.Verify(signed, other.ExportSubjectPublicKeyInfoPem(), "1.0.0"));
        Assert.Throws<InvalidDataException>(() => UpdateManifestVerifier.CanonicalBody(Encoding.UTF8.GetBytes("{\"version\":\"1\",\"version\":\"2\"}")));
    }
    [Theory]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.2", "1.0.0-alpha.10")]
    [InlineData("1.0.0-999", "1.0.0-beta")]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("2.9.0", "2.10.0")]
    public void UpdateSemverOrdering(string a, string b) => Assert.True(UpdateVersion.Parse(a).CompareTo(UpdateVersion.Parse(b)) < 0);
    [Fact]
    public void UpdateInformationalVersionAndMalformedFallback()
    {
        Assert.Equal("1.2.3", UpdateVersion.FromInformationalVersion("1.2.3+abc"));
        foreach (string v in new[] { "1.0", "1.00.0", "1.0.0-01", "../1.0.0", "1.0.0.0" })
            Assert.Equal("0.0.0", UpdateVersion.FromInformationalVersion(v));
    }
    [Fact]
    public void UpdateStartupPurePolicy()
    {
        var now = DateTimeOffset.UtcNow; var p = new UpdatePreferences(); var r = new UpdateRelease("2.0.0", "", 1);
        Assert.True(UpdateStartupPolicy.ShouldCheck(p, now, false, true, false));
        Assert.False(UpdateStartupPolicy.ShouldCheck(p with { CheckOnStartup = false }, now, false, true, false));
        Assert.False(UpdateStartupPolicy.ShouldCheck(p with { LastCheckedAt = now.AddMinutes(-59) }, now, false, true, false));
        Assert.True(UpdateStartupPolicy.ShouldCheck(p with { LastCheckedAt = now.AddHours(-1) }, now, false, true, false));
        Assert.False(UpdateStartupPolicy.ShouldCheck(p, now, true, true, false));
        Assert.False(UpdateStartupPolicy.ShouldCheck(p, now, false, false, false));
        Assert.False(UpdateStartupPolicy.ShouldCheck(p, now, false, true, true));
        Assert.False(UpdateStartupPolicy.ShouldPrompt(r, p with { SkippedVersion = r.Version }, true, false));
        Assert.False(UpdateStartupPolicy.ShouldPrompt(r, p, true, true));
        Assert.False(UpdateStartupPolicy.ShouldPrompt(r, p, false, false));
        Assert.False(UpdateStartupPolicy.ShouldPrompt(r, p, true, false, failed: true));
        Assert.True(UpdateStartupPolicy.ShouldPrompt(r, p, true, false));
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
    private sealed class NonSeekStream(byte[] data) : MemoryStream(data) { public override bool CanSeek => false; }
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
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        public List<string> Methods { get; } = [];
        public List<string> UserAgents { get; } = [];
        public string? Accept, ApiVersion;
        public bool HadPrivateHeaders;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; Methods.Add(request.Method.ToString()); UserAgents.Add(request.Headers.UserAgent.ToString());
            HadPrivateHeaders |= request.Headers.Authorization is not null || request.Headers.Contains("Cookie");
            if (request.RequestUri!.AbsoluteUri == GitHubUpdateSource.LatestUrl)
            { Accept = request.Headers.Accept.ToString(); ApiVersion = request.Headers.GetValues("X-GitHub-Api-Version").Single(); }
            return Task.FromResult(respond(request));
        }
    }
    public void Dispose()
    {
        key.Dispose();
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(root).StartsWith(temp, StringComparison.OrdinalIgnoreCase) && Directory.Exists(root)) Directory.Delete(root, true);
    }
}
