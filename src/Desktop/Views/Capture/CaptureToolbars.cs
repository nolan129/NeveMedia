using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Views.Capture;

internal static class CaptureChrome
{
    internal static readonly Brush Panel = new SolidColorBrush(Color.FromRgb(31, 34, 40));
    internal static readonly Brush Selected = new SolidColorBrush(Color.FromRgb(62, 72, 90));
    internal static Button Button(string tooltip, object content, Action click)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center); border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Selected)); template.Triggers.Add(hover);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.35)); template.Triggers.Add(disabled);
        var button = new Button { Content = content, ToolTip = tooltip, Width = 32, Height = 34, Margin = new(1), Background = Brushes.Transparent,
            Foreground = Brushes.White, Template = template, Focusable = false };
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        ToolTipService.SetShowOnDisabled(button, true); button.Click += (_, _) => click(); return button;
    }
    internal static Path Icon(string path, Brush? color = null) => new()
    { Data = Geometry.Parse(path), Stroke = color ?? Brushes.White, StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 19, Height = 19, Stretch = Stretch.Uniform };
    internal static Border Frame(UIElement content) => new() { Background = Panel, CornerRadius = new(9), Padding = new(6), Child = content,
        BorderBrush = new SolidColorBrush(Color.FromRgb(67, 72, 82)), BorderThickness = new(1) };
}

internal sealed class CaptureModeToolbar : Border
{
    private readonly Dictionary<CaptureMode, Button> buttons = [];
    internal event Action<CaptureMode>? ModeChanged;
    internal event Action<double, double>? Moved;
    internal event Action? AllScreens;
    internal CaptureModeToolbar(bool severalScreens = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var handle = new Thumb { Width = 22, Height = 34, Cursor = System.Windows.Input.Cursors.SizeAll, ToolTip = "Kéo thanh chế độ" };
        var handleTemplate = new ControlTemplate(typeof(Thumb)); var dots = new FrameworkElementFactory(typeof(TextBlock));
        dots.SetValue(TextBlock.TextProperty, "⋮⋮"); dots.SetValue(TextBlock.ForegroundProperty, Brushes.Gray); dots.SetValue(TextBlock.FontSizeProperty, 19.0);
        dots.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center); handleTemplate.VisualTree = dots; handle.Template = handleTemplate;
        handle.DragDelta += (_, e) => Moved?.Invoke(e.HorizontalChange, e.VerticalChange); row.Children.Add(handle);
        foreach (var (mode, label) in new[] { (CaptureMode.Screenshot, "Chụp màn hình"), (CaptureMode.Scrolling, "Chụp cuộn"), (CaptureMode.Recording, "Quay màn hình"), (CaptureMode.Ocr, "Ảnh thành văn bản") })
        {
            var text = new TextBlock { Text = label, FontSize = 13, Margin = new(10, 0, 10, 0) };
            var button = CaptureChrome.Button(label, text, () => ModeChanged?.Invoke(mode)); button.Width = double.NaN;
            buttons[mode] = button; row.Children.Add(button);
        }
        if (severalScreens)
        {
            // An action, not a mode: it selects everything for whichever mode is on.
            row.Children.Add(new Border { Width = 1, Height = 22, Background = Brushes.DimGray, Margin = new(5, 7, 5, 7) });
            var all = CaptureChrome.Button("Chọn tất cả màn hình (Ctrl+A)", new TextBlock { Text = "Tất cả màn hình", FontSize = 13, Foreground = Brushes.White, Margin = new(10, 0, 10, 0) },
                () => AllScreens?.Invoke());
            all.Width = double.NaN; row.Children.Add(all);
        }
        Child = CaptureChrome.Frame(row); SetMode(CaptureMode.Screenshot);
    }
    internal void SetMode(CaptureMode mode)
    {
        foreach (var (value, button) in buttons)
        {
            button.Background = value == mode ? Brushes.White : Brushes.Transparent;
            ((TextBlock)button.Content).Foreground = value == mode ? Brushes.Black : Brushes.White;
        }
    }
}

internal sealed class CaptureAnnotationToolbar : Border
{
    private readonly WrapPanel options = new() { Orientation = Orientation.Horizontal, Margin = new(0, 5, 0, 0) };
    private readonly Dictionary<AnnotationTool, Button> buttons = [];
    private readonly Button undo;
    private AnnotationStyle drawingStyle = new(0xFFFF4040, 3, 24, 12);
    private AnnotationStyle normalStyle = new();
    private AnnotationStyle highlighterStyle = new(0xFFFFD542, 20, 24, 12);
    public AnnotationTool Tool { get; private set; }
    public AnnotationStyle DrawingStyle => drawingStyle;
    internal event Action? ToolChanged;
    internal event Action? OptionsChanged;
    internal event Action? Undo;
    internal event Action? Save;
    internal event Action? Cancel;
    internal event Action? Copy;
    internal event Action<string>? ActionRequested;
    private Button? watermark;
    internal void SetWatermark(bool enabled) { if (watermark is not null) watermark.Background = enabled ? CaptureChrome.Selected : Brushes.Transparent; }
    internal int ToolButtonCount => buttons.Count;
    internal int UpcomingButtonCount { get; }
    internal CaptureAnnotationToolbar()
    {
        var row = new WrapPanel();
        Add(AnnotationTool.Rectangle, "Hình chữ nhật", "M2,3 H18 V17 H2 Z");
        Add(AnnotationTool.Oval, "Oval", "M2,10 A8,7 0 1 0 18,10 A8,7 0 1 0 2,10");
        Add(AnnotationTool.Line, "Đường thẳng", "M3,17 L17,3");
        Add(AnnotationTool.Arrow, "Mũi tên", "M3,17 L17,3 M7,3 H17 V13");
        Add(AnnotationTool.Freehand, "Vẽ tay", "M1,15 C6,2 7,3 8,10 S14,18 19,5");
        Add(AnnotationTool.Text, "Chữ", "M2,3 H18 M10,3 V18 M6,18 H14");
        Add(AnnotationTool.NumberTag, "Tag đánh số", "M2,10 A8,8 0 1 0 18,10 A8,8 0 1 0 2,10 M8,7 L10,5 V15 M7,15 H13");
        Divider(); Add(AnnotationTool.Mosaic, "Làm mờ", "M2,2 H18 V18 H2 Z M7,2 V18 M13,2 V18 M2,7 H18 M2,13 H18");
        Add(AnnotationTool.Highlighter, "Bút dạ quang", "M2,18 H15 M5,13 L14,2 L18,6 L9,17 Z");
        foreach (var (label, path) in new[] {
            ("Watermark", "M1,4 L5,17 L10,6 L15,17 L19,4"),
            ("Ghim lên màn hình", "M5,2 H15 M7,2 V8 L3,12 H17 L13,8 V2 M10,12 V19"),
            ("Dịch", "M1,4 H11 M6,1 V4 M3,4 Q5,11 12,13 M9,4 Q8,11 1,13 M11,19 L15,9 L19,19 M13,15 H17"),
            ("Ảnh thành văn bản", "M1,7 V1 H7 M13,1 H19 V7 M19,13 V19 H13 M7,19 H1 V13 M6,6 H14 M10,6 V14"),
            ("Đọc mã QR", "M1,1 H7 V7 H1 Z M13,1 H19 V7 H13 Z M1,13 H7 V19 H1 Z M13,13 H16 V19 H19 V15"),
            ("Chụp cuộn", "M3,1 H17 V19 H3 Z M10,5 V15 M7,12 L10,15 L13,12") })
        {
            var button = CaptureChrome.Button(label == "Watermark" ? "Watermark — chữ lặp chéo" : label, CaptureChrome.Icon(path), () => ActionRequested?.Invoke(label));
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            row.Children.Add(button); if (label == "Watermark") watermark = button;
        }
        Divider();
        undo = CaptureChrome.Button("Hoàn tác (Ctrl+Z)", CaptureChrome.Icon("M8,3 L2,8 L8,13 M2,8 H12 Q19,8 18,17"), () => Undo?.Invoke()); row.Children.Add(undo);
        row.Children.Add(CaptureChrome.Button("Tải về", CaptureChrome.Icon("M10,1 V14 M5,9 L10,14 L15,9 M2,14 V19 H18 V14"), () => Save?.Invoke()));
        row.Children.Add(CaptureChrome.Button("Hủy (Esc)", CaptureChrome.Icon("M3,3 L17,17 M17,3 L3,17", Brushes.OrangeRed), () => Cancel?.Invoke()));
        row.Children.Add(CaptureChrome.Button("Lưu vào clipboard (Enter)", CaptureChrome.Icon("M2,10 L8,16 L19,3", Brushes.LightGreen), () => Copy?.Invoke()));
        var column = new StackPanel(); column.Children.Add(row); column.Children.Add(options); Child = CaptureChrome.Frame(column);
        RefreshOptions(); SetCanUndo(false);
        void Add(AnnotationTool tool, string label, string path)
        {
            var button = CaptureChrome.Button(label, CaptureChrome.Icon(path), () => Select(Tool == tool ? AnnotationTool.None : tool));
            buttons[tool] = button; row.Children.Add(button);
        }
        void Divider() => row.Children.Add(new Border { Width = 1, Height = 22, Background = Brushes.DimGray, Margin = new(5, 7, 5, 7) });
    }
    internal void SetCanUndo(bool value) => undo.IsEnabled = value;
    internal void Select(AnnotationTool tool)
    {
        if (Tool == AnnotationTool.Highlighter) highlighterStyle = drawingStyle; else normalStyle = drawingStyle;
        drawingStyle = tool == AnnotationTool.Highlighter ? highlighterStyle : normalStyle;
        Tool = tool; foreach (var (value, button) in buttons) button.Background = value == tool ? CaptureChrome.Selected : Brushes.Transparent;
        RefreshOptions(); ToolChanged?.Invoke();
    }
    private void RefreshOptions()
    {
        options.Children.Clear(); options.Visibility = Tool == AnnotationTool.None ? Visibility.Collapsed : Visibility.Visible;
        if (Tool == AnnotationTool.None) return;
        if (Tool != AnnotationTool.Mosaic)
        {
            foreach (uint color in new uint[] { 0xFFFF4040, 0xFFFFD542, 0xFF4DDA77, 0xFF3B82F6, 0xFFFFFFFF, 0xFF000000 })
            {
                var swatch = new Ellipse { Width = 15, Height = 15, Stroke = Brushes.Gray, StrokeThickness = 1,
                    Fill = new SolidColorBrush(Color.FromArgb(255, (byte)(color >> 16), (byte)(color >> 8), (byte)color)) };
                var button = CaptureChrome.Button($"Màu #{color & 0xFFFFFF:X6}", swatch, () => { drawingStyle = drawingStyle with { Argb = color }; RefreshOptions(); OptionsChanged?.Invoke(); });
                if (color == drawingStyle.Argb) button.Background = CaptureChrome.Selected; options.Children.Add(button);
            }
        }
        var values = Tool switch { AnnotationTool.Highlighter => new[] { 12, 20, 32 }, AnnotationTool.Text or AnnotationTool.NumberTag => new[] { 16, 24, 36 }, AnnotationTool.Mosaic => new[] { 8, 12, 20 }, _ => new[] { 2, 4, 6 } };
        foreach (int size in values)
        {
            var button = CaptureChrome.Button(Tool == AnnotationTool.Mosaic ? "Cỡ cọ" : Tool is AnnotationTool.Text or AnnotationTool.NumberTag ? "Cỡ chữ" : "Cỡ nét",
                new TextBlock { Text = size.ToString(), Foreground = Brushes.White }, () =>
                {
                    drawingStyle = Tool switch { AnnotationTool.Text or AnnotationTool.NumberTag => drawingStyle with { FontSize = size },
                        AnnotationTool.Mosaic => drawingStyle with { MosaicSize = size, Width = size }, _ => drawingStyle with { Width = size } };
                    RefreshOptions(); OptionsChanged?.Invoke();
                });
            double selected = Tool switch { AnnotationTool.Text or AnnotationTool.NumberTag => drawingStyle.FontSize, AnnotationTool.Mosaic => drawingStyle.MosaicSize, _ => drawingStyle.Width };
            if (selected == size) button.Background = CaptureChrome.Selected; options.Children.Add(button);
        }
    }
}
