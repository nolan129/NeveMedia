using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NeveMedia.Desktop.ViewModels.Capture;

namespace NeveMedia.Desktop.Views.Capture;

public partial class RecordingEditWindow : Wpf.Ui.Controls.FluentWindow
{
    public RecordingEditViewModel Model { get; }
    private bool closingWhenIdle;
    public RecordingEditWindow(RecordingEditViewModel model)
    {
        InitializeComponent(); DataContext = Model = model;
        Loaded += async (_, _) =>
        {
            Topmost = true;
            if (model.Artifact is { IsSimulated: false }) await model.Playback.Attach(Video.Child);
            await model.Enter(); UpdateRange();
            // Raise above other apps on opening; subsequent use follows normal owned-window behavior.
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => Topmost = false));
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && e.OriginalSource is not TextBox) { e.Handled = true; Close(); } };
        Timeline.SizeChanged += (_, _) => UpdateRange();
        model.PropertyChanged += Changed;
        Closing += (_, e) => { if (model.IsBusy) { e.Cancel = true; closingWhenIdle = true; model.CancelCommand.Execute(null); } };
        Closed += (_, _) => { model.PropertyChanged -= Changed; model.Dispose(); };
        Video.BeforeDestroy += model.Playback.Dispose;
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Model.StartUs) or nameof(Model.EndUs)) UpdateRange();
        if (e.PropertyName == nameof(Model.IsBusy) && !Model.IsBusy && closingWhenIdle) Dispatcher.BeginInvoke(Close);
    }
    private double Span => Math.Max(1, Timeline.ActualWidth - 12);
    private void UpdateRange()
    {
        double left = Span * Model.StartUs / Model.DurationUs, right = Span * Model.EndUs / Model.DurationUs;
        Canvas.SetLeft(StartHandle, left); Canvas.SetLeft(EndHandle, right);
        Canvas.SetLeft(SelectedRange, left); SelectedRange.Width = Math.Max(0, right - left);
    }
    private void StartDrag(object sender, DragDeltaEventArgs e) { Model.StartUs += (long)(e.HorizontalChange / Span * Model.DurationUs); Model.Playback.PositionUs = Model.StartUs; }
    private void EndDrag(object sender, DragDeltaEventArgs e) { Model.EndUs += (long)(e.HorizontalChange / Span * Model.DurationUs); Model.Playback.PositionUs = Model.EndUs; }
    private void StartKey(object sender, KeyEventArgs e) { if (Step(e) is { } delta) { Model.StartUs += delta; e.Handled = true; } }
    private void EndKey(object sender, KeyEventArgs e) { if (Step(e) is { } delta) { Model.EndUs += delta; e.Handled = true; } }
    private static long? Step(KeyEventArgs e) => e.Key switch { Key.Left => -33_333, Key.Right => 33_333, _ => null };
    private void Seek(object sender, MouseButtonEventArgs e) => Model.Playback.PositionUs = (long)Playhead.Value;
    private void SeekKey(object sender, KeyEventArgs e) => Model.Playback.PositionUs = (long)Playhead.Value;
}
