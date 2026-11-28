using System.Reflection;
using System.Runtime.CompilerServices;
using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Windows.Tests;

public class SubtitledExportIntegrationTests
{
    private static Type Ui(string name) => SubtitledExportTests.Type(name);
    private static object Source(string id, string path)
    {
        // The UI assembly has its own copy of the linked RecordingArtifact contract.
        var artifact = Activator.CreateInstance(Ui("Services.RecordingArtifact"), id, path, 10_000_000L, 100L, 1280, 720, false)!;
        return Activator.CreateInstance(Ui("Services.MediaTools.MediaEditorSource"), artifact, "h264", null)!;
    }
    private static Func<string, long, Task<T>> Resolve<T>(Func<string, long, object> action) => (path, duration) => Task.FromResult((T)action(path, duration));
    private static object Resolver(Func<string, long, object> action) => typeof(SubtitledExportIntegrationTests).GetMethod(nameof(Resolve), BindingFlags.Static | BindingFlags.NonPublic)!
        .MakeGenericMethod(Ui("Services.MediaTools.MediaEditorSource")).Invoke(null, [action])!;

    [Fact]
    public async Task File_result_and_cue_editor_dispatch_to_the_same_coordinator_without_opening_windows()
    {
        var shell = RuntimeHelpers.GetUninitializedObject(Ui("ViewModels.MainViewModel"));
        dynamic coordinator = Ui("Services.MediaTools.SubtitledExportCoordinator").GetMethod("For")!.Invoke(null, [shell])!;
        var calls = new List<string>();
        coordinator.PresentOverride = new Func<string, long?, long?, Task>((id, _, _) => { calls.Add(id); return Task.CompletedTask; });
        var source = Source("file-source", Path.GetFullPath("subtitled-source.mp4"));
        dynamic job = Activator.CreateInstance(Ui("ViewModels.SubtitleJobViewModel"), shell)!;
        job.Load((dynamic)source);
        ((object)job.State).GetType().GetProperty("Result")!.SetValue(job.State, new SubtitleResult(true, "saved-cues", [], 1, null));
        ((object)job.State).GetType().GetProperty("IsBusy")!.SetValue(job.State, true);
        await (Task)job.ExportVideoCommand.ExecuteAsync();
        dynamic editor = Activator.CreateInstance(Ui("ViewModels.CueEditorViewModel"), new CueEditorViewModelTests.Edits(), "saved-cues",
            new[] { SubtitledExportTests.Cue() }, 10_000_000L, 100)!;
        bool committed = false;
        dynamic editing = Ui("Services.Ai.CueEditorCoordinator").GetMethod("For")!.Invoke(null, [shell])!;
        editing.BindVideoExport(editor, (dynamic)source, new Action(() => committed = true));
        ((System.Windows.Input.ICommand)editor.ExportVideoCommand).Execute(null);
        Assert.True(committed); Assert.Equal(new[] { "file-source", "file-source" }, calls);
    }

    [Fact]
    public async Task Player_dispatches_its_own_media_and_range_even_when_shared_subtitle_job_is_for_another_file()
    {
        var shell = RuntimeHelpers.GetUninitializedObject(Ui("ViewModels.MainViewModel"));
        dynamic coordinator = Ui("Services.MediaTools.SubtitledExportCoordinator").GetMethod("For")!.Invoke(null, [shell])!;
        (string Id, long? Start, long? End)? captured = null;
        coordinator.PresentOverride = new Func<string, long?, long?, Task>((id, start, end) => { captured = (id, start, end); return Task.CompletedTask; });
        dynamic gateway = Ui("Services.MediaTools.MediaEditorGateway").GetMethod("For")!.Invoke(null, [shell])!;
        string path = Path.GetFullPath("player-subtitled.mp4");
        Ui("Services.MediaTools.MediaEditorGateway").GetMethod("Configure")!.Invoke(gateway,
            new object?[] { new SubtitledExportTests.Engine(), null, null, null, Resolver((p, _) => { Assert.Equal(path, p); return Source("player-source", p); }) });
        var contract = Ui("Services.Player.IPlayerService"); var service = DispatchProxy.Create(contract, typeof(CueEditorPlayerTests.PlayerProxy));
        var proxy = (CueEditorPlayerTests.PlayerProxy)service;
        var constructor = Ui("Services.Player.PlayerSnapshot").GetConstructors().Single(c => c.GetParameters().Length > 0);
        proxy.Snapshot = constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray());
        proxy.Tracks = Array.CreateInstance(Ui("Services.Player.PlayerTrack"), 0);
        dynamic player = Activator.CreateInstance(Ui("ViewModels.PlayerPlaybackViewModel"), service)!;
        try
        {
            player.ConnectEditor((dynamic)shell);
            player.SubtitleJob.Load((dynamic)Source("other-source", Path.GetFullPath("other.mp4")));
            await (Task)player.Open(path, false); proxy.State("Paused", path);
            ((object)player).GetType().GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(player, new object?[] { proxy.Snapshot });
            player.SelectRange((long?)1_234_000L, (long?)4_567_000L);
            await (Task)player.ExportSubtitledVideoCommand.ExecuteAsync();
            Assert.Equal(("player-source", (long?)1_234_000L, (long?)4_567_000L), captured);
        }
        finally { player.Dispose(); }
    }

    [Fact]
    public async Task Latest_saved_version_is_selected_across_pages_and_media_without_combining_historical_cues()
    {
        string root = Path.Combine(Path.GetTempPath(), "SubtitledExport-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(root, "db.sqlite")); await store.InitializeAsync();
            string source = EntityId.New(), latest = EntityId.New(); var now = DateTimeOffset.UtcNow;
            await store.ExecuteAsync(s =>
            {
                s.SaveArtifact(new(source, 1, Path.Combine(root, "input.mp4"), ArtifactOwnership.ImportedReference, now, ArtifactState.Ready) { Kind = ArtifactKind.Video, IntegrityStatus = IntegrityStatus.Verified });
                for (int i = 0; i < 105; i++) s.SaveArtifact(new(EntityId.New(), 1, Path.Combine(root, $"old-{i}.json"), ArtifactOwnership.ManagedTemporary,
                    now.AddMinutes(-200 + i), ArtifactState.Ready) { Kind = ArtifactKind.Subtitle, ParentId = source, IntegrityStatus = IntegrityStatus.Verified });
                s.SaveArtifact(new(latest, 1, Path.Combine(root, "empty-edit.json"), ArtifactOwnership.ManagedTemporary, now, ArtifactState.Ready) { Kind = ArtifactKind.Subtitle, ParentId = source, IntegrityStatus = IntegrityStatus.Verified });
                s.SaveArtifact(new(EntityId.New(), 1, Path.Combine(root, "newer.srt"), ArtifactOwnership.ManagedTemporary, now.AddMinutes(1), ArtifactState.Ready) { Kind = ArtifactKind.Subtitle, ParentId = source, IntegrityStatus = IntegrityStatus.Verified });
                s.SaveArtifact(new(EntityId.New(), 1, Path.Combine(root, "pending.json"), ArtifactOwnership.ManagedTemporary, now.AddMinutes(2)) { Kind = ArtifactKind.Subtitle, ParentId = source });
                return Task.FromResult(true);
            });
            var method = Ui("Services.MediaTools.SubtitledExportCoordinator").GetMethod("FindLatestSavedAsync")!;
            Assert.Equal(latest, await (Task<string?>)method.Invoke(null, [store, source, CancellationToken.None])!);
            Assert.Null(await (Task<string?>)method.Invoke(null, [store, EntityId.New(), CancellationToken.None])!);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Desktop_subtitled_export_self_checks_run_without_starting_the_GUI()
    {
        int checks = 0;
        Ui("Verification.SubtitledExportVerification").GetMethod("Run")!.Invoke(null,
            new object[] { new Action<bool, string>((passed, name) => { Assert.True(passed, name); checks++; }) });
        Assert.Equal(3, checks);
    }
}
