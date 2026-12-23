using System.Windows.Threading;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services;

internal static class ShellRequestRunner
{
    /// <summary>Runs on the UI thread through the same commands and services as the menus of the main window.</summary>
    public static async Task Run(this ShellRequest request, MainViewModel model, IUserInteraction interaction)
    {
        if (request.Action is not ("capture" or "live" or "opened"))
        {
            // The tool windows belong to the main window, which creates them once it has loaded; in the tray it may never have been shown.
            interaction.ShowMain();
            // Input: after the window has loaded, but ahead of the start-up work left for idle time (tray icon, audio devices).
            await Dispatcher.Yield(DispatcherPriority.Input);
        }
        switch (request.Action)
        {
            case "capture": Execute(model.OpenCaptureCommand); break;
            case "live": Execute(model.ToggleLiveCommand); break;
            case "settings": model.OpenSettings(request.Tab); break;
            case "models": SubtitleGateway.For(model).OpenModels(); break;
            case "recent" or "batch": model.OpenWindow(request.Action); break;
            case "editor" when request.File is null: model.OpenWindow("editor"); break;
            case "editor":
                MediaEditorGateway.Open(model, await Source(request, model), request.Tab == "trim" ? 1 : 0, request.StartUs, request.EndUs); break;
            case "subtitles" when request.File is null: model.OpenWindow("subtitles"); break;
            case "subtitles": await SubtitleGateway.For(model).Open((await Source(request, model)).Artifact.Id); break;
            case "export-subtitled":
                var source = await Source(request, model);
                await SubtitledExportCoordinator.For(model).OpenAsync(source.Artifact.Id, request.StartUs, request.EndUs); break;
            case "opened": await Source(request, model); break;
        }
    }
    // Registers the file in the library exactly as playing it here would; unfinished cache files are still refused.
    private static Task<MediaEditorSource> Source(ShellRequest request, MainViewModel model) => MediaEditorGateway.For(model).ResolvePlaying(request.File!, request.DurationUs);
    private static void Execute(System.Windows.Input.ICommand command) { if (command.CanExecute(null)) command.Execute(null); }
}
