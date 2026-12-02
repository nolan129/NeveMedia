using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views.Capture;

/// <summary>Shared configuration only; no camera preview HWND or capture device is opened by the UI.</summary>
public sealed class CameraOptionsView : UserControl
{
    public CameraOptionsView()
    {
        var body = new StackPanel { Margin = new(0, 10, 0, 4), MaxWidth = 400 };
        body.SetBinding(IsEnabledProperty, new Binding("Shell.CanConfigure"));
        var row = new DockPanel();
        var toggle = new Wpf.Ui.Controls.ToggleSwitch { OnContent = "", OffContent = "" };
        SetAutomationName(toggle, "Camera"); DockPanel.SetDock(toggle, Dock.Right);
        Bind(toggle, ToggleButton.IsCheckedProperty, nameof(RecordViewModel.CameraEnabled), true);
        Bind(toggle, IsEnabledProperty, nameof(RecordViewModel.CanUseCamera));
        row.Children.Add(toggle);
        var refresh = new Wpf.Ui.Controls.Button { Content = "↻", ToolTip = "Làm mới thiết bị camera", Padding = new(7, 2, 7, 2), Margin = new(6, 0, 8, 0), MinHeight = 26 };
        SetAutomationName(refresh, "Làm mới thiết bị camera"); DockPanel.SetDock(refresh, Dock.Right);
        Bind(refresh, Button.CommandProperty, nameof(RecordViewModel.RefreshSourcesCommand)); row.Children.Add(refresh);
        row.Children.Add(new TextBlock { Text = "Camera", VerticalAlignment = VerticalAlignment.Center }); body.Children.Add(row);
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.72, Margin = new(0, 5, 0, 8) };
        Bind(hint, TextBlock.TextProperty, nameof(RecordViewModel.CameraHint)); body.Children.Add(hint);
        var choices = new StackPanel(); Bind(choices, IsEnabledProperty, nameof(RecordViewModel.CanUseCamera));
        var device = new ComboBox { DisplayMemberPath = "Label", SelectedValuePath = "Id", Margin = new(0, 0, 0, 8), MinWidth = 200 };
        SetAutomationName(device, "Thiết bị camera"); Bind(device, ItemsControl.ItemsSourceProperty, nameof(RecordViewModel.CameraDevices));
        Bind(device, Selector.SelectedValueProperty, nameof(RecordViewModel.CameraDeviceId), true); choices.Children.Add(device);
        var layout = new Grid(); layout.ColumnDefinitions.Add(new()); layout.ColumnDefinitions.Add(new());
        layout.Children.Add(Choice("Góc camera", nameof(RecordViewModel.CameraCorners), nameof(RecordViewModel.CameraCornerIndex), 0));
        layout.Children.Add(Choice("Kích thước camera", nameof(RecordViewModel.CameraSizes), nameof(RecordViewModel.CameraSizeIndex), 1));
        choices.Children.Add(layout); body.Children.Add(choices); Content = body;
    }
    private static FrameworkElement Choice(string label, string items, string selected, int column)
    {
        var box = new StackPanel { Margin = column == 0 ? new(0, 0, 8, 0) : new(0) };
        box.Children.Add(new TextBlock { Text = label, FontSize = 11, Opacity = 0.72, Margin = new(0, 0, 0, 4) });
        var combo = new ComboBox(); SetAutomationName(combo, label);
        Bind(combo, ItemsControl.ItemsSourceProperty, items); Bind(combo, Selector.SelectedIndexProperty, selected, true);
        box.Children.Add(combo); Grid.SetColumn(box, column); return box;
    }
    private static void Bind(FrameworkElement element, DependencyProperty property, string path, bool twoWay = false) =>
        element.SetBinding(property, new Binding(path) { Mode = twoWay ? BindingMode.TwoWay : BindingMode.OneWay });
    private static void SetAutomationName(DependencyObject element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);
}
