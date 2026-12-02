using System.Globalization;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Desktop.Services.Recording;

public interface IRecordingAudioTelemetry
{
    RecorderAudioMeter? AudioMeter { get; }
}

public static class RecordingAudioLevels
{
    public static string Label(string source, double? peak) => source + ": " + (peak switch
    {
        null => "—",
        <= 0 => "−∞ dBFS",
        _ => (20 * Math.Log10(Math.Clamp(peak.Value, 0, 1))).ToString("0.0", CultureInfo.InvariantCulture) + " dBFS"
    });
}
