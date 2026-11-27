using NeveMedia.Application.Media;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Windows.Tests;

public sealed class EditorTimeTests
{
    [Theory]
    [InlineData("00:00.000", 0L)]
    [InlineData("01:23.456", 83_456_000L)]
    [InlineData("125:59.999", 7_559_999_000L)]
    [InlineData("00:00.001", 1_000L)]
    public void MillisecondTimeRoundTrips(string text, long expected)
    { Assert.Equal(expected, EditorTime.Parse(text)); Assert.Equal(text, EditorTime.Format(expected)); }
    [Theory]
    [InlineData("1:01.000")][InlineData("01:60.000")][InlineData("-1:20.000")]
    [InlineData("00:00.0001")][InlineData("00:00,001")][InlineData("00:00.abc")]
    [InlineData("9223372036854775807:00.000")][InlineData("")][InlineData(null)]
    public void MalformedTimeRejected(string? text) => Assert.False(EditorTime.TryParse(text, out _));
    [Theory]
    [InlineData(0L, 0L, 100L)][InlineData(50L, 49L, 100L)][InlineData(-1L, 10L, 100L)]
    [InlineData(0L, 101L, 100L)]
    public void InvalidCutRangeRejected(long start, long end, long duration) =>
        Assert.Throws<ArgumentException>(() => EditorTime.ValidateRange(start, end, duration));
    [Fact] public void FullDurationAndSingleMillisecondAreAccepted()
    { EditorTime.ValidateRange(0, 1000, 1000); EditorTime.ValidateRange(999000, 1000000, 1000000); }
}

public sealed class EditorRequestTests
{
    [Theory]
    [InlineData("10", 10_000_000L)][InlineData("20", 20_000_000L)]
    [InlineData("25", 25_000_000L)][InlineData("50", 50_000_000L)]
    [InlineData("12.5", 12_500_000L)][InlineData("12,5", 12_500_000L)]
    [InlineData("0.000001", 1L)]
    public void DecimalMbBecomesIntegerBytes(string input, long expected) => Assert.Equal(expected, EditorOptions.ParseMegabytes(input));
    [Theory]
    [InlineData("10 MB")][InlineData("1,000.5")][InlineData("-1")][InlineData("0")]
    [InlineData("1e6")][InlineData(" 10 ")][InlineData("0.0000001")][InlineData("9223372036854775808")]
    public void AmbiguousOrUnrepresentableMbRejected(string input) => Assert.Throws<ArgumentException>(() => EditorOptions.ParseMegabytes(input));
    [Fact]
    public void TargetRequestRetainsExactSelections()
    {
        var request = new EditorOptions(CompressMode.TargetSize, 12_500_001, QualityPreset.High, VideoCodecChoice.H265, ContainerChoice.Mkv, 720).Compress("source");
        Assert.Equal(new CompressRequest("source", CompressMode.TargetSize, 12_500_001, QualityPreset.High, VideoCodecChoice.H265, ContainerChoice.Mkv, 720), request);
    }
    [Fact]
    public void QualityRequestHasNoTargetAndKeepsOriginalResolution()
    {
        var request = new EditorOptions(CompressMode.Quality, 0, QualityPreset.Small).Compress("source");
        Assert.Null(request.TargetBytes); Assert.Null(request.MaxHeight); Assert.Equal(QualityPreset.Small, request.Quality);
    }
    [Theory]
    [InlineData(0L, 720)][InlineData(-1L, 720)][InlineData(100L, 123)]
    public void InvalidOptionsRejected(long bytes, int height) =>
        Assert.Throws<ArgumentException>(() => new EditorOptions(TargetBytes: bytes, MaxHeight: height).Compress("source"));
}

public sealed class EditorJobTests
{
    private static MediaJobResult Result(bool targetMet = true, long bytes = 100) => new(true, "child", "child.mp4", bytes, targetMet, 1, null);
    [Theory]
    [InlineData(false, 100L)][InlineData(true, 101L)][InlineData(false, 101L)]
    public void UnmetTargetNeverClaimsSuccess(bool flag, long bytes)
    { var message = EditorOutcome.Describe(Result(flag, bytes), 100); Assert.Contains("Chưa đạt", message); Assert.DoesNotContain("Đạt dung lượng:", message); }
    [Fact] public void MeasuredEqualityMeetsTarget() => Assert.True(EditorOutcome.TargetAchieved(Result(), 100));
    [Fact] public void FailedJobCannotMeetTarget() => Assert.False(EditorOutcome.TargetAchieved(Result() with { Succeeded = false }, 100));
    [Fact] public void QualityJobDoesNotClaimTarget() => Assert.DoesNotContain("Đạt dung lượng:", EditorOutcome.Describe(Result(), null));
    [Fact] public void MissingFfmpegHasFriendlyExplanation() => Assert.Contains("Thiếu ffmpeg", EditorOutcome.FriendlyError("ffmpeg executable not found"));
    [Fact]
    public async Task CancellationReachesRunnerAndAlwaysUnlocks()
    {
        var session = new EditorJobSession(); var started = new TaskCompletionSource();
        var job = session.Run(async ct => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return Result(); });
        await started.Task; Assert.True(session.IsBusy); session.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job); Assert.False(session.IsBusy);
    }
    [Fact]
    public async Task CancelledLateSuccessIsNotPublished()
    {
        var session = new EditorJobSession(); var finish = new TaskCompletionSource<MediaJobResult>();
        var job = session.Run(_ => finish.Task); session.Cancel(); finish.SetResult(Result());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job); Assert.False(session.IsBusy);
    }
    [Fact]
    public async Task ConcurrentJobRejectedWithoutReplacingCancellation()
    {
        var session = new EditorJobSession(); var finish = new TaskCompletionSource<MediaJobResult>();
        var first = session.Run(_ => finish.Task);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.Run(_ => Task.FromResult(Result())));
        session.Cancel(); finish.SetResult(Result()); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }
    [Fact]
    public async Task FailureUnlocksAndNextJobCanRun()
    {
        var session = new EditorJobSession();
        await Assert.ThrowsAsync<IOException>(() => session.Run(_ => Task.FromException<MediaJobResult>(new IOException("disk"))));
        Assert.False(session.IsBusy); Assert.True((await session.Run(_ => Task.FromResult(Result()))).Succeeded);
    }
}

public sealed class EditorEstimateTests
{
    static SizeEstimate Value(long bytes) => new(bytes, 1000, 50, false, null);
    [Fact]
    public async Task RapidChangesOnlyEstimateLastRequest()
    {
        using var debounce = new EditorEstimateDebouncer(); int calls = 0; long shown = 0;
        Task a = debounce.Run(_ => { calls++; return Task.FromResult(Value(1)); }, v => shown = v.EstimatedBytes, e => throw e, 30);
        Task b = debounce.Run(_ => { calls++; return Task.FromResult(Value(2)); }, v => shown = v.EstimatedBytes, e => throw e, 30);
        await Task.WhenAll(a, b); Assert.Equal(1, calls); Assert.Equal(2, shown);
    }
    [Fact]
    public async Task LateUncooperativeEstimateCannotOverwriteNewValue()
    {
        using var debounce = new EditorEstimateDebouncer(); var late = new TaskCompletionSource<SizeEstimate>(); long shown = 0;
        Task first = debounce.Run(_ => late.Task, v => shown = v.EstimatedBytes, e => throw e, 0);
        await debounce.Run(_ => Task.FromResult(Value(2)), v => shown = v.EstimatedBytes, e => throw e, 0);
        late.SetResult(Value(1)); await first; Assert.Equal(2, shown);
    }
    [Fact]
    public async Task LeavingCancelsEstimateAndSuppressesOldFailure()
    {
        using var debounce = new EditorEstimateDebouncer(); var late = new TaskCompletionSource<SizeEstimate>(); bool applied = false, failed = false;
        Task task = debounce.Run(_ => late.Task, _ => applied = true, _ => failed = true, 0);
        debounce.Dispose(); late.SetException(new IOException("old")); await task;
        Assert.False(applied); Assert.False(failed);
    }
    [Fact]
    public async Task QualityFloorAndCurrentErrorAreDelivered()
    {
        using var debounce = new EditorEstimateDebouncer(); bool low = false; Exception? error = null;
        await debounce.Run(_ => Task.FromResult(Value(1) with { BelowQualityFloor = true }), v => low = v.BelowQualityFloor, e => error = e, 0);
        Assert.True(low);
        await debounce.Run(_ => Task.FromException<SizeEstimate>(new IOException("probe")), _ => { }, e => error = e, 0);
        Assert.IsType<IOException>(error);
    }
}
