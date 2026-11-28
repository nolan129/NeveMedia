using NeveMedia.Desktop.Services;

namespace NeveMedia.Desktop.ViewModels;

public sealed record LiveMonitorChoice(string Id, string Name);

public sealed class LiveOverlaySettingsViewModel : ObservableObject
{
    private readonly Func<Task<LiveOverlayPreferences>> load;
    private readonly Func<LiveOverlayPreferences, Task> save;
    private readonly Action<Action> dispatch;
    private LiveOverlayPreferences preferences = new(), durable = new();
    private Task pending = Task.CompletedTask;
    private string status = "", captureNotice = "";
    private bool moving, closed;
    public LiveOverlaySettingsViewModel(Func<Task<LiveOverlayPreferences>> load, Func<LiveOverlayPreferences, Task> save,
        IReadOnlyList<LiveMonitorChoice> monitors, Action<Action> dispatch)
    {
        this.load = load; this.save = save; Monitors = monitors; this.dispatch = dispatch;
        DoneCommand = new(_ => IsMoving = false, _ => IsMoving);
    }
    public IReadOnlyList<LiveMonitorChoice> Monitors { get; }
    public LiveOverlayPreferences Preferences => preferences;
    public double FontSize { get => preferences.FontSize; set => Change(preferences with { FontSize = value }); }
    public double BackgroundPercent { get => preferences.BackgroundPercent; set => Change(preferences with { BackgroundPercent = value }); }
    public bool ExcludeFromCapture { get => preferences.ExcludeFromCapture; set => Change(preferences with { ExcludeFromCapture = value }); }
    public LiveMonitorChoice? SelectedMonitor
    {
        get => Monitors.FirstOrDefault(m => m.Id == preferences.Monitor) ?? Monitors.FirstOrDefault();
        set { if (value is not null) Change(preferences with { Monitor = value.Id }); }
    }
    public bool IsMoving { get => moving; set { if (!closed && Set(ref moving, value)) { Changed(nameof(MoveLabel)); PresentationChanged?.Invoke(); } } }
    public string MoveLabel => IsMoving ? "Đang di chuyển · kéo hộp chữ hoặc góc dưới phải để đổi kích thước" : "Di chuyển overlay";
    public string Status => status;
    public string CaptureNotice => captureNotice;
    public RelayCommand DoneCommand { get; }
    public event Action? PresentationChanged;
    public async Task InitializeAsync()
    {
        try { preferences = durable = (await Task.Run(load)).Normalize(); Notify(); }
        catch (Exception) { status = "Không đọc được cài đặt phụ đề trực tiếp. Đang dùng mặc định."; Changed(nameof(Status)); }
    }
    public void SetCaptureNotice(string value) { if (captureNotice != value) { captureNotice = value; Changed(nameof(CaptureNotice)); } }
    public void RememberGeometry(double x, double y, double width, double height) =>
        Change(preferences with { X = x, Y = y, Width = width, Height = height });
    private void Change(LiveOverlayPreferences next)
    {
        next = next.Normalize();
        if (closed || next == preferences) return;
        preferences = next; Notify();
        var previous = pending;
        pending = Task.Run(PersistAsync);
        async Task PersistAsync()
        {
            await previous;
            try
            {
                await save(next).ConfigureAwait(false); durable = next;
                dispatch(() => { if (!closed) { status = "Đã lưu cài đặt overlay."; Changed(nameof(Status)); } });
            }
            catch (Exception)
            {
                var restored = durable;
                dispatch(() =>
                {
                    if (closed) return;
                    if (preferences == next) { preferences = restored; Notify(); }
                    status = "Không lưu được cài đặt overlay. Hãy thử lại."; Changed(nameof(Status));
                });
            }
        }
    }
    private void Notify()
    {
        foreach (string name in new[] { nameof(FontSize), nameof(BackgroundPercent), nameof(ExcludeFromCapture), nameof(SelectedMonitor) }) Changed(name);
        PresentationChanged?.Invoke();
    }
    public Task FlushAsync() => pending;
    public Task ShutdownAsync() { IsMoving = false; closed = true; return pending; }
}
