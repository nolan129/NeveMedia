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
            Instance = new();
            if (!Instance.IsPrimary && (args.Length == 0 || args is ["--tray"]))
            {
                // A second "start with Windows" launch must stay silent; only an explicit launch brings the running app forward.
                if (args.Length == 1 || ActivateRunning(Instance)) { Instance.Dispose(); return 0; }
            }
        }
        return RunApplication();
    }

    // On failure the normal startup tries once more and explains the problem to the user.
    private static bool ActivateRunning(SingleInstance instance)
    {
        try { return instance.ActivateExisting().GetAwaiter().GetResult(); }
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
