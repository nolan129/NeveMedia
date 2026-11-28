using System.IO;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Windows.Tests;

public sealed class LiveUiOverlayTests
{
    [Fact] public void Presentation_selects_two_lines_dims_partial_and_clears_on_stop()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        var cue = new SubtitleCue("one", 0, 1_000_000, "hello", null, "en", 1, SubtitleCueStatus.Partial);
        text.Accept(cue); Assert.True((bool)text.IsVisible); Assert.True((bool)text.IsPartial);
        Assert.Equal("hello", (string)text.Primary); Assert.Equal("", (string)text.Secondary);
        text.Accept(cue with { Revision = 2, Status = SubtitleCueStatus.Final, TranslatedText = "xin chào" });
        Assert.Equal("xin chào", (string)text.Primary); Assert.Equal("hello", (string)text.Secondary); Assert.False((bool)text.IsPartial);
        text.Stop(); Assert.False((bool)text.IsVisible); Assert.Equal("", (string)text.Primary);
    }

    [Fact] public void Silence_hides_at_four_seconds_and_late_translation_does_not_revive_or_replace_newer_speech()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        var cue = new SubtitleCue("one", 0, 1_000_000, "hello", null, "en", 1, SubtitleCueStatus.Final);
        text.Accept(cue); clock.Advance(3.99); Assert.True((bool)text.IsVisible);
        text.Accept(cue with { Revision = 2, TranslatedText = "xin chào" }); clock.Advance(.01); Assert.False((bool)text.IsVisible);
        text.Accept(cue with { Revision = 3, TranslatedText = "chào" }); Assert.False((bool)text.IsVisible);
        var next = cue with { Id = "two", StartUs = 1_000_000, EndUs = 2_000_000, SourceText = "next" };
        text.Accept(next); Assert.True((bool)text.IsVisible); Assert.Equal("next", (string)text.Primary);
        text.Accept(cue with { Revision = 4, TranslatedText = "cũ" }); Assert.Equal("next", (string)text.Primary);
    }

    [Fact] public void New_partial_refreshes_silence_and_gap_is_visible()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        var cue = new SubtitleCue("one", 0, 1_000_000, "hel", null, "en", 1, SubtitleCueStatus.Partial);
        text.Accept(cue); clock.Advance(3);
        text.Accept(cue with { Revision = 2, SourceText = "hello" }); clock.Advance(3); Assert.True((bool)text.IsVisible);
        text.Accept(new SubtitleCue("gap", 1_000_000, 2_000_000, "", null, "und", 1, SubtitleCueStatus.Gap));
        Assert.Equal("— bỏ qua đoạn do quá tải —", (string)text.Primary);
    }

    [Fact] public void Follow_pauses_for_user_scroll_and_resumes_at_bottom_or_explicitly()
    {
        dynamic scroll = LiveUiDesktop.New("Services.Ai.LiveTranscriptScroll"); Assert.True((bool)scroll.Follow);
        scroll.UserScrolled(10d, 100d); Assert.False((bool)scroll.Follow);
        scroll.UserScrolled(99d, 100d); Assert.True((bool)scroll.Follow);
        scroll.UserScrolled(0d, 100d); scroll.Resume(); Assert.True((bool)scroll.Follow);
    }

    [Theory]
    [InlineData(-1, -10, 16, 0)] [InlineData(100, 99, 64, 80)]
    [InlineData(double.NaN, double.PositiveInfinity, 32, 50)]
    public void Preferences_clamp_font_opacity_and_geometry(double font, double opacity, double expectedFont, double expectedOpacity)
    {
        dynamic prefs = LiveUiDesktop.Preferences(font, opacity, x: -5, y: 5, width: 2, height: -1).Normalize();
        Assert.Equal(expectedFont, (double)prefs.FontSize); Assert.Equal(expectedOpacity, (double)prefs.BackgroundPercent);
        Assert.Equal(0d, (double)prefs.X); Assert.InRange((double)prefs.Y, 0, 1 - (double)prefs.Height);
        Assert.True((bool)prefs.ExcludeFromCapture);
    }

    [Fact] public async Task Preferences_round_trip_in_real_settings_and_repair_invalid_values()
    {
        string directory = Path.Combine(Path.GetTempPath(), "NeveMedia-LiveUi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(directory, "settings.sqlite"));
            dynamic prefs = LiveUiDesktop.Preferences(48, 20, "DISPLAY-2", false, .2, .6, .6, .3);
            await (Task)prefs.SaveAsync(store);
            dynamic loaded = await Load(store);
            Assert.Equal(48d, (double)loaded.FontSize); Assert.Equal(20d, (double)loaded.BackgroundPercent);
            Assert.Equal("DISPLAY-2", (string)loaded.Monitor); Assert.False((bool)loaded.ExcludeFromCapture);
            Assert.Equal(.2, (double)loaded.X); Assert.Equal(.6, (double)loaded.Y); Assert.Equal(.6, (double)loaded.Width);
            await store.ExecuteAsync(s => { s.SetSetting("ai.live.overlay.fontSize", "NaN"); s.SetSetting("ai.live.overlay.backgroundPercent", "100"); return Task.FromResult(true); });
            loaded = await Load(store); Assert.Equal(32d, (double)loaded.FontSize); Assert.Equal(80d, (double)loaded.BackgroundPercent);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
    private static async Task<object> Load(SqliteArtifactStore store)
    {
        var task = (Task)LiveUiDesktop.Type("Services.LiveOverlayPreferences").GetMethod("LoadAsync")!.Invoke(null, [store])!;
        await task; return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    [Fact] public Task Settings_serialize_changes_flush_and_restore_last_durable_snapshot_on_failure() => LiveUiDesktop.Sta(async () =>
    {
        object saved = LiveUiDesktop.Preferences(); bool fail = false;
        dynamic settings = LiveUiDesktop.OverlaySettings(() => saved,
            p => { if (fail) throw new IOException("disk"); saved = p; return Task.CompletedTask; }, LiveUiDesktop.Dispatch);
        await (Task)settings.InitializeAsync(); settings.FontSize = 100d; settings.BackgroundPercent = 15d;
        settings.RememberGeometry(.1, .2, .5, .3); await (Task)settings.FlushAsync(); await LiveUiDesktop.Drain();
        dynamic durable = saved; Assert.Equal(64d, (double)durable.FontSize); Assert.Equal(15d, (double)durable.BackgroundPercent);
        Assert.Equal(.5, (double)durable.Width);
        fail = true; settings.FontSize = 20d; await (Task)settings.FlushAsync(); await LiveUiDesktop.Drain();
        Assert.Equal(64d, (double)settings.FontSize); Assert.Contains("Không lưu được", (string)settings.Status);
        settings.IsMoving = true; settings.DoneCommand.Execute(null); Assert.False((bool)settings.IsMoving);
        await (Task)settings.ShutdownAsync();
    });
}
