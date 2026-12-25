using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Views.Capture;

/// <summary>
/// One HWND per monitor. Input, model, hit testing, crop and export all use physical pixels.
/// A region may reach other monitors: the window it was started in owns it (region, annotations, output), every window draws the
/// part on its own monitor and passes its mouse input to the owner.
/// </summary>
internal sealed class CaptureOverlayWindow : Window
{
    private readonly CaptureSession session;
    private readonly Canvas root = new() { ClipToBounds = true };
    private readonly Surface surface;
    private readonly CaptureModeToolbar modes;
    private readonly CaptureAnnotationToolbar tools = new();
    private readonly AnnotationDocument document = new();
    private readonly bool initialMonitor;
    private FrameworkElement? modePanel;
    private bool centeredModePanel;
    private PixelRect? region, cropRegion;
    private PixelRect detected, dragOrigin;
    private CapturePoint pointer, dragStart;
    private RegionHandle handle;
    private bool pressed, creating, dragged, closing, outputBusy, placing;
    private CaptureOverlayWindow panelHost;   // shows the toolbar or mode panel of this window's region
    private CaptureOverlayWindow? grabbed;    // holds the mouse during a gesture on this window's region
    private bool drawnElsewhere;
    private double scaleX = 1, scaleY = 1;
    private CapturePoint modePosition;
    private AnnotationRenderer? renderer;
    private AnnotationObject? preview;
    private readonly List<CapturePoint> stroke = [];
    private AnnotationStyle strokeStyle;
    private TextBox? textEditor;
    private CaptureOverlayWindow? textHost;
    private int textWidth;
    private CapturePoint textPosition;
    private AnnotationStyle textStyle;
    internal CaptureFrame Frame { get; }
    internal bool HasRegion => region is not null;
    internal PixelRect? Region => region;
    internal BitmapSource Compose() => Renderer().Compose(document);
    internal bool IsSaving => outputBusy;
    internal PixelRect Screen => Frame.Monitor.Bounds;
    private CaptureOverlayWindow RegionOwner => session.SelectionWindow ?? this;
    /// <summary>What this window highlights, on every monitor it reaches: its region, or what a click here would pick.</summary>
    private PixelRect? Shown => region ?? (session.SelectionWindow is null && session.HoverWindow == this ? detected : null);
    private static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(59, 130, 246));
    private static readonly Brush Scrim = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0));

    internal CaptureOverlayWindow(CaptureSession session, CaptureFrame frame, bool initialMonitor)
    {
        this.session = session; Frame = frame; this.initialMonitor = initialMonitor; panelHost = this;
        modes = new(session.Screens.Count > 1);
        scaleX = frame.Monitor.DpiX / 96.0; scaleY = frame.Monitor.DpiY / 96.0;
        pointer = CaptureGeometry.ClampPoint(Screen, session.Snapshot.Cursor); detected = DetectAt(pointer);
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Black; Topmost = true; ShowInTaskbar = false; ShowActivated = initialMonitor;
        Title = "NeveMedia · Chụp màn hình";
        Width = Screen.Width / scaleX; Height = Screen.Height / scaleY; Left = Screen.X / scaleX; Top = Screen.Y / scaleY;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        surface = new(this) { Focusable = true }; root.Children.Add(surface); Content = root;
        RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.NearestNeighbor);
        root.Children.Add(modes); modes.Visibility = initialMonitor ? Visibility.Visible : Visibility.Collapsed;
        modes.ModeChanged += session.SetMode; modes.AllScreens += () => session.SelectAll(this);
        modes.Moved += (dx, dy) =>
        { modePosition = new(modePosition.X + Px(dx, scaleX), modePosition.Y + Px(dy, scaleY)); PlacePanels(); };
        tools.Visibility = Visibility.Collapsed; root.Children.Add(tools);
        tools.ToolChanged += () => { CommitText(); PlacePanels(); Redraw(); };
        tools.OptionsChanged += () => { if (textEditor is not null) { textStyle = tools.DrawingStyle; textEditor.FontSize = textStyle.FontSize / (textHost ?? this).scaleY; textEditor.Foreground = StyleBrush(textStyle); } Redraw(); };
        tools.Undo += Undo; tools.Copy += () => _ = Output(false); tools.Save += () => _ = Output(true); tools.Cancel += session.Dispose;
        tools.ActionRequested += ToolAction;
        tools.SizeChanged += (_, _) => PlacePanels();
        surface.MouseLeftButtonDown += Down; surface.MouseMove += (_, e) => RegionOwner.Track(At(e), this); surface.MouseLeftButtonUp += Up;
        surface.LostMouseCapture += (_, _) => { if (RegionOwner is { pressed: true } owner && owner.grabbed == this) owner.LoseGesture(); };
        PreviewMouseRightButtonDown += (_, e) => { if (RegionOwner.outputBusy) return; if (session.SelectionWindow is { HasRegion: true }) session.ResetSelection(); else session.Dispose(); e.Handled = true; };
        PreviewKeyDown += KeyDownCapture; PreviewKeyUp += (_, _) => session.RedrawAll();
        PreviewMouseLeftButtonDown += (_, e) => { if (!session.EnsureCurrent()) e.Handled = true; };
        SourceInitialized += (_, _) =>
        {
            try
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                NativeMethods.SetWindowLongPtr(hwnd, -20, new(NativeMethods.GetWindowLongPtr(hwnd, -20).ToInt64() | 0x80));
                // Deliberately NOT excluded from capture: the overlay shows an already-frozen snapshot, so it never feeds our own
                // capture, and users must be able to screenshot it (e.g. Win+Shift+S) to report problems with the tool.
                Place();
            }
            catch (Exception error) { Dispatcher.BeginInvoke(() => session.Fail(error)); }
        };
        Loaded += (_, _) =>
        {
            try { Place(); VerifyPixels(); surface.Focus(); }
            catch (Exception error) { session.Fail(error); }
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        { if (!closing && session.EnsureCurrent()) { try { Place(); VerifyPixels(); } catch (Exception error) { session.Fail(error); } } }));
        SizeChanged += (_, _) => { surface.Width = ActualWidth; surface.Height = ActualHeight; PlacePanels(); Redraw(); };
        Closed += (_, _) => { if (!closing) session.Dispose(); };
        modePosition = new(Screen.X + Screen.Width / 2, Screen.Y);
    }

    private static int Px(double dip, double scale) => CaptureDpiLayout.Pixel(dip, scale);
    private CapturePoint At(MouseEventArgs e)
    {
        var p = e.GetPosition(surface); return CaptureDpiLayout.FromLocal(Screen, p.X, p.Y, scaleX, scaleY);
    }
    private CapturePoint Relative(CapturePoint p) => region is { } r ? new(p.X - r.X, p.Y - r.Y) : p;
    private CapturePoint InRegion(CapturePoint p) => Relative(CaptureGeometry.ClampPoint(region!.Value, p));
    private PixelRect DetectAt(CapturePoint p) => CaptureGeometry.DetectAcross(session.Snapshot.Windows, session.Screens, Screen, p);
    private void Place()
    {
        if (closing || placing) return;
        using var dpiScope = new CaptureNative.PhysicalDpiScope();
        placing = true;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0) return;
            if (!NativeMethods.SetWindowPos(hwnd, new(-1), Screen.X, Screen.Y, Screen.Width, Screen.Height, 0x0010)) throw CaptureNative.Error();
            var dpi = VisualTreeHelper.GetDpi(this); scaleX = dpi.DpiScaleX; scaleY = dpi.DpiScaleY;
            Width = Screen.Width / scaleX; Height = Screen.Height / scaleY;
            // Reassert after WPF's DIP layout, which can otherwise round an origin on a mixed-DPI desktop.
            if (!NativeMethods.SetWindowPos(hwnd, new(-1), Screen.X, Screen.Y, Screen.Width, Screen.Height, 0x0010)) throw CaptureNative.Error();
            surface.Width = Width; surface.Height = Height; PlacePanels(); Redraw();
        }
        finally { placing = false; }
    }
    private void VerifyPixels()
    {
        using var dpiScope = new CaptureNative.PhysicalDpiScope();
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (!CaptureNative.GetClientRect(hwnd, out var client)) throw CaptureNative.Error();
        var origin = new NativeMethods.Point(); if (!CaptureNative.ClientToScreen(hwnd, ref origin)) throw CaptureNative.Error();
        var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        double errorX = Math.Abs(surface.ActualWidth * transform.M11 - Screen.Width), errorY = Math.Abs(surface.ActualHeight * transform.M22 - Screen.Height);
        // Force layout so the verification includes the actual WPF drawing surface, not only the native HWND.
        root.Measure(new(Width, Height)); root.Arrange(new(0, 0, Width, Height)); root.UpdateLayout();
        errorX = Math.Abs(surface.ActualWidth * transform.M11 - Screen.Width); errorY = Math.Abs(surface.ActualHeight * transform.M22 - Screen.Height);
        string metrics = $"{Frame.Monitor.Device}: target={Screen}, client={client.Pixels}, origin={origin.X},{origin.Y}, dpi={scaleX:F3}/{scaleY:F3}, error={errorX:F3}/{errorY:F3}px";
        Trace.WriteLine("Capture DPI: " + metrics);
        if (origin.X != Screen.X || origin.Y != Screen.Y || client.Right != Screen.Width || client.Bottom != Screen.Height || errorX > 0.01 || errorY > 0.01)
            throw new InvalidOperationException("DỪNG vì lớp phủ không khớp pixel vật lý. " + metrics);
    }

    internal void Invalidate() => surface.InvalidateVisual();
    internal void Redraw()
    {
        Invalidate();
        bool elsewhere = Shown is { } r && CaptureGeometry.Intersect(Screen, r) != r;
        if (elsewhere || drawnElsewhere) session.InvalidateOthers(this); // also once after it left them
        drawnElsewhere = elsewhere;
    }
    /// <summary>Takes a finished region that was not dragged, such as all screens.</summary>
    internal void SelectArea(PixelRect area) { SetRegion(area); UpdatePresentation(); Redraw(); }
    internal void Reset()
    {
        CancelGesture(); DiscardText(); region = null; cropRegion = null; renderer = null; document.Clear(); tools.Select(AnnotationTool.None);
        tools.SetWatermark(false); tools.Visibility = Visibility.Collapsed; RemoveModePanel(); Redraw();
    }
    internal void CloseFromSession()
    {
        if (closing) return; closing = true; CancelGesture(); DiscardText(); RemoveModePanel(); Close();
    }
    private void CancelGesture()
    {
        pressed = creating = dragged = false; handle = RegionHandle.None; preview = null; stroke.Clear();
        var holder = grabbed; grabbed = null;
        if (holder is { surface.IsMouseCaptured: true }) holder.surface.ReleaseMouseCapture();
        Redraw();
    }
    private void LoseGesture() { CancelGesture(); if (region is null) session.ResetSelection(); else UpdatePresentation(); }
    internal void ModeChanged()
    {
        modes.SetMode(session.Mode); tools.Select(AnnotationTool.None); UpdatePresentation(); Redraw();
    }
    private void RemoveModePanel()
    {
        if (modePanel is IDisposable lifetime) lifetime.Dispose();
        if (modePanel is not null) { modePanel.SizeChanged -= ModePanelSizeChanged; panelHost.root.Children.Remove(modePanel); }
        modePanel = null;
    }
    private void ModePanelSizeChanged(object sender, SizeChangedEventArgs e) => PlacePanels();
    private void ShowPanel(FrameworkElement panel)
    {
        RemoveModePanel(); tools.Visibility = Visibility.Collapsed; centeredModePanel = false;
        modePanel = panel; panel.SizeChanged += ModePanelSizeChanged; panelHost.root.Children.Add(panel); PlacePanels();
    }
    /// <summary>The toolbar follows the pointer to the monitor where the region was finished. Call it without a mode panel.</summary>
    private void ChoosePanelHost(PixelRect r)
    {
        bool shows(CaptureOverlayWindow? w) => w is not null && CaptureGeometry.Intersect(w.Screen, r) is not null;
        var next = session.WindowAt(pointer) is { } under && shows(under) ? under : shows(panelHost) ? panelHost : session.WindowOf(DesktopArea.Main(session.Screens, r)) ?? this;
        if (next == panelHost) return;
        panelHost.root.Children.Remove(tools); next.root.Children.Add(tools); panelHost = next;
    }
    private void ToolAction(string action)
    {
        if (outputBusy || region is not { } r || !session.EnsureCurrent()) return;
        CommitText();
        try
        {
            switch (action)
            {
                case "Watermark":
                    document.WatermarkText = document.WatermarkText is null ? session.Preferences.WatermarkText : null;
                    tools.SetWatermark(document.WatermarkText is not null); Redraw(); break;
                case "Ghim lên màn hình":
                    var pin = new PinnedImageWindow(Renderer().Compose(document), r, session.Preferences, session.Notice);
                    session.Dispose(); pin.Show(); break;
                case "Ảnh thành văn bản": session.SetMode(Services.Capture.CaptureMode.Ocr); break;
                case "Dịch":
                    if (session.PresentTranslation(r).Panel is { } translation) ShowPanel(translation);
                    break;
                case "Đọc mã QR":
                    ShowPanel(new QrResultPanel(session.Snapshot.Crop(r), session.Dispose)); break;
                case "Chụp cuộn": session.SetMode(Services.Capture.CaptureMode.Scrolling); break;
            }
        }
        catch (Exception error) { session.Notice("Không mở được công cụ: " + error.Message); }
    }
    private void UpdatePresentation()
    {
        RemoveModePanel(); tools.Visibility = Visibility.Collapsed;
        if (region is not { } r || pressed || !session.EnsureCurrent()) return;
        ChoosePanelHost(r);
        var presentation = session.Present(r);
        centeredModePanel = presentation.Centered;
        if (presentation.Annotations) tools.Visibility = Visibility.Visible;
        else if (presentation.Panel is { } panel) { modePanel = panel; panel.SizeChanged += ModePanelSizeChanged; panelHost.root.Children.Add(panel); }
        PlacePanels(); tools.SetCanUndo(document.CanUndo);
    }
    private void PlacePanels()
    {
        double maxWidth = Screen.Width / scaleX, maxHeight = Screen.Height / scaleY;
        if (initialMonitor)
        {
            modes.MaxWidth = maxWidth; modes.Measure(new(maxWidth, maxHeight));
            int w = CaptureDpiLayout.Extent(modes.DesiredSize.Width, scaleX), h = CaptureDpiLayout.Extent(modes.DesiredSize.Height, scaleY);
            // The first position is centered; subsequent moves preserve the handle's offset.
            if (!modes.IsLoaded && modePosition.X == Screen.X + Screen.Width / 2) modePosition = modePosition with { X = modePosition.X - w / 2 };
            var position = CaptureGeometry.Fit(Screen, new(modePosition.X, modePosition.Y, w, h)); modePosition = new(position.X, position.Y);
            Position(modes, position);
        }
        if (region is not { } r) return;
        FrameworkElement? panel = tools.Visibility == Visibility.Visible ? tools : modePanel;
        if (panel is null) return;
        var host = panelHost; var screen = host.Screen;
        var part = CaptureGeometry.Intersect(screen, r) ?? screen;
        maxWidth = screen.Width / host.scaleX; maxHeight = screen.Height / host.scaleY;
        panel.MaxWidth = maxWidth; panel.Measure(new(maxWidth, maxHeight));
        var placement = CaptureGeometry.PlaceToolbar(screen, part, CaptureDpiLayout.Extent(panel.DesiredSize.Width, host.scaleX), CaptureDpiLayout.Extent(panel.DesiredSize.Height, host.scaleY), Px(8, host.scaleY));
        if (panel == modePanel && centeredModePanel)
            placement = CaptureGeometry.Fit(screen, new(part.X + (part.Width - placement.Width) / 2, part.Y + (part.Height - placement.Height) / 2, placement.Width, placement.Height));
        host.Position(panel, placement);
    }
    private void Position(FrameworkElement element, PixelRect r)
    { Canvas.SetLeft(element, (r.X - Screen.X) / scaleX); Canvas.SetTop(element, (r.Y - Screen.Y) / scaleY); }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        if (RegionOwner.outputBusy || !session.EnsureCurrent()) return;
        session.SelectionWindow?.CommitText();
        if (session.SelectionWindow is not { HasRegion: true }) session.Select(this);
        Activate(); surface.Focus(); e.Handled = true;
        RegionOwner.Press(At(e), e.ClickCount, this);
    }
    internal void Press(CapturePoint point, int clicks, CaptureOverlayWindow from)
    {
        pointer = from.pointer = point; session.Hover(from);
        if (modePanel is null && region is { } r && CaptureGeometry.Contains(r, pointer) && clicks == 2 && session.Mode == Services.Capture.CaptureMode.Screenshot)
        { _ = Output(false); return; }
        dragStart = pointer; dragged = false; creating = false; handle = RegionHandle.None;
        if (region is { } current)
        {
            handle = CaptureGeometry.HitTest(current, pointer, 6 * Math.Max(from.scaleX, from.scaleY));
            if (handle == RegionHandle.Move && tools.Tool != AnnotationTool.None && tools.Visibility == Visibility.Visible)
            {
                handle = RegionHandle.None;
                if (tools.Tool == AnnotationTool.Text) { BeginText(InRegion(pointer)); return; }
                strokeStyle = tools.DrawingStyle; stroke.Clear(); stroke.Add(InRegion(pointer));
                if (tools.Tool == AnnotationTool.NumberTag)
                { document.Add(new(AnnotationTool.NumberTag, stroke, strokeStyle, number: document.NextNumber)); tools.SetCanUndo(true); Redraw(); return; }
                preview = new(tools.Tool, stroke, strokeStyle);
            }
            else if (handle != RegionHandle.None) dragOrigin = current;
            else { Redraw(); return; }
        }
        else { creating = true; detected = DetectAt(pointer); }
        pressed = true; grabbed = from; tools.Visibility = Visibility.Collapsed; RemoveModePanel();
        from.surface.CaptureMouse(); Redraw();
    }
    internal void Track(CapturePoint point, CaptureOverlayWindow from)
    {
        pointer = point;
        // The window that holds the mouse reports it even while it is over another monitor.
        var over = session.WindowAt(point) ?? from; over.pointer = point; session.Hover(over);
        if (pressed)
        {
            dragged |= CaptureGeometry.IsDrag(dragStart, pointer);
            if (preview is not null && region is not null)
            {
                var inside = InRegion(pointer);
                if (preview.Tool is AnnotationTool.Freehand or AnnotationTool.Mosaic or AnnotationTool.Highlighter)
                { if (stroke[^1] != inside) stroke.Add(inside); }
                else { if (stroke.Count == 1) stroke.Add(inside); else stroke[1] = inside; }
                preview = new(preview.Tool, stroke, strokeStyle);
            }
            else if (creating && dragged) SetRegion(DesktopArea.Drag(session.Screens, dragStart, pointer));
            else if (!creating && handle != RegionHandle.None)
                SetRegion(DesktopArea.Reshape(session.Screens, dragOrigin, handle, pointer.X - dragStart.X, pointer.Y - dragStart.Y));
        }
        else if (region is null && session.SelectionWindow is null) detected = DetectAt(CaptureGeometry.ClampPoint(Screen, pointer));
        if (!pressed)
        {
            var h = region is { } r ? CaptureGeometry.HitTest(r, pointer, 6 * Math.Max(from.scaleX, from.scaleY)) : RegionHandle.None;
            from.surface.Cursor = tools.Tool == AnnotationTool.None ? CursorFor(h) : Cursors.Cross;
        }
        Redraw(); if (over != this) over.Invalidate();
    }
    private void Up(object sender, MouseButtonEventArgs e)
    {
        var owner = RegionOwner; if (!owner.pressed) return;
        owner.Track(At(e), this); owner.EndGesture(); e.Handled = true;
    }
    internal void EndGesture()
    {
        if (preview is { } item) { document.Add(item); preview = null; }
        else if (creating)
        {
            if (!dragged) SetRegion(detected);
            document.Clear(); tools.Select(AnnotationTool.None);
        }
        pressed = creating = false; handle = RegionHandle.None;
        var holder = grabbed; grabbed = null; holder?.surface.ReleaseMouseCapture();
        UpdatePresentation(); Redraw();
    }
    private static Cursor CursorFor(RegionHandle handle) => handle switch
    {
        RegionHandle.N or RegionHandle.S => Cursors.SizeNS, RegionHandle.E or RegionHandle.W => Cursors.SizeWE,
        RegionHandle.NW or RegionHandle.SE => Cursors.SizeNWSE, RegionHandle.NE or RegionHandle.SW => Cursors.SizeNESW,
        RegionHandle.Move => Cursors.SizeAll, _ => Cursors.Cross
    };
    private void SetRegion(PixelRect r)
    { region = r; cropRegion = null; renderer = null; }
    private AnnotationRenderer Renderer()
    {
        if (region is not { } r) throw new InvalidOperationException("Chưa chọn vùng.");
        if (renderer is null || cropRegion != r)
        { renderer = new(session.Snapshot.Crop(r)); cropRegion = r; }
        return renderer;
    }
    private void Undo() { CommitText(); document.Undo(); tools.SetCanUndo(document.CanUndo); Redraw(); }
    private void KeyDownCapture(object sender, KeyEventArgs e)
    {
        if (!session.EnsureCurrent()) { e.Handled = true; return; }
        if (e.Key == Key.Escape && !outputBusy) { session.Dispose(); e.Handled = true; return; }
        if (textEditor is not null || Keyboard.FocusedElement is TextBox) return;
        if (session.SelectionWindow is { } active && active != this && e.Key is not (Key.C or Key.LeftShift or Key.RightShift))
        { active.KeyDownCapture(sender, e); return; }
        if (outputBusy) return;
        if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { _ = (session.HoverWindow ?? this).CopyColor(); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { if (!pressed) session.SelectAll(this); e.Handled = true; }
        else if (e.Key == Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Undo(); e.Handled = true; }
        else if (e.Key == Key.Enter && modePanel is null && session.Mode == Services.Capture.CaptureMode.Screenshot && region is not null) { _ = Output(false); e.Handled = true; }
        else if (region is { } r && !pressed)
        {
            int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            var (dx, dy) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
            if (dx != 0 || dy != 0) { SetRegion(DesktopArea.Reshape(session.Screens, r, RegionHandle.Move, dx, dy, snap: 0)); UpdatePresentation(); e.Handled = true; }
        }
        session.RedrawAll();
    }

    private void BeginText(CapturePoint point)
    {
        textPosition = point; textStyle = tools.DrawingStyle;
        var r = region!.Value;
        var host = textHost = session.WindowAt(new(r.X + point.X, r.Y + point.Y)) ?? this;
        textWidth = Math.Max(1, Math.Min(r.Right, host.Screen.Right) - r.X - point.X); // wraps where the editor does
        textEditor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Foreground = StyleBrush(textStyle),
            FontFamily = new("Segoe UI"), FontSize = textStyle.FontSize / host.scaleY, Background = new SolidColorBrush(Color.FromArgb(45, 0, 0, 0)),
            BorderBrush = Blue, BorderThickness = new(1), Padding = new(0), MinWidth = 1, Width = Math.Max(1, textWidth / host.scaleX),
            MaxHeight = Math.Max(1, (Math.Min(r.Bottom, host.Screen.Bottom) - r.Y - point.Y) / host.scaleY), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Canvas.SetLeft(textEditor, (r.X - host.Screen.X + point.X) / host.scaleX); Canvas.SetTop(textEditor, (r.Y - host.Screen.Y + point.Y) / host.scaleY);
        textEditor.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { CommitText(); host.surface.Focus(); e.Handled = true; } };
        textEditor.LostKeyboardFocus += (_, _) => CommitText(); host.root.Children.Add(textEditor); textEditor.Focus();
    }
    internal void CommitText()
    {
        if (textEditor is null) return;
        string text = textEditor.Text; DiscardText();
        document.Add(new(AnnotationTool.Text, [textPosition], textStyle, text) { TextWrapWidth = textWidth });
        tools.SetCanUndo(document.CanUndo); Redraw();
    }
    private void DiscardText()
    { if (textEditor is not { } editor) return; textEditor = null; (textHost ?? this).root.Children.Remove(editor); }
    private static Brush StyleBrush(AnnotationStyle style) => new SolidColorBrush(Color.FromArgb(255, (byte)(style.Argb >> 16), (byte)(style.Argb >> 8), (byte)style.Argb));

    private (byte R, byte G, byte B) ColorAtPointer()
    {
        var p = CaptureGeometry.ClampPoint(Screen, pointer); byte[] color = new byte[4];
        Frame.Image.CopyPixels(new(p.X - Screen.X, p.Y - Screen.Y, 1, 1), color, 4, 0); return (color[2], color[1], color[0]);
    }
    private string ColorText()
    { var (r, g, b) = ColorAtPointer(); return Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? $"#{r:X2}{g:X2}{b:X2}" : $"{r},{g},{b}"; }
    private async Task CopyColor()
    {
        try { await CaptureImageOutput.CopyColorAsync(new WindowInteropHelper(this).Handle, ColorText()); }
        catch (Exception error) { session.Notice("Không sao chép được màu: " + error.Message); }
    }
    private async Task Output(bool save)
    {
        if (outputBusy || region is null || closing || !session.EnsureCurrent()) return;
        CommitText(); outputBusy = true; tools.IsEnabled = modes.IsEnabled = false;
        try
        {
            string? destination = null;
            if (save)
            {
                var preferences = session.Preferences;
                string? startFolder = await Task.Run(() => CaptureImageOutput.TryPrepareFolder(preferences.Folder));
                var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Lưu ảnh chụp màn hình", InitialDirectory = startFolder ?? "",
                    FileName = CaptureFileName.Create(DateTime.Now, preferences.ImageFormat), DefaultExt = "." + preferences.ImageFormat,
                    Filter = "Ảnh PNG (*.png)|*.png|Ảnh JPG (*.jpg)|*.jpg", FilterIndex = preferences.ImageFormat == "jpg" ? 2 : 1,
                    AddExtension = true, OverwritePrompt = true };
                // The dialog must sit above every topmost overlay.
                if (dialog.ShowDialog(this) != true) return;
                destination = dialog.FileName;
            }
            if (closing || !session.EnsureCurrent()) return;
            var image = Compose();
            if (destination is null) await CaptureImageOutput.CopyImageAsync(new WindowInteropHelper(this).Handle, image);
            else
            {
                string path = destination, format = Path.GetExtension(path).ToLowerInvariant() switch { ".png" => "png", ".jpg" or ".jpeg" => "jpg", _ => throw new IOException("Chọn đuôi .png hoặc .jpg.") };
                await Task.Run(async () =>
                {
                    byte[] bytes = CaptureImageOutput.Encode(image, format);
                    string? directory = Path.GetDirectoryName(path); if (directory is not null) Directory.CreateDirectory(directory);
                    // Write beside the destination, then atomically replace only after encoding/writing succeeds.
                    string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try { await File.WriteAllBytesAsync(staging, bytes); File.Move(staging, path, true); }
                    finally { if (File.Exists(staging)) File.Delete(staging); }
                });
            }
            session.Dispose();
        }
        catch (Exception error)
        {
            // The main window may be hidden in the tray, so a status-bar notice alone would be invisible: say it where the user is looking.
            string text = save ? CaptureImageOutput.DescribeSaveError(error) : "Không xuất được ảnh chụp: " + error.Message;
            session.Notice(text);
            if (save) MessageBox.Show(this, text, "NeveMedia", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { outputBusy = false; tools.IsEnabled = modes.IsEnabled = true; }
    }

    private sealed class Surface(CaptureOverlayWindow owner) : FrameworkElement
    { protected override void OnRender(DrawingContext dc) => owner.Draw(dc); }
    private void Draw(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(1 / scaleX, 1 / scaleY));
        var full = new Rect(0, 0, Screen.Width, Screen.Height);
        dc.DrawImage(Frame.Image, full); dc.DrawRectangle(Scrim, null, full);
        var owner = session.SelectionWindow ?? session.HoverWindow ?? this;
        if (owner.Shown is { } r && CaptureGeometry.Intersect(Screen, r) is not null)
        {
            var local = new Rect(r.X - Screen.X, r.Y - Screen.Y, r.Width, r.Height);
            dc.PushClip(new RectangleGeometry(local)); dc.DrawImage(Frame.Image, full); dc.Pop();
            if (owner.region is not null) owner.DrawAnnotations(dc, local);
            dc.DrawRectangle(null, new Pen(Blue, 2), local);
            if (owner.region is not null && !owner.creating)
                foreach (var point in CaptureGeometry.Handles(r))
                    dc.DrawRectangle(Brushes.White, new Pen(Blue, 1), new(point.X - Screen.X - 4, point.Y - Screen.Y - 4, 8, 8));
            if (ShowsSize(r))
            {
                var label = Text($"{r.Width} x {r.Height}", 12 * scaleY, Brushes.White);
                double lx = Math.Clamp(local.X, 0, Math.Max(0, Screen.Width - label.Width - 12)), ly = Math.Max(0, local.Y - label.Height - 8);
                dc.DrawRoundedRectangle(CaptureChrome.Panel, null, new(lx, ly, label.Width + 12, label.Height + 4), 3, 3); dc.DrawText(label, new(lx + 6, ly + 2));
            }
        }
        if (session.HoverWindow == this && owner.textEditor is null && (session.SelectionWindow is null || owner.pressed && owner.preview is null)) Magnifier(dc);
        dc.Pop();
    }
    /// <summary>The size is written once, on the leftmost monitor of the region.</summary>
    private bool ShowsSize(PixelRect r) => session.Screens.Where(s => CaptureGeometry.Intersect(s, r) is not null).OrderBy(s => s.X).ThenBy(s => s.Y).First() == Screen;
    private void DrawAnnotations(DrawingContext dc, Rect local)
    {
        // Joining monitors copies every pixel, so do not build the picture while an empty region is being dragged.
        if (document.Objects.Count == 0 && preview is null && document.WatermarkText is null) return;
        dc.PushTransform(new TranslateTransform(local.X, local.Y));
        dc.PushClip(new RectangleGeometry(new(0, 0, local.Width, local.Height)));
        Renderer().Draw(dc, document.Objects); if (preview is not null) Renderer().Draw(dc, preview);
        Renderer().DrawWatermark(dc, document.WatermarkText);
        dc.Pop(); dc.Pop();
    }
    private static FormattedText Text(string text, double size, Brush color) => new(text, CultureInfo.GetCultureInfo("vi-VN"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, color, 1);
    private void Magnifier(DrawingContext dc)
    {
        var p = CaptureGeometry.ClampPoint(Screen, pointer); double s = Math.Max(scaleX, scaleY);
        var placement = CaptureDpiLayout.Magnifier(Screen, p, s);
        double x = placement.X - Screen.X, y = placement.Y - Screen.Y, width = placement.Width, height = placement.Height;
        dc.PushClip(new RectangleGeometry(new(x, y, width, height)));
        dc.DrawRoundedRectangle(CaptureChrome.Panel, new Pen(Brushes.DimGray, 1), new(x, y, width, height), 8 * s, 8 * s);
        int cw = Math.Min(17, Screen.Width), ch = Math.Min(13, Screen.Height);
        int cx = Math.Clamp(p.X - Screen.X - cw / 2, 0, Screen.Width - cw), cy = Math.Clamp(p.Y - Screen.Y - ch / 2, 0, Screen.Height - ch);
        var crop = new CroppedBitmap(Frame.Image, new(cx, cy, cw, ch));
        double zoom = 8 * s, ix = x + 10 * s, iy = y + 10 * s;
        dc.DrawImage(crop, new(ix, iy, cw * zoom, ch * zoom));
        double crossX = ix + (p.X - Screen.X - cx + 0.5) * zoom, crossY = iy + (p.Y - Screen.Y - cy + 0.5) * zoom;
        dc.DrawLine(new Pen(Blue, 1), new(crossX, iy), new(crossX, iy + ch * zoom));
        dc.DrawLine(new Pen(Blue, 1), new(ix, crossY), new(ix + cw * zoom, crossY));
        var (r, g, b) = ColorAtPointer();
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(r, g, b)), new Pen(Brushes.Gray, 1), new(x + 160 * s, y + 10 * s, 88 * s, 104 * s));
        string color = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "HEX: " : "RGB: ";
        dc.DrawText(Text($"Tọa độ: {p.X},{p.Y}\n{color}{ColorText()}\nCtrl+C để sao chép màu\nShift để đổi RGB/HEX", 12 * s, Brushes.White), new(x + 10 * s, y + 122 * s));
        dc.Pop();
    }
}
