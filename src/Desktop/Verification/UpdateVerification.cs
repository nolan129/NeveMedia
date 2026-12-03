using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Application.Update;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;

namespace NeveMedia.Desktop.Verification;

internal static class UpdateVerification
{
    private sealed class PreviewService : IUpdateService
    {
        public string CurrentVersion => "1.0.0";
        public string CheckStatus => "Có bản 2.0.0. Chữ ký phát hành hợp lệ.";
        public Task<UpdateRelease?> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<UpdateRelease?>(new("2.0.0", string.Concat(Enumerable.Repeat("• Cải thiện quay màn hình và phụ đề tiếng Việt.\n• Sửa lỗi và tăng độ ổn định.\n", 40)), 128));
        public Task DownloadAsync(UpdateRelease release, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Render fixture never downloads or runs an installer.");
        public Task<FileStream> OpenInstallerAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Render fixture.");
    }
    internal static async Task Run(string output, MainViewModel shell, bool render, Action<bool, string> check)
    {
        using var model = new UpdateViewModel(new PreviewService(), _ => Task.CompletedTask, (_, _) => Task.CompletedTask, () => null);
        model.Initialize(new()); await model.CheckCommand.ExecuteAsync();
        check(model.CheckOnStartup && model.CanInstall && model.VersionChange == "1.0.0 → 2.0.0", "Update view model default startup and version transition");
        if (!render) return;
        string bindings = Path.Combine(output, "update-bindings.log");
        using var listener = new TextWriterTraceListener(bindings);
        var trace = PresentationTraceSources.DataBindingSource; var previous = trace.Switch.Level;
        trace.Listeners.Add(listener); trace.Switch.Level = SourceLevels.Warning;
        try
        {
            foreach (var size in new[] { new Size(640, 560), new Size(480, 420) })
            {
                var prompt = new UpdatePromptWindow { DataContext = model, Width = size.Width, Height = size.Height,
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                try
                {
                    prompt.Show(); await Idle(prompt);
                    check(DesktopVerification.HasWindowButtons(prompt), $"UpdatePromptWindow HasWindowButtons {size.Width}");
                    var notes = Walk(prompt).OfType<TextBlock>().Single(t => t.Text == model.ReleaseNotes);
                    check(notes.ActualWidth > 0 && Walk(prompt).OfType<ScrollViewer>().Any(s => s.ScrollableHeight > 0), $"Update notes scroll {size.Width}");
                    foreach (var button in Walk(prompt).OfType<Button>().Where(b => b.Content is string s && s is "Cập nhật ngay" or "Hủy" or "Để sau"))
                    {
                        var bounds = button.TransformToAncestor(prompt).TransformBounds(new Rect(button.RenderSize));
                        check(bounds.Left >= 0 && bounds.Right <= prompt.ActualWidth && bounds.Bottom <= prompt.ActualHeight,
                            $"Update action fits {button.Content} {size.Width}");
                    }
                    Save(prompt, Path.Combine(output, $"update-prompt-{size.Width}.png"));
                }
                finally { prompt.Close(); }
            }
            foreach (int width in new[] { 820, 1000 })
            {
                var settings = new SettingsViewModel(shell); settings.ConfigureUpdate(model); settings.SelectTab("about");
                var window = new SettingsWindow { DataContext = settings, Width = width, Height = 780,
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                try
                {
                    window.Show(); await Idle(window);
                    check(DesktopVerification.HasWindowButtons(window), $"Update About HasWindowButtons {width}");
                    foreach (string caption in new[] { "Kiểm tra cập nhật", "Cập nhật ngay", "Xem trên GitHub" })
                        check(Walk(window).OfType<Button>().Any(b => Equals(b.Content, caption) && b.IsVisible && b.IsEnabled), $"Update About action {caption} {width}");
                    check(Walk(window).OfType<CheckBox>().Any(c => Equals(c.Content, "Kiểm tra cập nhật khi mở app") && c.IsChecked == true), $"Update startup toggle {width}");
                    check(!Walk(window).OfType<TextBox>().Any(t => t.IsVisible && t.Text.Contains("https://")), $"Update About has no source URL {width}");
                    Save(window, Path.Combine(output, $"update-about-{width}.png"));
                }
                finally { window.Close(); }
            }
            listener.Flush(); check(new FileInfo(bindings).Length == 0, "Update zero WPF binding warnings");
        }
        finally { trace.Listeners.Remove(listener); trace.Switch.Level = previous; }
    }
    private static async Task Idle(Window window) { window.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(100); window.UpdateLayout(); }
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var d in Walk(child)) yield return d; }
    }
    private static void Save(Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render((Visual)window.Content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
