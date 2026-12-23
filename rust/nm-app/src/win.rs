//! The few native pieces Slint does not provide: the video child window, a tooltip and popup menu that appear above it, and file dialogs.
use crate::ipc::wide;
use std::cell::RefCell;
use std::path::PathBuf;
use std::ptr::{null, null_mut};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Dwm::{DwmSetWindowAttribute, DWMWA_USE_IMMERSIVE_DARK_MODE};
use windows_sys::Win32::Graphics::Gdi::{ClientToScreen, GetStockObject, BLACK_BRUSH};
use windows_sys::Win32::System::SystemInformation::GetLocalTime;
use windows_sys::Win32::UI::Controls::Dialogs::*;
use windows_sys::Win32::UI::Controls::*;
use windows_sys::Win32::UI::HiDpi::GetDpiForSystem;
use windows_sys::Win32::UI::Shell::{DefSubclassProc, SetWindowSubclass};
use windows_sys::Win32::UI::WindowsAndMessaging::*;

const SHOW_MENU: u32 = WM_APP + 0x31;

pub struct MenuRow { pub label: String, pub checked: bool }
struct PendingMenu { rows: Vec<MenuRow>, x: i32, y: i32, chosen: Box<dyn FnOnce(usize)> }
thread_local! { static MENU: RefCell<Option<PendingMenu>> = const { RefCell::new(None) }; }

/// Child windows of the main window. Used on the UI thread only.
pub struct Native { main: HWND, video: HWND, tooltip: HWND }

impl Native {
    pub fn new(main: isize) -> Self {
        let main = main as HWND;
        // SAFETY: `main` is the live Slint window on this thread; class and text strings live across the calls. Children die with the parent.
        unsafe {
            let dark = 1i32;
            DwmSetWindowAttribute(main, DWMWA_USE_IMMERSIVE_DARK_MODE as u32, (&raw const dark).cast(), 4);
            // Disabled, so mouse input and dropped files go to the Slint window underneath and the keyboard focus never leaves it.
            let video = CreateWindowExW(WS_EX_NOPARENTNOTIFY, wide("static").as_ptr(), null(), WS_CHILD | WS_DISABLED | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
                0, 0, 16, 16, main, null_mut(), null_mut(), null());
            let tooltip = CreateWindowExW(WS_EX_TOPMOST, TOOLTIPS_CLASSW, null(), WS_POPUP | TTS_NOPREFIX | TTS_ALWAYSTIP,
                0, 0, 0, 0, main, null_mut(), null_mut(), null());
            SetWindowTheme(tooltip, wide("DarkMode_Explorer").as_ptr(), null());
            let native = Self { main, video, tooltip };
            let mut empty = [0u16];
            SendMessageW(tooltip, TTM_ADDTOOLW, 0, &native.tool(&mut empty) as *const _ as LPARAM);
            SetWindowSubclass(main, Some(subclass), 1, 0);
            native
        }
    }
    pub fn video(&self) -> isize { self.video as isize }
    /// Physical pixels relative to the client area.
    pub fn place(&self, left: i32, top: i32, right: i32, bottom: i32, visible: bool) {
        // SAFETY: own child window.
        unsafe {
            SetWindowPos(self.video, null_mut(), left, top, (right - left).max(1), (bottom - top).max(1),
                SWP_NOZORDER | SWP_NOACTIVATE | if visible { SWP_SHOWWINDOW } else { SWP_HIDEWINDOW });
        }
    }
    fn tool(&self, text: &mut [u16]) -> TTTOOLINFOW {
        // SAFETY: TTTOOLINFOW is plain data for which zero is valid.
        let mut info: TTTOOLINFOW = unsafe { std::mem::zeroed() };
        info.cbSize = std::mem::size_of::<TTTOOLINFOW>() as u32;
        info.uFlags = TTF_TRACK | TTF_ABSOLUTE;
        info.hwnd = self.main;
        info.uId = 1;
        info.lpszText = text.as_mut_ptr();
        info
    }
    /// Shows `text` centred above the client point (physical pixels).
    pub fn show_tip(&self, text: &str, x: i32, y: i32) {
        let mut text = wide(text);
        let info = self.tool(&mut text);
        let info = &info as *const _ as LPARAM;
        let p = self.screen(x, y);
        // SAFETY: the tool structure and its text live across the calls; the tooltip copies them.
        unsafe {
            SendMessageW(self.tooltip, TTM_UPDATETIPTEXTW, 0, info);
            // The size is only right once the tooltip is active.
            SendMessageW(self.tooltip, TTM_TRACKACTIVATE, 1, info);
            let size = SendMessageW(self.tooltip, TTM_GETBUBBLESIZE, 0, info) as u32;
            let (w, h) = ((size & 0xffff) as i32, (size >> 16) as i32);
            let (x, y) = (p.x - w / 2, p.y - h - 4);
            SendMessageW(self.tooltip, TTM_TRACKPOSITION, 0, ((x & 0xffff) | (y << 16)) as LPARAM);
        }
    }
    pub fn hide_tip(&self) {
        let mut empty = [0u16];
        let info = self.tool(&mut empty);
        // SAFETY: as in show_tip.
        unsafe { SendMessageW(self.tooltip, TTM_TRACKACTIVATE, 0, &info as *const _ as LPARAM); }
    }
    fn screen(&self, x: i32, y: i32) -> POINT {
        let mut p = POINT { x, y };
        // SAFETY: valid window and point.
        unsafe { ClientToScreen(self.main, &mut p); }
        p
    }
    /// Opens a menu whose bottom right corner is at the client point. It runs from the window procedure, not from inside a Slint
    /// callback, so the window keeps repainting while the menu is open.
    pub fn popup(&self, rows: Vec<MenuRow>, x: i32, y: i32, chosen: impl FnOnce(usize) + 'static) {
        let p = self.screen(x, y);
        MENU.set(Some(PendingMenu { rows, x: p.x, y: p.y, chosen: Box::new(chosen) }));
        // SAFETY: own window.
        unsafe { PostMessageW(self.main, SHOW_MENU, 0, 0); }
    }
    pub fn bring_forward(&self) {
        // SAFETY: own window.
        unsafe { if IsIconic(self.main) != 0 { ShowWindow(self.main, SW_RESTORE); } SetForegroundWindow(self.main); }
    }
    pub fn redraw_menu(&self) {
        // SAFETY: own window.
        unsafe { DrawMenuBar(self.main); }
    }
    pub fn owner(&self) -> isize { self.main as isize }
}

unsafe extern "system" fn subclass(window: HWND, message: u32, w: WPARAM, l: LPARAM, _: usize, _: usize) -> LRESULT {
    if message == SHOW_MENU {
        if let Some(menu) = MENU.take() {
            let popup = CreatePopupMenu();
            for (i, row) in menu.rows.iter().enumerate() {
                AppendMenuW(popup, MF_STRING | if row.checked { MF_CHECKED } else { 0 }, i + 1, wide(&row.label).as_ptr());
            }
            let id = TrackPopupMenu(popup, TPM_RETURNCMD | TPM_RIGHTALIGN | TPM_BOTTOMALIGN | TPM_NONOTIFY, menu.x, menu.y, 0, window, null());
            DestroyMenu(popup);
            if id > 0 { (menu.chosen)(id as usize - 1); }
        }
        return 0;
    }
    // The installer (Restart Manager) and Windows ask for the end this way; winit only answers, so close here.
    if message == WM_ENDSESSION && w != 0 { PostMessageW(window, WM_CLOSE, 0, 0); return 0; }
    // The empty video area is black, not the light grey of a static control.
    if message == WM_CTLCOLORSTATIC { return GetStockObject(BLACK_BRUSH) as LRESULT; }
    // winit swallows Alt+letter; the menu bar needs it for its mnemonics (Alt+T opens "Tệp").
    if message == WM_SYSCHAR { return DefWindowProcW(window, message, w, l); }
    DefSubclassProc(window, message, w, l)
}

/// Work area of the primary monitor: left, top, width, height in physical pixels, and its scale.
pub fn work_area() -> (i32, i32, i32, i32, f32) {
    let mut r = RECT { left: 0, top: 0, right: 1920, bottom: 1040 };
    // SAFETY: fills a RECT.
    unsafe { SystemParametersInfoW(SPI_GETWORKAREA, 0, (&raw mut r).cast(), 0); }
    // SAFETY: no arguments.
    let scale = unsafe { GetDpiForSystem() } as f32 / 96.0;
    (r.left, r.top, r.right - r.left, r.bottom - r.top, scale)
}

/// File dialog on its own thread, so the video and the window stay live. `done` runs on that thread and is not called after Cancel.
pub fn file_dialog(owner: isize, title: &str, filter: &str, save_as: Option<String>, done: impl FnOnce(PathBuf) + Send + 'static) {
    let title = wide(title);
    let filter: Vec<u16> = filter.split('|').flat_map(wide).chain([0]).collect();
    std::thread::spawn(move || {
        let mut path = vec![0u16; 32768];
        if let Some(name) = &save_as { let name = wide(name); path[..name.len()].copy_from_slice(&name); }
        let extension = wide("png");
        // SAFETY: the structure is zeroed plain data; every buffer it points to outlives the call.
        let chosen = unsafe {
            let mut dialog: OPENFILENAMEW = std::mem::zeroed();
            dialog.lStructSize = std::mem::size_of::<OPENFILENAMEW>() as u32;
            dialog.hwndOwner = owner as HWND;
            dialog.lpstrFilter = filter.as_ptr();
            dialog.lpstrFile = path.as_mut_ptr();
            dialog.nMaxFile = path.len() as u32;
            dialog.lpstrTitle = title.as_ptr();
            dialog.Flags = OFN_EXPLORER | OFN_NOCHANGEDIR | OFN_HIDEREADONLY | OFN_PATHMUSTEXIST;
            if save_as.is_some() { dialog.lpstrDefExt = extension.as_ptr(); GetSaveFileNameW(&mut dialog) } else { dialog.Flags |= OFN_FILEMUSTEXIST; GetOpenFileNameW(&mut dialog) }
        };
        if chosen != 0 {
            let length = path.iter().position(|&c| c == 0).unwrap_or(path.len());
            done(String::from_utf16_lossy(&path[..length]).into());
        }
    });
}

/// Suggested name for a captured frame, in local time.
pub fn frame_name() -> String {
    // SAFETY: fills a plain structure.
    let t = unsafe { let mut t = std::mem::zeroed(); GetLocalTime(&mut t); t };
    format!("Frame-{:04}{:02}{:02}-{:02}{:02}{:02}-{:03}.png", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds)
}
