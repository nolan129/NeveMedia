using System.IO;
using NeveMedia.Application;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed record RecordingPreferences(AfterRecordingAction Action, string? SaveDirectory);

public sealed class MainRecordingPreferences(IArtifactStore store, SharingService sharing)
{
    public const string ActionSetting = "recording.afterRecordingAction";
    public Task<RecordingPreferences> Load() => store.ExecuteAsync(s =>
    {
        var value = s.GetSetting(ActionSetting);
        var action = Enum.TryParse<AfterRecordingAction>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed : AfterRecordingAction.ShowResult;
        return Task.FromResult(new RecordingPreferences(action, s.GetSetting(SharingService.AutoSaveDirectorySetting)));
    });
    public async Task SetAction(AfterRecordingAction action)
    {
        if (!Enum.IsDefined(action)) throw new ArgumentOutOfRangeException(nameof(action));
        if (action is AfterRecordingAction.AutoSave or AfterRecordingAction.AutoCopyAndSave)
        {
            var current = await Load().ConfigureAwait(false);
            if (current.SaveDirectory is null || !Directory.Exists(current.SaveDirectory))
                throw new InvalidOperationException("Chọn thư mục lưu trước khi bật lưu tự động.");
            await sharing.ConfigureAutoSaveDirectoryAsync(current.SaveDirectory).ConfigureAwait(false);
        }
        await store.ExecuteAsync(s => { s.SetSetting(ActionSetting, action.ToString()); return Task.FromResult(true); }).ConfigureAwait(false);
    }
    public Task SetDirectory(string path) => sharing.ConfigureAutoSaveDirectoryAsync(path);
}

public sealed record MainIntegration(MainRecordingPreferences Preferences, IArtifactStore Store,
    Func<RecordingArtifact, AfterRecordingAction, Task<AfterRecordingResult>> AfterRecording,
    Func<RecordingArtifact, Task<IDisposable>> AcquirePreviewLease, Action<string> OpenFile,
    Func<string?>? ChooseFolder = null);

/// <summary>Both user Stop and automatic/quota Stop can deliver the same Ready artifact.</summary>
public sealed class RecordingCompletionGate
{
    private readonly Dictionary<string, Task> completions = new(StringComparer.Ordinal);
    private readonly object gate = new();
    public Task Run(RecordingArtifact artifact, Func<RecordingArtifact, Task> complete)
    {
        lock (gate)
        {
            if (completions.TryGetValue(artifact.Id, out var current)) return current;
            // Yield before invoking user code, so reentrant delivery already sees the registered task.
            var pending = RunAsync();
            completions.Add(artifact.Id, pending);
            return pending;
        }
        async Task RunAsync() { await Task.Yield(); await complete(artifact); }
    }
}
