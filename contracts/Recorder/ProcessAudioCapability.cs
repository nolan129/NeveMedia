namespace NeveMedia.Recorder.Protocol;

public static class ProcessAudioCapability
{
    public const int MinimumWindowsBuild = 20348;
    public static int CurrentWindowsBuild => OperatingSystem.IsWindows() ? Environment.OSVersion.Version.Build : 0;
    public static bool IsSupported(int windowsBuild) => windowsBuild >= MinimumWindowsBuild;
    public static string? UnavailableReason(int windowsBuild, bool hasApplications) => !IsSupported(windowsBuild)
        ? $"Thu âm ứng dụng cần Windows build {MinimumWindowsBuild} trở lên (hiện tại: {windowsBuild})."
        : !hasApplications ? "Chưa có ứng dụng khả dụng. Mở ứng dụng rồi nhấn Làm mới nguồn." : null;
}
