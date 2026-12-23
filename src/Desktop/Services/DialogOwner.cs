using System.Windows;

namespace NeveMedia.Desktop.Services;

/// <summary>What a modal dialog belongs to: the window the user is working in, which may be a tool window without the main window.</summary>
public static class DialogOwner
{
    public static Window? Current => System.Windows.Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ??
        System.Windows.Application.Current.MainWindow;
}
