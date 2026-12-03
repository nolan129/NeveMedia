using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai.Live;
using NeveMedia.Infrastructure.Windows.Audio;

namespace NeveMedia.Desktop.Services.Ai;

public static class LiveAudioServices
{
    public static ILiveAudioCapture CreateCapture() => new LiveAudioCaptureRouter(
        () => new WasapiLiveAudioCapture(), () => new ProcessLiveAudioCapture(new ProcessLoopbackSource()),
        ProcessLoopbackSource.IsSupported);
}
