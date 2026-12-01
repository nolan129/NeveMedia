using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services;

internal static class ShellInputBindings
{
    // Returning false from the gesture (rather than CanExecute) leaves text editing keys untouched.
    private sealed class PlayerGesture(Key key, ModifierKeys modifiers) : KeyGesture(Key.None)
    {
        public bool MatchesKey(Key candidate, ModifierKeys candidateModifiers) => key == candidate && modifiers == candidateModifiers;
        public override bool Matches(object targetElement, InputEventArgs inputEventArgs) =>
            inputEventArgs is KeyEventArgs e && MatchesKey(e.Key, Keyboard.Modifiers) &&
            (modifiers != ModifierKeys.None || (!IsTextInput(Keyboard.FocusedElement as DependencyObject) && !IsTextInput(e.OriginalSource as DependencyObject)));
    }
    internal static bool IsTextInput(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is TextBoxBase or PasswordBox || element is ComboBox { IsEditable: true }) return true;
            element = LogicalTreeHelper.GetParent(element) ?? (element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : null);
        }
        return false;
    }
    public static void Install(Window window, MainViewModel model)
    {
        var p = model.Playback;
        void Bind(Key key, ICommand command, ModifierKeys modifiers = ModifierKeys.None) =>
            window.InputBindings.Add(new KeyBinding(command, new PlayerGesture(key, modifiers)));
        Bind(Key.O, p.OpenCommand, ModifierKeys.Control);
        Bind(Key.W, p.CloseFileCommand, ModifierKeys.Control);
        Bind(Key.OemComma, model.OpenSettingsCommand, ModifierKeys.Control);
        Bind(Key.L, model.ToggleLiveCommand, ModifierKeys.Control | ModifierKeys.Alt);
        Bind(Key.Space, p.PlayPauseCommand); Bind(Key.Left, p.SeekBackwardCommand); Bind(Key.Right, p.SeekForwardCommand);
        Bind(Key.Up, p.VolumeUpCommand); Bind(Key.Down, p.VolumeDownCommand); Bind(Key.M, p.ToggleMuteCommand);
        Bind(Key.OemComma, p.PreviousFrameCommand); Bind(Key.OemPeriod, p.NextFrameCommand);
        Bind(Key.F, p.FullscreenCommand); Bind(Key.Enter, p.FullscreenCommand);
        Bind(Key.Escape, new AsyncCommand(p.ExitFullscreen, p.Fail, () => p.Snapshot.Fullscreen));
    }
    // HwndHost has its own accelerator path; forward the same bindings when the video HWND has focus.
    public static bool Execute(Window window, Key key, ModifierKeys modifiers)
    {
        if (modifiers == ModifierKeys.None && IsTextInput(Keyboard.FocusedElement as DependencyObject)) return false;
        var binding = window.InputBindings.OfType<KeyBinding>().FirstOrDefault(b =>
            b.Gesture is PlayerGesture gesture && gesture.MatchesKey(key, modifiers));
        if (binding?.Command?.CanExecute(binding.CommandParameter) != true) return false;
        binding.Command.Execute(binding.CommandParameter); return true;
    }
}
