using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services;

internal static class FloatingRecorderInterop
{
    public static void Attach(FloatingRecorderWindow floating, Window main, Action<string> report)
    {
        var shell = (floating.DataContext as FloatingRecorderViewModel)?.Shell;
        floating.SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(floating).Handle;
            var extendedStyle = NativeMethods.GetWindowLongPtr(handle, -20);
            NativeMethods.SetWindowLongPtr(handle, -20, new(extendedStyle.ToInt64() | 0x08000000L | 0x80L));
            HwndSource.FromHwnd(handle)!.AddHook(Hook);
            bool supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
            bool excluded = supported && NativeMethods.SetWindowDisplayAffinity(handle, 0x11);
            int error = supported ? Marshal.GetLastWin32Error() : 50; // ERROR_NOT_SUPPORTED
            if (excluded)
            {
                excluded = NativeMethods.GetWindowDisplayAffinity(handle, out uint affinity) && affinity == 0x11;
                if (!excluded) error = Marshal.GetLastWin32Error();
            }
            if (!excluded) report(UiText.Format("CaptureExclusionFallback", error));
            Pin();
        };
        // The first placement can cross monitors before WPF has finished its own DPI layout.
        floating.Loaded += (_, _) => Pin();
        if (shell is not null)
        {
            shell.PropertyChanged += NoticeChanged;
            floating.Closed += (_, _) => shell.PropertyChanged -= NoticeChanged;
        }

        void NoticeChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.HasPlatformNotice)) floating.Dispatcher.BeginInvoke(() => floating.Height = RecordingBar.Height(shell));
        }
        void Pin()
        {
            try
            {
                var source = shell?.ActiveRequest is { } request ? request.Region ?? request.Source.Bounds : (PixelRect?)null;
                var area = source is { } recorded ? RecordingBar.WorkArea(recorded)
                    : RecordingBar.Pixels(Forms.Screen.FromHandle(new WindowInteropHelper(main).Handle).WorkingArea);
                var monitor = DesktopSnapshot.GetMonitors().FirstOrDefault(m => m.Bounds.X <= area.X && m.Bounds.Y <= area.Y && m.Bounds.Right >= area.Right && m.Bounds.Bottom >= area.Bottom);
                double scale = (monitor?.DpiX ?? NativeMethods.GetDpiForWindow(new WindowInteropHelper(floating).Handle)) / 96d;
                int Pixels(double dip) => (int)Math.Ceiling(dip * scale);
                CaptureWindowPlacement.Place(floating, CaptureRecordingLayout.Controls(area, Pixels(RecordingBar.FloatingWidth), Pixels(RecordingBar.Height(shell)), Pixels(RecordingBar.Margin)));
            }
            catch (Exception error) { report(UiText.Format("FloatingPlacementFailed", (error as Win32Exception)?.NativeErrorCode ?? error.HResult)); }
        }
        nint Hook(nint window, int message, nint wParam, nint lParam, ref bool handled)
        {
            switch (message)
            {
                case 0x0021: handled = true; return 3; // MA_NOACTIVATE: clicks still reach buttons.
                case 0x0084 when NativeMethods.GetWindowRect(window, out var rect): // WM_NCHITTEST: only the grip drags.
                    int screenX = unchecked((short)(lParam.ToInt64() & 0xffff));
                    if (screenX < rect.Left + RecordingBar.GripWidth * NativeMethods.GetDpiForWindow(window) / 96) { handled = true; return 2; }
                    break;
                case 0x0216: // WM_MOVING: the bar can change screens but never leaves one.
                    var moving = Marshal.PtrToStructure<NativeMethods.Rect>(lParam);
                    var bar = new PixelRect(moving.Left, moving.Top, moving.Right - moving.Left, moving.Bottom - moving.Top);
                    var screen = NativeMethods.GetCursorPos(out var cursor) ? Forms.Screen.FromPoint(new(cursor.X, cursor.Y)) : Forms.Screen.FromHandle(window);
                    bar = CaptureRecordingLayout.Clamp(RecordingBar.Pixels(screen.WorkingArea), bar);
                    Marshal.StructureToPtr(new NativeMethods.Rect { Left = bar.X, Top = bar.Y, Right = bar.Right, Bottom = bar.Bottom }, lParam, false);
                    handled = true; return 1;
                case 0x007E: floating.Dispatcher.BeginInvoke(() => { if (floating.IsLoaded) Pin(); }); break; // WM_DISPLAYCHANGE
            }
            return 0;
        }
    }
}
