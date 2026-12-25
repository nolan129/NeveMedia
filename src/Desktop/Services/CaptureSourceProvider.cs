using System.Text;
using System.Security.Cryptography;
using Forms = System.Windows.Forms;

namespace NeveMedia.Desktop.Services;

public sealed class WindowsCaptureSourceProvider : ICaptureSourceProvider
{
    private static string SourceId(string nativeKey) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(nativeKey)).AsSpan(0, 16)).ToString();
    public IReadOnlyList<CaptureSource> GetScreens() => Forms.Screen.AllScreens.Select((screen, index) =>
        new CaptureSource(SourceId(screen.DeviceName), string.Format(UiText.Get("MonitorFormat"), index + 1,
            screen.Bounds.Width, screen.Bounds.Height), CaptureKind.Screen,
            new(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height), NativeTarget: screen.DeviceName)).ToArray();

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
            result.Add(new(SourceId($"{window}:{processId}"), title.ToString(), CaptureKind.Window,
                new(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top), NativeMethods.GetDpiForWindow(window), window.ToString()));
            return true;
        }, 0);
        return result;
    }
}

/// <summary>One more source when there are several screens: all of them in a single picture.</summary>
public static class AllScreensSource
{
    private const string Id = "0b9f2f5e-6c1d-4e0a-9a53-7f1f3f0c6a11";
    public static CaptureSource? From(IReadOnlyList<CaptureSource> screens)
    {
        if (screens.Count < 2) return null;
        var bounds = Capture.DesktopArea.Union(screens.Select(s => s.Bounds).ToArray());
        var primary = screens.FirstOrDefault(s => s.Bounds is { X: 0, Y: 0 }) ?? screens[0];
        return new(Id, UiText.Format("AllScreensFormat", bounds.Width, bounds.Height), CaptureKind.Screen, bounds, primary.Dpi, CaptureSource.AllScreensTarget);
    }
}

public sealed class FakeCaptureSourceProvider : ICaptureSourceProvider
{
    public IReadOnlyList<CaptureSource> GetScreens() => [new("4caa68ba-12a5-431f-aaf3-035f19249db8", UiText.Get("FakeScreen"), CaptureKind.Screen, new(-1920, 0, 1920, 1080), 144, "fake-screen")];
    public IReadOnlyList<CaptureSource> GetWindows() => [new("ac54a0c3-14f3-467d-8f4f-82f8b4b8e6e2", UiText.Get("FakeWindow"), CaptureKind.Window, new(40, 60, 900, 600), NativeTarget: "fake-window")];
}
