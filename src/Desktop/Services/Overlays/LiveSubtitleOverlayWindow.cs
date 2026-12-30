using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services;

internal sealed class LiveSubtitleOverlayWindow : Window
{
    private readonly LiveOverlaySettingsViewModel settings;
    private readonly Border box;
    private readonly TextBlock previous, primary, secondary;
    private readonly StackPanel text;
    private readonly DockPanel controls;
    private readonly Thumb resize;
    private HwndSource? source;
    private bool fading, placing;
    private int needed; // Pixels the text wants; a long or second line makes the window taller while it is shown.
    private NativeMethods.Point? anchor;
    private NativeMethods.Rect dragRect;
    private readonly LiveSubtitlePresentation presentation;
    public LiveSubtitleOverlayWindow(LiveOverlaySettingsViewModel settings, LiveSubtitlePresentation presentation)
    {
        this.settings = settings; this.presentation = presentation;
        Title = "Phụ đề trực tiếp"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true;
        ShowInTaskbar = false; ShowActivated = false; Focusable = false;
        Width = 800; Height = 170;
        previous = Text(Brushes.White, FontWeights.SemiBold); previous.Opacity = .7;
        primary = Text(Brushes.White, FontWeights.SemiBold);
        secondary = Text(Brushes.LightGray, FontWeights.Normal);
        controls = new DockPanel { Margin = new(0, 0, 0, 8) };
        var done = new Button { Content = "Xong", Command = settings.DoneCommand, Focusable = false, Padding = new(14, 4, 14, 4) };
        DockPanel.SetDock(done, Dock.Right); controls.Children.Add(done);
        controls.Children.Add(new TextBlock { Text = "Kéo để di chuyển", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(controls); text.Children.Add(previous); text.Children.Add(primary); text.Children.Add(secondary);
        box = new Border { CornerRadius = new(10), Padding = new(16, 10, 16, 10), Child = text };
        resize = new Thumb { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.SizeNWSE, Opacity = .7, Focusable = false };
        var content = new Grid(); content.Children.Add(box); content.Children.Add(resize); Content = content;
        SourceInitialized += (_, _) =>
        {
            source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle); source.AddHook(Hook);
            Configure(false);
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Place));
        Closed += (_, _) => { if (source is not null) source.RemoveHook(Hook); };
        box.MouseLeftButtonDown += (_, e) =>
        {
            if (!settings.IsMoving || e.OriginalSource is Button || !NativeMethods.GetCursorPos(out var p)) return;
            anchor = p; NativeMethods.GetWindowRect(Handle, out dragRect); box.CaptureMouse(); e.Handled = true;
        };
        box.MouseMove += (_, _) =>
        {
            if (anchor is not { } p || Mouse.LeftButton != MouseButtonState.Pressed || !NativeMethods.GetCursorPos(out var end)) return;
            NativeMethods.SetWindowPos(Handle, new(-1), dragRect.Left + end.X - p.X, dragRect.Top + end.Y - p.Y,
                dragRect.Right - dragRect.Left, dragRect.Bottom - dragRect.Top, 0x0010);
        };
        box.MouseLeftButtonUp += (_, _) => FinishDrag();
        box.LostMouseCapture += (_, _) => { if (anchor is not null) FinishDrag(); };
        resize.DragDelta += (_, e) =>
        {
            if (!settings.IsMoving || !NativeMethods.GetWindowRect(Handle, out var r)) return;
            var scale = VisualTreeHelper.GetDpi(this);
            var area = Monitor.WorkingArea;
            int width = Math.Clamp(r.Right - r.Left + (int)(e.HorizontalChange * scale.DpiScaleX), (int)(area.Width * .2), area.Width);
            int height = Math.Clamp(r.Bottom - r.Top + (int)(e.VerticalChange * scale.DpiScaleY), Math.Min(MinimumHeight, (int)(area.Height * .6)), (int)(area.Height * .6));
            NativeMethods.SetWindowPos(Handle, new(-1), r.Left, r.Top, width, height, 0x0010);
        };
        resize.DragCompleted += (_, _) => SaveGeometry();
    }
    private static TextBlock Text(Brush color, FontWeight weight) => new()
    {
        Foreground = color, FontWeight = weight, TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 1, Opacity = 1 }
    };
    private nint Handle => new WindowInteropHelper(this).Handle;
    private Forms.Screen Monitor => Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == settings.Preferences.Monitor)
        ?? Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
    private int MinimumHeight => (int)Math.Ceiling((settings.FontSize * 1.3 + Math.Max(12, settings.FontSize * .65) * 1.3 +
        20 + (settings.IsMoving ? 42 : 0)) * VisualTreeHelper.GetDpi(this).DpiScaleY);
    private nint Hook(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0021) { handled = true; return 3; } // MA_NOACTIVATE, even while editing.
        return 0;
    }
    public void Configure(bool render = true)
    {
        var p = settings.Preferences;
        previous.FontSize = primary.FontSize = p.FontSize; secondary.FontSize = Math.Max(12, p.FontSize * .65);
        secondary.MaxHeight = secondary.FontSize * 1.4 * 2; // The source is an aid; two lines are enough.
        needed = 0;
        box.Background = new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Max(settings.IsMoving ? 30 : 0, p.BackgroundPercent) / 100), 0, 0, 0));
        controls.Visibility = resize.Visibility = settings.IsMoving ? Visibility.Visible : Visibility.Collapsed;
        if (Handle != 0)
        {
            long ex = NativeMethods.GetWindowLongPtr(Handle, -20).ToInt64();
            ex |= 0x80000L | 0x80L | 0x08000000L; // LAYERED | TOOLWINDOW | NOACTIVATE
            ex = settings.IsMoving ? ex & ~0x20L : ex | 0x20L;
            NativeMethods.SetWindowLongPtr(Handle, -20, new(ex));
            bool supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
            uint affinity = p.ExcludeFromCapture && supported ? 0x11u : 0;
            bool applied = NativeMethods.SetWindowDisplayAffinity(Handle, affinity) &&
                NativeMethods.GetWindowDisplayAffinity(Handle, out uint actual) && actual == affinity;
            settings.SetCaptureNotice(!p.ExcludeFromCapture ? "Overlay có thể xuất hiện trong video đang quay." : !supported
                ? "Windows này chưa hỗ trợ ẩn overlay khỏi video (cần Windows 10 2004 trở lên)."
                : !applied ? "Windows chưa áp dụng được ẩn overlay khỏi capture. Overlay có thể xuất hiện trong video."
                : "Windows đã áp dụng ẩn overlay khỏi capture.");
            Place();
        }
        if (render) Render();
    }
    private void Place()
    {
        if (placing || Handle == 0) return;
        placing = true;
        try
        {
            var area = Monitor.WorkingArea; var p = settings.Preferences;
            int width = (int)(area.Width * p.Width), height = Math.Min(area.Height, Math.Max(MinimumHeight, (int)(area.Height * p.Height)));
            int top = Math.Clamp(area.Y + (int)(area.Height * p.Y), area.Y, area.Bottom - height);
            // Grow upwards: the bottom edge stays where the user put it.
            int taller = settings.IsMoving ? height : Math.Clamp(needed, height, Math.Max(height, (int)(area.Height * .6)));
            top = Math.Max(area.Y, top - (taller - height));
            NativeMethods.SetWindowPos(Handle, new(-1), Math.Clamp(area.X + (int)(area.Width * p.X), area.X, area.Right - width),
                top, width, taller, 0x0010);
        }
        finally { placing = false; }
    }
    private void FinishDrag()
    {
        if (anchor is null) return;
        anchor = null; box.ReleaseMouseCapture(); SaveGeometry();
    }
    private void SaveGeometry()
    {
        if (!NativeMethods.GetWindowRect(Handle, out var r)) return;
        var area = Monitor.WorkingArea;
        settings.RememberGeometry((r.Left - area.X) / (double)area.Width, (r.Top - area.Y) / (double)area.Height,
            (r.Right - r.Left) / (double)area.Width, (r.Bottom - r.Top) / (double)area.Height);
    }
    public void Render()
    {
        bool visible = settings.IsMoving || presentation.IsVisible;
        if (visible)
        {
            if (fading) { BeginAnimation(OpacityProperty, null); fading = false; }
            Opacity = 1;
            bool live = presentation.IsVisible;
            // Dim only the line that may still change; dimming the window would make every line blink.
            primary.Opacity = live && presentation.IsPartial ? .8 : 1;
            Put(previous, live ? presentation.Previous : "");
            Put(primary, live ? presentation.Primary : "Vị trí phụ đề trực tiếp");
            Put(secondary, live ? presentation.Secondary : "Kéo góc dưới phải để đổi kích thước · Xong để xuyên chuột");
            if (!IsVisible) { needed = 0; Show(); }
            Fit();
        }
        else if (IsVisible && !fading)
        {
            fading = true;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            fade.Completed += (_, _) => { if (fading) { Hide(); BeginAnimation(OpacityProperty, null); fading = false; } };
            BeginAnimation(OpacityProperty, fade);
        }
    }
    private static void Put(TextBlock block, string value)
    {
        block.Text = value; block.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    /// <summary>Text must never be cut off. Only grows while shown, so the box does not jump with every sentence.</summary>
    private void Fit()
    {
        if (settings.IsMoving || Handle == 0) return;
        UpdateLayout();
        // The panel itself is limited by the window; its children are measured with unlimited height.
        double height = text.Children.Cast<UIElement>().Sum(child => child.DesiredSize.Height) + box.Padding.Top + box.Padding.Bottom;
        int pixels = (int)Math.Ceiling(height * VisualTreeHelper.GetDpi(this).DpiScaleY);
        if (pixels > needed) { needed = pixels; Place(); }
    }
    public void HideImmediately()
    {
        fading = false; BeginAnimation(OpacityProperty, null); Hide();
        if (settings.IsMoving) Render();
    }
}
