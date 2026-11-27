using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services.MediaTools;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class MediaEditorView : UserControl
{
    private MediaEditorViewModel? model;
    public MediaEditorView()
    {
        InitializeComponent();
        Body.DataContext = null;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not EditorViewModel placeholder) return;
            var gateway = MediaEditorGateway.For(placeholder.Shell);
            model = gateway.Editor ?? new MediaEditorViewModel(placeholder.Shell);
            Body.DataContext = model;
        };
        Loaded += (_, _) =>
        {
            if (DataContext is not EditorViewModel placeholder) return;
            var gateway = MediaEditorGateway.For(placeholder.Shell);
            model = gateway.Editor ?? new MediaEditorViewModel(placeholder.Shell);
            Body.DataContext = model; model.TabIndex = placeholder.TabIndex;
            if (gateway.PendingSource is { } pending)
            {
                model.Load(pending, gateway.PendingRange); gateway.PendingSource = null; gateway.PendingRange = null;
            }
            if (Window.GetWindow(this) is { } window) gateway.GuardWindow(window);
            model.Enter();
        };
        Unloaded += (_, _) => model?.Leave();
    }
}
