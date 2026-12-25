using System.Text.Json;
using NeveMedia.Application;

namespace NeveMedia.Desktop.Services;

internal sealed record RememberedRegion(string MonitorId, string DeviceName, PixelRect Region, PixelRect MonitorBounds);
internal sealed record OverlayPreferences(bool ShowBorder = true, RememberedRegion[]? Regions = null, bool ShowCameraPreview = true)
{
    internal const string SettingKey = "recording.overlays.v1";

    internal static Task<OverlayPreferences> Load(IArtifactStore store) => store.ExecuteAsync(s =>
    {
        var json = s.GetSetting(SettingKey);
        try { return Task.FromResult(json is null ? new() : JsonSerializer.Deserialize<OverlayPreferences>(json) ?? new()); }
        catch (JsonException) { return Task.FromResult(new OverlayPreferences()); }
    });

    internal Task Save(IArtifactStore store) => store.ExecuteAsync(s =>
    {
        s.SetSetting(SettingKey, JsonSerializer.Serialize(this));
        return Task.FromResult(true);
    });

    internal PixelRect? Restore(CaptureSource source)
    {
        var saved = Regions?.FirstOrDefault(r => r is not null && Matches(r, source));
        return saved is { Region.Width: >= 2, Region.Height: >= 2, MonitorBounds.Width: >= 2, MonitorBounds.Height: >= 2 }
            // A region over several screens means nothing once they are arranged differently.
            && (!source.IsAllScreens || saved.MonitorBounds == source.Bounds)
            ? RegionGeometry.Restore(source.Bounds, saved.Region) : null;
    }

    internal static bool Matches(RememberedRegion saved, CaptureSource source) =>
        !string.IsNullOrEmpty(saved.DeviceName) && !string.IsNullOrEmpty(source.NativeTarget)
            ? string.Equals(saved.DeviceName, source.NativeTarget, StringComparison.OrdinalIgnoreCase)
            : saved.MonitorId == source.Id;
}
