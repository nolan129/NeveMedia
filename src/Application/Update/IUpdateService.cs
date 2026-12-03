namespace NeveMedia.Application.Update;

public sealed record UpdateRelease(string Version, string Notes, long Size);
public sealed record UpdateProgress(long Received, long Total)
{
    public double Percent => Total > 0 ? 100d * Received / Total : 0;
}
public interface IUpdateService
{
    string CurrentVersion { get; }
    Task<UpdateRelease?> CheckAsync(string manifestUrl, CancellationToken cancellationToken = default);
    Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default);
    Task<string> PrepareApplyAsync(CancellationToken cancellationToken = default);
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
