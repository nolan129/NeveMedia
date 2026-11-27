using NeveMedia.Desktop.Services;
using NeveMedia.Application.Media;
using System.Globalization;

namespace NeveMedia.Desktop.ViewModels;

/// <summary>Testable command sequencing; confirmation and native operations remain behind their services.</summary>
public sealed class ResultActions(ISharingController sharing, IUserInteraction interaction)
{
    public async Task<ShareReceipt> CopyAndSave(RecordingArtifact artifact)
    {
        var saved = await sharing.SaveAs(artifact);
        if (!saved.Completed || saved.IsSimulated) return saved;
        if (saved.SavedArtifact is null) throw new InvalidOperationException("Save thành công nhưng thiếu identity của bản đã lưu.");
        return await sharing.CopyForSend(saved.SavedArtifact);
    }
    public Task<RetentionInfo> Extend(RecordingArtifact artifact, TimeSpan extension)
    {
        if (extension != TimeSpan.FromHours(24) && extension != TimeSpan.FromDays(7))
            throw new ArgumentOutOfRangeException(nameof(extension));
        return sharing.ExtendRetention(artifact, extension);
    }
    public async Task<bool> Delete(RecordingArtifact artifact, Action closePreview)
    {
        if (!interaction.Confirm("ConfirmDeleteTemporary")) return false;
        closePreview();
        await sharing.DeleteTemporary(artifact);
        return true;
    }
}

/// <summary>An obsolete asynchronous acquire can never resurrect a preview or leak its lease.</summary>
public sealed class ResultPreviewLease(Func<RecordingArtifact, Task<IDisposable>> acquire) : IDisposable
{
    private readonly object gate = new();
    private long generation;
    private IDisposable? lease;
    public bool IsHeld { get { lock (gate) return lease is not null; } }
    public async Task<bool> Open(RecordingArtifact artifact)
    {
        long request;
        lock (gate) request = ++generation;
        var candidate = await acquire(artifact).ConfigureAwait(false);
        IDisposable? previous = null;
        var accepted = false;
        lock (gate)
        {
            if (request == generation) { previous = lease; lease = candidate; accepted = true; }
        }
        if (!accepted) candidate.Dispose();
        previous?.Dispose();
        return accepted;
    }
    public void Dispose()
    {
        IDisposable? previous;
        lock (gate) { generation++; previous = lease; lease = null; }
        previous?.Dispose();
    }
}

// Kept with ResultActions because the existing Windows test project links this WPF-free boundary.
public static class EditorTime
{
    public static string Format(long microseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(microseconds);
        long ms = microseconds / 1000;
        return string.Create(CultureInfo.InvariantCulture, $"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }
    public static bool TryParse(string? text, out long microseconds)
    {
        microseconds = 0;
        if (text is null) return false;
        var parts = text.Split(':', '.');
        if (parts.Length != 3 || parts[0].Length < 2 || parts[1].Length != 2 || parts[2].Length != 3 ||
            parts.Any(p => p.Any(c => c is < '0' or > '9')) ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long minutes) ||
            !int.TryParse(parts[1], out int seconds) || seconds >= 60 || !int.TryParse(parts[2], out int ms)) return false;
        try { microseconds = checked((minutes * 60000 + seconds * 1000L + ms) * 1000); return true; }
        catch (OverflowException) { return false; }
    }
    public static long Parse(string text) => TryParse(text, out var value) ? value :
        throw new ArgumentException("Nhập thời gian dạng mm:ss.mmm (ví dụ 01:23.450). Chính xác đến mili giây.");
    public static void ValidateRange(long start, long end, long duration)
    {
        if (start < 0 || start >= end || end > duration)
            throw new ArgumentException("Điểm vào phải nhỏ hơn điểm ra và nằm trong thời lượng video.");
    }
}

public sealed record EditorOptions(CompressMode Mode = CompressMode.TargetSize, long TargetBytes = 10_000_000,
    QualityPreset Quality = QualityPreset.Balanced, VideoCodecChoice Codec = VideoCodecChoice.H264,
    ContainerChoice Container = ContainerChoice.Mp4, int? MaxHeight = null)
{
    public static long ParseMegabytes(string text)
    {
        // Accept a single decimal separator, never thousands/grouping separators or unit suffixes.
        if (string.IsNullOrWhiteSpace(text) || text.Any(c => c is not (>= '0' and <= '9') and not '.' and not ',') ||
            text.Count(c => c is '.' or ',') > 1 ||
            !decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mb) || mb <= 0)
            throw new ArgumentException("Nhập số MB dương, ví dụ 10 hoặc 12,5; không nhập đơn vị.");
        decimal bytes;
        try { bytes = checked(mb * 1_000_000m); }
        catch (OverflowException) { throw new ArgumentException("Dung lượng quá lớn."); }
        if (bytes > long.MaxValue || bytes != decimal.Truncate(bytes) || bytes < 1)
            throw new ArgumentException("Dung lượng phải biểu diễn được bằng số byte nguyên.");
        return (long)bytes;
    }
    public CompressRequest Compress(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) throw new ArgumentException("Chưa chọn video nguồn.");
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Quality) || !Enum.IsDefined(Codec) || !Enum.IsDefined(Container) ||
            MaxHeight is not (null or 1080 or 720 or 480) || Mode == CompressMode.TargetSize && TargetBytes <= 0)
            throw new ArgumentException("Tùy chọn xuất không hợp lệ.");
        return new(sourceId, Mode, Mode == CompressMode.TargetSize ? TargetBytes : null, Quality, Codec, Container, MaxHeight);
    }
}

public static class EditorOutcome
{
    public static bool TargetAchieved(MediaJobResult result, long? target) => result.Succeeded && result.TargetMet &&
        target is > 0 && result.ActualBytes > 0 && result.ActualBytes <= target;
    public static string Describe(MediaJobResult result, long? target)
    {
        if (!result.Succeeded) return "Không thể xuất video. " + FriendlyError(result.Error ?? "Lỗi xử lý video.");
        if (TargetAchieved(result, target)) return $"Đạt dung lượng: {result.ActualBytes / 1_000_000m:0.######} MB ≤ {target / 1_000_000m:0.######} MB";
        return target.HasValue ? $"Chưa đạt dung lượng mục tiêu ({result.ActualBytes / 1_000_000m:0.######} MB). Bản nguồn giữ nguyên. Hãy giảm độ phân giải hoặc cắt ngắn video." :
            $"Đã tạo bản xuất mới: {result.ActualBytes / 1_000_000m:0.######} MB. Bản nguồn giữ nguyên.";
    }
    public static string FriendlyError(string message) => message.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase) &&
        (message.Contains("missing", StringComparison.OrdinalIgnoreCase) || message.Contains("not found", StringComparison.OrdinalIgnoreCase) || message.Contains("thiếu", StringComparison.OrdinalIgnoreCase))
        ? "Thiếu ffmpeg. Hãy kiểm tra bộ công cụ video được đóng gói cùng ứng dụng." : message;
}

public sealed class EditorEstimateDebouncer : IDisposable
{
    private readonly object gate = new();
    private CancellationTokenSource? pending;
    private long generation;
    public async Task Run(Func<CancellationToken, Task<SizeEstimate>> estimate, Action<SizeEstimate> apply,
        Action<Exception> fail, int delayMilliseconds = 300)
    {
        var next = new CancellationTokenSource();
        long ticket;
        lock (gate) { ticket = ++generation; pending?.Cancel(); pending = next; }
        try
        {
            await Task.Delay(delayMilliseconds, next.Token);
            var value = await estimate(next.Token);
            lock (gate) { if (!next.IsCancellationRequested && ticket == generation) apply(value); }
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested) { }
        catch (Exception error) { lock (gate) { if (ticket == generation) fail(error); } }
        finally { lock (gate) { if (ReferenceEquals(pending, next)) pending = null; next.Dispose(); } }
    }
    public void Dispose() { lock (gate) { ++generation; pending?.Cancel(); pending = null; } }
}

public sealed class EditorJobSession
{
    private readonly object gate = new();
    private CancellationTokenSource? cancellation;
    public bool IsBusy { get { lock (gate) return cancellation is not null; } }
    public void Cancel() { lock (gate) cancellation?.Cancel(); }
    public async Task<MediaJobResult> Run(Func<CancellationToken, Task<MediaJobResult>> job)
    {
        using var token = new CancellationTokenSource();
        lock (gate)
        {
            if (cancellation is not null) throw new InvalidOperationException("Một tác vụ video đang chạy.");
            cancellation = token;
        }
        try
        {
            var result = await job(token.Token);
            token.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally { lock (gate) cancellation = null; }
    }
}
