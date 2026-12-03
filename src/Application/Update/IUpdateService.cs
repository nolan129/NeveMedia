namespace NeveMedia.Application.Update;

public sealed record UpdateRelease(string Version, string Notes, long Size, bool IsVerified = true);
public sealed record UpdateProgress(long Received, long Total)
{
    public double Percent => Total > 0 ? 100d * Received / Total : 0;
}
public interface IUpdateService
{
    string CurrentVersion { get; }
    string CheckStatus { get; }
    Task<UpdateRelease?> CheckAsync(CancellationToken cancellationToken = default);
    Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default);
    Task<FileStream> OpenInstallerAsync(CancellationToken cancellationToken = default);
}

public sealed record UpdatePreferences(bool CheckOnStartup = true, DateTimeOffset? LastCheckedAt = null, string? SkippedVersion = null);

public static class UpdateStartupPolicy
{
    public static bool ShouldCheck(UpdatePreferences preferences, DateTimeOffset now, bool specialArguments, bool ready, bool busy) =>
        preferences.CheckOnStartup && !specialArguments && ready && !busy &&
        (preferences.LastCheckedAt is null || now - preferences.LastCheckedAt.Value >= TimeSpan.FromHours(1));

    public static bool ShouldPrompt(UpdateRelease? release, UpdatePreferences preferences, bool ready, bool busy, bool failed = false) =>
        !failed && ready && !busy && release is not null && release.Version != preferences.SkippedVersion;
}

public static class GitHubUpdateSource
{
    public const string Repository = "nolan129/NeveMedia";
    public const string ReleasesUrl = "https://github.com/" + Repository + "/releases";
    public const string DownloadPrefix = ReleasesUrl + "/download/";
    public const string LatestUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public static string InstallerName(string version) => $"NeveMedia-Setup-{version}.exe";
}

/// <summary>Shared refusal policy; callers must sample again immediately before handing off.</summary>
public static class UpdateActivityPolicy
{
    public static string? Reason(bool recording, bool media, bool subtitles, bool live, bool queue, bool editing = false) =>
        recording ? "Đang quay, hoàn tất bản quay hoặc lưu/chia sẻ. Hãy chờ tác vụ kết thúc."
        : media ? "Đang nén, cắt hoặc xuất video. Hãy chờ tác vụ kết thúc."
        : subtitles ? "Đang xử lý phụ đề hoặc model. Hãy chờ tác vụ kết thúc."
        : live ? "Đang chạy hoặc chuyển trạng thái phụ đề trực tiếp. Hãy dừng trước khi cập nhật."
        : queue ? "Còn tác vụ đang chạy hoặc chờ trong hàng đợi. Hãy hoàn tất hoặc hủy trước."
        : editing ? "Còn cửa sổ chỉnh sửa đang mở. Hãy lưu và đóng trước khi cập nhật." : null;
}
