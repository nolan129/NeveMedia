using System.Windows;
using Microsoft.Win32;

namespace NeveMedia.Desktop.Services;

public static class UiText
{
    public static string Get(string key) => (string)System.Windows.Application.Current.FindResource(key);
    public static string Format(string key, params object[] values) => string.Format(Get(key), values);
}

public sealed class UserInteraction : IUserInteraction
{
    public bool Confirm(string messageKey) => MessageBox.Show(System.Windows.Application.Current.MainWindow,
        UiText.Get(messageKey), UiText.Get("AppName"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
        MessageBoxResult.No) == MessageBoxResult.Yes;
    public string? ChooseSavePath()
    {
        SaveFileDialog dialog = new() { Title = UiText.Get("FakeSaveTitle"), Filter = UiText.Get("Mp4Filter"),
            FileName = $"Screen_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mp4", AddExtension = true, OverwritePrompt = true };
        return dialog.ShowDialog(System.Windows.Application.Current.MainWindow) == true ? dialog.FileName : null;
    }
    public void ShowMain()
    {
        var window = System.Windows.Application.Current.MainWindow;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
