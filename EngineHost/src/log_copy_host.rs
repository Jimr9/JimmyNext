//! The automatic log copy (Nexus 1.27, #700) for Jimmy Next: one ADIF file of the whole log, kept
//! by Nexus itself in a folder the operator picks (a Dropbox, Google Drive or NAS folder makes it a
//! copy off this computer).
//!
//! Everything about the copy is `tempo_app::logcopy`'s: when a copy is due (a couple of minutes
//! after a change, at most every 10 minutes, and at the quit), how it is written (whole or not at
//! all, never over a file it did not write, never an empty or much smaller log over a good copy),
//! and what is kept (its on/off and folder beside the log, `log-copy.json`). This module only does
//! what Nexus's own shell does (src-tauri/src/log_copy.rs at v1.27.0-beta.1): start it once the log
//! is open, look now and then, copy at the quit, and answer Jimmy's four commands. Jimmy's Options
//! picks the folder in Windows' own folder dialog and sends the path.
//!
//!   LOG_COPY_VIEW                 -> how the copy stands
//!   LOG_COPY_ON <0|1>             -> turn it off, or on (which copies now); on needs a folder
//!   LOG_COPY_FOLDER <path>        -> take this folder and copy there now
//!   LOG_COPY_NOW                  -> copy now
//!
//! Each answers one line: {"ok":true,"view":{...}} or {"ok":false,"why":"...","detail":"..."}.
//! Off (the default) is off: nothing is written. The 5-minute look still runs once the log is
//! open, so a copy turned on another way is noticed.

use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock};

use tempo_app::engine::Engine;
use tempo_app::logcopy::{self, Places, Refused, View, Window};

static WINDOW: Window = Window::new();
static DATA: OnceLock<PathBuf> = OnceLock::new();

/// The log's folder, and the folders a copy may not go in: the program's own (the log's folder
/// is refused by `logcopy` itself).
fn places(data: &Path) -> Places {
    let program = std::env::current_exe().ok().and_then(|exe| exe.parent().map(PathBuf::from));
    Places { data: data.to_path_buf(), refused: program.into_iter().collect() }
}

/// The log is attached: copy it from now on, while the copy is on. Then look every 5 minutes, as
/// Nexus does, in case the copy was turned on another way.
pub fn log_open(engine: &Arc<Mutex<Engine>>, data: &Path) {
    let _ = DATA.set(data.to_path_buf());
    WINDOW.log_open(&places(data), engine);
    let (engine, data) = (engine.clone(), data.to_path_buf());
    let _ = std::thread::Builder::new().name("jimmy-log-copy-look".into()).spawn(move || loop {
        std::thread::sleep(std::time::Duration::from_secs(300));
        WINDOW.look_out(&places(&data), &engine);
    });
}

/// The quit's copy, when one is due: after the radio has stopped and the logbook is saved.
pub fn at_exit(engine: &Arc<Mutex<Engine>>) {
    if let Some(data) = DATA.get() {
        WINDOW.at_exit(&places(data), engine, logcopy::AT_EXIT);
    }
}

fn answer(r: Result<View, Refused>) -> String {
    match r {
        Ok(view) => serde_json::json!({ "ok": true, "view": view }).to_string(),
        Err(r) => serde_json::json!({ "ok": false, "why": r.why, "detail": r.detail }).to_string(),
    }
}

fn not_open() -> String {
    serde_json::json!({ "ok": false, "why": "other", "detail": "the logbook is not open" }).to_string()
}

/// One of the LOG_COPY_* commands (`rest` is what follows the command word). `None`: not one.
pub fn command(engine: &Arc<Mutex<Engine>>, line: &str) -> Option<String> {
    let (word, rest) = match line.split_once(' ') {
        Some((w, r)) => (w, r.trim()),
        None => (line, ""),
    };
    if !word.starts_with("LOG_COPY_") {
        return None;
    }
    let Some(data) = DATA.get() else { return Some(not_open()) };
    let places = places(data);
    Some(match word {
        "LOG_COPY_VIEW" => answer(WINDOW.view(&places, engine)),
        "LOG_COPY_ON" => {
            let on = rest == "1";
            answer(logcopy::set_on(&places, on).and_then(|_| {
                if on {
                    WINDOW.copy_now(&places, engine)
                } else {
                    WINDOW.view(&places, engine)
                }
            }))
        }
        "LOG_COPY_FOLDER" if !rest.is_empty() => answer(
            logcopy::set_folder(&places, Path::new(rest)).and_then(|_| WINDOW.copy_now(&places, engine)),
        ),
        "LOG_COPY_NOW" => answer(WINDOW.copy_now(&places, engine)),
        _ => serde_json::json!({ "ok": false, "why": "other", "detail": format!("bad command: {line}") }).to_string(),
    })
}
