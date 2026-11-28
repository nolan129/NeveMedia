using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public static class LiveTranslationNavigation
{
    public static readonly DependencyProperty ShellProperty = DependencyProperty.RegisterAttached("Shell", typeof(MainViewModel),
        typeof(LiveTranslationNavigation), new PropertyMetadata(null, Changed));
    public static void SetShell(DependencyObject target, MainViewModel value) => target.SetValue(ShellProperty, value);
    public static MainViewModel GetShell(DependencyObject target) => (MainViewModel)target.GetValue(ShellProperty);
    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TabItem item) return;
        void Select(MainViewModel shell)
        {
            if (!ReferenceEquals(shell, GetShell(item))) return;
            item.IsSelected = true; SubtitleGateway.For(shell).TranslationRequested = false;
        }
        item.Loaded += (_, _) =>
        {
            SubtitleGateway.TranslationSettingsRequested += Select;
            if (GetShell(item) is { } shell && SubtitleGateway.For(shell).TranslationRequested) Select(shell);
        };
        item.Unloaded += (_, _) => SubtitleGateway.TranslationSettingsRequested -= Select;
    }
}
