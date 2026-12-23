using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace NeveMedia.Desktop.Services;

/// <summary>
/// "Open with NeveMedia" is registered for this executable, but videos open in the much lighter Rust player beside it. Runs before
/// any WPF code is loaded; without the player (a development build) the file opens in this application as before.
/// </summary>
internal static class PlayerHandoff
{
    internal const string PlayerExe = "NeveMediaPlayer.exe";

    /// <summary>The player and the file to give it, or null when this launch is not "open one existing file".</summary>
    internal static (string Player, string File)? Plan(IReadOnlyList<string> args, string folder)
    {
        if (args.Count != 1 || !Path.IsPathFullyQualified(args[0]) || !File.Exists(args[0])) return null;
        string player = Path.Combine(folder, PlayerExe);
        return File.Exists(player) ? (player, args[0]) : null;
    }

    public static bool TryStart(IReadOnlyList<string> args)
    {
        if (Plan(args, AppContext.BaseDirectory) is not { } plan) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(plan.Player) { UseShellExecute = false, ArgumentList = { plan.File } });
            if (process is null) return false;
            // The user's double-click gave this process the right to come to the front; the player needs it.
            NativeMethods.AllowSetForegroundWindow((uint)process.Id);
            return true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return false; }
    }
}
