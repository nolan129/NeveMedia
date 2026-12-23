using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using NeveMedia.Application;
using NeveMedia.Desktop.ViewModels.Capture;
using NeveMedia.Infrastructure.Ocr;

namespace NeveMedia.Desktop.Services.Capture;

public sealed class CaptureService : IDisposable
{
    private readonly IArtifactStore store;
    private readonly Dispatcher dispatcher;
    private readonly CaptureHotkeyService hotkey;
    private readonly Dictionary<CaptureMode, ICaptureModeHandler> handlers;
    private CaptureSession? session;
    private bool opening, disposed;
    private Task persistence = Task.CompletedTask;
    public Action<string>? Notice { get; set; }
    public Func<bool>? IsRecordingActive { get; set; }
    public bool IsOpen => opening || session is not null;
    public string HotkeyText => Preferences.Hotkey;
    public CapturePreferences Preferences { get; private set; } = new();
    public CaptureSettingsViewModel Settings { get; }
    public OcrModeHandler? OcrHandler { get; private set; }
    public ICaptureTranslationService? TranslationService { get; set; }
    public TimeSpan? LastSnapshotTime { get; private set; }
    public event EventHandler? HotkeyTextChanged;
    public event EventHandler? PreferencesChanged;

    public CaptureService(IArtifactStore store, Action<string>? notice = null, IOcrService? ocr = null)
    {
        this.store = store; Notice = notice; dispatcher = Dispatcher.CurrentDispatcher;
        hotkey = new(Open, Report);
        handlers = new ICaptureModeHandler[] { new ScreenshotModeHandler(), new ScrollModeHandler(() => Preferences, Report),
            new UpcomingCaptureModeHandler(CaptureMode.Recording), new UpcomingCaptureModeHandler(CaptureMode.Ocr) }.ToDictionary(x => x.Mode);
        Settings = new(this);
        if (ocr is not null) RegisterModeHandler(new OcrModeHandler(ocr, () => Preferences));
    }
    public async Task InitializeAsync()
    {
        dispatcher.VerifyAccess();
        var saved = await CapturePreferences.LoadAsync(store);
        if (disposed) return;
        bool changed = Preferences.Hotkey != saved.Hotkey;
        Preferences = saved; hotkey.TryChange(HotkeyText, out _); PreferencesChanged?.Invoke(this, EventArgs.Empty);
        if (changed) HotkeyTextChanged?.Invoke(this, EventArgs.Empty);
    }
    public bool TrySetHotkey(string text, out string? error)
    {
        dispatcher.VerifyAccess();
        if (!hotkey.TryChange(text, out error)) return false;
        if (HotkeyText == hotkey.Current!.Value.ToString()) return true;
        Preferences = Preferences with { Hotkey = hotkey.Current.Value.ToString() };
        HotkeyTextChanged?.Invoke(this, EventArgs.Empty); Save(); return true;
    }
    public void SetOptions(string language, string folder, string format)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        if (language is not ("auto" or "vi" or "en" or "zh") || format is not ("png" or "jpg") || !Path.IsPathFullyQualified(folder))
            throw new ArgumentException("Cài đặt chụp màn hình không hợp lệ; thư mục phải là đường dẫn đầy đủ.");
        Preferences = Preferences with { OcrLanguage = language, SaveFolder = folder, ImageFormat = format }; Save();
    }
    public void SetWatermarkText(string value)
    {
        dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        if (value.Length > 160 || value.Any(char.IsControl)) throw new ArgumentException("Watermark tối đa 160 ký tự, trên một dòng.");
        Preferences = Preferences with { WatermarkText = value }; Save();
    }
    private void Save()
    {
        var snapshot = Preferences;
        var previous = persistence;
        persistence = Task.Run(() => PersistAfter(previous, snapshot));
        PreferencesChanged?.Invoke(this, EventArgs.Empty);
    }
    private async Task PersistAfter(Task previous, CapturePreferences snapshot)
    {
        await previous.ConfigureAwait(false);
        try { await snapshot.SaveAsync(store).ConfigureAwait(false); }
        catch (Exception error) { Report("Không lưu được cài đặt chụp màn hình: " + error.Message); }
    }
    public Task FlushAsync() => persistence;
    public void RegisterModeHandler(ICaptureModeHandler handler)
    {
        dispatcher.VerifyAccess();
        if (IsOpen) throw new InvalidOperationException("Đóng bộ công cụ trước khi thay chế độ.");
        handlers[handler.Mode] = handler;
        if (handler is OcrModeHandler ocr) OcrHandler = ocr;
    }
    public void Open() => Open(null);
    /// <param name="taken">The screen as it was when the user asked, when the application first had to start.</param>
    public void Open(Task<DesktopSnapshot>? taken)
    {
        if (!dispatcher.CheckAccess()) { dispatcher.BeginInvoke(() => Open(taken)); return; }
        if (disposed || IsOpen) return;
        if (IsRecordingActive?.Invoke() == true) { Report("Đang quay"); return; }
        opening = true; _ = OpenAsync(taken);
    }
    private async Task OpenAsync(Task<DesktopSnapshot>? taken)
    {
        try
        {
            var snapshot = await (taken ?? Task.Run(DesktopSnapshot.Take));
            if (disposed) return;
            LastSnapshotTime = snapshot.CaptureTime;
            Trace.WriteLine($"NeveMedia capture: {snapshot.CaptureTime.TotalMilliseconds:F1} ms");
            if (IsRecordingActive?.Invoke() == true) { Report("Đang quay"); return; }
            session = new(snapshot, Preferences, handlers, Report) { TranslationService = TranslationService };
            session.Closed += SessionClosed;
            session.Show();
        }
        catch (Exception error)
        {
            session?.Dispose(); session = null;
            Report("Không mở được bộ công cụ: " + error.Message);
        }
        finally { opening = false; }
    }
    private void SessionClosed(object? sender, EventArgs e)
    {
        if (session is not null) session.Closed -= SessionClosed;
        session = null;
    }
    internal void Report(string message)
    {
        if (dispatcher.CheckAccess()) Notice?.Invoke(message);
        else if (!dispatcher.HasShutdownStarted) _ = dispatcher.BeginInvoke(() => Notice?.Invoke(message));
    }
    public void Dispose()
    {
        if (disposed) return; dispatcher.VerifyAccess(); disposed = true;
        session?.Dispose(); session = null; hotkey.Dispose(); Settings.Dispose();
        // No dispatcher continuations in persistence: drain before the root disposes the store.
        persistence.GetAwaiter().GetResult();
    }
}

/// <summary>Shell integration point without changes to MainViewModel or DesktopHost.</summary>
public static class CaptureGateway
{
    private static readonly ConditionalWeakTable<object, CaptureService> Services = new();
    public static void Attach(object owner, CaptureService service) => Services.Add(owner, service);
    public static CaptureService? For(object owner) => Services.TryGetValue(owner, out var service) ? service : null;
}
