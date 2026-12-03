using System.Numerics;
using System.Text.RegularExpressions;

namespace NeveMedia.Application.Update;

public sealed class UpdateVersion : IComparable<UpdateVersion>
{
    private static readonly Regex Pattern = new(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$", RegexOptions.CultureInvariant);
    private readonly BigInteger[] core;
    private readonly string[] prerelease;
    private UpdateVersion(BigInteger[] core, string[] prerelease) { this.core = core; this.prerelease = prerelease; }
    public static string FromInformationalVersion(string? value)
    {
        string version = (value ?? "").Split('+')[0];
        try { Parse(version); return version; }
        catch (InvalidDataException) { return "0.0.0"; }
    }
    public static UpdateVersion Parse(string value)
    {
        var match = Pattern.Match(value is { Length: <= 128 } ? value : "");
        if (!match.Success) throw new InvalidDataException("Phiên bản cập nhật phải theo SemVer (ví dụ 1.2.3).");
        var pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        if (pre.Any(p => p.Length > 1 && p[0] == '0' && p.All(char.IsAsciiDigit)))
            throw new InvalidDataException("Phiên bản SemVer không hợp lệ: số có số 0 ở đầu.");
        return new([BigInteger.Parse(match.Groups[1].Value), BigInteger.Parse(match.Groups[2].Value), BigInteger.Parse(match.Groups[3].Value)], pre);
    }
    public int CompareTo(UpdateVersion? other)
    {
        if (other is null) return 1;
        for (int i = 0; i < 3; i++) { int c = core[i].CompareTo(other.core[i]); if (c != 0) return c; }
        if (prerelease.Length == 0 || other.prerelease.Length == 0)
            return prerelease.Length == other.prerelease.Length ? 0 : prerelease.Length == 0 ? 1 : -1;
        for (int i = 0; i < Math.Min(prerelease.Length, other.prerelease.Length); i++)
        {
            string a = prerelease[i], b = other.prerelease[i];
            bool an = a.All(char.IsAsciiDigit), bn = b.All(char.IsAsciiDigit);
            int c = an && bn ? BigInteger.Parse(a).CompareTo(BigInteger.Parse(b)) : an != bn ? an ? -1 : 1 : string.CompareOrdinal(a, b);
            if (c != 0) return c;
        }
        return prerelease.Length.CompareTo(other.prerelease.Length);
    }
}
