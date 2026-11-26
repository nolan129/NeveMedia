using System.Windows;
using System.Windows.Input;

namespace PoC4_UI.ViewModels;

public sealed class FloatingRecorderViewModel : ObservableObject
{
    private bool paused;
    public FloatingRecorderViewModel(Action close, Action stop, Action showMain)
    {
        PauseCommand = new RelayCommand(_ => { paused = !paused; Changed(nameof(PauseIcon)); Changed(nameof(PauseLabel)); });
        StopCommand = new RelayCommand(_ => stop());
        CancelCommand = new RelayCommand(_ => close());
        ShowMainCommand = new RelayCommand(_ => showMain());
    }
    public string PauseIcon => paused ? "Play24" : "Pause24";
    public string PauseLabel => (string)Application.Current.FindResource(paused ? "Resume" : "Pause");
    public ICommand PauseCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ShowMainCommand { get; }
}
