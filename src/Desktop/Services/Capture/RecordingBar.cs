using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using NeveMedia.Desktop.ViewModels;
using Wpf.Ui.Controls;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Size, screen and content shared by the two bars shown while recording. All sizes are DIPs.</summary>
internal static class RecordingBar
{
    internal const double RegionWidth = 312, FloatingWidth = 340, Margin = 12, GripWidth = 26, ButtonSize = 32;
    internal static double Height(MainViewModel? shell) => shell?.HasPlatformNotice == true ? 64 : 44;

    internal static PixelRect WorkArea(PixelRect source) =>
        Pixels(Forms.Screen.FromRectangle(new(source.X, source.Y, source.Width, source.Height)).WorkingArea);
    internal static PixelRect Pixels(System.Drawing.Rectangle r) => new(r.X, r.Y, r.Width, r.Height);

    internal static Border CreateRegionBar(MainViewModel shell, out FrameworkElement grip)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 42, HorizontalAlignment = HorizontalAlignment.Center };
        grip = new Border { Width = GripWidth, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Kéo để di chuyển",
            Child = new System.Windows.Controls.TextBlock { Text = "⋮⋮", FontSize = 17, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        row.Children.Add(grip);
        var time = new System.Windows.Controls.TextBlock { FontFamily = new("Consolas"), FontSize = 13, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 10, 0) };
        Bind(time, System.Windows.Controls.TextBlock.TextProperty, nameof(shell.CaptureDuration)); row.Children.Add(time);
        var meters = new StackPanel { Width = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        Bind(meters, UIElement.VisibilityProperty, nameof(shell.AudioMeterAvailable), new BooleanToVisibilityConverter());
        AddMeter(nameof(shell.SystemAudioLevel), nameof(shell.SystemAudioMeterLabel));
        AddMeter(nameof(shell.MicrophoneLevel), nameof(shell.MicrophoneMeterLabel));
        row.Children.Add(meters);
        var pauseIcon = Icon(SymbolRegular.Pause24);
        Bind(pauseIcon.Child, SymbolIcon.SymbolProperty, nameof(shell.PauseIcon));
        var pause = Button(pauseIcon, shell.PauseCommand);
        Bind(pause, FrameworkElement.ToolTipProperty, nameof(shell.PauseLabel)); Bind(pause, AutomationProperties.NameProperty, nameof(shell.PauseLabel));
        row.Children.Add(pause);
        var stop = Button(Icon(SymbolRegular.Stop24), shell.StopCommand);
        stop.Appearance = ControlAppearance.Danger; stop.ToolTip = "Dừng"; AutomationProperties.SetName(stop, "Dừng"); stop.Margin = new(6, 0, 6, 0);
        row.Children.Add(stop);
        var column = new StackPanel(); column.Children.Add(row);
        var warning = new System.Windows.Controls.TextBlock { Foreground = Brushes.Gold, FontSize = 11, Margin = new(10, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Bind(warning, System.Windows.Controls.TextBlock.TextProperty, nameof(shell.PlatformNotice)); Bind(warning, FrameworkElement.ToolTipProperty, nameof(shell.PlatformNotice));
        Bind(warning, UIElement.VisibilityProperty, nameof(shell.HasPlatformNotice), new BooleanToVisibilityConverter());
        column.Children.Add(warning);
        return new() { Background = new SolidColorBrush(Color.FromRgb(31, 34, 40)), CornerRadius = new(8), Child = column,
            BorderBrush = new SolidColorBrush(Color.FromRgb(67, 72, 82)), BorderThickness = new(1) };

        void Bind(DependencyObject target, DependencyProperty property, string path, IValueConverter? converter = null) =>
            BindingOperations.SetBinding(target, property, new Binding(path) { Source = shell, Mode = BindingMode.OneWay, Converter = converter });
        void AddMeter(string level, string label)
        {
            var bar = new ProgressBar { Maximum = 100, Height = 3, MinHeight = 3, Foreground = Brushes.LightGreen, Margin = new(0, 3, 0, 3) };
            Bind(bar, RangeBase.ValueProperty, level); Bind(bar, FrameworkElement.ToolTipProperty, label); Bind(bar, AutomationProperties.NameProperty, label);
            meters.Children.Add(bar);
        }
    }

    // A SymbolIcon set directly as a ContentControl's Content from code misses the inherited Foreground and renders
    // black; behind a Border it inherits normally. Measuring it early instead would clip the glyph (font not resolved yet).
    internal static Border Icon(SymbolRegular symbol, double size = 16) =>
        new() { Child = new SymbolIcon { Symbol = symbol, FontSize = size, Foreground = Brushes.White } };
    private static Wpf.Ui.Controls.Button Button(Border icon, ICommand command) => new()
    {
        Content = icon, Command = command, Width = ButtonSize, Height = ButtonSize, MinWidth = 0, MinHeight = 0, Padding = new(0),
        HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
}
