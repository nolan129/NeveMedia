using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace NeveMedia.Desktop.Services;

public static class DragBehavior
{
    public static readonly DependencyProperty ProviderProperty = DependencyProperty.RegisterAttached("Provider",
        typeof(IDragPayloadProvider), typeof(DragBehavior), new PropertyMetadata(null, ProviderChanged));
    private static readonly DependencyProperty StartPointProperty = DependencyProperty.RegisterAttached("StartPoint", typeof(Point?), typeof(DragBehavior));
    public static void SetProvider(DependencyObject element, IDragPayloadProvider? value) => element.SetValue(ProviderProperty, value);
    public static IDragPayloadProvider? GetProvider(DependencyObject element) => (IDragPayloadProvider?)element.GetValue(ProviderProperty);
    private static void ProviderChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not UIElement target) return;
        target.PreviewMouseLeftButtonDown -= MouseDown; target.PreviewMouseMove -= MouseMove; target.PreviewMouseLeftButtonUp -= MouseUp;
        if (args.NewValue is null) return;
        target.PreviewMouseLeftButtonDown += MouseDown; target.PreviewMouseMove += MouseMove; target.PreviewMouseLeftButtonUp += MouseUp;
    }
    private static void MouseDown(object sender, MouseButtonEventArgs e)
    { var target = (UIElement)sender; target.SetValue(StartPointProperty, e.GetPosition(target)); }
    private static void MouseUp(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ClearValue(StartPointProperty);
    private static void MouseMove(object sender, MouseEventArgs e)
    {
        var target = (UIElement)sender;
        if (e.LeftButton != MouseButtonState.Pressed) { target.ClearValue(StartPointProperty); return; }
        if (target.GetValue(StartPointProperty) is not Point start || GetProvider(target) is not { } provider) return;
        Point current = e.GetPosition(target);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        target.ClearValue(StartPointProperty);
        ShareDragPayload? payload = null;
        try
        {
            payload = provider.PrepareDrag();
            if (payload is null || payload.IsSimulated) return;
            if (payload.Paths.Count != 1) throw new InvalidOperationException("Chỉ kéo một video đã hoàn tất.");
            if (payload.Paths.Any(p => !Path.IsPathFullyQualified(p) || !File.Exists(p))) throw new IOException(UiText.Get("SourceMissing"));
            StringCollection files = []; files.AddRange(payload.Paths.ToArray());
            DataObject data = new(); data.SetFileDropList(files);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1u)), false);
            // Completion only means the OLE operation ended; never infer sent/uploaded or delete.
            DragDrop.DoDragDrop(target, data, DragDropEffects.Copy);
        }
        catch (Exception error) { provider.ReportDragFailure(error); }
        finally
        {
            try { payload?.Lifetime?.Dispose(); }
            catch (Exception error) { provider.ReportDragFailure(error); }
        }
    }
}
