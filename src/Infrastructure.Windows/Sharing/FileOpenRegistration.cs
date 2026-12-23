using System.Security;
using Microsoft.Win32;

namespace NeveMedia.Infrastructure.Windows.Sharing;

/// <summary>
/// "Open with NeveMedia" is stored by Windows per user with the full path of the executable that was chosen. After a reinstall into
/// another folder that path is dead and double-clicking a video fails; this points it at the current installation again.
/// </summary>
public sealed class FileOpenRegistration(Func<string, string?> read, Action<string, string> write, string playerPath)
{
    /// <summary>Executables of this application that a user can have chosen in "Open with".</summary>
    public static readonly IReadOnlyList<string> Executables = ["NeveMedia.Desktop.exe", "NeveMediaPlayer.exe"];

    /// <summary>
    /// Repairs only entries that already exist and whose target is gone: never creates one, and never takes over from another
    /// existing copy. Does nothing without the player (a development build). Failures are ignored; the app must still start.
    /// </summary>
    public void Refresh()
    {
        if (!Path.IsPathFullyQualified(playerPath) || !File.Exists(playerPath)) return;
        foreach (string name in Executables)
        {
            try
            {
                if (TargetOf(read(name)) is { } target && !File.Exists(target)) write(name, $"\"{playerPath}\" \"%1\"");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }
    }

    // Windows always writes a quoted path; anything else was made by hand and is left alone.
    private static string? TargetOf(string? command)
    {
        if (command is null || !command.StartsWith('"')) return null;
        int end = command.IndexOf('"', 1);
        return end > 1 && Path.IsPathFullyQualified(command[1..end]) ? command[1..end] : null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static FileOpenRegistration ForCurrentUser(string playerPath) => new(
        name => { using var key = Registry.CurrentUser.OpenSubKey(CommandKey(name)); return key?.GetValue(null) as string; },
        (name, command) => { using var key = Registry.CurrentUser.OpenSubKey(CommandKey(name), writable: true); key?.SetValue(null, command); },
        playerPath);

    private static string CommandKey(string name) => $@"Software\Classes\Applications\{name}\shell\open\command";
}
