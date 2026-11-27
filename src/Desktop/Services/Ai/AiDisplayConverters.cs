using System.Globalization;
using System.Windows.Data;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

public sealed class SubtitleTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not long time) return "—";
        long ms = Math.Max(0, time) / 1000;
        return string.Create(CultureInfo.InvariantCulture, $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class AiModelSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is long bytes ?
        bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000d:0.##} GB" : $"{bytes / 1_000_000d:0.##} MB" : "—";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class AiModelStateConverter : IValueConverter
{
    public static string Label(ModelInstallState state) => state switch
    {
        ModelInstallState.Installed => "Đã cài", ModelInstallState.Downloading => "Đang tải",
        ModelInstallState.Verifying => "Đang xác minh", ModelInstallState.Failed => "Lỗi", _ => "Chưa cài"
    };
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is ModelInstallState state ? Label(state) : "—";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
