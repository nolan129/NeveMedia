using System.Collections.ObjectModel;

namespace NeveMedia.Desktop.Services.Capture;

public enum AnnotationTool { None, Rectangle, Oval, Line, Arrow, Freehand, Text, NumberTag, Mosaic, Highlighter }
public readonly record struct AnnotationStyle(uint Argb = 0xFFFF4040, double Width = 3, double FontSize = 24, int MosaicSize = 12)
{
    public AnnotationStyle() : this(0xFFFF4040, 3, 24, 12) { }
}

/// <summary>Immutable command in crop-relative physical pixels. Shared by overlay and future long-image editor.</summary>
public sealed record AnnotationObject
{
    public AnnotationTool Tool { get; }
    public ReadOnlyCollection<CapturePoint> Points { get; }
    public AnnotationStyle Style { get; }
    public string Text { get; }
    public int Number { get; }
    public int TextWrapWidth { get; init; }
    public AnnotationObject(AnnotationTool tool, IEnumerable<CapturePoint> points, AnnotationStyle style, string text = "", int number = 0)
    { Tool = tool; Points = Array.AsReadOnly(points.ToArray()); Style = style; Text = text; Number = number; }
}

public sealed class AnnotationDocument
{
    public string? WatermarkText { get; set; }
    private readonly List<AnnotationObject> objects = [];
    private readonly Stack<AnnotationObject> undo = [];
    public IReadOnlyList<AnnotationObject> Objects { get; }
    public AnnotationDocument() => Objects = objects.AsReadOnly();
    public bool CanUndo => undo.Count != 0;
    public int NextNumber => objects.Where(o => o.Tool == AnnotationTool.NumberTag).Select(o => o.Number).DefaultIfEmpty(0).Max() + 1;
    public void Add(AnnotationObject item)
    {
        if (item.Tool == AnnotationTool.None || item.Points.Count == 0 || item.Tool == AnnotationTool.Text && string.IsNullOrWhiteSpace(item.Text)) return;
        objects.Add(item); undo.Push(item);
    }
    public bool Undo()
    {
        if (!undo.TryPop(out var last)) return false;
        objects.Remove(last); return true;
    }
    public void Clear() { objects.Clear(); undo.Clear(); WatermarkText = null; }
}
