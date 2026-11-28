using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Windows.Tests;

public class PostRecSubsPreferencesTests
{
    [Fact]
    public async Task Default_is_off_old_live_setting_is_ignored_and_new_setting_round_trips()
    {
        string root = Path.Combine(Path.GetTempPath(), "PostRecSubs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(root, "db.sqlite")); await store.InitializeAsync();
            await store.ExecuteAsync(s => { s.SetSetting("ai.recording.subtitles.enabled", "True"); return Task.FromResult(true); });
            var type = SubtitledExportTests.Type("Services.Ai.PostRecordingSubtitlePreferences");
            dynamic settings = Activator.CreateInstance(type, store)!;
            Assert.False(await (Task<bool>)settings.LoadAsync());
            await (Task)settings.SaveAsync(true);
            Assert.Equal("True", await store.ExecuteAsync(s => Task.FromResult(s.GetSetting("ai.recording.autoSubtitles"))));
            dynamic reloaded = Activator.CreateInstance(type, store)!;
            Assert.True(await (Task<bool>)reloaded.LoadAsync());
            await (Task)reloaded.SaveAsync(false); Assert.False(await (Task<bool>)settings.LoadAsync());
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task CPU_fallback_notice_does_not_require_installing_runtime_again()
    {
        var engine = new SubtitleFixture.Engine();
        var probe = new SubtitleFixture.Probe { Value = new(true, "fixture", false, null,
            "Không có CUDA khả dụng; AI dùng CPU. Kiểm tra driver/CUDA trong Cài đặt > Model & Tài nguyên.") };
        dynamic session = SubtitleFixture.Session(engine, probe: probe);
        SubtitleFixture.Set(session, "Profile", 2); await (Task)session.GenerateAsync();
        Assert.Equal(1, engine.Calls); Assert.False((bool)session.NeedsSetup);
        Assert.Equal("cpu", engine.Last!.Profile);
    }
}
