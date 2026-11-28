using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;
using Cue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Tests;

public class CueEditorServiceTests
{
    [Fact]
    public async Task Save_creates_new_ready_version_and_exports_without_changing_source_base_or_shared_files()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        var first = await f.Generate(source); Assert.True(first.Succeeded, first.Error);
        var old = await f.Storage.Get(first.CuesArtifactId!); await f.Storage.Publish(old);
        var previous = await f.Service.LoadCuesAsync(old.Id);
        var untouched = AiServiceFixture.Cue("two", 1_000_000, 1_200_000, "unchanged");
        var allIds = first.Files.Select(x => x.ArtifactId).Prepend(old.Id).Prepend(source.Id).ToArray();
        var before = new Dictionary<string, (MediaArtifact Artifact, byte[] Bytes)>();
        foreach (var id in allIds) { var artifact = await f.Storage.Get(id); before[id] = (artifact, await File.ReadAllBytesAsync(artifact.Path)); }
        var result = await f.Service.SaveEditsAsync(old.Id, [previous[0] with { SourceText = "Đã sửa 你好" }, untouched], true, true, true);
        Assert.True(result.Succeeded, result.Error); Assert.NotEqual(old.Id, result.CuesArtifactId); Assert.Equal(3, result.Files.Count);
        foreach (var pair in before)
        { Assert.Equal(JsonSerializer.Serialize(pair.Value.Artifact, AiMessage.Json), JsonSerializer.Serialize(await f.Storage.Get(pair.Key), AiMessage.Json)); Assert.Equal(pair.Value.Bytes, await File.ReadAllBytesAsync(pair.Value.Artifact.Path)); }
        foreach (string id in result.Files.Select(x => x.ArtifactId).Prepend(result.CuesArtifactId!))
        {
            var artifact = await f.Storage.Get(id);
            Assert.Equal(source.Id, artifact.ParentId); Assert.Equal(ArtifactKind.Subtitle, artifact.Kind);
            Assert.Equal(ArtifactState.Ready, artifact.State); Assert.Equal(IntegrityStatus.Verified, artifact.IntegrityStatus);
            Assert.Equal(ArtifactOwnership.ManagedTemporary, artifact.Ownership); Assert.True(artifact.RetainUntilUtc >= artifact.CreatedUtc.AddHours(24));
        }
        var saved = await f.Service.LoadCuesAsync(result.CuesArtifactId!);
        Assert.Equal(2, saved.Count); Assert.True(saved[0].EditedByUser); Assert.Equal(previous[0].Revision + 1, saved[0].Revision);
        Assert.Equal("Đã sửa 你好", saved[0].SourceText);
        Assert.Contains("WEBVTT", await File.ReadAllTextAsync(result.Files.Single(x => x.Format == "vtt").Path));
        Assert.Contains("Đã sửa 你好", await File.ReadAllTextAsync(result.Files.Single(x => x.Format == "txt").Path));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("storage.jobReservations.v1"))));
    }

    [Fact]
    public async Task Unchanged_cue_keeps_all_fields_and_repeat_saves_increment_only_changed_revision()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var original = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!));
        var same = await f.Service.SaveEditsAsync(first.CuesArtifactId!, [original], false, false, false);
        Assert.True(same.Succeeded, same.Error); Assert.Empty(same.Files);
        Assert.Equal(original, Assert.Single(await f.Service.LoadCuesAsync(same.CuesArtifactId!)));
        var edited = await f.Service.SaveEditsAsync(same.CuesArtifactId!, [original with { TranslatedText = "mới", Revision = 999, EditedByUser = false }], false, false, false);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(edited.CuesArtifactId!)); Assert.Equal(2, cue.Revision); Assert.True(cue.EditedByUser);
        var last = await f.Service.SaveEditsAsync(edited.CuesArtifactId!, [cue with { TranslatedText = "mới nữa", EditedByUser = false }], false, false, false);
        Assert.Equal(3, Assert.Single(await f.Service.LoadCuesAsync(last.CuesArtifactId!)).Revision);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task Save_bypasses_live_or_file_activity_gate_and_worker(bool live)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!)); int commands = f.Client.Commands.Count;
        using var reservation = AiActivityGate.For(f.Client).TryEnter(live); Assert.NotNull(reservation);
        f.Probe.Status = new(false, null, false, null, "no runtime"); f.Models.Items.Clear();
        var result = await f.Service.SaveEditsAsync(first.CuesArtifactId!, [cue with { SourceText = "editor works while AI busy" }], true, false, false);
        Assert.True(result.Succeeded, result.Error); Assert.Equal(commands, f.Client.Commands.Count);
    }

    [Fact]
    public async Task Saved_edits_win_rerun_and_latest_snapshot_wins_even_with_equal_clock_timestamps()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!));
        var edit1 = await f.Service.SaveEditsAsync(first.CuesArtifactId!, [cue with { SourceText = "first edit" }], false, false, false);
        var edited = Assert.Single(await f.Service.LoadCuesAsync(edit1.CuesArtifactId!));
        var edit2 = await f.Service.SaveEditsAsync(edit1.CuesArtifactId!, [edited with { SourceText = "latest edit" }], false, false, false);
        var generated = await f.Generate(source); Assert.True(generated.Succeeded, generated.Error);
        var final = Assert.Single(await f.Service.LoadCuesAsync(generated.CuesArtifactId!));
        Assert.Equal("latest edit", final.SourceText); Assert.True(final.EditedByUser); Assert.Equal(3, final.Revision);
        Assert.Equal("first edit", Assert.Single(await f.Service.LoadCuesAsync(edit1.CuesArtifactId!)).SourceText);
        Assert.Equal("latest edit", Assert.Single(await f.Service.LoadCuesAsync(edit2.CuesArtifactId!)).SourceText);
    }

    [Fact]
    public async Task Saving_during_running_file_inference_is_not_queued_behind_worker_and_rerun_rereads_edits()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = f.Client.Handle!;
        f.Client.Handle = async (type, payload, events, ct) =>
        { if (type == "TranscribeFile") { entered.TrySetResult(); await release.Task.WaitAsync(ct); } return await original(type, payload, events, ct); };
        var running = f.Generate(source);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var edited = await f.Service.SaveEditsAsync(first.CuesArtifactId!, [cue with { SourceText = "changed during inference" }], false, false, false).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(edited.Succeeded, edited.Error);
        }
        finally { release.TrySetResult(); }
        var result = await running; Assert.True(result.Succeeded, result.Error);
        Assert.Equal("changed during inference", Assert.Single(await f.Service.LoadCuesAsync(result.CuesArtifactId!)).SourceText);
    }

    [Fact]
    public async Task Split_merge_and_empty_edit_snapshot_do_not_resurrect_older_edited_parts()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!));
        var parts = SubtitleTimeline.Split(cue, 500_000, 4, 4);
        var split = await f.Service.SaveEditsAsync(first.CuesArtifactId!, parts, false, false, false); Assert.True(split.Succeeded, split.Error);
        var merged = SubtitleTimeline.Merge(await f.Service.LoadCuesAsync(split.CuesArtifactId!));
        var merge = await f.Service.SaveEditsAsync(split.CuesArtifactId!, [merged], false, false, false); Assert.True(merge.Succeeded, merge.Error);
        var rerun = await f.Generate(source); Assert.Single(await f.Service.LoadCuesAsync(rerun.CuesArtifactId!));
        var empty = await f.Service.SaveEditsAsync(merge.CuesArtifactId!, [], false, false, false); Assert.True(empty.Succeeded, empty.Error);
        Assert.Empty(await f.Service.LoadCuesAsync(empty.CuesArtifactId!));
        var regenerated = await f.Generate(source);
        Assert.False(Assert.Single(await f.Service.LoadCuesAsync(regenerated.CuesArtifactId!)).EditedByUser);
    }

    [Theory] [InlineData("negative")] [InlineData("zero")] [InlineData("reverse")] [InlineData("duration")] [InlineData("empty")]
    [InlineData("id")] [InlineData("duplicate")] [InlineData("language")] [InlineData("revision")] [InlineData("partial")] [InlineData("overflow")]
    public async Task Invalid_edit_is_rejected_without_publishing_or_leaking_leases(string error)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!));
        var bad = error switch
        {
            "negative" => cue with { StartUs = -1 }, "zero" => cue with { EndUs = 0 }, "reverse" => cue with { StartUs = 1_000_000, EndUs = 500_000 },
            "duration" => cue with { EndUs = source.DurationUs + 1 }, "empty" => cue with { SourceText = "  " }, "id" => cue with { Id = "" },
            "language" => cue with { SourceLanguage = "" }, "revision" => cue with { Revision = 0 },
            "partial" => cue with { Status = SubtitleCueStatus.Partial }, "overflow" => cue with { StartUs = long.MaxValue, EndUs = long.MaxValue }, _ => cue
        };
        int count = (await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts()))).Count;
        var result = await f.Service.SaveEditsAsync(first.CuesArtifactId!, error == "duplicate" ? [bad, bad] : [bad], true, false, false);
        Assert.False(result.Succeeded); Assert.Null(result.CuesArtifactId);
        Assert.Equal(count, (await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts()))).Count);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }

    [Theory] [InlineData("count")] [InlineData("bytes")] [InlineData("quota")] [InlineData("disk")]
    public async Task Count_output_quota_and_disk_budgets_reject_and_keep_previous_version(string kind)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cue = Assert.Single(await f.Service.LoadCuesAsync(first.CuesArtifactId!)); var artifact = await f.Storage.Get(first.CuesArtifactId!);
        byte[] before = await File.ReadAllBytesAsync(artifact.Path);
        if (kind == "count") f.Options = new() { MaximumCues = 0 };
        if (kind == "bytes") f.Options = new() { OutputBudgetBytes = before.Length };
        if (kind == "quota") f.Quota = new(100, 0);
        if (kind == "disk") f.Disk.Bytes = 16;
        var result = await f.Service.SaveEditsAsync(first.CuesArtifactId!, [cue with { SourceText = kind == "bytes" ? new string('x', 1000) : "edit" }], true, true, true);
        Assert.False(result.Succeeded); Assert.Null(result.CuesArtifactId); Assert.Equal(before, await File.ReadAllBytesAsync(artifact.Path));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }

    [Fact]
    public async Task Cancelled_save_leaves_base_and_reservations_unchanged()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var cues = await f.Service.LoadCuesAsync(first.CuesArtifactId!);
        var result = await f.Service.SaveEditsAsync(first.CuesArtifactId!, cues, true, true, true, new(true));
        Assert.False(result.Succeeded); Assert.Contains("hủy", result.Error);
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("storage.jobReservations.v1"))));
    }

    [Fact]
    public async Task Wrong_artifact_missing_base_and_invalid_document_are_rejected()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        Assert.False((await f.Service.SaveEditsAsync(source.Id, [], false, false, false)).Succeeded);
        Assert.False((await f.Service.SaveEditsAsync(EntityId.New(), [], false, false, false)).Succeeded);
        var first = await f.Generate(source); var artifact = await f.Storage.Get(first.CuesArtifactId!);
        await File.WriteAllTextAsync(artifact.Path, JsonSerializer.Serialize(new SubtitleDocument(2, source.Id, false, []), AiMessage.Json));
        Assert.False((await f.Service.SaveEditsAsync(first.CuesArtifactId!, [], false, false, false)).Succeeded);
    }

    [Fact]
    public async Task Saving_does_not_run_cleanup_on_expired_historical_artifacts()
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false); var first = await f.Generate(source);
        var expired = await f.Storage.Artifact(); byte[] before = await File.ReadAllBytesAsync(expired.Path);
        var cues = await f.Service.LoadCuesAsync(first.CuesArtifactId!);
        Assert.True((await f.Service.SaveEditsAsync(first.CuesArtifactId!, cues, false, false, false)).Succeeded);
        Assert.Equal(JsonSerializer.Serialize(expired, AiMessage.Json), JsonSerializer.Serialize(await f.Storage.Get(expired.Id), AiMessage.Json)); Assert.Equal(before, await File.ReadAllBytesAsync(expired.Path));
    }
}
