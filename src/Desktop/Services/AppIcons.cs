namespace NeveMedia.Desktop.Services;

/// <summary>Application icon (violet play button) shared by the tray and other native surfaces.</summary>
internal static class AppIcons
{
    private static readonly Uri IconUri = new("pack://application:,,,/Assets/NeveMedia.ico");

    /// <summary>Small-icon size for the current DPI; falls back to the stock icon if the resource is unavailable.</summary>
    public static System.Drawing.Icon Tray()
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(IconUri);
            if (info is not null)
            {
                using var stream = info.Stream;
                return new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { System.Diagnostics.Debug.WriteLine("Tray icon unavailable: " + error.Message); }
        return System.Drawing.SystemIcons.Application;
    }
}
