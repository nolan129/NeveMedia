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

    [Fact] public void Silence_hides_at_four_seconds_and_a_late_translation_gets_its_own_reading_time()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        var cue = new SubtitleCue("one", 0, 1_000_000, "hello", null, "en", 1, SubtitleCueStatus.Final);
        text.Accept(cue); clock.Advance(3.99); Assert.True((bool)text.IsVisible);
        text.Accept(cue with { Revision = 2 }); clock.Advance(.01); Assert.False((bool)text.IsVisible); // Nothing new to read.
        text.Accept(cue with { Revision = 3, TranslatedText = "xin chào" }); Assert.True((bool)text.IsVisible);
        clock.Advance(3.99); Assert.Equal("xin chào", (string)text.Primary); clock.Advance(.01); Assert.False((bool)text.IsVisible);
    }

    [Fact] public void Next_sentence_moves_the_translation_up_instead_of_replacing_it()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        var one = new SubtitleCue("one", 0, 1_000_000, "hello", "xin chào", "en", 1, SubtitleCueStatus.Final);
        text.Accept(one); Assert.Equal("", (string)text.Previous);
        var two = new SubtitleCue("two", 1_000_000, 2_000_000, "how are", null, "en", 1, SubtitleCueStatus.Partial);
        text.Accept(two);
        Assert.Equal("xin chào", (string)text.Primary); Assert.Equal("how are", (string)text.Secondary); Assert.False((bool)text.IsPartial);
        text.Accept(two with { Revision = 2, TranslatedText = "bạn thế" });
        Assert.Equal("xin chào", (string)text.Previous); Assert.Equal("bạn thế", (string)text.Primary); Assert.True((bool)text.IsPartial);
        text.Accept(two with { Revision = 3, SourceText = "how are you" }); // A busy machine skipped this preview's translation.
        Assert.Equal("bạn thế", (string)text.Primary); Assert.Equal("how are you", (string)text.Secondary);
        text.Accept(two with { Revision = 4, SourceText = "how are you", TranslatedText = "bạn thế nào", Status = SubtitleCueStatus.Final });
        clock.Advance(1);
        text.Accept(new SubtitleCue("three", 2_000_000, 3_000_000, "fine", "khỏe", "en", 1, SubtitleCueStatus.Partial));
        Assert.Equal("bạn thế nào", (string)text.Previous); Assert.Equal("khỏe", (string)text.Primary);
    }

    [Fact] public void Slow_translation_of_the_previous_sentence_still_appears_above_the_newer_one()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        SubtitleCue Cue(string id, long start) => new(id, start, start + 1_000_000, "source " + id, null, "en", 1, SubtitleCueStatus.TranslationPending);
        text.Accept(Cue("one", 0) with { TranslatedText = "một", Status = SubtitleCueStatus.Final });
        text.Accept(Cue("two", 1_000_000)); text.Accept(Cue("three", 2_000_000) with { TranslatedText = "ba", Status = SubtitleCueStatus.Final });
        Assert.Equal("một", (string)text.Previous); Assert.Equal("ba", (string)text.Primary); clock.Advance(1);
        text.Accept(Cue("two", 1_000_000) with { Revision = 2, TranslatedText = "hai", Status = SubtitleCueStatus.Final });
        Assert.Equal("hai", (string)text.Previous); Assert.Equal("ba", (string)text.Primary);
        for (int i = 4; i < 8; i++) text.Accept(Cue("n" + i, i * 1_000_000) with { TranslatedText = "dòng " + i });
        text.Accept(Cue("one", 0) with { Revision = 9, TranslatedText = "quá cũ" });
        clock.Advance(1); Assert.Equal("dòng 6", (string)text.Previous); Assert.Equal("dòng 7", (string)text.Primary);
    }

    [Fact] public void Fast_dialogue_keeps_a_third_line_until_it_can_have_been_read()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        string first = new('a', 34); // Two seconds of reading.
        text.Accept(new SubtitleCue("one", 0, 1_000_000, "1", first, "en", 1, SubtitleCueStatus.Final)); clock.Advance(.5);
        text.Accept(new SubtitleCue("two", 1_000_000, 2_000_000, "2", "hai", "en", 1, SubtitleCueStatus.Final)); clock.Advance(.5);
        text.Accept(new SubtitleCue("three", 2_000_000, 3_000_000, "3", "ba", "en", 1, SubtitleCueStatus.Final));
        Assert.Equal(first + "\nhai", (string)text.Previous); Assert.Equal("ba", (string)text.Primary);
        clock.Advance(.99); Assert.Equal(first + "\nhai", (string)text.Previous);
        clock.Advance(.01); Assert.Equal("hai", (string)text.Previous); Assert.Equal("ba", (string)text.Primary);
    }

    [Fact] public void Long_lines_stay_long_enough_to_read()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        text.Accept(new SubtitleCue("one", 0, 1_000_000, "long", new string('a', 90), "en", 1, SubtitleCueStatus.Final));
        clock.Advance(6.99); Assert.True((bool)text.IsVisible); clock.Advance(.01); Assert.False((bool)text.IsVisible);
        text.Accept(new SubtitleCue("two", 1_000_000, 2_000_000, "long", new string('b', 900), "en", 1, SubtitleCueStatus.Final));
        clock.Advance(7.99); Assert.True((bool)text.IsVisible); clock.Advance(.01); Assert.False((bool)text.IsVisible);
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

    [Fact] public void Announcement_survives_stop_expires_and_gives_way_to_speech()
    {
        var clock = new LiveUiClock(); dynamic text = LiveUiDesktop.New("Services.Ai.LiveSubtitlePresentation", clock);
        dynamic Notice(string title, string detail, double seconds) => LiveUiDesktop.New("ViewModels.LiveNotice", title, detail, seconds);
        text.Announce(Notice("Chưa bật được", "Thiếu runtime", 8d)); text.Stop();
        Assert.True((bool)text.IsVisible); Assert.Equal("Chưa bật được", (string)text.Primary); Assert.Equal("Thiếu runtime", (string)text.Secondary);
        Assert.Equal("", (string)text.Previous); Assert.False((bool)text.IsPartial);
        clock.Advance(7.99); Assert.True((bool)text.IsVisible); clock.Advance(.01); Assert.False((bool)text.IsVisible);
        text.Announce(Notice("Đang nghe", "", 4d));
        text.Accept(new SubtitleCue("one", 0, 1_000_000, "hello", "xin chào", "en", 1, SubtitleCueStatus.Final));
        Assert.Equal("xin chào", (string)text.Primary); Assert.Equal("hello", (string)text.Secondary);
        text.Stop(); Assert.False((bool)text.IsVisible);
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
