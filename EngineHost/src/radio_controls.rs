//! SET_RADIO (2026-12-29): Jimmy's Radio window (Ctrl+R). One change to one radio setting, handed
//! to the same Engine setter Nexus's own screen calls (src-tauri/src/lib.rs: set_rf_gain,
//! set_rig_func, set_split and so on). Nothing here talks to Hamlib or to the radio: Nexus's radio
//! loop writes the change, refuses what it refuses, and reads the radio back into the SNAPSHOT.

use std::sync::{Arc, Mutex};
use tempo_app::engine::Engine;

#[derive(serde::Deserialize)]
struct SetRadio {
    item: String,
    number: Option<f64>,
    on: Option<bool>,
    text: Option<String>,
}

pub fn set_radio(json: &str, engine: &Arc<Mutex<Engine>>) -> Result<(), String> {
    let a: SetRadio = serde_json::from_str(json).map_err(|e| format!("bad SET_RADIO args: {e}"))?;
    apply(&a, &mut engine.lock().unwrap_or_else(|e| e.into_inner()))
}

// A level the engine takes as 0.0 to 1.0. Out of range is refused, never clamped into full scale.
fn fraction(a: &SetRadio) -> Result<f32, String> {
    match a.number {
        Some(n) if n.is_finite() && (0.0..=1.0).contains(&n) => Ok(n as f32),
        _ => Err(format!("{} needs a level from 0 to 100 percent", a.item)),
    }
}

fn whole(a: &SetRadio, min: f64, max: f64) -> Result<i32, String> {
    match a.number {
        Some(n) if n.is_finite() && n >= min && n <= max => Ok(n.round() as i32),
        _ => Err(format!("{} needs a number from {min} to {max}", a.item)),
    }
}

fn switch(a: &SetRadio) -> Result<bool, String> {
    a.on.ok_or_else(|| format!("{} needs on or off", a.item))
}

fn apply(a: &SetRadio, eng: &mut Engine) -> Result<(), String> {
    match a.item.as_str() {
        "rfPower" => eng.set_rf_power(fraction(a)?),
        "micGain" => eng.set_mic_gain(fraction(a)?),
        "afGain" => eng.set_af_gain(fraction(a)?),
        "rfGain" => eng.set_rf_gain(fraction(a)?),
        "squelch" => eng.set_squelch(fraction(a)?),
        "nrLevel" => eng.set_nr_level(fraction(a)?),
        "compLevel" => eng.set_comp_level(fraction(a)?),
        "monitorGain" => eng.set_monitor_gain(fraction(a)?),
        "notchFreqHz" => eng.set_notch_freq_hz(whole(a, 300.0, 3400.0)? as f32),
        "filterWidthHz" => eng.request_filter_width(whole(a, 50.0, 20_000.0)? as u32),
        "ritHz" => eng.request_rit(whole(a, -9999.0, 9999.0)?),
        "xitHz" => {
            if !eng.xit_supported() {
                return Err("This radio has no XIT".to_string());
            }
            eng.request_xit(whole(a, -9999.0, 9999.0)?)
        }
        "ifShiftHz" => {
            if !eng.request_if_shift(whole(a, -9999.0, 9999.0)?) {
                return Err("The radio did not take that IF shift".to_string());
            }
        }
        "contour" => {
            if !eng.request_contour_on(switch(a)?) {
                return Err("The contour cannot be changed now".to_string());
            }
        }
        "contourFreqHz" => {
            if !eng.request_contour_freq(whole(a, 0.0, 20_000.0)?) {
                return Err("The contour cannot be changed now".to_string());
            }
        }
        "contourLevelDb" => {
            if !eng.request_contour_level(whole(a, -100.0, 100.0)?) {
                return Err("The contour cannot be changed now".to_string());
            }
        }
        "attDb" => {
            let db = whole(a, 0.0, 255.0)? as u8;
            if !eng.set_att_db(db) {
                return Err(format!("This radio has no {db} dB attenuator step"));
            }
        }
        "preampDb" => {
            let db = whole(a, 0.0, 255.0)? as u8;
            if !eng.set_preamp_db(db) {
                return Err(format!("This radio has no {db} dB preamp step"));
            }
        }
        "agc" => {
            let speed = a.text.as_deref().unwrap_or_default();
            if !Engine::AGC_SPEEDS.contains(&speed) {
                return Err(format!("unknown AGC speed: {speed}"));
            }
            eng.set_agc(speed)
        }
        "txBw" => eng.set_tx_bw(a.text.as_deref().unwrap_or_default())?,
        "vfo" => match a.text.as_deref() {
            Some("A") => eng.request_vfo(false),
            Some("B") => eng.request_vfo(true),
            _ => return Err("vfo needs A or B".to_string()),
        },
        // On the FT screens Nexus owns the split (Split Operation), so the operator's own split
        // is for the other modes; turning one off is never refused.
        "split" => {
            if a.number.is_some() && eng.settings().operating_mode == tempo_app::settings::OperatingMode::Digital {
                return Err("In this mode split is set by Split Operation in Options, Radio".to_string());
            }
            if a.number.is_some_and(|m| !m.is_finite() || m <= 0.0) {
                return Err("split needs a frequency in MHz".to_string());
            }
            eng.request_operator_split(a.number)?
        }
        // Out of line only. Putting the tuner in line starts a tune-up, which transmits: that is
        // ATU_START, with its own checks.
        "tunerOut" => eng.atu_bypass()?,
        "nb" | "nr" | "notch" | "manualNotch" | "comp" | "vox" | "monitor" => {
            eng.request_rig_func(&a.item, switch(a)?)
        }
        other => return Err(format!("unknown radio setting: {other}")),
    }
    Ok(())
}

/// SET_HAMLIB / GET_HAMLIB (2026-12-29): the Radio window as the radio's control center. What the
/// operator picks there goes to the radio as it is, in whatever section Nexus is: the mode, the
/// frequency, the filter width, and every setting Hamlib offers that Nexus has no control for. It
/// goes through the rigctld Nexus already runs (as ATU_START does), never a second connection to
/// the radio. To Nexus it is a change made at the radio, which it lets stand until its own next
/// move sets the frequency and mode again.
#[derive(serde::Deserialize)]
struct HamlibArg {
    kind: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    value: String,
}

// Hamlib's settings that key the transmitter, or that Nexus's own link depends on.
const NEVER_SET: [&str; 6] = ["TUNER", "TBURST", "SEND_MORSE", "SEND_VOICE_MEM", "TRANSCEIVE", "SATMODE"];

fn hamlib_name(name: &str) -> Result<&str, String> {
    if name.is_empty() || !name.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'-') {
        return Err("bad setting name".into());
    }
    Ok(name)
}

fn hamlib_number(value: &str) -> Result<f64, String> {
    value.trim().parse::<f64>().ok().filter(|n| n.is_finite()).ok_or_else(|| "needs a number".to_string())
}

// The rigctld line for a level, function or parameter; `set` false reads it.
fn hamlib_line(a: &HamlibArg, set: bool) -> Result<String, String> {
    let name = hamlib_name(&a.name)?;
    let verb = match a.kind.as_str() {
        "level" => 'l',
        "func" => 'u',
        "parm" => 'p',
        other => return Err(format!("unknown kind of setting: {other}")),
    };
    if !set {
        return Ok(format!("{verb} {name}"));
    }
    if NEVER_SET.contains(&name) {
        return Err("that one is not set from here".into());
    }
    let n = hamlib_number(&a.value)?;
    Ok(format!("{} {name} {n}", verb.to_ascii_uppercase()))
}

// The port of Nexus's rigctld, and never while the transmitter is on.
fn hamlib_port(engine: &Arc<Mutex<Engine>>) -> Result<u16, String> {
    let e = engine.lock().unwrap_or_else(|e| e.into_inner());
    if e.on_air() || e.tuning() {
        return Err("Still transmitting, stop first".into());
    }
    Ok(e.settings().rigctld_port)
}

/// Runs `f` with Hamlib's memory of the radio off, so a mode is sent even where Hamlib believes the
/// radio is in it already: a radio with a mode for each part of a band changes it by itself.
fn unremembered<T>(port: u16, f: impl FnOnce() -> T) -> T {
    let before = crate::rigctld_line(port, "\\get_cache").and_then(|v| v.trim().parse::<u32>().ok()).unwrap_or(500);
    let _ = crate::rigctld_line(port, "\\set_cache 0");
    let out = f();
    let _ = crate::rigctld_line(port, &format!("\\set_cache {before}"));
    out
}

const REFUSED: &str = "the radio did not take it";

pub fn set_hamlib(json: &str, engine: &Arc<Mutex<Engine>>) -> Result<(), String> {
    let a: HamlibArg = serde_json::from_str(json).map_err(|e| format!("bad SET_HAMLIB args: {e}"))?;
    let rig = |port: u16| tempo_audio::rig::Rig::rigctld(&format!("127.0.0.1:{port}"));
    match a.kind.as_str() {
        "mode" => {
            let mode = hamlib_name(&a.value)?;
            // -1: the radio keeps the filter it has for that mode.
            let port = hamlib_port(engine)?;
            unremembered(port, || rig(port).set_mode(mode, -1)).map_err(|_| REFUSED.to_string())
        }
        "width" => {
            let hz = hamlib_number(&a.value)?.clamp(50.0, 20_000.0) as i32;
            let mut rig = rig(hamlib_port(engine)?);
            let mode = rig.read_mode().ok_or("No answer from the radio")?;
            rig.set_mode(&mode, hz).map_err(|_| REFUSED.to_string())
        }
        "freq" => {
            let hz = hamlib_number(&a.value)?;
            if !(10_000.0..=3e9).contains(&hz) {
                return Err("not a frequency".into());
            }
            let port = hamlib_port(engine)?;
            let mut rig = rig(port);
            let mode = rig.read_mode();
            rig.set_freq(hz.round() as u64).map_err(|_| REFUSED.to_string())?;
            // A radio with a mode for each part of a band may have brought another one back: the
            // mode it was in goes again.
            if let Some(mode) = mode {
                std::thread::sleep(DIAL_FIRST_WAIT);
                hamlib_port(engine)?;
                unremembered(port, || {
                    if rig.read_mode().is_some_and(|now| now != mode) {
                        let _ = rig.set_mode(&mode, -1);
                    }
                });
            }
            Ok(())
        }
        _ => {
            let line = hamlib_line(&a, true)?;
            match crate::rigctld_line(hamlib_port(engine)?, &line).as_deref() {
                Some("RPRT 0") => Ok(()),
                Some(_) => Err(REFUSED.into()),
                None => Err("No answer from the radio".into()),
            }
        }
    }
}

pub fn get_hamlib(json: &str, engine: &Arc<Mutex<Engine>>) -> Result<String, String> {
    let a: HamlibArg = serde_json::from_str(json).map_err(|e| format!("bad GET_HAMLIB args: {e}"))?;
    let line = hamlib_line(&a, false)?;
    match crate::rigctld_line(hamlib_port(engine)?, &line) {
        Some(v) if !v.is_empty() && !v.starts_with("RPRT") => Ok(v),
        Some(_) => Err("not read from this radio".into()),
        None => Err("No answer from the radio".into()),
    }
}

/// MOVE_DIAL_FIRST waits this long between the dial and the mode. The X6100 brings back the mode it
/// kept for that part of the band when the dial arrives; a mode sent after that stays.
pub const DIAL_FIRST_WAIT: std::time::Duration = std::time::Duration::from_millis(400);

/// RESEND_MODE (2026-12-29): Nexus sends its section's mode to the radio once more, the dial and
/// everything else left alone. For a radio that keeps a mode for each part of a band (the X6100's
/// 40 m and 20 m): Nexus sends the mode, then the dial, and the new part brings its own mode back.
/// Clearing Phone's sideband pick, which no other section reads, is Nexus's own way to ask for it.
pub fn resend_mode(engine: &Arc<Mutex<Engine>>) -> Result<(), String> {
    let mut eng = engine.lock().unwrap_or_else(|e| e.into_inner());
    if eng.on_air() {
        return Err("transmitting".into());
    }
    if eng.settings().operating_mode == tempo_app::settings::OperatingMode::Phone {
        return Err("not in Phone".into());
    }
    eng.request_sideband_override(None);
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn arg(json: &str) -> SetRadio {
        serde_json::from_str(json).unwrap()
    }

    #[test]
    fn hamlib_settings_are_one_checked_line_and_never_key() {
        let a = |j: &str| serde_json::from_str::<HamlibArg>(j).unwrap();
        assert_eq!(hamlib_line(&a(r#"{"kind":"level","name":"KEYSPD","value":"20"}"#), true).unwrap(), "L KEYSPD 20");
        assert_eq!(hamlib_line(&a(r#"{"kind":"func","name":"NB2"}"#), false).unwrap(), "u NB2");
        assert_eq!(hamlib_line(&a(r#"{"kind":"parm","name":"BEEP","value":"1"}"#), true).unwrap(), "P BEEP 1");
        for bad in [
            r#"{"kind":"level","name":"KEYSPD\nT 1","value":"1"}"#,
            r#"{"kind":"level","name":"KEYSPD","value":"1 T 1"}"#,
            r#"{"kind":"func","name":"TUNER","value":"1"}"#,
            r#"{"kind":"func","name":"SEND_MORSE","value":"1"}"#,
            r#"{"kind":"ptt","name":"X","value":"1"}"#,
        ] {
            assert!(hamlib_line(&a(bad), true).is_err(), "{bad}");
        }
    }

    #[test]
    fn levels_out_of_range_are_refused_not_clamped() {
        assert_eq!(fraction(&arg(r#"{"item":"rfPower","number":0.5}"#)), Ok(0.5));
        assert!(fraction(&arg(r#"{"item":"rfPower","number":50}"#)).is_err());
        assert!(fraction(&arg(r#"{"item":"rfPower","number":-0.1}"#)).is_err());
        assert!(fraction(&arg(r#"{"item":"rfPower"}"#)).is_err());
        assert!(whole(&arg(r#"{"item":"ritHz","number":20000}"#), -9999.0, 9999.0).is_err());
        assert_eq!(whole(&arg(r#"{"item":"ritHz","number":-120}"#), -9999.0, 9999.0), Ok(-120));
        assert!(switch(&arg(r#"{"item":"nb"}"#)).is_err());
    }

    #[test]
    fn the_mode_goes_again_with_nothing_else_changed() {
        let eng = Arc::new(Mutex::new(Engine::new("KB0UZT", "EN34", 0)));
        let before = {
            let mut e = eng.lock().unwrap();
            e.set_operating_mode("cw", true);
            e.take_immediate_retune();
            (e.settings().dial_mhz, e.rig_mode_effective())
        };
        resend_mode(&eng).unwrap();
        let mut e = eng.lock().unwrap();
        assert!(e.take_immediate_retune(), "the radio loop is asked to send the mode");
        assert_eq!((e.settings().dial_mhz, e.rig_mode_effective()), before);
        assert_eq!(before.1, "CW");
    }

    #[test]
    fn every_setting_reaches_nexus_own_setter() {
        let mut eng = Engine::new("KB0UZT", "EN34", 0);
        for (json, read) in [
            (r#"{"item":"rfPower","number":0.5}"#, "rfPower"),
            (r#"{"item":"rfGain","number":0.5}"#, "rfGain"),
            (r#"{"item":"afGain","number":0.5}"#, "afGain"),
            (r#"{"item":"squelch","number":0.5}"#, "squelch"),
        ] {
            apply(&arg(json), &mut eng).unwrap();
            let snap = serde_json::to_value(eng.snapshot()).unwrap();
            assert_eq!(snap["radio"][read], 0.5, "{read}");
        }
        for f in ["nb", "nr", "notch", "manualNotch", "comp", "vox", "monitor"] {
            apply(&arg(&format!(r#"{{"item":"{f}","on":true}}"#)), &mut eng).unwrap();
            let snap = serde_json::to_value(eng.snapshot()).unwrap();
            assert_eq!(snap["radio"][f], true, "{f}");
        }
        apply(&arg(r#"{"item":"vfo","text":"B"}"#), &mut eng).unwrap();
        apply(&arg(r#"{"item":"ritHz","number":120}"#), &mut eng).unwrap();
        apply(&arg(r#"{"item":"filterWidthHz","number":2400}"#), &mut eng).unwrap();
        let snap = serde_json::to_value(eng.snapshot()).unwrap();
        assert_eq!(snap["radio"]["ritHz"], 120);
        assert_eq!(snap["radio"]["filterWidthHz"], 2400);
        // What this radio never declared is refused, and a bad name changes nothing.
        assert!(apply(&arg(r#"{"item":"attDb","number":12}"#), &mut eng).is_err());
        assert!(apply(&arg(r#"{"item":"tunerOut"}"#), &mut eng).is_err());
        assert!(apply(&arg(r#"{"item":"agc","text":"warp"}"#), &mut eng).is_err());
        assert!(apply(&arg(r#"{"item":"nonsense","on":true}"#), &mut eng).is_err());
    }
}
