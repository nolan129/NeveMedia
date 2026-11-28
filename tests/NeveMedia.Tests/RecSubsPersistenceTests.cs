using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class RecSubsPersistenceTests
{
    [Theory]
    [InlineData(ArtifactOwnership.ManagedTemporary)]
    [InlineData(ArtifactOwnership.ImportedReference)]
    [InlineData(ArtifactOwnership.UserSaved)]
    public async Task New_children_preserve_source_and_previous_shared_outputs(ArtifactOwnership ownership)
    {
        using var f = new AiServiceFixture();
        var source = await f.Storage.Artifact(ownership: ownership, expired: false);
        var old = await f.Generate(source); var shared = await f.Storage.Get(old.CuesArtifactId!); await f.Storage.Publish(shared);
        byte[] sourceBytes = await File.ReadAllBytesAsync(source.Path), oldBytes = await File.ReadAllBytesAsync(shared.Path);
        var cue = AiServiceFixture.Cue(translation: null) with { Status = SubtitleCueStatus.TranslationPending };
        var service = f.Service;
        var result = await service.SaveRecordedCuesAsync(source.Id, [cue,
            cue with { Id = "gap", SourceText = "", Status = SubtitleCueStatus.Gap },
            cue with { Id = "empty", SourceText = "  " }], true, true, true);
        Assert.True(result.Succeeded, result.Error); Assert.Equal(1, result.CueCount); Assert.Equal(3, result.Files.Count);
        Assert.NotEqual(shared.Id, result.CuesArtifactId);
        foreach (string id in result.Files.Select(f => f.ArtifactId).Prepend(result.CuesArtifactId!))
        {
            var a = await f.Storage.Get(id);
            Assert.Equal(source.Id, a.ParentId); Assert.Equal(ArtifactKind.Subtitle, a.Kind);
            Assert.Equal(ArtifactState.Ready, a.State); Assert.Equal(ArtifactOwnership.ManagedTemporary, a.Ownership);
            Assert.Equal(IntegrityStatus.Verified, a.IntegrityStatus); Assert.True(a.RetainUntilUtc >= a.CreatedUtc.AddHours(24));
        }
        Assert.Equal(cue, Assert.Single(await service.LoadCuesAsync(result.CuesArtifactId!)));
        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(source.Path)); Assert.Equal(oldBytes, await File.ReadAllBytesAsync(shared.Path));
        Assert.Equal(JsonSerializer.Serialize(source), JsonSerializer.Serialize(await f.Storage.Get(source.Id)));
        Assert.DoesNotContain("gap", await File.ReadAllTextAsync(result.Files[0].Path));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Equal("[]", await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("storage.jobReservations.v1"))));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task No_speech_does_not_create_artifacts_or_jobs(bool gap)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        var result = await f.Service.SaveRecordedCuesAsync(source.Id, gap ? [AiServiceFixture.Cue() with { SourceText = "", Status = SubtitleCueStatus.Gap }] : [], true, true, true);
        Assert.True(result.Succeeded); Assert.Null(result.CuesArtifactId); Assert.Equal("Không nhận được lời thoại", result.Error);
        Assert.Single(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts())));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs())));
    }

    [Theory] [InlineData("count")] [InlineData("bytes")] [InlineData("quota")] [InlineData("disk")] [InlineData("duration")] [InlineData("cancel")]
    public async Task Budget_validation_and_cancel_do_not_modify_video_or_leak_leases(string kind)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        var bytes = await File.ReadAllBytesAsync(source.Path);
        if (kind == "count") f.Options = new() { MaximumCues = 0 };
        if (kind == "bytes") f.Options = new() { OutputBudgetBytes = 32 };
        if (kind == "quota") f.Quota = new(100, 0);
        if (kind == "disk") f.Disk.Bytes = 16;
        var cue = AiServiceFixture.Cue(); if (kind == "duration") cue = cue with { EndUs = source.DurationUs + 1 };
        var result = await f.Service.SaveRecordedCuesAsync(source.Id, [cue], true, true, true, new(kind == "cancel"));
        Assert.False(result.Succeeded); Assert.Null(result.CuesArtifactId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source.Path));
        Assert.Empty(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
        Assert.Single(await f.Storage.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts())));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Saving_recorded_cues_needs_no_models_and_never_queues_behind_AI(bool live)
    {
        using var f = new AiServiceFixture(); var source = await f.Storage.Artifact(expired: false);
        using var activity = AiActivityGate.For(f.Client).TryEnter(live);
        f.Probe.Status = new(false, null, false, null, "missing"); f.Models.Items.Clear();
        Assert.True((await f.Service.SaveRecordedCuesAsync(source.Id, [AiServiceFixture.Cue()], true, true, true)).Succeeded);
        Assert.Empty(f.Client.Commands);
    }
}
