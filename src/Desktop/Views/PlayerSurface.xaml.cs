using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Services.Player;

namespace NeveMedia.Desktop.Views;

public partial class PlayerSurface : UserControl
{
    private PlayerPlaybackViewModel? model;
    private Window? fullscreen, owner;
    private readonly DispatcherTimer hideControls = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool moving;
    private bool ownerAllowedDrop;
    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(nameof(SourcePath), typeof(string), typeof(PlayerSurface), new PropertyMetadata(null, SourceChanged));
    public string? SourcePath { get => (string?)GetValue(SourcePathProperty); set => SetValue(SourcePathProperty, value); }
    public bool PreviewMode { get; set; }
    public bool UseOwnerFullscreen { get; set; }
    public PlayerSurface()
    {
        InitializeComponent();
        SpeedMenu.Closed += (_, _) => RevealControls();
        PreviewKeyDown += MarkKey;
        Loaded += OnLoaded; Unloaded += OnUnloaded;
        Video.Loaded += async (_, _) => { if (model is not null && (!PreviewMode || SourcePath is not null)) await model.Attach(Video.Child); };
        Video.BeforeDestroy += () => model?.Dispose();
        Video.EscapePressed += ExitFullscreen;
        Video.KeyPressed += (key, modifiers) => UseOwnerFullscreen && owner is not null && Services.ShellInputBindings.Execute(owner, key, modifiers);
        Video.DoubleClicked += () => { if (model?.FullscreenCommand.CanExecute(null) == true) model.FullscreenCommand.Execute(null); };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && e.GetPosition(Surface).Y < Transport.TranslatePoint(new Point(), Surface).Y && model?.FullscreenCommand.CanExecute(null) == true)
            { model.FullscreenCommand.Execute(null); e.Handled = true; }
        };
        Video.SelectionMarkPressed += markIn =>
        {
            if (PreviewMode || model is null) return;
            (markIn ? model.MarkInCommand : model.MarkOutCommand).Execute(null);
        };
        Video.PointerMoved += RevealControls;
        PreviewMouseMove += (_, _) => RevealControls();
        PreviewKeyDown += (_, e) => { RevealControls(); if (e.Key == Key.Escape) { ExitFullscreen(); e.Handled = true; } };
        hideControls.Tick += (_, _) => { if (fullscreen is not null && !Transport.IsMouseOver && !Transport.IsKeyboardFocusWithin && !SpeedMenu.IsOpen) Transport.Visibility = Visibility.Collapsed; hideControls.Stop(); };
    }
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (moving || model is not null || DataContext is not PlayerPlaybackViewModel value) return;
        model = value; model.PropertyChanged += ModelChanged;
        EditorTransport.Visibility = PreviewMode ? Visibility.Collapsed : Visibility.Visible;
        owner = Window.GetWindow(this);
        if (owner is not null && !PreviewMode) { ownerAllowedDrop = owner.AllowDrop; owner.AddHandler(DragDrop.DropEvent, new DragEventHandler(FileDropped), true); owner.AllowDrop = true; }
        if (SourcePath is not null) await OpenSource();
        if (Video.Child != 0 && (!PreviewMode || SourcePath is not null)) await model.Attach(Video.Child);
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (moving) return;
        CloseFullscreen(); hideControls.Stop();
        if (owner is not null && !PreviewMode) { owner.RemoveHandler(DragDrop.DropEvent, new DragEventHandler(FileDropped)); owner.AllowDrop = ownerAllowedDrop; }
        if (model is not null) { model.PropertyChanged -= ModelChanged; model.Dispose(); model = null; }
    }
    private static async void SourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) { var view = (PlayerSurface)d; if (view.model is not null) await view.OpenSource(); }
    private async Task OpenSource()
    {
        if (model is null) return;
        try { if (SourcePath is not null) { await model.Open(SourcePath, false); if (Video.Child != 0) await model.Attach(Video.Child); } else model.Dispose(); }
        catch (Exception error) { model.Fail(error); }
    }
    private async void FileDropped(object sender, DragEventArgs e)
    {
        // A result preview must only play the finalized artifact supplied by its owner.
        if (PreviewMode || DataContext is not PlayerPlaybackViewModel value) return;
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths)
            { e.Handled = true; await value.Open(paths[0]); }
        }
        catch (Exception error) { value.Fail(error); }
    }
    private bool seeking;
    private void OpenSpeedMenu(object sender, RoutedEventArgs e)
    {
        SpeedMenu.PlacementTarget = SpeedButton;
        SpeedMenu.IsOpen = true;
    }
    private void VolumeWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not PlayerPlaybackViewModel value || e.Delta == 0) return;
        var command = e.Delta > 0 ? value.VolumeUpCommand : value.VolumeDownCommand;
        if (command.CanExecute(null)) { command.Execute(null); e.Handled = true; }
    }
    private void MarkKey(object sender, KeyEventArgs e)
    {
        if (PreviewMode || model is null || e.OriginalSource is TextBox || Keyboard.Modifiers != ModifierKeys.None) return;
        var command = e.Key == Key.I ? model.MarkInCommand : e.Key == Key.O ? model.MarkOutCommand : null;
        if (command?.CanExecute(null) == true) { command.Execute(null); e.Handled = true; }
    }
    private void BeginSeek(Slider slider)
    {
        if (seeking) return;
        seeking = true; double position = slider.Value;
        BindingOperations.ClearBinding(slider, Slider.ValueProperty); slider.Value = position;
    }
    private void EndSeek(Slider slider)
    {
        if (!seeking) return;
        seeking = false;
        if (model is not null) model.PositionUs = (long)slider.Value;
        slider.SetBinding(Slider.ValueProperty, new Binding(nameof(PlayerPlaybackViewModel.PositionUs)) { Mode = BindingMode.OneWay });
    }
    private void SeekStarted(object sender, MouseButtonEventArgs e) { if (sender is Slider slider) BeginSeek(slider); }
    private void SeekReleased(object sender, MouseButtonEventArgs e) { if (sender is Slider slider) EndSeek(slider); }
    private void SeekCaptureLost(object sender, MouseEventArgs e) { if (sender is Slider slider) EndSeek(slider); }
    private void SeekKeyStarted(object sender, KeyEventArgs e) { if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown && sender is Slider slider) BeginSeek(slider); }
    private void SeekKeyReleased(object sender, KeyEventArgs e) { if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown && sender is Slider slider) EndSeek(slider); }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (UseOwnerFullscreen || e.PropertyName != nameof(PlayerPlaybackViewModel.Snapshot) || model is null) return;
        if (model.Snapshot.Fullscreen && fullscreen is null) EnterFullscreen();
        else if (!model.Snapshot.Fullscreen && fullscreen is not null) CloseFullscreen();
    }
    private void EnterFullscreen()
    {
        moving = true;
        try
        {
            Content = null;
            fullscreen = new Window { Owner = owner, Title = model?.Title, Background = System.Windows.Media.Brushes.Black,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = Surface, DataContext = model };
            fullscreen.PreviewKeyDown += (_, e) => { RevealControls(); if (e.Key == Key.Escape) { ExitFullscreen(); e.Handled = true; } };
            fullscreen.PreviewKeyDown += MarkKey;
            fullscreen.MouseMove += (_, _) => RevealControls();
            if (!PreviewMode) { fullscreen.AllowDrop = true; fullscreen.AddHandler(DragDrop.DropEvent, new DragEventHandler(FileDropped), true); }
            fullscreen.Closing += (_, _) => RestoreSurface();
            fullscreen.Show(); FullscreenPlacement.CoverOwnerMonitor(fullscreen, owner); RevealControls();
        }
        catch (Exception error) { CloseFullscreen(); model?.Fail(error); ExitFullscreen(); }
        finally { moving = false; }
    }
    private async void ExitFullscreen() { if (model is not null) { try { await model.ExitFullscreen(); } catch (Exception error) { model.Fail(error); } } }
    private void CloseFullscreen() { if (fullscreen is not null) fullscreen.Close(); }
    private void RestoreSurface()
    {
        moving = true;
        try { if (fullscreen is not null) fullscreen.Content = null; fullscreen = null; Content = Surface; Transport.Visibility = Visibility.Visible; hideControls.Stop(); ExitFullscreen(); }
        finally { moving = false; }
    }
    private void RevealControls() { if (fullscreen is null) return; Transport.Visibility = Visibility.Visible; hideControls.Stop(); hideControls.Start(); }
}
