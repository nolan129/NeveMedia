using System.Windows;

namespace NeveMedia.Desktop.Views;

public partial class FloatingRecorderWindow : Window
{
    public FloatingRecorderWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
}
