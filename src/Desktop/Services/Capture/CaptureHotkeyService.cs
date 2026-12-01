using System.Windows.Interop;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>Owns its message-only HWND; never attaches to the player or the recorder hotkeys.</summary>
public sealed class CaptureHotkeyService : IDisposable
{
    private readonly HwndSource source;
    private readonly Action open;
    private readonly Action<string> notice;
    private readonly Func<nint, int, uint, uint, bool> register;
    private readonly Action<nint, int> unregister;
    private int registeredId;
    private bool disposed;
    public CaptureHotkey? Current { get; private set; }

    public CaptureHotkeyService(Action open, Action<string> notice) : this(open, notice,
        NativeMethods.RegisterHotKey, (h, id) => NativeMethods.UnregisterHotKey(h, id)) { }

    internal CaptureHotkeyService(Action open, Action<string> notice,
        Func<nint, int, uint, uint, bool> register, Action<nint, int> unregister)
    {
        this.open = open; this.notice = notice; this.register = register; this.unregister = unregister;
        source = new(new HwndSourceParameters("NeveMedia.Capture.Hotkey")
        { ParentWindow = new(-3), WindowStyle = 0, Width = 0, Height = 0 });
        source.AddHook(Hook);
    }

    public bool TryChange(string text, out string? error)
    {
        source.Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(disposed, this);
        if (!CaptureHotkey.TryParse(text, out var key))
        { error = "Phím tắt không hợp lệ. Dùng ít nhất một phím Ctrl, Alt, Shift hoặc Win (trừ F1–F24)."; return false; }
        if (Current == key) { error = null; return true; }
        int nextId = registeredId == 1 ? 2 : 1;
        // Acquire first, so a conflict can never take the old gesture away.
        if (!register(source.Handle, nextId, (uint)key.Modifiers | 0x4000, key.VirtualKey))
        { error = CaptureHotkey.ConflictMessage(key.ToString()); notice(error); return false; }
        if (registeredId != 0) unregister(source.Handle, registeredId);
        registeredId = nextId; Current = key; error = null; return true;
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && registeredId != 0 && (int)wParam == registeredId && !disposed)
        { handled = true; open(); }
        return 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        source.Dispatcher.VerifyAccess(); disposed = true;
        if (registeredId != 0) unregister(source.Handle, registeredId);
        source.RemoveHook(Hook); source.Dispose();
    }
}
