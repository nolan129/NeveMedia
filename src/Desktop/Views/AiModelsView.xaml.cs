using System.Windows;
using System.Windows.Controls;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class AiModelsView : UserControl
{
    private AiModelsViewModel? model;
    public AiModelsView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (model is null && DataContext is SettingsViewModel settings) Bind(SubtitleGateway.For(settings.Shell).ModelsPage ?? new(settings.Shell));
            if (model is not null && !model.State.IsBusy) { await model.State.RefreshAsync(); await model.State.ProbeAsync(); }
        };
    }
    public void Bind(AiModelsViewModel value) { model?.Dispose(); model = value; Page.DataContext = value; }
}
