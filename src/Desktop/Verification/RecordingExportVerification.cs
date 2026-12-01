using System.IO;
using NeveMedia.Application.Media;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.ViewModels.Capture;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Desktop.Verification;

internal static class RecordingExportVerification
{
    private sealed class Media : IMediaToolsService
    {
        public readonly List<RecordingExportRequest> Requests = [];
        public Func<RecordingExportRequest, CancellationToken, Task<MediaJobResult>> Run = (_, _) => throw new InvalidOperationException();
        public Task<MediaJobResult> ExportRecordingAsync(RecordingExportRequest request, IProgress<MediaJobProgress>? progress, CancellationToken ct)
        { Requests.Add(request); progress?.Report(new(.4, 1_000_000, TimeSpan.FromSeconds(1), "Đang xuất kiểm thử")); return Run(request, ct); }
        public Task<SizeEstimate> EstimateAsync(CompressRequest r, CancellationToken ct) => throw new NotSupportedException();
        public Task<MediaJobResult> CompressAsync(CompressRequest r, IProgress<MediaJobProgress>? p, CancellationToken ct) => throw new NotSupportedException();
        public Task<MediaJobResult> CutAsync(CutRequest r, IProgress<MediaJobProgress>? p, CancellationToken ct) => throw new NotSupportedException();
        public Task<MediaJobResult> ConvertAsync(ConvertRequest r, IProgress<MediaJobProgress>? p, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SnapshotAsync(string id, long pos, string path, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Sharing : ISharingController
    {
        public readonly List<(string Action, RecordingArtifact Artifact)> Shared = [];
        public Task<ShareReceipt> CopyForSend(RecordingArtifact a) { Shared.Add(("copy", a)); return Task.FromResult(new ShareReceipt(true, false)); }
        public Task<ShareReceipt> SaveAs(RecordingArtifact a) { Shared.Add(("save", a)); return Task.FromResult(new ShareReceipt(true, false)); }
        public RetentionInfo GetRetention(RecordingArtifact a) => new(DateTimeOffset.UtcNow.AddHours(24), true);
        public ShareDragPayload DragPayload(RecordingArtifact a) => throw new NotSupportedException();
        public Task DeleteTemporary(RecordingArtifact a) => throw new NotSupportedException();
        public Task<RetentionInfo> ExtendRetention(RecordingArtifact a) => throw new NotSupportedException();
        public Task<ShareReceipt> CopyPath(RecordingArtifact a) => throw new NotSupportedException();
        public Task<ShareReceipt> OpenLocation(RecordingArtifact a) => throw new NotSupportedException();
    }
    internal static async Task Run(string directory, MainViewModel shell, Action<bool, string> check)
    {
        string sourcePath = Path.Combine(directory, "record-export-source.mp4"), outputPath = Path.Combine(directory, "record-export-test.gif");
        await File.WriteAllBytesAsync(sourcePath, [1, 2]); await File.WriteAllBytesAsync(outputPath, [3, 4, 5]);
        var source = new MediaArtifact(Guid.NewGuid().ToString(), 1, sourcePath, ArtifactOwnership.ManagedTemporary, DateTimeOffset.UtcNow, ArtifactState.Ready)
        { DurationUs = 24_000_000, Bytes = 2, Streams = [new("video", "h264", 640, 480)], IntegrityStatus = IntegrityStatus.Verified };
        var output = new MediaArtifact(Guid.NewGuid().ToString(), 1, outputPath, ArtifactOwnership.ManagedTemporary, source.CreatedUtc, ArtifactState.Ready)
        { DurationUs = 20_000_000, Bytes = 3, Streams = [new("video", "gif", 640, 480)], ParentId = source.Id,
            IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = source.CreatedUtc.AddHours(24) };
        var service = new Media(); var sharing = new Sharing(); var gateway = MediaEditorGateway.For(shell);
        var previousService = gateway.Service; var previousSharing = gateway.Sharing!; var previousResolver = gateway.ResolveSource;
        gateway.Configure(service, sharing, id => Task.FromResult(MediaEditorGateway.Map(id == source.Id ? source : output)));
        try
        {
            service.Run = (_, _) => Task.FromResult(new MediaJobResult(true, output.Id, output.Path, output.Bytes, false, 1, null));
            using var editor = new RecordingEditViewModel(shell); editor.Load(MediaEditorGateway.Map(source).Artifact, new("gif"));
            editor.StartUs = 2_000_000; editor.EndUs = 22_000_000;
            await editor.CopyCommand.ExecuteAsync();
            check(service.Requests.Single() == new RecordingExportRequest(source.Id, 2_000_000, 22_000_000, true) &&
                sharing.Shared.Single() == ("copy", MediaEditorGateway.Map(output).Artifact), "CAP-52 trimmed GIF is exported and validated before CopyForSend");
            await editor.DownloadCommand.ExecuteAsync();
            check(service.Requests.Count == 1 && sharing.Shared[^1].Action == "save" && sharing.Shared[^1].Artifact.Id == output.Id,
                "CAP-52 SaveAs reuses verified output for unchanged selection");
            editor.EndUs = 21_000_000; sharing.Shared.Clear();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.Run = async (_, ct) => { entered.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
            var exporting = editor.CopyCommand.ExecuteAsync(); await entered.Task;
            check(editor.IsBusy && !editor.DownloadCommand.CanExecute(null), "CAP-52 active export shows cancellable busy state and blocks duplicate sharing");
            editor.CancelCommand.Execute(null); await exporting;
            check(!editor.IsBusy && sharing.Shared.Count == 0 && File.Exists(sourcePath), "CAP-52 cancelling export never shares partial output or deletes original");
            service.Run = (_, _) => Task.FromResult(new MediaJobResult(false, null, null, 0, false, 1, "encoder failed"));
            await editor.CopyCommand.ExecuteAsync();
            check(sharing.Shared.Count == 0 && editor.Status.Contains("encoder failed", StringComparison.Ordinal), "CAP-52 encoder errors keep original available and do not share");
            service.Run = (_, _) => Task.FromResult(new MediaJobResult(true, output.Id, output.Path, 100, false, 1, null));
            await editor.CopyCommand.ExecuteAsync();
            check(sharing.Shared.Count == 0, "CAP-52 rejects stale output identity before sharing");
            service.Run = (_, _) => Task.FromResult(new MediaJobResult(true, output.Id, output.Path, output.Bytes, false, 1, null));
            bool automaticGif = false;
            await editor.RunAutomatic(a => { automaticGif = a.Id == output.Id; return Task.FromResult(new NeveMedia.Application.Sharing.AfterRecordingResult(true, null)); });
            check(automaticGif, "CAP-52 configured automatic action receives converted GIF rather than original MP4");
            string db = Path.Combine(directory, "record-options-" + Guid.NewGuid().ToString("N") + ".sqlite");
            using var store = new SqliteArtifactStore(db);
            await shell.Record.InitializeCaptureSettings(store);
            shell.Record.CaptureFormat = "gif"; shell.Record.SystemAudio = false; shell.Record.Microphone = true; shell.Record.Cursor = false; shell.Record.ClickEffect = false;
            await shell.Record.FlushCaptureSettings();
            var second = new RecordViewModel(shell, new FakeCaptureSourceProvider()); await second.InitializeCaptureSettings(store);
            check(second.CaptureFormat == "gif" && !second.SystemAudio && second.Microphone && !second.Cursor && !second.ClickEffect &&
                await store.ExecuteAsync(s => Task.FromResult(s.GetSetting("capture.recordFormat"))) == "gif", "CAP-50 record settings and capture.recordFormat survive reload");
        }
        finally { gateway.Configure(previousService, previousSharing, previousResolver); File.Delete(sourcePath); File.Delete(outputPath); }
    }
}
