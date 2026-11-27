using System.ComponentModel;
using System.Diagnostics;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Recorder.Worker;

/// <summary>Checks process loopback before allocating any capture or output resources.</summary>
internal static class CapturePreflight
{
    internal static void ValidateAudio(CaptureAudio audio, int windowsBuild, Func<int, bool>? isProcessAlive = null)
    {
        if (!audio.UsesApplication) return;
        if (audio.ProcessId is not > 0)
            throw new ProtocolException("InvalidPayload", "Thu âm ứng dụng cần processId nguyên dương.");
        if (!ProcessAudioCapability.IsSupported(windowsBuild))
            throw new ProtocolException("ApplicationAudioUnsupported", ProcessAudioCapability.UnavailableReason(windowsBuild, true)!);
        if (!(isProcessAlive ?? IsProcessAlive)(audio.ProcessId.Value))
            throw new ProtocolException("ApplicationProcessUnavailable",
                $"Ứng dụng đã chọn (PID {audio.ProcessId}) đã đóng hoặc không thể truy cập. Hãy làm mới và chọn lại ứng dụng; không chuyển sang thu toàn hệ thống.");
    }

    private static bool IsProcessAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}
