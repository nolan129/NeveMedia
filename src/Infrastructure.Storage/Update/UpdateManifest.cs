using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeveMedia.Application.Update;

namespace NeveMedia.Infrastructure.Storage.Update;

public sealed record UpdatePackage(string Arch, string Url, string Sha256, long Size, string? Kind = null);
public sealed record UpdateManifest(string Schema, string Version, string ReleasedAt, string Notes,
    UpdatePackage[] Packages, string Signature, string? MinimumVersion = null);

public static class UpdateManifestVerifier
{
    public const int ManifestLimit = 256 * 1024;
    public const long PackageLimit = 1024L * 1024 * 1024;
    public const string Schema = "nevemedia.update.ecdsa-p256.v1";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false
    };
    public static Uri Https(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidDataException("Nguồn cập nhật và gói tải phải là URL HTTPS, không có tài khoản hoặc fragment.");
        return uri;
    }
    // Canonical v1: ordinal property order, integer numbers, UTF-8, default System.Text.Json escaping,
    // no whitespace/BOM, omit only the root signature. Duplicate properties are always rejected.
    public static byte[] CanonicalBody(ReadOnlyMemory<byte> json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Write(doc.RootElement, writer, true);
        return stream.ToArray();
    }
    private static void Write(JsonElement element, Utf8JsonWriter writer, bool root = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var properties = element.EnumerateObject().ToArray();
                if (properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length)
                    throw new InvalidDataException("Manifest chứa trường trùng tên.");
                foreach (var p in properties.OrderBy(p => p.Name, StringComparer.Ordinal))
                { if (root && p.Name == "signature") continue; writer.WritePropertyName(p.Name); Write(p.Value, writer); }
                writer.WriteEndObject(); break;
            case JsonValueKind.Array:
                writer.WriteStartArray(); foreach (var item in element.EnumerateArray()) Write(item, writer); writer.WriteEndArray(); break;
            case JsonValueKind.String: writer.WriteStringValue(element.GetString()); break;
            case JsonValueKind.Number: writer.WriteNumberValue(element.GetInt64()); break;
            default: throw new InvalidDataException("Manifest chứa kiểu dữ liệu không được hỗ trợ.");
        }
    }
    public static UpdateManifest Verify(byte[] json, string publicKeyPem, string currentVersion)
    {
        if (json.Length > ManifestLimit) throw new InvalidDataException("Manifest vượt giới hạn 256 KB.");
        try
        {
            byte[] body = CanonicalBody(json);
            var m = JsonSerializer.Deserialize<UpdateManifest>(json, Options) ?? throw new InvalidDataException("Manifest rỗng.");
            if (m.Schema != Schema) throw new InvalidDataException("Không hỗ trợ schema hoặc thuật toán chữ ký của manifest.");
            if (string.IsNullOrWhiteSpace(publicKeyPem)) throw new InvalidDataException("Bản này chưa cấu hình khóa phát hành");
            using var key = ECDsa.Create(); key.ImportFromPem(publicKeyPem);
            if (key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
                !key.VerifyData(body, Convert.FromBase64String(m.Signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new InvalidDataException("Chữ ký cập nhật không hợp lệ. Không tải gói.");
            var current = UpdateVersion.Parse(currentVersion);
            if (UpdateVersion.Parse(m.Version).CompareTo(current) <= 0) throw new InvalidDataException("Từ chối cập nhật xuống phiên bản cũ hơn hoặc bằng bản đang chạy.");
            if (m.MinimumVersion is not null && current.CompareTo(UpdateVersion.Parse(m.MinimumVersion)) < 0)
                throw new InvalidDataException($"Cần cập nhật từ phiên bản {m.MinimumVersion} trở lên.");
            if (!DateTimeOffset.TryParseExact(m.ReleasedAt, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out _) || m.Notes is null || m.Notes.Length > 4000 || m.Packages is not { Length: > 0 and <= 8 })
                throw new InvalidDataException("Ngày phát hành, ghi chú hoặc danh sách gói không hợp lệ.");
            if (m.Packages.Any(p => p is null || p.Arch != "win-x64" || p.Kind is not (null or "installer") || p.Size is <= 0 or > PackageLimit ||
                p.Sha256 is null || p.Sha256.Length != 64 || !p.Sha256.All(char.IsAsciiHexDigit)) || m.Packages.Length != 1)
                throw new InvalidDataException("Gói cập nhật không hợp lệ hoặc vượt giới hạn 1 GB.");
            foreach (var p in m.Packages) ReleaseAssetUrl(p.Url);
            return m;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException or InvalidOperationException or OverflowException)
        { throw new InvalidDataException("Manifest hoặc chữ ký cập nhật bị hỏng. Không tải gói.", ex); }
    }
    public static Uri ReleaseAssetUrl(string value)
    {
        var uri = Https(value);
        if (!value.StartsWith(GitHubUpdateSource.DownloadPrefix, StringComparison.Ordinal) ||
            !uri.AbsoluteUri.StartsWith(GitHubUpdateSource.DownloadPrefix, StringComparison.Ordinal) || !uri.IsDefaultPort ||
            uri.Query.Length != 0 || value.Contains('\\'))
            throw new InvalidDataException("Gói cập nhật phải thuộc GitHub Releases của nolan129/NeveMedia.");
        return uri;
    }
}
