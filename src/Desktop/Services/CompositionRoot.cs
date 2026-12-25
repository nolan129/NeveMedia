using System.IO;
using System.Net.Http;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Windows;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Infrastructure.Ai;
using NeveMedia.Infrastructure.Media.Ffmpeg;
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
using NeveMedia.Infrastructure.Ai.Live;
using NeveMedia.Infrastructure.Windows.Audio;
using NeveMedia.Desktop.Services.Capture;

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
    private AiWorkerHost? aiWorker;
    private HttpClient? translationHttp;
    private TranslationSettingsViewModel? translationSettings;
    private LiveSubtitleViewModel? live;
    private ILiveAudioCapture? liveCapture;
    private LiveOverlaySettingsViewModel? liveOverlaySettings;
    private LiveSubtitleOverlayController? liveOverlay;
    private CaptureService? capture;
    private Update.DesktopUpdateController? updater;
    private IdleExit? idleExit;
    private bool disposed;
    public async Task Start(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../..", "artifacts"));
        try
        {
            if (args.Contains("--self-test") || args.Contains("--render-check"))
            {
                await DesktopVerification.Run(output, args.Contains("--render-check"), args.Contains("--update-only"), args.Contains("--screens-only"));
                System.Windows.Application.Current.Shutdown(0); return;
            }
            instance = Program.Instance ?? new(SingleInstance.Scope);
            string? activationPath = null;
            Exception? activationError = null;
            bool hidden = Program.HiddenArguments.Any(args.Contains);
            var fileArgs = args.Where(arg => arg != "--capture-demo" && !Program.HiddenArguments.Contains(arg)).ToArray();
            if (fileArgs.Length > 0)
            {
                try { activationPath = SingleInstance.ValidateFilePath(fileArgs.Single()); }
                catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException)
                { activationError = error; }
            }
            if (!instance.IsPrimary)
            {
                // A second "start with Windows" launch must stay silent; only an explicit launch brings the running app forward.
                if (hidden && fileArgs.Length == 0) { System.Windows.Application.Current.Shutdown(0); return; }
                bool activated = false, elevated = false;
                try { activated = activationError is null && await instance.ActivateExisting(activationPath); }
                catch (UnauthorizedAccessException) { elevated = true; } // the running copy belongs to a higher integrity level (started as Administrator)
                if (!activated) MessageBox.Show(UiText.Get(elevated ? "ActivationElevated" : "ActivationFailed"), UiText.Get("AppName"));
                System.Windows.Application.Current.Shutdown(activated ? 0 : 2); return;
            }
            IUserInteraction interaction = new UserInteraction();
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            string? pendingPath = activationPath;
            bool pendingActivation = false;
            var pendingCommands = new List<ShellRequest>();
            int runningRequests = 0;
            Task<DesktopSnapshot>? frozenScreen = null;
            async Task RunShellRequest(ShellRequest request)
            {
                runningRequests++;
                try
                {
                    if (idleExit is not null) idleExit.Grace = IdleExit.Normal;
                    if (request.Action == "capture" && frozenScreen is { } taken) { frozenScreen = null; capture!.Open(taken); }
                    else await request.Run(model!);
                }
                catch (Exception error) when (request.Action == "opened") { System.Diagnostics.Trace.WriteLine(error); }
                catch (Exception error) { interaction.ShowMain(); model!.ReportError(error); }
                finally { runningRequests--; }
            }
            void Listen() => instance.Listen(path => dispatcher.BeginInvoke(() =>
            {
                if (model is null || System.Windows.Application.Current.MainWindow is null)
                { pendingActivation = true; if (path is not null) pendingPath = path; return; }
                try { interaction.ShowMain(); if (path is not null) model.OpenMedia(path); }
                catch (Exception error) { model.ReportError(error); }
            }), request =>
            {
                // The rest of the start takes a second or two; the user wants the screen as it is now.
                if (request.Action == "capture" && System.Threading.Volatile.Read(ref host) is null) frozenScreen ??= Task.Run(DesktopSnapshot.Take);
                dispatcher.BeginInvoke(() =>
                {
                    if (model is null || System.Windows.Application.Current.MainWindow is null) pendingCommands.Add(request);
                    else _ = RunShellRequest(request);
                });
            });
            Listen();
            // Before any hotkey is registered below: the tray process gives them up for as long as this one runs.
            var attaching = Task.Run(TrayAgent.AttachAsync);
            storage = await RecordingStorage.Current;
            clipboardApi = new NativeClipboardApi();
            var files = new ArtifactFileSystem(storage.Roots);
            var cleanup = new CleanupService(storage.Store, storage.Clock, storage.Roots, new ClipboardState(clipboardApi), files);
            storage.Cleanup = cleanup;
            var sharingService = new SharingService(storage.Store, storage.Leases, storage.Clock, files, storage.Roots,
                new ClipboardShareService(clipboardApi), new NativeSaveFileDialog(), new StreamingSaveFileOperations(storage.Roots),
                ProcessLivenessProbe.Current);
            // A build tried beside the installed one must leave the user's startup entry and file associations alone.
            bool trial = SingleInstance.Scope is not null;
            var preferences = new MainRecordingPreferences(storage.Store, sharingService, storage.ConfigureTemporaryStorage,
                trial ? null : new WindowsStartupRegistration(new RegistryStartupValueStore(), Path.Combine(AppContext.BaseDirectory, "NeveMedia.Desktop.exe")));
            await Task.Run(preferences.InitializeStorage);
            if (!trial) _ = Task.Run(FileOpenRegistration.ForCurrentUser(Path.Combine(AppContext.BaseDirectory, PlayerHandoff.PlayerExe)).Refresh);
            // A1's recovery pipeline ends in an injected cleanup. Defer that phase until startup recovery
            // has returned and the host can reconcile uncertain Publishing packets before actual cleanup.
            var recovery = new RecoveryService(storage.Store, storage.Clock, storage.Roots, new SessionManifestStore(storage.Roots),
                new ProcessLivenessProbe(), new FragmentedMp4Probe(), files, new StartupCleanupBarrier());
            await Task.Run(() => recovery.RunAsync());
            var sharing = new RealSharingController(sharingService, cleanup, new ExplorerFileLocationOpener());
            resume = new WindowsResumeNotifications();
            var cleanupCoordinator = new CleanupCoordinator(storage.Store, cleanup, storage.Clock);
            cleanupHost = new CleanupHostedService(cleanup, sharingService, cleanupCoordinator, resume);
            await cleanupHost.StartAsync();
            recording = new RecordingController(dispatcher,
                notice: message => model?.AddPlatformNotice(message),
                automaticResult: artifact =>
                {
                    if (model is null) return;
                    _ = model.HandleReady(artifact);
                });
            var integration = new MainIntegration(preferences, storage.Store, sharing.AfterRecording,
                async artifact => await Task.Run(() => sharingService.AcquireAsync(artifact.Id, LeaseKind.Playback)),
                path => _ = OpenActivatedMedia(path), ChooseSaveFolder, () => CleanupNow(cleanupCoordinator));
            model = new(recording, sharing, new WorkerCaptureSourceProvider(), interaction, new RecordingOverlays(), integration);
            await model.Settings.InitializeAsync();
            await model.Record.InitializeCaptureSettings(storage.Store);
            var tray = await attaching;
            capture = new(storage.Store, message => model.AddPlatformNotice(message), new NeveMedia.Infrastructure.Ocr.OcrService())
            { IsRecordingActive = () => model.IsRecordingActive || model.IsPreparing || model.State == RecordingState.Finalizing };
            CaptureGateway.Attach(model, capture);
            capture.RegisterModeHandler(new RecordingModeHandler(model));
            var captureService = capture;
            await capture.InitializeAsync();
            model.CaptureHotkeyText = captureService.HotkeyText;
            captureService.HotkeyTextChanged += (_, _) => model.CaptureHotkeyText = captureService.HotkeyText;
            model.CaptureLauncher = captureService.Open;
            var postRecordingPreferences = new PostRecordingSubtitlePreferences(storage.Store);
            model.Record.ConfigureAutoSubtitles(await postRecordingPreferences.LoadAsync(), postRecordingPreferences.SaveAsync);
            string translationData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia");
            translationHttp = new(new HttpClientHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(15) };
            var translationKeys = new DpapiTranslationKeyStore(Path.Combine(translationData, "translation-keys.json"));
            var translationUsage = new TranslationUsageMeter(Path.Combine(translationData, "translation-usage.json"));
            var glossary = new GlossaryStore(storage.Store);
            ITextTranslator[] translators = [new GoogleNmtTranslator(translationHttp, translationKeys, translationUsage, glossaryStore: glossary),
                new GeminiTranslator(translationHttp, translationKeys, translationUsage, glossaryStore: glossary)];
            translationSettings = new(translationKeys, translationUsage, translators,
                () => storage.Store.ExecuteAsync(s => Task.FromResult(new TranslationEngineChoice(
                    s.GetSetting("ai.engine.file") ?? TranslationEngineChoice.Default.FileEngine,
                    s.GetSetting("ai.engine.live") ?? TranslationEngineChoice.Default.LiveEngine))),
                choice => storage.Store.ExecuteAsync(async s =>
                {
                    await s.AtomicAsync(() =>
                    {
                        s.SetSetting("ai.engine.file", choice.FileEngine); s.SetSetting("ai.engine.live", choice.LiveEngine);
                        return Task.CompletedTask;
                    });
                    return true;
                })) { Glossary = new GlossaryViewModel(glossary) };
            model.Settings.ConfigureTranslation(translationSettings);
            SubtitleGateway.For(model).TranslationSettings = translationSettings;
            await translationSettings.InitializeAsync();
            var captureTranslation = new CaptureTranslationService(() => translationSettings.FileEngine, translators)
            {
                Keys = translationKeys,
                EnglishTranslators = [new GoogleNmtTranslator(translationHttp, translationKeys, translationUsage, glossaryStore: glossary, translationTarget: "en"),
                    new GeminiTranslator(translationHttp, translationKeys, translationUsage, glossaryStore: glossary, translationTarget: "en")]
            };
            capture.TranslationService = captureTranslation;
            void DispatchLive(Action action)
            {
                if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action);
            }
            var monitors = new[] { new LiveMonitorChoice("", "Màn hình chính (mặc định)") }
                .Concat(System.Windows.Forms.Screen.AllScreens.Select((s, i) => new LiveMonitorChoice(s.DeviceName,
                    $"Màn hình {i + 1} · {s.Bounds.Width} × {s.Bounds.Height}"))).ToArray();
            liveOverlaySettings = new(() => LiveOverlayPreferences.LoadAsync(storage.Store), p => p.SaveAsync(storage.Store), monitors, DispatchLive);
            await liveOverlaySettings.InitializeAsync();
            liveOverlaySettings.SetCaptureNotice(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                ? "Sẽ kiểm tra khả năng ẩn khỏi capture khi overlay xuất hiện."
                : "Windows này chưa hỗ trợ ẩn overlay khỏi video (cần Windows 10 2004 trở lên).");
            model.Settings.ConfigureLiveOverlay(liveOverlaySettings);
            // M2: compress / cut / convert / snapshot through ffmpeg (Tools\ beside the app, or PATH).
            // Without ffmpeg the editor stays in its honest "not connected" state instead of faking results.
            try
            {
                var tools = new FfmpegLocator().Locate();
                var runner = new ProcessRunner();
                var media = new FfmpegMediaToolsService(storage.Store, storage.Leases, storage.Admission, storage.Roots, storage.Clock,
                    storage.Quota, ProcessLivenessProbe.Current, tools, runner);
                var reader = new MediaEditorSourceReader(storage.Store, new Ffprobe(tools, runner));
                MediaEditorGateway.For(model).Configure(media, sharing, reader.Read);
            }
            catch (FileNotFoundException error) { model.AddPlatformNotice(UiText.Format("MediaToolsMissing", error.Message)); }

            // M3a: offline subtitles with local AI (optional). Nothing is loaded or downloaded at startup: the worker starts lazily
            // on the first AI action and stops itself after 60 s idle; models are installed only when the user asks.
            try
            {
                var aiLocator = new AiRuntimeLocator();
                aiWorker = new AiWorkerHost(aiLocator);
                const string ModelsRootSetting = "ai.modelsRoot";
                string? savedModelsRoot = await storage.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting(ModelsRootSetting)));
                var aiModels = new ModelManager(aiWorker, string.IsNullOrWhiteSpace(savedModelsRoot) || !Path.IsPathFullyQualified(savedModelsRoot) ? null : savedModelsRoot);
                capture.TranslationService = new CaptureTranslationService(() => translationSettings.FileEngine, translators)
                {
                    Keys = translationKeys, EnglishTranslators = captureTranslation.EnglishTranslators,
                    Local = new TextTranslationService(aiModels, aiWorker, glossary)
                };
                var aiProbe = new AiRuntimeProbe(aiWorker, aiLocator);
                var subtitles = new SubtitleService(storage.Store, storage.Leases, storage.Admission, storage.Roots, storage.Clock,
                    storage.Quota, ProcessLivenessProbe.Current, aiProbe, aiModels, aiWorker, glossaryStore: glossary);
                SubtitleGateway.For(model).RuntimeInstaller = new AiRuntimeInstaller(aiWorker, aiLocator);
                SubtitleGateway.For(model).Configure(subtitles, aiModels, aiProbe, sharing, aiModels.ModelsRoot,
                    location: aiModels, persistModelDirectory: path => storage.Store.ExecuteAsync(s => { s.SetSetting(ModelsRootSetting, path); return Task.FromResult(true); }));
                liveCapture = LiveAudioServices.CreateCapture();
                var liveService = new LiveSubtitleService(aiProbe, aiModels, aiWorker, liveCapture, translators, translationKeys, glossaryStore: glossary);
                var subtitleGateway = SubtitleGateway.For(model);
                live = new(liveService, new LiveAudioDevices(), DispatchLive,
                    () => Task.FromResult(aiLocator.Locate().Error), subtitleGateway.OpenModels, subtitleGateway.OpenTranslation);
                live.SourcePreferences = new LiveSourcePreferences(storage.Store);
                subtitleGateway.Live = live;
                subtitleGateway.AdditionalAiBusy = () => AiActivityGate.For(aiWorker).IsBusy;
                subtitleGateway.RecordedJobs.ReserveAi = () => AiActivityGate.For(aiWorker).TryEnter(false);
                translationSettings.PropertyChanged += LiveTranslationChanged;
                UpdateLiveEngine();
                liveOverlay = new(live, liveOverlaySettings);
                // Listing audio devices and applications takes most of a second and only the live subtitle window needs it.
                var refreshed = new Lazy<Task>(live.RefreshAsync);
                subtitleGateway.EnsureLiveReady = () => refreshed.Value;
                _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, async () =>
                {
                    try { if (!disposed) await refreshed.Value; }
                    catch (Exception error) { if (!disposed) model.AddPlatformNotice(UiText.Format("AiUnavailable", error.Message)); }
                });
            }
            catch (Exception error) { model.AddPlatformNotice(UiText.Format("AiUnavailable", error.Message)); }
            var batchRunner = new NeveMedia.Application.Batch.ServiceBatchJobRunner(async (path, ct) =>
            {
                var tools = new FfmpegLocator().Locate();
                var info = await new Ffprobe(tools, new ProcessRunner()).ReadAsync(path, ct).ConfigureAwait(false);
                var library = new NeveMedia.Application.Library.LibraryService(storage.Store, storage.Clock, new BatchSourceFiles());
                return (await library.RecordOpenedAsync(path, info.DurationUs, ct).ConfigureAwait(false)).Id;
            }, () => MediaEditorGateway.For(model).Connected ? MediaEditorGateway.For(model).Service : null,
                () => SubtitleGateway.For(model).Connected ? SubtitleGateway.For(model).Service : null,
                ct => aiWorker is null ? Task.FromResult<IDisposable?>(null) : new BatchAiAdmission(AiActivityGate.For(aiWorker)).AcquireAsync(ct));
            model.Batch.Configure(new NeveMedia.Application.Batch.BatchQueue(batchRunner));
            cleanupHost.Changed += CleanupChanged;
            updater = new(model, storage.Store);
            model.Settings.ConfigureUpdate(updater.Model);
            await updater.InitializeAsync();
            PresentCleanupStatus(cleanupHost.Status);
            MainWindow window = new() { DataContext = model };
            System.Windows.Application.Current.MainWindow = window;
            System.Threading.Volatile.Write(ref host, new(window, model, interaction, StopLiveForWindow, tray));
            window.CreateToolWindows(model);
            if (hidden && pendingPath is null && !pendingActivation && !args.Contains("--capture-demo"))
                // Started hidden in the tray: create the HWND (global hotkeys need it) but do not show the window. The startup
                // update check waits until the window is first shown.
                new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            else window.Show();
            updater.OnMainWindowShown(window, args.Where(arg => !Program.HiddenArguments.Contains(arg)).ToArray());
            if (activationError is not null) model.ReportError(activationError);
            if (pendingActivation) interaction.ShowMain();
            if (pendingPath is not null) model.OpenMedia(pendingPath);
            foreach (var request in pendingCommands) _ = RunShellRequest(request);
            if (args.Contains("--capture-demo")) _ = dispatcher.BeginInvoke(() => capture.Open());
            bool IsIdle() => !model.Settings.KeepReady && runningRequests == 0 && !capture.IsOpen && updater.IsIdle && !NativeMethods.HasVisibleWindow();
            if (tray is not null) idleExit = new(args.Contains("--maintenance") && pendingCommands.Count == 0 ? IdleExit.Maintenance : IdleExit.Normal, IsIdle, async () =>
            {
                // Later requests start a new copy, which waits for this one to end. Those already accepted are in the dispatcher queue.
                await instance.StopListeningAsync();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                if (IsIdle() && await host.LeaveAsync()) return true;
                Listen();
                return false;
            });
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
    private void LiveTranslationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateLiveEngine();
    private void UpdateLiveEngine()
    {
        if (live is null || translationSettings is null) return;
        var cloud = translationSettings.LiveEngine == TranslationEngines.Gemini ? translationSettings.Gemini : translationSettings.Google;
        live.UpdateEngine(translationSettings.LiveEngine, cloud.HasKey, cloud.KeyChecked);
    }
    private async Task StopLiveForWindow(bool exit)
    {
        if (exit && updater is not null) await updater.Model.FlushAsync();
        if (exit && model is not null)
        {
            if (capture is not null) await capture.FlushAsync();
            await model.Record.FlushSubtitleSettingsAsync();
            await model.Record.FlushCaptureSettings();
            await model.RecordedSubtitles.ShutdownAsync();
        }
        if (live is not null)
        {
            if (exit) await live.ShutdownAsync(); else await live.StopForCloseAsync();
        }
        if (exit && liveOverlaySettings is not null) await liveOverlaySettings.ShutdownAsync();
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
        return dialog.ShowDialog(DialogOwner.Current) == true ? dialog.FolderName : null;
    }
    private async Task CleanupNow(CleanupCoordinator coordinator)
    {
        var candidates = await Task.Run(() => coordinator.PreviewAsync());
        if (candidates.Count == 0) { model?.Report("NothingToClean"); return; }
        var rows = candidates.Select(c => new CleanupSelectionRow(c)).ToArray();
        var dialog = new Window
        {
            Owner = DialogOwner.Current, Title = UiText.Get("CleanupNowTitle"),
            Width = 640, Height = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("WindowBrush"),
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("ForegroundBrush")
        };
        var layout = new System.Windows.Controls.DockPanel { Margin = new Thickness(20) };
        var explanation = new System.Windows.Controls.TextBlock { Text = UiText.Get("CleanupSelectionHint"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
        System.Windows.Controls.DockPanel.SetDock(explanation, System.Windows.Controls.Dock.Top); layout.Children.Add(explanation);
        var buttons = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new System.Windows.Controls.Button { Content = UiText.Get("Cancel"), IsCancel = true, Padding = new Thickness(14, 6, 14, 6) };
        var confirm = new System.Windows.Controls.Button { Content = UiText.Get("CleanupSelected"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(cancel); buttons.Children.Add(confirm);
        System.Windows.Controls.DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Bottom); layout.Children.Add(buttons);
        var list = new System.Windows.Controls.StackPanel();
        foreach (var row in rows)
        {
            var candidate = row.Candidate;
            var deadline = candidate.KeepUntil?.LocalDateTime.ToString("dd/MM/yyyy HH:mm") ?? "—";
            var checkbox = new System.Windows.Controls.CheckBox
            {
                IsChecked = row.IsSelected, IsEnabled = row.CanSelect, Margin = new Thickness(0, 0, 0, 12),
                Content = new System.Windows.Controls.TextBlock { Text = Path.GetFileName(candidate.Path) + "\n" + candidate.Path +
                    "\n" + UiText.Format(candidate.RequiresSelection ? "CleanupStillRetained" : "CleanupExpired", deadline) +
                    (candidate.DeferredReason is null ? "" : " · " + candidate.DeferredReason), TextWrapping = TextWrapping.Wrap }
            };
            checkbox.Checked += (_, _) => row.IsSelected = true;
            checkbox.Unchecked += (_, _) => row.IsSelected = false;
            list.Children.Add(checkbox);
        }
        layout.Children.Add(new System.Windows.Controls.ScrollViewer { Content = list, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto });
        IReadOnlyList<string> selected = [];
        confirm.Click += (_, _) =>
        {
            selected = CleanupSelectionRow.SelectedIds(rows);
            if (selected.Count == 0) { explanation.Text = UiText.Get("CleanupSelectAtLeastOne"); return; }
            dialog.DialogResult = true;
        };
        dialog.Content = layout;
        if (dialog.ShowDialog() != true) return;
        var results = await Task.Run(() => coordinator.DeleteSelectedAsync(selected));
        var deleted = results.Count(pair => pair.Value == CleanupOutcome.Deleted);
        var deferred = results.Where(pair => pair.Value != CleanupOutcome.Deleted).ToArray();
        model?.ReportMessage(UiText.Format("CleanupSummary", deleted, deferred.Length) + (deferred.Length == 0 ? "" : " " +
            string.Join("; ", deferred.Select(pair => Path.GetFileName(candidates.Single(c => c.ArtifactId == pair.Key).Path) + ": " + pair.Value))));
    }
    private void CleanupChanged(object? sender, CleanupRunStatus status)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(() => PresentCleanupStatus(status));
    }
    private void PresentCleanupStatus(CleanupRunStatus status)
    {
        if (status.Error is not null) model?.AddPlatformNotice("Dọn nền: " + status.Error);
        // Deferred temp files (retained capture sources, recovery sources, active jobs) are expected and are
        // cleaned by retention later; they are intentionally not shown to the user.
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        idleExit?.Dispose();
        updater?.Dispose();
        capture?.Dispose();
        if (translationSettings is not null) translationSettings.PropertyChanged -= LiveTranslationChanged;
        var recordedCompletion = model?.RecordedSubtitles.ShutdownAsync() ?? Task.CompletedTask;
        var batchCompletion = model?.Batch.ShutdownAsync() ?? Task.CompletedTask;
        liveOverlay?.Dispose();
        var liveShutdown = live?.ShutdownAsync() ?? Task.CompletedTask;
        var overlayShutdown = liveOverlaySettings?.ShutdownAsync() ?? Task.CompletedTask;
        WaitWhilePumping(Task.Run(async () =>
        {
            try
            {
                await recordedCompletion.ConfigureAwait(false);
                await batchCompletion.ConfigureAwait(false);
                try { await liveShutdown.ConfigureAwait(false); }
                finally { if (liveCapture is not null) await liveCapture.DisposeAsync().ConfigureAwait(false); }
                await overlayShutdown.ConfigureAwait(false);
            }
            finally { if (aiWorker is not null) await aiWorker.DisposeAsync().ConfigureAwait(false); }
        }), TimeSpan.FromSeconds(6));
        translationSettings?.Dispose();
        host?.Dispose(); model?.Dispose(); recording?.Dispose();
        if (cleanupHost is not null)
        {
            cleanupHost.Changed -= CleanupChanged;
            WaitWhilePumping(Task.Run(async () => await cleanupHost.DisposeAsync()), TimeSpan.FromSeconds(3));
        }
        resume?.Dispose();
        translationHttp?.Dispose();
        if (clipboardApi is not null) WaitWhilePumping(Task.Run(async () => await clipboardApi.DisposeAsync()), TimeSpan.FromSeconds(3));
        storage?.Dispose(); instance?.Dispose();
    }

    /// <summary>
    /// Waits for a teardown task without freezing the UI thread. Tasks started on the UI thread resume on the Dispatcher, so a plain
    /// blocking GetResult() there deadlocks and leaves a window-less process behind (which also blocks the installer from updating
    /// the app). The wait pumps Dispatcher messages and gives up after <paramref name="timeout"/>.
    /// </summary>
    internal static void WaitWhilePumping(Task task, TimeSpan timeout)
    {
        if (!task.IsCompleted)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
            if (dispatcher is { HasShutdownStarted: false })
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Send, dispatcher) { Interval = timeout };
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                _ = task.ContinueWith(_ =>
                {
                    try { dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, new Action(() => frame.Continue = false)); }
                    catch (InvalidOperationException) { }
                }, TaskScheduler.Default);
                try { System.Windows.Threading.Dispatcher.PushFrame(frame); }
                catch (InvalidOperationException) { }
                timer.Stop();
            }
            else task.Wait(timeout);
        }
        if (task.IsCompleted) task.GetAwaiter().GetResult();
    }
    private sealed class BatchSourceFiles : NeveMedia.Application.Library.ILibraryFiles
    {
        public bool Exists(string path) => File.Exists(path);
        public long Length(string path) => new FileInfo(path).Length;
    }
    private sealed class StartupCleanupBarrier : ICleanupService
    {
        public Task<CleanupReport> RunAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CleanupReport(0, 0, 0, 0));
        public Task<CleanupOutcome> DeleteAsync(string artifactId, bool ignoreRetention = false, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Cleanup starts only after startup recovery and clipboard reconciliation.");
    }
}
