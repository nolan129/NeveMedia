//! Global hotkeys as the settings store them ("Ctrl+Shift+A"). Same rules as CaptureHotkey.cs.
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{MOD_ALT, MOD_CONTROL, MOD_SHIFT, MOD_WIN};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Hotkey { pub modifiers: u32, pub key: u32 }

pub const RECORD: Hotkey = Hotkey { modifiers: MOD_CONTROL | MOD_ALT, key: b'R' as u32 };
pub const LIVE: Hotkey = Hotkey { modifiers: MOD_CONTROL | MOD_ALT, key: b'L' as u32 };
pub const CAPTURE: Hotkey = Hotkey { modifiers: MOD_CONTROL | MOD_SHIFT, key: b'A' as u32 };

const MODIFIERS: [(&str, u32); 4] = [("Ctrl", MOD_CONTROL), ("Alt", MOD_ALT), ("Shift", MOD_SHIFT), ("Win", MOD_WIN)];
const NAMED: [(&str, u32); 16] = [("Space", 0x20), ("Tab", 9), ("Enter", 13), ("Escape", 27), ("Insert", 0x2D), ("Delete", 0x2E), ("Home", 0x24), ("End", 0x23),
    ("PageUp", 0x21), ("PageDown", 0x22), ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28), ("PrintScreen", 0x2C), ("Backspace", 8)];

impl Hotkey {
    pub fn parse(text: &str) -> Option<Self> {
        let parts: Vec<_> = text.split('+').map(str::trim).collect();
        let (key, names) = parts.split_last()?;
        let mut modifiers = 0;
        for name in names {
            let (_, m) = MODIFIERS.iter().find(|(n, _)| n.eq_ignore_ascii_case(name))?;
            if modifiers & m != 0 { return None; }
            modifiers |= m;
        }
        let digits = |t: &str| !t.is_empty() && t.bytes().all(|b| b.is_ascii_digit());
        let key = match key.as_bytes() {
            [c] if c.is_ascii_alphanumeric() => c.to_ascii_uppercase() as u32,
            [b'F' | b'f', ..] if key.is_char_boundary(1) && digits(&key[1..]) => key[1..].parse().ok().filter(|f| (1..=24).contains(f)).map(|f: u32| 0x6F + f)?,
            _ => NAMED.iter().find(|(n, _)| n.eq_ignore_ascii_case(key))?.1,
        };
        // Without a modifier only F1–F24 are allowed, or the key could no longer be typed anywhere.
        (modifiers != 0 || (0x70..=0x87).contains(&key)).then_some(Self { modifiers, key })
    }
}
impl std::fmt::Display for Hotkey {
    fn fmt(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
        for (name, m) in MODIFIERS { if self.modifiers & m != 0 { write!(f, "{name}+")?; } }
        match self.key {
            0x70..=0x87 => write!(f, "F{}", self.key - 0x6F),
            key => match NAMED.iter().find(|(_, k)| *k == key) { Some((name, _)) => f.write_str(name), None => write!(f, "{}", char::from(key as u8)) },
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_what_the_settings_write() {
        for text in ["Ctrl+Shift+A", "Ctrl+Alt+R", "Win+7", "F1", "F24", "Alt+PrintScreen", "Ctrl+Alt+Shift+Win+Space"] {
            assert_eq!(Hotkey::parse(text).expect(text).to_string(), text);
        }
        assert_eq!(Hotkey::parse(" ctrl + shift + a "), Some(CAPTURE));
        assert_eq!(Hotkey::parse("Ctrl+Alt+R"), Some(RECORD));
        assert_eq!(Hotkey::parse("Alt+Ctrl+L"), Some(LIVE));
        assert_eq!(Hotkey::parse("Shift+F"), Some(Hotkey { modifiers: MOD_SHIFT, key: b'F' as u32 }));
    }
    #[test]
    fn refuses_what_the_settings_refuse() {
        for text in ["", "A", "Space", "Ctrl", "Ctrl+", "Ctrl+Ctrl+A", "Ctrl+F25", "Ctrl+F0", "Ctrl+F+1", "Ctrl+É", "Meta+A", "Ctrl+Fé", "++"] {
            assert_eq!(Hotkey::parse(text), None, "{text}");
        }
    }
}
