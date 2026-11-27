using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

public sealed class ClipboardTestAccessTests
{
    [Fact]
    public async Task BusyAcquisitionRetriesWithoutChangingContents()
    {
        var api = new FakeClipboardApi { BusyCount = 2, Contents = new([@"C:\test.mp4"], Guid.NewGuid().ToString()) };
        var delays = new List<TimeSpan>();
        var result = await ClipboardTestAccess.ReadAsync(api, (delay, _) => { delays.Add(delay); return Task.CompletedTask; });
        Assert.Same(api.Contents, result);
        Assert.Equal(3, api.Opens);
        Assert.Equal([TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(50)], delays);
    }

    [Fact]
    public async Task PermanentContentionFailsAfterBoundedAttempts()
    {
        var api = new FakeClipboardApi { Busy = true };
        var delays = new List<TimeSpan>();
        var error = await Assert.ThrowsAsync<IOException>(() => ClipboardTestAccess.ReadAsync(api,
            (delay, _) => { delays.Add(delay); return Task.CompletedTask; }));
        Assert.Contains("6 read attempts", error.Message);
        Assert.Equal(6, api.Opens);
        Assert.Equal(5, delays.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(775), TimeSpan.FromTicks(delays.Sum(delay => delay.Ticks)));
    }

    [Fact]
    public async Task EmptyOrForeignClipboardIsReturnedImmediatelyForCallerAssertions()
    {
        var api = new FakeClipboardApi();
        var result = await ClipboardTestAccess.ReadAsync(api, (_, _) => throw new InvalidOperationException("Must not retry content assertions"));
        Assert.Empty(result.Paths);
        Assert.Null(result.Marker);
        Assert.Equal(1, api.Opens);
    }

    [Fact]
    public async Task MalformedDataIsNotRetried()
    {
        var api = new FakeClipboardApi { ThrowOnRead = true };
        await Assert.ThrowsAsync<InvalidDataException>(() => ClipboardTestAccess.ReadAsync(api,
            (_, _) => throw new InvalidOperationException("Must not retry malformed data")));
        Assert.Equal(1, api.Opens);
    }

    [Fact]
    public async Task CancellationInterruptsBackoffWithoutAnotherRead()
    {
        var api = new FakeClipboardApi { Busy = true };
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = ClipboardTestAccess.ReadAsync(api, (_, ct) =>
        {
            entered.SetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }, cancellation.Token);
        await entered.Task;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Equal(1, api.Opens);
    }
}
