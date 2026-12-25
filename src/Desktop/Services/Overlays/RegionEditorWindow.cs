using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NeveMedia.Desktop.Services.Capture;

namespace NeveMedia.Desktop.Services;


/// <summary>
/// Overlay over one monitor, or over all of them as one window (a region may then reach several): drag to create a region, then drag handles to resize, drag inside to move, arrows nudge (Shift = 10 px),
/// or type exact W/H/X/Y. Nothing starts until the user confirms. All geometry is physical pixels (RegionGeometry).
/// </summary>
internal sealed class RegionEditorWindow : Window
{
    private readonly CaptureSource monitor;
    private readonly IReadOnlyList<PixelRect> screens;
    private readonly PixelRect toolbarScreen;
    private readonly Grid toolbarArea = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    private readonly Rectangle selection;
    private readonly Rectangle[] handles = new Rectangle[8];
    private readonly TextBox width = Box("W"), height = Box("H"), left = Box("X"), top = Box("Y");
    private readonly TextBlock hint;
    private readonly TaskCompletionSource<RegionEdit?> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PixelRect? region;
    private RegionHandle dragHandle; private PixelRect dragOrigin; private Point dragStart; private bool creating;
    private double scale = 1;
    private bool updatingBoxes, closed;

    private static readonly RegionHandle[] HandleOrder = [RegionHandle.NW, RegionHandle.N, RegionHandle.NE, RegionHandle.E, RegionHandle.SE, RegionHandle.S, RegionHandle.SW, RegionHandle.W];
    private static object Res(string key) => System.Windows.Application.Current.FindResource(key);
    private static TextBox Box(string name) => new() { Width = 82, Margin = new(4, 0, 10, 0), ToolTip = name, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 11 };

    public RegionEditorWindow(CaptureSource monitor, PixelRect? initial)
    {
        this.monitor = monitor;
        screens = monitor.IsAllScreens ? DesktopSnapshot.GetMonitors().Select(m => m.Bounds).ToArray() : [monitor.Bounds];
        toolbarScreen = initial is { } chosen ? DesktopArea.Main(screens, chosen) : monitor.IsAllScreens ? RecordingOverlays.PrimaryScreen() : monitor.Bounds;
        scale = RegionGeometry.ScaleOf(monitor.Dpi);
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = (Brush)Res("SelectionScrimBrush"); Topmost = true; ShowInTaskbar = false; Title = UiText.Get("Region");
        Width = monitor.Bounds.Width / scale; Height = monitor.Bounds.Height / scale;
        SourceInitialized += (_, _) =>
        {
            scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Place();
        };
        Loaded += (_, _) => Place();
        DpiChanged += (_, e) =>
        {
            scale = e.NewDpi.DpiScaleX;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!closed) Place(); }));
        };
        selection = new() { Stroke = (Brush)Res("AccentBrush"), StrokeThickness = 2, Fill = (Brush)Res("SelectionFillBrush"), Visibility = Visibility.Collapsed };
        canvas.Children.Add(selection);
        for (int i = 0; i < handles.Length; i++)
        {
            handles[i] = new() { Width = 12, Height = 12, Fill = (Brush)Res("AccentBrush"), Stroke = Brushes.White, StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            canvas.Children.Add(handles[i]);
        }
        hint = new() { Text = UiText.Get("RegionEditHint"), TextWrapping = TextWrapping.Wrap, MaxWidth = 560, Margin = new(0, 0, 0, 8) };
        var start = new Button { Content = UiText.Get("RegionStartNow"), Padding = new(16, 6, 16, 6), Margin = new(4, 0, 4, 0) };
        var ok = new Button { Content = UiText.Get("RegionDone"), Padding = new(16, 6, 16, 6), Margin = new(4, 0, 4, 0) };
        var cancel = new Button { Content = UiText.Get("Cancel"), Padding = new(16, 6, 16, 6), Margin = new(4, 0, 0, 0) };
        start.Click += (_, _) => Finish(true); ok.Click += (_, _) => Finish(false); cancel.Click += (_, _) => Cancel();
        var fields = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, box) in new[] { ("W", width), ("H", height), ("X", left), ("Y", top) })
        {
            fields.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            fields.Children.Add(box);
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyBoxes(); e.Handled = true; } };
            box.LostFocus += (_, _) => ApplyBoxes();
            box.PreviewTextInput += (_, e) =>
            {
                string candidate = box.Text.Remove(box.SelectionStart, box.SelectionLength).Insert(box.SelectionStart, e.Text);
                e.Handled = !ValidNumberText(candidate, box == left || box == top);
            };
            DataObject.AddPastingHandler(box, (_, e) =>
            {
                if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text ||
                    !ValidNumberText(box.Text.Remove(box.SelectionStart, box.SelectionLength).Insert(box.SelectionStart, text), box == left || box == top)) e.CancelCommand();
            });
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 0, 0, 0) };
        buttons.Children.Add(start); buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(fields); row.Children.Add(buttons);
        var toolbar = new Border
        {
            Background = (Brush)Res("PanelBrush"), BorderBrush = (Brush)Res("LineBrush"), BorderThickness = new(1), Padding = new(14, 10, 14, 10),
            CornerRadius = new(8), Child = new StackPanel { Children = { hint, row } }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 24, 0, 0)
        };
        var root = new Grid(); root.Children.Add(canvas); toolbarArea.Children.Add(toolbar); root.Children.Add(toolbarArea); Content = root;
        region = initial is { } r0 ? DesktopArea.SettleEven(screens, r0) : null;
        canvas.MouseLeftButtonDown += OnDown; canvas.MouseMove += OnMove; canvas.MouseLeftButtonUp += OnUp;
        PreviewKeyDown += OnKey;
        Closed += (_, _) => { closed = true; canvas.ReleaseMouseCapture(); done.TrySetResult(null); };
        Render();
    }

    public Task<RegionEdit?> Result => done.Task;
    public void Cancel() { if (closed) return; done.TrySetResult(null); Close(); }
    internal void Finish(bool start)
    {
        if (closed || done.Task.IsCompleted) return;
        ApplyBoxes();
        if (region is not { } r) return;
        done.TrySetResult(new RegionEdit(RegionGeometry.MakeEven(r), start)); Close();
    }

    private (double L, double T, double R, double B) ToDip(PixelRect r) =>
        ((r.X - monitor.Bounds.X) / scale, (r.Y - monitor.Bounds.Y) / scale, (r.Right - monitor.Bounds.X) / scale, (r.Bottom - monitor.Bounds.Y) / scale);
    internal int PxDelta(double dip) => (int)Math.Round(dip * scale, MidpointRounding.AwayFromZero);
    internal PixelRect? CurrentRegion => region;
    internal static bool ValidNumberText(string text, bool signed) => text.Length == 0 ||
        (signed && text == "-") || int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) &&
        (signed || value >= 0) && !text.Contains('+') && text.All(c => c is >= '0' and <= '9' || signed && c == '-');

    private void Place()
    {
        var r = monitor.Bounds;
        Width = r.Width / scale; Height = r.Height / scale;
        if (!NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, new(-1), r.X, r.Y, r.Width, r.Height, 0x0040)) throw new Win32Exception();
        PlaceToolbar();
        Render();
    }

    private void PlaceToolbar()
    {
        var (l, t, rr, b) = ToDip(toolbarScreen);
        toolbarArea.Margin = new(l, t, 0, 0); toolbarArea.Width = rr - l; toolbarArea.Height = b - t;
    }

    private PixelRect Reshape(PixelRect origin, RegionHandle handle, int dx, int dy, int snap = DesktopArea.SnapPixels)
    {
        if (handle == RegionHandle.Move) return DesktopArea.Reshape(screens, origin, handle, dx, dy, snap);
        var home = DesktopArea.Main(screens, origin); var resized = RegionGeometry.Resize(monitor.Bounds, origin, handle, dx, dy);
        if (CaptureGeometry.Intersect(home, origin) == origin) resized = DesktopArea.Snap(home, resized, snap);
        return RegionGeometry.MakeEven(DesktopArea.Clip(screens, resized));
    }

    private void Render()
    {
        if (region is not { } r) { selection.Visibility = Visibility.Collapsed; foreach (var h in handles) h.Visibility = Visibility.Collapsed; return; }
        var (l, t, rr, b) = ToDip(r);
        selection.Visibility = Visibility.Visible; Canvas.SetLeft(selection, l); Canvas.SetTop(selection, t); selection.Width = rr - l; selection.Height = b - t;
        double cx = (l + rr) / 2, cy = (t + b) / 2;
        (double X, double Y)[] pos = [(l, t), (cx, t), (rr, t), (rr, cy), (rr, b), (cx, b), (l, b), (l, cy)];
        for (int i = 0; i < handles.Length; i++) { handles[i].Visibility = Visibility.Visible; Canvas.SetLeft(handles[i], pos[i].X - 6); Canvas.SetTop(handles[i], pos[i].Y - 6); }
        updatingBoxes = true;
        width.Text = r.Width.ToString(CultureInfo.InvariantCulture); height.Text = r.Height.ToString(CultureInfo.InvariantCulture);
        left.Text = r.X.ToString(CultureInfo.InvariantCulture); top.Text = r.Y.ToString(CultureInfo.InvariantCulture);
        updatingBoxes = false;
    }

    internal void ApplyBoxes()
    {
        if (updatingBoxes || region is null) return;
        if (!ValidNumberText(width.Text, false) || !ValidNumberText(height.Text, false) ||
            !ValidNumberText(left.Text, true) || !ValidNumberText(top.Text, true) ||
            !int.TryParse(width.Text, out int w) || !int.TryParse(height.Text, out int h) || !int.TryParse(left.Text, out int x) || !int.TryParse(top.Text, out int y)) { Render(); return; }
        region = DesktopArea.SettleEven(screens, new(x, y, w, h)); Render();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(canvas); canvas.Focus(); Keyboard.ClearFocus();
        dragHandle = RegionHandle.None; creating = false;
        if (region is { } r)
        {
            var (l, t, rr, b) = ToDip(r);
            dragHandle = RegionGeometry.HitTest(p.X, p.Y, l, t, rr, b, 8);
        }
        if (dragHandle == RegionHandle.None)
        {   // new region from the clicked point
            creating = true; dragStart = p;
            int px = monitor.Bounds.X + PxDelta(p.X), py = monitor.Bounds.Y + PxDelta(p.Y);
            region = new(px, py, 2, 2); dragOrigin = region.Value; dragHandle = RegionHandle.SE;
        }
        else { dragStart = p; dragOrigin = region!.Value; }
        canvas.CaptureMouse(); e.Handled = true; Render();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(canvas);
        if (e.LeftButton != MouseButtonState.Pressed || dragHandle == RegionHandle.None)
        {
            if (region is { } r0) { var (l, t, rr, b) = ToDip(r0); canvas.Cursor = CursorFor(RegionGeometry.HitTest(p.X, p.Y, l, t, rr, b, 8)); } else canvas.Cursor = Cursors.Cross;
            return;
        }
        int dx = PxDelta(p.X - dragStart.X), dy = PxDelta(p.Y - dragStart.Y);
        if (creating)
        {   // free-form drag from the anchor; it may go on to another screen
            int x1 = dragOrigin.X, y1 = dragOrigin.Y, x2 = x1 + dx, y2 = y1 + dy;
            var b = monitor.Bounds;
            x2 = Math.Clamp(x2, b.X, b.Right); y2 = Math.Clamp(y2, b.Y, b.Bottom);
            region = RegionGeometry.MakeEven(DesktopArea.Clip(screens, DesktopArea.Snap(DesktopArea.Main(screens, dragOrigin), RegionMath(x1, y1, x2, y2))));
        }
        else region = Reshape(dragOrigin, dragHandle, dx, dy);
        Render();
    }

    private PixelRect RegionMath(int x1, int y1, int x2, int y2)
    {
        int l = Math.Min(x1, x2), t = Math.Min(y1, y2), w = Math.Max(2, Math.Abs(x2 - x1)), h = Math.Max(2, Math.Abs(y2 - y1));
        return RegionGeometry.MakeEven(new(l, t, w, h));
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        canvas.ReleaseMouseCapture();
        if (creating && region is { } r) region = DesktopArea.SettleEven(screens, r);   // enforce the minimum size once the drag ends
        creating = false; dragHandle = RegionHandle.None; Render(); e.Handled = true;
    }

    private static Cursor CursorFor(RegionHandle h) => h switch
    {
        RegionHandle.N or RegionHandle.S => Cursors.SizeNS, RegionHandle.E or RegionHandle.W => Cursors.SizeWE,
        RegionHandle.NW or RegionHandle.SE => Cursors.SizeNWSE, RegionHandle.NE or RegionHandle.SW => Cursors.SizeNESW,
        RegionHandle.Move => Cursors.SizeAll, _ => Cursors.Cross
    };

    private void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = HandleEditorKey(e.Key, Keyboard.Modifiers, Keyboard.FocusedElement is TextBox);
    }
    internal bool HandleEditorKey(Key key, ModifierKeys modifiers = ModifierKeys.None, bool editingText = false)
    {
        if (closed) return false;
        if (key == Key.Escape) { Cancel(); return true; }
        if (editingText || region is not { } r) return false;
        int step = modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        (int dx, int dy) = key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
        if (dx == 0 && dy == 0) return false;
        region = Reshape(r, RegionHandle.Move, dx, dy, snap: 0); Render(); return true;
    }
}
