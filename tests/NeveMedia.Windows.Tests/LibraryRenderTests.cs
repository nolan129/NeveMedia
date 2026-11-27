using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Domain;

namespace NeveMedia.Windows.Tests;

// Reflection keeps the production Desktop dependency graph unchanged; logic tests live in LibraryTests.
// This check renders WPF in memory and never captures the desktop or starts a recorder/player.
public sealed class LibraryRenderTests
{
    [Fact]
    public async Task RealStoreRendersScreen09AndMenuBindingsWithoutMissingFilePlayback()
    {
        using var f = new SharingFixture();
        await AddRenderArtifact(f, ArtifactOwnership.ManagedTemporary, "Screen_2026-11-26_23-10.mp4");
        await AddRenderArtifact(f, ArtifactOwnership.UserSaved, "AI Product Demo.mp4");
        await AddRenderArtifact(f, ArtifactOwnership.ImportedReference, "Meeting Clip.mp4");
        var missing = await AddRenderArtifact(f, ArtifactOwnership.ManagedTemporary, "Video thiếu file.mp4"); File.Delete(missing.Path);
        string repo = FindRepo();
        string desktop = Path.GetDirectoryName(Directory.EnumerateFiles(Path.Combine(repo, "src", "Desktop", "bin"),
            "NeveMedia.Desktop.dll", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First())!;
        string output = Path.Combine(repo, "src", "Desktop", "artifacts"); Directory.CreateDirectory(output);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                Func<AssemblyLoadContext, AssemblyName, Assembly?> resolver = (_, name) =>
                {
                    string candidate = Path.Combine(desktop, name.Name + ".dll");
                    return File.Exists(candidate) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate) : null;
                };
                AssemblyLoadContext.Default.Resolving += resolver;
                TextWriterTraceListener? listener = null;
                IDisposable? shell = null;
                try
                {
                    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(desktop, "NeveMedia.Desktop.dll"));
                    object New(string type, params object?[] args) => Activator.CreateInstance(assembly.GetType("NeveMedia.Desktop." + type, true)!, args)!;
                    // Verify the COM callback can be exposed and vetoes permanent deletes; no file is deleted here.
                    object sink = New("ViewModels.LibraryRecycleBin+RecycleSink");
                    Assert.NotEqual(0, (int)sink.GetType().GetMethod("PreDeleteItem")!.Invoke(sink, [0u, nint.Zero])!);
                    Assert.Equal(0, (int)sink.GetType().GetMethod("PreDeleteItem")!.Invoke(sink, [0x80u, nint.Zero])!);
                    nint unknown = Marshal.GetIUnknownForObject(sink);
                    var iid = new Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2");
                    try
                    {
                        Assert.Equal(0, Marshal.QueryInterface(unknown, in iid, out nint callback));
                        Marshal.Release(callback);
                    }
                    finally { Marshal.Release(unknown); }
                    var app = (System.Windows.Application)New("App");
                    app.GetType().GetMethod("InitializeComponent")!.Invoke(app, null);
                    var recording = New("Services.FakeRecordingController", null, false);
                    var interaction = New("Services.UserInteraction");
                    var sharing = New("Services.FakeSharingController", interaction);
                    shell = (IDisposable)New("ViewModels.MainViewModel", recording, sharing,
                        New("Services.FakeCaptureSourceProvider"), interaction, New("Services.RecordingOverlays"), null);
                    object recent = New("ViewModels.RecentViewModel", shell, f.Store, sharing, interaction, null);
                    var pages = (IDictionary)shell.GetType().GetField("pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell)!;
                    pages["recent"] = recent;
                    shell.GetType().GetMethod("Navigate")!.Invoke(shell, ["recent"]);
                    await (Task)recent.GetType().GetMethod("RefreshFiles")!.Invoke(recent, null)!;
                    recent.GetType().GetProperty("SearchText")!.SetValue(recent, "not found");
                    recent.GetType().GetProperty("SearchText")!.SetValue(recent, "");
                    await (Task)recent.GetType().GetMethod("RefreshFiles")!.Invoke(recent, null)!;
                    listener = new TextWriterTraceListener(Path.Combine(output, "library-binding.log"));
                    PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
                    PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
                    var window = (Window)New("MainWindow"); window.DataContext = shell;
                    var root = (FrameworkElement)window.Content;
                    foreach (var size in new[] { new Size(1000, 760), new Size(820, 620) })
                    {
                        root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); root.UpdateLayout();
                        var grid = Descendants(root).OfType<DataGrid>().Single();
                        Assert.Equal(4, grid.Items.Count);
                        Assert.Equal(8, grid.Columns.Count);
                        Assert.Equal("Hết hạn", grid.Columns[5].Header);
                        var rows = ((IEnumerable)recent.GetType().GetProperty("Files")!.GetValue(recent)!).Cast<object>().ToArray();
                        // header check box: tick selects every row, mixed reads as unchecked, untick clears
                        var allSelected = recent.GetType().GetProperty("AllSelected")!;
                        var isSelected = rows[0].GetType().GetProperty("IsSelected")!;
                        allSelected.SetValue(recent, true);
                        Assert.All(rows, r => Assert.True((bool)isSelected.GetValue(r)!));
                        isSelected.SetValue(rows[0], false);
                        Assert.False((bool)allSelected.GetValue(recent)!);
                        allSelected.SetValue(recent, true); allSelected.SetValue(recent, false);
                        Assert.All(rows, r => Assert.False((bool)isSelected.GetValue(r)!));
                        // 'Xóa file khỏi máy' is available for every file that still exists, temporary clips included
                        foreach (var r in rows)
                        {
                            var row = r.GetType().GetProperty("Row")!.GetValue(r)!;
                            bool gone = (bool)row.GetType().GetProperty("Missing")!.GetValue(row)!;
                            var recycle = (System.Windows.Input.ICommand)r.GetType().GetProperty("RecycleCommand")!.GetValue(r)!;
                            Assert.Equal(!gone, recycle.CanExecute(null));
                        }
                        var missingRow = rows.Single(r => (string)r.GetType().GetProperty("Status")!.GetValue(r)! == "Thiếu file");
                        var command = (System.Windows.Input.ICommand)missingRow.GetType().GetProperty("OpenCommand")!.GetValue(missingRow)!;
                        Assert.False(command.CanExecute(null));
                        var toggle = Descendants(grid).OfType<ToggleButton>().First(b => b.ContextMenu is not null);
                        toggle.ContextMenu!.PlacementTarget = toggle;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Assert.All(toggle.ContextMenu.Items.OfType<MenuItem>(), m => Assert.NotNull(m.Command));
                        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(root); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(output, $"recent-library-{size.Width:0}.png")); encoder.Save(file);
                    }
                    listener.Flush();
                    Assert.Equal(0, new FileInfo(Path.Combine(output, "library-binding.log")).Length);
                    await VerifyPlayerObservation(assembly, shell, f, New);
                    window.Close();
                    completion.TrySetResult();
                }
                catch (Exception error) { completion.TrySetException(error); }
                finally
                {
                    shell?.Dispose();
                    if (listener is not null) { PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); listener.Dispose(); }
                    AssemblyLoadContext.Default.Resolving -= resolver;
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }
    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NeveMedia.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("NeveMedia repo not found");
    }
    private static async Task<MediaArtifact> AddRenderArtifact(SharingFixture f, ArtifactOwnership ownership, string name)
    {
        string path = Path.Combine(ownership == ArtifactOwnership.ManagedTemporary ? f.Cache : f.Root, name);
        await File.WriteAllBytesAsync(path, new byte[24_800]);
        var now = DateTimeOffset.UtcNow;
        var a = new MediaArtifact(EntityId.New(), 1, path, ownership, now, ArtifactState.Ready)
        {
            Kind = ArtifactKind.Video, Bytes = 24_800, DurationUs = 10_000_000, IntegrityStatus = IntegrityStatus.Verified,
            RetainUntilUtc = ownership == ArtifactOwnership.ManagedTemporary ? now.AddHours(5) : null
        };
        await f.Store.ExecuteAsync(s => { s.SaveArtifact(a); return Task.FromResult(true); });
        return a;
    }
    private static async Task VerifyPlayerObservation(Assembly assembly, object shell, SharingFixture f, Func<string, object?[], object> create)
    {
        // Simulate a successfully decoded public snapshot; never load mpv or start playback.
        object player = create("ViewModels.PlayerPlaybackViewModel", [null]);
        var surface = (FrameworkElement)create("Views.PlayerSurface", []);
        surface.DataContext = player;
        var owner = new Window { DataContext = shell, Content = surface };
        surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, surface));
        string external = Path.Combine(f.Root, "Opened through player.mp4");
        await File.WriteAllTextAsync(external, "upstream decoded fixture");
        await (Task)player.GetType().GetMethod("Open")!.Invoke(player, [external, true])!;
        var ctor = assembly.GetType("NeveMedia.Desktop.Services.Player.PlayerSnapshot", true)!.GetConstructors().Single(c => c.IsPublic);
        object?[] args = ctor.GetParameters().Select(p => p.DefaultValue).ToArray();
        args[0] = Enum.Parse(ctor.GetParameters()[0].ParameterType, "Playing"); args[1] = external; args[3] = 2_000_000L;
        player.GetType().GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(player, [ctor.Invoke(args)]);
        bool observed = false;
        for (int i = 0; i < 100 && !observed; i++)
        {
            observed = await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts().Any(a => a.Path == external && a.Ownership == ArtifactOwnership.ImportedReference)));
            if (!observed) await Task.Delay(20);
        }
        Assert.True(observed, "Library observes OpenFile/activation snapshots without modifying Player");
        // Reproduce an old queued position update arriving between Open(newPath) and its first decoded snapshot.
        string second = Path.Combine(f.Root, "Second opened video.mp4"); await File.WriteAllTextAsync(second, "decoded fixture 2");
        await (Task)player.GetType().GetMethod("Open")!.Invoke(player, [second, true])!;
        player.GetType().GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(player, [ctor.Invoke(args)]);
        args[1] = second;
        player.GetType().GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(player, [ctor.Invoke(args)]);
        observed = false;
        for (int i = 0; i < 100 && !observed; i++)
        {
            observed = await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts().Any(a => a.Path == second)));
            if (!observed) await Task.Delay(20);
        }
        Assert.True(observed, "Queued snapshots cannot hide a newly opened external file");
        ((IDisposable)player).Dispose(); owner.Close();
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
