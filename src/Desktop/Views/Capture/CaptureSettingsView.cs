using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.ViewModels.Capture;

namespace NeveMedia.Desktop.Views.Capture;

/// <summary>Embeddable settings tab. Set DataContext to CaptureGateway.For(shell)?.Settings.</summary>
public sealed class CaptureSettingsView : UserControl
{
    public CaptureSettingsView()
    {
        var panel = new StackPanel { MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(20) };
        panel.Children.Add(new TextBlock { Text = "Chụp màn hình", FontSize = 22, Margin = new(0, 0, 0, 16) });
        Label("Phím tắt mở bộ công cụ");
        var hotkey = new TextBox { IsReadOnly = true, MinWidth = 280, Padding = new(10), ToolTip = "Bấm vào đây rồi nhấn tổ hợp phím mới",
            Background = CaptureChrome.Panel, Foreground = Brushes.White, BorderBrush = Brushes.DimGray };
        System.Windows.Automation.AutomationProperties.SetName(hotkey, "Phím tắt mở bộ công cụ");
        hotkey.SetBinding(TextBox.TextProperty, new Binding(nameof(CaptureSettingsViewModel.HotkeyText)) { Mode = BindingMode.OneWay });
        hotkey.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { Keyboard.ClearFocus(); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            var modifiers = Keyboard.Modifiers;
            var gesture = new CaptureHotkey((modifiers.HasFlag(ModifierKeys.Control) ? CaptureModifiers.Ctrl : 0) |
                (modifiers.HasFlag(ModifierKeys.Alt) ? CaptureModifiers.Alt : 0) | (modifiers.HasFlag(ModifierKeys.Shift) ? CaptureModifiers.Shift : 0) |
                (modifiers.HasFlag(ModifierKeys.Windows) ? CaptureModifiers.Win : 0), (uint)KeyInterop.VirtualKeyFromKey(key));
            if (DataContext is CaptureSettingsViewModel vm) vm.RecordHotkey(gesture.ToString());
        };
        panel.Children.Add(hotkey);
        panel.Children.Add(new TextBlock { Text = "Bấm vào ô rồi nhấn tổ hợp phím. Esc để rời ô.", Margin = new(0, 5, 0, 0), Opacity = 0.7 });
        Label("Ngôn ngữ OCR");
        panel.Children.Add(Choice(nameof(CaptureSettingsViewModel.OcrLanguage), [("auto", "Tự động"), ("vi", "Tiếng Việt"), ("en", "English"), ("zh", "中文")]));
        Label("Thư mục lưu ảnh");
        var row = new DockPanel();
        var browse = new Button { Content = "…", Width = 40, Margin = new(8, 0, 0, 0), ToolTip = "Chọn thư mục lưu ảnh",
            Background = CaptureChrome.Panel, Foreground = Brushes.White, BorderBrush = Brushes.DimGray };
        browse.Click += (_, _) => (DataContext as CaptureSettingsViewModel)?.ChooseFolder(); DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
        var folder = new TextBox { MinWidth = 350, Padding = new(8), Background = CaptureChrome.Panel, Foreground = Brushes.White, BorderBrush = Brushes.DimGray };
        System.Windows.Automation.AutomationProperties.SetName(folder, "Thư mục lưu ảnh");
        folder.SetBinding(TextBox.TextProperty, new Binding(nameof(CaptureSettingsViewModel.SaveFolder)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        row.Children.Add(folder); panel.Children.Add(row);
        Label("Định dạng ảnh"); panel.Children.Add(Choice(nameof(CaptureSettingsViewModel.ImageFormat), [("png", "PNG"), ("jpg", "JPG")]));
        Label("Nội dung watermark");
        var watermark = new TextBox { MinWidth = 350, MaxLength = 160, Padding = new(8), Background = CaptureChrome.Panel, Foreground = Brushes.White, BorderBrush = Brushes.DimGray };
        System.Windows.Automation.AutomationProperties.SetName(watermark, "Nội dung watermark");
        watermark.SetBinding(TextBox.TextProperty, new Binding(nameof(CaptureSettingsViewModel.WatermarkText)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
        panel.Children.Add(watermark);
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
        error.SetBinding(TextBlock.TextProperty, nameof(CaptureSettingsViewModel.Error)); panel.Children.Add(error);
        Content = panel;
        void Label(string text) => panel.Children.Add(new TextBlock { Text = text, Margin = new(0, 16, 0, 8) });
    }
    private static ComboBox Choice(string property, (string Key, string Label)[] choices)
    {
        var box = new ComboBox { MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left, SelectedValuePath = "Tag",
            Background = CaptureChrome.Panel, Foreground = Brushes.White, BorderBrush = Brushes.DimGray };
        foreach (var (key, label) in choices) box.Items.Add(new ComboBoxItem { Tag = key, Content = label, Background = CaptureChrome.Panel, Foreground = Brushes.White });
        box.SetBinding(ComboBox.SelectedValueProperty, new Binding(property) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        return box;
    }
}
