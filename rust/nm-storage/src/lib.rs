//! Recently opened files. The library database belongs to the C# application: this crate only ever opens it read-only.
//! Files opened by the Rust player itself are kept in a small text file next to it (one "unix-milliseconds<TAB>path" per line).
use rusqlite::{Connection, OpenFlags};
use std::path::{Path, PathBuf};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

const KEEP: usize = 50;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Recent { pub path: PathBuf, pub opened_ms: i64 }

/// Newest first, without duplicates, only files that still exist.
pub fn recent(database: &Path, own: &Path, limit: usize) -> Vec<Recent> {
    let mut all = read_own(own);
    // A missing, locked or newer database only costs its own entries; the menu still works.
    all.extend(read_library(database).unwrap_or_default());
    all.sort_by_key(|r| std::cmp::Reverse(r.opened_ms));
    let mut seen = std::collections::HashSet::new();
    all.into_iter().filter(|r| seen.insert(key(&r.path)) && r.path.is_file()).take(limit).collect()
}

pub fn record(own: &Path, path: &Path) -> std::io::Result<()> {
    record_at(own, path, SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_millis() as i64))
}
fn record_at(own: &Path, path: &Path, now_ms: i64) -> std::io::Result<()> {
    let mut items = read_own(own);
    items.retain(|r| key(&r.path) != key(path));
    items.insert(0, Recent { path: path.to_path_buf(), opened_ms: now_ms });
    items.truncate(KEEP);
    if let Some(parent) = own.parent() { std::fs::create_dir_all(parent)?; }
    let text: String = items.iter().filter_map(|r| r.path.to_str().map(|p| format!("{}\t{p}\n", r.opened_ms))).collect();
    // Replace atomically so a crash never leaves half a list.
    let temporary = own.with_extension("tmp");
    std::fs::write(&temporary, text)?;
    std::fs::rename(&temporary, own)
}
fn read_own(own: &Path) -> Vec<Recent> {
    std::fs::read_to_string(own).unwrap_or_default().lines().filter_map(|line| {
        let (time, path) = line.split_once('\t')?;
        Some(Recent { path: path.into(), opened_ms: time.parse().ok()? })
    }).collect()
}
fn key(path: &Path) -> String { path.to_string_lossy().replace('/', "\\").to_lowercase() }

/// One value from the settings table. None when it was never set or the database cannot be read right now.
pub fn setting(database: &Path, name: &str) -> Option<String> {
    let db = Connection::open_with_flags(database, OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX).ok()?;
    db.busy_timeout(Duration::from_millis(500)).ok()?;
    db.query_row("SELECT value FROM settings WHERE key = ?1", [name], |row| row.get(0)).ok()
}

fn read_library(database: &Path) -> rusqlite::Result<Vec<Recent>> {
    let db = Connection::open_with_flags(database, OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX)?;
    db.busy_timeout(Duration::from_millis(200))?;
    // Same rules as LibraryService.QueryAsync: not hidden, ordered by last opened, else by creation time.
    // Only finished files (ArtifactState.Ready = 2): an unfinished recording must never be played from the cache.
    let mut query = db.prepare("SELECT a.path, CAST(ROUND((julianday(COALESCE(o.value, json_extract(a.data, '$.CreatedUtc'), json_extract(a.data, '$.createdUtc'))) - 2440587.5) * 86400000) AS INTEGER)
        FROM artifacts a LEFT JOIN settings o ON o.key = 'library.opened.' || a.id LEFT JOIN settings h ON h.key = 'library.hidden.' || a.id
        WHERE a.state = 2 AND COALESCE(h.value, '0') <> '1' ORDER BY 2 DESC LIMIT 50")?;
    let rows = query.query_map([], |row| Ok(Recent { path: PathBuf::from(row.get::<_, String>(0)?), opened_ms: row.get::<_, Option<i64>>(1)?.unwrap_or(0) }))?;
    rows.collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn folder(name: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!("nm-storage {name} {}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }
    fn database(dir: &Path, rows: &[(&str, &Path, i32, &str, Option<&str>, bool)]) -> PathBuf {
        let path = dir.join("metadata.sqlite");
        let db = Connection::open(&path).unwrap();
        db.execute_batch("PRAGMA journal_mode=WAL; CREATE TABLE artifacts(id TEXT PRIMARY KEY, path TEXT, state INTEGER NOT NULL, data TEXT); CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT);").unwrap();
        for (id, file, state, created, opened, hidden) in rows {
            db.execute("INSERT INTO artifacts VALUES(?,?,?,?)", (id, file.to_str().unwrap(), state, format!("{{\"CreatedUtc\":\"{created}\"}}"))).unwrap();
            if let Some(o) = opened { db.execute("INSERT INTO settings VALUES(?,?)", (format!("library.opened.{id}"), o)).unwrap(); }
            if *hidden { db.execute("INSERT INTO settings VALUES(?,'1')", [format!("library.hidden.{id}")]).unwrap(); }
        }
        path
    }

    #[test]
    fn merges_library_and_own_list() {
        let dir = folder("merge");
        let file = |n: &str| { let p = dir.join(n); std::fs::write(&p, b"x").unwrap(); p };
        let (a, b, c, hidden, deleted) = (file("bản quay.mp4"), file("b.mp4"), file("c.mp4"), file("h.mp4"), file("d.mp4"));
        let db = database(&dir, &[
            ("a", &a, 2, "2026-12-20T10:00:00.1234567+00:00", None, false),
            ("b", &b, 2, "2026-12-01T10:00:00+00:00", Some("2026-12-21T10:00:00.0000000+00:00"), false),
            ("h", &hidden, 2, "2026-12-22T10:00:00+00:00", None, true),
            ("w", &file("capture.partial"), 0, "2026-12-22T10:00:00+00:00", None, false),
            ("d", &deleted, 6, "2026-12-22T10:00:00+00:00", None, false),
            ("m", &dir.join("đã mất.mp4"), 2, "2026-12-22T10:00:00+00:00", None, false)]);
        let own = dir.join("rust").join("recent.txt");
        record_at(&own, &c, 1_700_000_000_000).unwrap();
        let names = |v: Vec<Recent>| v.into_iter().map(|r| r.path).collect::<Vec<_>>();
        assert_eq!(names(recent(&db, &own, 10)), [b.clone(), a.clone(), c.clone()]);
        record_at(&own, &a, 1_900_000_000_000).unwrap(); // reopened here: moves up, listed once
        assert_eq!(names(recent(&db, &own, 10)), [a.clone(), b, c]);
        assert_eq!(names(recent(&db, &own, 1)), [a]);
        std::fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn missing_or_damaged_sources_are_harmless() {
        let dir = folder("damaged");
        let own = dir.join("recent.txt");
        assert!(recent(&dir.join("none.sqlite"), &own, 10).is_empty());
        assert_eq!(setting(&dir.join("none.sqlite"), "capture.hotkey"), None);
        std::fs::write(dir.join("bad.sqlite"), b"not a database").unwrap();
        std::fs::write(&own, "garbage\nabc\tx\n").unwrap();
        assert!(recent(&dir.join("bad.sqlite"), &own, 10).is_empty());
        assert!(!dir.join("none.sqlite").exists(), "never creates the database");
        std::fs::remove_dir_all(dir).unwrap();
    }

    /// Checks the query against the real library when NM_LIBRARY points at one. Prints counts only.
    #[test]
    fn reads_the_real_library() {
        let Some(db) = std::env::var_os("NM_LIBRARY") else { eprintln!("SKIPPED: set NM_LIBRARY"); return };
        let rows = read_library(Path::new(&db)).unwrap();
        println!("library rows {}, dated {}", rows.len(), rows.iter().filter(|r| r.opened_ms > 1_600_000_000_000).count());
        assert!(rows.iter().all(|r| r.opened_ms > 1_600_000_000_000));
    }
}
