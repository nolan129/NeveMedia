using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Views;

namespace NeveMedia.Desktop.Verification;

// No test packages needed. Runs in the real STA application with --self-test / --render-check.
internal static class DesktopVerification
{
    private sealed class Interaction : IUserInteraction
    {
        public bool Answer;
        public int Confirmations, Activations;
        public string? Destination;
        public bool Confirm(string key) { Confirmations++; return Answer; }
        public string? ChooseSavePath() => Destination;
        public void ShowMain() => Activations++;
    }
    private sealed class Overlays : IRecordingOverlays
    {
        public PixelRect? Region = new(-1800, 20, 640, 480);
        public bool Continue = true;
        public Task<PixelRect?> SelectRegion(CaptureSource monitor, CancellationToken token) => Task.FromResult(Region);
        public Task<bool> Countdown(int seconds, CaptureSource monitor, CancellationToken token) => Task.FromResult(Continue);
    }
    /// <summary>Every normal window must show minimize / maximize / close (FluentWindow needs an explicit TitleBar).</summary>
    internal static bool HasWindowButtons(Window window)
    {
        static IEnumerable<DependencyObject> Walk(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++) { var child = VisualTreeHelper.GetChild(root, i); yield return child; foreach (var d in Walk(child)) yield return d; }
        }
        return window.ResizeMode == ResizeMode.CanResize && Walk(window).OfType<Wpf.Ui.Controls.TitleBar>().Any(b => b.ShowMinimize && b.ShowMaximize && b.ShowClose && b.IsVisible);
    }
    public static async Task Run(string output, bool render, bool updateOnly = false, bool screensOnly = false)
    {
        Directory.CreateDirectory(output);
        List<string> results = [];
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL {name}");
            results.Add($"PASS {name}");
        }
        if (screensOnly)
        {
            try { await LiveUiVerification.ShowOverlayAsync(output, Check); await SeveralScreensVerification.Show(output, Check); results.Add($"TOTAL {results.Count} passed; 0 failed"); }
            catch (Exception error) { results.Add(error.ToString()); throw; }
            finally { await File.WriteAllLinesAsync(Path.Combine(output, "screens.log"), results); }
            return;
        }
        long clock = 0;
        using FakeRecordingController recorder = new(() => clock, false);
        Interaction interaction = new(); Overlays overlays = new();
        FakeSharingController sharing = new(interaction);
        using MainViewModel model = new(recorder, sharing, new FakeCaptureSourceProvider(), interaction, overlays);
        await UpdateVerification.Run(output, model, render, Check);
        if (updateOnly)
        {
            results.Add($"TOTAL {results.Count} passed; 0 failed");
            await File.WriteAllLinesAsync(Path.Combine(output, render ? "update-render.log" : "update-logic.log"), results);
            return;
        }
        await OverlayVerification.Run(output, model, render, Check);
        await TranslationUiVerification.Run(Check);
        if (render) await GlossaryUiVerification.RenderAsync(output, model, Check);
        await CueEditorVerification.Run(Check);
        SubtitledExportVerification.Run(Check);
        LiveUiVerification.Run(Check);
        if (render) await LiveUiVerification.RenderAsync(output, Check);
        await CaptureVerification.Run(output, render, Check);
        await RecordingCaptureVerification.Run(output, render, Check);
        await SeveralScreensVerification.Run(Check);
        await CameraPreviewVerification.Run(Check);
        var settings = model.Record;
        await ShellVerification.Run(model, Check);
        await BatchVerification.Run(Check);
        if (!render) await PlayerTransportVerification.Run(output, false, Check);
        await PlayerNativeVerification.Run(output, Check);
        Check(Guid.TryParse(settings.SelectedSource!.Id, out _) && settings.SelectedSource.NativeTarget == "fake-screen", "source GUID is separate from native target key");
        Check(settings.EstimatedBytesPerMinute == 7_980_000, "default preset uses 8.4 decimal MB estimate");
        settings.PresetIndex = 0; Check(settings.ResolutionIndex == 0 && settings.FpsIndex == 0 && settings.VideoKbps == 500, "tiny preset fields");
        settings.PresetIndex = 2; Check(settings.ResolutionIndex == 2 && settings.FpsIndex == 0 && settings.EstimatedBytesPerMinute == 12_480_000, "text preset fields and estimate");
        settings.PresetIndex = 3; Check(settings.FpsIndex == 1 && settings.EstimatedBytesPerMinute == 23_220_000, "motion preset includes 96kbps audio");
        settings.ResolutionIndex = 1; Check(settings.PresetIndex == 4, "editing resolution sets custom");
        settings.PresetIndex = 1; settings.FpsIndex = 0; Check(settings.PresetIndex == 4, "editing FPS sets custom");
        settings.PresetIndex = 1; settings.QualityIndex = 0; Check(settings.PresetIndex == 4, "editing quality sets custom");
        settings.PresetIndex = 1; settings.SystemAudio = false; settings.Microphone = false;
        Check(settings.EstimatedBytesPerMinute == 7_500_000, "muted audio excluded from estimate");
        settings.Microphone = true; Check(settings.EstimatedBytesPerMinute == 7_980_000, "microphone includes audio once");
        settings.SystemAudio = true; Check(settings.EstimatedBytesPerMinute == 7_980_000, "mixed audio is one encoded track");
        var monitor = new PixelRect(-1920, -1080, 1920, 1080);
        Check(RecordingMath.NormalizeRegion(monitor, -1901, -1001, -100, -20) == new PixelRect(-1901, -1001, 1800, 980), "negative physical coordinates and even crop");
        Check(RecordingMath.NormalizeRegion(monitor, 200, 100, -2000, -2000) == monitor, "clamp region to one monitor");
        Check(RecordingMath.NormalizeRegion(monitor, -100, -100, -100, -80) is null, "reject empty region");
        Check(RecordingMath.NormalizeRegion(monitor, -100, -20, -1901, -1001) == new PixelRect(-1901, -1001, 1800, 980), "reverse drag normalization");
        Check(RecordingMath.Fit(600, 900, 1280, 720) == (480, 720), "portrait aspect ratio fit");
        Check(RecordingMath.Fit(300, 300, 1920, 1080) == (300, 300), "do not upscale small source");
        Check(RecordingMath.EstimateBytes(1000, 64, 1_000_000) == 133_000, "microseconds to integer bytes");
        settings.CountdownIndex = 2; Check(settings.CountdownSeconds == 5, "five second countdown");
        settings.CountdownIndex = 0;
        await model.StartCommand.ExecuteAsync(); Check(recorder.Snapshot.State == RecordingState.Recording && !model.CanConfigure, "start locks recording settings");
        clock = 3_000_000; recorder.Pulse(); Check(model.Duration == "00:00:03", "monotonic clock reaches three seconds");
        await model.PauseCommand.ExecuteAsync(); clock = 30_000_000; recorder.Pulse();
        Check(recorder.Snapshot.DurationMicroseconds == 3_000_000 && model.PauseIcon == "Play24", "paused interval excluded");
        await model.PauseCommand.ExecuteAsync(); clock = 32_000_000; recorder.Pulse();
        Check(recorder.Snapshot.DurationMicroseconds == 5_000_000 && model.PauseIcon == "Pause24", "resume keeps media timeline continuous");
        await model.StopCommand.ExecuteAsync();
        Check(model.LastOpenedWindow == "recording-edit" && model.Result.Artifact?.DurationMicroseconds == 5_000_000, "stop opens recording editor and retains Result with integer duration");
        var first = model.Result.Artifact!;
        Check(first.IsSimulated && first.Path.StartsWith("fake://", StringComparison.Ordinal), "fake artifact cannot be mistaken for real file");
        Check(first.Bytes == 665_000 && Guid.TryParse(first.Id, out _), "result has byte count and GUID");
        Check(await recorder.Stop() == first, "repeated stop is idempotent");
        await model.Result.CopyCommand.ExecuteAsync();
        Check(model.Notice.Contains(UiText.Get("Copied"), StringComparison.Ordinal) && !model.Notice.Contains("Đã gửi", StringComparison.Ordinal), "copy message never claims sent");
        Check(model.Result.PrepareDrag() is { IsSimulated: true, Paths.Count: 0 }, "fake drag never exports invalid file paths");
        var before = sharing.GetRetention(first).KeepUntil;
        await model.Result.ExtendCommand.ExecuteAsync(); Check(sharing.GetRetention(first).KeepUntil == before.AddHours(24), "extend retention 24h");
        await model.Result.SaveCommand.ExecuteAsync(); Check(model.Result.Available, "cancel save preserves temporary artifact");
        interaction.Destination = @"C:\Users\Example\Videos\sample.mp4";
        await model.Result.SaveCommand.ExecuteAsync(); Check(model.Notice == UiText.Get("FakeSaved"), "fake save clearly reports no file created");
        await model.Result.DeleteCommand.ExecuteAsync(); Check(interaction.Confirmations == 1 && model.Result.Available, "reject deletion preserves artifact");
        interaction.Answer = true; await model.Result.DeleteCommand.ExecuteAsync();
        Check(interaction.Confirmations == 2 && !model.Result.Available, "deletion requires explicit confirmation");
        Check(!model.Result.CopyCommand.CanExecute(null) && model.Result.PrepareDrag() is null, "deleted result cannot share or drag");
        await model.StartCommand.ExecuteAsync(); clock += 1_000_000; await model.StopCommand.ExecuteAsync();
        Check(model.Result.Artifact!.Id != first.Id && model.Result.Artifact.Path != first.Path, "new recording never overwrites previous artifact");
        settings.SourceIndex = 2; overlays.Region = null;
        await model.StartCommand.ExecuteAsync(); Check(!model.IsBusy && recorder.Snapshot.State == RecordingState.Ready, "cancel region does not start recording");
        overlays.Region = new(-1800, 20, 640, 480); overlays.Continue = false;
        await model.StartCommand.ExecuteAsync(); Check(!model.IsBusy && recorder.Snapshot.State == RecordingState.Ready, "cancel countdown does not start recording");
        overlays.Continue = true;
        await model.StartCommand.ExecuteAsync(); clock += 1_000_000; await model.StopCommand.ExecuteAsync();
        Check(model.Result.Artifact!.Width == 640 && model.Result.Artifact.Height == 480, "region remains small without upscale");
        settings.SourceIndex = 0; await model.StartCommand.ExecuteAsync();
        interaction.Answer = false; await model.CancelCommand.ExecuteAsync(); Check(model.IsRecordingActive, "cancel recording prompts before discarding");
        interaction.Answer = true; await model.CancelCommand.ExecuteAsync(); Check(model.State == RecordingState.Canceled && !model.IsBusy, "confirmed cancel stops fake timer");
        Check(model.Result.Artifact is not null, "cancel new recording preserves previous result");
        settings.SelectedSource = null; Check(!model.StartCommand.CanExecute(null), "start disabled without selected source");
        settings.RefreshSources(true);
        string testScope = Guid.NewGuid().ToString();
        using (SingleInstance primary = new(testScope))
        {
            Check(primary.IsPrimary, "primary instance owns named mutex");
            using SingleInstance secondary = await Task.Run(() => new SingleInstance(testScope));
            Check(!secondary.IsPrimary, "secondary instance cannot acquire named mutex");
            TaskCompletionSource activated = new(TaskCreationOptions.RunContinuationsAsynchronously);
            primary.Listen(() => activated.TrySetResult());
            using (NamedPipeClientStream malformed = new(".", primary.PipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await malformed.ConnectAsync(2000); await malformed.WriteAsync(new byte[] { 0 });
            }
            Check(await secondary.ActivateExisting(), "secondary sends activation over current-user pipe");
            await activated.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(activated.Task.IsCompletedSuccessfully, "primary handles activation after malformed client");
        }
        if (render) await Render(output, model, recorder, Check);
        results.Add($"TOTAL {results.Count} passed; 0 failed");
        await File.WriteAllLinesAsync(Path.Combine(output, render ? "ui-verification.log" : "logic-tests.log"), results);
    }

    private static async Task Render(string output, MainViewModel model, FakeRecordingController recorder, Action<bool, string> check)
    {
        string bindings = Path.Combine(output, "binding.log");
        using TextWriterTraceListener listener = new(bindings);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        await PlayerTransportVerification.Run(output, true, check);
        MainWindow window = new() { DataContext = model, ShowActivated = false, Opacity = 0 };
        System.Windows.Application.Current.MainWindow = window;
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        try
        {
            var menuBar = (Menu)window.FindName("PlayerMenu");
            check(menuBar.Items.OfType<MenuItem>().Count() == 8, "player shell has eight top-level menus");
            check(!Descendants(window).OfType<Wpf.Ui.Controls.NavigationView>().Any(), "player shell has no sidebar navigation");
            check(window.InputBindings.OfType<System.Windows.Input.KeyBinding>().Count() == 15, "main window installs real keyboard bindings");
            ShellVerification.VerifyBindings(window, check);
            var titleBar = (Wpf.Ui.Controls.TitleBar)window.FindName("PlayerTitleBar");
            titleBar.ApplyTemplate(); titleBar.UpdateLayout();
            var logoHost = titleBar.Template.FindName("PART_Icon", titleBar) as ContentPresenter;
            check(logoHost is { Content: FrameworkElement logo } && logo.ActualHeight > 0 && logo.ActualHeight <= logoHost.ActualHeight + 0.01 && logo.ActualWidth <= logoHost.ActualHeight + 0.01,
                "title bar logo is not clipped by its icon host");
            // Regression: OnExit used to block the UI thread on teardown tasks that resume on the Dispatcher (deadlock -> window-less process).
            bool resumed = false;
            async Task NeedsDispatcher() { await Task.Delay(50); resumed = true; }
            var teardown = NeedsDispatcher();
            var waited = System.Diagnostics.Stopwatch.StartNew();
            NeveMedia.Desktop.Services.CompositionRoot.WaitWhilePumping(teardown, TimeSpan.FromSeconds(5));
            check(resumed && waited.Elapsed < TimeSpan.FromSeconds(3), "shutdown wait pumps the Dispatcher instead of deadlocking");
            var stuck = new TaskCompletionSource(); waited.Restart();
            NeveMedia.Desktop.Services.CompositionRoot.WaitWhilePumping(stuck.Task, TimeSpan.FromMilliseconds(400));
            check(!stuck.Task.IsCompleted && waited.Elapsed < TimeSpan.FromSeconds(3), "shutdown wait gives up on a stuck task");
            nint ownHandle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            check(ownHandle != 0 && NeveMedia.Desktop.Services.Capture.DesktopSnapshot.SnapshotWindows().Any(w => w.Handle == ownHandle),
                "screenshot window detection includes NeveMedia's own main window");
            foreach (var size in new[] { new Size(1000, 760), new Size(820, 620), new Size(1280, 800) })
            {
                window.Width = size.Width; window.Height = size.Height;
                window.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var root = (FrameworkElement)window.Content;
                Save(root, size, Path.Combine(output, $"player-{size.Width}.png"));
                check(window.MainPlayer.ActualHeight > size.Height * .6, $"player fills shell {size.Width}x{size.Height}");
            }
            foreach (var item in menuBar.Items.OfType<MenuItem>().Where(i => i.HasItems))
            {
                item.IsSubmenuOpen = true; await Task.Delay(150);
                check(item.Items.OfType<MenuItem>().All(i => i.HasItems || i.Command is not null || i.IsCheckable || !i.IsEnabled), "menu leaves have actions " + item.Header);
                if (item.Template.FindName("PART_Popup", item) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement popup })
                {
                    popup.UpdateLayout();
                    if (popup.ActualWidth > 0 && popup.ActualHeight > 0)
                        Save(popup, new(popup.ActualWidth, popup.ActualHeight), Path.Combine(output, "menu-" + menuBar.Items.IndexOf(item) + ".png"));
                }
                item.IsSubmenuOpen = false;
            }
            foreach (string key in new[] { "recent", "editor", "subtitles", "player-subtitles", "result", "batch" })
            {
                model.OpenWindow(key); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var tool = window.ToolWindows!.Windows[key];
                model.OpenWindow(key);
                check(ReferenceEquals(tool, window.ToolWindows.Windows[key]) && tool.Owner == window, $"single owned non-modal window {key}");
                tool.UpdateLayout(); await Task.Delay(250);
                Save((Visual)tool.Content, new(tool.ActualWidth, tool.ActualHeight), Path.Combine(output, key + ".png"));
                check(tool.IsVisible && tool.ActualWidth > 0, $"rendered tool {key}");
                check(HasWindowButtons(tool), $"tool window {key} has minimize, maximize and close buttons");
                if (key == "batch")
                {
                    await using var queue = await BatchVerification.PopulateAsync(model.Batch);
                    foreach (var size in new[] { new Size(1000, 760), new Size(820, 680) })
                    {
                        tool.Width = size.Width; tool.Height = size.Height; tool.UpdateLayout();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        await Task.Delay(150);
                        var view = Descendants(tool).OfType<BatchView>().Single();
                        var footer = (FrameworkElement)view.FindName("BatchFooter");
                        var add = (FrameworkElement)view.FindName("BatchAddFiles");
                        check(footer.TransformToAncestor(tool).Transform(new Point(0, footer.ActualHeight)).Y <= tool.ActualHeight && add.IsVisible,
                            $"Batch footer and add files fit at {size.Width}");
                        Save((Visual)tool.Content, size, Path.Combine(output, $"batch-{size.Width}.png"));
                    }
                    model.Batch.KindIndex = 1; tool.UpdateLayout();
                    await Task.Delay(150);
                    Save((Visual)tool.Content, new(tool.ActualWidth, tool.ActualHeight), Path.Combine(output, "batch-subtitle.png"));
                }
            }
            SettingsWindow? settingsWindow = null;
            foreach (string tab in new[] { "general", "record", "capture", "player", "subtitles", "models", "storage", "hotkeys", "about", "live", "translation" })
            {
                model.OpenSettings(tab); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var settingsTool = (SettingsWindow)window.ToolWindows!.Windows["settings"];
                settingsWindow ??= settingsTool;
                check(ReferenceEquals(settingsWindow, settingsTool) && settingsTool.Owner == window, $"same settings window tab {tab}");
                settingsTool.UpdateLayout(); await Task.Delay(250);
                var tabs = ((TabControl)settingsTool.FindName("SettingsTabs")).Items.OfType<TabItem>().ToArray();
                check(tabs.Length == 9 && tabs.All(t => t.IsVisible && t.ActualHeight > 0), "all nine settings tabs remain visible " + tab);
                if (tab == "record") check(Descendants(settingsTool).OfType<ComboBox>().Count() >= 6, "recording settings render all source and encoding controls");
                Save((Visual)settingsTool.Content, new(settingsTool.ActualWidth, settingsTool.ActualHeight), Path.Combine(output, "settings-" + tab + ".png"));
                check(settingsTool.FindName("CaptureSettingsHost") is ContentControl, "capture settings extension host exists " + tab);
                check(HasWindowButtons(settingsTool), "settings window has minimize, maximize and close buttons " + tab);
            }
            var resultWindow = window.ToolWindows!.Windows["result"];
            var menu = Descendants(resultWindow).OfType<Wpf.Ui.Controls.DropDownButton>().First();
            var flyout = menu.Flyout as ContextMenu ?? throw new InvalidOperationException("Result menu is missing.");
            flyout.PlacementTarget = menu; flyout.IsOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(flyout.Items.OfType<MenuItem>().All(i => i.Command is not null), "result menu commands resolve across popup boundary");
            flyout.IsOpen = false;
            foreach (var tool in window.ToolWindows.Windows.Values.ToArray()) tool.Close();
            await recorder.Start(model.Record.CreateRequest(model.Record.SelectedSource!, null));
            RecordingCaptureVerification.RenderRegionBar(output, model, check);
            FloatingRecorderWindow floating = new() { DataContext = new FloatingRecorderViewModel(model), ShowActivated = false, Opacity = 0 };
            List<string> nativeWarnings = [];
            FloatingRecorderInterop.Attach(floating, window, nativeWarnings.Add);
            nint foreground = NativeMethods.GetForegroundWindow();
            floating.Show();
            var floatingRoot = (FrameworkElement)floating.Content;
            floatingRoot.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Save(floatingRoot, new(floatingRoot.ActualWidth, floatingRoot.ActualHeight), Path.Combine(output, "floating.png"));
            check(floating.Topmost && !floating.ShowActivated, "floating is topmost and does not request activation");
            nint floatingHandle = new WindowInteropHelper(floating).Handle;
            NativeMethods.GetWindowRect(floatingHandle, out var bar);
            var workArea = Services.Capture.RecordingBar.WorkArea(model.ActiveRequest?.Source.Bounds ?? new(bar.Left, bar.Top, bar.Right - bar.Left, bar.Bottom - bar.Top));
            int inset = workArea.Right - bar.Right;
            check(inset is >= 12 and <= 48 && bar.Top - workArea.Y == inset && bar.Left >= workArea.X && bar.Bottom <= workArea.Bottom, "floating recorder is pinned to the top-right of the work area");
            nint outside = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);
            try
            {
                System.Runtime.InteropServices.Marshal.StructureToPtr(new NativeMethods.Rect { Left = -90000, Top = -90000, Right = -89660, Bottom = -89956 }, outside, false);
                NativeMethods.SendMessage(floatingHandle, 0x0216, 0, outside);
                var kept = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.Rect>(outside);
                check(System.Windows.Forms.Screen.AllScreens.Any(x => x.WorkingArea.Contains(System.Drawing.Rectangle.FromLTRB(kept.Left, kept.Top, kept.Right, kept.Bottom))), "dragging cannot move the floating recorder off screen");
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(outside); }
            var barButtons = Descendants(floatingRoot).OfType<Wpf.Ui.Controls.Button>().ToArray();
            check(barButtons.Length == 4 && barButtons.All(x => x.ActualWidth == 32 && x.ActualHeight == 32) && barButtons[^1].TranslatePoint(new(32, 0), floatingRoot).X <= floatingRoot.ActualWidth,
                "floating recorder shows four compact buttons without clipping");
            check((NativeMethods.GetWindowLongPtr(floatingHandle, -20).ToInt64() & 0x08000000) != 0, "native WS_EX_NOACTIVATE set on floating recorder");
            check(NativeMethods.SendMessage(floatingHandle, 0x0021, 0, 0) == 3, "mouse activation returns MA_NOACTIVATE");
            check(NativeMethods.GetForegroundWindow() == foreground, "showing floating recorder leaves foreground unchanged");
            bool affinity = NativeMethods.GetWindowDisplayAffinity(floatingHandle, out uint value) && value == 0x11;
            check(affinity || nativeWarnings.Count > 0, "capture affinity verified or explicit fallback reported");
            await File.WriteAllLinesAsync(Path.Combine(output, "native-check.log"), new[] {
                $"WDA_EXCLUDEFROMCAPTURE readback: {affinity}",
                "No real capture tested. Foreground/style/message checks are automated only."
            }.Concat(nativeWarnings));
            floating.Close(); await recorder.Cancel();
            await VerifyHotkeys(window, model, check);
            foreach (var tool in window.ToolWindows!.Windows.Values.ToArray()) tool.Close();
            await VerifyOverlays(window, check);
            await OverlayVerification.RenderBorders(output, window, model, check);
            await VerifyTray(model, recorder, check);
            listener.Flush();
            check(new FileInfo(bindings).Length == 0, "zero WPF binding warnings");
        }
        finally { window.Close(); PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); }
    }
    private static async Task VerifyHotkeys(Window main, MainViewModel model, Action<bool, string> check)
    {
        nint firstHandle = new WindowInteropHelper(main).Handle;
        Window other = new() { ShowActivated = false };
        nint secondHandle = new WindowInteropHelper(other).EnsureHandle();
        try
        {
            using GlobalHotkeys first = new(firstHandle, model);
            using GlobalHotkeys conflicting = new(secondHandle, model);
            check(model.PlatformNotice.Contains("Ctrl+Alt+R", StringComparison.Ordinal) && model.PlatformNotice.Contains("Ctrl+Alt+P", StringComparison.Ordinal), "native hotkey conflicts are reported for both bindings");
            NativeMethods.SendMessage(firstHandle, 0x0312, 1, 0);
            check(model.IsRecordingActive, "WM_HOTKEY record starts fake recording");
            NativeMethods.SendMessage(firstHandle, 0x0312, 2, 0);
            check(model.State == RecordingState.Paused, "WM_HOTKEY pause toggles state");
            NativeMethods.SendMessage(firstHandle, 0x0312, 1, 0);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            check(model.State == RecordingState.Ready && model.LastOpenedWindow == "recording-edit", "WM_HOTKEY record stops into recording editor");
        }
        finally { other.Close(); }
    }
    private static async Task VerifyOverlays(Window main, Action<bool, string> check)
    {
        var monitor = new WindowsCaptureSourceProvider().GetScreens().First();
        RecordingOverlays overlays = new();
        using (CancellationTokenSource cancel = new())
        {
            Task<PixelRect?> selecting = overlays.SelectRegion(monitor, cancel.Token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var overlay = System.Windows.Application.Current.Windows.OfType<Window>().Single(w => w != main);
            NativeMethods.GetWindowRect(new WindowInteropHelper(overlay).Handle, out var bounds);
            check(bounds.Left == monitor.Bounds.X && bounds.Top == monitor.Bounds.Y && bounds.Right == monitor.Bounds.Right && bounds.Bottom == monitor.Bounds.Bottom, "region overlay covers exact physical monitor bounds");
            cancel.Cancel();
            check(await selecting is null, "cancel region closes native overlay without selection");
        }
        check(await overlays.Countdown(0, monitor, CancellationToken.None), "zero countdown creates no overlay");
        using (CancellationTokenSource cancel = new())
        {
            Task<bool> countdown = overlays.Countdown(3, monitor, cancel.Token);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); cancel.Cancel();
            check(!await countdown, "cancel three-second countdown closes native overlay");
        }
        check(System.Windows.Application.Current.Windows.OfType<Window>().All(w => w == main), "no native overlay windows leaked");
    }
    private static async Task VerifyTray(MainViewModel model, FakeRecordingController recorder, Action<bool, string> check)
    {
        // Start before attaching the host so this check does not show an interactive floating bar.
        await recorder.Start(model.Record.CreateRequest(model.Record.SelectedSource!, null));
        MainWindow window = new() { DataContext = model, ShowActivated = false, Opacity = 0 };
        try
        {
            using DesktopHost host = new(window, model, new Interaction());
            window.Show(); window.Close();
            check(!window.IsVisible && model.IsRecordingActive, "closing active recorder hides main window to tray without stopping");
        }
        finally { window.Close(); await recorder.Cancel(); }
    }
    private static void Save(Visual visual, Size size, string path)
    {
        RenderTargetBitmap bitmap = new((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        PngBitmapEncoder encoder = new(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(path); encoder.Save(file);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
