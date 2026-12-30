//! Jimmy Next's chat window (2026-12-23): RTTY, PSK31/QPSK31, JTTY, JS8 and CW, each run by
//! Nexus's own engine code exactly as the Nexus desktop runs it (src-tauri/src/lib.rs at
//! v1.26.4: rtty_*, psk_*, jtty_*, js8_*, send_cw/stop_cw). This module only carries the calls
//! over the control port, and keeps one thing Nexus's screens do not need: a cursor of what Jimmy
//! has already been given, so each CHAT_STATE returns only the text that is new since the last.
//!
//! Commands (one line each, answered on the same connection):
//!   CHAT_ENTER rtty|psk|qpsk|jtty|js8|cw  -- enters Nexus's section for it (RTTY, Keyboard with
//!                                           PSK or JTTY as its modem, CW) or JS8's tier, and arms
//!                                           the decoder. "OK <mode>" or "ERR <message>".
//!   CHAT_LEAVE                            -- stops any sending, disarms every chat decoder, and
//!                                           goes back to the Digital section. Jimmy then sends
//!                                           SET_TIER for the FT mode it came from. "OK".
//!   CHAT_STATE                            -- JSON: {mode, sending, txText, error, wpm, new:[{from,
//!                                           text, freqHz, snr}], heard:[{call, band, snr, grid, atMs,
//!                                           JTTY freqHz; JS8 offsetHz, speed, lastHb, lastCq, stored,
//!                                           cqMs, ackMs}]}.
//!                                           `new` holds only what arrived since the last call.
//!   CHAT_SEND <text>                      -- an operator send (Enter in the compose box). TX is
//!                                           turned on first if it is off: Enter is the act.
//!                                           "OK" or "ERR <why it was refused>".
//!   CHAT_STOP                             -- Nexus's Stop TX (halt_tx), which ends every keyer's
//!                                           sending at once and turns TX off. "OK".
//!   CHAT_CLEAR [band]                     -- empties the mode's transcript. "OK". With band (the
//!                                           radio changed bands), JS8 messages still coming in on
//!                                           the old band are dropped too.
//!   CHAT_NET <hz>                         -- puts the decoder on an audio tone: RTTY/PSK netting,
//!                                           JTTY's Rx frequency, CW's pitch. "OK" or "ERR".
//!   CHAT_SET <json>                       -- the Options settings: {rttyBaud, rttyShift, pskMode,
//!                                           js8Speed, cwWpm, cwPitch, cwKeyer, jttyStyle}, any
//!                                           subset. "OK" or "ERR <message>".
//!   CHAT_BANDPLAN rtty|psk|jtty|js8       -- Nexus's frequency list: "OK 20m=14.080000;...".

use std::collections::{HashMap, HashSet};
use std::sync::{Arc, Mutex, OnceLock};

use tempo_app::engine::Engine;
use tempo_app::settings::{CwKeyerBackend, JttyMessageStyle};

/// What Jimmy has already been given, for the mode it is in.
#[derive(Default)]
struct Cursor {
    mode: String,
    /// RTTY: the transcript's (char, ours) pairs last seen. PSK and CW: ours is always false.
    stream: Vec<(char, bool)>,
    /// JTTY: how much of each message's text has been given, by the decoder's message id.
    jtty: HashMap<i64, usize>,
    /// JS8: the rows already given.
    js8: HashSet<(u64, i64, String)>,
    /// JS8: messages whose first frames have come and whose last has not, by audio offset.
    js8_open: Vec<Js8Line>,
    /// JS8: messages typed in Jimmy still waiting to go out; Jimmy shows those as they are typed.
    js8_typed: Vec<String>,
}

/// One of my own rows: the message to show as sent, once, as its first frame goes out. Each of
/// its frames' rows carries the whole message. None for a later frame, and for a message typed in
/// Jimmy, which is on its lists already (2026-12-28: automatic replies were never shown).
fn js8_mine(typed: &mut Vec<String>, r: &tempo_app::dto::Js8ActivityRow) -> Option<String> {
    if !r.flags.map_or(true, |f| f.first) {
        return None;
    }
    if let Some(i) = typed.iter().position(|t| *t == r.text) {
        typed.remove(i);
        return None;
    }
    Some(r.text.trim_end().to_string())
}

/// A JS8 message joined from its frames, as Nexus's RX pane and JS8Call join them: from the
/// first frame to the last, at one offset or 10 Hz either side (js8Lists.ts js8RxLines,
/// JS8Call's displayTextForFreq). KF4CCG 2026-12-23: the engine's reassembled row carries only
/// the text after the header, so "KD0RQU: KC7FAT HEY GLEN" was read as "HEY GLEN".
#[derive(Debug, Clone, PartialEq)]
struct Js8Line {
    hz: f32,
    from: String,
    text: String,
    to_me: bool,
    low_conf: bool,
    last_ms: u64,
}

/// A message whose next frame has not come in this long is given as it stands (JS8Call marks
/// it after one and a half periods; Slow's period is 30 s).
const JS8_OPEN_MS: u64 = 50_000;

/// One new frame row: the messages it finishes (normally none or one).
fn js8_join(open: &mut Vec<Js8Line>, r: &tempo_app::dto::Js8ActivityRow) -> Vec<Js8Line> {
    let one = |text: &str| Js8Line {
        hz: r.freq_hz,
        from: r.from.clone(),
        text: text.to_string(),
        to_me: r.directed_to_me,
        low_conf: r.low_conf,
        last_ms: r.at_ms,
    };
    let Some(f) = r.flags else {
        // A station from before the flags: each row is its own message.
        return vec![one(&r.text)];
    };
    if f.assembled {
        // Its frames are joined here, whole, header and all.
        return Vec::new();
    }
    let mut out = Vec::new();
    let near = open.iter().position(|o| (o.hz - r.freq_hz).abs() <= 10.0);
    let i = match near {
        Some(i) if !f.first => i,
        _ => {
            // A message starting where one is still open: that one never ended; give what came.
            if let Some(i) = near {
                out.push(open.remove(i));
            }
            open.push(one(""));
            open.len() - 1
        }
    };
    let o = &mut open[i];
    o.text.push_str(&r.text);
    o.to_me |= r.directed_to_me;
    o.low_conf &= r.low_conf;
    o.last_ms = r.at_ms;
    if o.from.is_empty() {
        o.from = r.from.clone();
    }
    if f.last {
        out.push(open.remove(i));
    }
    out
}

/// The open messages that have waited too long, taken out to be given as they stand.
fn js8_stale(open: &mut Vec<Js8Line>, now_ms: u64) -> Vec<Js8Line> {
    let (old, keep): (Vec<_>, Vec<_>) = open.drain(..).partition(|o| now_ms.saturating_sub(o.last_ms) > JS8_OPEN_MS);
    *open = keep;
    old
}

fn cursor() -> &'static Mutex<Cursor> {
    static C: OnceLock<Mutex<Cursor>> = OnceLock::new();
    C.get_or_init(|| Mutex::new(Cursor::default()))
}

/// Where in `now` the new part starts, given what `prev` was. The engine keeps a capped
/// transcript (4000 characters) trimmed from the front, so the old text may have lost its start:
/// the first suffix of `prev` that `now` begins with is the overlap. No overlap (a Clear, or more
/// arrived than the cap) means all of `now` is new.
pub fn new_from<T: PartialEq>(prev: &[T], now: &[T]) -> usize {
    if prev.is_empty() {
        return 0;
    }
    for k in 0..prev.len() {
        let tail = &prev[k..];
        if now.len() >= tail.len() && &now[..tail.len()] == tail {
            return tail.len();
        }
    }
    0
}

/// The mode names Jimmy uses, and the section entry each one is in Nexus.
fn section_for(mode: &str) -> Option<&'static str> {
    match mode {
        "rtty" => Some("rtty"),
        "psk" | "qpsk" => Some("keyboard"),
        "jtty" => Some("jtty"),
        "cw" => Some("cw"),
        "js8" => Some("digital"),
        _ => None,
    }
}

fn lock(engine: &Arc<Mutex<Engine>>) -> std::sync::MutexGuard<'_, Engine> {
    engine.lock().unwrap_or_else(|e| e.into_inner())
}

fn disarm_all(eng: &mut Engine) {
    eng.set_rtty_armed(false);
    eng.set_psk_armed(false);
    eng.set_jtty_armed(false);
}

/// Handles a CHAT_ line, or returns None for anything else.
pub fn handle(line: &str, engine: &Arc<Mutex<Engine>>) -> Option<String> {
    if let Some(m) = line.strip_prefix("CHAT_ENTER ") {
        return Some(enter(m.trim(), engine));
    }
    if line == "CHAT_LEAVE" {
        let mut eng = lock(engine);
        eng.halt_tx();
        disarm_all(&mut eng);
        eng.set_operating_mode_with_arming("digital", true, false);
        *cursor().lock().unwrap_or_else(|e| e.into_inner()) = Cursor::default();
        return Some("OK".into());
    }
    if line == "CHAT_STATE" {
        return Some(state(engine).to_string());
    }
    if let Some(text) = line.strip_prefix("CHAT_SEND ") {
        return Some(match send(text, engine) {
            Ok(()) => "OK".into(),
            Err(e) => format!("ERR {}", e.replace('\n', " ")),
        });
    }
    if line == "CHAT_STOP" {
        lock(engine).halt_tx();
        return Some("OK".into());
    }
    if line == "CHAT_CLEAR" || line == "CHAT_CLEAR band" {
        let mode = cursor().lock().unwrap_or_else(|e| e.into_inner()).mode.clone();
        let mut eng = lock(engine);
        match mode.as_str() {
            "rtty" => eng.rtty_clear(),
            "psk" | "qpsk" => eng.psk_clear(),
            "jtty" => eng.jtty_clear(),
            "cw" => eng.cw_clear(),
            _ => {}
        }
        let js8: Vec<_> = if mode == "js8" && line.ends_with("band") {
            eng.js8_state().activity.iter().map(js8_key).collect()
        } else {
            Vec::new()
        };
        drop(eng);
        let mut c = cursor().lock().unwrap_or_else(|e| e.into_inner());
        c.stream.clear();
        if line.ends_with("band") {
            c.js8.extend(js8);
            c.js8_open.clear();
        }
        return Some("OK".into());
    }
    if let Some(v) = line.strip_prefix("CHAT_NET ") {
        let Ok(hz) = v.trim().parse::<f32>() else {
            return Some(format!("ERR bad CHAT_NET value: {}", v.trim()));
        };
        let mode = cursor().lock().unwrap_or_else(|e| e.into_inner()).mode.clone();
        let mut eng = lock(engine);
        let r = match mode.as_str() {
            "rtty" => eng.rtty_net(hz),
            "psk" | "qpsk" => {
                eng.psk_net(hz);
                Ok(())
            }
            "jtty" => {
                // Tx first: Nexus refuses it while JTTY is sending, and then neither moves.
                let ftol = eng.settings().jtty_ftol_hz as f32;
                eng.set_jtty_tx(hz).and_then(|()| eng.set_jtty_rx(hz, ftol))
            }
            "cw" => {
                let mut s = eng.settings().clone();
                s.cw_pitch_hz = hz.clamp(300.0, 1200.0);
                eng.apply_settings(s);
                Ok(())
            }
            _ => Err("no chat mode is on".to_string()),
        };
        return Some(match r {
            Ok(()) => "OK".into(),
            Err(e) => format!("ERR {e}"),
        });
    }
    if let Some(json) = line.strip_prefix("CHAT_SET ") {
        return Some(match set(json, engine) {
            Ok(()) => "OK".into(),
            Err(e) => format!("ERR {e}"),
        });
    }
    if let Some(rest) = line.strip_prefix("CHAT_JS8 ") {
        return Some(match js8_command(rest, engine) {
            Ok(()) => "OK".into(),
            Err(e) => format!("ERR {}", e.replace('\n', " ")),
        });
    }
    if let Some(m) = line.strip_prefix("CHAT_BANDPLAN ") {
        let plan = match m.trim() {
            "rtty" => tempo_app::bandplan::rtty_band_plan(),
            "psk" | "qpsk" => tempo_app::bandplan::psk_band_plan(),
            "jtty" => tempo_app::bandplan::jtty_band_plan(),
            "js8" => tempo_app::bandplan::js8_band_plan(),
            other => return Some(format!("ERR no frequency list for {other}")),
        };
        let rows: Vec<String> = plan.iter().map(|c| format!("{}={:.6}", c.band, c.dial_mhz)).collect();
        return Some(format!("OK {}", rows.join(";")));
    }
    None
}

fn enter(mode: &str, engine: &Arc<Mutex<Engine>>) -> String {
    let Some(section) = section_for(mode) else {
        return format!("ERR unknown chat mode: {mode}");
    };
    let mut eng = lock(engine);
    eng.halt_tx();
    disarm_all(&mut eng);
    if mode == "js8" {
        eng.set_operating_mode_with_arming("digital", true, false);
        eng.js8_enter();
    } else {
        // arm_manual = true: as the Nexus desktop enters a section from its own screen (TX is
        // armed for a manual mode, which keys nothing until a send; never behind a Stop).
        eng.set_operating_mode_with_arming(section, true, true);
    }
    match mode {
        "rtty" => eng.set_rtty_armed(true),
        "psk" | "qpsk" => {
            let kind = if mode == "qpsk" {
                tempo_core::psk::PskModeKind::Qpsk31
            } else {
                tempo_core::psk::PskModeKind::Bpsk31
            };
            if let Err(e) = eng.set_psk_mode(kind, false) {
                return format!("ERR {e}");
            }
            eng.set_psk_armed(true);
        }
        "jtty" => eng.set_jtty_armed(true),
        _ => {}
    }
    // Seed the cursor with what is already there, so old text is not read out as new.
    let mut c = Cursor { mode: mode.to_string(), ..Cursor::default() };
    match mode {
        "rtty" => {
            let s = eng.rtty_state();
            c.stream = s.text.chars().zip(s.tx.iter().copied().chain(std::iter::repeat(false))).collect();
        }
        "psk" | "qpsk" => c.stream = eng.psk_state().text.chars().map(|ch| (ch, false)).collect(),
        "cw" => c.stream = eng.cw_decode().text.chars().map(|ch| (ch, false)).collect(),
        "jtty" => {
            for l in eng.jtty_state().lines {
                c.jtty.insert(l.id, l.text.chars().count());
            }
        }
        "js8" => {
            for r in eng.js8_state().activity {
                c.js8.insert(js8_key(&r));
            }
        }
        _ => {}
    }
    drop(eng);
    *cursor().lock().unwrap_or_else(|e| e.into_inner()) = c;
    format!("OK {mode}")
}

fn js8_key(r: &tempo_app::dto::Js8ActivityRow) -> (u64, i64, String) {
    (r.at_ms, (r.freq_hz * 10.0).round() as i64, r.text.clone())
}


fn state(engine: &Arc<Mutex<Engine>>) -> serde_json::Value {
    let mut c = cursor().lock().unwrap_or_else(|e| e.into_inner());
    let eng = lock(engine);
    let mode = c.mode.clone();
    let mut new: Vec<serde_json::Value> = Vec::new();
    let mut heard: Vec<serde_json::Value> = Vec::new();
    let (mut sending, mut tx_text, mut error, mut wpm) = (false, String::new(), None::<String>, 0u32);
    let mut js8: Option<serde_json::Value> = None;
    let stream_new = |c: &mut Cursor, now: Vec<(char, bool)>| -> String {
        let from = new_from(&c.stream, &now);
        let text: String = now[from..].iter().filter(|(_, ours)| !ours).map(|(ch, _)| *ch).collect();
        c.stream = now;
        text
    };
    match mode.as_str() {
        "rtty" => {
            let s = eng.rtty_state();
            sending = s.sending;
            tx_text = s.tx_text.clone();
            error = s.keyer_error.clone();
            let now: Vec<(char, bool)> =
                s.text.chars().zip(s.tx.iter().copied().chain(std::iter::repeat(false))).collect();
            let t = stream_new(&mut c, now);
            if !t.is_empty() {
                new.push(serde_json::json!({ "from": "", "text": t, "freqHz": s.mark_hz, "snr": null }));
            }
        }
        "psk" | "qpsk" => {
            let s = eng.psk_state();
            sending = s.sending;
            tx_text = s.tx_text.clone();
            error = s.keyer_error.clone();
            let t = stream_new(&mut c, s.text.chars().map(|ch| (ch, false)).collect());
            if !t.is_empty() {
                new.push(serde_json::json!({ "from": "", "text": t, "freqHz": s.center_hz, "snr": null }));
            }
        }
        "cw" => {
            let d = eng.cw_decode();
            wpm = d.wpm;
            // The radio loop records a keyer failure after it tries to key, so it is read here,
            // on the poll, as the Nexus desktop reads it from its snapshot.
            error = eng.cw_keyer_error();
            let t = stream_new(&mut c, d.text.chars().map(|ch| (ch, false)).collect());
            if !t.is_empty() {
                new.push(serde_json::json!({ "from": "", "text": t, "freqHz": eng.settings().cw_pitch_hz, "snr": null }));
            }
        }
        "jtty" => {
            let s = eng.jtty_state();
            sending = s.tx.sending;
            error = s.tx.refusal.clone().or_else(|| s.notice.clone());
            for l in &s.lines {
                if l.tx || l.review.is_some() {
                    continue;
                }
                let chars: Vec<char> = l.text.chars().collect();
                let given = c.jtty.get(&l.id).copied().unwrap_or(0).min(chars.len());
                if chars.len() > given {
                    let t: String = chars[given..].iter().collect();
                    new.push(serde_json::json!({ "from": "", "text": t, "freqHz": l.freq_hz, "snr": l.snr, "id": l.id, "rx": l.rx }));
                }
                c.jtty.insert(l.id, chars.len());
            }
            for h in &s.heard {
                // Heard list fields the operator can choose (2026-12-24).
                heard.push(serde_json::json!({ "call": h.call, "band": h.band, "snr": h.snr,
                    "freqHz": h.freq_hz, "grid": h.grid, "atMs": h.at_utc_ms }));
            }
        }
        "js8" => {
            let s = eng.js8_state();
            sending = s.sending;
            let mut done = Vec::new();
            for r in &s.activity {
                if !c.js8.insert(js8_key(r)) {
                    continue;
                }
                if r.mine {
                    if let Some(text) = js8_mine(&mut c.js8_typed, r) {
                        new.push(serde_json::json!({ "from": r.from, "text": text, "mine": true }));
                    }
                    continue;
                }
                done.extend(js8_join(&mut c.js8_open, r));
            }
            // One dropped before it went out is not waited for.
            c.js8_typed.retain(|t| s.queue.iter().any(|q| q.display == *t));
            let now_ms = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_millis() as u64)
                .unwrap_or(0);
            done.extend(js8_stale(&mut c.js8_open, now_ms));
            for l in done {
                let text = l.text.trim_end();
                if text.is_empty() {
                    continue;
                }
                new.push(serde_json::json!({ "from": l.from, "text": text, "freqHz": l.hz,
                    "toMe": l.to_me, "lowConf": l.low_conf }));
            }
            // The switches, a reply waiting for the operator's yes, the inbox and a refusal
            // (2026-12-24): what the JS8 window shows besides the messages.
            js8 = Some(serde_json::json!({
                "hbOn": s.hb_on, "cqOn": s.cq_on, "autoreply": s.autoreply, "relay": s.relay,
                "hbAck": s.hb_ack,
                "hbNet": s.presence.as_ref().map(|p| p.hb_networking).unwrap_or(false),
                "confirm": eng.settings().js8_autoreply_confirmation,
                "idleTripped": s.idle_tripped,
                // Why an automatic reply would not go out now ("txOff", "idle"); null: it would.
                "notArmed": s.not_armed.autoreply,
                "pending": s.pending_reply.as_ref().map(|p| serde_json::json!({
                    "to": p.to, "display": p.display, "firesAtMs": p.fires_at_ms })),
                "inbox": s.inbox.iter().map(|e| serde_json::json!({
                    "id": e.id, "from": e.from, "to": e.to, "text": e.text, "path": e.path,
                    "state": format!("{:?}", e.state), "atMs": e.at_ms })).collect::<Vec<_>>(),
                "lastError": s.last_error,
            }));
            for h in &s.stations {
                heard.push(serde_json::json!({ "call": h.call, "band": "", "snr": h.snr_db,
                    "offsetHz": h.freq_hz.round() as i64, "grid": h.grid, "speed": format!("{:?}", h.speed),
                    "atMs": h.last_ms, "lastHb": h.last_hb, "lastCq": h.last_cq, "stored": h.stored_msgs,
                    "cqMs": h.cq_ms, "ackMs": h.ack_ms }));
            }
        }
        _ => {}
    }
    let (tone, log_offset) = tones(&mode, &eng);
    serde_json::json!({
        "mode": mode,
        "toneHz": tone.round() as i64,
        "logOffsetHz": log_offset.round() as i64,
        "sending": sending,
        "txText": tx_text,
        "error": error,
        "wpm": wpm,
        "new": new,
        "heard": heard,
        "js8": js8,
    })
}

/// The tone the mode is really on, and how far from the dial its contact logs (negative below
/// it), as Nexus's own log has it: RTTY at its mark, on the side the radio is on; CW on the dial
/// unless the sound card keys it; PSK and JTTY at their tone.
fn tones(mode: &str, eng: &Engine) -> (f32, f32) {
    match mode {
        "rtty" => {
            let center = eng.rtty_center_hz();
            let mark = center - eng.settings().rtty_shift_hz as f32 / 2.0;
            let word = eng.rig_mode_effective().to_ascii_uppercase().replace('-', "");
            let upper = matches!(word.as_str(), "PKTUSB" | "USB" | "DATAU" | "RTTYR" | "FSKR");
            (center, if eng.rtty_fsk() { 0.0 } else if upper { mark } else { -mark })
        }
        "psk" | "qpsk" => (eng.psk_center_hz(), eng.psk_center_hz()),
        "jtty" => (eng.jtty_rx_hz(), eng.jtty_tx_hz()),
        "cw" => {
            let pitch = eng.cw_pitch_hz();
            let off = if !eng.cw_soundcard() { 0.0 } else if eng.settings().dial_mhz < 10.0 { -pitch } else { pitch };
            (pitch, off)
        }
        "js8" => (eng.tx_offset_hz(), eng.tx_offset_hz()),
        _ => (0.0, 0.0),
    }
}

#[derive(serde::Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct Js8Settings {
    cq_text: Option<String>,
    reply_text: Option<String>,
    info: Option<String>,
    status: Option<String>,
    hb_interval_min: Option<u16>,
    cq_interval_min: Option<u16>,
    idle_min: Option<u16>,
    confirm: Option<bool>,
    allow: Option<Vec<String>>,
    deny: Option<Vec<String>>,
    groups: Option<Vec<String>>,
    avoid_allcall: Option<bool>,
    blocklist: Option<Vec<String>>,
    rx_speeds: Option<u8>,
    filter_on: Option<bool>,
    filter_center: Option<u16>,
    filter_width: Option<u16>,
}

/// The JS8 verbs the window and Options use (2026-12-24), each Nexus's own:
/// SET {json}, ARM <autoreply|relay|hback|hbnet|hb|cq> <0|1>, CQ, HB, SELECT [call],
/// REPLY <yes|no> <firesAtMs> <display>, STORE <to> <text>, READ <id>, DELETE <id>.
fn js8_command(rest: &str, engine: &Arc<Mutex<Engine>>) -> Result<(), String> {
    use tempo_app::engine::js8::Js8Switch;
    let (verb, arg) = rest.split_once(' ').unwrap_or((rest, ""));
    let mut eng = lock(engine);
    match verb {
        "SET" => {
            let a: Js8Settings = serde_json::from_str(arg).map_err(|e| format!("bad JS8 settings: {e}"))?;
            let mut s = eng.settings().clone();
            if let Some(v) = a.cq_text { s.js8_cq_text = v; }
            if let Some(v) = a.reply_text { s.js8_reply_text = v; }
            if let Some(v) = a.info { s.js8_info = v; }
            if let Some(v) = a.status { s.js8_status = v; }
            if let Some(v) = a.hb_interval_min { s.js8_hb_interval_min = v; }
            if let Some(v) = a.cq_interval_min { s.js8_cq_interval_min = v; }
            if let Some(v) = a.idle_min { s.js8_idle_watchdog_min = v; }
            if let Some(v) = a.confirm { s.js8_autoreply_confirmation = v; }
            if let Some(v) = a.allow { s.js8_autoreply_allow = v; }
            if let Some(v) = a.deny { s.js8_autoreply_deny = v; }
            eng.apply_settings(s);
            if let Some(g) = a.groups { eng.js8_set_groups(g)?; }
            if let Some(v) = a.avoid_allcall { eng.js8_set_avoid_allcall(v); }
            if let Some(b) = a.blocklist { eng.js8_set_rx_blocklist(b); }
            if let Some(m) = a.rx_speeds { eng.js8_set_rx_speeds(m)?; }
            if a.filter_on.is_some() || a.filter_center.is_some() || a.filter_width.is_some() {
                let mut f = eng.settings().js8_filter;
                if let Some(v) = a.filter_on { f.enabled = v; }
                if let Some(v) = a.filter_center { f.center_hz = v.clamp(120, 4880); }
                if let Some(v) = a.filter_width { f.width_hz = v.clamp(120, 5000); }
                eng.js8_set_filter(f);
            }
            Ok(())
        }
        "ARM" => {
            let (which, on) = arg.split_once(' ').ok_or("ARM needs a switch and 0 or 1")?;
            let on = on.trim() == "1";
            let sw = match which {
                "autoreply" => Js8Switch::Autoreply,
                "relay" => Js8Switch::Relay,
                "hback" => Js8Switch::HbAck,
                "hbnet" => Js8Switch::HbNet,
                "hb" => Js8Switch::Hb,
                "cq" => return eng.js8_set_cq_repeat(on),
                other => return Err(format!("unknown JS8 switch: {other}")),
            };
            eng.js8_arm(sw, on)
        }
        "CQ" | "HB" => {
            // A CQ or heartbeat is the operator's own act, as a send is.
            if !eng.tx_enabled() {
                eng.set_tx_enabled_by_operator(true);
            }
            if verb == "CQ" { eng.js8_call_cq() } else { eng.js8_heartbeat_now() }
        }
        "SELECT" => {
            let c = arg.trim();
            eng.js8_select_call((!c.is_empty()).then(|| c.to_string()));
            Ok(())
        }
        "REPLY" => {
            let mut p = arg.splitn(3, ' ');
            let yes = p.next() == Some("yes");
            let at: u64 = p.next().and_then(|v| v.parse().ok()).ok_or("REPLY needs its time")?;
            let display = p.next().unwrap_or("").to_string();
            if yes && !eng.tx_enabled() {
                eng.set_tx_enabled_by_operator(true);
            }
            eng.js8_answer_reply(yes, display, at)
        }
        "STORE" => {
            let (to, text) = arg.split_once(' ').ok_or("STORE needs a call and a message")?;
            eng.js8_store_message(to.trim().to_string(), text.trim().to_string())
        }
        "READ" | "DELETE" => {
            let id: u32 = arg.trim().parse().map_err(|_| format!("bad inbox id: {arg}"))?;
            if verb == "READ" {
                eng.js8_inbox_mark(id, tempo_app::dto::Js8InboxState::Read)
            } else {
                eng.js8_inbox_delete(id)
            }
        }
        other => Err(format!("unknown JS8 command: {other}")),
    }
}

fn send(text: &str, engine: &Arc<Mutex<Engine>>) -> Result<(), String> {
    let text = text.trim_end();
    if text.trim().is_empty() {
        return Err("nothing to send".into());
    }
    let mode = cursor().lock().unwrap_or_else(|e| e.into_inner()).mode.clone();
    {
        let mut eng = lock(engine);
        // Enter in the compose box is the operator's own act, as Nexus's TX button is.
        if !eng.tx_enabled() {
            eng.set_tx_enabled_by_operator(true);
        }
        match mode.as_str() {
            "rtty" => return eng.rtty_send_text(text),
            "psk" | "qpsk" => return eng.psk_send_text(text),
            "js8" => {
                eng.js8_send(None, text.to_string())?;
                let queued = eng.js8_state().queue.last().map(|q| q.display.clone());
                drop(eng);
                if let Some(q) = queued {
                    cursor().lock().unwrap_or_else(|e| e.into_inner()).js8_typed.push(q);
                }
                return Ok(());
            }
            "cw" => {
                // An error left from an earlier send is not this one's: clear it, send, and let
                // the poll report what this send's keying does (see state()).
                eng.set_cw_keyer_error(None);
                eng.send_cw_as(text, false);
                return Ok(());
            }
            "jtty" => {}
            _ => return Err("no chat mode is on".into()),
        }
    }
    // JTTY renders its audio off the engine lock, as the Nexus desktop's jtty_send does.
    let owned = text.to_string();
    tempo_app::engine::jtty_tx::run_bound(
        engine,
        move |e| e.jtty_plan_send(&owned, "", None),
        |_| Ok(()),
        |_| {},
    )
    .map(|_| ())
}

#[derive(serde::Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct ChatSettings {
    rtty_baud: Option<f64>,
    rtty_shift: Option<u32>,
    psk_mode: Option<String>,
    js8_speed: Option<u8>,
    cw_wpm: Option<u32>,
    cw_pitch: Option<f32>,
    cw_keyer: Option<String>,
    jtty_style: Option<String>,
    rtty_reverse: Option<bool>,
    cw_decoder: Option<String>,
}

fn set(json: &str, engine: &Arc<Mutex<Engine>>) -> Result<(), String> {
    let a: ChatSettings = serde_json::from_str(json).map_err(|e| format!("bad CHAT_SET args: {e}"))?;
    let mut eng = lock(engine);
    let mut s = eng.settings().clone();
    let ai_was = s.ai_cw_enabled;
    apply_to(&a, &mut s)?;
    let ai_now = s.ai_cw_enabled;
    eng.apply_settings(s);
    // The other CW decoder starts from here: the regular one has been copying in the background,
    // and its copy of what was already shown would come again.
    if ai_now != ai_was {
        eng.set_ai_cw_enabled(ai_now);
        eng.cw_clear();
        drop(eng);
        cursor().lock().unwrap_or_else(|e| e.into_inner()).stream.clear();
        eng = lock(engine);
    }
    if let Some(w) = a.cw_wpm {
        eng.set_cw_wpm(w.clamp(5, 50));
    }
    if let Some(i) = a.js8_speed {
        eng.js8_set_speed(i)?;
    }
    if let Some(p) = a.psk_mode.as_deref() {
        let kind = match p {
            "psk31" => tempo_core::psk::PskModeKind::Bpsk31,
            "qpsk31" => tempo_core::psk::PskModeKind::Qpsk31,
            other => return Err(format!("unknown PSK mode: {other}")),
        };
        eng.set_psk_mode(kind, false)?;
    }
    Ok(())
}

// The settings that live in Nexus's Settings, checked and written to `s`.
fn apply_to(a: &ChatSettings, s: &mut tempo_app::settings::Settings) -> Result<(), String> {
    if let Some(b) = a.rtty_baud {
        if !(b == 45.45 || b == 50.0 || b == 75.0) {
            return Err(format!("RTTY speed {b} is not 45.45, 50 or 75 baud"));
        }
        s.rtty_baud = b;
    }
    if let Some(sh) = a.rtty_shift {
        if !matches!(sh, 170 | 200 | 425 | 850) {
            return Err(format!("RTTY shift {sh} is not 170, 200, 425 or 850 Hz"));
        }
        s.rtty_shift_hz = sh;
    }
    if let Some(p) = a.cw_pitch {
        s.cw_pitch_hz = p.clamp(300.0, 1200.0);
    }
    if let Some(k) = a.cw_keyer.as_deref() {
        s.cw_keyer = match k {
            "cat" => CwKeyerBackend::Cat,
            "soundcard" => CwKeyerBackend::Soundcard,
            other => return Err(format!("unknown CW keyer: {other}")),
        };
    }
    if let Some(st) = a.jtty_style.as_deref() {
        s.jtty_message_style = match st {
            "contest" => JttyMessageStyle::Contest,
            "ft8" => JttyMessageStyle::Ft8,
            other => return Err(format!("unknown JTTY message style: {other}")),
        };
    }
    if let Some(r) = a.rtty_reverse {
        s.rtty_reverse = r;
    }
    // CW's decoder: Nexus's AI decoder (its default) or the classic one alone.
    if let Some(d) = a.cw_decoder.as_deref() {
        s.ai_cw_enabled = match d {
            "ai" => true,
            "classic" => false,
            other => return Err(format!("unknown CW decoder: {other}")),
        };
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    /// The tone box shows where the mode really is, and a contact logs where Nexus logs it.
    #[test]
    fn each_mode_tells_its_tone_and_its_logged_frequency() {
        let mut e = Engine::new("KB0UZT", "EN34", 0);
        e.rtty_net(1500.0).unwrap();
        let mark = 1500.0 - e.settings().rtty_shift_hz as f32 / 2.0;
        let (tone, off) = tones("rtty", &e);
        assert_eq!((tone, off.abs()), (1500.0, mark));
        e.psk_net(1200.0);
        assert_eq!(tones("psk", &e), (1200.0, 1200.0));
        e.set_jtty_tx(1300.0).and_then(|()| e.set_jtty_rx(1300.0, 20.0)).unwrap();
        assert_eq!(tones("jtty", &e), (1300.0, 1300.0));
        let mut s = e.settings().clone();
        s.cw_pitch_hz = 700.0;
        s.cw_keyer = CwKeyerBackend::Cat;
        s.dial_mhz = 14.030;
        e.apply_settings(s.clone());
        assert_eq!(tones("cw", &e), (700.0, 0.0), "the radio's keyer: the dial");
        s.cw_keyer = CwKeyerBackend::Soundcard;
        e.apply_settings(s.clone());
        assert_eq!(tones("cw", &e), (700.0, 700.0));
        s.dial_mhz = 7.030;
        e.apply_settings(s);
        assert_eq!(tones("cw", &e), (700.0, -700.0), "lower sideband below 10 MHz");
    }

    fn js8_frame(at_ms: u64, hz: f32, from: &str, text: &str, first: bool, last: bool) -> tempo_app::dto::Js8ActivityRow {
        tempo_app::dto::Js8ActivityRow {
            at_ms,
            speed: modes::Js8Speed::Normal,
            freq_hz: hz,
            snr_db: -12,
            dt_s: 0.3,
            from: from.into(),
            text: text.into(),
            directed_to_me: false,
            mine: false,
            complete: true,
            low_conf: false,
            flags: Some(tempo_app::dto::Js8RowFlags { first, last, assembled: false }),
        }
    }

    /// KF4CCG 2026-12-23, 40 m: a two-frame message between two other stations is read whole,
    /// header and all, not as "HEY GLEN"; the engine's reassembled row is not read again.
    #[test]
    fn js8_frames_join_into_one_whole_message() {
        let mut open = Vec::new();
        assert!(js8_join(&mut open, &js8_frame(1_000, 1771.0, "KD0RQU", "KD0RQU: KC7FAT ", true, false)).is_empty());
        // Another station's single-frame message elsewhere in the passband comes out on its own.
        let other = js8_join(&mut open, &js8_frame(1_000, 1014.0, "AC0WZ", "AC0WZ: WA4KBM GRID? ", true, true));
        assert_eq!(other.len(), 1);
        assert_eq!(other[0].text.trim_end(), "AC0WZ: WA4KBM GRID?");
        let done = js8_join(&mut open, &js8_frame(16_000, 1772.0, "", "HEY GLEN", false, true));
        assert_eq!(done.len(), 1);
        assert_eq!(done[0].text.trim_end(), "KD0RQU: KC7FAT HEY GLEN");
        assert_eq!(done[0].from, "KD0RQU");
        let mut assembled = js8_frame(16_000, 1771.0, "KD0RQU", "HEY GLEN", false, false);
        assembled.flags = Some(tempo_app::dto::Js8RowFlags { first: false, last: false, assembled: true });
        assert!(js8_join(&mut open, &assembled).is_empty());
        assert!(open.is_empty());
    }

    /// My own messages: an automatic reply is given once, whole; a typed one is not given again.
    #[test]
    fn a_js8_automatic_reply_is_given_once_and_a_typed_message_is_not() {
        let mine = |at, text: &str, first, last| {
            let mut r = js8_frame(at, 1500.0, "KB0UZT", text, first, last);
            r.mine = true;
            r
        };
        let mut typed = vec!["KB0UZT: W1ABC HELLO THERE".to_string()];
        let reply = "KB0UZT: W1ABC INFO RIG X6100";
        assert_eq!(js8_mine(&mut typed, &mine(1_000, reply, true, false)).as_deref(), Some(reply));
        assert_eq!(js8_mine(&mut typed, &mine(16_000, reply, false, true)), None);
        assert_eq!(js8_mine(&mut typed, &mine(31_000, "KB0UZT: W1ABC HELLO THERE", true, true)), None);
        assert!(typed.is_empty());
    }

    /// A message whose last frame never comes is still given, as it stands.
    #[test]
    fn a_js8_message_cut_short_is_given_after_a_wait() {
        let mut open = Vec::new();
        js8_join(&mut open, &js8_frame(1_000, 1508.0, "WA4KBM", "WA4KBM: @ALLCALL CQ CQ ", true, false));
        assert!(js8_stale(&mut open, 20_000).is_empty());
        let left = js8_stale(&mut open, 1_000 + JS8_OPEN_MS + 1);
        assert_eq!(left.len(), 1);
        assert_eq!(left[0].text.trim_end(), "WA4KBM: @ALLCALL CQ CQ");
    }

    #[test]
    fn new_text_is_only_what_arrived() {
        let p: Vec<char> = "CQ CQ DE".chars().collect();
        let n: Vec<char> = "CQ CQ DE W1AW".chars().collect();
        assert_eq!(new_from(&p, &n), p.len());
    }

    #[test]
    fn a_trimmed_transcript_still_finds_the_new_part() {
        // The engine dropped "CQ " from the front and added " K".
        let p: Vec<char> = "CQ DE W1AW".chars().collect();
        let n: Vec<char> = "DE W1AW K".chars().collect();
        let from = new_from(&p, &n);
        assert_eq!(n[from..].iter().collect::<String>(), " K");
    }

    #[test]
    fn a_cleared_transcript_is_all_new() {
        let p: Vec<char> = "OLD TEXT".chars().collect();
        let n: Vec<char> = "HI".chars().collect();
        assert_eq!(new_from(&p, &n), 0);
    }

    #[test]
    fn every_chat_mode_has_a_section() {
        for m in ["rtty", "psk", "qpsk", "jtty", "js8", "cw"] {
            assert!(section_for(m).is_some(), "{m}");
        }
        assert!(section_for("ft8").is_none());
    }

    /// The decoder changed in the CW window: the regular one has copied all along behind the AI
    /// decoder, and none of that comes again; what is sent after the change does.
    #[test]
    fn a_new_cw_decoder_starts_from_the_change() {
        let e = Arc::new(Mutex::new(Engine::new("KB0UZT", "EN34", 0)));
        lock(&e).set_operating_mode("cw", true);
        let send = |text: &str| {
            let mut audio = tempo_core::cw::morse_samples(text, 20, 600.0, 12_000);
            audio.extend(vec![0.0; 24_000]);
            for block in audio.chunks(1_200) {
                lock(&e).feed_rx_audio(block);
            }
        };
        set(r#"{"cwPitch":600,"cwDecoder":"ai"}"#, &e).unwrap();
        send("CQ CQ DE W1AW W1AW K");
        // The control: Nexus alone, turned over without a clear, gives the old copy.
        lock(&e).set_ai_cw_enabled(false);
        assert!(lock(&e).cw_decode().text.contains("W1AW"), "control: {:?}", lock(&e).cw_decode().text);
        lock(&e).set_ai_cw_enabled(true);
        set(r#"{"cwDecoder":"classic"}"#, &e).unwrap();
        assert_eq!(lock(&e).cw_decode().text.trim(), "");
        send("DE N0CALL N0CALL K");
        let text = lock(&e).cw_decode().text;
        assert!(text.contains("N0CALL") && !text.contains("W1AW"), "{text:?}");
        // The same settings again (Options OK) leave the copy alone.
        set(r#"{"cwDecoder":"classic"}"#, &e).unwrap();
        assert_eq!(lock(&e).cw_decode().text, text);
    }

    #[test]
    fn the_cw_decoder_and_rtty_reverse_are_set() {
        let mut s = tempo_app::settings::Settings::default();
        assert!(s.ai_cw_active(), "Nexus's default has the AI decoder on");
        let a: ChatSettings = serde_json::from_str(r#"{"cwDecoder":"classic","rttyReverse":true}"#).unwrap();
        apply_to(&a, &mut s).unwrap();
        assert!(!s.ai_cw_active());
        assert!(s.cw_decoder_active(), "the classic decoder still copies");
        assert!(s.rtty_reverse);
        let a: ChatSettings = serde_json::from_str(r#"{"cwDecoder":"ai"}"#).unwrap();
        apply_to(&a, &mut s).unwrap();
        assert!(s.ai_cw_active());
        let a: ChatSettings = serde_json::from_str(r#"{"cwDecoder":"both"}"#).unwrap();
        assert!(apply_to(&a, &mut s).is_err());
    }
}
