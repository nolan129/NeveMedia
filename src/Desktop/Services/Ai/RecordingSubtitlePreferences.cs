using NeveMedia.Application;

namespace NeveMedia.Desktop.Services.Ai;

public sealed class RecordingSubtitlePreferences(IArtifactStore store)
{
    public const string EnabledKey = "ai.recording.subtitles.enabled";
    public Task<bool> LoadAsync() => store.ExecuteAsync(s => Task.FromResult(bool.TryParse(s.GetSetting(EnabledKey), out var enabled) && enabled));
    public Task SaveAsync(bool enabled) => store.ExecuteAsync(s => { s.SetSetting(EnabledKey, enabled.ToString()); return Task.FromResult(true); });
}
