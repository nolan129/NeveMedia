//! UI rules without any window: time text, shortcuts, labels and the in/out selection.
use nm_player::{Snapshot, State, Track, TrackKind};
use slint::platform::Key;
use std::path::Path;

pub fn time(us: i64) -> String {
    let s = us.max(0) / 1_000_000;
    if s >= 3600 { format!("{}:{:02}:{:02}", s / 3600, s / 60 % 60, s % 60) } else { format!("{}:{:02}", s / 60, s % 60) }
}
/// hh:mm:ss.fff, as the cut tool shows it.
pub fn precise(us: i64) -> String {
    let ms = us.max(0) / 1000;
    format!("{:02}:{:02}:{:02}.{:03}", ms / 3_600_000, ms / 60_000 % 60, ms / 1000 % 60, ms % 1000)
}
pub fn speed(value: f64) -> String { format!("{value}x") }

/// Command for a key, or None to leave the key alone. Same shortcuts as the C# shell.
pub fn shortcut(text: &str, control: bool, alt: bool, shift: bool, fullscreen: bool) -> Option<&'static str> {
    let mut chars = text.chars();
    let key = chars.next()?.to_ascii_lowercase();
    if chars.next().is_some() || shift { return None; }
    let is = |k: Key| key == char::from(k);
    if control {
        return match key { 'l' if alt => Some("desktop:live"), _ if alt => None, 'o' => Some("open"), 'w' => Some("close"), ',' => Some("desktop:settings"), _ => None };
    }
    if alt { return None; }
    if is(Key::LeftArrow) { return Some("back"); }
    if is(Key::RightArrow) { return Some("forward"); }
    if is(Key::UpArrow) { return Some("vol-up"); }
    if is(Key::DownArrow) { return Some("vol-down"); }
    if is(Key::Return) { return Some("fullscreen"); }
    if is(Key::Escape) { return fullscreen.then_some("exit-fullscreen"); }
    match key {
        ' ' => Some("toggle"), 'm' => Some("mute"), 'f' => Some("fullscreen"), ',' => Some("prev-frame"), '.' => Some("next-frame"),
        'i' => Some("mark-in"), 'o' => Some("mark-out"), _ => None,
    }
}

pub fn track_label(track: &Track) -> String {
    let parts: Vec<_> = [track.title.trim(), track.language.trim()].into_iter().filter(|p| !p.is_empty()).collect();
    if parts.is_empty() { format!("Track {}", track.id) } else { parts.join(" · ") }
}
/// (id, label, selected) rows for a track menu, "off" first.
pub fn track_choices(s: &Snapshot, kind: TrackKind) -> Vec<(String, String, bool)> {
    let selected = if kind == TrackKind::Audio { &s.audio_id } else { &s.subtitle_id };
    std::iter::once(("no".to_owned(), "Tắt".to_owned(), selected == "no"))
        .chain(s.tracks.iter().filter(|t| t.kind == kind).map(|t| (t.id.clone(), track_label(t), *selected == t.id))).collect()
}

#[derive(Clone, Copy, Default, Debug, PartialEq)]
pub struct Selection { pub start: Option<i64>, pub end: Option<i64> }
impl Selection {
    pub fn start_us(&self) -> i64 { self.start.unwrap_or(0) }
    pub fn end_us(&self, duration: i64) -> i64 { self.end.unwrap_or(duration) }
    /// The range, only when both points are set and in order.
    pub fn range(&self, duration: i64) -> Option<(i64, i64)> {
        match (self.start, self.end) { (Some(a), Some(b)) if a < b && b <= duration => Some((a, b)), _ => None }
    }
}

pub fn file_name(path: &Path) -> String { path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default() }

/// Status line and whether it is an error. A message from the application wins over the playback state.
pub fn status(s: &Snapshot, message: Option<&(String, bool)>) -> (String, bool) {
    if let Some((text, error)) = message { return (text.clone(), *error); }
    match (&s.error, s.state) {
        (Some(e), State::Failed) => (format!("Không phát được: {e}"), true),
        (Some(e), _) => (e.clone(), true),
        (None, State::Loading) => ("Đang mở video…".into(), false),
        _ => (String::new(), false),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn formats_time() {
        assert_eq!(time(0), "0:00"); assert_eq!(time(65_900_000), "1:05"); assert_eq!(time(3_661_000_000), "1:01:01"); assert_eq!(time(-5), "0:00");
        assert_eq!(precise(3_723_045_999), "01:02:03.045");
        assert_eq!(speed(1.0), "1x"); assert_eq!(speed(1.25), "1.25x"); assert_eq!(speed(0.5), "0.5x");
    }
    #[test]
    fn maps_shortcuts() {
        let plain = |t: &str| shortcut(t, false, false, false, false);
        let key = |k: Key| plain(&char::from(k).to_string());
        assert_eq!(plain(" "), Some("toggle")); assert_eq!(plain("M"), Some("mute")); assert_eq!(plain("o"), Some("mark-out"));
        assert_eq!(key(Key::LeftArrow), Some("back")); assert_eq!(key(Key::UpArrow), Some("vol-up")); assert_eq!(key(Key::Return), Some("fullscreen"));
        assert_eq!(key(Key::Escape), None);
        assert_eq!(shortcut(&char::from(Key::Escape).to_string(), false, false, false, true), Some("exit-fullscreen"));
        assert_eq!(shortcut("o", true, false, false, false), Some("open")); assert_eq!(shortcut("w", true, false, false, false), Some("close"));
        assert_eq!(shortcut("l", true, true, false, false), Some("desktop:live")); assert_eq!(shortcut("l", true, false, false, false), None);
        assert_eq!(shortcut("o", true, true, false, false), None); assert_eq!(shortcut("f", false, true, false, false), None);
        assert_eq!(plain("x"), None); assert_eq!(plain(""), None); assert_eq!(plain("ab"), None);
    }
    #[test]
    fn selection_needs_both_points_in_order() {
        let mut s = Selection { start: Some(2), end: None };
        assert_eq!(s.range(10), None); assert_eq!(s.end_us(10), 10);
        s.end = Some(5); assert_eq!(s.range(10), Some((2, 5)));
        s.end = Some(2); assert_eq!(s.range(10), None);
        s.end = Some(11); assert_eq!(s.range(10), None);
    }
    #[test]
    fn lists_tracks_with_off_first() {
        let t = |kind, id: &str, title: &str, lang: &str| Track { kind, id: id.into(), title: title.into(), language: lang.into() };
        let s = Snapshot { tracks: std::sync::Arc::new(vec![t(TrackKind::Audio, "1", "", "vie"), t(TrackKind::Audio, "2", "Bình luận", "vie"), t(TrackKind::Subtitle, "1", "", "")]),
            audio_id: "2".into(), ..Default::default() };
        assert_eq!(track_choices(&s, TrackKind::Audio), [("no".into(), "Tắt".into(), false), ("1".into(), "vie".into(), false), ("2".into(), "Bình luận · vie".into(), true)]);
        assert_eq!(track_choices(&s, TrackKind::Subtitle), [("no".into(), "Tắt".into(), true), ("1".into(), "Track 1".into(), false)]);
    }
    #[test]
    fn status_prefers_application_messages() {
        let s = Snapshot { state: State::Failed, error: Some("hỏng".into()), ..Default::default() };
        assert_eq!(status(&s, None), ("Không phát được: hỏng".into(), true));
        assert_eq!(status(&s, Some(&("Đã lưu".into(), false))), ("Đã lưu".into(), false));
        assert_eq!(status(&Snapshot::default(), None), (String::new(), false));
    }
}
