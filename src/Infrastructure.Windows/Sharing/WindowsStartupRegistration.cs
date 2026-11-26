using Microsoft.Win32;

namespace NeveMedia.Infrastructure.Windows.Sharing;

public interface IStartupRegistration
{
    bool IsEnabled { get; }
    void SetEnabled(bool enabled);
}
public interface IStartupValueStore
{
    string? Read(string name);
    void Write(string name, string command);
    void Remove(string name);
}

/// <summary>Manages only this application's value in the current user's Run key. Never requests elevation.</summary>
public sealed class WindowsStartupRegistration(IStartupValueStore values, string executablePath) : IStartupRegistration
{
    public const string ValueName = "NeveMedia";
    public bool IsEnabled => !string.IsNullOrWhiteSpace(values.Read(ValueName));
    public void SetEnabled(bool enabled)
    {
        if (!enabled) { values.Remove(ValueName); return; }
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Contains('"') || executablePath.Contains('\0') ||
            !string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executablePath))
            throw new FileNotFoundException("Không tìm thấy executable Windows để đăng ký khởi động.", executablePath);
        values.Write(ValueName, "\"" + Path.GetFullPath(executablePath) + "\"");
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class RegistryStartupValueStore : IStartupValueStore
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public string? Read(string name)
    {
        EnsureWindows();
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }
    public void Write(string name, string command)
    {
        EnsureWindows();
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        key.SetValue(name, command, RegistryValueKind.String);
        key.Flush();
    }
    public void Remove(string name)
    {
        EnsureWindows();
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
        key?.Flush();
    }
    private static void EnsureWindows()
    { if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows startup registration requires Windows."); }
}
