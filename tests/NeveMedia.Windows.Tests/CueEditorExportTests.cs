using System.Reflection;
using System.Text;
using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Windows.Tests;

public class CueEditorExportTests
{
    private sealed class Clock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }
    private sealed class Dialog : ISaveFileDialog
    {
        public SaveSelection? Selection;
        public string? Suggested;
        public Task<SaveSelection?> ChooseAsync(string suggestedFileName, CancellationToken cancellationToken = default)
        { Suggested = suggestedFileName; return Task.FromResult(Selection); }
    }
    private sealed class Fixture : IDisposable
    {
        public readonly string Root = Path.Combine(Directory.GetCurrentDirectory(), ".CueEditor-export-tests", Guid.NewGuid().ToString("N"));
        public readonly Clock Clock = new(); public readonly Dialog Dialog = new();
        public readonly SqliteArtifactStore Store;
        public readonly ArtifactLeaseManager Leases;
        public readonly ProcessIdentity Owner = ProcessLivenessProbe.Current;
        private MediaArtifact? media;
        public Fixture() { Directory.CreateDirectory(Root); Store = new(Path.Combine(Root, "db.sqlite")); Leases = new(Store, Clock); }
        public async Task<MediaArtifact> Source(string format, string content)
        {
            await Store.InitializeAsync();
            if (media is null)
            {
                string mediaPath = Path.Combine(Root, "input.mp4"); await File.WriteAllTextAsync(mediaPath, "fixture media");
                media = new MediaArtifact(EntityId.New(), 1, mediaPath, ArtifactOwnership.ImportedReference, Clock.UtcNow, ArtifactState.Ready)
                { Kind = ArtifactKind.Video, Bytes = new FileInfo(mediaPath).Length, IntegrityStatus = IntegrityStatus.Verified };
                await Store.ExecuteAsync(s => { s.SaveArtifact(media); return Task.FromResult(true); });
            }
            string path = Path.Combine(Root, "cache", Guid.NewGuid().ToString("N"), "subtitles." + format);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllTextAsync(path, content, new UTF8Encoding(false));
            var artifact = new MediaArtifact(EntityId.New(), 1, path, ArtifactOwnership.ManagedTemporary, Clock.UtcNow, ArtifactState.Ready)
            { Kind = ArtifactKind.Subtitle, ParentId = media.Id, Bytes = new FileInfo(path).Length, IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = Clock.UtcNow.AddHours(24) };
            await Store.ExecuteAsync(s => { s.SaveArtifact(artifact); return Task.FromResult(true); }); return artifact;
        }
        public dynamic Service()
        {
            var roots = new CacheRoots([Path.Combine(Root, "cache")]);
            var type = ((object)SubtitleFixture.Session()).GetType().Assembly.GetType("NeveMedia.Desktop.Services.Ai.CueEditorExportService", true)!;
            return Activator.CreateInstance(type, Store, Leases, roots, Clock, Owner, Dialog, new StreamingSaveFileOperations(roots))!;
        }
        public Task<bool> Export(MediaArtifact source, string format) => (Task<bool>)Service().ExportAsync(new ExportedSubtitle(format, source.Id, source.Path), CancellationToken.None);
        public void Dispose() { Store.Dispose(); Directory.Delete(Root, true); }
    }

    [Theory] [InlineData("srt")] [InlineData("vtt")] [InlineData("txt")]
    public async Task Export_uses_correct_extension_and_saves_new_registered_user_file_without_changing_input(string format)
    {
        using var f = new Fixture(); var source = await f.Source(format, "你好\nXin chào\n");
        byte[] before = await File.ReadAllBytesAsync(source.Path); string destination = Path.Combine(f.Root, "chosen." + format);
        f.Dialog.Selection = new(destination);
        Assert.True(await f.Export(source, format)); Assert.EndsWith("." + format, f.Dialog.Suggested);
        Assert.Equal(before, await File.ReadAllBytesAsync(source.Path)); Assert.Equal(before, await File.ReadAllBytesAsync(destination));
        var all = await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts())); var saved = Assert.Single(all, a => a.Ownership == ArtifactOwnership.UserSaved);
        Assert.Equal(ArtifactOwnership.UserSaved, saved.Ownership); Assert.Equal(source.Id, saved.ParentId); Assert.Equal(ArtifactKind.Subtitle, saved.Kind);
        Assert.Equal(JsonSerializer.Serialize(source), JsonSerializer.Serialize(all.Single(a => a.Id == source.Id)));
        Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
    [Fact]
    public async Task Empty_export_is_valid_and_cancel_creates_no_file_or_extra_artifact()
    {
        using var f = new Fixture(); var source = await f.Source("txt", "");
        Assert.False(await f.Export(source, "txt")); Assert.Equal(2, (await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts()))).Count);
        var destination = Path.Combine(f.Root, "empty.txt"); f.Dialog.Selection = new(destination);
        Assert.True(await f.Export(source, "txt")); Assert.Equal(0, new FileInfo(destination).Length);
        Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
    [Fact]
    public async Task Registered_destination_is_protected_even_if_overwrite_was_confirmed()
    {
        using var f = new Fixture(); var source = await f.Source("srt", "first"); var existing = await f.Source("srt", "keep");
        string destination = Path.Combine(f.Root, "protected.srt"); File.Copy(existing.Path, destination);
        var registered = existing with { Id = EntityId.New(), ParentId = existing.Id, Path = destination, Ownership = ArtifactOwnership.UserSaved };
        await f.Store.ExecuteAsync(s => { s.SaveArtifact(registered); return Task.FromResult(true); });
        f.Dialog.Selection = new(destination, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Export(source, "srt"));
        Assert.Equal("keep", await File.ReadAllTextAsync(destination)); Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
    [Theory] [InlineData("wrong-extension")] [InlineData("unconfirmed-overwrite")]
    public async Task Invalid_destination_and_overwrite_race_leave_existing_user_file_unchanged(string kind)
    {
        using var f = new Fixture(); var source = await f.Source("vtt", "new");
        string destination = Path.Combine(f.Root, kind == "wrong-extension" ? "old.mp4" : "old.vtt");
        await File.WriteAllTextAsync(destination, "old"); f.Dialog.Selection = new(destination, false);
        if (kind == "wrong-extension") await Assert.ThrowsAsync<ArgumentException>(() => f.Export(source, "vtt"));
        else await Assert.ThrowsAsync<IOException>(() => f.Export(source, "vtt"));
        Assert.Equal("old", await File.ReadAllTextAsync(destination));
        Assert.Empty(Directory.GetFiles(f.Root, "*.partial")); Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases())));
    }
}
