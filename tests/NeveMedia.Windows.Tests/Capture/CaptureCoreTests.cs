using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Windows.Tests.Capture;

/// <summary>
/// Load the built Desktop assembly to test its actual pure code without changing this project's references
/// or linking duplicate PixelRect types. Run dotnet build NeveMedia.sln before the Windows suite.
/// </summary>
internal static class CaptureCode
{
    private static readonly Assembly Desktop = Load();
    private static Assembly Load([CallerFilePath] string source = "")
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../.."));
        return Assembly.LoadFrom(Path.Combine(root, "src/Desktop/bin", configuration, "net10.0-windows10.0.19041.0/NeveMedia.Desktop.dll"));
    }
    internal static Type Type(string name) => Desktop.GetType("NeveMedia.Desktop.Services.Capture." + name, true)!;
    internal static object New(string name, params object?[] args) => Activator.CreateInstance(Type(name), args)!;
    internal static object Rect(PixelRect r) => Activator.CreateInstance(Desktop.GetType("NeveMedia.Desktop.Services.PixelRect", true)!, r.X, r.Y, r.Width, r.Height)!;
    internal static object Point(int x, int y) => New("CapturePoint", x, y);
    internal static object Handle(RegionHandle h) => Enum.Parse(Desktop.GetType("NeveMedia.Desktop.Services.RegionHandle", true)!, h.ToString());
    internal static object Tool(string name) => Enum.Parse(Type("AnnotationTool"), name);
    internal static object? Call(string type, string method, params object?[] args) => Type(type).GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);
    internal static object? Get(object value, string property) => value.GetType().GetProperty(property)!.GetValue(value);
    internal static object? Invoke(object value, string method, params object?[] args) => value.GetType().GetMethod(method)!.Invoke(value, args);
    internal static PixelRect Pixels(object? r) => new((int)Get(r!, "X")!, (int)Get(r!, "Y")!, (int)Get(r!, "Width")!, (int)Get(r!, "Height")!);
    internal static Array Array(string type, params object[] values)
    {
        var array = System.Array.CreateInstance(Type(type), values.Length);
        for (int i = 0; i < values.Length; i++) array.SetValue(values[i], i);
        return array;
    }
}

public sealed class CaptureHotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Shift+A", "Ctrl+Shift+A", 6u, 0x41u)]
    [InlineData("Alt+A", "Alt+A", 1u, 0x41u)]
    [InlineData("Ctrl+Alt+F1", "Ctrl+Alt+F1", 3u, 0x70u)]
    [InlineData(" shift + ctrl + a ", "Ctrl+Shift+A", 6u, 0x41u)]
    [InlineData("F24", "F24", 0u, 0x87u)]
    [InlineData("Win+Alt+9", "Alt+Win+9", 9u, 0x39u)]
    [InlineData("Ctrl+PrintScreen", "Ctrl+PrintScreen", 2u, 0x2Cu)]
    [InlineData("Ctrl+PageDown", "Ctrl+PageDown", 2u, 0x22u)]
    public void Parse_and_format_canonical_gestures(string input, string canonical, uint modifiers, uint vk)
    {
        object?[] args = [input, null];
        Assert.True((bool)CaptureCode.Type("CaptureHotkey").GetMethod("TryParse")!.Invoke(null, args)!);
        Assert.Equal(canonical, args[1]!.ToString());
        Assert.Equal(modifiers, Convert.ToUInt32(CaptureCode.Get(args[1]!, "Modifiers")));
        Assert.Equal(vk, CaptureCode.Get(args[1]!, "VirtualKey"));
        object?[] roundTrip = [canonical, null];
        Assert.True((bool)CaptureCode.Type("CaptureHotkey").GetMethod("TryParse")!.Invoke(null, roundTrip)!);
        Assert.Equal(args[1], roundTrip[1]);
    }
    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("A")] [InlineData("9")] [InlineData("Ctrl")] [InlineData("Ctrl+")]
    [InlineData("Ctrl++A")] [InlineData("Ctrl+Ctrl+A")] [InlineData("Ctrl+Alt")] [InlineData("Ctrl+A+B")]
    [InlineData("F0")] [InlineData("F25")] [InlineData("Ctrl+F-1")] [InlineData("Ctrl+Mouse1")] [InlineData("None+A")]
    public void Reject_invalid_gestures(string? input)
    {
        object?[] args = [input, null];
        Assert.False((bool)CaptureCode.Type("CaptureHotkey").GetMethod("TryParse")!.Invoke(null, args)!);
    }
    [Fact] public void Conflict_notice_matches_CAP01_exactly() => Assert.Equal(
        "Phím tắt Ctrl+Shift+A đang bị ứng dụng khác dùng (ví dụ Feishu). Đổi trong Cài đặt > Chụp màn hình.",
        CaptureCode.Call("CaptureHotkey", "ConflictMessage", "Ctrl+Shift+A"));
}

public sealed class CaptureGeometryTests
{
    private static readonly PixelRect Left = new(-1920, 0, 1920, 1200);
    private static PixelRect Geometry(string method, params object?[] args) => CaptureCode.Pixels(CaptureCode.Call("CaptureGeometry", method, args));
    [Theory]
    [InlineData(-2000, -50, 100, 100, -1920, 0, 100, 100)]
    [InlineData(-20, 1190, 101, 51, -101, 1149, 101, 51)]
    [InlineData(-10, 10, 0, 0, -10, 10, 1, 1)]
    [InlineData(0, 0, 9999, 9999, -1920, 0, 1920, 1200)]
    public void Clamp_preserves_single_and_odd_pixels(int x, int y, int w, int h, int ex, int ey, int ew, int eh) =>
        Assert.Equal(new(ex, ey, ew, eh), Geometry("Fit", CaptureCode.Rect(Left), CaptureCode.Rect(new(x, y, w, h))));

    [Theory]
    [InlineData(RegionHandle.NW, 5000, 5000, -501, 399, 1, 1)]
    [InlineData(RegionHandle.N, 0, 5000, -1000, 399, 500, 1)]
    [InlineData(RegionHandle.NE, -5000, 5000, -1000, 399, 1, 1)]
    [InlineData(RegionHandle.E, -5000, 0, -1000, 100, 1, 300)]
    [InlineData(RegionHandle.SE, -5000, -5000, -1000, 100, 1, 1)]
    [InlineData(RegionHandle.S, 0, -5000, -1000, 100, 500, 1)]
    [InlineData(RegionHandle.SW, 5000, -5000, -501, 100, 1, 1)]
    [InlineData(RegionHandle.W, 5000, 0, -501, 100, 1, 300)]
    public void Eight_handles_never_invert_and_keep_one_pixel(RegionHandle handle, int dx, int dy, int x, int y, int w, int h) =>
        Assert.Equal(new(x, y, w, h), Geometry("Resize", CaptureCode.Rect(Left), CaptureCode.Rect(new(-1000, 100, 500, 300)), CaptureCode.Handle(handle), dx, dy));

    [Fact] public void Resize_and_move_remain_on_the_start_monitor()
    {
        Assert.Equal(new(-1000, 100, 1000, 1100), Geometry("Resize", CaptureCode.Rect(Left), CaptureCode.Rect(new(-1000, 100, 500, 300)), CaptureCode.Handle(RegionHandle.SE), 5000, 5000));
        Assert.Equal(new(-500, 900, 500, 300), Geometry("Move", CaptureCode.Rect(Left), CaptureCode.Rect(new(-1000, 100, 500, 300)), 5000, 5000));
    }
    [Fact] public void Reverse_drag_and_cross_screen_drag_are_clipped()
    {
        Assert.Equal(new(-1000, 200, 1000, 200), Geometry("FromDrag", CaptureCode.Rect(Left), CaptureCode.Point(-1000, 200), CaptureCode.Point(1000, 400)));
        Assert.Equal(new(-1920, 0, 920, 200), Geometry("FromDrag", CaptureCode.Rect(Left), CaptureCode.Point(-1000, 200), CaptureCode.Point(-3000, -500)));
    }
    [Theory]
    [InlineData(3, 0, false)] [InlineData(0, -3, false)] [InlineData(2, 2, false)]
    [InlineData(4, 0, true)] [InlineData(0, -4, true)] [InlineData(3, 3, true)]
    public void Drag_threshold_is_four_physical_pixels(int dx, int dy, bool expected) =>
        Assert.Equal(expected, CaptureCode.Call("CaptureGeometry", "IsDrag", CaptureCode.Point(-100, 50), CaptureCode.Point(-100 + dx, 50 + dy)));

    [Theory]
    [InlineData(-1000, 100, RegionHandle.NW)] [InlineData(-750, 100, RegionHandle.N)] [InlineData(-500, 100, RegionHandle.NE)]
    [InlineData(-500, 250, RegionHandle.E)] [InlineData(-500, 400, RegionHandle.SE)] [InlineData(-750, 400, RegionHandle.S)]
    [InlineData(-1000, 400, RegionHandle.SW)] [InlineData(-1000, 250, RegionHandle.W)]
    [InlineData(-750, 250, RegionHandle.Move)] [InlineData(-1200, 50, RegionHandle.None)]
    public void Hit_test_selects_all_handles_and_interior(int x, int y, RegionHandle expected) =>
        Assert.Equal(expected.ToString(), CaptureCode.Call("CaptureGeometry", "HitTest", CaptureCode.Rect(new(-1000, 100, 500, 300)), CaptureCode.Point(x, y), 6.0)!.ToString());

    [Fact] public void Topmost_window_wins_and_is_cut_to_monitor()
    {
        var front = CaptureCode.New("CaptureWindow", new nint(1), CaptureCode.Rect(new(-500, -100, 800, 600)));
        var behind = CaptureCode.New("CaptureWindow", new nint(2), CaptureCode.Rect(new(-1000, 0, 1200, 1000)));
        var windows = CaptureCode.Array("CaptureWindow", front, behind);
        Assert.Equal(new(-500, 0, 500, 500), Geometry("Detect", windows, CaptureCode.Rect(Left), CaptureCode.Point(-200, 100)));
        Assert.Equal(new(-1000, 0, 1000, 1000), Geometry("Detect", windows, CaptureCode.Rect(Left), CaptureCode.Point(-800, 500)));
        Assert.Equal(Left, Geometry("Detect", windows, CaptureCode.Rect(Left), CaptureCode.Point(-1800, 500)));
    }
    [Fact] public void Half_open_rectangles_do_not_leak_onto_adjacent_monitor()
    {
        Assert.True((bool)CaptureCode.Call("CaptureGeometry", "Contains", CaptureCode.Rect(Left), CaptureCode.Point(-1, 0))!);
        Assert.False((bool)CaptureCode.Call("CaptureGeometry", "Contains", CaptureCode.Rect(Left), CaptureCode.Point(0, 0))!);
        Assert.Null(CaptureCode.Call("CaptureGeometry", "Intersect", CaptureCode.Rect(Left), CaptureCode.Rect(new(0, 0, 1920, 1200))));
    }
    [Theory]
    [InlineData(-1000, 100, 500, 300, -800, 408)] // below, right-aligned
    [InlineData(-1000, 950, 500, 210, -800, 902)] // above
    [InlineData(-1900, 0, 1800, 1200, -400, 1152)] // inside
    public void Toolbar_prefers_below_then_above_then_inside(int x, int y, int w, int h, int ex, int ey) =>
        Assert.Equal(new(ex, ey, 300, 40), Geometry("PlaceToolbar", CaptureCode.Rect(Left), CaptureCode.Rect(new(x, y, w, h)), 300, 40, 8));
    [Fact] public void Toolbar_never_crosses_monitor_edges() =>
        Assert.Equal(Left, Geometry("PlaceToolbar", CaptureCode.Rect(Left), CaptureCode.Rect(new(-1920, 0, 1, 1)), 3000, 2000, 8));
}

public sealed class CaptureAnnotationTests
{
    private static object Shape(string tool = "Rectangle", int number = 0) => CaptureCode.New("AnnotationObject", CaptureCode.Tool(tool),
        CaptureCode.Array("CapturePoint", CaptureCode.Point(1, 2), CaptureCode.Point(31, 19)), CaptureCode.New("AnnotationStyle"), "", number);
    [Fact] public void Undo_removes_last_committed_gesture_and_can_be_reused()
    {
        object document = CaptureCode.New("AnnotationDocument"), first = Shape(), last = Shape("Arrow");
        Assert.False((bool)CaptureCode.Invoke(document, "Undo")!);
        CaptureCode.Invoke(document, "Add", first); CaptureCode.Invoke(document, "Add", last);
        Assert.True((bool)CaptureCode.Get(document, "CanUndo")!);
        Assert.True((bool)CaptureCode.Invoke(document, "Undo")!);
        Assert.Equal(first, ((IList)CaptureCode.Get(document, "Objects")!)[0]);
        Assert.Single((IEnumerable)CaptureCode.Get(document, "Objects")!);
        CaptureCode.Invoke(document, "Add", last); CaptureCode.Invoke(document, "Undo"); CaptureCode.Invoke(document, "Undo");
        Assert.False((bool)CaptureCode.Get(document, "CanUndo")!);
        Assert.Empty((IEnumerable)CaptureCode.Get(document, "Objects")!);
    }
    [Fact] public void Numbering_tracks_undo_and_clear()
    {
        var document = CaptureCode.New("AnnotationDocument");
        Assert.Equal(1, CaptureCode.Get(document, "NextNumber"));
        CaptureCode.Invoke(document, "Add", Shape("NumberTag", 1)); CaptureCode.Invoke(document, "Add", Shape("NumberTag", 2));
        Assert.Equal(3, CaptureCode.Get(document, "NextNumber")); CaptureCode.Invoke(document, "Undo");
        Assert.Equal(2, CaptureCode.Get(document, "NextNumber")); CaptureCode.Invoke(document, "Clear");
        Assert.Equal(1, CaptureCode.Get(document, "NextNumber")); Assert.False((bool)CaptureCode.Invoke(document, "Undo")!);
    }
    [Fact] public void Committed_points_are_copied_and_readonly()
    {
        var points = CaptureCode.Array("CapturePoint", CaptureCode.Point(1, 2));
        var shape = CaptureCode.New("AnnotationObject", CaptureCode.Tool("Freehand"), points, CaptureCode.New("AnnotationStyle"), "", 0);
        points.SetValue(CaptureCode.Point(500, 500), 0);
        var saved = (IList)CaptureCode.Get(shape, "Points")!;
        Assert.Equal(1, CaptureCode.Get(saved[0]!, "X")); Assert.True(saved.IsReadOnly);
    }
    [Fact] public void Blank_text_does_not_consume_undo()
    {
        var document = CaptureCode.New("AnnotationDocument"); CaptureCode.Invoke(document, "Add", Shape("Text"));
        Assert.False((bool)CaptureCode.Get(document, "CanUndo")!);
    }
    [Theory] [InlineData("png", "NeveMedia_20261202_090507.png")] [InlineData("jpg", "NeveMedia_20261202_090507.jpg")]
    public void Filename_uses_local_time_and_requested_format(string format, string expected) =>
        Assert.Equal(expected, CaptureCode.Call("CaptureFileName", "Create", new DateTime(2026, 12, 2, 9, 5, 7), format));
}
