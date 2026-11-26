using System.IO;
using System.Windows;
using NeveMedia.Desktop.Verification;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services.Player;
using NeveMedia.Desktop.Services.Recording;
using NeveMedia.Desktop.Services.Sharing;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;
using NeveMedia.Infrastructure.Windows.Sharing;

namespace NeveMedia.Desktop.Services;

// Small explicit composition root; no additional dependency/restore required.
internal sealed class CompositionRoot : IDisposable
{
    private SingleInstance? instance;
    private IRecordingController? recording;
    private MainViewModel? model;
    private DesktopHost? host;
    private RecordingStorage? storage;
    private NativeClipboardApi? clipboardApi;
    private WindowsResumeNotifications? resume;
    private CleanupHostedService? cleanupHost;
    private bool disposed;
    public async Task Start(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../..", "artifacts"));
        try
        {
            if (args.Contains("--self-test") || args.Contains("--render-check"))
            {
                await DesktopVerification.Run(output, args.Contains("--render-check"));
                System.Windows.Application.Current.Shutdown(0); return;
            }
            instance = new();
            string? activationPath = null;
            Exception? activationError = null;
            if (args.Length > 0)
            {
                try { activationPath = SingleInstance.ValidateFilePath(args.Single()); }
                catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException)
                { activationError = error; }
            }
            if (!instance.IsPrimary)
            {
                bool activated = activationError is null && await instance.ActivateExisting(activationPath);
                if (!activated) MessageBox.Show(UiText.Get("ActivationFailed"), UiText.Get("AppName"));
                System.Windows.Application.Current.Shutdown(activated ? 0 : 2); return;
            }
            IUserInteraction interaction = new UserInteraction();
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            string? pendingPath = activationPath;
            bool pendingActivation = false;
            instance.Listen(path => dispatcher.BeginInvoke(() =>
            {
                if (model is null || System.Windows.Application.Current.MainWindow is null)
                { pendingActivation = true; if (path is not null) pendingPath = path; return; }
                try { interaction.ShowMain(); if (path is not null) model.OpenMedia(path); }
                catch (Exception error) { model.ReportError(error); }
            }));
            storage = await RecordingStorage.Current;
            clipboardApi = new NativeClipboardApi();
            var files = new ArtifactFileSystem(storage.Roots);
            var cleanup = new CleanupService(storage.Store, storage.Clock, storage.Roots, new ClipboardState(clipboardApi), files);
            storage.Cleanup = cleanup;
            var sharingService = new SharingService(storage.Store, storage.Leases, storage.Clock, files, storage.Roots,
                new ClipboardShareService(clipboardApi), new NativeSaveFileDialog(), new StreamingSaveFileOperations(storage.Roots),
                ProcessLivenessProbe.Current);
            // A1's recovery pipeline ends in an injected cleanup. Defer that phase until startup recovery
            // has returned and the host can reconcile uncertain Publishing packets before actual cleanup.
            var recovery = new RecoveryService(storage.Store, storage.Clock, storage.Roots, new SessionManifestStore(storage.Roots),
                new ProcessLivenessProbe(), new FragmentedMp4Probe(), files, new StartupCleanupBarrier());
            await Task.Run(() => recovery.RunAsync());
            var sharing = new RealSharingController(sharingService, cleanup, new ExplorerFileLocationOpener());
            resume = new WindowsResumeNotifications();
            cleanupHost = new CleanupHostedService(cleanup, sharingService, new(storage.Store, cleanup, storage.Clock), resume);
            await cleanupHost.StartAsync();
            recording = new RecordingController(dispatcher,
                notice: message => model?.AddPlatformNotice(message),
                automaticResult: artifact =>
                {
                    if (model is null) return;
                    _ = model.HandleReady(artifact);
                });
            var integration = new MainIntegration(new(storage.Store, sharingService), storage.Store, sharing.AfterRecording,
                async artifact => await Task.Run(() => sharingService.AcquireAsync(artifact.Id, LeaseKind.Playback)),
                path => _ = OpenActivatedMedia(path), ChooseSaveFolder);
            model = new(recording, sharing, new WorkerCaptureSourceProvider(), interaction, new RecordingOverlays(), integration);
            await model.Settings.InitializeAsync();
            cleanupHost.Changed += CleanupChanged;
            PresentCleanupStatus(cleanupHost.Status);
            MainWindow window = new() { DataContext = model };
            System.Windows.Application.Current.MainWindow = window;
            host = new(window, model, interaction);
            window.IsVisibleChanged += (_, _) =>
            {
                if (disposed || model.CurrentPage != model.Result) return;
                if (window.IsVisible) model.Result.Enter(); else model.Result.Leave();
            };
            window.Show();
            if (activationError is not null) model.ReportError(activationError);
            if (pendingActivation) interaction.ShowMain();
            if (pendingPath is not null) model.OpenMedia(pendingPath);
        }
        catch (Exception error)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "failure.log"), error.ToString());
            if (!args.Contains("--self-test") && !args.Contains("--render-check"))
                MessageBox.Show(UiText.Format("OperationError", error.Message), UiText.Get("AppName"));
            System.Windows.Application.Current.Shutdown(1);
        }
    }
    private async Task OpenActivatedMedia(string path)
    {
        try
        {
            path = SingleInstance.ValidateFilePath(path);
            // Activation may point into our cache; an existing .partial must never bypass Ready.
            await Task.Run(() => storage!.Store.ExecuteAsync(s =>
            {
                for (var offset = 0; ; offset += 100)
                {
                    var page = s.ListArtifacts(offset);
                    var tracked = page.FirstOrDefault(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase) ||
                        s.GetFiles(a.Id).Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)));
                    if (tracked is not null)
                    {
                        tracked.EnsureReady();
                        if (!string.Equals(tracked.Path, path, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Không phát file phụ/partial của artifact.");
                        break;
                    }
                    if (page.Count < 100) break;
                }
                return Task.FromResult(true);
            }));
            if (!disposed && model is not null) PlayerActivation.Open(model, path);
        }
        catch (Exception error) { if (!disposed) model?.ReportError(error); }
    }
    private static string? ChooseSaveFolder()
    {
        Microsoft.Win32.OpenFolderDialog dialog = new() { Title = "Chọn thư mục lưu video tự động", Multiselect = false };
        return dialog.ShowDialog(System.Windows.Application.Current.MainWindow) == true ? dialog.FolderName : null;
    }
    private void CleanupChanged(object? sender, CleanupRunStatus status)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(() => PresentCleanupStatus(status));
    }
    private void PresentCleanupStatus(CleanupRunStatus status)
    {
        if (status.Error is not null) model?.AddPlatformNotice("Dọn nền: " + status.Error);
        var deferred = status.Candidates.Where(c => c.DeferredReason is not null).ToArray();
        if (deferred.Length > 0) model?.AddPlatformNotice("Hoãn dọn bản tạm: " + string.Join("; ",
            deferred.Select(c => Path.GetFileName(c.Path) + ": " + c.DeferredReason)));
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        host?.Dispose(); model?.Dispose(); recording?.Dispose();
        if (cleanupHost is not null)
        {
            cleanupHost.Changed -= CleanupChanged;
            Task.Run(async () => await cleanupHost.DisposeAsync()).GetAwaiter().GetResult();
        }
        resume?.Dispose();
        if (clipboardApi is not null) Task.Run(async () => await clipboardApi.DisposeAsync()).GetAwaiter().GetResult();
        storage?.Dispose(); instance?.Dispose();
    }
    private sealed class StartupCleanupBarrier : ICleanupService
    {
        public Task<CleanupReport> RunAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CleanupReport(0, 0, 0, 0));
        public Task<CleanupOutcome> DeleteAsync(string artifactId, bool ignoreRetention = false, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Cleanup starts only after startup recovery and clipboard reconciliation.");
    }
}
