using System.Runtime.CompilerServices;
using NeveMedia.Application.Recording;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Media;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Desktop.Services.Recording;

internal sealed class RecorderBackend(RecordingRequest request, IRecorderService host,
    Action<RecorderAudioMeter>? audioMeter = null, Action<RecorderAudioGap>? audioGap = null) : IRecordingBackend
{
    public Task StartAsync(RecordingPaths paths, CancellationToken ct) => host.StartAsync(request.SessionId, Map(request, paths), ct);
    internal static StartCaptureRequest Map(RecordingRequest request, RecordingPaths paths)
    {
        bool desktop = request.Source.IsAllScreens;
        var region = desktop ? request.Region ?? request.Source.Bounds : request.Region;
        var kind = desktop ? CaptureSourceKind.Desktop : request.Source.Kind switch
        {
            CaptureKind.Window => CaptureSourceKind.Window,
            CaptureKind.Region => CaptureSourceKind.Region,
            _ => CaptureSourceKind.Monitor
        };
        long? window = kind == CaptureSourceKind.Window
            ? long.TryParse(request.Source.NativeTarget, out long handle) && handle > 0 ? handle : throw new ArgumentException("Cửa sổ không hợp lệ.") : null;
        var source = new NeveMedia.Recorder.Protocol.CaptureSource(kind,
            desktop || kind == CaptureSourceKind.Window ? null : request.Source.NativeTarget, window,
            region is { } r ? new(r.X, r.Y, r.Width, r.Height) : null);
        var mode = request.ApplicationAudio
            ? request.Microphone ? CaptureAudioMode.ApplicationAndMicrophone : CaptureAudioMode.Application
            : (request.SystemAudio, request.Microphone) switch
        {
            (true, true) => CaptureAudioMode.SystemAndMicrophone, (true, false) => CaptureAudioMode.System,
            (false, true) => CaptureAudioMode.Microphone, _ => CaptureAudioMode.Off
        };
        var start = new StartCaptureRequest(paths.SessionDirectory, paths.PartialPath, paths.OutputPath, paths.ArtifactId,
            source, new(mode, request.ApplicationAudio ? null : Device(request.OutputDeviceKey), Device(request.MicrophoneDeviceKey),
                request.ApplicationAudio ? request.ProcessId : null),
            CustomProfile: new(request.MaxWidth, request.MaxHeight, request.Fps, checked(request.VideoKbps * 1000), checked(request.AudioKbps * 1000)),
            IncludeCursor: request.Cursor, IncludeClickEffect: request.Cursor && request.ClickEffect, Camera: request.Camera);
        start.Validate();
        if (request.Source.Kind == CaptureKind.Region)
        {
            var chosen = request.Region ?? throw new ArgumentException("Chưa chọn vùng quay.");
            var bounds = request.Source.Bounds;
            if (chosen.X < bounds.X || chosen.Y < bounds.Y || chosen.Right > bounds.Right || chosen.Bottom > bounds.Bottom)
                throw new ArgumentException("Vùng quay phải nằm trọn trong màn hình đã chọn.");
        }
        return start;
    }
    private static string? Device(string key) => string.IsNullOrEmpty(key) || key == "default" ? null : key;
    public Task PauseAsync() => host.PauseAsync();
    public Task ResumeAsync() => host.ResumeAsync();
    public async Task<RecordingOutput> StopAsync()
    {
        var result = await host.StopAsync().ConfigureAwait(false);
        return new(result.ArtifactId, result.Path);
    }
    public Task CancelAsync() => host.CancelAsync();
    public async IAsyncEnumerable<RecordingUpdate> Events([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var message in host.Events(ct).ConfigureAwait(false))
        {
            if (message.Type == "AudioMeter") audioMeter?.Invoke(message.ReadPayload<RecorderAudioMeter>());
            else if (message.Type == "AudioGap") audioGap?.Invoke(message.ReadPayload<RecorderAudioGap>());
            else if (message.Type == "JobFailed")
            {
                var failure = message.ReadPayload<RecorderFailure>();
                yield return new(NeveMedia.Domain.RecordingState.Failed, Message: failure.Message,
                    RecoveryPath: failure.RecoveryPath, TerminalFailure: failure.Terminal);
            }
            else if (message.Type == "Warning")
            {
                var notice = message.ReadPayload<RecorderNotice>();
                yield return new(NeveMedia.Domain.RecordingState.Recording, host.Snapshot.DurationUs, Message: notice.Message);
            }
            else if (message.Type is "CaptureStarted" or "CapturePaused" or "CaptureResumed" or "Progress" or "ArtifactFinalizing")
            {
                var snapshot = message.ReadPayload<RecorderSnapshot>();
                yield return new(NeveMedia.Domain.RecordingState.Recording, snapshot.DurationUs, snapshot.AudioPeak);
            }
        }
    }
    public ValueTask DisposeAsync() => host.DisposeAsync();
}
