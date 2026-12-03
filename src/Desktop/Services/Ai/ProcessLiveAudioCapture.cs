using System.IO;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai.Live;
using NeveMedia.Infrastructure.Windows.Audio;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>Adapts process PCM to the existing endpoint normalizer; MTA1 stays mono PCM16/16 kHz.</summary>
public sealed class ProcessLiveAudioCapture : ILiveAudioCapture
{
    private readonly IProcessLoopbackSource source;
    private PcmNormalizer? normalizer;
    private bool failed, disposed;
    public event Action<LiveAudioBlock>? BlockCaptured;
    public event Action<string>? Faulted;
    public ProcessLiveAudioCapture(IProcessLoopbackSource source)
    {
        this.source = source;
        source.Packet += OnPacket; source.Faulted += OnFault;
    }
    public async Task StartAsync(LiveAudioSourceKind kind, string? deviceId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (kind != LiveAudioSourceKind.Application || !int.TryParse(deviceId, out int pid) || pid <= 0 || pid == Environment.ProcessId)
            throw new IOException("Hãy làm mới và chọn ứng dụng cần nghe.");
        if (normalizer is not null) throw new InvalidOperationException("Đang thu âm ứng dụng.");
        failed = false;
        normalizer = new(44100, 2);
        normalizer.BlockReady += OnBlock;
        try { await source.StartAsync(pid, cancellationToken).ConfigureAwait(false); }
        catch { await StopAsync().ConfigureAwait(false); throw; }
    }
    private void OnBlock(LiveAudioBlock block) => BlockCaptured?.Invoke(block);
    private void OnPacket(ProcessAudioPacket packet)
    {
        if (normalizer is not { } converter || failed) return;
        try
        {
            if (packet.ElapsedUs < 0 || packet.Pcm.Length % 4 != 0 || packet.Pcm.Length > 176400)
                throw new IOException("Ứng dụng trả định dạng âm thanh không hợp lệ.");
            converter.SynchronizeSegment(packet.ElapsedUs, packet.Pcm.Length / 4);
            converter.AppendPcm(packet.Pcm.Span, 16, false);
        }
        catch (Exception) { OnFault("Không chuyển đổi được âm thanh ứng dụng."); }
    }
    private void OnFault(string message) { failed = true; Faulted?.Invoke(message); }
    public async Task StopAsync()
    {
        await source.StopAsync().ConfigureAwait(false); // Joins callbacks before touching the converter.
        var previous = normalizer; normalizer = null;
        if (previous is null) return;
        try { if (!failed) previous.Flush(); }
        finally { previous.BlockReady -= OnBlock; }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try { await StopAsync().ConfigureAwait(false); }
        finally
        {
            source.Packet -= OnPacket; source.Faulted -= OnFault;
            await source.DisposeAsync().ConfigureAwait(false);
        }
    }
}
