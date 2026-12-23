//! libmpv playback service. One thread owns every libmpv call; callers queue work and read immutable snapshots.
//! Times are i64 microseconds, as in the rest of NeveMedia.
mod ffi;

use std::collections::VecDeque;
use std::ffi::{c_int, CStr, CString};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::{mpsc, Arc, Condvar, Mutex};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

pub const SPEEDS: [f64; 6] = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
pub const ASPECTS: [&str; 4] = ["-1", "16:9", "4:3", "21:9"];
pub const SUBTITLE_EXTENSIONS: [&str; 3] = ["srt", "ass", "vtt"];
/// Position updates are published at most this often; every other change is published immediately.
const POSITION_INTERVAL: Duration = Duration::from_millis(80);
const MAX_QUEUED: usize = 128;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub enum State { #[default] Empty, Loading, Playing, Paused, Ended, Failed }

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum TrackKind { Audio, Subtitle }

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Track { pub kind: TrackKind, pub id: String, pub title: String, pub language: String }

#[derive(Clone, Debug, PartialEq)]
pub struct Snapshot {
    pub state: State,
    pub path: Option<PathBuf>,
    pub position_us: i64,
    pub duration_us: i64,
    pub volume: f64,
    pub mute: bool,
    pub speed: f64,
    pub looping: bool,
    pub aspect: String,
    pub audio_id: String,
    pub subtitle_id: String,
    pub tracks: Arc<Vec<Track>>,
    /// Increased by every open, so late results of an earlier file can be recognised.
    pub generation: u64,
    pub first_frame: bool,
    pub error: Option<String>,
}
impl Default for Snapshot {
    fn default() -> Self {
        Self { state: State::Empty, path: None, position_us: 0, duration_us: 0, volume: 100.0, mute: false, speed: 1.0, looping: false,
            aspect: "-1".into(), audio_id: "no".into(), subtitle_id: "no".into(), tracks: Arc::default(), generation: 0, first_frame: false, error: None }
    }
}
impl Snapshot {
    pub fn has_media(&self) -> bool { matches!(self.state, State::Playing | State::Paused | State::Ended) }
}

#[derive(Clone, Copy, Debug)]
pub enum Output {
    /// Render into this native window (HWND).
    Window(isize),
    /// No video or audio device; used by tests.
    Headless,
}

type Work = Box<dyn FnOnce(&mut Core) -> Result<(), String> + Send>;
type Notify = Box<dyn Fn() + Send + Sync>;

/// Wakes the player thread while it sleeps inside mpv_wait_event. Guarded so it never touches a destroyed handle.
struct Waker { handle: usize, wakeup: unsafe extern "C" fn(ffi::Handle) }

struct Shared {
    snapshot: Mutex<Snapshot>,
    notify: Notify,
    queue: Mutex<VecDeque<Work>>,
    queued: Condvar,
    waker: Mutex<Option<Waker>>,
    closing: AtomicBool,
    pending: AtomicUsize,
}
impl Shared {
    fn wake(&self) {
        self.queued.notify_all();
        if let Some(w) = &*self.waker.lock().unwrap() {
            // SAFETY: the handle is removed from `waker` under this lock before mpv_terminate_destroy runs.
            unsafe { (w.wakeup)(w.handle as ffi::Handle) }
        }
    }
}

pub struct Player { shared: Arc<Shared>, output: mpsc::Sender<Output>, thread: Option<JoinHandle<()>> }

impl Player {
    /// Starts loading libmpv in the background at once; playback starts when [`attach`](Self::attach) supplies the output.
    /// `notify` is called on the player thread after a snapshot change and must not block.
    pub fn new(library: PathBuf, notify: impl Fn() + Send + Sync + 'static) -> Self {
        let shared = Arc::new(Shared { snapshot: Mutex::default(), notify: Box::new(notify), queue: Mutex::default(), queued: Condvar::new(),
            waker: Mutex::new(None), closing: AtomicBool::new(false), pending: AtomicUsize::new(0) });
        let (output, receiver) = mpsc::channel();
        let inner = shared.clone();
        let thread = std::thread::Builder::new().name("nevemedia-libmpv".into())
            .spawn(move || run(&inner, &library, receiver)).expect("spawn player thread");
        Self { shared, output, thread: Some(thread) }
    }
    pub fn attach(&self, output: Output) { let _ = self.output.send(output); }
    pub fn snapshot(&self) -> Snapshot { self.shared.snapshot.lock().unwrap().clone() }

    fn queue(&self, work: impl FnOnce(&mut Core) -> Result<(), String> + Send + 'static) {
        if self.shared.closing.load(Ordering::Acquire) || self.shared.pending.load(Ordering::Acquire) >= MAX_QUEUED { return; }
        self.shared.pending.fetch_add(1, Ordering::AcqRel);
        self.shared.queue.lock().unwrap().push_back(Box::new(work));
        self.shared.wake();
    }
    pub fn open(&self, path: &Path, autoplay: bool) {
        let path = path.to_path_buf();
        self.queue(move |c| c.open(path, autoplay));
    }
    pub fn close(&self) {
        self.queue(|c| {
            c.loaded = false;
            c.command(&["stop"])?;
            c.publish(|s| *s = Snapshot { volume: s.volume, mute: s.mute, speed: s.speed, looping: s.looping, aspect: s.aspect.clone(),
                generation: s.generation + 1, ..Snapshot::default() });
            Ok(())
        });
    }
    pub fn play(&self) { self.queue(|c| c.play()); }
    pub fn pause(&self) { self.queue(|c| { c.require_loaded()?; c.set("pause", "yes") }); }
    pub fn toggle(&self) {
        self.queue(|c| if c.view.state == State::Playing { c.set("pause", "yes") } else { c.play() });
    }
    /// Pauses and returns to the first frame.
    pub fn stop(&self) {
        self.queue(|c| { c.require_loaded()?; c.set("pause", "yes")?; c.command(&["seek", "0", "absolute+exact"]) });
    }
    pub fn seek(&self, us: i64) { self.queue(move |c| c.seek(us, "absolute+exact")); }
    /// Fast keyframe seek used while the user drags the seek bar.
    pub fn scrub(&self, us: i64) { self.queue(move |c| c.seek(us, "absolute+keyframes")); }
    pub fn seek_by(&self, delta_us: i64) {
        self.queue(move |c| { let target = c.view.position_us + delta_us; c.seek(target, "absolute+exact") });
    }
    pub fn step(&self, forward: bool) {
        self.queue(move |c| { c.require_loaded()?; c.command(&[if forward { "frame-step" } else { "frame-back-step" }]) });
    }
    pub fn set_volume(&self, volume: f64) {
        self.queue(move |c| {
            if !volume.is_finite() { return Ok(()); }
            let volume = volume.clamp(0.0, 100.0);
            c.set("volume", &volume.to_string())?; c.publish(|s| s.volume = volume); Ok(())
        });
    }
    pub fn change_volume(&self, delta: f64) {
        self.queue(move |c| {
            let volume = (c.view.volume + delta).clamp(0.0, 100.0);
            c.set("volume", &volume.to_string())?; c.publish(|s| s.volume = volume); Ok(())
        });
    }
    pub fn toggle_mute(&self) {
        self.queue(|c| { let mute = !c.view.mute; c.set("mute", yes_no(mute))?; c.publish(|s| s.mute = mute); Ok(()) });
    }
    pub fn toggle_loop(&self) {
        self.queue(|c| {
            let looping = !c.view.looping;
            c.set("loop-file", if looping { "inf" } else { "no" })?; c.publish(|s| s.looping = looping); Ok(())
        });
    }
    pub fn set_speed(&self, speed: f64) {
        self.queue(move |c| {
            if !SPEEDS.contains(&speed) { return Err("Tốc độ phát không hợp lệ.".into()); }
            c.set("speed", &speed.to_string())?; c.publish(|s| s.speed = speed); Ok(())
        });
    }
    pub fn set_aspect(&self, aspect: &str) {
        let aspect = aspect.to_owned();
        self.queue(move |c| {
            if !ASPECTS.contains(&aspect.as_str()) { return Err("Tỉ lệ khung hình không hợp lệ.".into()); }
            c.set("video-aspect-override", &aspect)?; c.publish(|s| s.aspect = aspect); Ok(())
        });
    }
    pub fn select_audio(&self, id: &str) { self.select(TrackKind::Audio, id); }
    pub fn select_subtitle(&self, id: &str) { self.select(TrackKind::Subtitle, id); }
    fn select(&self, kind: TrackKind, id: &str) {
        let id = id.to_owned();
        self.queue(move |c| {
            c.require_loaded()?;
            if id != "no" && !c.view.tracks.iter().any(|t| t.kind == kind && t.id == id) { return Err("Track không còn trong video.".into()); }
            c.set(if kind == TrackKind::Audio { "aid" } else { "sid" }, &id)
        });
    }
    pub fn add_subtitle(&self, path: &Path) {
        let path = path.to_path_buf();
        self.queue(move |c| {
            c.require_loaded()?;
            if !path.is_file() || !is_subtitle(&path) { return Err("Cần file phụ đề SRT, ASS hoặc VTT.".into()); }
            c.command(&["sub-add", utf8(&path)?, "select"])
        });
    }
    /// Saves the current frame as a new PNG. An existing file is never overwritten. `done` runs on the player thread.
    pub fn capture_frame(&self, path: &Path, done: impl FnOnce(Result<(), String>) + Send + 'static) {
        let path = path.to_path_buf();
        self.queue(move |c| { done(c.capture(&path)); Ok(()) });
    }
}
impl Drop for Player {
    fn drop(&mut self) {
        self.shared.closing.store(true, Ordering::Release);
        self.shared.wake();
        // Unblocks a thread that is still waiting for its output window.
        self.output = mpsc::channel().0;
        if let Some(thread) = self.thread.take() { let _ = thread.join(); }
    }
}

pub fn is_subtitle(path: &Path) -> bool {
    path.extension().and_then(|e| e.to_str()).is_some_and(|e| SUBTITLE_EXTENSIONS.contains(&e.to_ascii_lowercase().as_str()))
}
fn yes_no(value: bool) -> &'static str { if value { "yes" } else { "no" } }
fn utf8(path: &Path) -> Result<&str, String> { path.to_str().ok_or_else(|| "Đường dẫn file có ký tự không hợp lệ.".to_owned()) }
pub fn seconds_to_us(seconds: f64) -> i64 {
    if seconds.is_finite() && seconds > 0.0 { (seconds * 1_000_000.0).round().min(i64::MAX as f64 / 2.0) as i64 } else { 0 }
}

struct Core<'a> { api: ffi::Api, handle: ffi::Handle, shared: &'a Shared, view: Snapshot, loaded: bool, published: Instant, position_dirty: bool }

fn run(shared: &Shared, library: &Path, output: mpsc::Receiver<Output>) {
    let fail = |message: String| {
        let mut s = shared.snapshot.lock().unwrap();
        s.state = State::Failed; s.error = Some(message);
        drop(s); (shared.notify)();
    };
    let api = match ffi::Api::load(library) {
        Ok(api) => api,
        Err(error) => { fail(format!("Không nạp được libmpv-2.dll: {error}")); return; }
    };
    let Ok(output) = output.recv() else { return };
    // SAFETY: mpv_create has no preconditions; every later call uses this handle on this thread only.
    let handle = unsafe { (api.create)() };
    if handle.is_null() { fail("Không khởi tạo được trình phát.".into()); return; }
    let mut core = Core { api, handle, shared, view: Snapshot::default(), loaded: false, published: Instant::now(), position_dirty: false };
    match core.initialize(output) {
        Ok(()) => core.pump(),
        Err(error) => fail(error),
    }
    *shared.waker.lock().unwrap() = None;
    // SAFETY: the waker is gone and no other thread holds the handle.
    unsafe { (core.api.terminate_destroy)(core.handle) }
}

impl Core<'_> {
    fn initialize(&mut self, output: Output) -> Result<(), String> {
        for (key, value) in [("config", "no"), ("terminal", "no"), ("input-default-bindings", "no"), ("input-vo-keyboard", "no"), ("osc", "no"),
            ("ytdl", "no"), ("idle", "yes"), ("keep-open", "yes"), ("pause", "yes"), ("hwdec", "auto-safe")] { self.option(key, value)?; }
        match output {
            Output::Headless => { self.option("vo", "null")?; self.option("ao", "null")?; }
            Output::Window(0) => return Err("Thiếu cửa sổ hiển thị video.".into()),
            Output::Window(window) => { self.option("wid", &window.to_string())?; self.option("vo", "gpu")?; self.option("gpu-api", "d3d11")?; }
        }
        // SAFETY: valid handle, called once.
        self.check(unsafe { (self.api.initialize)(self.handle) })?;
        for (name, format) in [("track-list", ffi::FORMAT_NONE), ("time-pos", ffi::FORMAT_DOUBLE), ("duration", ffi::FORMAT_DOUBLE),
            ("pause", ffi::FORMAT_FLAG), ("eof-reached", ffi::FORMAT_FLAG), ("aid", ffi::FORMAT_STRING), ("sid", ffi::FORMAT_STRING)] {
            let name = CString::new(name).unwrap();
            // SAFETY: mpv copies the name.
            self.check(unsafe { (self.api.observe_property)(self.handle, 1, name.as_ptr(), format) })?;
        }
        *self.shared.waker.lock().unwrap() = Some(Waker { handle: self.handle as usize, wakeup: self.api.wakeup });
        Ok(())
    }
    fn pump(&mut self) {
        while !self.shared.closing.load(Ordering::Acquire) {
            loop {
                let work = self.shared.queue.lock().unwrap().pop_front();
                let Some(work) = work else { break };
                self.shared.pending.fetch_sub(1, Ordering::AcqRel);
                if let Err(error) = work(self) { self.publish(|s| s.error = Some(error)); }
                if self.shared.closing.load(Ordering::Acquire) { return; }
            }
            let timeout = if self.position_dirty { POSITION_INTERVAL.saturating_sub(self.published.elapsed()).as_secs_f64() } else { 10.0 };
            let mut timeout = timeout;
            loop {
                // SAFETY: the event stays valid until the next mpv_wait_event call, which happens after it was handled.
                let event = unsafe { &*(self.api.wait_event)(self.handle, timeout) };
                timeout = 0.0;
                match event.id {
                    ffi::EVENT_NONE => break,
                    ffi::EVENT_SHUTDOWN => return,
                    _ => self.event(event),
                }
            }
            if self.position_dirty && self.published.elapsed() >= POSITION_INTERVAL { self.push(); }
        }
    }
    fn event(&mut self, event: &ffi::Event) {
        match event.id {
            ffi::EVENT_FILE_LOADED => {
                self.loaded = true;
                self.read_tracks();
                let state = self.playing_state();
                let (duration, position) = (self.number("duration"), self.number("time-pos"));
                let (audio, subtitle) = (self.track_id("aid"), self.track_id("sid"));
                self.publish(|s| { s.state = state; s.duration_us = seconds_to_us(duration); s.position_us = seconds_to_us(position);
                    s.audio_id = audio; s.subtitle_id = subtitle; });
            }
            ffi::EVENT_PLAYBACK_RESTART if self.loaded => self.publish(|s| s.first_frame = true),
            ffi::EVENT_END_FILE if !event.data.is_null() => {
                // SAFETY: END_FILE carries an mpv_event_end_file.
                let end = unsafe { &*(event.data as *const ffi::EndFile) };
                if end.error < 0 { self.loaded = false; let text = self.error_text(end.error); self.publish(|s| { s.state = State::Failed; s.error = Some(text); }); }
            }
            ffi::EVENT_PROPERTY_CHANGE if !event.data.is_null() => {
                // SAFETY: PROPERTY_CHANGE carries an mpv_event_property whose data matches `format`.
                let property = unsafe { &*(event.data as *const ffi::Property) };
                self.property(property);
            }
            _ => {}
        }
    }
    fn property(&mut self, property: &ffi::Property) {
        if !self.loaded { return; }
        // SAFETY: name is a NUL-terminated string owned by the event.
        let name = unsafe { CStr::from_ptr(property.name) }.to_bytes();
        match (name, property.format) {
            (b"track-list", _) => self.read_tracks(),
            (b"time-pos", ffi::FORMAT_DOUBLE) => {
                // SAFETY: the format says data points to a double.
                let position = seconds_to_us(unsafe { *(property.data as *const f64) });
                if position != self.view.position_us { self.view.position_us = position; self.position_dirty = true; }
            }
            (b"duration", ffi::FORMAT_DOUBLE) => { let d = seconds_to_us(unsafe { *(property.data as *const f64) }); self.publish(|s| s.duration_us = d); }
            (b"pause", _) | (b"eof-reached", _) => { let state = self.playing_state(); self.publish(|s| s.state = state); }
            (b"aid", _) => { let id = self.track_id("aid"); self.publish(|s| s.audio_id = id); }
            (b"sid", _) => { let id = self.track_id("sid"); self.publish(|s| s.subtitle_id = id); }
            _ => {}
        }
    }
    fn playing_state(&self) -> State {
        if self.get("eof-reached").as_deref() == Some("yes") { State::Ended }
        else if self.get("pause").as_deref() == Some("yes") { State::Paused } else { State::Playing }
    }
    fn track_id(&self, property: &str) -> String { self.get(property).unwrap_or_else(|| "no".into()) }
    fn read_tracks(&mut self) {
        let count = (self.number("track-list/count") as usize).min(256);
        let mut tracks = Vec::new();
        for i in 0..count {
            let kind = match self.get(&format!("track-list/{i}/type")).as_deref() { Some("audio") => TrackKind::Audio, Some("sub") => TrackKind::Subtitle, _ => continue };
            let field = |name: &str| self.get(&format!("track-list/{i}/{name}")).unwrap_or_default();
            tracks.push(Track { kind, id: field("id"), title: field("title"), language: field("lang") });
        }
        if *self.view.tracks != tracks { self.publish(|s| s.tracks = Arc::new(tracks)); }
    }

    fn open(&mut self, path: PathBuf, autoplay: bool) -> Result<(), String> {
        self.loaded = false;
        self.command(&["stop"])?;
        let missing = !path.is_file();
        self.publish(|s| { s.state = State::Loading; s.path = Some(path.clone()); s.position_us = 0; s.duration_us = 0; s.generation += 1; s.error = None;
            s.audio_id = "no".into(); s.subtitle_id = "no".into(); s.tracks = Arc::default(); s.first_frame = false; });
        let result = if missing { Err("Không tìm thấy file video.".to_owned()) } else {
            self.set("pause", yes_no(!autoplay)).and_then(|()| self.command(&["loadfile", utf8(&path)?, "replace"]))
        };
        if result.is_err() { self.publish(|s| s.state = State::Failed); }
        result
    }
    fn play(&mut self) -> Result<(), String> {
        self.require_loaded()?;
        if self.view.state == State::Ended { self.command(&["seek", "0", "absolute+exact"])?; }
        self.set("pause", "no")
    }
    fn seek(&mut self, us: i64, mode: &str) -> Result<(), String> {
        self.require_loaded()?;
        let us = us.clamp(0, self.view.duration_us.max(0));
        self.command(&["seek", &format!("{}.{:06}", us / 1_000_000, us % 1_000_000), mode])
    }
    fn capture(&mut self, path: &Path) -> Result<(), String> {
        self.require_loaded()?;
        if !path.extension().is_some_and(|e| e.eq_ignore_ascii_case("png")) { return Err("Khung hình chỉ lưu được dạng PNG.".into()); }
        // Reserve the name first: a file that already exists is never replaced.
        std::fs::File::create_new(path).map_err(|e| if e.kind() == std::io::ErrorKind::AlreadyExists { "File đã có sẵn. Hãy chọn tên khác.".to_owned() } else { e.to_string() })?;
        self.command(&["screenshot-to-file", utf8(path)?, "subtitles"]).inspect_err(|_| { let _ = std::fs::remove_file(path); })
    }
    fn require_loaded(&self) -> Result<(), String> { if self.loaded { Ok(()) } else { Err("Chưa có video đang mở.".into()) } }

    fn publish(&mut self, change: impl FnOnce(&mut Snapshot)) {
        let before = self.view.clone();
        change(&mut self.view);
        if self.view != before { self.push(); }
    }
    fn push(&mut self) {
        self.position_dirty = false; self.published = Instant::now();
        *self.shared.snapshot.lock().unwrap() = self.view.clone();
        (self.shared.notify)();
    }

    fn option(&self, key: &str, value: &str) -> Result<(), String> {
        let (k, v) = (cstring(key)?, cstring(value)?);
        // SAFETY: both strings live across the call; mpv copies them.
        self.check(unsafe { (self.api.set_option_string)(self.handle, k.as_ptr(), v.as_ptr()) }).map_err(|e| format!("{key}: {e}"))
    }
    fn set(&self, key: &str, value: &str) -> Result<(), String> {
        let (k, v) = (cstring(key)?, cstring(value)?);
        // SAFETY: as in `option`.
        self.check(unsafe { (self.api.set_property_string)(self.handle, k.as_ptr(), v.as_ptr()) })
    }
    fn get(&self, key: &str) -> Option<String> {
        let key = cstring(key).ok()?;
        // SAFETY: the returned string is NUL-terminated, owned by us and released with mpv_free.
        unsafe {
            let value = (self.api.get_property_string)(self.handle, key.as_ptr());
            if value.is_null() { return None; }
            let text = CStr::from_ptr(value).to_string_lossy().into_owned();
            (self.api.free)(value.cast());
            Some(text)
        }
    }
    fn number(&self, key: &str) -> f64 { self.get(key).and_then(|v| v.parse::<f64>().ok()).filter(|v| v.is_finite()).unwrap_or(0.0) }
    fn command(&self, args: &[&str]) -> Result<(), String> {
        let strings = args.iter().map(|a| cstring(a)).collect::<Result<Vec<_>, _>>()?;
        let mut pointers: Vec<_> = strings.iter().map(|s| s.as_ptr()).collect();
        pointers.push(std::ptr::null());
        // SAFETY: NULL-terminated array of strings that live across the call.
        self.check(unsafe { (self.api.command)(self.handle, pointers.as_ptr()) })
    }
    fn check(&self, code: c_int) -> Result<(), String> { if code < 0 { Err(self.error_text(code)) } else { Ok(()) } }
    fn error_text(&self, code: c_int) -> String {
        // SAFETY: mpv returns a static string for every code.
        match unsafe { CStr::from_ptr((self.api.error_string)(code)) }.to_string_lossy().as_ref() {
            "unrecognized file format" => "Không nhận ra định dạng file.".into(),
            "loading failed" => "Không đọc được file.".into(),
            "no audio or video data played" => "File không có hình hoặc tiếng để phát.".into(),
            other => other.to_owned(),
        }
    }
}
fn cstring(value: &str) -> Result<CString, String> { CString::new(value).map_err(|_| "Tham số có ký tự không hợp lệ.".to_owned()) }
