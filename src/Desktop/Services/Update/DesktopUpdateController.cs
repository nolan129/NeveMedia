using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using NeveMedia.Application;
using NeveMedia.Application.Update;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using NeveMedia.Infrastructure.Storage.Update;

namespace NeveMedia.Desktop.Services.Update;

internal sealed class DesktopUpdateController : IDisposable
{
    private const string PreferencesKey = "update.github.preferences.v1";
    private readonly HttpClient http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly MainViewModel shell;
    private readonly IArtifactStore store;
    private readonly GitHubUpdateService service;
    private readonly DispatcherTimer timer;
    private readonly CancellationTokenSource lifetime = new();
    private Window? main;
    private UpdatePromptWindow? prompt;
    private bool queueBusy = true, polling, startupPending, startupChecked, disposed;
    public UpdateViewModel Model { get; }
    public DesktopUpdateController(MainViewModel shell, IArtifactStore store)
    {
        this.shell = shell; this.store = store;
        string version = UpdateVersion.FromInformationalVersion(typeof(DesktopUpdateController).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
        service = new(http, ReleasePublicKey.Pem, version,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia", "Updates"));
        Model = new(service, p => Task.Run(() => store.ExecuteAsync(s => { s.SetSetting(PreferencesKey, JsonSerializer.Serialize(p)); return Task.FromResult(true); })),
            Apply, BusyReason, () => Process.Start(new ProcessStartInfo(GitHubUpdateSource.ReleasesUrl) { UseShellExecute = true }));
        timer = new(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, Tick, System.Windows.Application.Current.Dispatcher);
    }
    public async Task InitializeAsync()
    {
        string? json = await Task.Run(() => store.ExecuteAsync(s => Task.FromResult(s.GetSetting(PreferencesKey))));
        UpdatePreferences preferences = new();
        try { if (json is not null) preferences = JsonSerializer.Deserialize<UpdatePreferences>(json) ?? new(); }
        catch (JsonException) { /* Ignore obsolete/corrupt settings; legacy manifest URL is intentionally unused. */ }
        Model.Initialize(preferences);
        await Poll(); timer.Start();
    }
    public void OnMainWindowShown(Window window, string[] args)
    {
        main = window;
        startupPending = UpdateStartupPolicy.ShouldCheck(Model.Preferences, DateTimeOffset.UtcNow, args.Length > 0, true, false);
        // This runs after Show, at idle, and never extends the synchronous startup path.
        _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _ = StartupAsync()));
        _ = CleanupAsync();
    }
    private async Task CleanupAsync()
    {
        try { await service.CleanupAsync(DateTimeOffset.UtcNow, lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!disposed) shell.AddPlatformNotice("Không dọn được staging cập nhật cũ: " + error.Message); }
    }
    private bool MainReady => main is { IsVisible: true, IsLoaded: true } && !main.Dispatcher.HasShutdownStarted;
    private async Task StartupAsync()
    {
        if (disposed || !startupPending || startupChecked) return;
        if (!Model.CheckOnStartup) { startupPending = false; return; }
        if (!UpdateStartupPolicy.ShouldCheck(Model.Preferences, DateTimeOffset.UtcNow, false, MainReady, BusyReason() is not null) || !Model.CanEdit) return;
        startupChecked = true;
        bool succeeded = await Model.CheckAsync(automatic: true);
        if (disposed || !succeeded) { startupPending = false; return; }
        TryPrompt();
    }
    private void TryPrompt()
    {
        if (!startupPending || !startupChecked || Model.IsWorking || prompt is not null) return;
        if (Model.Release is null || Model.Preferences.SkippedVersion == Model.Release.Version || !Model.CheckOnStartup)
        { startupPending = false; return; }
        if (!UpdateStartupPolicy.ShouldPrompt(Model.Release, Model.Preferences, MainReady, BusyReason() is not null)) return;
        startupPending = false;
        prompt = new() { Owner = main, DataContext = Model };
        prompt.Closed += (_, _) => prompt = null;
        prompt.Show();
    }
    /// <summary>Nothing is running, queued or being edited, and no update is being checked or downloaded.</summary>
    public bool IsIdle => !Model.IsWorking && BusyReason() is null;
    private string? BusyReason()
    {
        var ai = SubtitleGateway.For(shell);
        return UpdateActivityPolicy.Reason(shell.IsBusy || shell.IsStarting || Capture.RecordingEditorSessions.IsBusy(shell),
            MediaEditorGateway.IsBusy(shell), ai.RecordedJobs.IsBusy || ai.Job?.State.IsBusy == true || ai.PlayerJob?.State.IsBusy == true ||
                ai.ModelsPage?.State.IsBusy == true || ai.AdditionalAiBusy?.Invoke() == true,
            ai.Live?.IsRunning == true || ai.Live?.IsTransitioning == true, queueBusy || shell.Batch.IsBusy,
            System.Windows.Application.Current.Windows.OfType<Window>().Any(w => w is CueEditorWindow or Views.Capture.RecordingEditWindow or SubtitledExportWindow));
    }
    private async void Tick(object? sender, EventArgs args)
    {
        if (polling || disposed) return;
        polling = true;
        try { await Poll(); await StartupAsync(); if (!disposed) TryPrompt(); }
        catch (Exception) { queueBusy = true; if (!disposed) Model.RefreshActivity(); }
        finally { polling = false; }
    }
    private async Task Poll()
    {
        queueBusy = await Task.Run(() => store.ExecuteAsync(s => Task.FromResult(s.GetJobs().Any(j => j.IsActive))));
        if (!disposed) Model.RefreshActivity();
    }
    private async Task Apply(string installer, CancellationToken ct)
    {
        await shell.Settings.FlushAsync(); await Model.FlushAsync();
        await Poll(); ct.ThrowIfCancellationRequested();
        if (BusyReason() is { } reason) throw new InvalidOperationException(reason);
        string marker = Path.Combine(Path.GetDirectoryName(installer)!, "installer-running.pid");
        // A startup cleanup must never remove a live installer, including the handoff interval.
        await File.WriteAllTextAsync(marker, Environment.ProcessId.ToString(), ct);
        var start = new ProcessStartInfo(installer)
        {
            UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installer)!,
            Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1"
        };
        if (BusyReason() is { } lastReason) throw new InvalidOperationException(lastReason);
        ct.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("Không khởi chạy được bộ cài.");
            // Persist synchronously before returning control to the dispatcher.
            File.WriteAllText(marker, process.Id.ToString());
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new IOException("Không khởi chạy hoặc bàn giao được bộ cài. Ứng dụng vẫn đang chạy. " + error.Message, error);
        }
        shell.ExitCommand.Execute(null);
    }
    public void Dispose()
    {
        disposed = true; lifetime.Cancel(); timer.Stop(); timer.Tick -= Tick; Model.Dispose(); http.Dispose();
        lifetime.Dispose();
    }
}
