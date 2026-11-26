using System.Text;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services;

public sealed class WindowsCaptureSourceProvider : ICaptureSourceProvider
{
    public IReadOnlyList<CaptureSource> GetScreens() => Forms.Screen.AllScreens.Select((screen, index) =>
        new CaptureSource(screen.DeviceName, string.Format(UiText.Get("MonitorFormat"), index + 1,
            screen.Bounds.Width, screen.Bounds.Height), CaptureKind.Screen,
            new(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height))).ToArray();

    public IReadOnlyList<CaptureSource> GetWindows()
    {
        List<CaptureSource> result = [];
        NativeMethods.EnumWindows((window, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(window, out uint processId);
            if (processId == Environment.ProcessId || !NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window)) return true;
            StringBuilder title = new(512);
            NativeMethods.GetWindowText(window, title, title.Capacity);
            if (title.Length == 0 || !NativeMethods.GetWindowRect(window, out var bounds) || bounds.Right - bounds.Left < 2 || bounds.Bottom - bounds.Top < 2) return true;
            result.Add(new(window.ToString(), title.ToString(), CaptureKind.Window,
                new(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top), NativeMethods.GetDpiForWindow(window)));
            return true;
        }, 0);
        return result;
    }
}

public sealed class FakeCaptureSourceProvider : ICaptureSourceProvider
{
    public IReadOnlyList<CaptureSource> GetScreens() => [new("fake-screen", UiText.Get("FakeScreen"), CaptureKind.Screen, new(-1920, 0, 1920, 1080), 144)];
    public IReadOnlyList<CaptureSource> GetWindows() => [new("fake-window", UiText.Get("FakeWindow"), CaptureKind.Window, new(40, 60, 900, 600))];
}
