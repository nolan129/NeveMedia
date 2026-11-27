using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

// Attached only to the model TabItem; other settings tabs retain their existing behavior.
public static class AiModelsNavigation
{
    public static readonly DependencyProperty ShellProperty = DependencyProperty.RegisterAttached("Shell", typeof(MainViewModel), typeof(AiModelsNavigation), new PropertyMetadata(null, Changed));
    public static void SetShell(DependencyObject target, MainViewModel value) => target.SetValue(ShellProperty, value);
    public static MainViewModel GetShell(DependencyObject target) => (MainViewModel)target.GetValue(ShellProperty);
    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TabItem item) return;
        void Select(MainViewModel shell)
        {
            if (ReferenceEquals(shell, GetShell(item))) { item.IsSelected = true; SubtitleGateway.For(shell).ModelsRequested = false; }
        }
        item.Loaded += (_, _) =>
        {
            SubtitleGateway.ModelSettingsRequested += Select;
            if (GetShell(item) is { } shell && SubtitleGateway.For(shell).ModelsRequested) Select(shell);
        };
        item.Unloaded += (_, _) => SubtitleGateway.ModelSettingsRequested -= Select;
    }
}
