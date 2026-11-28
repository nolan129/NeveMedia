using System.Windows;
using System.Windows.Threading;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Views;

public partial class SubtitledExportWindow : Window
{
    public SubtitledExportViewModel Export { get; }
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    public SubtitledExportWindow(SubtitledExportViewModel export)
    {
        Export = export; InitializeComponent(); DataContext = export;
        timer.Tick += (_, _) => export.RefreshElapsed(); timer.Start();
        Closing += (_, args) =>
        {
            if (!export.IsBusy) return;
            args.Cancel = true;
            if (MessageBox.Show(this, "Tác vụ đang chạy. Hủy xuất an toàn? Sau khi hủy xong, bạn có thể đóng lại.",
                "Xuất video có phụ đề", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                export.Cancel();
        };
        Closed += (_, _) => timer.Stop();
    }
}
