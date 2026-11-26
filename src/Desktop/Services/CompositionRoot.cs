using System.IO;
using System.Windows;
using NeveMedia.Desktop.Verification;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services;

// Small explicit composition root; no additional dependency/restore required.
internal sealed class CompositionRoot : IDisposable
{
    private SingleInstance? instance;
    private IRecordingController? recording;
    private MainViewModel? model;
    private DesktopHost? host;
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
            if (!instance.IsPrimary)
            {
                bool activated = await instance.ActivateExisting();
                if (!activated) MessageBox.Show(UiText.Get("ActivationFailed"), UiText.Get("AppName"));
                System.Windows.Application.Current.Shutdown(activated ? 0 : 2); return;
            }
            IUserInteraction interaction = new UserInteraction();
            recording = new Recording.RecordingController(System.Windows.Application.Current.Dispatcher,
                notice: message => model?.AddPlatformNotice(message),
                automaticResult: artifact =>
                {
                    if (model is null) return;
                    model.Result.Load(artifact); model.Navigate("result"); interaction.ShowMain();
                });
            model = new(recording, new FakeSharingController(interaction), new WorkerCaptureSourceProvider(), interaction, new RecordingOverlays());
            MainWindow window = new() { DataContext = model };
            System.Windows.Application.Current.MainWindow = window;
            host = new(window, model, interaction);
            instance.Listen(() => window.Dispatcher.BeginInvoke(interaction.ShowMain));
            window.Show();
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
    public void Dispose() { host?.Dispose(); model?.Dispose(); recording?.Dispose(); instance?.Dispose(); }
}
