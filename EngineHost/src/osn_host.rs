//! The Open Spotting Network for Jimmy Next (2026-12-06, Nexus 1.26.0-beta.6; beta.8 2026-12-09).
//!
//! Nexus's own client runs here the way the Nexus desktop runs it (src-tauri/src/osn.rs at
//! v1.26.0-beta.8): every decision is `tempo_app::osn`'s, `osn_outbox`'s and `osn_outcome`'s --
//! what is sent, when, the four-character locator only, the pause while a contest runs, the
//! back-off when the network is down. This module only carries them out: two threads and the HTTP.
//!
//! **Nothing exists until Jimmy turns a switch on.** The first OSN_SET with either switch on
//! starts it ([`start`]): before that there is no thread, no client, no file and no hook in the
//! engine. Once started it stays for the run; with both switches off again Nexus's rules make no
//! request ("off means silent", `tempo_app::osn`'s module header).
//!
//! Records name the program `jimmynext/<Jimmy's version>` (tempo-app-osn-app.patch), never Nexus.
//! The engine is read with `engine_try_lock` (a busy engine costs a pass, never a wait), and the
//! client's lock is never held across a request: both as Nexus does it.

use std::path::PathBuf;
use std::sync::{Arc, Mutex, OnceLock};
use std::time::Duration;

use tempo_app::engine::{engine_lock, engine_try_lock, Engine};
use tempo_app::osn::{
    lock, score_pass, server_url, station_pass, Context, Osn, OsnShared, Poster, Reply,
    REQUEST_TIMEOUT_S,
};
use tempo_app::osn_outbox::{tick_pass, upload_pass, Outbox};
use tempo_app::osn_outcome::TICK_S;

/// How often each thread wakes (Nexus's `EVERY`).
const EVERY: Duration = Duration::from_secs(1);
/// The most of a reply that is read (Nexus's `REPLY_CAP`).
const REPLY_CAP: u64 = 256 * 1024;

static SHARED: OnceLock<OsnShared> = OnceLock::new();
static OUTBOX: OnceLock<Arc<Outbox>> = OnceLock::new();

/// `jimmynext/<version>`: what every record and request calls the program. Only the characters a
/// version uses are kept, and at most 40 in all, the server's limit.
pub fn app_name(jimmy_version: &str) -> String {
    let v: String = jimmy_version
        .chars()
        .filter(|c| c.is_ascii_alphanumeric() || matches!(c, '.' | '-' | '+'))
        .collect();
    let v = if v.is_empty() { "0".to_string() } else { v };
    let mut app = format!("jimmynext/{v}");
    app.truncate(40);
    app
}

/// Where the outbox lives: beside the engine host's other files, never in Nexus's folder.
fn data_dir() -> PathBuf {
    let base = std::env::var("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| std::env::temp_dir());
    base.join("jimmy-engine-host").join("osn")
}

fn now() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

/// The POST, through reqwest as Nexus does it. Built on first use.
struct Http {
    user_agent: String,
    client: OnceLock<Result<reqwest::blocking::Client, String>>,
}

impl Http {
    fn new(user_agent: &str) -> Self {
        Self {
            user_agent: user_agent.to_string(),
            client: OnceLock::new(),
        }
    }

    fn client(&self) -> Result<&reqwest::blocking::Client, String> {
        self.client
            .get_or_init(|| {
                reqwest::blocking::Client::builder()
                    .timeout(Duration::from_secs(REQUEST_TIMEOUT_S))
                    .user_agent(self.user_agent.clone())
                    // Beta 8: follow no redirect -- a redirect could only send the call and
                    // locator elsewhere, or over plain http; it comes back as a refusal.
                    .redirect(reqwest::redirect::Policy::none())
                    .build()
                    .map_err(|e| e.to_string())
            })
            .as_ref()
            .map_err(Clone::clone)
    }
}

impl Poster for Http {
    fn post_json(&self, url: &str, body: &str) -> Result<Reply, String> {
        let resp = self
            .client()?
            .post(url)
            .header(reqwest::header::CONTENT_TYPE, "application/json")
            .body(body.to_string())
            .send()
            .map_err(|e| e.to_string())?;
        let status = resp.status().as_u16();
        let retry_after = resp
            .headers()
            .get(reqwest::header::RETRY_AFTER)
            .and_then(|v| v.to_str().ok())
            .and_then(|v| retry_after_s(v, now()))
            .filter(|_| status == 429);
        let body =
            propagation::live::body::read_capped(resp, REPLY_CAP, "Open Spotting Network server")?;
        Ok(Reply {
            status,
            body,
            retry_after,
        })
    }
}

/// A `Retry-After` value as seconds from `now` (Nexus's `retry_after_s`, beta.8): its seconds
/// form, or an HTTP date (one already gone by is no wait). `None` for anything else.
fn retry_after_s(value: &str, now: u64) -> Option<u64> {
    let value = value.trim();
    if let Ok(s) = value.parse::<u64>() {
        return Some(s);
    }
    let at = propagation::arrival::parse_http_date(value)?;
    Some(u64::try_from(at).unwrap_or(0).saturating_sub(now))
}

/// What the client needs from the engine now (Nexus's `context`). Paused while a contest runs.
fn context(eng: &Engine) -> Context {
    let s = eng.settings();
    Context {
        switches: s.osn_switches(eng.in_field_day()),
        call: s.mycall.clone(),
        grid: s.mygrid.clone(),
        band: Some(s.band.clone()).filter(|b| !b.trim().is_empty()),
        mode: eng.tier().label().to_string(),
        selected: eng.qso_dxcall().map(str::to_string),
        // Nexus reads the active station profile's antenna; Jimmy's profile's is held apart
        // (station_antenna.rs) and put in the same facts.
        station: crate::station_antenna::facts(s),
    }
}

/// Starts the client, once per run. The caller must not hold the engine's lock.
pub fn start(engine: &Arc<Mutex<Engine>>, jimmy_version: &str) {
    if SHARED.get().is_some() {
        return;
    }
    let app = app_name(jimmy_version);
    let shared = SHARED.get_or_init(|| Osn::shared_for_app(&app)).clone();
    let dir = data_dir();
    let _ = std::fs::create_dir_all(&dir);
    let outbox = OUTBOX.get_or_init(|| Arc::new(Outbox::new(&dir))).clone();
    // The engine's hooks report to the same client (engine, then client: the lock order).
    engine_lock(engine).set_osn(shared.clone());
    let server = server_url();

    let (eng, osn, o, s, ua) = (engine.clone(), shared.clone(), outbox.clone(), server.clone(), app.clone());
    let records = std::thread::Builder::new().name("jimmy-osn".into()).spawn(move || {
        let http = Http::new(&ua);
        let mut pass = 0u64;
        loop {
            std::thread::sleep(EVERY);
            let read = match engine_try_lock(&eng) {
                Ok(e) => Some(context(&e)),
                Err(std::sync::TryLockError::Poisoned(p)) => Some(context(&p.into_inner())),
                Err(std::sync::TryLockError::WouldBlock) => None,
            };
            if let Some(ctx) = read {
                lock(&osn).configure(ctx);
            }
            if pass.is_multiple_of(TICK_S) {
                tick_pass(&osn, &o, now());
            }
            score_pass(&osn, &http, &s, now);
            log_changes(&osn);
            pass += 1;
        }
    });
    let osn = shared;
    let uploads = std::thread::Builder::new().name("jimmy-osn-upload".into()).spawn(move || {
        let http = Http::new(&app);
        loop {
            std::thread::sleep(EVERY);
            upload_pass(&osn, &outbox, &http, &server, now);
            station_pass(&osn, &http, &server, now);
            log_changes(&osn);
        }
    });
    for (what, started) in [("records", records.err()), ("uploads", uploads.err())] {
        if let Some(e) = started {
            eprintln!("[osn] the Open Spotting Network {what} thread not started ({e})");
        }
    }
}

/// The one log line owed for a change of state, if any.
fn log_changes(osn: &Mutex<Osn>) {
    let line = lock(osn).take_log_line();
    if let Some(line) = line {
        eprintln!("[osn] {line}");
    }
}

/// The scores Jimmy may show now (`Osn::shown_scores`: empty unless "Show scores" is on, never a
/// score the server said to hide or one past its time), on `band` and `mode` only (beta.8 holds
/// a score for its band and mode), for the snapshot. `[]` before [`start`].
pub fn scores_json(band: &str, mode: &str) -> serde_json::Value {
    match SHARED.get() {
        Some(osn) => {
            let shown: Vec<_> = lock(osn)
                .shown_scores(now())
                .into_iter()
                .filter(|s| s.band.eq_ignore_ascii_case(band.trim()) && s.mode.eq_ignore_ascii_case(mode.trim()))
                .collect();
            serde_json::to_value(shown).unwrap_or(serde_json::Value::Array(Vec::new()))
        }
        None => serde_json::Value::Array(Vec::new()),
    }
}

/// Jimmy's version from the last OSN_SET, for the station details' program name.
static VERSION: Mutex<String> = Mutex::new(String::new());

/// Notes Jimmy's version (every OSN_SET, switches on or off).
pub fn set_version(jimmy_version: &str) {
    *VERSION.lock().unwrap_or_else(|e| e.into_inner()) = jimmy_version.to_string();
}

/// The station details as they would be posted, byte for byte (Nexus's `osn_station_preview`):
/// `None` without a callsign and a four-character locator. Shown whether or not Jimmy takes part.
pub fn station_preview(engine: &Arc<Mutex<Engine>>) -> Option<String> {
    let version = VERSION.lock().unwrap_or_else(|e| e.into_inner()).clone();
    let eng = engine_lock(engine);
    let s = eng.settings();
    tempo_app::osn::station_body(&s.mycall, &s.mygrid, &app_name(&version), &crate::station_antenna::facts(s))
}

/// OSN_VIEW's answer: the status line, the records the server has accepted, and the outbox
/// exactly as it will be sent. All empty before [`start`].
pub fn view_json() -> serde_json::Value {
    let (status, sent, outbox) = match (SHARED.get(), OUTBOX.get()) {
        (Some(osn), Some(outbox)) => {
            let o = lock(osn);
            // Beta.8: while nothing is sent because the network does not take the callsign,
            // say so in place of the last status (Nexus's screen does the same).
            let status = match o.stopped_for() {
                Some(call) => format!("Not sending: the Open Spotting Network does not take the callsign {call}."),
                None => o.status_line().to_string(),
            };
            drop(o);
            (status, outbox.counted_sent(), outbox.contents())
        }
        _ => (String::new(), 0, String::new()),
    };
    serde_json::json!({ "status": status, "countedSent": sent, "outbox": outbox })
}

/// "Delete unsent records". Nothing to do before [`start`].
pub fn delete_unsent() -> Result<(), String> {
    match OUTBOX.get() {
        Some(outbox) => outbox.clear().map_err(|e| e.to_string()),
        None => Ok(()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn app_name_names_jimmy_next_and_keeps_to_the_limit() {
        assert_eq!(app_name("2.0.94"), "jimmynext/2.0.94");
        assert_eq!(app_name("2.0.94 beta"), "jimmynext/2.0.94beta");
        assert_eq!(app_name(""), "jimmynext/0");
        assert_eq!(app_name(&"9".repeat(60)).len(), 40);
    }

    #[test]
    fn retry_after_is_read_in_both_forms() {
        assert_eq!(retry_after_s("120", 1000), Some(120));
        assert_eq!(retry_after_s(" 0 ", 1000), Some(0));
        assert_eq!(retry_after_s("Thu, 01 Jan 1970 00:20:00 GMT", 1000), Some(200));
        assert_eq!(retry_after_s("Thu, 01 Jan 1970 00:10:00 GMT", 1000), Some(0));
        for bad in ["", "-5", "soon", "1.5"] {
            assert_eq!(retry_after_s(bad, 1000), None, "{bad:?}");
        }
    }

    #[test]
    fn nothing_before_start() {
        // Never started in this test process: no scores, an empty view, nothing to delete.
        assert_eq!(scores_json("20m", "FT8"), serde_json::Value::Array(Vec::new()));
        assert_eq!(view_json()["countedSent"], 0);
        assert!(delete_unsent().is_ok());
    }
}
