using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Recorder.Worker;

/// <summary>Constant storage; native callbacks only merge peaks, never write to IPC or dispatch UI work.</summary>
internal sealed class AudioPeakAccumulator
{
    private readonly object sync = new();
    private string? systemId, microphoneId;
    private double? systemPeak, microphonePeak;
    private bool active;

    public void Configure(string? system, string? microphone)
    {
        lock (sync) { systemId = system; microphoneId = microphone; systemPeak = microphonePeak = null; }
    }

    public void SetActive(bool value)
    {
        lock (sync) { active = value; systemPeak = microphonePeak = null; }
    }

    public void Add(string id, double peak)
    {
        if (!double.IsFinite(peak) || peak < 0) return;
        peak = Math.Min(1, peak);
        lock (sync)
        {
            if (!active) return;
            if (id == systemId) systemPeak = Math.Max(systemPeak ?? 0, peak);
            if (id == microphoneId) microphonePeak = Math.Max(microphonePeak ?? 0, peak);
        }
    }

    public RecorderAudioMeter? Take()
    {
        lock (sync)
        {
            if (!active || systemId is null && microphoneId is null) return null;
            var result = new RecorderAudioMeter(systemPeak, microphonePeak);
            systemPeak = microphonePeak = null;
            return result;
        }
    }
}
