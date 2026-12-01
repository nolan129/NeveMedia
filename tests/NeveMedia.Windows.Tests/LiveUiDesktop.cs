using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows.Threading;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

/// <summary>Exercise the built Desktop assembly without changing the existing test project or linked sources.
/// The requested solution build runs before these tests. No Window or application is created.</summary>
internal static class LiveUiDesktop
{
    private static readonly Lazy<Assembly> Desktop = new(() =>
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "NeveMedia.sln"))) root = root.Parent;
        if (root is null) throw new InvalidOperationException("Không tìm thấy NeveMedia.sln để kiểm tra Desktop đã build.");
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        string path = Path.Combine(root.FullName, "src", "Desktop", "bin", configuration, new DirectoryInfo(AppContext.BaseDirectory).Name, "NeveMedia.Desktop.dll"); // same TFM as this test project
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    });
    public static Type Type(string name) => Desktop.Value.GetType("NeveMedia.Desktop." + name, throwOnError: true)!;
    public static dynamic New(string name, params object?[] args) => Activator.CreateInstance(Type(name), args)!;
    public static dynamic Preferences(double font = 32, double opacity = 50, string monitor = "", bool exclude = true,
        double x = .15, double y = .78, double width = .7, double height = .18) =>
        New("Services.LiveOverlayPreferences", font, opacity, monitor, exclude, x, y, width, height);
    public static dynamic OverlaySettings(Func<object> load, Func<object, Task> save, Action<Action> dispatch)
    {
        var type = Type("ViewModels.LiveOverlaySettingsViewModel");
        var parameters = type.GetConstructors().Single().GetParameters();
        var preferences = Type("Services.LiveOverlayPreferences");
        var loaded = Expression.Call(typeof(Task), nameof(Task.FromResult), [preferences],
            Expression.Convert(Expression.Invoke(Expression.Constant(load)), preferences));
        var loadDelegate = Expression.Lambda(parameters[0].ParameterType, loaded).Compile();
        var p = Expression.Parameter(preferences);
        var saveDelegate = Expression.Lambda(parameters[1].ParameterType,
            Expression.Invoke(Expression.Constant(save), Expression.Convert(p, typeof(object))), p).Compile();
        var monitor = Type("ViewModels.LiveMonitorChoice");
        var monitors = Array.CreateInstance(monitor, 1);
        monitors.SetValue(Activator.CreateInstance(monitor, "", "Màn hình chính"), 0);
        return Activator.CreateInstance(type, loadDelegate, saveDelegate, monitors, dispatch)!;
    }
    public static Task Sta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completion.TrySetResult(); }
                catch (Exception e) { completion.TrySetException(e); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
    public static Action<Action> Dispatch
    {
        get { var dispatcher = Dispatcher.CurrentDispatcher; return a => dispatcher.BeginInvoke(a); }
    }
    public static Task Drain() => Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task;
}

internal sealed class LiveUiFakeService : ILiveSubtitleService
{
    public bool IsRunning { get; private set; }
    public event Action<SubtitleCue>? CueChanged;
    public event Action<LiveStatus>? StatusChanged;
    public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task StartGate { get; set; } = Task.CompletedTask;
    public Task StopGate { get; set; } = Task.CompletedTask;
    public Exception? StartError { get; set; }
    public int Starts, Stops, StartThread, StopThread;
    public LiveSubtitleRequest? Request;
    public async Task StartAsync(LiveSubtitleRequest request, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Starts); StartThread = Environment.CurrentManagedThreadId; Request = request;
        Status(new("starting", 0, null)); StartEntered.TrySetResult();
        await StartGate.WaitAsync(cancellationToken);
        if (StartError is not null) throw StartError;
        IsRunning = true; Status(new("listening", 0, null));
    }
    public async Task StopAsync()
    {
        Interlocked.Increment(ref Stops); StopThread = Environment.CurrentManagedThreadId;
        Status(new("stopping", 0, null)); StopEntered.TrySetResult();
        await StopGate;
        IsRunning = false; Status(new("stopped", 0, null));
    }
    public void Cue(SubtitleCue cue) => CueChanged?.Invoke(cue);
    public void Status(LiveStatus status) => StatusChanged?.Invoke(status);
    public IReadOnlyList<SubtitleCue> SnapshotFinalCues() => throw new InvalidOperationException("UI must use dispatched events.");
}

internal sealed class LiveUiFakeDevices : ILiveAudioDevices
{
    public int ListThread;
    public IReadOnlyList<LiveAudioDevice> List()
    {
        ListThread = Environment.CurrentManagedThreadId;
        return [new("render", "Loa", true, LiveAudioSourceKind.SystemLoopback), new("mic", "Micro", true, LiveAudioSourceKind.Microphone)];
    }
}

internal sealed class LiveUiClock : TimeProvider
{
    private long ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => ticks;
    public void Advance(double seconds) => ticks += TimeSpan.FromSeconds(seconds).Ticks;
}
