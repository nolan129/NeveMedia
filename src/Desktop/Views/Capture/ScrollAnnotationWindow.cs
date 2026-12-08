using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Views.Capture;

/// <summary>Regular themed window; drawing coordinates and exported pixels always use the original resolution.</summary>
internal sealed class ScrollAnnotationWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly CaptureAnnotationToolbar toolbar = new();
    private readonly ScrollAnnotationCanvas canvas;
    private readonly ScrollViewer viewer;
    private readonly TextBlock status = new() { Foreground = Brushes.Gainsboro, Margin = new(4, 8, 4, 8) };
    private readonly CapturePreferences preferences;
    private readonly Button undo;
    private readonly List<Button> actions = [];
    private bool busy;
    internal ScrollAnnotationWindow(BitmapSource image, CapturePreferences preferences)
    {
        this.preferences = preferences;
        Title = "Ảnh chụp cuộn"; Width = 980; Height = 760; MinWidth = 720; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "ForegroundBrush");
        var root = new DockPanel { Margin = new(20) };
        var title = new TextBlock { Text = Title, FontSize = 23, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 12) };
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var bottom = new StackPanel(); DockPanel.SetDock(bottom, Dock.Bottom); bottom.Children.Add(status);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        undo = Add("Hoàn tác", Undo);
        Add("Tải về", () => _ = OutputAsync(true)); Add("Lưu vào clipboard", () => _ = OutputAsync(false)); Add("Đóng", Close);
        bottom.Children.Add(buttons); root.Children.Add(bottom);
        canvas = new(image, toolbar);
        canvas.Changed += () => { toolbar.SetCanUndo(canvas.Document.CanUndo); undo.IsEnabled = canvas.Document.CanUndo; };
        viewer = new ScrollViewer { Content = canvas, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Black, Margin = new(0, 12, 0, 0), CanContentScroll = false };
        viewer.SizeChanged += (_, _) => Fit();
        root.Children.Add(viewer);
        var chrome = new Grid(); chrome.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); chrome.RowDefinitions.Add(new RowDefinition());
        chrome.Children.Add(new Wpf.Ui.Controls.TitleBar { Title = Title }); Grid.SetRow(root, 1); chrome.Children.Add(root); Content = chrome;
        toolbar.ToolChanged += () => { canvas.CommitText(); canvas.CancelGesture(); canvas.Surface.Focus(); };
        toolbar.Undo += Undo; toolbar.Save += () => _ = OutputAsync(true); toolbar.Copy += () => _ = OutputAsync(false); toolbar.Cancel += Close;
        PreviewKeyDown += Key;
        Closing += (_, e) => { if (busy) e.Cancel = true; else canvas.CancelGesture(); };
        undo.IsEnabled = false; status.Text = $"{image.PixelWidth} × {image.PixelHeight} px";
        Button Add(string text, Action click)
        {
            var button = new Wpf.Ui.Controls.Button { Content = text, Padding = new(14, 7, 14, 7), Margin = new(4, 0, 0, 0),
                Background = CaptureChrome.Panel, Foreground = Brushes.White, BorderBrush = Brushes.DimGray };
            button.Click += (_, _) => click(); actions.Add(button); buttons.Children.Add(button); return button;
        }
    }
    private void Fit()
    {
        double scale = Math.Min(1, Math.Max(1, viewer.ActualWidth - 24) / canvas.Width);
        canvas.LayoutTransform = new ScaleTransform(scale, scale);
    }
    private void Undo() { canvas.CommitText(); canvas.CancelGesture(); canvas.Document.Undo(); canvas.Refresh(); }
    private void Key(object sender, KeyEventArgs e)
    {
        if (busy) return;
        if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key == System.Windows.Input.Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Undo(); e.Handled = true; }
        if (e.Key == System.Windows.Input.Key.Enter) { _ = OutputAsync(false); e.Handled = true; }
    }
    private async Task OutputAsync(bool save)
    {
        if (busy) return;
        canvas.CommitText(); canvas.CancelGesture(); busy = true; toolbar.IsEnabled = canvas.IsEnabled = false;
        foreach (var button in actions) button.IsEnabled = false;
        try
        {
            string? path = null;
            if (save)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Lưu ảnh chụp cuộn", InitialDirectory = await Task.Run(() => CaptureImageOutput.TryPrepareFolder(preferences.Folder)) ?? "",
                    FileName = CaptureFileName.Create(DateTime.Now, preferences.ImageFormat), DefaultExt = "." + preferences.ImageFormat,
                    Filter = "Ảnh PNG (*.png)|*.png|Ảnh JPG (*.jpg)|*.jpg", FilterIndex = preferences.ImageFormat == "jpg" ? 2 : 1,
                    AddExtension = true, OverwritePrompt = true };
                if (dialog.ShowDialog(this) != true) return;
                path = dialog.FileName;
            }
            var image = canvas.Renderer.Compose(canvas.Document);
            if (path is null) await CaptureImageOutput.CopyImageAsync(new WindowInteropHelper(this).Handle, image);
            else await ScrollImageOutput.SaveAsync(image, path);
            status.Text = path is null ? "Đã lưu ảnh vào clipboard." : "Đã lưu ảnh: " + path;
        }
        catch (Exception error)
        {
            string text = save ? CaptureImageOutput.DescribeSaveError(error) : "Không xuất được ảnh: " + error.Message;
            status.Text = text.Split('\n')[0];
            if (save) MessageBox.Show(this, text, "NeveMedia", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            busy = false; toolbar.IsEnabled = canvas.IsEnabled = true;
            foreach (var button in actions) button.IsEnabled = true;
            toolbar.SetCanUndo(canvas.Document.CanUndo); undo.IsEnabled = canvas.Document.CanUndo;
        }
    }
}

internal sealed class ScrollAnnotationCanvas : Canvas
{
    private readonly BitmapSource original;
    private readonly CaptureAnnotationToolbar toolbar;
    private readonly List<CapturePoint> stroke = [];
    private AnnotationObject? pending;
    private AnnotationStyle gestureStyle;
    private TextBox? editor;
    private CapturePoint textPoint;
    private AnnotationStyle textStyle;
    internal AnnotationDocument Document { get; } = new();
    internal AnnotationRenderer Renderer { get; }
    internal FrameworkElement Surface { get; }
    internal event Action? Changed;
    internal ScrollAnnotationCanvas(BitmapSource original, CaptureAnnotationToolbar toolbar)
    {
        this.original = original; this.toolbar = toolbar; Renderer = new(original);
        Width = original.PixelWidth; Height = original.PixelHeight; ClipToBounds = true;
        Surface = new DrawingSurface(this) { Width = Width, Height = Height, Focusable = true, Cursor = Cursors.Cross };
        Children.Add(Surface);
        Surface.MouseLeftButtonDown += Down; Surface.MouseMove += Move; Surface.MouseLeftButtonUp += Up;
        Surface.LostMouseCapture += (_, _) => { if (pending is not null) CancelGesture(); };
    }
    private CapturePoint Point(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        return new(Math.Clamp((int)p.X, 0, original.PixelWidth - 1), Math.Clamp((int)p.Y, 0, original.PixelHeight - 1));
    }
    private void Down(object sender, MouseButtonEventArgs e)
    {
        CommitText(); Surface.Focus();
        if (toolbar.Tool == AnnotationTool.None) return;
        var point = Point(e); gestureStyle = toolbar.DrawingStyle;
        if (toolbar.Tool == AnnotationTool.Text) { BeginText(point); e.Handled = true; return; }
        if (toolbar.Tool == AnnotationTool.NumberTag)
        {
            Document.Add(new(AnnotationTool.NumberTag, [point], gestureStyle, number: Document.NextNumber)); Refresh(); e.Handled = true; return;
        }
        stroke.Clear(); stroke.Add(point); pending = new(toolbar.Tool, stroke, gestureStyle);
        Surface.CaptureMouse(); Refresh(); e.Handled = true;
    }
    private void Move(object sender, MouseEventArgs e)
    {
        if (pending is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { CancelGesture(); return; }
        var point = Point(e);
        if (pending.Tool is AnnotationTool.Freehand or AnnotationTool.Mosaic) { if (stroke[^1] != point) stroke.Add(point); }
        else { if (stroke.Count == 1) stroke.Add(point); else stroke[1] = point; }
        pending = new(pending.Tool, stroke, gestureStyle); Surface.InvalidateVisual();
    }
    private void Up(object sender, MouseButtonEventArgs e)
    {
        if (pending is null) return;
        // MouseUp reports Released, so record its final coordinate without passing through Move.
        var point = Point(e);
        if (pending.Tool is AnnotationTool.Freehand or AnnotationTool.Mosaic) stroke.Add(point);
        else { if (stroke.Count == 1) stroke.Add(point); else stroke[1] = point; }
        Document.Add(new(pending.Tool, stroke, gestureStyle)); pending = null;
        Surface.ReleaseMouseCapture(); Refresh(); e.Handled = true;
    }
    internal void CancelGesture() { pending = null; stroke.Clear(); Surface.ReleaseMouseCapture(); Refresh(); }
    internal void Refresh() { Surface.InvalidateVisual(); Changed?.Invoke(); }
    private void BeginText(CapturePoint point)
    {
        textPoint = point; textStyle = toolbar.DrawingStyle;
        editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = new("Segoe UI"), FontSize = textStyle.FontSize,
            Foreground = new SolidColorBrush(Color.FromArgb(255, (byte)(textStyle.Argb >> 16), (byte)(textStyle.Argb >> 8), (byte)textStyle.Argb)),
            Background = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), BorderBrush = Brushes.DodgerBlue, BorderThickness = new(1),
            Padding = new(0), Width = Math.Max(1, original.PixelWidth - point.X), MaxHeight = Math.Max(1, original.PixelHeight - point.Y) };
        SetLeft(editor, point.X); SetTop(editor, point.Y); Children.Add(editor);
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            { CommitText(); Surface.Focus(); e.Handled = true; }
        };
        editor.LostKeyboardFocus += (_, _) => CommitText(); editor.Focus();
    }
    internal void CommitText()
    {
        if (editor is not { } text) return; editor = null;
        string value = text.Text; Children.Remove(text);
        Document.Add(new(AnnotationTool.Text, [textPoint], textStyle, value) { TextWrapWidth = Math.Max(1, original.PixelWidth - textPoint.X) }); Refresh();
    }
    private void Draw(DrawingContext dc)
    {
        dc.DrawImage(original, new(0, 0, Width, Height)); Renderer.Draw(dc, Document.Objects);
        if (pending is not null) Renderer.Draw(dc, pending);
    }
    private sealed class DrawingSurface(ScrollAnnotationCanvas owner) : FrameworkElement
    { protected override void OnRender(DrawingContext dc) => owner.Draw(dc); }
}
