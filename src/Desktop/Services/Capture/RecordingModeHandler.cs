using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Services.Capture;

public sealed class RecordingModeHandler(MainViewModel shell) : ICaptureModeHandler
{
    public CaptureMode Mode => CaptureMode.Recording;
    public CaptureModePresentation Present(CaptureModeContext context)
    {
        var panel = CreatePanel(shell.Record, async () =>
        {
            try
            {
                var monitor = shell.Record.FindMonitor(context.Frame.Monitor.Device, context.Frame.Monitor.Bounds);
                if (monitor is null) { shell.Report("SourceMissing"); return; }
                var options = new CaptureRecordOptions(shell.Record.CaptureFormat);
                context.Close();
                // Let every frozen HWND leave the compositor before showing Countdown / starting the worker.
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await shell.StartRegionRecording(monitor, context.Region, options);
            }
            catch (Exception error) { shell.ReportError(error); }
        });
        return new(false, panel, Centered: true);
    }
    internal static FrameworkElement CreatePanel(RecordViewModel record, Action start)
    {
        var body = new StackPanel { Margin = new(22), MinWidth = 310 };
        var quay = new Wpf.Ui.Controls.Button { Content = "Quay", FontSize = 24, Padding = new(38, 12, 38, 12),
            Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
        quay.Click += (_, _) => { quay.IsEnabled = false; start(); };
        body.Children.Add(quay);
        var formats = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 18, 0, 18) };
        formats.Children.Add(new TextBlock { Text = "Định dạng:", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
        foreach (string format in new[] { "mp4", "gif" })
        {
            var radio = new RadioButton { Content = format.ToUpperInvariant(), GroupName = "record-format-" + body.GetHashCode(), IsChecked = record.CaptureFormat == format, Margin = new(0, 0, 14, 0) };
            radio.Checked += (_, _) => record.CaptureFormat = format; formats.Children.Add(radio);
        }
        body.Children.Add(formats);
        var switches = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        void Toggle(Wpf.Ui.Controls.SymbolRegular symbol, string property, string tip)
        {
            var item = new CheckBox { Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = symbol, FontSize = 16, Foreground = Brushes.White },
                ToolTip = tip, VerticalAlignment = VerticalAlignment.Center, Margin = new(5), MinWidth = 0 };
            System.Windows.Automation.AutomationProperties.SetName(item, tip);
            item.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(property) { Source = record, Mode = BindingMode.TwoWay });
            if (property is nameof(record.SystemAudio) or nameof(record.Microphone))
                item.Click += (_, _) => record.AudioModeIndex = 0;
            switches.Children.Add(item);
        }
        Toggle(Wpf.Ui.Controls.SymbolRegular.Speaker224, nameof(record.SystemAudio), "Loa");
        Toggle(Wpf.Ui.Controls.SymbolRegular.Mic24, nameof(record.Microphone), "Micro");
        var devices = new Wpf.Ui.Controls.Button { Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ChevronDown24, FontSize = 14 }, ToolTip = "Thiết bị micro", Padding = new(5, 4, 5, 4), MinHeight = 28, MinWidth = 28, Width = 28 };
        devices.Click += (_, _) =>
        {
            var choices = new ContextMenu { PlacementTarget = devices };
            foreach (var choice in record.MicrophoneChoices)
            {
                var item = new MenuItem { Header = choice.Label, IsCheckable = true, IsChecked = choice.Index == record.MicrophoneDeviceIndex };
                item.Click += (_, _) => record.MicrophoneDeviceIndex = choice.Index; choices.Items.Add(item);
            }
            choices.IsOpen = true;
        };
        switches.Children.Add(devices);
        Toggle(Wpf.Ui.Controls.SymbolRegular.CursorClick24, nameof(record.Cursor), "Hiệu ứng chuột");
        var mouse = new Wpf.Ui.Controls.Button { Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.ChevronDown24, FontSize = 14 }, ToolTip = "Tùy chọn con trỏ và hiệu ứng click", Padding = new(5, 4, 5, 4), MinHeight = 28, MinWidth = 28, Width = 28 };
        var menu = new ContextMenu();
        foreach (var (label, property) in new[] { ("Hiện con trỏ", nameof(record.Cursor)), ("Hiệu ứng click", nameof(record.ClickEffect)) })
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.SetBinding(MenuItem.IsCheckedProperty, new Binding(property) { Source = record, Mode = BindingMode.TwoWay });
            if (property == nameof(record.ClickEffect)) item.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(record.CanUseClickEffect)) { Source = record });
            menu.Items.Add(item);
        }
        mouse.Click += (_, _) => { menu.PlacementTarget = mouse; menu.IsOpen = true; }; switches.Children.Add(mouse);
        body.Children.Add(switches);
        body.Children.Add(new Views.Capture.CameraOptionsView { DataContext = record });
        var border = new Border { Child = body, CornerRadius = new(12), Background = new SolidColorBrush(Color.FromRgb(31, 34, 40)) };
        TextBlock.SetForeground(border, Brushes.White); return border;
    }
}
