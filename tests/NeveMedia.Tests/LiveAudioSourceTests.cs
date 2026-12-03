using System.Buffers.Binary;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai.Live;

namespace NeveMedia.Tests;

public sealed class LiveAudioSourceTests
{
    [Fact] public async Task Legacy_capture_rejects_application_request_instead_of_treating_it_as_an_endpoint()
    {
        var source = new Source();
        await Assert.ThrowsAsync<NotSupportedException>(() => ((ILiveAudioCapture)source).StartAsync(App()));
        Assert.Null(source.Selection.Item2);
    }
    private static LiveSubtitleRequest App(bool mic = false) => new(LiveAudioSourceKind.Application, "12345", "en", null, TranslationEngines.Nllb, IncludeMicrophone: mic);

    [Fact] public async Task Application_routes_only_to_process_capture_and_retains_MTA1_format()
    {
        var app = new Source(); int endpointCalls = 0;
        await using var router = new LiveAudioCaptureRouter(() => { endpointCalls++; return new Source(); }, () => app, true);
        var output = new List<LiveAudioBlock>(); router.BlockCaptured += output.Add;
        await router.StartAsync(App()); app.Emit(new(0, new byte[6400]));
        Assert.Equal((LiveAudioSourceKind.Application, "12345"), app.Selection);
        Assert.Equal(0, endpointCalls); Assert.Equal(6400, Assert.Single(output).Pcm16Mono16k.Length);
        await router.StopAsync(); await router.StopAsync(); Assert.Equal(1, app.Disposals);
    }
    [Theory] [InlineData(null)] [InlineData("0")] [InlineData("-3")] [InlineData("endpoint-id")]
    public async Task Missing_or_invalid_PID_never_opens_an_endpoint(string? pid)
    {
        await using var router = new LiveAudioCaptureRouter(() => throw new Exception("Endpoint must not open"), () => throw new Exception("Invalid target"), true);
        await Assert.ThrowsAsync<IOException>(() => router.StartAsync(App() with { DeviceId = pid }));
    }
    [Fact] public async Task Unsupported_OS_never_activates_or_falls_back()
    {
        await using var router = new LiveAudioCaptureRouter(() => throw new Exception("Endpoint must not open"), () => throw new Exception("Process must not open"), false);
        Assert.Contains("20348", (await Assert.ThrowsAsync<NotSupportedException>(() => router.StartAsync(App()))).Message);
    }
    [Fact] public async Task Failed_activation_releases_source_and_allows_a_fresh_session()
    {
        var bad = new Source { StartError = new IOException("Không kích hoạt được ứng dụng.") }; var good = new Source();
        var sources = new Queue<Source>([bad, good]);
        await using var router = new LiveAudioCaptureRouter(() => throw new Exception("No fallback"), () => sources.Dequeue(), true);
        await Assert.ThrowsAsync<IOException>(() => router.StartAsync(App())); Assert.Equal(1, bad.Disposals);
        await router.StartAsync(App()); await router.StopAsync(); Assert.Equal(1, good.Disposals);
    }
    [Fact] public async Task Closing_target_stops_both_sources_and_never_substitutes_system_audio()
    {
        var app = new Source(); var mic = new Source(); int endpoints = 0;
        await using var router = new LiveAudioCaptureRouter(() => { endpoints++; return mic; }, () => app, true);
        var fault = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        router.Faulted += m => fault.TrySetResult(m);
        await router.StartAsync(App(true)); app.Fail("Ứng dụng đã đóng");
        Assert.Equal("Ứng dụng đã đóng", await fault.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        await router.StopAsync(); Assert.Equal(1, app.Disposals); Assert.Equal(1, mic.Disposals);
        Assert.Equal((LiveAudioSourceKind.Microphone, (string?)null), mic.Selection); Assert.Equal(1, endpoints);
    }
    [Fact] public async Task Microphone_failure_during_start_rolls_back_primary_source()
    {
        var app = new Source(); var mic = new Source { StartError = new IOException("Micro không khả dụng.") };
        await using var router = new LiveAudioCaptureRouter(() => mic, () => app, true);
        await Assert.ThrowsAsync<IOException>(() => router.StartAsync(App(true)));
        Assert.Equal(1, app.Disposals); Assert.Equal(1, mic.Disposals);
    }
    [Fact] public async Task Stop_cancels_pending_activation_and_dispose_is_idempotent()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new Source { Start = async ct => { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); } };
        var router = new LiveAudioCaptureRouter(() => throw new Exception(), () => app, true);
        Task starting = router.StartAsync(App()); await entered.Task;
        await router.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting); Assert.Equal(1, app.Disposals);
        await router.DisposeAsync(); await router.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => router.StartAsync(App()));
    }
    [Fact] public void Mixer_aligns_sample_positions_clips_and_preserves_silent_primary_with_microphone()
    {
        var mixer = new LivePcmMixer();
        Assert.Empty(mixer.Append(Block(0, 24000), 200_000));
        Assert.Empty(mixer.Append(Block(100_000, 24000), 300_000));
        var ready = mixer.Append(Block(600_000, 1234), 700_000);
        Assert.Equal(new long[] { 0, 200_000 }, ready.Select(b => b.StartUs)); var first = ready[0];
        Assert.Equal(0, first.StartUs);
        Assert.Equal(24000, Sample(first, 0)); Assert.Equal(short.MaxValue, Sample(first, 1600));
        Assert.Equal(24000, Sample(ready[1], 0)); Assert.Equal(0, Sample(ready[1], 1600));
        var remaining = Assert.Single(mixer.Flush()); Assert.Equal(600_000, remaining.StartUs);
        Assert.Equal(1234, Sample(remaining, 0)); Assert.Empty(mixer.Flush());
    }
    [Fact] public void Mixer_drops_late_audio_and_remains_bounded_when_one_source_is_silent()
    {
        var mixer = new LivePcmMixer(); var output = new List<LiveAudioBlock>();
        for (int i = 0; i < 100; i++) output.AddRange(mixer.Append(Block(i * 200_000L, 321), (i + 1) * 200_000L));
        Assert.InRange(mixer.Flush().Count, 1, 3); Assert.Equal(0, output[0].StartUs);
        Assert.Empty(mixer.Append(Block(0, 32767), 20_000_000)); Assert.Empty(mixer.Flush());
        Assert.Throws<ArgumentException>(() => new LivePcmMixer().Append(Block(60_000_000, 0), 0));
    }
    private static LiveAudioBlock Block(long start, short sample)
    {
        byte[] pcm = new byte[6400];
        for (int i = 0; i < 3200; i++) BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), sample);
        return new(start, pcm);
    }
    private static short Sample(LiveAudioBlock block, int index) => BinaryPrimitives.ReadInt16LittleEndian(block.Pcm16Mono16k.Span.Slice(index * 2, 2));
    private sealed class Source : ILiveAudioCapture
    {
        public event Action<LiveAudioBlock>? BlockCaptured;
        public event Action<string>? Faulted;
        public (LiveAudioSourceKind, string?) Selection;
        public int Disposals;
        public Exception? StartError;
        public Func<CancellationToken, Task>? Start;
        public Task StartAsync(LiveAudioSourceKind source, string? id, CancellationToken ct = default)
        { Selection = (source, id); return StartError is { } error ? Task.FromException(error) : Start?.Invoke(ct) ?? Task.CompletedTask; }
        public Task StopAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
        public void Emit(LiveAudioBlock b) => BlockCaptured?.Invoke(b);
        public void Fail(string message) => Faulted?.Invoke(message);
    }
}
