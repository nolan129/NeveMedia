//! Named pipes: one Rust player and one tray process per Windows session, and requests to the C# application (capture, cutting, AI, settings).
use crate::tray;
use sha2::{Digest, Sha256};
use std::fs::{File, OpenOptions};
use std::io::{self, Read, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::os::windows::io::{AsRawHandle, FromRawHandle};
use std::path::{Path, PathBuf};
use std::ptr::{null, null_mut};
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::*;
use windows_sys::Win32::Security::Authorization::ConvertSidToStringSidW;
use windows_sys::Win32::Security::{GetTokenInformation, TokenUser, TOKEN_QUERY, TOKEN_USER};
use windows_sys::Win32::Storage::FileSystem::{FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_ACCESS_DUPLEX, SECURITY_IDENTIFICATION};
use windows_sys::Win32::System::Pipes::*;
use windows_sys::Win32::System::Registry::*;
use windows_sys::Win32::System::RemoteDesktop::ProcessIdToSessionId;
use windows_sys::Win32::System::Threading::*;
use windows_sys::Win32::UI::WindowsAndMessaging::AllowSetForegroundWindow;

const MAX_PATH_BYTES: usize = 128 * 1024;
const INSTALL_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1B7D4E-3A52-4C86-9D0B-5E8A21C4B7F3}_is1";
const DESKTOP_EXE: &str = "NeveMedia.Desktop.exe";

pub fn wide(text: &str) -> Vec<u16> { text.encode_utf16().chain([0]).collect() }

/// "<SID>:<session>:<scope>" hashed, exactly as SingleInstance.cs builds its names.
fn suffix(scope: &str) -> String {
    // SAFETY: plain Win32 queries about this process; every buffer is sized from the call before it and every handle is closed.
    unsafe {
        let (mut token, mut size) = (null_mut(), 0);
        OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token);
        GetTokenInformation(token, TokenUser, null_mut(), 0, &mut size);
        let mut buffer = vec![0u64; (size as usize).div_ceil(8)];
        let mut sid = String::new();
        if GetTokenInformation(token, TokenUser, buffer.as_mut_ptr().cast(), size, &mut size) != 0 {
            let mut text = null_mut();
            if ConvertSidToStringSidW((*buffer.as_ptr().cast::<TOKEN_USER>()).User.Sid, &mut text) != 0 {
                let length = (0..).take_while(|&i| *text.add(i) != 0).count();
                sid = String::from_utf16_lossy(std::slice::from_raw_parts(text, length));
                LocalFree(text.cast());
            }
        }
        CloseHandle(token);
        let mut session = 0;
        ProcessIdToSessionId(GetCurrentProcessId(), &mut session);
        hash(&format!("{sid}:{session}:{scope}"))
    }
}
fn hash(text: &str) -> String { Sha256::digest(text.as_bytes()).iter().take(12).map(|b| format!("{b:02X}")).collect() }

fn connect(name: &str) -> io::Result<File> {
    let pipe = OpenOptions::new().read(true).write(true).security_qos_flags(SECURITY_IDENTIFICATION).open(name)?;
    // The user just acted in this process: let the pipe owner bring its window forward.
    let mut process = 0;
    // SAFETY: the handle is open for the duration of both calls.
    unsafe { if GetNamedPipeServerProcessId(pipe.as_raw_handle(), &mut process) != 0 { AllowSetForegroundWindow(process); } }
    Ok(pipe)
}
fn exchange(name: &str, request: &[u8]) -> io::Result<bool> {
    let mut pipe = connect(name)?;
    pipe.write_all(request)?;
    let mut answer = [0];
    pipe.read_exact(&mut answer)?;
    Ok(answer[0] == 1)
}

pub struct Instance { pipe: String, mutex: HANDLE }
// SAFETY: a mutex handle may be used from any thread; it is only closed on drop.
unsafe impl Send for Instance {}
impl Instance {
    /// Err holds the running instance's pipe name.
    pub fn acquire() -> Result<Self, String> {
        let scope = std::env::var("NEVEMEDIA_PLAYER_SCOPE").unwrap_or_default();
        let name = format!("NeveMedia.Player.{}", suffix(&scope));
        let pipe = format!(r"\\.\pipe\{name}");
        // SAFETY: creates a named mutex owned by this process.
        unsafe {
            let mutex = CreateMutexW(null(), 0, wide(&format!(r"Local\{name}")).as_ptr());
            if GetLastError() == ERROR_ALREADY_EXISTS { CloseHandle(mutex); return Err(pipe); }
            Ok(Self { pipe, mutex })
        }
    }
    /// Hands a file (or just "come to the front") to the running instance.
    pub fn forward(pipe: &str, path: Option<&Path>) -> bool {
        let text = path.and_then(Path::to_str).unwrap_or("");
        let mut request = (text.len() as u32).to_le_bytes().to_vec();
        request.extend(text.as_bytes());
        let end = Instant::now() + Duration::from_secs(4);
        loop {
            if exchange(pipe, &request).unwrap_or(false) { return true; }
            if Instant::now() > end { return false; }
            std::thread::sleep(Duration::from_millis(30));
        }
    }
    pub fn listen(&self, activate: impl Fn(Option<PathBuf>) + Send + 'static) {
        serve(&self.pipe, move |pipe| { activate(read_forward(pipe)?); Ok(true) });
    }
}
/// Answers one client at a time on its own thread: 1 for "done", 0 for "refused", nothing when the request was unreadable.
fn serve(pipe: &str, handle: impl Fn(&mut File) -> io::Result<bool> + Send + 'static) {
    let name = wide(pipe);
    std::thread::spawn(move || loop {
        // SAFETY: a new pipe instance per client; File owns and closes the handle.
        let mut pipe = unsafe {
            let handle = CreateNamedPipeW(name.as_ptr(), PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_TYPE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 1, 4096, 4096, 0, null());
            if handle == INVALID_HANDLE_VALUE { std::thread::sleep(Duration::from_millis(200)); continue; }
            let pipe = File::from_raw_handle(handle);
            if ConnectNamedPipe(handle, null_mut()) == 0 && GetLastError() != ERROR_PIPE_CONNECTED { continue; }
            pipe
        };
        if let Ok(done) = handle(&mut pipe) {
            let _ = pipe.write_all(&[done as u8]);
            // Wait for the client to read the answer before the pipe closes.
            let _ = pipe.sync_all();
        }
    });
}

/// The one tray process of this Windows session. The mutex lives as long as the process.
pub struct TrayInstance { pipe: String }
impl TrayInstance {
    pub fn acquire() -> Option<Self> {
        let name = format!("NeveMedia.Tray.{}", desktop_suffix());
        // SAFETY: creates a named mutex owned by this process.
        unsafe {
            let mutex = CreateMutexW(null(), 0, wide(&format!(r"Local\{name}")).as_ptr());
            if GetLastError() == ERROR_ALREADY_EXISTS { CloseHandle(mutex); return None; }
        }
        Some(Self { pipe: format!(r"\\.\pipe\{name}") })
    }
    pub fn listen(&self, act: impl Fn(tray::Command) -> bool + Send + 'static) {
        serve(&self.pipe, move |pipe| {
            let mut process = 0;
            // SAFETY: the handle is open for the duration of the call.
            unsafe { GetNamedPipeClientProcessId(pipe.as_raw_handle(), &mut process); }
            Ok(act(read_tray_command(pipe, process)?))
        });
    }
}
/// TrayAgent.cs writes these: a letter, the length of the text, the text.
fn read_tray_command(pipe: &mut impl Read, process: u32) -> io::Result<tray::Command> {
    let mut letter = [0];
    pipe.read_exact(&mut letter)?;
    let text = read_text(pipe)?;
    Ok(match letter[0] {
        b'A' => tray::Command::Attach(process),
        b'T' => tray::Command::Text(text),
        b'H' => tray::Command::Hint(text),
        b'I' => tray::Command::Balloon { warning: false, text },
        b'W' => tray::Command::Balloon { warning: true, text },
        b'Q' => tray::Command::Quit,
        _ => return Err(io::ErrorKind::InvalidData.into()),
    })
}
impl Drop for Instance {
    // SAFETY: closes the handle created in acquire.
    fn drop(&mut self) { unsafe { CloseHandle(self.mutex); } }
}
fn read_forward(pipe: &mut impl Read) -> io::Result<Option<PathBuf>> { read_text(pipe).map(|t| Some(t.into()).filter(|p: &PathBuf| !p.as_os_str().is_empty())) }
fn read_text(pipe: &mut impl Read) -> io::Result<String> {
    let mut length = [0; 4];
    pipe.read_exact(&mut length)?;
    let length = u32::from_le_bytes(length) as usize;
    if length > MAX_PATH_BYTES { return Err(io::ErrorKind::InvalidData.into()); }
    let mut text = vec![0; length];
    pipe.read_exact(&mut text)?;
    String::from_utf8(text).map_err(|_| io::ErrorKind::InvalidData.into())
}

/// One request to the C# application.
#[derive(Clone, Debug, Default, PartialEq)]
pub struct Request { pub action: &'static str, pub file: Option<PathBuf>, pub tab: Option<&'static str>, pub range: Option<(i64, i64)>, pub duration_us: i64 }

#[derive(Debug, PartialEq, Eq)]
pub enum Answer {
    Done,
    /// The running C# application is older than this request; it was brought forward (with the file) instead.
    OlderVersion,
    NotInstalled,
    NoAnswer,
}

impl Request {
    pub fn new(action: &'static str) -> Self { Self { action, ..Self::default() } }
    fn json(&self) -> String {
        let mut fields = vec![format!("\"action\":{}", json_string(self.action))];
        if let Some(file) = self.file.as_deref().and_then(Path::to_str) { fields.push(format!("\"file\":{}", json_string(file))); }
        if let Some(tab) = self.tab { fields.push(format!("\"tab\":{}", json_string(tab))); }
        if let Some((start, end)) = self.range { fields.push(format!("\"startUs\":{start},\"endUs\":{end}")); }
        if self.duration_us > 0 { fields.push(format!("\"durationUs\":{}", self.duration_us)); }
        format!("{{{}}}", fields.join(","))
    }
    /// Sends the request, starting the C# application without its window first when it is not running. Blocks: call it on a worker thread.
    pub fn send(&self, starting: impl FnOnce()) -> Answer { self.deliver(starting, Duration::from_millis(400)) }
    /// The tray knows whether the C# application is running, so it does not have to wait before starting it.
    pub fn send_from_tray(&self, running: bool) -> Answer { self.deliver(|| {}, Duration::from_millis(if running { 400 } else { 0 })) }
    fn deliver(&self, starting: impl FnOnce(), patience: Duration) -> Answer {
        let pipe = desktop_pipe();
        let request = frame(b"shellcmd", &self.json());
        let begin = Instant::now();
        let mut launched: Option<(std::process::Child, Instant)> = None;
        let mut launches = 0;
        let mut starting = Some(starting);
        let end = Instant::now() + Duration::from_secs(90);
        while Instant::now() < end {
            match exchange(&pipe, &request) {
                Ok(_) => return Answer::Done,
                Err(e) if e.raw_os_error() == Some(ERROR_FILE_NOT_FOUND as i32) => {
                    // The server closes and recreates its pipe between clients, so one miss does not mean "not running".
                    // A copy that was just leaving still holds the single-instance lock, and then the new one ends at once: start another.
                    if launched.as_mut().is_some_and(|(child, since)| since.elapsed() > Duration::from_millis(500) && !matches!(child.try_wait(), Ok(None))) { launched = None; }
                    if launched.is_none() && launches < 6 && begin.elapsed() >= patience {
                        let Some(exe) = desktop_exe() else { return Answer::NotInstalled };
                        if let Some(s) = starting.take() { s(); }
                        let Ok(child) = std::process::Command::new(exe).arg("--background").spawn() else { return Answer::NotInstalled };
                        launched = Some((child, Instant::now()));
                        launches += 1;
                    }
                }
                Err(e) if e.raw_os_error() == Some(ERROR_PIPE_BUSY as i32) => {}
                // Connected, but closed without an answer: a version that does not know "shellcmd".
                Err(_) => return if self.fallback(&pipe) { Answer::OlderVersion } else { Answer::NoAnswer },
            }
            std::thread::sleep(Duration::from_millis(if launched.is_some() { 50 } else { 20 }));
        }
        Answer::NoAnswer
    }
    fn fallback(&self, pipe: &str) -> bool {
        let request = match self.file.as_deref().and_then(Path::to_str) { Some(file) => frame(b"openfile", file), None => b"activate".to_vec() };
        (0..20).any(|_| exchange(pipe, &request).unwrap_or_else(|_| { std::thread::sleep(Duration::from_millis(100)); false }))
    }
    /// Tells a running C# application, if there is one that understands it. Never starts it and never reports anything.
    pub fn notify(&self) { let _ = exchange(&desktop_pipe(), &frame(b"shellcmd", &self.json())); }
}
fn frame(command: &[u8; 8], text: &str) -> Vec<u8> {
    let mut request = command.to_vec();
    request.extend((text.len() as i32).to_le_bytes());
    request.extend(text.as_bytes());
    request
}
fn desktop_suffix() -> String { suffix(&std::env::var("NEVEMEDIA_DESKTOP_SCOPE").unwrap_or_default()) }
fn desktop_pipe() -> String { format!(r"\\.\pipe\NeveMedia.Desktop.{}", desktop_suffix()) }
/// Shows the main window of the C# application, starting it when needed. Blocks for a moment: call it on a worker thread.
pub fn open_desktop() -> Answer {
    let pipe = desktop_pipe();
    let end = Instant::now() + Duration::from_millis(400);
    loop {
        match exchange(&pipe, b"activate") {
            Ok(true) => return Answer::Done,
            // Not running, or between two clients. A launch that turns out to be the second one also just brings the first forward.
            _ if Instant::now() >= end => return if start_desktop("") { Answer::Done } else { Answer::NotInstalled },
            _ => std::thread::sleep(Duration::from_millis(20)),
        }
    }
}
pub fn start_desktop(argument: &str) -> bool {
    let Some(exe) = desktop_exe() else { return false };
    let Ok(child) = std::process::Command::new(exe).args((!argument.is_empty()).then_some(argument)).spawn() else { return false };
    // SAFETY: no memory involved. The user clicked the icon of this process, so the new window may come to the front.
    unsafe { AllowSetForegroundWindow(child.id()); }
    true
}
fn json_string(text: &str) -> String {
    let mut out = String::from("\"");
    for c in text.chars() {
        match c { '"' => out.push_str("\\\""), '\\' => out.push_str("\\\\"), c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)), c => out.push(c) }
    }
    out.push('"');
    out
}
/// Next to the player, else where the installer put it.
fn desktop_exe() -> Option<PathBuf> {
    let beside = std::env::current_exe().ok()?.with_file_name(DESKTOP_EXE);
    if beside.is_file() { return Some(beside); }
    [HKEY_LOCAL_MACHINE, HKEY_CURRENT_USER].into_iter().flat_map(|root| [RRF_SUBKEY_WOW6464KEY, RRF_SUBKEY_WOW6432KEY].map(|view| (root, view))).find_map(|(root, view)| {
        let mut buffer = [0u16; 1024];
        let mut bytes = std::mem::size_of_val(&buffer) as u32;
        // SAFETY: read-only query into a buffer whose size is passed in bytes.
        let result = unsafe { RegGetValueW(root, wide(INSTALL_KEY).as_ptr(), wide("InstallLocation").as_ptr(), RRF_RT_REG_SZ | view, null_mut(), buffer.as_mut_ptr().cast(), &mut bytes) };
        if result != 0 { return None; }
        let text = String::from_utf16_lossy(&buffer[..(bytes as usize / 2).saturating_sub(1)]);
        Some(PathBuf::from(text).join(DESKTOP_EXE)).filter(|exe| exe.is_file())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn requests_are_valid_json() {
        let r = Request { action: "editor", file: Some(r#"D:\Phim "hay"\tập 1.mkv"#.into()), tab: Some("trim"), range: Some((1, 2)), duration_us: 9 };
        assert_eq!(r.json(), r#"{"action":"editor","file":"D:\\Phim \"hay\"\\tập 1.mkv","tab":"trim","startUs":1,"endUs":2,"durationUs":9}"#);
        assert_eq!(Request::new("live").json(), r#"{"action":"live"}"#);
        assert_eq!(frame(b"shellcmd", "ấ"), [b"shellcmd".as_slice(), &[3, 0, 0, 0], "ấ".as_bytes()].concat());
    }
    #[test]
    fn hash_matches_the_dotnet_name() {
        // Convert.ToHexString(SHA256("a:1:"))[..24]
        assert_eq!(hash("a:1:").len(), 24);
        assert_eq!(hash("abc"), "BA7816BF8F01CFEA414140DE");
        assert!(suffix("x") != suffix("y"));
    }
    #[test]
    fn forward_requests_are_bounded() {
        assert_eq!(read_forward(&mut [0, 0, 0, 0].as_slice()).unwrap(), None);
        assert!(read_forward(&mut u32::MAX.to_le_bytes().as_slice()).is_err());
        assert!(read_forward(&mut [5, 0, 0, 0, b'a'].as_slice()).is_err());
    }
    #[test]
    fn tray_commands_are_read_and_bounded() {
        let read = |bytes: &[u8]| read_tray_command(&mut &*bytes, 7);
        assert_eq!(read(&[b'A', 0, 0, 0, 0]).unwrap(), tray::Command::Attach(7));
        assert_eq!(read(&[b'Q', 0, 0, 0, 0]).unwrap(), tray::Command::Quit);
        assert_eq!(read(&[b'H', 1, 0, 0, 0, b'x']).unwrap(), tray::Command::Hint("x".into()));
        assert_eq!(read(&[&[b'T', 3, 0, 0, 0], "ấ".as_bytes()].concat()).unwrap(), tray::Command::Text("ấ".into()));
        assert_eq!(read(&[b'W', 1, 0, 0, 0, b'x']).unwrap(), tray::Command::Balloon { warning: true, text: "x".into() });
        for bad in [&[][..], &[b'X', 0, 0, 0, 0], &[b'T', 9, 0, 0, 0, 1], &[b'T', 255, 255, 255, 255], &[b'T', 1, 0, 0, 0, 0xff]] { assert!(read(bad).is_err()); }
    }
    /// A stand-in for the C# application: answers like SingleInstance.cs, with or without support for "shellcmd".
    fn fake_desktop(scope: &str, knows_shell: bool) -> std::sync::mpsc::Receiver<(String, String)> {
        std::env::set_var("NEVEMEDIA_DESKTOP_SCOPE", scope);
        let name = wide(&desktop_pipe());
        let (tx, rx) = std::sync::mpsc::channel();
        std::thread::spawn(move || loop {
            // SAFETY: as in Instance::listen.
            let mut pipe = unsafe {
                let handle = CreateNamedPipeW(name.as_ptr(), PIPE_ACCESS_DUPLEX, PIPE_TYPE_BYTE | PIPE_WAIT, 1, 4096, 4096, 0, null());
                if handle == INVALID_HANDLE_VALUE { std::thread::sleep(Duration::from_millis(5)); continue; }
                ConnectNamedPipe(handle, null_mut());
                File::from_raw_handle(handle)
            };
            let mut header = [0; 8];
            if pipe.read_exact(&mut header).is_err() { continue; }
            let command = String::from_utf8(header.to_vec()).unwrap();
            if command == "shellcmd" && !knows_shell { continue; }
            let mut text = Vec::new();
            if command != "activate" {
                let mut length = [0; 4];
                pipe.read_exact(&mut length).unwrap();
                text.resize(i32::from_le_bytes(length) as usize, 0);
                pipe.read_exact(&mut text).unwrap();
            }
            pipe.write_all(&[1]).unwrap();
            pipe.sync_all().unwrap();
            if tx.send((command, String::from_utf8(text).unwrap())).is_err() { return; }
        });
        rx
    }
    #[test]
    fn older_desktop_gets_the_file_instead() {
        let wait = Duration::from_secs(5);
        let request = Request { file: Some(r"D:\tập 1.mkv".into()), ..Request::new("editor") };
        let new = fake_desktop(&format!("new-{}", std::process::id()), true);
        assert_eq!(request.send(|| panic!("already running")), Answer::Done);
        assert_eq!(new.recv_timeout(wait).unwrap(), ("shellcmd".into(), request.json()));
        let old = fake_desktop(&format!("old-{}", std::process::id()), false);
        assert_eq!(request.send(|| panic!("already running")), Answer::OlderVersion);
        assert_eq!(old.recv_timeout(wait).unwrap(), ("openfile".into(), r"D:\tập 1.mkv".into()));
        assert_eq!(Request::new("live").send(|| panic!("already running")), Answer::OlderVersion);
        assert_eq!(old.recv_timeout(wait).unwrap(), ("activate".into(), String::new()));
    }
    #[test]
    fn second_instance_hands_over_its_file() {
        std::env::set_var("NEVEMEDIA_PLAYER_SCOPE", format!("test-{}", std::process::id()));
        let first = Instance::acquire().ok().expect("first instance");
        let (tx, rx) = std::sync::mpsc::channel();
        first.listen(move |p| tx.send(p).unwrap());
        let pipe = Instance::acquire().err().expect("second instance is refused");
        for path in [Some(Path::new(r"D:\phim tiếng Việt.mkv")), None, Some(Path::new("b.mp4"))] {
            assert!(Instance::forward(&pipe, path));
            assert_eq!(rx.recv_timeout(Duration::from_secs(5)).unwrap().as_deref(), path);
        }
    }
}
