using System.Linq.Expressions;
using System.Reflection;
using Window = System.Windows.Window;
using NeveMedia.Desktop.Services;
using NeveMedia.Windows.Tests;
using NeveMedia.Windows.Tests.Capture;

namespace NeveMedia.Tests;

// Like CaptureCode, exercise the built Desktop assembly so placement uses the actual capture helpers.
internal static class BorderCode
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    internal static Type Type(string name) => LiveUiDesktop.Type("Services." + name);
    internal static object Rect(PixelRect rectangle) => CaptureCode.Rect(rectangle);
    internal static PixelRect Pixels(object rectangle) => CaptureCode.Pixels(rectangle);
    internal static object? Get(object instance, string name) => instance.GetType().GetProperty(name, Instance)!.GetValue(instance);
    internal static object? Invoke(object instance, string name, params object?[] args) => instance.GetType().GetMethod(name, Instance)!.Invoke(instance, args);
    internal static object? Layout(string method, params object?[] args) => Type("RecordingBorderLayout")
        .GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args);
    internal static Window Window(PixelRect rectangle, string text, uint dpi = 96) =>
        (Window)Activator.CreateInstance(Type("RecordingBorderWindow"), Rect(rectangle), text, (nint)0, dpi)!;
    internal static object Monitor(string device, PixelRect bounds, uint dpiX = 96, uint dpiY = 96) =>
        CaptureCode.New("CaptureMonitor", device, Rect(bounds), dpiX, dpiY);
    internal static Array Monitors(params object[] monitors) => CaptureCode.Array("CaptureMonitor", monitors);
    internal static object Request(CaptureKind kind, PixelRect screen, PixelRect? region = null, string device = "left")
    {
        var source = Activator.CreateInstance(Type("CaptureSource"), "source", "Source", Enum.ToObject(Type("CaptureKind"), (int)kind), Rect(screen), 120u, device)!;
        var constructor = Type("RecordingRequest").GetConstructors().Single();
        object?[] args = ["session", source, region is { } r ? Rect(r) : null, 1920, 1080, 30, 4000, 128, false, false, true, "", "", true, false, null, null];
        return constructor.Invoke(args);
    }
    internal static (PixelRect Rectangle, uint Dpi)? Source(object request, params object[] monitors)
    {
        var result = Layout("Source", request, Monitors(monitors));
        return result is null ? null : (Pixels(result.GetType().GetField("Item1")!.GetValue(result)!), (uint)result.GetType().GetField("Item2")!.GetValue(result)!);
    }
    internal static object Controller(Func<object> readDisplays)
    {
        var constructor = Type("RecordingBorderController").GetConstructors(Instance).Single();
        var delegateType = constructor.GetParameters()[0].ParameterType;
        var reader = Expression.Lambda(delegateType,
            Expression.Convert(Expression.Invoke(Expression.Constant(readDisplays)), delegateType.GenericTypeArguments[0])).Compile();
        return constructor.Invoke([reader]);
    }
}

public sealed class RecordingBorderLayoutTests
{
    private static readonly PixelRect Screen = new(-1920, -317, 1920, 1200);
    private static readonly PixelRect Region = new(-1801, -280, 1001, 777);

    [Theory]
    [InlineData(96u)] [InlineData(120u)] [InlineData(144u)] [InlineData(168u)] [InlineData(192u)]
    public void Screen_follows_device_bounds_and_dpi_instead_of_stale_request(uint dpi)
    {
        var next = new PixelRect(320, -1200, 2560, 1440);
        var result = BorderCode.Source(BorderCode.Request(CaptureKind.Screen, Screen),
            BorderCode.Monitor("other", Screen), BorderCode.Monitor("LEFT", next, dpi, dpi));
        Assert.Equal(next, result!.Value.Rectangle); Assert.Equal(dpi, result.Value.Dpi);
    }

    [Theory]
    [InlineData(96u)] [InlineData(120u)] [InlineData(144u)] [InlineData(168u)] [InlineData(192u)]
    public void Region_keeps_monitor_local_physical_crop_when_origin_resolution_or_dpi_changes(uint dpi)
    {
        var moved = new PixelRect(400, -1440, 2560, 1440);
        var result = BorderCode.Source(BorderCode.Request(CaptureKind.Region, Screen, Region), BorderCode.Monitor("left", moved, dpi, dpi));
        Assert.Equal(new(519, -1403, 1001, 777), result!.Value.Rectangle);
        Assert.Equal(dpi, result.Value.Dpi);
    }

    [Fact]
    public void Region_closes_instead_of_clamping_or_scaling_crop_after_resolution_shrinks()
    {
        var request = BorderCode.Request(CaptureKind.Region, Screen, Region);
        Assert.Null(BorderCode.Source(request, BorderCode.Monitor("left", new(0, 0, 1119, 1200))));
        Assert.Null(BorderCode.Source(request, BorderCode.Monitor("left", new(0, 0, 1920, 813))));
        Assert.Equal(Region, BorderCode.Source(request, BorderCode.Monitor("left", Screen))!.Value.Rectangle);
    }

    [Theory]
    [InlineData(CaptureKind.Screen)] [InlineData(CaptureKind.Region)]
    public void Removed_source_closes_even_if_another_monitor_has_identical_bounds(CaptureKind kind)
    {
        var request = BorderCode.Request(kind, Screen, Region);
        Assert.Null(BorderCode.Source(request));
        Assert.Null(BorderCode.Source(request, BorderCode.Monitor("replacement", Screen)));
    }

    [Fact]
    public void Unrelated_monitor_changes_and_enumeration_order_do_not_move_source()
    {
        var request = BorderCode.Request(CaptureKind.Region, Screen, Region);
        var source = BorderCode.Monitor("left", Screen, 120, 120);
        Assert.Equal(BorderCode.Source(request, source, BorderCode.Monitor("right", new(0, 0, 2560, 1440))),
            BorderCode.Source(request, BorderCode.Monitor("right", new(100, 200, 1920, 1080), 192, 192), source));
    }

    [Theory]
    [InlineData(1.0, 1.0, 3, 3)] [InlineData(1.25, 1.5, 4, 5)]
    [InlineData(1.75, 2.0, 6, 6)] [InlineData(2.0, 1.25, 6, 4)]
    public void Fallback_frame_is_entirely_outside_physical_crop_with_independent_axis_dpi(double x, double y, int padX, int padY)
    {
        var result = BorderCode.Pixels(BorderCode.Layout("FrameBounds", BorderCode.Rect(Region), false, x, y)!);
        Assert.Equal(new(Region.X - padX, Region.Y - padY, Region.Width + padX * 2, Region.Height + padY * 2), result);
        Assert.Equal(Region, BorderCode.Pixels(BorderCode.Layout("FrameBounds", BorderCode.Rect(Region), true, x, y)!));
    }

    [Fact]
    public void Window_destination_uses_largest_overlap_and_changes_dpi_after_crossing_seam()
    {
        var left = BorderCode.Monitor("left", Screen, 120, 120);
        var right = BorderCode.Monitor("right", new(0, 0, 2560, 1440), 192, 192);
        var monitors = BorderCode.Monitors(left, right);
        Assert.Same(left, BorderCode.Layout("Destination", BorderCode.Rect(new(-501, 50, 601, 301)), monitors));
        Assert.Same(right, BorderCode.Layout("Destination", BorderCode.Rect(new(-100, 50, 601, 301)), monitors));
        Assert.Null(BorderCode.Layout("Destination", BorderCode.Rect(new(9000, 9000, 601, 301)), monitors));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Closed_or_failed_source_is_not_retried_by_pause_resume_but_hide_allows_new_attempt(bool readFails)
    {
        int reads = 0;
        var controller = BorderCode.Controller(() => { reads++; return readFails ? throw new InvalidOperationException("display enumeration failed") : BorderCode.Monitors(); });
        var request = BorderCode.Request(CaptureKind.Screen, Screen);
        try
        {
            BorderCode.Invoke(controller, "Show", request);
            BorderCode.Invoke(controller, "SetPaused", true);
            BorderCode.Invoke(controller, "Show", request);
            BorderCode.Invoke(controller, "SetPaused", false);
            Assert.Null(BorderCode.Get(controller, "CurrentWindow")); Assert.Equal(1, reads);
            BorderCode.Invoke(controller, "Show", BorderCode.Request(CaptureKind.Screen, Screen));
            Assert.Equal(2, reads);
            BorderCode.Invoke(controller, "Hide"); BorderCode.Invoke(controller, "Hide");
            BorderCode.Invoke(controller, "Show", request);
            Assert.Equal(3, reads);
        }
        finally { BorderCode.Invoke(controller, "Dispose"); }
    }
}
