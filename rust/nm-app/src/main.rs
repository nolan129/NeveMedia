#![windows_subsystem = "windows"]
//! NeveMedia player: opens a video quickly, with little memory. Capture, cutting, AI and settings stay in the C# application (see ipc.rs).
//! Started with "--tray" it is the notification area icon instead (see tray.rs).
mod hotkey;
mod ipc;
mod logic;
mod tray;
mod win;

use ipc::{Answer, Instance, Request};
use logic::{speed, Selection};
use nm_player::{Output, Player, Snapshot, State, TrackKind, ASPECTS, SPEEDS};
use slint::winit_030::{winit::{event::WindowEvent, window::WindowLevel}, EventResult, WinitWindowAccessor};
use slint::{CloseRequestResponse, ComponentHandle, ModelRc, Timer, TimerMode, VecModel};
use std::cell::{Cell, RefCell};
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

slint::include_modules!();

const SKIP_US: i64 = 5_000_000;
const HIDE_AFTER: Duration = Duration::from_secs(3);
const VIDEO_FILTER: &str = "Video|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.ts|Tất cả file|*.*";
const PREVIEW_RECENT: usize = 10;

thread_local! { static APP: RefCell<Option<Rc<App>>> = const { RefCell::new(None) }; }
/// Set while a UI refresh is queued, so a busy player never floods the event loop.
static REFRESH_QUEUED: AtomicBool = AtomicBool::new(false);

/// Runs on the UI thread, later. Dropped silently when the application is closing.
fn on_ui(work: impl FnOnce(&Rc<App>) + Send + 'static) {
    let _ = slint::invoke_from_event_loop(move || { let app = APP.with_borrow(|a| a.clone()); if let Some(app) = app { work(&app); } });
}

#[derive(Default)]
struct Menus { audio: Vec<Choice>, subtitles: Vec<Choice>, speeds: Vec<Choice>, aspects: Vec<Choice> }

struct App {
    ui: AppWindow,
    player: RefCell<Option<Player>>,
    native: RefCell<Option<win::Native>>,
    shown: RefCell<Snapshot>,
    menus: RefCell<Menus>,
    selection: Cell<Selection>,
    message: RefCell<Option<(String, bool)>>,
    fullscreen: Cell<bool>,
    was_maximized: Cell<bool>,
    hide_timer: Timer,
    message_timer: Timer,
    pointer: Cell<(f64, f64)>,
    /// Where the user just seeked to: the bar stays there until playback catches up.
    seek_target: Cell<Option<(i64, Instant)>>,
    last_scrub: Cell<Option<Instant>>,
    recorded: Cell<u64>,
    menu_timer: Timer,
    menus_stale: Cell<bool>,
}

fn main() {
    perf("main");
    let arguments: Vec<_> = std::env::args().skip(1).collect();
    if arguments.first().is_some_and(|a| a == "--tray") {
        return tray::run(arguments.iter().skip_while(|a| *a != "--attached").nth(1).and_then(|p| p.parse().ok()));
    }
    let file = std::env::args_os().skip(1).map(PathBuf::from).find(|a| !a.to_string_lossy().starts_with("--")).map(|p| std::path::absolute(&p).unwrap_or(p));
    let instance = match Instance::acquire() {
        Ok(instance) => instance,
        Err(pipe) => { std::process::exit(if Instance::forward(&pipe, file.as_deref()) { 0 } else { 2 }) }
    };
    // libmpv is by far the largest file: start loading it before anything else.
    let library = std::env::current_exe().map(|e| e.with_file_name("libmpv-2.dll")).unwrap_or_else(|_| "libmpv-2.dll".into());
    let player = Player::new(library, || {
        if !REFRESH_QUEUED.swap(true, Ordering::AcqRel) { on_ui(|app| { REFRESH_QUEUED.store(false, Ordering::Release); app.refresh(); }); }
    });
    if let Some(file) = &file { player.open(file, true); }

    let ui = AppWindow::new().expect("create window");
    let app = Rc::new(App {
        ui, player: RefCell::new(Some(player)), native: RefCell::default(), shown: RefCell::default(), menus: RefCell::default(), selection: Cell::default(),
        message: RefCell::default(), fullscreen: Cell::new(false), was_maximized: Cell::new(false), hide_timer: Timer::default(), message_timer: Timer::default(),
        pointer: Cell::default(), seek_target: Cell::default(), last_scrub: Cell::default(), recorded: Cell::new(0), menu_timer: Timer::default(), menus_stale: Cell::default(),
    });
    APP.set(Some(app.clone()));
    app.connect();
    app.ui.set_has_file(file.is_some());
    app.refresh();
    app.fit_to_screen();
    app.ui.show().expect("show window");
    let ready = app.clone();
    slint::spawn_local(async move {
        if ready.ui.window().winit_window().await.is_ok() { ready.window_ready(); }
    }).expect("event loop");
    instance.listen(|path| on_ui(move |app| {
        app.with_native(win::Native::bring_forward);
        if let Some(path) = path { app.open(&path); }
    }));
    slint::run_event_loop().expect("event loop");
    APP.set(None);
}

impl App {
    fn connect(self: &Rc<Self>) {
        let ui = &self.ui;
        macro_rules! app { (|$app:ident $(, $arg:ident)*| $body:expr) => {{ let weak = Rc::downgrade(self); move |$($arg),*| { let Some($app) = weak.upgrade() else { return Default::default() }; $body } }}; }
        ui.on_command(app!(|app, id| app.command(&id)));
        ui.on_key(app!(|app, text, control, alt, shift| match logic::shortcut(&text, control, alt, shift, app.fullscreen.get()) {
            Some(id) => { app.command(id); true } None => false,
        }));
        ui.on_scrub(app!(|app, v| app.scrub(v)));
        ui.on_seek(app!(|app, v| { let target = app.time_at(v); app.seek_target.set(Some((target, Instant::now()))); app.with_player(|p| p.seek(target)); }));
        ui.on_set_volume(app!(|app, v| { app.with_player(|p| p.set_volume((v as f64 * 100.0).round())); }));
        ui.on_speed_menu(app!(|app, x, y| app.speed_menu(x, y)));
        ui.on_layout_changed(app!(|app| app.place_video()));
        ui.global::<Tip>().on_show(app!(|app, text, x, y| { let s = app.ui.window().scale_factor(); app.with_native(|n| n.show_tip(&text, (x * s) as i32, (y * s) as i32)); }));
        ui.global::<Tip>().on_hide(app!(|app| app.with_native(win::Native::hide_tip)));
        let weak = Rc::downgrade(self);
        ui.window().on_close_requested(move || {
            // Stop mpv while its window still exists.
            if let Some(app) = weak.upgrade() { let player = app.player.borrow_mut().take(); drop(player); }
            CloseRequestResponse::HideWindow
        });
        let weak = Rc::downgrade(self);
        ui.window().on_winit_window_event(move |_, event| {
            let Some(app) = weak.upgrade() else { return EventResult::Propagate };
            match event {
                WindowEvent::DroppedFile(path) => {
                    if nm_player::is_subtitle(path) && app.shown.borrow().has_media() { app.with_player(|p| p.add_subtitle(path)); } else { app.open(path); }
                    app.with_native(win::Native::bring_forward);
                }
                WindowEvent::CursorMoved { position, .. } => {
                    // Windows repeats this event without movement when a window changes under the pointer.
                    if app.pointer.replace((position.x, position.y)) != (position.x, position.y) { app.reveal_controls(); }
                }
                WindowEvent::ScaleFactorChanged { .. } | WindowEvent::Resized(_) => on_ui(|app| { app.place_video(); app.redraw_menu(); }),
                WindowEvent::Focused(_) => app.redraw_menu(),
                _ => {}
            }
            EventResult::Propagate
        });
        self.set_recent(Vec::new());
    }
    /// Centred, and never larger than the screen (a small laptop at 150% has less than 760 logical pixels).
    fn fit_to_screen(&self) {
        let window = self.ui.window();
        // Slint only learns the monitor's scale when the window exists, so ask Windows.
        let (left, top, width, height, scale) = win::work_area();
        let (width, height) = (width as f32 / scale, height as f32 / scale);
        // Title bar, menu bar and borders are not part of the Slint size.
        let (w, h) = (1000f32.min(width - 16.0), 760f32.min(height - 59.0));
        if (w, h) != (1000.0, 760.0) { window.set_size(slint::LogicalSize::new(w, h)); }
        let centred = |origin: i32, free: f32| origin + (free.max(0.0) / 2.0 * scale) as i32;
        window.set_position(slint::PhysicalPosition::new(centred(left, width - w - 16.0), centred(top, height - h - 59.0)));
    }
    fn window_ready(self: &Rc<Self>) {
        use raw_window_handle::{HasWindowHandle, RawWindowHandle};
        let Some(Some(window)) = self.ui.window().with_winit_window(|w| match w.window_handle().map(|h| h.as_raw()) { Ok(RawWindowHandle::Win32(h)) => Some(h.hwnd.get()), _ => None }) else { return };
        perf("window");
        let native = win::Native::new(window);
        let video = native.video();
        *self.native.borrow_mut() = Some(native);
        self.place_video();
        self.with_player(|p| p.attach(Output::Window(video)));
        load_recent();
    }
    fn with_player<R>(&self, work: impl FnOnce(&Player) -> R) -> Option<R> { self.player.borrow().as_ref().map(work) }

    fn with_native(&self, work: impl FnOnce(&win::Native)) { if let Some(native) = &*self.native.borrow() { work(native); } }

    fn place_video(&self) {
        let Some(native) = &*self.native.borrow() else { return };
        let ui = &self.ui;
        let scale = ui.window().scale_factor();
        let px = |v: f32| (v * scale).round() as i32;
        let border = if self.fullscreen.get() { 0 } else { px(1.0).max(1) };
        let (x, y) = (ui.get_video_x(), ui.get_video_y());
        native.place(px(x) + border, px(y) + border, px(x + ui.get_video_width()) - border, px(y + ui.get_video_height()) - border, ui.get_has_file());
    }

    /// Copies the player state to the window. Setting an unchanged property costs nothing in Slint.
    fn refresh(self: &Rc<Self>) {
        let Some(s) = self.with_player(Player::snapshot) else { return };
        let ui = &self.ui;
        let has_media = s.has_media();
        if s.generation != self.shown.borrow().generation { self.selection.set(Selection::default()); self.seek_target.set(None); }
        if has_media != ui.get_has_media() { ui.set_has_media(has_media); self.redraw_menu(); }
        ui.set_has_file(s.path.is_some() || (s.generation == 0 && s.state != State::Failed && ui.get_has_file()));
        ui.set_playing(s.state == State::Playing);
        if let Some((target, since)) = self.seek_target.get() {
            if (s.position_us - target).abs() < 400_000 || since.elapsed() > Duration::from_millis(700) { self.seek_target.set(None); }
        }
        let position = self.seek_target.get().map_or(s.position_us, |t| t.0);
        ui.set_position(fraction(position, s.duration_us));
        ui.set_time(format!("{} / {}", logic::time(position), logic::time(s.duration_us)).into());
        ui.set_volume((s.volume / 100.0) as f32);
        ui.set_speed(speed(s.speed).into());
        ui.set_looping(s.looping);
        ui.set_mute(s.mute);
        ui.set_fullscreen_check(self.fullscreen.get());
        ui.set_caption(match &s.path { Some(p) => format!("{} – NeveMedia", logic::file_name(p)), None => "NeveMedia".into() }.into());
        let (status, error) = logic::status(&s, self.message.borrow().as_ref());
        ui.set_status(status.into());
        ui.set_status_error(error);
        self.show_selection(&s);
        self.refresh_menus(&s);
        if s.first_frame && !self.shown.borrow().first_frame { perf("first_frame"); }
        if has_media && s.generation != self.recorded.replace(s.generation) {
            if let Some(path) = s.path.clone() { record_opened(path, s.duration_us); }
        }
        if s.path != self.shown.borrow().path { self.place_video(); }
        *self.shown.borrow_mut() = s;
    }
    fn show_selection(&self, s: &Snapshot) {
        let (ui, selection) = (&self.ui, self.selection.get());
        let (start, end) = (selection.start_us(), selection.end_us(s.duration_us));
        let range = selection.range(s.duration_us).filter(|_| s.has_media());
        ui.set_has_selection(range.is_some());
        ui.set_selection_start(fraction(start, s.duration_us));
        ui.set_selection_end(fraction(end, s.duration_us));
        ui.set_in_tip(format!("Đặt điểm vào (I) · hiện tại {}", logic::precise(start)).into());
        ui.set_out_tip(format!("Đặt điểm ra (O) · hiện tại {}", logic::precise(end)).into());
        ui.set_cut_tip(format!("Cắt đoạn đang chọn ({} – {})", logic::precise(start), logic::precise(end)).into());
    }
    fn refresh_menus(&self, s: &Snapshot) {
        if self.menus_stale.get() { return; }
        let choice = |id: String, title: String, checked| Choice { id: id.into(), title: title.into(), checked };
        let tracks = |kind, prefix: &str| logic::track_choices(s, kind).into_iter().map(|(id, title, on)| choice(format!("{prefix}:{id}"), title.replace('&', "&&"), on)).collect::<Vec<_>>();
        let new = Menus {
            audio: tracks(TrackKind::Audio, "audio"),
            subtitles: tracks(TrackKind::Subtitle, "sub"),
            speeds: SPEEDS.iter().map(|&v| choice(format!("speed:{v}"), speed(v), s.speed == v)).collect(),
            aspects: ASPECTS.iter().map(|&a| choice(format!("aspect:{a}"), if a == "-1" { "Mặc định".into() } else { a.into() }, s.aspect == a)).collect(),
        };
        let mut old = self.menus.borrow_mut();
        let model = |rows: &Vec<Choice>| ModelRc::new(VecModel::from(rows.clone()));
        if old.audio != new.audio { self.ui.set_audio(model(&new.audio)); }
        if old.subtitles != new.subtitles { self.ui.set_subtitles(model(&new.subtitles)); }
        if old.speeds != new.speeds { self.ui.set_speeds(model(&new.speeds)); }
        if old.aspects != new.aspects { self.ui.set_aspects(model(&new.aspects)); }
        if old.audio != new.audio || old.subtitles != new.subtitles || old.speeds != new.speeds || old.aspects != new.aspects { self.redraw_menu(); }
        *old = new;
    }
    fn set_recent(&self, files: Vec<PathBuf>) {
        let mut rows: Vec<_> = files.iter().map(|p| Choice { id: format!("recent:{}", p.display()).into(), title: logic::file_name(p).replace('&', "&&").into(), checked: false }).collect();
        if rows.is_empty() { rows.push(Choice { id: "".into(), title: "Chưa có file gần đây".into(), checked: false }); }
        self.ui.set_recent(ModelRc::new(VecModel::from(rows)));
        self.redraw_menu();
    }
    /// The native menu bar is rebuilt after its contents change, but Windows does not repaint all of it by itself.
    fn redraw_menu(&self) {
        self.menu_timer.start(TimerMode::SingleShot, Duration::from_millis(60), || on_ui(|app| {
            if app.menus_stale.replace(false) { app.refresh(); } // schedules another repaint for the new items
            app.with_native(win::Native::redraw_menu);
        }));
    }

    fn message(self: &Rc<Self>, text: impl Into<String>, error: bool) {
        *self.message.borrow_mut() = Some((text.into(), error));
        let weak = Rc::downgrade(self);
        self.message_timer.start(TimerMode::SingleShot, Duration::from_secs(if error { 10 } else { 5 }), move || {
            if let Some(app) = weak.upgrade() { app.message.borrow_mut().take(); app.refresh(); }
        });
        self.refresh();
    }
    fn open(self: &Rc<Self>, path: &Path) {
        self.message.borrow_mut().take();
        self.ui.set_has_file(true);
        self.with_player(|p| p.open(path, true));
    }

    fn command(self: &Rc<Self>, id: &str) {
        let has_media = self.shown.borrow().has_media();
        let (name, value) = id.split_once(':').unwrap_or((id, ""));
        match name {
            "open" => self.dialog("Mở video", VIDEO_FILTER, |app, path| app.open(&path)),
            "recent" => self.open(Path::new(value)),
            "close" => { self.with_player(Player::close); }
            "exit" => { let _ = self.ui.window().dispatch_event_with_result(slint::platform::WindowEvent::CloseRequested); }
            "fullscreen" => self.set_fullscreen(!self.fullscreen.get()),
            "exit-fullscreen" => self.set_fullscreen(false),
            "topmost" => {
                // The menu item has already flipped the property.
                let level = if self.ui.get_topmost() { WindowLevel::AlwaysOnTop } else { WindowLevel::Normal };
                self.ui.window().with_winit_window(|w| w.set_window_level(level));
            }
            "vol-up" => { self.with_player(|p| p.change_volume(5.0)); }
            "vol-down" => { self.with_player(|p| p.change_volume(-5.0)); }
            "mute" => { self.with_player(Player::toggle_mute); }
            "loop" => { self.with_player(Player::toggle_loop); }
            "desktop" => self.desktop(value),
            _ if !has_media => {}
            "toggle" => { self.with_player(Player::toggle); }
            "stop" => { self.with_player(Player::stop); }
            "back" => { self.with_player(|p| p.seek_by(-SKIP_US)); }
            "forward" => { self.with_player(|p| p.seek_by(SKIP_US)); }
            "prev-frame" => { self.with_player(|p| p.step(false)); }
            "next-frame" => { self.with_player(|p| p.step(true)); }
            "speed" => { self.with_player(|p| p.set_speed(value.parse().unwrap_or(1.0))); }
            "aspect" => { self.with_player(|p| p.set_aspect(value)); }
            "audio" => { self.with_player(|p| p.select_audio(value)); }
            "sub" => { self.with_player(|p| p.select_subtitle(value)); }
            "load-subtitle" => self.dialog("Tải phụ đề", "Phụ đề|*.srt;*.ass;*.vtt", |app, path| { app.with_player(|p| p.add_subtitle(&path)); }),
            "capture" => self.capture(),
            "mark-in" => { let at = self.now(); self.selection.set(Selection { start: Some(at), ..self.selection.get() }); }
            "mark-out" => { let at = self.now(); self.selection.set(Selection { end: Some(at), ..self.selection.get() }); }
            _ => {}
        }
        // Windows flips the tick of a clicked item by itself. When the choice did not change, Slint sees nothing to repair, so
        // empty the lists for a moment to have them built again.
        if matches!(name, "speed" | "aspect" | "audio" | "sub") {
            self.menus_stale.set(true);
            for clear in [AppWindow::set_speeds, AppWindow::set_aspects, AppWindow::set_audio, AppWindow::set_subtitles] { clear(&self.ui, ModelRc::default()); }
            *self.menus.borrow_mut() = Menus::default();
            self.redraw_menu();
        }
        self.refresh();
    }
    fn now(&self) -> i64 { self.with_player(|p| p.snapshot().position_us).unwrap_or(0) }
    fn dialog(self: &Rc<Self>, title: &str, filter: &str, done: impl FnOnce(&Rc<App>, PathBuf) + Send + 'static) {
        let owner = self.native.borrow().as_ref().map_or(0, win::Native::owner);
        win::file_dialog(owner, title, filter, None, move |path| on_ui(move |app| done(app, path)));
    }
    fn capture(self: &Rc<Self>) {
        let owner = self.native.borrow().as_ref().map_or(0, win::Native::owner);
        win::file_dialog(owner, "Lưu khung hình", "Ảnh PNG|*.png", Some(win::frame_name()), |path| on_ui(move |app| {
            app.with_player(|p| p.capture_frame(&path, |result| on_ui(move |app| match result {
                Ok(()) => app.message("Đã lưu frame PNG mới.", false),
                Err(e) => app.message(format!("Không lưu được khung hình: {e}"), true),
            })));
        }));
    }
    fn time_at(&self, fraction: f32) -> i64 { (self.shown.borrow().duration_us as f64 * fraction as f64) as i64 }
    fn scrub(self: &Rc<Self>, fraction: f32) {
        let target = self.time_at(fraction);
        self.seek_target.set(Some((target, Instant::now())));
        if self.last_scrub.get().is_none_or(|t| t.elapsed() > Duration::from_millis(60)) {
            self.last_scrub.set(Some(Instant::now()));
            self.with_player(|p| p.scrub(target));
        }
        self.ui.set_time(format!("{} / {}", logic::time(target), logic::time(self.shown.borrow().duration_us)).into());
    }
    fn speed_menu(self: &Rc<Self>, x: f32, y: f32) {
        let scale = self.ui.window().scale_factor();
        let current = self.shown.borrow().speed;
        let rows = SPEEDS.iter().map(|&v| win::MenuRow { label: speed(v), checked: v == current }).collect();
        if let Some(native) = &*self.native.borrow() {
            native.popup(rows, (x * scale) as i32, (y * scale) as i32, |i| on_ui(move |app| { app.with_player(|p| p.set_speed(SPEEDS[i])); }));
        }
    }

    fn set_fullscreen(self: &Rc<Self>, on: bool) {
        if self.fullscreen.replace(on) == on { return; }
        let window = self.ui.window();
        if on { self.was_maximized.set(window.is_maximized()); }
        self.ui.set_fullscreen(on);
        window.set_fullscreen(on);
        if !on && self.was_maximized.get() { window.set_maximized(true); }
        self.show_controls(true);
        if on { self.reveal_controls(); } else { self.hide_timer.stop(); }
        self.place_video();
        self.redraw_menu();
    }
    /// In fullscreen the controls appear when the mouse moves and leave after three quiet seconds.
    fn reveal_controls(self: &Rc<Self>) {
        if !self.fullscreen.get() { return; }
        self.show_controls(true);
        let weak = Rc::downgrade(self);
        self.hide_timer.start(TimerMode::SingleShot, HIDE_AFTER, move || {
            if let Some(app) = weak.upgrade() { if app.fullscreen.get() { app.show_controls(false); } }
        });
    }
    fn show_controls(&self, visible: bool) {
        self.ui.set_controls_visible(visible);
        self.ui.window().with_winit_window(|w| w.set_cursor_visible(visible));
        if !visible { self.with_native(win::Native::hide_tip); }
    }

    /// Features that still live in the C# application.
    fn desktop(self: &Rc<Self>, action: &str) {
        let s = self.shown.borrow().clone();
        let range = self.selection.get().range(s.duration_us).filter(|_| s.has_media());
        let file = s.path.clone().filter(|_| s.has_media());
        let with_file = |action, tab| Request { action, tab, file: file.clone(), range: range.filter(|_| file.is_some()), duration_us: s.duration_us };
        let request = match action {
            "capture" => Request::new("capture"),
            "live" => Request::new("live"),
            "recent" => Request::new("recent"),
            "batch" => Request::new("batch"),
            "models" => Request::new("models"),
            "settings" => Request { tab: Some("general"), ..Request::new("settings") },
            "hotkeys" => Request { tab: Some("hotkeys"), ..Request::new("settings") },
            "about" => Request { tab: Some("about"), ..Request::new("settings") },
            "live-panel" => Request { tab: Some("live"), ..Request::new("subtitles") },
            "other-subtitles" => Request::new("subtitles"),
            "subtitles" => with_file("subtitles", None),
            "export-subtitled" => with_file("export-subtitled", None),
            "cut" => with_file("editor", Some("trim")),
            "editor" => with_file("editor", Some("compress")),
            _ => return,
        };
        // The C# application plays or processes the file itself from here on.
        if request.file.is_some() { self.with_player(Player::pause); }
        std::thread::spawn(move || {
            let answer = request.send(|| on_ui(|app| app.message("Đang mở NeveMedia…", false)));
            on_ui(move |app| match answer {
                // "Đang mở…" stays until its own timer ends: the window follows a moment after the answer.
                Answer::Done => {}
                Answer::OlderVersion => app.message("Bản NeveMedia đang chạy chưa nhận lệnh này. Đã đưa cửa sổ NeveMedia lên để bạn chọn tiếp.", false),
                Answer::NotInstalled => app.message("Không tìm thấy NeveMedia.Desktop.exe để mở chức năng này.", true),
                Answer::NoAnswer => app.message("NeveMedia không trả lời. Hãy thử lại.", true),
            });
        });
    }
}

fn fraction(part: i64, whole: i64) -> f32 { if whole > 0 { (part as f64 / whole as f64).clamp(0.0, 1.0) as f32 } else { 0.0 } }

fn data_folder() -> PathBuf { PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap_or_default()).join("NeveMedia") }
fn own_recent() -> PathBuf { data_folder().join("player-recent.txt") }
fn load_recent() {
    std::thread::spawn(|| {
        let files: Vec<_> = nm_storage::recent(&data_folder().join("metadata.sqlite"), &own_recent(), PREVIEW_RECENT).into_iter().map(|r| r.path).collect();
        on_ui(move |app| app.set_recent(files));
    });
}
fn record_opened(path: PathBuf, duration_us: i64) {
    std::thread::spawn(move || {
        let _ = nm_storage::record(&own_recent(), &path);
        load_recent();
        // Keeps the library of a running C# application complete; the file list above does not depend on it.
        Request { file: Some(path), duration_us, ..Request::new("opened") }.notify();
    });
}

/// Startup timings for benchmarks: "name<TAB>unix milliseconds" lines, only when NEVEMEDIA_PERF_LOG is set.
fn perf(name: &str) {
    use std::io::Write;
    let Some(path) = std::env::var_os("NEVEMEDIA_PERF_LOG") else { return };
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map_or(0, |d| d.as_millis());
    if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(path) { let _ = writeln!(f, "{name}\t{now}"); }
}
