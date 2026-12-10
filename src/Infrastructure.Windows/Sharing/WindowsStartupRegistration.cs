using Microsoft.Win32;

namespace NeveMedia.Infrastructure.Windows.Sharing;

public interface IStartupRegistration
{
    bool IsEnabled { get; }
    /// <summary>When true the startup command carries <c>--tray</c>, so the app starts hidden in the system tray.</summary>
    bool StartInTray { get; set; }
    void SetEnabled(bool enabled);
    /// <summary>
    /// Rewrites an existing startup entry when it no longer matches what the app would write now (older versions wrote no
    /// <c>--tray</c>, or the install folder changed). Never creates an entry that the user did not enable.
    /// </summary>
    void Refresh();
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
    public const string TrayArgument = "--tray";
    public bool StartInTray { get; set; }
    public bool IsEnabled => !string.IsNullOrWhiteSpace(values.Read(ValueName));
    public void SetEnabled(bool enabled)
    {
        if (!enabled) { values.Remove(ValueName); return; }
        values.Write(ValueName, ExpectedCommand());
    }
    public void Refresh()
    {
        string? current = values.Read(ValueName);
        if (string.IsNullOrWhiteSpace(current)) return;
        string expected = ExpectedCommand();
        if (string.Equals(current, expected, StringComparison.Ordinal)) return;
        // Only heal an entry that belongs to this very executable (or whose target is gone, e.g. the install folder moved).
        // Another copy of the app that happens to be running (a dev build, a portable folder) must never hijack the user's startup entry.
        string? target = TargetOf(current);
        if (target is not null && File.Exists(target) &&
            !string.Equals(Path.GetFullPath(target), Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase)) return;
        values.Write(ValueName, expected);
    }
    private static string? TargetOf(string command)
    {
        command = command.Trim();
        if (command.Length == 0) return null;
        if (command[0] == '"') { int end = command.IndexOf('"', 1); return end > 1 ? command[1..end] : null; }
        int space = command.IndexOf(' ');
        return space < 0 ? command : command[..space];
    }
    private string ExpectedCommand()
    {
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Contains('"') || executablePath.Contains('\0') ||
            !string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executablePath))
            throw new FileNotFoundException("Không tìm thấy executable Windows để đăng ký khởi động.", executablePath);
        return "\"" + Path.GetFullPath(executablePath) + "\"" + (StartInTray ? " " + TrayArgument : "");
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
