//! The antenna of Jimmy's active profile (2026-12-10), held the way a Nexus station profile holds
//! it: the description as typed (logged as `MY_ANTENNA`), the antenna type when one is chosen, and
//! -- Jimmy has no rotator setup -- whether a beam can be turned. The gain is Nexus's own
//! `Settings.ant_tx_gain_dbi`, set by the same command.
//!
//! Jimmy is not given a Nexus station profile: Nexus's profile also carries power, park, grid and
//! a LoTW location that Jimmy keeps elsewhere. So the two Nexus rules that read a profile's
//! antenna are applied here, word for word:
//! - the Open Spotting Network's station details (`tempo_app::osn::StationFacts`): [`facts`];
//! - the log funnel (`Engine::stamp_station_profile`): [`stamp`] puts the description on a new
//!   contact as `MY_ANTENNA`, unless the contact carries its own, and only on a contact made in
//!   the last three hours (`STATION_FIELDS_MAX_AGE_SECS`), so a hand-entered old contact is not
//!   given today's antenna.

use std::sync::Mutex;

use serde::Deserialize;
use tempo_app::osn::{StationFacts, ANTENNA_KINDS};
use tempo_core::logbook::{fill_extra, QsoRecord};

/// Nexus's `STATION_FIELDS_MAX_AGE_SECS` (engine.rs: `SPACE_WEATHER_MAX_AGE_SECS`, 3 hours).
const STATION_FIELDS_MAX_AGE_SECS: u64 = 3 * 3600;

/// SET_STATION_ANTENNA's JSON. Every field optional: absent is "not set".
#[derive(Debug, Clone, Default, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Antenna {
    pub antenna: String,
    pub kind: String,
    pub rotatable: bool,
    pub gain_dbi: f64,
}

impl Antenna {
    /// As Nexus keeps a profile's antenna (`StationProfile::normalized`): trimmed, the type in
    /// lower case and one of the seven the network takes, else not chosen; a gain outside what
    /// can be meant is not set.
    pub fn normalized(mut self) -> Self {
        self.antenna = self.antenna.trim().to_string();
        let kind = self.kind.trim().to_ascii_lowercase();
        self.kind = if ANTENNA_KINDS.contains(&kind.as_str()) { kind } else { String::new() };
        if !self.gain_dbi.is_finite() || !(-30.0..=40.0).contains(&self.gain_dbi) {
            self.gain_dbi = 0.0;
        }
        self
    }
}

static ANTENNA: Mutex<Option<Antenna>> = Mutex::new(None);

pub fn set(a: Antenna) {
    *ANTENNA.lock().unwrap_or_else(|e| e.into_inner()) = Some(a);
}

fn current() -> Antenna {
    ANTENNA.lock().unwrap_or_else(|e| e.into_inner()).clone().unwrap_or_default()
}

/// Nexus's station facts with the profile's antenna in them, as `StationFacts::from_settings`
/// reads a Nexus profile (the gain is already Settings' own).
pub fn facts(s: &tempo_app::settings::Settings) -> StationFacts {
    let a = current();
    let mut f = StationFacts::from_settings(s);
    f.antenna = a.antenna.clone();
    f.antenna_kind = ANTENNA_KINDS.iter().copied().find(|k| *k == a.kind);
    f.rotator = a.rotatable;
    f
}

/// The log funnel's antenna stamp (see the module header).
pub fn stamp(rec: &mut QsoRecord, now_unix: u64) {
    stamp_with(&current(), rec, now_unix);
}

fn stamp_with(a: &Antenna, rec: &mut QsoRecord, now_unix: u64) {
    if a.antenna.is_empty() || now_unix.saturating_sub(rec.when_unix) > STATION_FIELDS_MAX_AGE_SECS {
        return;
    }
    fill_extra(rec, "MY_ANTENNA", a.antenna.clone());
}

#[cfg(test)]
mod tests {
    use super::*;

    fn rec(when: u64) -> QsoRecord {
        let q: tempo_app::dto::LoggedQso = serde_json::from_value(serde_json::json!({
            "call": "K1ABC", "grid": "FN31", "band": "20m", "freqMhz": 14.075, "mode": "FT8",
            "rstSent": "-10", "rstRcvd": "-12", "whenUnix": when, "timeKnown": true, "confirmed": false,
        }))
        .expect("a LoggedQso");
        QsoRecord::from(q)
    }
    fn my_antenna(r: &QsoRecord) -> Option<&str> {
        r.extra.iter().find(|(k, _)| k == "MY_ANTENNA").map(|(_, v)| v.as_str())
    }

    #[test]
    fn normalized_keeps_only_what_the_network_takes() {
        let a = Antenna { antenna: "  EFHW at 30 ft ".into(), kind: " Yagi ".into(), rotatable: true, gain_dbi: 7.5 }.normalized();
        assert_eq!((a.antenna.as_str(), a.kind.as_str(), a.gain_dbi), ("EFHW at 30 ft", "yagi", 7.5));
        assert_eq!(Antenna { kind: "rhombic".into(), ..Default::default() }.normalized().kind, "");
        assert_eq!(Antenna { gain_dbi: 99.0, ..Default::default() }.normalized().gain_dbi, 0.0);
    }

    #[test]
    fn a_new_contact_gets_the_antenna_an_old_or_its_own_keeps_its_own() {
        let a = Antenna { antenna: "Hex beam".into(), ..Default::default() };
        let mut new = rec(10_000);
        stamp_with(&a, &mut new, 10_060);
        assert_eq!(my_antenna(&new), Some("Hex beam"));

        let mut old = rec(10_000);
        stamp_with(&a, &mut old, 10_000 + STATION_FIELDS_MAX_AGE_SECS + 1);
        assert_eq!(my_antenna(&old), None, "a contact typed in later is not given today's antenna");

        let mut own = rec(10_000);
        own.extra.push(("MY_ANTENNA".into(), "Dipole".into()));
        stamp_with(&a, &mut own, 10_060);
        assert_eq!(my_antenna(&own), Some("Dipole"));

        let mut none = rec(10_000);
        stamp_with(&Antenna::default(), &mut none, 10_060);
        assert_eq!(my_antenna(&none), None);
    }

    #[test]
    fn the_station_details_carry_the_antenna_as_nexus_sends_it() {
        let mut s = tempo_app::settings::Settings::default();
        s.mycall = "W9XYZ".into();
        s.mygrid = "EN52".into();
        s.station_power_w = Some(100.0);
        s.ant_tx_gain_dbi = 7.5;
        set(Antenna { antenna: "3-el Yagi at 15 m".into(), kind: String::new(), rotatable: true, gain_dbi: 7.5 });
        let body = tempo_app::osn::station_body(&s.mycall, &s.mygrid, "jimmynext/2", &facts(&s)).unwrap();
        let v: serde_json::Value = serde_json::from_str(&body).unwrap();
        assert_eq!(v["antenna"]["kind"], "yagi", "read from the words");
        assert_eq!(v["antenna"]["note"], "3-el Yagi at 15 m");
        assert_eq!(v["antenna"]["direction"], "rotatable");
        assert_eq!(v["antenna"]["gainDbi"], 7.5);
        assert_eq!(v["powerW"], 100.0);
        set(Antenna::default());
    }
}
