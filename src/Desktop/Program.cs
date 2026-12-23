using System.IO;
using System.Runtime.CompilerServices;
using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop;

/// <summary>Everything that can be answered without a window is answered here, before WPF is loaded.</summary>
internal static class Program
{
    /// <summary>Taken over by <see cref="CompositionRoot"/>; null only for the verification runs.</summary>
    internal static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (!args.Contains("--self-test") && !args.Contains("--render-check"))
        {
            if (PlayerHandoff.TryStart(args)) return 0;
            // Started with Windows: only the small tray process stays in memory. It starts this application when it is needed.
            if (args is ["--tray"] && TrayAgent.TryStart()) return 0;
            Instance = new(SingleInstance.Scope);
            // A second hidden launch must stay silent; only an explicit launch brings the running app forward.
            if (!Instance.IsPrimary && IsHidden(args)) { Instance.Dispose(); return 0; }
            for (int i = 0; i < 10 && !Instance.IsPrimary && args.Length == 0; i++)
            {
                if (ActivateRunning(Instance)) { Instance.Dispose(); return 0; }
                // The running copy may have been leaving because it was idle: take its place.
                Instance.Dispose(); Instance = new(SingleInstance.Scope);
            }
        }
        return RunApplication();
    }

    /// <summary>"--tray" starts with Windows, "--background" comes with a request over the pipe, "--maintenance" only tidies up and leaves.</summary>
    internal static readonly string[] HiddenArguments = ["--tray", "--background", "--maintenance"];
    internal static bool IsHidden(string[] args) => args.Length == 1 && HiddenArguments.Contains(args[0]);

    // On failure the normal startup tries once more and explains the problem to the user.
    private static bool ActivateRunning(SingleInstance instance)
    {
        try { return instance.ActivateExisting(null, TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult(); }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException) { return false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApplication()
    {
        App app = new();
        app.InitializeComponent();
        return app.Run();
    }
}
