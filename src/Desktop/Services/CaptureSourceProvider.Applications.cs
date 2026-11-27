using System.Text.Json;

namespace NeveMedia.Desktop.Services;

public sealed record CaptureAudioApplication(int ProcessId, string Label);

public static class ApplicationSourceInventory
{
    // The process owning a top-level window is the root of its captured process tree.
    public static IReadOnlyList<CaptureAudioApplication> FromProbe(JsonElement windows, int ownProcessId) => windows.EnumerateArray()
        .Where(w => w.TryGetProperty("pid", out var pid) && pid.TryGetInt32(out int id) && id > 0 && id != ownProcessId)
        .GroupBy(w => w.GetProperty("pid").GetInt32())
        .Select(group => new CaptureAudioApplication(group.Key,
            $"{group.Select(w => w.GetProperty("title").GetString()).Where(t => !string.IsNullOrWhiteSpace(t)).Order(StringComparer.CurrentCulture).FirstOrDefault() ?? "Ứng dụng"} (PID {group.Key})"))
        .OrderBy(app => app.Label, StringComparer.CurrentCulture).ToArray();
}
