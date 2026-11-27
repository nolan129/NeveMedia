using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Windows.Audio;

public sealed class WasapiLiveAudioCapture : ILiveAudioCapture
{
    private readonly SemaphoreSlim lifecycle = new(1);
    private readonly object audioLock = new();
    private WasapiCapture? capture;
    private MMDevice? device;
    private PcmNormalizer? normalizer;
    private Stopwatch? clock;
    private volatile bool stopping;
    private bool disposed;
    private int faulted;
    public event Action<LiveAudioBlock>? BlockCaptured;
    public event Action<string>? Faulted;
    public async Task StartAsync(LiveAudioSourceKind source, string? deviceId, CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (capture is not null) throw new InvalidOperationException("Đang thu âm cho phụ đề trực tiếp.");
            if (!Enum.IsDefined(source)) throw new ArgumentException("Nguồn âm thanh không hợp lệ.");
            try
            {
                stopping = false; faulted = 0;
                using var enumerator = new MMDeviceEnumerator();
                device = deviceId is null ? enumerator.GetDefaultAudioEndpoint(source == LiveAudioSourceKind.SystemLoopback ? DataFlow.Render : DataFlow.Capture, Role.Multimedia) : enumerator.GetDevice(deviceId);
                capture = source == LiveAudioSourceKind.SystemLoopback ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
                var format = capture.WaveFormat;
                normalizer = new(format.SampleRate, format.Channels);
                normalizer.BlockReady += block => BlockCaptured?.Invoke(block);
                capture.DataAvailable += OnData;
                capture.RecordingStopped += OnStopped;
                clock = Stopwatch.StartNew();
                capture.StartRecording();
            }
            catch
            {
                Release();
                throw new IOException("Không mở được thiết bị âm thanh. Hãy kiểm tra micro, tai nghe và quyền thu âm.");
            }
        }
        finally { lifecycle.Release(); }
    }
    private void OnData(object? sender, WaveInEventArgs e)
    {
        try
        {
            lock (audioLock)
            {
                if (stopping || capture is null || normalizer is null) return;
                var format = capture.WaveFormat;
                normalizer.SynchronizeSegment(clock!.Elapsed.Ticks / 10, e.BytesRecorded / format.BlockAlign);
                bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat || format is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
                normalizer.AppendPcm(e.Buffer.AsSpan(0, e.BytesRecorded), format.BitsPerSample, floating);
            }
        }
        catch (Exception) { ReportFault(); }
    }
    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (!stopping) ReportFault();
    }
    private void ReportFault()
    {
        if (Interlocked.Exchange(ref faulted, 1) != 0) return;
        // Subscriber failures must not escape the NAudio thread either.
        try { Faulted?.Invoke("Thiết bị âm thanh đã ngắt hoặc không còn khả dụng. Hãy kiểm tra micro/tai nghe rồi bật lại phụ đề trực tiếp."); }
        catch (Exception) { /* Event subscriber failed; capture cleanup still runs on its own task. */ }
        _ = Task.Run(StopAsync);
    }
    public async Task StopAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            stopping = true;
            // Never hold audioLock across StopRecording (NAudio joins its callback thread).
            try { capture?.StopRecording(); }
            catch (Exception) { ReportFault(); }
            lock (audioLock)
            {
                try { normalizer?.Flush(); }
                finally { Release(); }
            }
        }
        finally { lifecycle.Release(); }
    }
    private void Release()
    {
        if (capture is not null)
        {
            capture.DataAvailable -= OnData; capture.RecordingStopped -= OnStopped;
            capture.Dispose(); capture = null;
        }
        normalizer = null; device?.Dispose(); device = null; clock = null;
    }
    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync();
        try { disposed = true; } finally { lifecycle.Release(); }
        await StopAsync();
    }
}
