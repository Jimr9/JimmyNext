//! The LoTW user list (2026-12-17): ARRL's lotw-user-activity.csv, fetched and parsed by
//! Nexus's own code (`propagation::live::lotw_users`), kept in Jimmy Next's data folder
//! (`--lotw-dir`, the folder Jimmy Next's own copy always lived in, so a list already on disk is
//! used at once), and judged by Nexus's rule: a call is a LoTW user only when it uploaded within
//! the last `lotw_max_age_days` (365, Nexus's default, as WSJT-X does). Nexus's own decode marks
//! use the same list through `Engine::set_lotw_resolver`, so the two can never disagree.
//!
//! Commands (main.rs): LOTW_USERS_STATUS, LOTW_USERS_REFRESH (a conditional GET, as the Nexus
//! desktop's Fetch now: an unchanged list costs a 304, not 6 MB) and LOTW_USER <call>.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::atomic::{AtomicI64, AtomicU32, Ordering};
use std::sync::{OnceLock, RwLock};

use propagation::live::lotw_users::{fetch_user_activity, parse_user_activity, LotwUsersFetch};

const CSV_NAME: &str = "lotw-user-activity.csv";
const META_NAME: &str = "lotw-users-meta.json";

/// call -> last upload (unix, UTC midnight of the upload date), as Nexus parses it.
static ACTIVITY: RwLock<Option<HashMap<String, i64>>> = RwLock::new(None);
static DIR: OnceLock<PathBuf> = OnceLock::new();
static FETCHED_AT: AtomicI64 = AtomicI64::new(0);
static MAX_AGE_DAYS: AtomicU32 = AtomicU32::new(365);

/// The conditional-GET validators of the last download, and when it was checked.
#[derive(serde::Serialize, serde::Deserialize, Default)]
struct Meta {
    etag: Option<String>,
    last_modified: Option<String>,
    fetched_at: i64,
}

fn now_unix() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs() as i64)
        .unwrap_or(0)
}

/// `--lotw-dir <folder>`: load the list kept there, before anything asks about a call.
/// What happened, for the log; None without the flag.
pub fn install_at_startup(max_age_days: u32) -> Option<String> {
    let mut it = std::env::args().skip_while(|a| a != "--lotw-dir").skip(1);
    let dir = PathBuf::from(it.next()?);
    MAX_AGE_DAYS.store(max_age_days, Ordering::Relaxed);
    let _ = DIR.set(dir.clone());
    let csv_path = dir.join(CSV_NAME);
    let csv = match std::fs::read_to_string(&csv_path) {
        Ok(csv) => csv,
        Err(_) => return Some(format!("LoTW user list not downloaded yet ({})", dir.display())),
    };
    let map = parse_user_activity(&csv);
    if map.is_empty() {
        return Some(format!("LoTW user list unreadable, waiting for a download: {}", csv_path.display()));
    }
    // When it was last checked: our own record, else the file's date (a list Jimmy Next itself
    // downloaded before the engine kept it).
    let fetched = read_meta(&dir).fetched_at;
    let fetched = if fetched > 0 {
        fetched
    } else {
        std::fs::metadata(&csv_path)
            .and_then(|m| m.modified())
            .ok()
            .and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok())
            .map(|d| d.as_secs() as i64)
            .unwrap_or(0)
    };
    FETCHED_AT.store(fetched, Ordering::Relaxed);
    let count = map.len();
    if let Ok(mut g) = ACTIVITY.write() {
        *g = Some(map);
    }
    Some(format!("LoTW user list loaded: {count} calls, active within {max_age_days} days counted"))
}

fn read_meta(dir: &std::path::Path) -> Meta {
    std::fs::read_to_string(dir.join(META_NAME))
        .ok()
        .and_then(|s| serde_json::from_str(&s).ok())
        .unwrap_or_default()
}

/// The call's last upload date (unix), whatever its age; None when it never uploaded.
pub fn last_upload(call: &str) -> Option<i64> {
    let g = ACTIVITY.read().ok()?;
    g.as_ref()?.get(&call.trim().to_uppercase()).copied()
}

/// Nexus's rule: uploaded within the recency window.
pub fn is_user(call: &str) -> bool {
    let max_secs = MAX_AGE_DAYS.load(Ordering::Relaxed) as i64 * 86_400;
    last_upload(call).is_some_and(|t| now_unix() - t <= max_secs)
}

/// LOTW_USERS_STATUS: how many calls the list holds (0 = none yet) and when it was last checked.
pub fn status_json() -> serde_json::Value {
    let count = ACTIVITY.read().ok().and_then(|g| g.as_ref().map(|m| m.len())).unwrap_or(0);
    serde_json::json!({ "count": count, "fetchedAt": FETCHED_AT.load(Ordering::Relaxed) })
}

/// LOTW_USER <call>: Nexus's answer, and the last upload date (YYYY-MM-DD) for the lookup window.
pub fn user_json(call: &str) -> serde_json::Value {
    let date = last_upload(call).map(|t| {
        let (y, m, d) = civil_from_days(t.div_euclid(86_400));
        format!("{y:04}-{m:02}-{d:02}")
    });
    serde_json::json!({ "user": is_user(call), "lastUpload": date })
}

/// LOTW_USERS_REFRESH: download the list if ARRL has a newer one, keep it, and use it at once.
pub fn refresh() -> Result<serde_json::Value, String> {
    let dir = DIR.get().ok_or("no LoTW folder given (--lotw-dir)")?.clone();
    let meta = read_meta(&dir);
    // Validators only while we hold the data: a 304 can never fill an empty list.
    let have_data = ACTIVITY.read().map(|g| g.as_ref().is_some_and(|m| !m.is_empty())).unwrap_or(false);
    let (etag, last_modified) = if have_data { (meta.etag.clone(), meta.last_modified.clone()) } else { (None, None) };
    let now = now_unix();
    let meta = match fetch_user_activity(etag.as_deref(), last_modified.as_deref())? {
        LotwUsersFetch::NotModified => Meta { fetched_at: now, ..meta },
        LotwUsersFetch::Fresh { csv, etag, last_modified } => {
            let map = parse_user_activity(&csv);
            if map.is_empty() {
                return Err("the LoTW user list downloaded but held no calls".to_string());
            }
            std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
            let tmp = dir.join("lotw-user-activity.tmp");
            std::fs::write(&tmp, &csv).map_err(|e| e.to_string())?;
            std::fs::rename(&tmp, dir.join(CSV_NAME)).map_err(|e| {
                let _ = std::fs::remove_file(&tmp);
                e.to_string()
            })?;
            if let Ok(mut g) = ACTIVITY.write() {
                *g = Some(map);
            }
            Meta { etag, last_modified, fetched_at: now }
        }
    };
    let _ = std::fs::write(dir.join(META_NAME), serde_json::to_string(&meta).unwrap_or_default());
    FETCHED_AT.store(now, Ordering::Relaxed);
    Ok(status_json())
}

/// Days since 1970-01-01 to (year, month, day) -- the inverse of the days_from_civil Nexus's
/// parser uses (Howard Hinnant's algorithm).
fn civil_from_days(z: i64) -> (i64, u32, u32) {
    let z = z + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = (doy - (153 * mp + 2) / 5 + 1) as u32;
    let m = if mp < 10 { mp + 3 } else { mp - 9 } as u32;
    let y = yoe + era * 400 + if m <= 2 { 1 } else { 0 };
    (y, m, d)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dates_round_trip_through_nexus_parse() {
        let map = parse_user_activity("K1ABC,2026-01-03,15:57:05\nW9XYZ,2000-02-29,00:00:00\n");
        let (y, m, d) = civil_from_days(map["K1ABC"] / 86_400);
        assert_eq!((y, m, d), (2026, 1, 3));
        let (y, m, d) = civil_from_days(map["W9XYZ"] / 86_400);
        assert_eq!((y, m, d), (2000, 2, 29));
    }

    #[test]
    fn only_recent_uploaders_count() {
        let today = now_unix() / 86_400;
        let fmt = |days_ago: i64| {
            let (y, m, d) = civil_from_days(today - days_ago);
            format!("{y:04}-{m:02}-{d:02},00:00:00")
        };
        let csv = format!("K1NEW,{}\nK1OLD,{}\n", fmt(30), fmt(800));
        if let Ok(mut g) = ACTIVITY.write() {
            *g = Some(parse_user_activity(&csv));
        }
        assert!(is_user("k1new"));
        assert!(!is_user("K1OLD"), "uploaded 800 days ago: not counted");
        assert!(last_upload("K1OLD").is_some(), "its date is still known");
        assert!(!is_user("N0NE"));
        assert_eq!(user_json("K1OLD")["user"], false);
    }
}
