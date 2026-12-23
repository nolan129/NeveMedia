//! The part of NeveMedia that stays in the notification area: the icon, its menu and the global hotkeys. It loads neither Slint nor
//! libmpv, so it costs a few megabytes. The C# application is started when something is asked of it and leaves again when idle.
//! While that application runs it is "attached": it owns the hotkeys itself, exactly as it does without this process.
use crate::hotkey::{self, Hotkey};
use crate::ipc::{self, wide, Answer, Request};
use std::cell::RefCell;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Duration;
use windows_sys::Win32::Foundation::*;
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::SystemInformation::GetTickCount64;
use windows_sys::Win32::System::Threading::{OpenProcess, WaitForSingleObject, INFINITE, PROCESS_SYNCHRONIZE};
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{RegisterHotKey, UnregisterHotKey, MOD_NOREPEAT};
use windows_sys::Win32::UI::Shell::*;
use windows_sys::Win32::UI::WindowsAndMessaging::*;

const ICON: u32 = WM_APP + 1;
const PIPE: u32 = WM_APP + 2;
const DETACHED: u32 = WM_APP + 3;
const BALLOON: u32 = WM_APP + 4;
const RETRY: usize = 1;
const UPKEEP: usize = 2;
const NAME: &str = "Media Toolkit";
/// The C# application recovers interrupted recordings and applies the retention rules when it starts. Now that it no longer runs all
/// day, have it do so shortly after sign-in and then daily.
const FIRST_UPKEEP_MS: u64 = 2 * 60_000;
const UPKEEP_EVERY_MS: u64 = 24 * 3_600_000;
const OPEN: usize = 1;
const CAPTURE: usize = 2;
const EXIT: usize = 3;

/// A request is on its way: a second press of "record" while the application is still starting must not stop what the first began.
static PENDING: AtomicBool = AtomicBool::new(false);

struct Tray { icon: HICON, shown: bool, text: String, attached: Option<u32>, keys: Vec<i32>, tries: u32, upkeep_at: u64, taskbar: u32, hinted: bool }
thread_local! { static TRAY: RefCell<Option<Tray>> = const { RefCell::new(None) }; }
/// Never call anything that pumps messages from inside `work`.
fn tray<R>(work: impl FnOnce(&mut Tray) -> R) -> Option<R> { TRAY.with_borrow_mut(|t| t.as_mut().map(work)) }

/// What the C# application says over the pipe: one letter, then a length-prefixed text.
#[derive(Debug, PartialEq, Eq)]
pub enum Command { Attach(u32), Text(String), Hint(String), Balloon { warning: bool, text: String }, Quit }

pub fn run(attached: Option<u32>) {
    let Some(instance) = ipc::TrayInstance::acquire() else { return };
    // SAFETY: a plain window class and window owned by this thread; strings outlive the calls.
    let window = unsafe {
        let module = GetModuleHandleW(null());
        let class = wide("NeveMedia.Tray");
        let mut info: WNDCLASSW = std::mem::zeroed();
        info.lpfnWndProc = Some(procedure);
        info.hInstance = module;
        info.lpszClassName = class.as_ptr();
        RegisterClassW(&info);
        // The first icon resource is the application icon (build.rs).
        let icon = LoadImageW(module, 1 as _, IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0);
        TRAY.set(Some(Tray { icon, shown: false, text: NAME.into(), attached: None, keys: Vec::new(), tries: 0,
            upkeep_at: GetTickCount64() + FIRST_UPKEEP_MS, taskbar: RegisterWindowMessageW(wide("TaskbarCreated").as_ptr()), hinted: false }));
        // A real (hidden) top-level window: message-only windows are not told about sign-out or about an update being installed.
        CreateWindowExW(0, class.as_ptr(), wide("NeveMedia").as_ptr(), WS_OVERLAPPED, 0, 0, 0, 0, null_mut(), null_mut(), module, null())
    };
    if window.is_null() { return; }
    if !attached.is_some_and(|process| attach(window, process)) {
        register_keys(window);
        // The user wants the first capture to be instant too: load the application now. It then stays (KeepReady in the settings).
        if nm_storage::setting(&crate::data_folder().join("metadata.sqlite"), "app.keepReady").as_deref() == Some("true") { ipc::start_desktop("--background"); }
    }
    show_icon(window);
    let target = window as isize;
    instance.listen(move |command| {
        // SAFETY: the window procedure only reads the command, and the call returns when it has finished.
        unsafe { SendMessageW(target as HWND, PIPE, 0, &command as *const Command as LPARAM) == 1 }
    });
    // SAFETY: the standard message loop.
    unsafe {
        SetTimer(window, RETRY, 2000, None);
        SetTimer(window, UPKEEP, 60_000, None);
        let mut message = std::mem::zeroed();
        while GetMessageW(&mut message, null_mut(), 0, 0) > 0 { TranslateMessage(&message); DispatchMessageW(&message); }
    }
}

unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    match message {
        ICON if l as u32 == WM_LBUTTONDBLCLK => open(window),
        ICON if l as u32 == WM_RBUTTONUP => menu(window),
        WM_HOTKEY => match w as i32 {
            1 => ask(window, Request::new("record")),
            3 => ask(window, Request::new("live")),
            4 => ask(window, Request::new("capture")),
            _ => {}
        },
        PIPE => return command(window, &*(l as *const Command)) as LRESULT,
        // Ignored when another copy has attached since.
        DETACHED if tray(|t| t.attached.take_if(|p| *p == w as u32).is_some()) == Some(true) => {
            tray(|t| { t.text = NAME.into(); t.upkeep_at = GetTickCount64() + UPKEEP_EVERY_MS; });
            show_icon(window);
            register_keys(window);
        }
        BALLOON => { let text = Box::from_raw(l as *mut String); balloon(window, &text, true); }
        WM_TIMER if w == RETRY => {
            if tray(|t| !t.shown) == Some(true) { show_icon(window); }
            if tray(|t| t.attached.is_none() && t.keys.len() < 3 && t.tries < 5) == Some(true) { register_keys(window); }
        }
        WM_TIMER if w == UPKEEP => {
            let now = GetTickCount64();
            if tray(|t| t.attached.is_none() && now >= t.upkeep_at && { t.upkeep_at = now + UPKEEP_EVERY_MS; true }) == Some(true) { ipc::start_desktop("--maintenance"); }
        }
        WM_ENDSESSION if w != 0 => { DestroyWindow(window); }
        WM_DESTROY => {
            Shell_NotifyIconW(NIM_DELETE, &icon_data(window));
            PostQuitMessage(0);
        }
        // Explorer was restarted: the icon is gone.
        _ if message != 0 && tray(|t| t.taskbar == message) == Some(true) => { tray(|t| t.shown = false); show_icon(window); }
        _ => return DefWindowProcW(window, message, w, l),
    }
    0
}

fn command(window: HWND, command: &Command) -> bool {
    match command {
        Command::Attach(process) => return attach(window, *process),
        Command::Text(text) => { tray(|t| t.text = text.clone()); show_icon(window); }
        // The C# application starts many times a day; its "still running down here" hint is only news once.
        Command::Hint(text) => if tray(|t| std::mem::replace(&mut t.hinted, true)) == Some(false) { balloon(window, text, false); },
        Command::Balloon { warning, text } => balloon(window, text, *warning),
        // SAFETY: own window; posted, so the answer is written first.
        Command::Quit => unsafe { PostMessageW(window, WM_CLOSE, 0, 0); },
    }
    true
}
/// Gives the hotkeys to a running C# application until its process ends.
fn attach(window: HWND, process: u32) -> bool {
    // SAFETY: the handle is owned by the waiting thread, which closes it.
    let handle = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, process) } as isize;
    if handle == 0 { return false; }
    for id in tray(|t| { t.attached = Some(process); std::mem::take(&mut t.keys) }).unwrap_or_default() {
        // SAFETY: own window and id.
        unsafe { UnregisterHotKey(window, id); }
    }
    let window = window as isize;
    std::thread::spawn(move || unsafe {
        WaitForSingleObject(handle as HANDLE, INFINITE);
        CloseHandle(handle as HANDLE);
        PostMessageW(window as HWND, DETACHED, process as WPARAM, 0);
    });
    true
}
fn register_keys(window: HWND) {
    // The setting is read again each time: it can only have changed while the C# application was running.
    let saved = nm_storage::setting(&crate::data_folder().join("metadata.sqlite"), "capture.hotkey");
    let capture = saved.as_deref().and_then(Hotkey::parse).unwrap_or(hotkey::CAPTURE);
    // Ctrl+Alt+P (pause) only means something during a recording, when the C# application is attached.
    let mut failed = Vec::new();
    for (id, key) in [(1, hotkey::RECORD), (3, hotkey::LIVE), (4, capture)] {
        if tray(|t| t.keys.contains(&id)) == Some(true) { continue; }
        // SAFETY: own window.
        if unsafe { RegisterHotKey(window, id, key.modifiers | MOD_NOREPEAT, key.key) } != 0 { tray(|t| t.keys.push(id)); } else { failed.push(key.to_string()); }
    }
    let tries = tray(|t| { t.tries = if failed.is_empty() { 0 } else { t.tries + 1 }; t.tries }).unwrap_or(0);
    // Tried for about ten seconds first: another program may only be starting or closing.
    if tries == 5 { balloon(window, &format!("Phím tắt {} đang bị ứng dụng khác dùng.", failed.join(", ")), true); }
}

fn ask(window: HWND, request: Request) {
    if PENDING.swap(true, Ordering::AcqRel) { return; }
    let running = tray(|t| t.attached.is_some()) == Some(true);
    let window = window as isize;
    std::thread::spawn(move || {
        let answer = request.send_from_tray(running);
        PENDING.store(false, Ordering::Release);
        report(window, answer);
    });
}
fn open(window: HWND) {
    let window = window as isize;
    std::thread::spawn(move || report(window, ipc::open_desktop()));
}
fn report(window: isize, answer: Answer) {
    let text = match answer {
        Answer::Done | Answer::OlderVersion => return,
        Answer::NotInstalled => "Không tìm thấy NeveMedia.Desktop.exe để mở chức năng này.",
        Answer::NoAnswer => "NeveMedia không trả lời. Hãy thử lại.",
    };
    // SAFETY: the window procedure takes the box back; when the window is gone the few bytes go with the process.
    unsafe { PostMessageW(window as HWND, BALLOON, 0, Box::into_raw(Box::new(text.to_string())) as LPARAM); }
}
fn menu(window: HWND) {
    // SAFETY: own window and menu.
    let chosen = unsafe {
        let popup = CreatePopupMenu();
        AppendMenuW(popup, MF_STRING, OPEN, wide("Mở").as_ptr());
        AppendMenuW(popup, MF_STRING, CAPTURE, wide("Chụp / quay màn hình").as_ptr());
        AppendMenuW(popup, MF_STRING, EXIT, wide("Thoát").as_ptr());
        SetMenuDefaultItem(popup, OPEN as u32, 0);
        let mut at = POINT { x: 0, y: 0 };
        GetCursorPos(&mut at);
        // Without this the menu stays open when the user clicks elsewhere.
        SetForegroundWindow(window);
        let chosen = TrackPopupMenu(popup, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON, at.x, at.y, 0, window, null());
        PostMessageW(window, WM_NULL, 0, 0);
        DestroyMenu(popup);
        chosen as usize
    };
    match chosen {
        OPEN => open(window),
        CAPTURE => {
            // Let the menu fade out before the screen is captured.
            std::thread::sleep(Duration::from_millis(150));
            ask(window, Request::new("capture"));
        }
        // The C# application may have to ask about running work; it answers with Quit once it has really ended.
        EXIT if tray(|t| t.attached.is_some()) == Some(true) => ask(window, Request::new("exit")),
        // SAFETY: own window.
        EXIT => unsafe { DestroyWindow(window); },
        _ => {}
    }
}

fn icon_data(window: HWND) -> NOTIFYICONDATAW {
    // SAFETY: plain data for which zero is valid.
    let mut data: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
    data.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
    data.hWnd = window;
    data.uID = 1;
    data
}
/// Adds the icon, or updates its text.
fn show_icon(window: HWND) {
    let Some((icon, text, shown)) = tray(|t| (t.icon, t.text.clone(), t.shown)) else { return };
    let mut data = icon_data(window);
    data.uFlags = NIF_ICON | NIF_TIP | NIF_MESSAGE;
    data.uCallbackMessage = ICON;
    data.hIcon = icon;
    copy(&mut data.szTip, &text);
    // SAFETY: a complete structure. Fails while Explorer is still starting; the timer tries again.
    let done = unsafe { Shell_NotifyIconW(if shown { NIM_MODIFY } else { NIM_ADD }, &data) } != 0;
    tray(|t| t.shown = done);
}
fn balloon(window: HWND, text: &str, warning: bool) {
    let mut data = icon_data(window);
    data.uFlags = NIF_INFO;
    data.dwInfoFlags = if warning { NIIF_WARNING } else { NIIF_INFO };
    copy(&mut data.szInfoTitle, NAME);
    copy(&mut data.szInfo, text);
    // SAFETY: as in show_icon.
    unsafe { Shell_NotifyIconW(NIM_MODIFY, &data); }
}
/// Copies as much as fits, never half of a surrogate pair, and always ends with a zero.
fn copy(target: &mut [u16], text: &str) {
    let mut used = 0;
    for c in text.chars() {
        if used + c.len_utf16() >= target.len() { break; }
        used += c.encode_utf16(&mut target[used..]).len();
    }
    target[used] = 0;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn texts_are_cut_to_the_structure() {
        let mut small = [9u16; 4];
        copy(&mut small, "ab😀");
        assert_eq!(small[..3], [97, 98, 0]);
        copy(&mut small, "Đang");
        assert_eq!(String::from_utf16_lossy(&small[..3]), "Đan");
        assert_eq!(small[3], 0);
    }
}
