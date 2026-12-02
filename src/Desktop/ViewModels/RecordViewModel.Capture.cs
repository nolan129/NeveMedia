using System.ComponentModel;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed partial class RecordViewModel
{
    private string captureFormat = "mp4", microphoneKey = "default";
    private Task captureSettingsWrite = Task.CompletedTask;
    private IArtifactStore? captureStore;
    private bool restoringCapture;
    private sealed record Options(bool SystemAudio = true, bool Microphone = false, bool Cursor = true,
        bool ClickEffect = true, string MicrophoneKey = "default", NeveMedia.Recorder.Protocol.CaptureCamera? Camera = null);
    public sealed record MicrophoneChoice(int Index, string Label);
    public IReadOnlyList<MicrophoneChoice> MicrophoneChoices => new[] { new MicrophoneChoice(0, UiText.Get("DefaultDevice")) }
        .Concat(audioDevices.Select((d, i) => (d, i)).Where(x => sources is not Services.WorkerCaptureSourceProvider worker ||
            worker.MicrophoneDevices.Any(d => d.Id == x.d.Id)).Select(x => new MicrophoneChoice(x.i + 1, x.d.Label))).ToArray();
    public string CaptureFormat
    {
        get => captureFormat;
        set { if (value is "mp4" or "gif") Set(ref captureFormat, value); }
    }
    public async Task InitializeCaptureSettings(IArtifactStore store)
    {
        var saved = await store.ExecuteAsync(s => Task.FromResult((Format: s.GetSetting("capture.recordFormat"), Options: s.GetSetting("recording.captureOptions"))));
        Options settings = new();
        if (saved.Options is not null)
        {
            try { settings = JsonSerializer.Deserialize<Options>(saved.Options) ?? settings; }
            catch (JsonException e) { Shell.ReportError(e); }
        }
        restoringCapture = true;
        try
        {
            CaptureFormat = saved.Format ?? "mp4";
            SystemAudio = settings.SystemAudio; Microphone = settings.Microphone; Cursor = settings.Cursor; ClickEffect = settings.ClickEffect;
            microphoneKey = settings.MicrophoneKey; RestoreMicrophoneDevice();
            RestoreCamera(settings.Camera);
        }
        finally { restoringCapture = false; }
        captureStore = store; PropertyChanged += CaptureSettingChanged;
    }
    private void RestoreMicrophoneDevice()
    {
        bool previous = restoringCapture; restoringCapture = true;
        try { MicrophoneDeviceIndex = Math.Max(0, audioDevices.ToList().FindIndex(d => d.Id == microphoneKey) + 1); }
        finally { restoringCapture = previous; }
    }
    private void CaptureSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (restoringCapture || captureStore is null || e.PropertyName is not
            (nameof(SystemAudio) or nameof(Microphone) or nameof(Cursor) or nameof(ClickEffect) or nameof(MicrophoneDeviceIndex) or nameof(CaptureFormat)
            or nameof(CameraEnabled) or nameof(CameraDeviceId) or nameof(CameraCornerIndex) or nameof(CameraSizeIndex))) return;
        if (e.PropertyName == nameof(MicrophoneDeviceIndex)) microphoneKey = DeviceKey(MicrophoneDeviceIndex, false);
        var snapshot = JsonSerializer.Serialize(new Options(systemAudio, microphone, Cursor, ClickEffect, microphoneKey, camera));
        string format = CaptureFormat; var store = captureStore;
        captureSettingsWrite = WriteCaptureSettings(captureSettingsWrite, store, snapshot, format);
    }
    private async Task WriteCaptureSettings(Task previous, IArtifactStore store, string snapshot, string format)
    {
        try
        {
            await previous;
            await store.ExecuteAsync(async s =>
            {
                await s.AtomicAsync(() => { s.SetSetting("capture.recordFormat", format); s.SetSetting("recording.captureOptions", snapshot); return Task.CompletedTask; });
                return true;
            });
        }
        catch (Exception error) { Shell.ReportError(error); }
    }
    public Task FlushCaptureSettings() => captureSettingsWrite;
}
