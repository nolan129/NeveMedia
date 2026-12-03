using System.Windows;
using System.Windows.Threading;
using NeveMedia.Application.Batch;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Verification;

internal static class BatchVerification
{
    private sealed class Interaction : IUserInteraction
    {
        public int Confirmations;
        public bool Confirm(string key) { Confirmations++; return false; }
        public string? ChooseSavePath() => null;
        public void ShowMain() { }
    }
    private sealed class Overlays : IRecordingOverlays
    {
        public Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken token) => Task.FromResult<PixelRect?>(null);
        public Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken token) => Task.FromResult(false);
    }
    private sealed class PreviewRunner : IBatchJobRunner
    {
        public Task<IDisposable?> AcquireAsync(BatchRequest request, CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(null);
        public async Task<BatchResult> RunAsync(BatchRequest request, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (request.SourcePath == "Video lỗi thử nghiệm.mp4") return new(false, [], "FixtureFailure", "Không đọc được file nguồn thử nghiệm.");
            if (request.SourcePath == "Video đã nén.mp4") return new(true, [new("preview-result", "C:\\NeveMedia\\video-da-nen.mp4")]);
            progress.Report(.42);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new(false, []);
        }
    }
    internal static async Task<BatchQueue> PopulateAsync(BatchViewModel model)
    {
        var queue = new BatchQueue(new PreviewRunner()); model.Configure(queue);
        queue.Add(new("Video lỗi thử nghiệm.mp4", BatchKind.Compress, new()));
        queue.Add(new("Video đã nén.mp4", BatchKind.Compress, new()));
        queue.Add(new("Bài giảng đang nén.mp4", BatchKind.Compress, new()));
        queue.Add(new("Phụ đề tiếng Trung.mp4", BatchKind.Subtitle, Subtitle: new()));
        queue.Add(new("Video đang chờ.mp4", BatchKind.Compress, new()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (queue.Items.Count(i => i.State == BatchState.Running) != 2) await Task.Delay(10, timeout.Token);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return queue;
    }
    internal static async Task Run(Action<bool, string> check)
    {
        using var recorder = new FakeRecordingController(); var interaction = new Interaction();
        using var model = new MainViewModel(recorder, new FakeSharingController(interaction), new FakeCaptureSourceProvider(), interaction, new Overlays());
        await using var queue = await PopulateAsync(model.Batch);
        check(model.Batch.IsBusy && !model.IsBusy && model.StartCommand.CanExecute(null), "Batch queue does not block recorder admission");
        var window = new MainWindow { DataContext = model, ShowActivated = false, Opacity = 0 };
        using (var host = new DesktopHost(window, model, interaction))
        {
            window.Show(); model.ExitCommand.Execute(null);
            check(interaction.Confirmations == 1 && model.Batch.IsBusy, "Batch jobs require exit confirmation; refusal preserves jobs");
            window.Close(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(!window.IsVisible && model.Batch.IsBusy, "Batch jobs survive closing shell to tray");
        }
        window.Close(); await model.Batch.CancelAndWaitAsync();
        check(!model.Batch.IsBusy, "Batch shutdown waits for resource release");
    }
}
