using System.Globalization;
using NeveMedia.Application;

namespace NeveMedia.Desktop.Services;

/// <summary>Geometry is a fraction of the selected monitor work area (physical pixels).</summary>
public sealed record LiveOverlayPreferences(double FontSize = 32, double BackgroundPercent = 50,
    string Monitor = "", bool ExcludeFromCapture = true, double X = .15, double Y = .78, double Width = .7, double Height = .18)
{
    private static double Clamp(double value, double min, double max, double fallback) =>
        Math.Clamp(double.IsFinite(value) ? value : fallback, min, max);
    public LiveOverlayPreferences Normalize()
    {
        double width = Clamp(Width, .2, 1, .7), height = Clamp(Height, .08, .6, .18);
        return this with { FontSize = Clamp(FontSize, 16, 64, 32), BackgroundPercent = Clamp(BackgroundPercent, 0, 80, 50),
            Monitor = Monitor ?? "", Width = width, Height = height,
            X = Clamp(X, 0, 1 - width, .15), Y = Clamp(Y, 0, 1 - height, .78) };
    }
    public static Task<LiveOverlayPreferences> LoadAsync(IArtifactStore store) => store.ExecuteAsync(s =>
    {
        double Number(string key, double fallback) => double.TryParse(s.GetSetting("ai.live.overlay." + key),
            NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
        var result = new LiveOverlayPreferences(Number("fontSize", 32), Number("backgroundPercent", 50),
            s.GetSetting("ai.live.overlay.monitor") ?? "", s.GetSetting("ai.live.overlay.excludeFromCapture") != "false",
            Number("x", .15), Number("y", .78), Number("width", .7), Number("height", .18));
        return Task.FromResult(result.Normalize());
    });
    public Task SaveAsync(IArtifactStore store) => store.ExecuteAsync(async s =>
    {
        var p = Normalize();
        await s.AtomicAsync(() =>
        {
            void Number(string key, double value) => s.SetSetting("ai.live.overlay." + key, value.ToString("R", CultureInfo.InvariantCulture));
            Number("fontSize", p.FontSize); Number("backgroundPercent", p.BackgroundPercent);
            Number("x", p.X); Number("y", p.Y); Number("width", p.Width); Number("height", p.Height);
            s.SetSetting("ai.live.overlay.monitor", p.Monitor);
            s.SetSetting("ai.live.overlay.excludeFromCapture", p.ExcludeFromCapture ? "true" : "false");
            return Task.CompletedTask;
        });
        return true;
    });
}
