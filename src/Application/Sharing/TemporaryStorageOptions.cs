namespace NeveMedia.Application.Sharing;

/// <summary>Configuration for future recordings; never edits existing artifact deadlines.</summary>
public sealed record TemporaryStorageOptions(int RetentionHours = 24, long QuotaBytes = QuotaPolicy.DefaultQuotaBytes)
{
    public const long BytesPerGiB = 1024L * 1024 * 1024;
    public TimeSpan ReadyRetention => TimeSpan.FromHours(RetentionHours);
    public void Validate()
    {
        if (RetentionHours is not (24 or 48 or 168)) throw new ArgumentOutOfRangeException(nameof(RetentionHours));
        if (QuotaBytes < BytesPerGiB || QuotaBytes > 1024 * BytesPerGiB || QuotaBytes % BytesPerGiB != 0)
            throw new ArgumentOutOfRangeException(nameof(QuotaBytes), "Quota phải là số nguyên từ 1 đến 1024 GiB.");
    }
}
