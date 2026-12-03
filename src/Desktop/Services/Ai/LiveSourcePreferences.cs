using NeveMedia.Application;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

public sealed class LiveSourcePreferences(IArtifactStore store) : ILiveSourcePreferences
{
    public const string SettingKey = "ai.live.sourceKind";
    public Task<LiveAudioSourceKind> LoadAsync() => store.ExecuteAsync(s => Task.FromResult(
        Enum.TryParse<LiveAudioSourceKind>(s.GetSetting(SettingKey), out var value) && Enum.IsDefined(value)
            ? value : LiveAudioSourceKind.SystemLoopback));
    public Task SaveAsync(LiveAudioSourceKind source) => store.ExecuteAsync(async s =>
    {
        if (!Enum.IsDefined(source)) throw new ArgumentException("Nguồn âm thanh không hợp lệ.");
        await s.AtomicAsync(() => { s.SetSetting(SettingKey, source.ToString()); return Task.CompletedTask; });
        return true;
    });
}
