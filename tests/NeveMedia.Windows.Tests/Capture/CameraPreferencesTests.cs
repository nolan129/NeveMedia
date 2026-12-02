using System.Reflection;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NeveMedia.Infrastructure.Storage;
using NeveMedia.Recorder.Protocol;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class CameraPreferencesTests
{
    // Keep the one WPF Application in a child testhost, as the existing presentation tests do.
    // This also isolates resource initialization from LibraryRenderTests in a later full suite.
    private static readonly Lazy<System.Windows.Threading.Dispatcher> dispatcher = new(() =>
    {
        var ready = new TaskCompletionSource<System.Windows.Threading.Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                string desktop = Path.GetDirectoryName(LiveUiDesktop.Type("ViewModels.RecordViewModel").Assembly.Location)!;
                AssemblyLoadContext.Default.Resolving += (_, name) =>
                {
                    string path = Path.Combine(desktop, name.Name + ".dll");
                    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
                };
                var app = (System.Windows.Application)LiveUiDesktop.New("App");
                app.GetType().GetMethod("InitializeComponent")!.Invoke(app, null);
                ready.TrySetResult(System.Windows.Threading.Dispatcher.CurrentDispatcher);
                System.Windows.Threading.Dispatcher.Run();
            }
            catch (Exception error) { ready.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    });
    private static async Task Headless(Func<Task> test, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (Environment.GetEnvironmentVariable("NEVEMEDIA_CAMERA_TEST_CHILD") == "1")
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = dispatcher.Value.BeginInvoke(new Action(async () =>
            {
                try { await test(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
            }));
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30)); return;
        }
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("vstest"); start.ArgumentList.Add(typeof(CameraPreferencesTests).Assembly.Location);
        start.ArgumentList.Add("/TestCaseFilter:FullyQualifiedName=" + typeof(CameraPreferencesTests).FullName + "." + name);
        start.Environment["NEVEMEDIA_CAMERA_TEST_CHILD"] = "1";
        using var process = System.Diagnostics.Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(), errorOutput = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, await output + "\n" + await errorOutput);
    }
    // The test project links some Desktop contracts; the actual Desktop assembly has its own copies.
    // Proxy those interfaces to exercise the built ViewModel/control with a mutable, fake inventory.
    public class CameraProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Call = (_, _) => null;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!, args);
    }
    private sealed class Fixture : IDisposable
    {
        public string[] Devices = ["one", "two"];
        public dynamic Shell { get; }
        public dynamic Record => Shell.Record;
        private readonly IDisposable recorder;
        public Fixture()
        {
            object Proxy(string name, Func<MethodInfo, object?[]?, object?> call)
            {
                object proxy = DispatchProxy.Create(LiveUiDesktop.Type("Services." + name), typeof(CameraProxy));
                ((CameraProxy)proxy).Call = call; return proxy;
            }
            object fallback = LiveUiDesktop.New("Services.FakeCaptureSourceProvider");
            object sources = Proxy("ICaptureSourceProvider", (method, args) =>
            {
                if (method.Name != "GetCameras") return fallback.GetType().GetMethod(method.Name)!.Invoke(fallback, args);
                var type = LiveUiDesktop.Type("Services.CaptureCameraDevice");
                var devices = Array.CreateInstance(type, Devices.Length);
                for (int i = 0; i < Devices.Length; i++) devices.SetValue(Activator.CreateInstance(type, Devices[i], "Camera " + Devices[i]), i);
                return devices;
            });
            object interaction = Proxy("IUserInteraction", (method, _) => method.ReturnType == typeof(bool) ? false : null);
            object overlays = Proxy("IRecordingOverlays", (_, _) => throw new InvalidOperationException("No capture in camera settings tests."));
            recorder = (IDisposable)LiveUiDesktop.New("Services.FakeRecordingController", null, false);
            object sharing = LiveUiDesktop.New("Services.FakeSharingController", interaction);
            Shell = LiveUiDesktop.New("ViewModels.MainViewModel", recorder, sharing, sources, interaction, overlays, null);
        }
        public CaptureCamera RequestCamera()
        {
            dynamic request = Record.CreateRequest(Record.SelectedSource, null);
            return (CaptureCamera)request.Camera;
        }
        public void Dispose() { ((IDisposable)Shell).Dispose(); recorder.Dispose(); }
    }

    [Fact] public Task Camera_defaults_off_and_missing_inventory_disables_switch() => Headless(() =>
    {
        using var fixture = new Fixture();
        Assert.False((bool)fixture.Record.CameraEnabled); Assert.True((bool)fixture.Record.CanUseCamera);
        Assert.False(fixture.RequestCamera().Enabled);
        fixture.Devices = []; fixture.Record.RefreshSources(false);
        fixture.Record.CameraEnabled = true;
        Assert.False((bool)fixture.Record.CameraEnabled); Assert.False((bool)fixture.Record.CanUseCamera);
        Assert.Contains("Không tìm thấy camera", (string)fixture.Record.CameraHint);
        return Task.CompletedTask;
    });

    [Fact] public Task Selection_survives_disconnect_and_does_not_switch_to_another_persons_camera() => Headless(() =>
    {
        using var fixture = new Fixture();
        fixture.Record.CameraDeviceId = "two"; fixture.Record.CameraEnabled = true;
        fixture.Devices = ["one"]; fixture.Record.RefreshSources(false);
        Assert.Equal("two", (string)fixture.Record.CameraDeviceId);
        Assert.Contains("không còn kết nối", (string)fixture.Record.CameraHint);
        Assert.Equal("two", fixture.RequestCamera().DeviceId); // worker rechecks and falls back
        fixture.Devices = []; fixture.Record.RefreshSources(false);
        Assert.False(fixture.RequestCamera().Enabled);
        fixture.Devices = ["two"]; fixture.Record.RefreshSources(false);
        Assert.True((bool)fixture.Record.CameraEnabled); Assert.Equal("two", fixture.RequestCamera().DeviceId);
        return Task.CompletedTask;
    });

    [Fact] public Task Camera_and_other_capture_options_persist_across_new_view_models() => Headless(async () =>
    {
        string root = Path.Combine(Path.GetTempPath(), "camera-settings-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(root, "settings.sqlite")); await store.InitializeAsync();
            using (var first = new Fixture())
            {
                await (Task)first.Record.InitializeCaptureSettings(store);
                first.Record.CameraDeviceId = "two"; first.Record.CameraCornerIndex = 0; first.Record.CameraSizeIndex = 2;
                first.Record.CameraEnabled = true; first.Record.Microphone = true; first.Record.CaptureFormat = "gif";
                await (Task)first.Record.FlushCaptureSettings();
            }
            using var second = new Fixture(); await (Task)second.Record.InitializeCaptureSettings(store);
            Assert.Equal(new CaptureCamera(true, "two", CameraCorner.TopLeft, CameraSize.Large), second.RequestCamera());
            Assert.True((bool)second.Record.Microphone); Assert.Equal("gif", (string)second.Record.CaptureFormat);
            second.Record.CameraEnabled = false; await (Task)second.Record.FlushCaptureSettings();
            using var third = new Fixture(); await (Task)third.Record.InitializeCaptureSettings(store);
            Assert.False((bool)third.Record.CameraEnabled); Assert.Equal("two", (string)third.Record.CameraDeviceId);
        }
        finally { Directory.Delete(root, true); }
    });

    [Fact] public Task Camera_preview_setting_defaults_on_and_persists_independently_of_capture_options() => Headless(async () =>
    {
        string root = Path.Combine(Path.GetTempPath(), "camera-preview-settings-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(root, "settings.sqlite")); await store.InitializeAsync();
            using var fixture = new Fixture();
            dynamic Settings() => LiveUiDesktop.New("ViewModels.SettingsViewModel", (object)fixture.Shell, null, null, null, store);
            dynamic fresh = Settings(); await (Task)fresh.InitializeAsync();
            Assert.True((bool)fresh.ShowCameraPreview);
            const string captureOptions = "{\"Camera\":{\"Enabled\":true,\"DeviceId\":\"two\"}}";
            await store.ExecuteAsync(s =>
            {
                s.SetSetting("recording.overlays.v1", "{\"ShowBorder\":false,\"Regions\":[]}");
                s.SetSetting("recording.captureOptions", captureOptions); return Task.FromResult(true);
            });
            dynamic legacy = Settings(); await (Task)legacy.InitializeAsync();
            Assert.True((bool)legacy.ShowCameraPreview); Assert.False((bool)legacy.ShowRecordingBorder);
            var notifications = new List<string?>();
            ((System.ComponentModel.INotifyPropertyChanged)legacy).PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
            legacy.ShowCameraPreview = false; legacy.ShowCameraPreview = true; legacy.ShowCameraPreview = false;
            await (Task)legacy.FlushAsync();
            Assert.Contains("ShowCameraPreview", notifications);
            dynamic reloaded = Settings(); await (Task)reloaded.InitializeAsync();
            Assert.False((bool)reloaded.ShowCameraPreview); Assert.False((bool)reloaded.ShowRecordingBorder);
            Assert.Equal(captureOptions, await store.ExecuteAsync(s => Task.FromResult(s.GetSetting("recording.captureOptions"))));
            reloaded.ShowCameraPreview = true; await (Task)reloaded.FlushAsync();
            dynamic enabled = Settings(); await (Task)enabled.InitializeAsync(); Assert.True((bool)enabled.ShowCameraPreview);
        }
        finally { Directory.Delete(root, true); }
    });

    [Fact] public Task Legacy_preferences_leave_camera_off_and_invalid_camera_is_safe() => Headless(async () =>
    {
        string root = Path.Combine(Path.GetTempPath(), "camera-legacy-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            using var store = new SqliteArtifactStore(Path.Combine(root, "settings.sqlite")); await store.InitializeAsync();
            await store.ExecuteAsync(s => { s.SetSetting("recording.captureOptions", "{\"Microphone\":true}"); return Task.FromResult(true); });
            using var fixture = new Fixture(); await (Task)fixture.Record.InitializeCaptureSettings(store);
            Assert.True((bool)fixture.Record.Microphone); Assert.False((bool)fixture.Record.CameraEnabled);
            await store.ExecuteAsync(s => { s.SetSetting("recording.captureOptions", "{\"Camera\":{\"Enabled\":true,\"DeviceId\":\"two\",\"Corner\":99}}"); return Task.FromResult(true); });
            using var invalid = new Fixture(); await (Task)invalid.Record.InitializeCaptureSettings(store);
            Assert.False((bool)invalid.Record.CameraEnabled);
        }
        finally { Directory.Delete(root, true); }
    });

    [Fact] public Task Shared_camera_control_binds_toggle_device_corner_size_and_empty_state() => Headless(async () =>
    {
        using var fixture = new Fixture();
        var view = (FrameworkElement)LiveUiDesktop.New("Views.Capture.CameraOptionsView"); view.DataContext = fixture.Record;
        view.Measure(new Size(400, 500)); view.Arrange(new Rect(0, 0, 400, 500)); await LiveUiDesktop.Drain();
        var camera = (ToggleButton)Find(view, "Camera"); var devices = (ComboBox)Find(view, "Thiết bị camera");
        var corner = (ComboBox)Find(view, "Góc camera"); var size = (ComboBox)Find(view, "Kích thước camera");
        Assert.False(camera.IsChecked); Assert.True(camera.IsEnabled); Assert.Equal(2, devices.Items.Count);
        Assert.Equal(4, corner.Items.Count); Assert.Equal(3, size.Items.Count);
        devices.SelectedIndex = 1; corner.SelectedIndex = 1; size.SelectedIndex = 0; camera.IsChecked = true;
        Assert.Equal(new CaptureCamera(true, "two", CameraCorner.TopRight, CameraSize.Small), fixture.RequestCamera());
        fixture.Devices = []; fixture.Record.RefreshSources(false); await LiveUiDesktop.Drain();
        Assert.False(camera.IsEnabled); Assert.False(camera.IsChecked);
    });

    [Fact] public Task Recording_panel_renders_with_camera_configuration_without_opening_preview() => Headless(async () =>
    {
        using var fixture = new Fixture(); fixture.Record.CameraDeviceId = "two";
        var handler = LiveUiDesktop.Type("Services.Capture.RecordingModeHandler");
        var panel = (FrameworkElement)handler.GetMethod("CreatePanel", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [(object)fixture.Record, new Action(() => { })])!;
        panel.Measure(new Size(450, 600));
        Assert.InRange(panel.DesiredSize.Width, 310, 450); Assert.InRange(panel.DesiredSize.Height, 100, 600);
        panel.Arrange(new Rect(new Size(450, panel.DesiredSize.Height))); panel.UpdateLayout(); await LiveUiDesktop.Drain();
        Assert.False(((ToggleButton)Find(panel, "Camera")).IsChecked);
        var bitmap = new RenderTargetBitmap(450, (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string output = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(handler.Assembly.Location)!, "../../..", "artifacts"));
        Directory.CreateDirectory(output);
        using var file = File.Create(Path.Combine(output, "camera-recording-panel.png")); encoder.Save(file);
    });

    private static FrameworkElement Find(DependencyObject root, string name) => FindOrNull(root, name) ?? throw new KeyNotFoundException(name);
    private static FrameworkElement? FindOrNull(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && AutomationProperties.GetName(root) == name) return element;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependency) continue;
            if (FindOrNull(dependency, name) is { } match) return match;
        }
        return null;
    }
}
