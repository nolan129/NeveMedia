using System.IO;
using Microsoft.Win32;
using NeveMedia.Application.Sharing;

namespace NeveMedia.Desktop.Services.Sharing;

public sealed class NativeSaveFileDialog : ISaveFileDialog
{
    public async Task<SaveSelection?> ChooseAsync(string suggestedFileName, CancellationToken cancellationToken = default)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher ??
            throw new InvalidOperationException("Save dialog requires the desktop UI dispatcher.");
        return await dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(suggestedFileName).ToLowerInvariant();
            bool subtitle = extension is ".srt" or ".vtt" or ".txt", gif = extension == ".gif";
            var dialog = new SaveFileDialog
            {
                FileName = suggestedFileName,
                Filter = subtitle ? $"Phụ đề {extension[1..].ToUpperInvariant()} (*{extension})|*{extension}" : gif ? "Ảnh động GIF (*.gif)|*.gif" : "MP4 video (*.mp4)|*.mp4",
                DefaultExt = subtitle || gif ? extension : ".mp4",
                AddExtension = true, OverwritePrompt = false, CheckPathExists = true,
                Title = subtitle ? "Xuất phụ đề" : gif ? "Lưu GIF vào máy" : "Lưu video vào máy"
            };
            var owner = System.Windows.Application.Current.MainWindow;
            var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (result != true) return null;
            var overwrite = File.Exists(dialog.FileName);
            if (overwrite)
            {
                // Consent must be explicit, never inferred from a racy File.Exists after the native prompt.
                var message = $"File \"{Path.GetFileName(dialog.FileName)}\" đã tồn tại. Ghi đè file này?";
                var confirmed = owner is null
                    ? System.Windows.MessageBox.Show(message, "Xác nhận ghi đè", System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No)
                    : System.Windows.MessageBox.Show(owner, message, "Xác nhận ghi đè", System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No);
                if (confirmed != System.Windows.MessageBoxResult.Yes) return null;
            }
            // If another file appears later, overwrite=false makes the final rename fail safely.
            return new SaveSelection(dialog.FileName, overwrite);
        }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
    }
}
