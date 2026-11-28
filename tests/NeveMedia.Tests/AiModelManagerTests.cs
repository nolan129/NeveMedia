using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class AiModelManagerTests
{
    private sealed class Fixture : IDisposable
    {
        public AiTemp Temp = new();
        public AiFakeClient Client = new();
        public AiDisk Disk = new();
        public byte[] Data = "verified weights"u8.ToArray();
        public ModelManifest Manifest;
        public ModelManager Manager;
        public ModelManifestEntry Entry => Manifest.Models[0];
        public string Target => Path.Combine(Temp.Root, Entry.Descriptor.Id, Entry.Descriptor.Revision);
        public Fixture()
        {
            var file = new ModelFile("model.bin", Data.Length, Convert.ToHexString(SHA256.HashData(Data)).ToLowerInvariant());
            Manifest = new([new(new("small", "test", ModelKind.Asr, "test/repo", new string('a', 40), Data.Length, Data.Length, "MIT", "en", "test"), [file])]);
            Manager = new(Client, Temp.Root, Manifest, Disk);
            Client.Handle = async (type, p, progress, ct) =>
            {
                Assert.Equal("DownloadModel", type); string staging = p.GetProperty("targetDir").GetString()!;
                Assert.Equal(Entry.Descriptor.Revision, p.GetProperty("revision").GetString());
                Assert.Equal("model.bin", p.GetProperty("allowPatterns")[0].GetString());
                progress?.Invoke(AiFakeClient.Reply("DownloadProgress", new { fraction = .5 }));
                await File.WriteAllBytesAsync(Path.Combine(staging, "model.bin"), Data, ct);
                return AiFakeClient.Reply("DownloadDone", new { modelId = "small", files = Entry.Files });
            };
        }
        public void Dispose() => Temp.Dispose();
    }
    [Fact] public async Task ChangeRoot_moves_future_installs_to_the_new_folder_and_does_not_touch_the_old_one()
    {
        using var f = new Fixture(); using var other = new AiTemp();
        await f.Manager.InstallAsync("small");
        Assert.Equal(ModelInstallState.Installed, (await f.Manager.ListAsync()).Single().State);
        await f.Manager.ChangeRootAsync(other.Root);
        Assert.Equal(Path.GetFullPath(other.Root), f.Manager.ModelsRoot);
        Assert.Equal(ModelInstallState.NotInstalled, (await f.Manager.ListAsync()).Single().State);   // old copy is not adopted or moved
        Assert.True(File.Exists(Path.Combine(f.Target, "model.bin")));                                    // old files untouched
        await f.Manager.InstallAsync("small");
        Assert.True(File.Exists(Path.Combine(other.Root, "small", f.Entry.Descriptor.Revision, "model.bin")));
    }
    [Theory] [InlineData("")] [InlineData("relative\\models")] [InlineData("C:\\")]
    public async Task ChangeRoot_rejects_relative_empty_and_drive_root(string path)
    {
        using var f = new Fixture(); string before = f.Manager.ModelsRoot;
        await Assert.ThrowsAsync<ArgumentException>(() => f.Manager.ChangeRootAsync(path));
        Assert.Equal(before, f.Manager.ModelsRoot);
    }
    [Fact] public async Task ChangeRoot_is_refused_while_a_model_is_in_use()
    {
        using var f = new Fixture(); using var other = new AiTemp(); string before = f.Manager.ModelsRoot;
        f.Client.Using.Add("small");
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Manager.ChangeRootAsync(other.Root));
        Assert.Equal(before, f.Manager.ModelsRoot);
    }
    [Fact] public void Default_manifest_pins_all_revisions_and_hashes()
    { var m = ModelManifest.LoadDefault(); Assert.Equal(4, m.Models.Count); Assert.All(m.Models, e => { Assert.Equal(40, e.Descriptor.Revision.Length); Assert.All(e.Files, f => Assert.Equal(64, f.Sha256.Length)); }); Assert.Equal("0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf", m.Models.Single(e => e.Descriptor.Id == ModelManifest.Turbo).Descriptor.Revision); }
    [Fact] public void Manifest_metadata_contains_actual_sizes_and_licenses()
    { var models = ModelManifest.LoadDefault().Models; Assert.Equal(486_212_372, models.Single(m => m.Descriptor.Id == ModelManifest.Small).Descriptor.InstalledBytes); Assert.Equal("CC-BY-NC-4.0", models.Single(m => m.Descriptor.Id == ModelManifest.Translator).Descriptor.License); }
    [Fact] public async Task List_does_not_download_or_start_worker()
    { using var f = new Fixture(); Assert.Equal(ModelInstallState.NotInstalled, Assert.Single(await f.Manager.ListAsync()).State); Assert.Empty(f.Client.Commands); }
    [Fact] public async Task Install_verifies_hashes_then_atomically_marks_installed()
    { using var f = new Fixture(); var states = new List<ModelStatus>(); await f.Manager.InstallAsync("small", new AiProgress<ModelStatus>(states.Add)); Assert.Equal(new[] { ModelInstallState.Downloading, ModelInstallState.Downloading, ModelInstallState.Verifying, ModelInstallState.Installed }, states.Select(s => s.State)); Assert.Equal(.5, states[1].DownloadFraction); Assert.True(File.Exists(Path.Combine(f.Target, "installation.json"))); Assert.Equal(ModelInstallState.Installed, Assert.Single(await f.Manager.ListAsync()).State); }
    [Fact] public async Task Existing_verified_install_does_not_download_twice()
    { using var f = new Fixture(); await f.Manager.InstallAsync("small"); await f.Manager.InstallAsync("small"); Assert.Single(f.Client.Commands); }
    [Fact] public async Task Free_space_is_checked_before_download()
    { using var f = new Fixture(); f.Disk.Bytes = 100; await Assert.ThrowsAsync<IOException>(() => f.Manager.InstallAsync("small")); Assert.Empty(f.Client.Commands); Assert.False(Directory.Exists(f.Target)); }
    [Fact] public async Task Hash_mismatch_cannot_become_installed()
    { using var f = new Fixture(); f.Data[0] ^= 1; await Assert.ThrowsAsync<IOException>(() => f.Manager.InstallAsync("small")); Assert.Equal(ModelInstallState.NotInstalled, Assert.Single(await f.Manager.ListAsync()).State); Assert.False(Directory.Exists(f.Target + ".installing")); }
    [Fact] public async Task Wrong_size_cannot_become_installed()
    { using var f = new Fixture(); f.Data = [1]; await Assert.ThrowsAsync<IOException>(() => f.Manager.InstallAsync("small")); Assert.False(Directory.Exists(f.Target)); }
    [Fact] public async Task Missing_files_are_rejected_even_when_worker_reports_success()
    { using var f = new Fixture(); f.Client.Handle = (_, _, _, _) => Task.FromResult(AiFakeClient.Reply("DownloadDone", new { modelId = "small", files = f.Entry.Files })); await Assert.ThrowsAsync<IOException>(() => f.Manager.InstallAsync("small")); Assert.Equal(ModelInstallState.NotInstalled, Assert.Single(await f.Manager.ListAsync()).State); }
    [Fact] public async Task Worker_inventory_must_match_pinned_manifest()
    { using var f = new Fixture(); f.Client.Handle = (_, _, _, _) => Task.FromResult(AiFakeClient.Reply("DownloadDone", new { modelId = "small", files = Array.Empty<ModelFile>() })); await Assert.ThrowsAsync<IOException>(() => f.Manager.InstallAsync("small")); }
    [Fact] public async Task Incomplete_install_is_detected_and_cleaned()
    { using var f = new Fixture(); Directory.CreateDirectory(f.Target); File.WriteAllText(Path.Combine(f.Target, "model.bin"), "broken"); Directory.CreateDirectory(f.Target + ".installing"); Assert.Equal(ModelInstallState.NotInstalled, Assert.Single(await f.Manager.ListAsync()).State); Assert.False(Directory.Exists(f.Target)); Assert.False(Directory.Exists(f.Target + ".installing")); }
    [Fact] public async Task Corrupted_local_marker_is_not_trusted()
    { using var f = new Fixture(); await f.Manager.InstallAsync("small"); File.WriteAllText(Path.Combine(f.Target, "installation.json"), "{"); Assert.Equal(ModelInstallState.NotInstalled, Assert.Single(await f.Manager.ListAsync()).State); }
    [Fact] public async Task Resized_installed_file_is_not_trusted()
    { using var f = new Fixture(); await f.Manager.InstallAsync("small"); File.WriteAllText(Path.Combine(f.Target, "model.bin"), new string('x', f.Data.Length + 1)); Assert.Equal(ModelInstallState.NotInstalled, Assert.Single(await f.Manager.ListAsync()).State); }
    // Regression (live subtitles hung for minutes): listing/starting must not re-hash multi-GB models. SHA-256 is verified once, at install.
    [Fact] public async Task Listing_does_not_rehash_installed_models_but_install_verifies_hash()
    {
        using var f = new Fixture(); await f.Manager.InstallAsync("small");
        File.WriteAllText(Path.Combine(f.Target, "model.bin"), new string('x', f.Data.Length));
        Assert.Equal(ModelInstallState.Installed, Assert.Single(await f.Manager.ListAsync()).State);
        Assert.False(await ModelManager.VerifyFilesAsync(f.Entry, f.Target));
    }
    [Fact] public async Task Listing_does_not_start_or_wait_for_the_worker()
    { using var f = new Fixture(); await f.Manager.InstallAsync("small"); int before = f.Client.Commands.Count; Assert.Single(await f.Manager.ListAsync()); Assert.Equal(before, f.Client.Commands.Count); }
    [Fact] public async Task Remove_refuses_model_loaded_in_idle_worker()
    { using var f = new Fixture(); await f.Manager.InstallAsync("small"); f.Client.Using.Add("small"); await Assert.ThrowsAsync<InvalidOperationException>(() => f.Manager.RemoveAsync("small")); Assert.True(File.Exists(Path.Combine(f.Target, "model.bin"))); }
    [Fact] public async Task Remove_is_idempotent_for_unused_model()
    { using var f = new Fixture(); await f.Manager.InstallAsync("small"); await f.Manager.RemoveAsync("small"); await f.Manager.RemoveAsync("small"); Assert.False(Directory.Exists(f.Target)); Assert.Single(f.Client.Commands); }
    [Fact] public async Task Cancelled_download_cleans_staging_and_reports_not_installed()
    { using var f = new Fixture(); using var cts = new CancellationTokenSource(); f.Client.Handle = (_, _, _, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); throw new Exception(); }; var states = new List<ModelStatus>(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Manager.InstallAsync("small", new AiProgress<ModelStatus>(states.Add), cts.Token)); Assert.Equal(ModelInstallState.NotInstalled, states[^1].State); Assert.False(Directory.Exists(f.Target + ".installing")); }
    [Theory] [InlineData("../unsafe")] [InlineData("absent")] [InlineData("")]
    public async Task Unknown_model_ids_cannot_touch_files(string id)
    { using var f = new Fixture(); await Assert.ThrowsAsync<ArgumentException>(() => f.Manager.InstallAsync(id)); await Assert.ThrowsAsync<ArgumentException>(() => f.Manager.RemoveAsync(id)); Assert.Empty(f.Client.Commands); }
    [Fact] public void Floating_revision_is_rejected()
    { using var f = new Fixture(); Assert.Throws<ArgumentException>(() => new ModelManifest([f.Entry with { Descriptor = f.Entry.Descriptor with { Revision = "main" } }])); }
    [Fact] public void Path_traversal_in_model_file_is_rejected()
    { using var f = new Fixture(); Assert.Throws<ArgumentException>(() => new ModelManifest([f.Entry with { Files = [f.Entry.Files[0] with { Name = "../evil.py" }] }])); }
    [Fact] public void Duplicate_model_ids_are_rejected()
    { using var f = new Fixture(); Assert.Throws<ArgumentException>(() => new ModelManifest([f.Entry, f.Entry])); }
}
