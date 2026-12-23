//! Runs against the real libmpv (headless). Needs NM_LIBMPV=<libmpv-2.dll> and NM_FFMPEG=<ffmpeg.exe>; skipped, with a message, otherwise.
use nm_player::{Output, Player, Snapshot, State, TrackKind};
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{Duration, Instant};

struct Fixture { dir: PathBuf, library: PathBuf, video: PathBuf }
impl Drop for Fixture { fn drop(&mut self) { let _ = std::fs::remove_dir_all(&self.dir); } }

fn fixture(name: &str) -> Option<Fixture> {
    let (Some(library), Some(ffmpeg)) = (std::env::var_os("NM_LIBMPV"), std::env::var_os("NM_FFMPEG")) else {
        eprintln!("SKIPPED {name}: set NM_LIBMPV and NM_FFMPEG"); return None;
    };
    // Vietnamese characters and spaces exercise the UTF-8 path handling.
    let dir = std::env::temp_dir().join(format!("nm-player thử {name} {}", std::process::id()));
    std::fs::create_dir_all(&dir).unwrap();
    let video = dir.join("video thử nghiệm.mkv");
    let ok = Command::new(ffmpeg).args(["-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=25:d=4", "-f", "lavfi", "-i", "sine=440:d=4",
        "-f", "lavfi", "-i", "sine=880:d=4", "-map", "0", "-map", "1", "-map", "2", "-metadata:s:a:0", "language=vie", "-metadata:s:a:1", "language=eng",
        "-c:v", "libx264", "-g", "25", "-pix_fmt", "yuv420p", "-c:a", "aac"]).arg(&video).status().unwrap().success();
    assert!(ok, "ffmpeg fixture");
    std::fs::write(dir.join("phụ đề.srt"), "1\n00:00:00,000 --> 00:00:03,000\nXin chào\n").unwrap();
    Some(Fixture { dir, library: library.into(), video })
}
fn wait(player: &Player, what: &str, ready: impl Fn(&Snapshot) -> bool) -> Snapshot {
    let end = Instant::now() + Duration::from_secs(20);
    loop {
        let s = player.snapshot();
        if ready(&s) { return s; }
        assert!(Instant::now() < end, "timed out: {what}; last {s:?}");
        std::thread::sleep(Duration::from_millis(5));
    }
}
fn start(f: &Fixture) -> Player { let p = Player::new(f.library.clone(), || {}); p.attach(Output::Headless); p }

#[test]
fn plays_seeks_and_ends() {
    let Some(f) = fixture("play") else { return };
    let p = Player::new(f.library.clone(), || {});
    p.open(&f.video, true); // queued before the output exists, as during application startup
    p.attach(Output::Headless);
    let s = wait(&p, "playing", |s| s.state == State::Playing && s.first_frame);
    assert!((3_900_000..4_200_000).contains(&s.duration_us), "{}", s.duration_us);
    wait(&p, "position advances", |s| s.position_us > 200_000);
    p.pause(); wait(&p, "paused", |s| s.state == State::Paused);
    p.seek(2_000_000); wait(&p, "exact seek", |s| (s.position_us - 2_000_000).abs() <= 40_000);
    p.seek_by(5_000_000); wait(&p, "clamped to the end", |s| s.position_us >= 3_800_000);
    p.seek_by(-60_000_000); wait(&p, "clamped to the start", |s| s.position_us == 0);
    p.step(true); wait(&p, "one frame", |s| (20_000..=80_000).contains(&s.position_us) && s.state == State::Paused);
    p.seek(3_800_000); p.set_speed(2.0); p.play();
    wait(&p, "ended", |s| s.state == State::Ended);
    p.toggle(); wait(&p, "replay from the start", |s| s.state == State::Playing && s.position_us < 1_500_000);
    p.stop(); wait(&p, "stopped at zero", |s| s.state == State::Paused && s.position_us == 0);
}

#[test]
fn tracks_subtitles_and_settings() {
    let Some(f) = fixture("tracks") else { return };
    let p = start(&f);
    p.open(&f.video, false);
    let s = wait(&p, "tracks", |s| s.state == State::Paused && s.tracks.len() == 2);
    assert_eq!(s.tracks.iter().filter(|t| t.kind == TrackKind::Audio).map(|t| t.language.as_str()).collect::<Vec<_>>(), ["vie", "eng"]);
    p.select_audio("2"); wait(&p, "audio 2", |s| s.audio_id == "2");
    p.select_audio("no"); wait(&p, "audio off", |s| s.audio_id == "no");
    p.add_subtitle(&f.dir.join("phụ đề.srt"));
    let s = wait(&p, "subtitle", |s| s.tracks.iter().any(|t| t.kind == TrackKind::Subtitle) && s.subtitle_id == "1");
    assert!(s.error.is_none(), "{:?}", s.error);
    p.set_volume(250.0); wait(&p, "volume clamp", |s| s.volume == 100.0);
    p.change_volume(-5.0); p.toggle_mute(); p.toggle_loop(); p.set_aspect("4:3");
    wait(&p, "settings", |s| s.volume == 95.0 && s.mute && s.looping && s.aspect == "4:3");
    p.select_audio("9"); wait(&p, "unknown track", |s| s.error.is_some());
}

#[test]
fn captures_frames_without_overwriting() {
    let Some(f) = fixture("capture") else { return };
    let p = start(&f);
    p.open(&f.video, false); wait(&p, "first frame", |s| s.first_frame);
    let shot = |path: PathBuf| { let (tx, rx) = std::sync::mpsc::channel(); p.capture_frame(&path, move |r| tx.send(r).unwrap()); rx.recv_timeout(Duration::from_secs(20)).unwrap() };
    let png = f.dir.join("khung hình.png");
    shot(png.clone()).unwrap();
    let bytes = std::fs::read(&png).unwrap();
    assert_eq!(&bytes[..8], b"\x89PNG\r\n\x1a\n");
    assert!(shot(png.clone()).is_err());
    assert_eq!(std::fs::read(&png).unwrap(), bytes, "existing file kept");
}

#[test]
fn failures_recover_and_files_are_released() {
    let Some(f) = fixture("fail") else { return };
    let p = start(&f);
    p.open(&f.dir.join("không có.mp4"), true);
    wait(&p, "missing file", |s| s.state == State::Failed && s.error.is_some());
    let broken = f.dir.join("hỏng.mp4"); std::fs::write(&broken, b"not a video").unwrap();
    p.open(&broken, true);
    let first = wait(&p, "broken file", |s| s.state == State::Failed && s.error.is_some() && s.path.as_deref() == Some(Path::new(&broken)));
    p.open(&f.video, true);
    let s = wait(&p, "plays after failures", |s| s.state == State::Playing);
    assert!(s.error.is_none() && s.generation > first.generation);
    p.close(); wait(&p, "closed", |s| s.state == State::Empty && s.path.is_none());
    p.open(&f.video, true); wait(&p, "open again", |s| s.state == State::Playing);
    drop(p);
    std::fs::rename(&f.video, f.dir.join("đổi tên.mkv")).expect("file released after drop");
}

#[test]
fn missing_library_is_reported() {
    let p = Player::new("khong-co-libmpv.dll".into(), || {});
    let s = wait(&p, "load error", |s| s.state == State::Failed);
    assert!(s.error.unwrap().contains("libmpv-2.dll"));
}

#[test]
fn dropping_before_attach_does_not_hang() {
    let Some(library) = std::env::var_os("NM_LIBMPV") else { eprintln!("SKIPPED: set NM_LIBMPV"); return };
    drop(Player::new(library.into(), || {}));
}
