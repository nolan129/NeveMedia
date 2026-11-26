using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed class SettingsViewModel : PageViewModel
{
    private readonly MainRecordingPreferences? preferences;
    private readonly SemaphoreSlim changes = new(1, 1);
    private int actionIndex;
    private int persistedAction;
    private string saveDirectory = "";
    private Task pending = Task.CompletedTask;
    public SettingsViewModel(MainViewModel shell, MainRecordingPreferences? preferences = null,
        Func<string?>? chooseFolder = null) : base(shell)
    {
        this.preferences = preferences;
        ChooseFolderCommand = new(async () =>
        {
            if (preferences is null || chooseFolder is null) return;
            var path = chooseFolder();
            if (path is null) return;
            await Task.Run(() => preferences.SetDirectory(path));
            saveDirectory = path; Changed(nameof(SaveDirectory)); Shell.Report("SaveFolderConfigured");
        }, Shell.ReportError, () => preferences is not null && !Shell.IsBusy);
    }
    public string[] AfterActions { get; } = [UiText.Get("AfterShowResult"), UiText.Get("AfterAutoCopy"),
        UiText.Get("AfterAutoSave"), UiText.Get("AfterAutoCopyAndSave")];
    public AfterRecordingAction Action => (AfterRecordingAction)actionIndex;
    public int ActionIndex
    {
        get => actionIndex;
        set
        {
            if (value is < 0 or > 3 || value == actionIndex) return;
            actionIndex = value; Changed();
            pending = SaveAction(value);
        }
    }
    public string SaveDirectory => saveDirectory;
    public AsyncCommand ChooseFolderCommand { get; }
    public async Task InitializeAsync()
    {
        if (preferences is null) return;
        var current = await Task.Run(preferences.Load);
        persistedAction = actionIndex = (int)current.Action; saveDirectory = current.SaveDirectory ?? "";
        Changed(nameof(ActionIndex)); Changed(nameof(SaveDirectory));
    }
    private async Task SaveAction(int value)
    {
        if (preferences is null) return;
        await changes.WaitAsync();
        try { await Task.Run(() => preferences.SetAction((AfterRecordingAction)value)); persistedAction = value; }
        catch (Exception error)
        {
            if (actionIndex == value) { actionIndex = persistedAction; Changed(nameof(ActionIndex)); }
            Shell.ReportError(error);
        }
        finally { changes.Release(); }
    }
    public Task FlushAsync() => pending;
}
