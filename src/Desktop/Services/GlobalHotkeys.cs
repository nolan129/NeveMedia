using System.Runtime.InteropServices;
using System.Windows.Interop;
using NeveMedia.Desktop.ViewModels;
using NeveMedia.Desktop.Services.Ai;

namespace NeveMedia.Desktop.Services;

internal sealed class GlobalHotkeys : IDisposable
{
    private readonly HwndSource source;
    private readonly MainViewModel model;
    private readonly List<int> registered = [];
    public GlobalHotkeys(nint handle, MainViewModel model)
    {
        this.model = model; source = HwndSource.FromHwnd(handle)!; source.AddHook(Hook);
        Register(1, 0x52, "Ctrl+Alt+R"); Register(2, 0x50, "Ctrl+Alt+P");
        Register(3, 0x4C, "Ctrl+Alt+L");
    }
    private void Register(int id, uint key, string label)
    {
        // Ctrl + Alt + MOD_NOREPEAT. Escape is never registered globally.
        if (NativeMethods.RegisterHotKey(source.Handle, id, 0x0002 | 0x0001 | 0x4000, key)) registered.Add(id);
        else model.AddPlatformNotice(UiText.Format("HotkeyConflict", label, Marshal.GetLastWin32Error()));
    }
    private nint Hook(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0312) return 0;
        if ((int)wParam == 1) { model.ToggleRecordingCommand.Execute(null); handled = true; }
        else if ((int)wParam == 2) { model.PauseCommand.Execute(null); handled = true; }
        else if ((int)wParam == 3) { ToggleLive(model); handled = true; }
        return 0;
    }
    /// <summary>Unlike the menu command this says why nothing happens: the user may not be looking at the application.</summary>
    internal static void ToggleLive(MainViewModel model)
    {
        var live = SubtitleGateway.For(model).Live;
        if (live is null) model.AddPlatformNotice("Phụ đề trực tiếp chưa khả dụng. Mở Cài đặt > Model & Tài nguyên.");
        else if (!live.IsTransitioning)
        {
            if (live.CanStop) live.StopCommand.Execute(null);
            else if (live.CanStart) live.StartCommand.Execute(null);
            else model.AddPlatformNotice(live.UnavailableReason);
        }
    }
    public void Dispose()
    {
        foreach (int id in registered) NativeMethods.UnregisterHotKey(source.Handle, id);
        source.RemoveHook(Hook);
    }
}
