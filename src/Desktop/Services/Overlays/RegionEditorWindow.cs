using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NeveMedia.Desktop.Services;


/// <summary>
/// Full-monitor overlay: drag to create a region, then drag handles to resize, drag inside to move, arrows nudge (Shift = 10 px),
/// or type exact W/H/X/Y. Nothing starts until the user confirms. All geometry is physical pixels (RegionGeometry).
/// </summary>
internal sealed class RegionEditorWindow : Window
{
    private readonly CaptureSource monitor;
    private readonly Canvas canvas = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross };
    private readonly Rectangle selection;
    private readonly Rectangle[] handles = new Rectangle[8];
    private readonly TextBox width = Box("W"), height = Box("H"), left = Box("X"), top = Box("Y");
    private readonly TextBlock hint;
    private readonly TaskCompletionSource<RegionEdit?> done = new();
    private PixelRect? region;
    private RegionHandle dragHandle; private PixelRect dragOrigin; private Point dragStart; private bool creating;
    private double scale = 1;
    private bool updatingBoxes;

    private static readonly RegionHandle[] HandleOrder = [RegionHandle.NW, RegionHandle.N, RegionHandle.NE, RegionHandle.E, RegionHandle.SE, RegionHandle.S, RegionHandle.SW, RegionHandle.W];
    private static object Res(string key) => System.Windows.Application.Current.FindResource(key);
    private static TextBox Box(string name) => new() { Width = 64, Margin = new(4, 0, 10, 0), ToolTip = name, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 5 };

    public RegionEditorWindow(CaptureSource monitor, PixelRect? initial)
    {
        this.monitor = monitor;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = (Brush)Res("SelectionScrimBrush"); Topmost = true; ShowInTaskbar = false; Title = UiText.Get("Region");
        Width = monitor.Bounds.Width; Height = monitor.Bounds.Height;
        SourceInitialized += (_, _) =>
        {
            var r = monitor.Bounds;
            if (!NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, new(-1), r.X, r.Y, r.Width, r.Height, 0x0040)) throw new Win32Exception();
            scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Render();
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
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 0, 0, 0) };
        buttons.Children.Add(start); buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(fields); row.Children.Add(buttons);
        var toolbar = new Border
        {
            Background = (Brush)Res("PanelBrush"), BorderBrush = (Brush)Res("LineBrush"), BorderThickness = new(1), Padding = new(14, 10, 14, 10),
            CornerRadius = new(8), Child = new StackPanel { Children = { hint, row } }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 24, 0, 0)
        };
        var root = new Grid(); root.Children.Add(canvas); root.Children.Add(toolbar); Content = root;
        region = initial is { } r0 ? RegionGeometry.Fit(monitor.Bounds, r0) : null;
        canvas.MouseLeftButtonDown += OnDown; canvas.MouseMove += OnMove; canvas.MouseLeftButtonUp += OnUp;
        PreviewKeyDown += OnKey;
        Closed += (_, _) => done.TrySetResult(null);
    }

    public Task<RegionEdit?> Result => done.Task;
    public void Cancel() { done.TrySetResult(null); if (IsLoaded || IsVisible) Close(); }
    private void Finish(bool start)
    {
        ApplyBoxes();
        if (region is not { } r) return;
        done.TrySetResult(new RegionEdit(RegionGeometry.MakeEven(r), start)); Close();
    }

    private (double L, double T, double R, double B) ToDip(PixelRect r) =>
        ((r.X - monitor.Bounds.X) / scale, (r.Y - monitor.Bounds.Y) / scale, (r.Right - monitor.Bounds.X) / scale, (r.Bottom - monitor.Bounds.Y) / scale);
    private int PxDelta(double dip) => (int)Math.Round(dip * scale);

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

    private void ApplyBoxes()
    {
        if (updatingBoxes || region is null) return;
        if (!int.TryParse(width.Text, out int w) || !int.TryParse(height.Text, out int h) || !int.TryParse(left.Text, out int x) || !int.TryParse(top.Text, out int y)) { Render(); return; }
        region = RegionGeometry.Fit(monitor.Bounds, new(x, y, w, h)); Render();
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
        {   // free-form drag from the anchor; keep every corner inside the monitor
            int x1 = dragOrigin.X, y1 = dragOrigin.Y, x2 = x1 + dx, y2 = y1 + dy;
            var b = monitor.Bounds;
            x2 = Math.Clamp(x2, b.X, b.Right); y2 = Math.Clamp(y2, b.Y, b.Bottom);
            region = RegionMath(x1, y1, x2, y2);
        }
        else region = RegionGeometry.Resize(monitor.Bounds, dragOrigin, dragHandle, dx, dy);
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
        if (creating && region is { } r) region = RegionGeometry.Fit(monitor.Bounds, r);   // enforce the minimum size once the drag ends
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
        if (e.Key == Key.Escape && IsActive) { Cancel(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox || region is not { } r) return;
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        (int dx, int dy) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
        if (dx == 0 && dy == 0) return;
        region = RegionGeometry.Move(monitor.Bounds, r, dx, dy); Render(); e.Handled = true;
    }
}
