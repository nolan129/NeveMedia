using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PoC2;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--smoke" && args.Length != 4) return 2;
        var app = new Application();
        var window = new PlayerWindow(args);
        return app.Run(window);
    }
}

sealed class PlayerWindow : Window
{
    readonly VideoHost video = new();
    readonly StackPanel controls = new();
    readonly TextBlock status = new() { Margin = new(8), TextWrapping = TextWrapping.Wrap };
    readonly ComboBox audio = new() { Width = 230, Margin = new(4) };
    readonly ComboBox subs = new() { Width = 230, Margin = new(4) };
    readonly Slider seek = new() { Minimum = 0, Maximum = 1, Margin = new(8) };
    readonly TextBox cue = new() { Text = "Phụ đề live — xin chào!", Width = 250, Margin = new(4) };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly string[] args;
    Mpv? mpv;
    bool draggingSeek, refreshingTracks, fullscreen;
    Rect savedBounds;
    WindowState savedState;
    string? trackSignature;
    int cueVersion;
    public PlayerWindow(string[] args)
    {
        this.args = args;
        Title = "NeveMedia · PoC2 libmpv (F11 / Esc)";
        Width = 1100; Height = 800; MinWidth = 700; MinHeight = 520;
        var grid = new Grid();
        grid.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(video); Grid.SetRow(controls, 1); grid.Children.Add(controls);
        controls.Background = System.Windows.Media.Brushes.WhiteSmoke;
        var row = new WrapPanel(); controls.Children.Add(row);
        Add(row, "Open MP4", () => { var d = new OpenFileDialog { Filter = "Video|*.mp4;*.mkv;*.webm;*.mov|All|*.*" }; if (d.ShowDialog(this) == true) Open(d.FileName); });
        Add(row, "Play / Pause", () => Player.Command("cycle", "pause"));
        Add(row, "−5 s", () => Player.Command("seek", "-5", "relative+exact"));
        Add(row, "+5 s", () => Player.Command("seek", "5", "relative+exact"));
        Add(row, "Fullscreen (F11)", ToggleFullscreen);
        var speed = new ComboBox { Width = 75, Margin = new(4), ItemsSource = new[] { "0.5", "0.75", "1", "1.25", "1.5", "2" }, SelectedIndex = 2 };
        speed.SelectionChanged += (_, _) => Run(() => Player.Set("speed", (string)speed.SelectedItem)); row.Children.Add(speed);
        row.Children.Add(new TextBlock { Text = "Volume", VerticalAlignment = VerticalAlignment.Center });
        var volume = new Slider { Minimum = 0, Maximum = 100, Value = 50, Width = 120, Margin = new(4) };
        volume.ValueChanged += (_, _) => { if (mpv != null) Run(() => Player.Set("volume", volume.Value.ToString(CultureInfo.InvariantCulture))); }; row.Children.Add(volume);
        seek.PreviewMouseLeftButtonDown += (_, _) => draggingSeek = true;
        seek.PreviewMouseLeftButtonUp += (_, _) => { draggingSeek = false; Run(() => Player.Command("seek", seek.Value.ToString(CultureInfo.InvariantCulture), "absolute+exact")); };
        seek.PreviewKeyUp += (_, _) => Run(() => Player.Command("seek", seek.Value.ToString(CultureInfo.InvariantCulture), "absolute+exact"));
        controls.Children.Add(seek);
        var tracks = new WrapPanel(); controls.Children.Add(tracks);
        tracks.Children.Add(audio); tracks.Children.Add(subs);
        audio.SelectionChanged += (_, _) => { if (!refreshingTracks && audio.SelectedItem is Track t) Run(() => Player.Set("aid", t.Id)); };
        subs.SelectionChanged += (_, _) => { if (!refreshingTracks && subs.SelectedItem is Track t) Run(() => Player.Set("sid", t.Id)); };
        Add(tracks, "Load SRT", () => { var d = new OpenFileDialog { Filter = "Subtitles|*.srt;*.ass;*.vtt" }; if (d.ShowDialog(this) == true) Player.Command("sub-add", d.FileName, "select"); });
        var live = new WrapPanel(); controls.Children.Add(live); live.Children.Add(cue);
        Add(live, "Live cue (4 s)", () => _ = ShowCueAsync());
        Add(live, "Clear cue", () => { cueVersion++; Player.Command("osd-overlay", "1", "none", ""); });
        Add(live, "Dispose player", DisposePlayer);
        controls.Children.Add(status); Content = grid;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && fullscreen) { ToggleFullscreen(); e.Handled = true; } else if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; } };
        video.EscapePressed += () => { if (fullscreen) ToggleFullscreen(); };
        timer.Tick += (_, _) => Poll();
        Loaded += async (_, _) =>
        {
            try
            {
                string evidence = args.Length >= 4 && args[0] == "--smoke" ? Path.GetFullPath(args[3]) : Path.Combine(AppContext.BaseDirectory, "session-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(evidence);
                mpv = new(video.Child, Path.Combine(evidence, "mpv.log"));
                Player.Set("volume", "50"); timer.Start();
                if (args.Length >= 4 && args[0] == "--smoke") await SmokeAsync(args[1], args[2], evidence);
                else if (args.Length > 0) Open(Path.GetFullPath(args[0]));
            }
            catch (Exception ex)
            {
                status.Text = ex.ToString();
                if (args.Length > 0 && args[0] == "--smoke") { Directory.CreateDirectory(args[3]); File.WriteAllText(Path.Combine(args[3], "startup-error.txt"), ex.ToString()); Application.Current.Shutdown(1); }
            }
        };
        Closing += (_, _) => DisposePlayer();
    }
    Mpv Player => mpv ?? throw new InvalidOperationException("Player is closed; restart the app.");
    void Run(Action action) { try { action(); } catch (Exception ex) { status.Text = ex.Message; } }
    static void Add(Panel parent, string text, Action action)
    {
        var b = new Button { Content = text, Margin = new(4), Padding = new(8, 4, 8, 4) };
        b.Click += (_, _) => ((PlayerWindow)Window.GetWindow(b)).Run(action); parent.Children.Add(b);
    }
    void Open(string file) { Player.Command("loadfile", Path.GetFullPath(file)); Player.Set("pause", "no"); }
    static string EscapeAss(string text) => text.Replace("\\", "\\\uFEFF").Replace("{", "\\{").Replace("}", "\\}").Replace("\r", "").Replace("\n", "\\N");
    void Overlay(string text) => Player.Command("osd-overlay", "1", "ass-events", "{\\an2\\pos(640,640)\\fs32\\bord2\\1c&H00FFFF&}" + EscapeAss(text), "1280", "720");
    async Task ShowCueAsync()
    {
        int version = ++cueVersion;
        Overlay(cue.Text);
        await Task.Delay(4000);
        if (version == cueVersion && mpv != null) Run(() => Player.Command("osd-overlay", "1", "none", ""));
    }
    void DisposePlayer() { timer.Stop(); cueVersion++; mpv?.Dispose(); mpv = null; status.Text = "Player disposed; file handles released."; }
    void Poll()
    {
        if (mpv == null) return;
        try
        {
            mpv.DrainEvents();
            double pos = mpv.Number("time-pos"), duration = mpv.Number("duration");
            if (!draggingSeek && double.IsFinite(pos) && double.IsFinite(duration)) { seek.Maximum = Math.Max(1, duration); seek.Value = pos; }
            using var process = Process.GetCurrentProcess();
            status.Text = $"time-pos {pos:F2} / {duration:F2}s · pause {mpv.Get("pause")} · speed {mpv.Get("speed")} · hwdec {mpv.Get("hwdec-current")} · DPI {Win32.GetDpiForWindow(video.Child)} · WS {process.WorkingSet64 / 1048576d:F1} MiB";
            var list = mpv.Tracks(); string sig = string.Join("|", list) + mpv.Get("aid") + "/" + mpv.Get("sid");
            if (sig != trackSignature)
            {
                refreshingTracks = true;
                try
                {
                    audio.ItemsSource = list.Where(t => t.Type == "audio").ToList(); audio.SelectedItem = audio.Items.Cast<Track>().FirstOrDefault(t => t.Id == mpv.Get("aid"));
                    subs.ItemsSource = new[] { new Track("sub", "no", "Off", "") }.Concat(list.Where(t => t.Type == "sub")).ToList(); subs.SelectedItem = subs.Items.Cast<Track>().FirstOrDefault(t => t.Id == mpv.Get("sid"));
                    trackSignature = sig;
                }
                finally { refreshingTracks = false; }
            }
        }
        catch (Exception ex) { timer.Stop(); status.Text = ex.ToString(); }
    }
    void ToggleFullscreen()
    {
        if (!fullscreen)
        {
            savedState = WindowState; savedBounds = RestoreBounds;
            var info = new Win32.MonitorInfo { Size = Marshal.SizeOf<Win32.MonitorInfo>() };
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (!Win32.GetMonitorInfoW(Win32.MonitorFromWindow(hwnd, 2), ref info)) throw new InvalidOperationException("GetMonitorInfo failed");
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            if (!Win32.SetWindowPos(hwnd, 0, info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top, 0x24)) throw new InvalidOperationException("SetWindowPos failed");
            fullscreen = true;
        }
        else
        {
            fullscreen = false; WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize;
            Left = savedBounds.Left; Top = savedBounds.Top; Width = savedBounds.Width; Height = savedBounds.Height; WindowState = savedState;
        }
    }
    bool NoOverlap()
    {
        if (!Win32.GetWindowRect(video.Child, out var rect)) return false;
        var top = controls.PointToScreen(new Point(0, 0));
        return rect.Right > rect.Left && rect.Bottom > rect.Top && top.Y >= rect.Bottom - 1;
    }
    async Task WaitFor(Func<bool> predicate, string description, int timeout = 10000)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate()) { if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException(description); await Task.Delay(100); }
    }
    async Task SmokeAsync(string source, string srt, string evidence)
    {
        var checks = new List<object>();
        var samples = new List<double>();
        var details = new Dictionary<string, object?>();
        string owned = Path.Combine(evidence, "owned-" + Guid.NewGuid().ToString("N") + ".mp4");
        string renamed = owned + ".renamed";
        bool success = false;
        void Pass(string name, object? value = null) => checks.Add(new { name, pass = true, value });
        try
        {
            // Copy only into an exclusively created, owned fixture; keep the dispatcher responsive.
            await using (var input = new FileStream(Path.GetFullPath(source), FileMode.Open, FileAccess.Read, FileShare.Read, 1048576, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(owned, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1048576, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await input.CopyToAsync(output);
            Open(owned);
            await WaitFor(() => Player.Number("time-pos") > 0.3 && Player.Get("vo-configured") == "yes", "video/time-pos not ready");
            details["mpvVersion"] = Player.Get("mpv-version"); details["videoCodec"] = Player.Get("video-codec");
            details["width"] = Player.Get("video-out-params/w"); details["height"] = Player.Get("video-out-params/h");
            details["fps"] = Player.Get("container-fps"); details["hwdec"] = Player.Get("hwdec-current"); details["audioDevice"] = Player.Get("current-ao");
            Pass("HwndHost parent", Win32.GetParent(video.Child) == new WindowInteropHelper(this).Handle);
            if (Win32.GetParent(video.Child) != new WindowInteropHelper(this).Handle) throw new Exception("Invalid host parent");
            double first = Player.Number("time-pos"); await Task.Delay(900);
            if (!(Player.Number("time-pos") > first + 0.3)) throw new Exception("Playback did not advance"); Pass("play/time-pos");
            Player.Set("pause", "yes"); await Task.Delay(250); first = Player.Number("time-pos"); await Task.Delay(700);
            double delta = Math.Abs(Player.Number("time-pos") - first); if (delta > .15) throw new Exception("Pause drift"); Pass("pause drift seconds", delta);
            Player.Command("seek", "8", "absolute+exact"); await WaitFor(() => Math.Abs(Player.Number("time-pos") - 8) < .3, "seek"); Pass("seek", Player.Number("time-pos"));
            Player.Set("volume", "37"); if (Math.Abs(Player.Number("volume") - 37) > .01) throw new Exception("Volume readback"); Pass("volume", Player.Get("volume"));
            var speeds = new List<object>();
            foreach (string speed in new[] { "0.5", "0.75", "1", "1.25", "1.5", "2" })
            {
                Player.Set("speed", speed); Player.Set("pause", "no");
                double resumePosition = Player.Number("time-pos");
                await WaitFor(() => Player.Get("seeking") == "no" && Player.Number("time-pos") > resumePosition + .15, "playback readiness after speed/resume");
                first = Player.Number("time-pos");
                var sw = Stopwatch.StartNew(); await Task.Delay(1000); double advance = Player.Number("time-pos") - first;
                double expected = double.Parse(speed, CultureInfo.InvariantCulture) * sw.Elapsed.TotalSeconds;
                if (Math.Abs(advance - expected) > .25) throw new Exception($"Speed {speed}: {advance}/{expected}");
                speeds.Add(new { speed, advance, elapsed = sw.Elapsed.TotalSeconds });
            }
            Pass("speed 0.5-2x measured", speeds); Player.Set("speed", "1");
            var tracks = Player.Tracks(); details["initialTracks"] = tracks;
            var audios = tracks.Where(t => t.Type == "audio").ToList(); if (audios.Count < 1) throw new Exception("Need an audio track");
            Player.Set("aid", "no"); await WaitFor(() => Player.Get("aid") == "no", "audio off");
            foreach (var t in audios) { Player.Set("aid", t.Id); await WaitFor(() => Player.Get("aid") == t.Id, "audio track"); } Pass("audio selection", audios);
            Player.Command("sub-add", Path.GetFullPath(srt), "select");
            await WaitFor(() => Player.Tracks().Any(t => t.Type == "sub"), "SRT track");
            Pass("sub-add returned success", Player.Tracks());
            var sub = Player.Tracks().First(t => t.Type == "sub");
            Player.Set("sid", "no"); if (Player.Get("sid") != "no") throw new Exception("subtitle off");
            Player.Set("sid", sub.Id); if (Player.Get("sid") != sub.Id) throw new Exception("subtitle select"); Pass("subtitle off/select", sub.Id);
            Player.Command("seek", "2", "absolute+exact"); await WaitFor(() => (Player.Get("sub-text") ?? "").Contains("SRT"), "SRT cue text"); Pass("SRT active cue", Player.Get("sub-text"));
            Overlay("Live cue 1 — tiếng Việt"); await Task.Delay(350); Overlay("Live cue 2 — cập nhật"); await Task.Delay(350);
            Player.Command("osd-overlay", "1", "none", ""); Pass("ASS overlay add/update/remove commands returned success");
            Width = 900; Height = 650; await Task.Delay(500); if (!NoOverlap()) throw new Exception("Resize overlap"); Pass("resize/non-overlap pixel geometry");
            ToggleFullscreen(); await Task.Delay(700); if (!fullscreen || !NoOverlap()) throw new Exception("Fullscreen overlap"); Pass("fullscreen/non-overlap geometry");
            // Exercise the actual WPF Esc handler; this does not simulate physical keyboard focus.
            RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Escape) { RoutedEvent = PreviewKeyDownEvent });
            await Task.Delay(500); if (fullscreen || WindowStyle != WindowStyle.SingleBorderWindow) throw new Exception("Esc restore"); Pass("routed Esc restores window");
            details["dpi"] = Win32.GetDpiForWindow(video.Child);
            Player.Command("seek", "10", "absolute+exact"); Player.Set("pause", "no");
            await Task.Delay(3000); // Warm-up after the last seek/resize.
            double start = Player.Number("time-pos");
            for (int i = 0; i < 12; i++) { await Task.Delay(1000); using var p = Process.GetCurrentProcess(); p.Refresh(); samples.Add(p.WorkingSet64 / 1048576d); }
            if (Player.Number("time-pos") <= start + 9) throw new Exception("Playback stalled during RAM measurement");
            if (Player.Get("video-out-params/w") != "1920" || Player.Get("video-out-params/h") != "1080") throw new Exception("RAM fixture is not 1080p");
            details["ramTimePosStart"] = start; details["ramTimePosEnd"] = Player.Number("time-pos");
            details["frameDrops"] = Player.Get("frame-drop-count");
            Pass("1080p RAM sampling while playing", samples.Count);
            DisposePlayer();
            using (new FileStream(owned, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.Move(owned, renamed); File.Delete(renamed);
            Pass("dispose/exclusive-open/rename/delete owned fixture"); success = true;
        }
        catch (Exception ex) { checks.Add(new { name = "failure", pass = false, value = ex.ToString() }); }
        finally
        {
            DisposePlayer();
            var sorted = samples.Order().ToArray();
            File.WriteAllText(Path.Combine(evidence, "results.json"), JsonSerializer.Serialize(new
            {
                success, timestamp = DateTimeOffset.Now, processId = Environment.ProcessId, framework = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(), checks, details,
                workingSetMiB = new { samples, min = sorted.Length == 0 ? (double?)null : sorted[0], median = sorted.Length == 0 ? (double?)null : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2, max = sorted.Length == 0 ? (double?)null : sorted[^1] },
                manual = new[] { "Visual video/SRT/ASS confirmation", "physical Esc with native focus", "resize/fullscreen visible controls", "cross-monitor different DPI" }
            }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(success ? 0 : 1);
        }
    }
}
