using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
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
    private const string SourceKey = "update.manifestUrl.v1";
    private readonly HttpClient http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false, AutomaticDecompression = System.Net.DecompressionMethods.None }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly MainViewModel shell;
    private readonly IArtifactStore store;
    private readonly DispatcherTimer timer;
    private bool queueBusy = true, polling;
    public UpdateViewModel Model { get; }
    public DesktopUpdateController(MainViewModel shell, IArtifactStore store)
    {
        this.shell = shell; this.store = store;
        string version = typeof(DesktopUpdateController).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "1.0.0";
        UpdateVersion.Parse(version);
        var service = new PortableUpdateService(http, ReleasePublicKey.Pem, version,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeveMedia", "Updates"));
        Model = new(service, url => store.ExecuteAsync(s => { s.SetSetting(SourceKey, url); return Task.FromResult(true); }), Apply, BusyReason);
        timer = new(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, Tick, System.Windows.Application.Current.Dispatcher);
    }
    public async Task InitializeAsync()
    {
        Model.Initialize(await store.ExecuteAsync(s => Task.FromResult(s.GetSetting(SourceKey) ?? "")));
        await Poll(); timer.Start();
    }
    private string? BusyReason()
    {
        var ai = SubtitleGateway.For(shell);
        return UpdateActivityPolicy.Reason(shell.IsBusy || shell.IsStarting || shell.Batch.IsBusy || Capture.RecordingEditorSessions.IsBusy(shell),
            MediaEditorGateway.IsBusy(shell), ai.RecordedJobs.IsBusy || ai.Job?.State.IsBusy == true || ai.PlayerJob?.State.IsBusy == true ||
                ai.ModelsPage?.State.IsBusy == true || ai.AdditionalAiBusy?.Invoke() == true,
            ai.Live?.IsRunning == true || ai.Live?.IsTransitioning == true, queueBusy,
            System.Windows.Application.Current.Windows.OfType<Window>().Any(w => w is CueEditorWindow or Views.Capture.RecordingEditWindow or SubtitledExportWindow));
    }
    private async void Tick(object? sender, EventArgs args)
    {
        if (polling) return;
        polling = true;
        try { await Poll(); }
        catch (Exception) { queueBusy = true; Model.RefreshActivity(); }
        finally { polling = false; }
    }
    private async Task Poll()
    {
        queueBusy = await Task.Run(() => store.ExecuteAsync(s => Task.FromResult(s.GetJobs().Any(j => j.IsActive))));
        Model.RefreshActivity();
    }
    private async Task Apply(string prepared, CancellationToken ct)
    {
        await shell.Settings.FlushAsync();
        await Poll(); ct.ThrowIfCancellationRequested();
        if (BusyReason() is { } reason) throw new InvalidOperationException(reason);
        string app = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (!File.Exists(Path.Combine(app, "NeveMedia.Desktop.exe"))) throw new IOException("Chỉ áp dụng cho thư mục portable có NeveMedia.Desktop.exe.");
        // Probe both the installation and its parent: replacement uses sibling directories and rename.
        foreach (var dir in new[] { app, Path.GetDirectoryName(app)! })
        {
            string probe = Path.Combine(dir, ".nevemedia-update-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = prepared };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(prepared, "Apply-Update.ps1"),
            "-ParentProcessId", Environment.ProcessId.ToString(), "-AppDirectory", app, "-StagedDirectory", Path.Combine(prepared, "payload") }) start.ArgumentList.Add(arg);
        // No await/message dispatch between the final guard, process launch and shutdown.
        if (BusyReason() is { } lastReason) throw new InvalidOperationException(lastReason);
        using var helper = Process.Start(start) ?? throw new IOException("Không khởi chạy được helper cập nhật.");
        System.Windows.Application.Current.Shutdown();
    }
    public void Dispose() { timer.Stop(); timer.Tick -= Tick; Model.Dispose(); http.Dispose(); }
}
