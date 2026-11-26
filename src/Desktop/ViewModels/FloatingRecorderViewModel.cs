using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed class FloatingRecorderViewModel : ObservableObject, IDisposable
{
    public MainViewModel Shell { get; }
    public FloatingRecorderViewModel(MainViewModel shell)
    {
        Shell = shell;
        Shell.Record.PropertyChanged += SourceChanged;
    }
    public string AudioSources => UiText.Format("AudioSourcesFormat",
        UiText.Get(Shell.Record.SystemAudio ? "AudioSourceOn" : "AudioSourceOff"),
        UiText.Get(Shell.Record.Microphone ? "AudioSourceOn" : "AudioSourceOff"));
    private void SourceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RecordViewModel.SystemAudio) or nameof(RecordViewModel.Microphone)) Changed(nameof(AudioSources));
    }
    public void Dispose() => Shell.Record.PropertyChanged -= SourceChanged;
}
