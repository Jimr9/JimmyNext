//! Nexus-backed facts beyond the FT8/FT4 engine itself (release-candidate pass: "use Nexus for
//! what it already does well"). Two shapes, deliberately kept separate:
//!
//!   - **Background-cached, no credentials**: POTA/SOTA activator spots and space weather.
//!     Fetched periodically on a dedicated thread from Nexus's own public-feed transports
//!     (`propagation::live::{pota,swpc}` -- reused as-is, never reimplemented), cached, served
//!     instantly from memory on request. Jimmy Next polls like it polls SNAPSHOT.
//!
//!   - **On-demand, credential-bearing**: eQSL upload/download and HamQTH lookup. Jimmy Next
//!     owns credential storage (DPAPI-encrypted, same as every other logbook service) and sends
//!     them with each request; EngineHost never stores or logs them, and hands them straight to
//!     Nexus's own transports (`propagation::live::{eqsl,hamqth}` / `tempo_core::{eqsl,hamqth}`)
//!     which already carry the redacted-error/HTTPS-only/no-redirect discipline these two
//!     password-bearing services need. These can take up to ~60s (eQSL builds the file
//!     server-side) -- see run_control_server's own comment on why they must never run on its
//!     single-threaded accept loop.
//!
//! Ownership stays clean: this module is plumbing only. Jimmy Next decides what a spot means
//! (needed for which award, worth a notification), owns local logbook reconciliation for eQSL
//! downloads, and owns enable/disable policy for all of it.

use std::sync::atomic::{AtomicI64, Ordering};
use std::sync::{Arc, RwLock};
use std::time::{Duration, Instant};

use propagation::geo::{haversine_km, maidenhead_to_latlon};
use propagation::kc2g::parse_kc2g_stations;
use propagation::live::{contests, dxped, eqsl, hamqth, lotw, pota, qrz, solar_wind, swpc, swpc_scales};
use propagation::model::{r_scale, SpaceWx};
use propagation::pota::OtaSpot;
use propagation::{representative_muf, DailySolarIndices, NoaaScalesView, SolarWind};

/// How often to refresh POTA/SOTA spots. Both feeds are meant for "who's on right now" --
/// frequent enough to be useful for chasing, not so frequent it hammers a free public API.
const SPOT_REFRESH: Duration = Duration::from_secs(90);
/// Space weather changes on the order of hours, not minutes -- SFI/Kp are reported hourly by
/// NOAA SWPC. No value in polling faster than this.
const SPACE_WX_REFRESH: Duration = Duration::from_secs(600);
/// NOAA's daily solar indices change once a day; every three hours is plenty (2026-10-04).
const SOLAR_HISTORY_REFRESH: Duration = Duration::from_secs(3 * 3600);
/// Today's sunspot count so far, read hourly as Nexus desktop reads it (Nexus 1.25, kd9taw/Nexus#523):
/// Nexus's own fetch (`swpc::fetch_observed_ssn`) and its rule (`propagation::ssn_today`) -- only a
/// count dated TODAY (UTC) is kept; a fetch that fails keeps the last one. Was Jimmy's own feed and
/// parser until 1.25 (2026-11-15 .. 2026-11-22).
const OBSERVED_SSN_REFRESH: Duration = Duration::from_secs(3600);
/// GOES X-ray, on its own (operator, 2026-10-08): a flare's radio blackout reaches the operator
/// within about a minute instead of waiting up to ten for the SFI/Kp refresh above -- Nexus's own
/// 60-second "fast lane" (propagation::live::swpc::fetch_xray_trace), one small request.
const XRAY_REFRESH: Duration = Duration::from_secs(60);
/// KC2G's ionosonde network (operator, 2026-10-08): measured MUF/foF2 per station. Most
/// stations report every 5-15 minutes; reading the whole list every ten is plenty.
const KC2G_STATIONS_URL: &str = "https://prop.kc2g.com/api/stations.json";
const IONOSONDE_REFRESH: Duration = Duration::from_secs(600);
/// DXpedition calendars (NG3K, with Club Log's on-air list), 2026-10-08: Nexus's own fetch
/// keeps them 30 minutes and serves its last good list through an outage; asking every 30.
const DXPEDITION_REFRESH: Duration = Duration::from_secs(1800);
/// DSCOVR solar wind updates by the minute; every five minutes keeps Bz current without
/// hammering SWPC (2026-10-04).
const SOLAR_WIND_REFRESH: Duration = Duration::from_secs(300);
/// GOES integral protons (2026-11-09), for Nexus's own S1+ proton-event rule (pathnow::space_now):
/// NOAA's own threshold is judged on a sample under 30 minutes old, so every ten is plenty.
const PROTONS_REFRESH: Duration = Duration::from_secs(600);
/// NOAA's geomagnetic storm watches (alerts.json, 2026-11-09): issued a day or more ahead.
const STORM_WATCH_REFRESH: Duration = Duration::from_secs(15 * 60);
/// NOAA's three-hourly Kp series (2026-11-09), for "measured" vs "estimated" Kp.
const KP_SERIES_REFRESH: Duration = Duration::from_secs(15 * 60);
/// Nexus 1.23's rule for the Kp it shows: NOAA's measured three-hour Kp while its period ended
/// within the last three hours, otherwise the one-minute estimate.
const KP_MEASURED_FRESH_SECS: i64 = 3 * 3600;

/// The contest calendar as last read: the last good list is kept through a failed refresh, with
/// when it was read and why the newest try failed, so Jimmy can say the list is old.
#[derive(Default)]
struct CachedContests {
    events: Vec<contests::ContestEvent>,
    fetched_unix: Option<i64>,
    tried_unix: Option<i64>,
    error: Option<String>,
}
/// NOAA's R/S/G scales update on roughly the same cadence as the raw SFI/Kp/X-ray feed above --
/// no value polling faster.
const NOAA_SCALES_REFRESH: Duration = Duration::from_secs(600);
/// SOTAwatch's `/spots/<n>/all` returns the last N by count, not by recency (see OtaSpot's own
/// doc comment) -- ask for enough that a quiet day doesn't starve the feed, matching Nexus's
/// own default expectation.
const SOTA_SPOT_COUNT: u32 = 50;
/// The WA7BNM contest calendar, read by Nexus's own adapter (propagation::live::contests) from
/// the same feed its Contests pane uses, refreshed as lazily as that pane does (every 15 min).
const CONTEST_CALENDAR_URL: &str = "https://www.contestcalendar.com/calendar.rss";
const CONTEST_CALENDAR_REFRESH: Duration = Duration::from_secs(15 * 60);

pub struct SharedCache {
    spots: RwLock<CachedSpots>,
    // POTA park -> its POTA directory location ("US-ID", or "US-ID,US-WY" for a park in two),
    // looked up once per park with Nexus's own propagation::live::pota::fetch_park -- a park does
    // not move. "" = the directory knows no such park (not asked again). Jimmy logs an
    // activator's STATE from it (laptop 2026-09-29: AF0EC, activating in Idaho, logged as MO,
    // his mailing address).
    park_locations: RwLock<std::collections::HashMap<String, String>>,
    space_wx: RwLock<CachedSpaceWx>,
    scales: RwLock<CachedScales>,
    // Daily solar history and solar wind (operator, 2026-10-04) -- Nexus's own fetchers and
    // parsers (propagation::live::swpc::fetch_daily_solar_indices, live::solar_wind). Kept on
    // error like every cache here: a failed fetch leaves the last good copy, with its own dates.
    solar_history: RwLock<Cached<DailySolarIndices>>,
    /// The newest dated entry of NOAA's observed sunspot numbers: (00:00 UT of its day, count).
    observed_ssn: RwLock<Cached<Option<propagation::SsnToday>>>,
    solar_wind: RwLock<Cached<SolarWind>>,
    // The fast-lane X-ray flux (W/m², GOES long band), its own age and error -- separate from
    // space_wx's, so the other readings keep their own ages.
    xray: RwLock<Cached<f32>>,
    // The same fast-lane reading with its own sample time, for Nexus's flare footprint.
    xray_sample: RwLock<Option<propagation::pathnow::XraySample>>,
    protons: RwLock<Cached<propagation::live::protons::ProtonFlux>>,
    // Ok(None) is a real answer: no watch in force.
    storm_watch: RwLock<Cached<Option<propagation::arrival::Watch>>>,
    kp_series: RwLock<Cached<propagation::kpforecast::KpForecast>>,
    ionosondes: RwLock<Cached<Vec<Ionosonde>>>,
    dxpeditions: RwLock<Cached<Vec<propagation::dxped::DxpeditionPlan>>>,
    contests: RwLock<CachedContests>,
    // Resolved once at construction (mirrors LiveFeedsCache's own me_latlon derivation in
    // live_feeds.rs) for the representative-MUF calculation below -- None when the grid doesn't
    // parse, in which case mufNow is simply omitted rather than guessed.
    me_latlon: Option<(f64, f64)>,
    // Where each poll's MEASURED readings go for the space weather on each logged contact
    // (Nexus's Engine::note_space_weather; Settings::log_space_weather). Set once by main.
    log_wx_sink: RwLock<Option<LogWxSink>>,
}

/// The readings one SWPC poll measured, each with its own time, for a logged contact: Kp, every
/// UT day's daily A, and the solar flux -- (value, unix secs) -- then when the poll was made.
pub type LogWxSink = Box<dyn Fn(Option<(f32, u64)>, Vec<(f32, u64)>, Option<(f32, u64)>, u64) + Send + Sync>;

/// Nexus desktop's own `space_wx_for_log` (src-tauri, not a library function): only what SWPC
/// answered, each on its own with its stamp -- never a stand-in a failed product left behind.
fn space_wx_for_log(r: &swpc::SwpcReading) -> (Option<(f32, u64)>, Vec<(f32, u64)>, Option<(f32, u64)>) {
    let at = |t: i64| t.max(0) as u64;
    (
        r.stamps.kp_at.map(|t| (r.wx.kp, at(t))),
        r.a_by_day.iter().map(|s| (s.value, at(s.at))).collect(),
        r.stamps.sfi_at.map(|t| (r.wx.sfi, at(t))),
    )
}

#[derive(Default)]
struct CachedSpots {
    spots: Vec<OtaSpot>,
    last_ok: Option<Instant>,
    last_error: Option<String>,
}

struct Cached<T> {
    value: Option<T>,
    last_ok: Option<Instant>,
    last_error: Option<String>,
}

impl<T> Default for Cached<T> {
    fn default() -> Self {
        Self { value: None, last_ok: None, last_error: None }
    }
}

#[derive(Default)]
struct CachedSpaceWx {
    value: Option<SpaceWx>,
    last_ok: Option<Instant>,
    last_error: Option<String>,
    /// When the value's numbers were measured, from Nexus's own SpaceWxStamps (2026-11-13): the
    /// solar flux reading's time, and 00:00 UT of the day the daily A belongs to (None = NOAA's
    /// daily A did not answer, so `value.a_index` is Nexus's stand-in, not a reading).
    sfi_at: Option<i64>,
    a_day: Option<i64>,
    /// Nexus's own estimate of the A index right now, from the current 1-minute Kp
    /// (SwpcReading::ap_now) -- the daily A above is for the last COMPLETE UT day.
    ap_now: Option<f32>,
}

#[derive(Default)]
struct CachedScales {
    value: Option<NoaaScalesView>,
    last_ok: Option<Instant>,
    last_error: Option<String>,
}

impl SharedCache {
    pub fn new(mygrid: &str) -> Arc<Self> {
        Arc::new(Self {
            spots: RwLock::new(CachedSpots::default()),
            park_locations: RwLock::new(std::collections::HashMap::new()),
            space_wx: RwLock::new(CachedSpaceWx::default()),
            scales: RwLock::new(CachedScales::default()),
            solar_history: RwLock::new(Cached::default()),
            observed_ssn: RwLock::new(Cached::default()),
            solar_wind: RwLock::new(Cached::default()),
            xray: RwLock::new(Cached::default()),
            xray_sample: RwLock::new(None),
            protons: RwLock::new(Cached::default()),
            storm_watch: RwLock::new(Cached::default()),
            kp_series: RwLock::new(Cached::default()),
            ionosondes: RwLock::new(Cached::default()),
            dxpeditions: RwLock::new(Cached::default()),
            contests: RwLock::new(CachedContests::default()),
            me_latlon: maidenhead_to_latlon(mygrid.trim()),
            log_wx_sink: RwLock::new(None),
        })
    }

    /// Where each space-weather poll's measured readings go (see `log_wx_sink`).
    pub fn set_log_wx_sink(&self, sink: LogWxSink) {
        *self.log_wx_sink.write().unwrap_or_else(|e| e.into_inner()) = Some(sink);
    }

    /// Starts the background refresh loop on a dedicated thread. Never panics the process on a
    /// fetch failure -- a dead/unreachable POTA or SWPC endpoint degrades to "stale or empty
    /// cache", never takes down engine/decode/TX, matching the graceful-degradation requirement
    /// (a non-safety-critical subsystem failing must not affect the rest of the engine).
    pub fn spawn_refresh_thread(self: &Arc<Self>) {
        let cache = self.clone();
        std::thread::spawn(move || loop {
            cache.refresh_spots();
            std::thread::sleep(SPOT_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            cache.refresh_space_wx();
            std::thread::sleep(SPACE_WX_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            cache.refresh_scales();
            std::thread::sleep(NOAA_SCALES_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            let r = swpc::fetch_daily_solar_indices();
            store(&cache.solar_history, r);
            std::thread::sleep(SOLAR_HISTORY_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            // As Nexus desktop's get_solar_indices: records that read replace what was held, even
            // with no row for today yet (then nothing is shown); a failed fetch keeps the last one.
            let now = now_unix();
            let r = swpc::fetch_observed_ssn().map(|records| propagation::ssn_today(&records, now));
            store(&cache.observed_ssn, r);
            std::thread::sleep(OBSERVED_SSN_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            let r = solar_wind::fetch_solar_wind();
            store(&cache.solar_wind, r);
            std::thread::sleep(SOLAR_WIND_REFRESH);
        });
        // Its own thread, one request at a time (never overlapping), off every radio path.
        let cache = self.clone();
        std::thread::spawn(move || loop {
            // Nexus 1.22: the fast lane returns the whole trace; Jimmy shows only its newest
            // long-band sample, as fetch_xray_now gave before.
            let r = swpc::fetch_xray_trace().map(|t| t.now);
            if let Ok(s) = &r {
                *cache.xray_sample.write().unwrap_or_else(|e| e.into_inner()) =
                    Some(propagation::pathnow::XraySample { flux: s.value, at: s.at });
            }
            store(&cache.xray, r.map(|s| s.value));
            std::thread::sleep(XRAY_REFRESH);
        });
        // What is happening now (2026-11-09): protons, NOAA's storm watch, the three-hour Kp --
        // each its own request on its own thread, like everything here.
        let cache = self.clone();
        std::thread::spawn(move || loop {
            store(&cache.protons, propagation::live::protons::fetch_protons());
            std::thread::sleep(PROTONS_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            store(&cache.storm_watch, propagation::live::arrival::fetch_watch(now_unix()));
            std::thread::sleep(STORM_WATCH_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            let r = swpc::fetch_kp_forecast().and_then(|f| {
                if f.points.is_empty() { Err("the Kp series had no readable periods".to_string()) } else { Ok(f) }
            });
            store(&cache.kp_series, r);
            std::thread::sleep(KP_SERIES_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            store(&cache.dxpeditions, dxped::fetch_plans());
            std::thread::sleep(DXPEDITION_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            store(&cache.ionosondes, fetch_ionosondes());
            std::thread::sleep(IONOSONDE_REFRESH);
        });
        let cache = self.clone();
        std::thread::spawn(move || loop {
            cache.refresh_contests();
            std::thread::sleep(CONTEST_CALENDAR_REFRESH);
        });
    }

    /// Reads the calendar now (also the Refresh Calendar button). A feed that parses to nothing
    /// is a failure, not an empty calendar: the last good list stays.
    pub fn refresh_contests(&self) {
        let r = contests::fetch(CONTEST_CALENDAR_URL).map_err(|e| e.why).and_then(|xml| {
            let events = contests::parse_contest_rss(&xml);
            if events.is_empty() {
                Err("the calendar feed had no contests that could be read".to_string())
            } else {
                Ok(events)
            }
        });
        let now = now_unix();
        let mut g = self.contests.write().unwrap_or_else(|e| e.into_inner());
        g.tried_unix = Some(now);
        match r {
            Ok(events) => {
                g.events = events;
                g.fetched_unix = Some(now);
                g.error = None;
            }
            Err(e) => g.error = Some(e),
        }
    }

    /// DXPEDITIONS: the announced operations as Nexus read them. NG3K gives dates only, which
    /// Nexus turns into midnight UTC; Club Log's on-air list moves a start or end to "now" plus
    /// or minus an hour, never to midnight -- so a date that is not midnight is said to be Club
    /// Log's, not announced, and the announced end day is the whole day (Nexus's end is its first
    /// second). `checkedAgeSecs` is when Jimmy last asked, not proof the source changed then.
    pub fn dxpeditions_json(&self) -> String {
        let g = self.dxpeditions.read().unwrap_or_else(|e| e.into_inner());
        let plans: Option<Vec<serde_json::Value>> = g.value.as_ref().map(|plans| plans.iter().map(dxpedition_wire).collect());
        serde_json::json!({
            "plans": plans,
            "checkedAgeSecs": g.last_ok.map(|t| t.elapsed().as_secs()),
            "error": g.last_error,
        })
        .to_string()
    }

    pub fn contests_json(&self) -> String {
        let g = self.contests.read().unwrap_or_else(|e| e.into_inner());
        serde_json::json!({
            "events": g.events,
            "fetchedUnix": g.fetched_unix,
            "triedUnix": g.tried_unix,
            "error": g.error,
        })
        .to_string()
    }

    fn refresh_spots(&self) {
        // Two independent public feeds -- one failing (e.g. SOTAwatch down) must not blank out
        // the other's already-working data. Each fetch keeps the OLD cached value on error
        // rather than clearing it, so a transient outage degrades to "a bit stale", not "empty".
        let pota_result = pota::fetch_pota_spots();
        let sota_result = pota::fetch_sota_spots(SOTA_SPOT_COUNT);
        // WWFF (2026-11-09): Nexus's own Spotline fetch, which keeps Spotline's "no more than once
        // every 30 seconds" itself; its User-Agent names Nexus and the version we run.
        let wwff_result = propagation::live::wwff::fetch_wwff_spots(EQSL_PROGRAM_VERSION);

        let mut merged = Vec::new();
        let mut errors = Vec::new();
        let mut any_succeeded = false;
        match pota_result {
            Ok(mut v) => {
                any_succeeded = true;
                merged.append(&mut v);
            }
            Err(e) => errors.push(format!("POTA: {e}")),
        }
        match sota_result {
            Ok(mut v) => {
                any_succeeded = true;
                merged.append(&mut v);
            }
            Err(e) => errors.push(format!("SOTA: {e}")),
        }
        match wwff_result {
            Ok(mut v) => {
                any_succeeded = true;
                merged.append(&mut v);
            }
            Err(e) => errors.push(format!("WWFF: {e}")),
        }

        let mut guard = self.spots.write().unwrap_or_else(|e| e.into_inner());
        // Only replace the cache when at least one feed produced real data (even an
        // empty-but-successful fetch counts -- a genuinely quiet moment is still real data).
        // If BOTH feeds failed this cycle, keep whatever was cached before -- a transient outage
        // degrades to "a bit stale", never to an empty list that reads as "nothing spotted".
        let parks: Vec<String> = merged
            .iter()
            .filter(|sp| sp.program == "POTA" && !sp.reference.is_empty())
            .map(|sp| sp.reference.clone())
            .collect();
        if any_succeeded {
            guard.spots = merged;
            guard.last_ok = Some(Instant::now());
        }
        guard.last_error = if errors.is_empty() { None } else { Some(errors.join("; ")) };
        drop(guard);
        self.look_up_park_locations(parks);
    }

    /// The location of parks not yet known, a few per refresh so a first start does not ask
    /// the POTA directory about every active park at once. A failed lookup (network) is asked
    /// again next time; "no such park" is remembered as "".
    fn look_up_park_locations(&self, parks: Vec<String>) {
        const PER_REFRESH: usize = 15;
        let wanted: Vec<String> = {
            let known = self.park_locations.read().unwrap_or_else(|e| e.into_inner());
            let mut w: Vec<String> = parks.into_iter().filter(|r| !known.contains_key(r)).collect();
            w.sort();
            w.dedup();
            w.truncate(PER_REFRESH);
            w
        };
        for reference in wanted {
            let location = match pota::fetch_park(&reference) {
                Ok(park) => park.location,
                Err(e) if e.starts_with("no park found") => String::new(),
                Err(_) => continue,
            };
            self.park_locations
                .write()
                .unwrap_or_else(|e| e.into_inner())
                .insert(reference, location);
        }
    }

    /// SOLAR_HISTORY: NOAA's last ~30 days of 10.7 cm flux and sunspot number, oldest first.
    /// A day's value NOAA did not give is null -- never 0.
    pub fn solar_history_json(&self) -> String {
        let g = self.solar_history.read().unwrap_or_else(|e| e.into_inner());
        let payload = SolarHistoryPayload {
            days: g
                .value
                .as_ref()
                .map(|v| v.days.iter().map(|d| SolarDayPayload { day_unix: d.day_unix, sfi: d.sfi, ssn: d.ssn }).collect())
                .unwrap_or_default(),
            fetched_age_secs: g.last_ok.map(|t| t.elapsed().as_secs()),
            error: g.last_error.clone(),
            observed_ssn: self
                .observed_ssn
                .read()
                .unwrap_or_else(|e| e.into_inner())
                .value
                .as_ref()
                .and_then(|v| v.as_ref())
                .map(|t| ObservedSsnPayload { day_unix: t.day_unix, ssn: t.ssn }),
        };
        serde_json::to_string(&payload).unwrap_or_else(|e| format!("{{\"error\":\"{e}\"}}"))
    }

    /// SOLAR_WIND: Bz, and total field / speed / density when known (null = not known, never
    /// 0). `measuredAgeSecs` is the reading's own age -- a recent successful FETCH can still
    /// carry an old MEASUREMENT -- and `stale` is Nexus's own rule (SolarWind::is_stale).
    pub fn solar_wind_json(&self) -> String {
        let g = self.solar_wind.read().unwrap_or_else(|e| e.into_inner());
        let now = now_unix();
        let w = g.value.as_ref();
        let payload = SolarWindPayload {
            bz_nt: w.map(|w| w.bz_nt),
            bt_nt: w.and_then(|w| w.bt_nt),
            speed_kms: w.and_then(|w| w.speed_kms),
            density: w.and_then(|w| w.density),
            measured_age_secs: w.map(|w| w.age_secs(now)),
            stale: w.map(|w| w.is_stale(now)).unwrap_or(true),
            fetched_age_secs: g.last_ok.map(|t| t.elapsed().as_secs()),
            error: g.last_error.clone(),
        };
        serde_json::to_string(&payload).unwrap_or_else(|e| format!("{{\"error\":\"{e}\"}}"))
    }

    fn refresh_space_wx(&self) {
        // Nexus 1.22 answers with whichever products NOAA gave, a stand-in for the rest
        // (`stamps` says which were measured). Jimmy shows the solar flux and Kp as readings, so
        // a poll missing either is a failed one, as it was before 1.22: the last good value stays.
        let fetched = swpc::fetch_space_wx().and_then(|r| {
            // Each measured reading goes to the logged-contact stamp on its own, even when the
            // other is missing (Nexus desktop does the same).
            if let Some(sink) = self.log_wx_sink.read().unwrap_or_else(|e| e.into_inner()).as_ref() {
                let (kp, a_daily, sfi) = space_wx_for_log(&r);
                sink(kp, a_daily, sfi, now_unix().max(0) as u64);
            }
            if r.stamps.sfi_at.is_some() && r.stamps.kp_at.is_some() {
                Ok((r.wx, r.stamps.sfi_at, r.stamps.a_day, r.ap_now))
            } else {
                Err("space weather: NOAA gave no current solar flux or Kp".to_string())
            }
        });
        match fetched {
            Ok((wx, sfi_at, a_day, ap_now)) => {
                let mut guard = self.space_wx.write().unwrap_or_else(|e| e.into_inner());
                guard.value = Some(wx);
                guard.sfi_at = sfi_at;
                guard.a_day = a_day;
                guard.ap_now = ap_now;
                guard.last_ok = Some(Instant::now());
                guard.last_error = None;
            }
            Err(e) => {
                // Keep the stale value -- see refresh_spots's own comment on the same choice.
                let mut guard = self.space_wx.write().unwrap_or_else(|e| e.into_inner());
                guard.last_error = Some(e);
            }
        }
    }

    /// NOAA's own R/S/G scales (radio blackout / solar radiation storm / geomagnetic storm,
    /// each 0-5) -- a SEPARATE SWPC product from fetch_space_wx's raw SFI/Kp/X-ray, fetched
    /// independently so one product's outage never blanks the other (same discipline as
    /// refresh_spots's two-independent-feeds comment).
    fn refresh_scales(&self) {
        match swpc_scales::fetch_noaa_scales() {
            Ok(scales) => {
                let mut guard = self.scales.write().unwrap_or_else(|e| e.into_inner());
                guard.value = Some(scales);
                guard.last_ok = Some(Instant::now());
                guard.last_error = None;
            }
            Err(e) => {
                let mut guard = self.scales.write().unwrap_or_else(|e| e.into_inner());
                guard.last_error = Some(e);
            }
        }
    }

    /// Current cached spots as JSON, plus staleness info the UI can show ("as of 3 min ago").
    pub fn spots_json(&self) -> String {
        let guard = self.spots.read().unwrap_or_else(|e| e.into_inner());
        let age_secs = guard.last_ok.map(|t| t.elapsed().as_secs());
        let parks = self.park_locations.read().unwrap_or_else(|e| e.into_inner());
        let spots: Vec<SpotWire> = guard
            .spots
            .iter()
            .map(|spot| {
                let location = parks.get(&spot.reference).filter(|l| !l.is_empty()).map(String::as_str);
                SpotWire::new(spot, location)
            })
            .collect();
        let payload = SpotsPayload {
            spots: &spots,
            age_secs,
            last_error: guard.last_error.as_deref(),
        };
        serde_json::to_string(&payload).unwrap_or_else(|e| format!("{{\"error\":\"{e}\"}}"))
    }

    /// Nexus's own "now" facts (pathnow::space_now): a flare at M1+ (the highest band out and
    /// weakened under the sun, and when HF recovers), an S1+ proton event, and a NOAA geomagnetic
    /// watch in force or ahead. The flare footprint is the GOES estimate (EngineHost does not
    /// read NOAA's D-RAP grid). None when nothing is happening.
    fn space_now(&self, now: i64) -> Option<propagation::pathnow::SpaceNow> {
        use propagation::pathnow::{footprint, space_now, ProtonSample};
        let xray = *self.xray_sample.read().unwrap_or_else(|e| e.into_inner());
        let fp = footprint(xray, None, now);
        let protons = self
            .protons
            .read()
            .unwrap_or_else(|e| e.into_inner())
            .value
            .map(|p| ProtonSample { j1: p.j1, j5: p.j5, j10: p.j10, at: p.at });
        let watch_guard = self.storm_watch.read().unwrap_or_else(|e| e.into_inner());
        let watch = watch_guard.value.as_ref().and_then(|w| w.as_ref());
        space_now(fp.as_ref(), protons, watch, now)
    }

    /// PATH_TO (2026-11-09): Nexus's own path model to a station at `grid` on `band`, both ways
    /// round, as its Path card makes it (`predict` + `predict_route(Long)`, each with its
    /// geometry, then `compare_routes` and `path_day`): which route the model favours this hour
    /// and how strongly, each route's heading and distance, the band's workability over the day
    /// and its best window. `model` "p533" (Nexus's ITU-R P.533 engine, which models the long
    /// path) or "heuristic" (Nexus's quick model, short path only). Runs the model: seconds, not
    /// a cache read -- the caller gives it its own thread.
    pub fn path_to_json(&self, grid: &str, band: &str, model: &str, power_w: Option<f64>) -> String {
        use propagation::geo::{bearing_deg, haversine_km};
        let err = |e: &str| serde_json::json!({ "error": e }).to_string();
        let Some(me) = self.me_latlon else { return err("My Grid is not set") };
        let Some(dx) = maidenhead_to_latlon(grid.trim()) else { return err("no grid for the station") };
        let now = now_unix();
        let measured = self.current_space_wx();
        let wx = measured.unwrap_or_default();
        let forecast = self.kp_series.read().unwrap_or_else(|e| e.into_inner()).value.clone();
        let kp = measured.map(|w| w.kp);
        let engine = propagation::make_predictor(model, Some(me), power_w, 0.0);
        let geom = |route| propagation::path_geometry_route(me, dx, route, now, kp, forecast.as_ref(), None);
        let mut sp = engine.predict(dx, now, &wx);
        sp.geometry = Some(geom(propagation::Route::Short));
        let lp = engine.predict_route(dx, propagation::Route::Long, now, &wx).map(|mut lp| {
            lp.geometry = Some(geom(propagation::Route::Long));
            lp
        });
        let routes = lp.as_ref().map(|lp| propagation::compare_routes(&sp, lp)).unwrap_or_default();
        let call = routes.iter().find(|r| r.band.eq_ignore_ascii_case(band));
        let outlook = sp.bands.iter().find(|b| b.band.eq_ignore_ascii_case(band));
        let long_outlook = lp.as_ref().and_then(|lp| lp.bands.iter().find(|b| b.band.eq_ignore_ascii_case(band)));
        let short_deg = bearing_deg(me, dx);
        let short_km = haversine_km(me, dx);
        serde_json::json!({
            "engine": sp.engine,
            "band": band,
            "shortBearingDeg": short_deg.round(),
            "longBearingDeg": ((short_deg + 180.0) % 360.0).round(),
            "shortKm": short_km.round(),
            "longKm": (40_030.0 - short_km).max(0.0).round(),
            "longModelled": lp.is_some(),
            "verdict": call.map(|c| c.verdict),
            "confidence": call.and_then(|c| c.confidence),
            "workability": outlook.map(|b| b.workability.clone()),
            "window": outlook.map(|b| b.window.clone()),
            "longWorkability": long_outlook.map(|b| b.workability.clone()),
            "longWindow": long_outlook.map(|b| b.window.clone()),
            "measuredSpaceWeather": measured.is_some(),
        })
        .to_string()
    }

    /// BEST_TIMES (2026-11-12, Nexus 1.24): Nexus's "Best times to work a station" for a station at
    /// `grid` -- can I work it now and on which band, the next good windows over the coming day,
    /// and which days this week the Kp forecast reaches the path (`propagation::besttimes`). Built
    /// as the Nexus desktop's `get_best_times` builds it: the same two predictions PATH_TO makes,
    /// the "now" overlay (a flare, a proton event) laid on each, then Nexus's own fold. `tx_bands`:
    /// the bands the operator's licence lets them transmit on (None = any). Under 300 km gives no
    /// answer, as Nexus's does (`state` "tooClose"). Runs the model: its own thread.
    pub fn best_times_json(
        &self,
        grid: &str,
        mode: propagation::besttimes::BestMode,
        model: &str,
        power_w: Option<f64>,
        tx_bands: Option<Vec<String>>,
    ) -> String {
        use propagation::geo::{bearing_deg, haversine_km};
        use propagation::pathnow::{footprint, path_overlay, ProtonSample};
        let err = |e: &str| serde_json::json!({ "error": e }).to_string();
        let Some(me) = self.me_latlon else { return err("My Grid is not set") };
        let Some(dx) = maidenhead_to_latlon(grid.trim()) else { return err("no grid for the station") };
        let km = haversine_km(me, dx);
        if km < BEST_TIMES_TOO_CLOSE_KM {
            return serde_json::json!({ "state": "tooClose", "km": km.round() }).to_string();
        }
        let now = now_unix();
        let measured = self.current_space_wx();
        let wx = measured.unwrap_or_default();
        let forecast = self.kp_series.read().unwrap_or_else(|e| e.into_inner()).value.clone();
        let kp = measured.map(|w| w.kp);
        let engine = propagation::make_predictor(model, Some(me), power_w, 0.0);
        let geom = |route| propagation::path_geometry_route(me, dx, route, now, kp, forecast.as_ref(), None);
        let mut sp = engine.predict(dx, now, &wx);
        sp.geometry = Some(geom(propagation::Route::Short));
        let mut lp = engine.predict_route(dx, propagation::Route::Long, now, &wx).map(|mut lp| {
            lp.geometry = Some(geom(propagation::Route::Long));
            lp
        });
        // The "now" overlay, as the desktop's attach_now lays it (GOES estimate, no D-RAP grid).
        let xray = *self.xray_sample.read().unwrap_or_else(|e| e.into_inner());
        let fp = footprint(xray, None, now);
        let protons = self
            .protons
            .read()
            .unwrap_or_else(|e| e.into_inner())
            .value
            .map(|p| ProtonSample { j1: p.j1, j5: p.j5, j10: p.j10, at: p.at });
        let over = |p: &propagation::PathPrediction, route| {
            let g = p.geometry.as_ref()?;
            let h = usize::from(g.now_hour);
            path_overlay(me, dx, route, &p.bands, g.hours.get(h)?, h, now, fp.as_ref(), protons)
        };
        sp.overlay = over(&sp, propagation::Route::Short);
        if let Some(lp) = lp.as_mut() {
            lp.overlay = over(lp, propagation::Route::Long);
        }
        let answer = propagation::besttimes::best_times(&propagation::besttimes::BestAsk {
            sp: &sp,
            lp: lp.as_ref(),
            mode,
            tx_bands: tx_bands.as_deref(),
            forecast: forecast.as_ref(),
            now,
        });
        serde_json::json!({
            "state": "answer",
            "km": km.round(),
            "bearingDeg": bearing_deg(me, dx).round(),
            "answer": answer,
            "measuredSpaceWeather": measured.is_some(),
        })
        .to_string()
    }

    /// The current cached space-weather value (if any fetch has ever succeeded), for
    /// live_feeds.rs's band-conditions advisory -- reuses this cache's own refresh loop rather
    /// than fetching a second time. SpaceWx is Copy, so this is a cheap by-value read.
    pub fn current_space_wx(&self) -> Option<SpaceWx> {
        self.space_wx.read().unwrap_or_else(|e| e.into_inner()).value
    }

    pub fn space_wx_json(&self) -> String {
        let guard = self.space_wx.read().unwrap_or_else(|e| e.into_inner());
        let age_secs = guard.last_ok.map(|t| t.elapsed().as_secs());
        let wire = guard.value.as_ref().map(SpaceWxWire::from);

        // Representative MUF: Nexus's own predict::representative_muf -- the ring-max
        // controlling MUF over 8 evenly-spaced long-haul (~9000 km) directions from the
        // operator's own grid, using the SAME SpaceWx this response already carries. NOT a
        // specific DX path; it answers "what's the highest classical F2 MUF reachable in SOME
        // typical long-haul direction from here right now" (see SpaceWxPayload's own doc
        // comment for the full explanation). Needs both a resolvable grid and a real SpaceWx
        // reading -- omitted (None) rather than guessed when either is missing.
        let muf_now = match (self.me_latlon, guard.value.as_ref()) {
            (Some(me), Some(wx)) => Some(representative_muf(me, now_unix(), wx)),
            _ => None,
        };

        let scales_guard = self.scales.read().unwrap_or_else(|e| e.into_inner());
        let scales_age_secs = scales_guard.last_ok.map(|t| t.elapsed().as_secs());
        let scales = scales_guard.value.as_ref().map(|s| NoaaScalesWire {
            g_scale: s.g,
            // Nexus 1.22: tomorrow's forecast with its date, or none issued (0, as before).
            g_scale_tomorrow: s.g_tomorrow.as_ref().map_or(0, |f| f.level),
            s_scale: s.s,
        });

        // The fast-lane X-ray, classified by Nexus's own rules exactly as SpaceWxWire's is. Its
        // age counts from the last SUCCESSFUL read: a failed refresh keeps the old reading and
        // its age, with the error beside it.
        let xray_guard = self.xray.read().unwrap_or_else(|e| e.into_inner());
        let xray = xray_guard.value.map(XrayWire::from_flux);
        let xray_age_secs = xray_guard.last_ok.map(|t| t.elapsed().as_secs());

        // Ionosondes: nearest first when My Grid gives a place, else by name. Each reading's age
        // counts from its own measurement time, so it grows while the list sits in the cache;
        // no time in the feed stays "not known", never "just now".
        let iono_guard = self.ionosondes.read().unwrap_or_else(|e| e.into_inner());
        let now = now_unix();
        let mut ionosondes: Vec<IonosondeWire> = iono_guard
            .value
            .as_deref()
            .unwrap_or_default()
            .iter()
            .map(|st| IonosondeWire {
                name: st.name.as_deref(),
                code: st.code.as_deref(),
                lat: st.lat,
                lon: st.lon,
                muf_mhz: st.muf_mhz,
                fof2_mhz: st.fof2_mhz,
                measured_age_secs: st.measured_unix.map(|t| (now - t).max(0)),
                measured_unix: st.measured_unix,
                distance_km: self.me_latlon.map(|me| haversine_km(me, (st.lat, st.lon)).round()),
            })
            .collect();
        ionosondes.sort_by(|a, b| match (a.distance_km, b.distance_km) {
            (Some(x), Some(y)) => x.partial_cmp(&y).unwrap_or(std::cmp::Ordering::Equal),
            _ => a.name.unwrap_or("").cmp(b.name.unwrap_or("")),
        });

        let space_now = self.space_now(now);
        let kp_measured = {
            let g = self.kp_series.read().unwrap_or_else(|e| e.into_inner());
            g.value.as_ref().and_then(|f| kp_measured_now(f, now))
        };

        let payload = SpaceWxPayload {
            space_now,
            kp_measured,
            value: wire.as_ref(),
            sfi_at: guard.value.and(guard.sfi_at),
            a_day: guard.value.and(guard.a_day),
            a_stand_in: guard.value.is_some() && guard.a_day.is_none(),
            ap_now: guard.value.and(guard.ap_now),
            age_secs,
            last_error: guard.last_error.as_deref(),
            muf_now,
            scales,
            scales_age_secs,
            scales_last_error: scales_guard.last_error.as_deref(),
            xray,
            xray_age_secs,
            xray_last_error: xray_guard.last_error.as_deref(),
            ionosondes: iono_guard.value.as_ref().map(|_| ionosondes),
            ionosondes_age_secs: iono_guard.last_ok.map(|t| t.elapsed().as_secs()),
            ionosondes_last_error: iono_guard.last_error.as_deref(),
        };
        serde_json::to_string(&payload).unwrap_or_else(|e| format!("{{\"error\":\"{e}\"}}"))
    }
}

/// A fetch result into its cache: a success replaces the value; an error keeps the last good one.
fn store<T>(slot: &RwLock<Cached<T>>, r: Result<T, String>) {
    let mut g = slot.write().unwrap_or_else(|e| e.into_inner());
    match r {
        Ok(v) => {
            g.value = Some(v);
            g.last_ok = Some(Instant::now());
            g.last_error = None;
        }
        Err(e) => g.last_error = Some(e),
    }
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct SolarDayPayload {
    day_unix: i64,
    sfi: Option<f32>,
    ssn: Option<f32>,
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct SolarHistoryPayload {
    days: Vec<SolarDayPayload>,
    fetched_age_secs: Option<u64>,
    error: Option<String>,
    /// Today's sunspot count so far with its day (Nexus's `ssn_today`), one day newer than `days`.
    /// Absent until read, and while NOAA has no row for today yet.
    #[serde(skip_serializing_if = "Option::is_none")]
    observed_ssn: Option<ObservedSsnPayload>,
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct ObservedSsnPayload {
    day_unix: i64,
    ssn: f32,
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct SolarWindPayload {
    bz_nt: Option<f32>,
    bt_nt: Option<f32>,
    speed_kms: Option<f32>,
    density: Option<f32>,
    measured_age_secs: Option<i64>,
    stale: bool,
    fetched_age_secs: Option<u64>,
    error: Option<String>,
}

fn now_unix() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs() as i64)
        .unwrap_or(0)
}


/// One spot as Jimmy receives it: Nexus's OtaSpot plus the park's location, when known, and
/// (2026-10-12) the US states and Canadian provinces the activation is in, as "US-ID" / "CA-ON".
/// Nexus works those out itself (a park from POTA's own location, a summit from SOTA's published
/// associations and regions) but deliberately never serializes them, so they are written here
/// under a key of Jimmy's own.
#[derive(serde::Serialize)]
struct SpotWire<'a> {
    #[serde(flatten)]
    spot: &'a OtaSpot,
    #[serde(skip_serializing_if = "Option::is_none")]
    location: Option<&'a str>,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    states: Vec<String>,
    /// Where the activator is (Nexus 1.25 `propagation::pota::spot_country`): the DXCC entity as
    /// cty.dat names it and its continent code ("NA"), for the board's filters. Absent when
    /// nothing places the spot -- never a guess.
    #[serde(skip_serializing_if = "Option::is_none")]
    country: Option<&'static str>,
    #[serde(skip_serializing_if = "Option::is_none")]
    continent: Option<&'static str>,
}

impl<'a> SpotWire<'a> {
    fn new(spot: &'a OtaSpot, location: Option<&'a str>) -> Self {
        let (country, continent) = propagation::pota::spot_country(spot);
        SpotWire { spot, location, states: spot_states(spot, location), country, continent }
    }
}

/// Where the activation is: Nexus's own answer for the spot; for a park it has none for, the
/// park directory's location read by Nexus's own rule. Empty = not known, never a guess.
fn spot_states(spot: &OtaSpot, park_location: Option<&str>) -> Vec<String> {
    if !spot.states.is_empty() {
        return spot.states.clone();
    }
    park_location.map(propagation::pota::location_states).unwrap_or_default()
}

#[derive(serde::Serialize)]
struct SpotsPayload<'a> {
    spots: &'a [SpotWire<'a>],
    #[serde(rename = "ageSecs")]
    age_secs: Option<u64>,
    #[serde(rename = "lastError")]
    last_error: Option<&'a str>,
}

// propagation::model::SpaceWx (#[derive(Serialize)]) has no #[serde(rename_all)], so it
// serializes its Rust field names verbatim: "a_index", "xray_long". Jimmy Next's C# side
// (ExternalDataClient.cs) deserializes with JsonNamingPolicy.CamelCase, which expects
// "aIndex"/"xrayLong" -- System.Text.Json does not throw on an unmatched property, so those
// two silently kept C#'s default float value (0.0) instead of the real reading, while sfi/kp/
// ssn (no underscore, already camelCase-equivalent) happened to match and came through fine.
// Confirmed live in a JAWS pass: SFI/Kp read correctly, A-index/X-ray always read "0.0"/
// "0.0e+0". Fixed here, on Jimmy Next's own EngineHost side, rather than touching the vendored
// Nexus SpaceWx type (never hand-edited -- see scripts/prepare-nexus.ps1) -- this wire DTO is
// exactly the pattern live_feeds.rs's BandReportPayload/RegionReportPayload already use for
// the same reason.
//
// Also surfaces two of Nexus's OWN existing classifications for xray_long (never a Jimmy Next
// interpretation): SpaceWx::xray_class() (the standard NOAA flare-class letter) and
// propagation::model::r_scale() (the standard NOAA R-scale radio-blackout risk, 0-5) -- both
// already computed by Nexus from the same raw value, just not previously surfaced.
#[derive(serde::Serialize)]
struct SpaceWxWire {
    sfi: f32,
    ssn: Option<f32>,
    kp: f32,
    #[serde(rename = "aIndex")]
    a_index: f32,
    #[serde(rename = "xrayLong")]
    xray_long: f32,
    #[serde(rename = "xrayClass")]
    xray_class: String,
    #[serde(rename = "rScale")]
    r_scale: u8,
}

impl From<&SpaceWx> for SpaceWxWire {
    fn from(wx: &SpaceWx) -> Self {
        Self {
            sfi: wx.sfi,
            ssn: wx.ssn,
            kp: wx.kp,
            a_index: wx.a_index,
            xray_long: wx.xray_long,
            xray_class: wx.xray_class().to_string(),
            r_scale: r_scale(wx.xray_long),
        }
    }
}

// NOAA's own G (geomagnetic storm) and S (solar radiation storm) scales, each 0-5, from
// propagation::live::swpc_scales::fetch_noaa_scales() -- a SEPARATE SWPC product
// (products/noaa-scales.json) from the raw SFI/Kp/X-ray feed above, fetched independently.
// R (radio blackout) is deliberately NOT re-surfaced here: NOAA defines R purely as a function
// of GOES long X-ray flux (R1=M1, R2=M5, R3=X1, R4=X10, R5=X20) -- exactly what
// propagation::model::r_scale(xray_long) (already in SpaceWxWire.rScale) computes from the same
// raw reading this response already carries, so re-fetching NOAA's own copy of the same number
// would be a second source for the same fact, not new information. G and S are different
// physical quantities (Kp-derived and >=10 MeV proton-flux-derived respectively) Jimmy Next has
// no other source for, which is the actual point of this second fetch.
#[derive(serde::Serialize)]
struct NoaaScalesWire {
    #[serde(rename = "gScale")]
    g_scale: u8,
    #[serde(rename = "gScaleTomorrow")]
    g_scale_tomorrow: u8,
    #[serde(rename = "sScale")]
    s_scale: u8,
}

/// mufNow: see space_wx_json's own comment for exactly what it represents (ring-max, NOT a
/// specific path). scales/scalesAgeSecs/scalesLastError mirror value/ageSecs/lastError's own
/// shape but for the separate NOAA R/S/G product, since it can succeed or fail independently of
/// the raw SFI/Kp/X-ray fetch (see refresh_scales's own comment).
/// One DXpedition as Jimmy gets it (see SharedCache::dxpeditions_json).
fn dxpedition_wire(p: &propagation::dxped::DxpeditionPlan) -> serde_json::Value {
    const DAY: i64 = 86_400;
    let start_announced = p.start_unix.rem_euclid(DAY) == 0;
    let end_announced = p.end_unix.rem_euclid(DAY) == 0;
    serde_json::json!({
        "call": p.call,
        "entity": p.entity,
        "grid": p.grid,
        "startUnix": if start_announced { Some(p.start_unix) } else { None },
        "endUnix": if end_announced { Some(p.end_unix + DAY - 1) } else { None },   // the whole end day
        "onAirPerClubLog": !start_announced || !end_announced,
        "bands": p.bands.iter().map(|b| b.label()).collect::<Vec<_>>(),
        "modes": p.modes,
        "ft8Mode": p.ft8_mode,
        "website": p.website,
    })
}

/// One KC2G ionosonde: Nexus's own parse of its reading (position, MUF, foF2), plus the station's
/// name and code from the same reply -- Nexus's MufStation leaves them out -- and when the
/// reading was measured, None when the feed gave no readable time (Nexus would call that age 0).
#[derive(Clone, Debug, PartialEq)]
struct Ionosonde {
    name: Option<String>,
    code: Option<String>,
    lat: f64,
    lon: f64,
    muf_mhz: Option<f64>,
    fof2_mhz: Option<f64>,
    measured_unix: Option<i64>,
}

/// One request to KC2G (Nexus's own HTTPS fetch, live::contests::fetch, takes any address), then
/// each station read by Nexus's parse_kc2g_stations -- one at a time so its name and code stay
/// with it. A reply with no readable stations is a failure, so the last good list stays.
fn fetch_ionosondes() -> Result<Vec<Ionosonde>, String> {
    let body = contests::fetch(KC2G_STATIONS_URL).map_err(|e| e.why)?;
    let v: serde_json::Value = serde_json::from_str(&body).map_err(|e| format!("KC2G reply not readable: {e}"))?;
    let list = parse_ionosondes(&v);
    if list.is_empty() { Err("KC2G sent no stations".to_string()) } else { Ok(list) }
}

fn parse_ionosondes(v: &serde_json::Value) -> Vec<Ionosonde> {
    // Nexus's parser gives age 0 for a missing or unreadable time; a real time's age follows the
    // `now` it is given. Two far-apart `now`s tell them apart, and give the measurement time.
    const T1: i64 = 4_000_000_000;
    v.as_array()
        .map(|items| {
            items
                .iter()
                .filter_map(|item| {
                    let one = serde_json::Value::Array(vec![item.clone()]);
                    let a = parse_kc2g_stations(&one, T1).pop()?;
                    let b = parse_kc2g_stations(&one, T1 + 1).pop()?;
                    let text = |k: &str| {
                        item.get("station")
                            .and_then(|s| s.get(k))
                            .and_then(|x| x.as_str())
                            .map(|x| x.trim().to_string())
                            .filter(|x| !x.is_empty())
                    };
                    Some(Ionosonde {
                        name: text("name"),
                        code: text("code"),
                        lat: a.lat,
                        lon: a.lon,
                        muf_mhz: a.muf_mhz,
                        fof2_mhz: a.fof2_mhz,
                        measured_unix: (b.age_secs != a.age_secs).then(|| T1 - a.age_secs),
                    })
                })
                .collect()
        })
        .unwrap_or_default()
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct IonosondeWire<'a> {
    name: Option<&'a str>,
    code: Option<&'a str>,
    lat: f64,
    lon: f64,
    muf_mhz: Option<f64>,
    fof2_mhz: Option<f64>,
    measured_age_secs: Option<i64>,
    /// When it was measured (unix seconds): a fixed fact, so a list of these only changes when a
    /// station reports again -- unlike the age, which grows every second (2026-11-16).
    measured_unix: Option<i64>,
    distance_km: Option<f64>,
}

/// The fast-lane X-ray reading: the same three facts SpaceWxWire gives for its own X-ray.
#[derive(serde::Serialize)]
struct XrayWire {
    #[serde(rename = "xrayLong")]
    xray_long: f32,
    #[serde(rename = "xrayClass")]
    xray_class: String,
    #[serde(rename = "rScale")]
    r_scale: u8,
}

impl XrayWire {
    fn from_flux(flux: f32) -> Self {
        let wx = SpaceWx { xray_long: flux, ..SpaceWx::default() };
        Self { xray_long: flux, xray_class: wx.xray_class().to_string(), r_scale: r_scale(flux) }
    }
}

/// NOAA's measured three-hour Kp, while its period ended within the last three hours (Nexus
/// 1.23's own rule) -- otherwise None, and the Kp said is the one-minute estimate.
#[derive(serde::Serialize, Debug, PartialEq)]
#[serde(rename_all = "camelCase")]
struct KpMeasured {
    kp: f32,
    from_unix: i64,
    to_unix: i64,
}

fn kp_measured_now(f: &propagation::kpforecast::KpForecast, now: i64) -> Option<KpMeasured> {
    const PERIOD: i64 = 3 * 3600;
    let p = f.latest_measured()?;
    let end = p.time_unix + PERIOD;
    (end <= now + 60 && now - end <= KP_MEASURED_FRESH_SECS).then(|| KpMeasured { kp: p.kp, from_unix: p.time_unix, to_unix: end })
}

#[derive(serde::Serialize)]
struct SpaceWxPayload<'a> {
    // Nexus's "now" facts (2026-11-09): flare, proton event, storm watch. Absent = nothing on.
    #[serde(rename = "spaceNow", skip_serializing_if = "Option::is_none")]
    space_now: Option<propagation::pathnow::SpaceNow>,
    // NOAA's measured three-hour Kp when current (2026-11-09); absent = the Kp is the estimate.
    #[serde(rename = "kpMeasured", skip_serializing_if = "Option::is_none")]
    kp_measured: Option<KpMeasured>,
    value: Option<&'a SpaceWxWire>,
    // When value's solar flux was measured and which UT day its daily A is for (2026-11-13), and
    // Nexus's own estimate of the A index now. aStandIn: NOAA's daily A did not answer, so
    // value.aIndex is a stand-in, not a reading.
    #[serde(rename = "sfiAt", skip_serializing_if = "Option::is_none")]
    sfi_at: Option<i64>,
    #[serde(rename = "aDay", skip_serializing_if = "Option::is_none")]
    a_day: Option<i64>,
    #[serde(rename = "aStandIn", skip_serializing_if = "std::ops::Not::not")]
    a_stand_in: bool,
    #[serde(rename = "apNow", skip_serializing_if = "Option::is_none")]
    ap_now: Option<f32>,
    #[serde(rename = "ageSecs")]
    age_secs: Option<u64>,
    #[serde(rename = "lastError")]
    last_error: Option<&'a str>,
    #[serde(rename = "mufNow")]
    muf_now: Option<f32>,
    scales: Option<NoaaScalesWire>,
    #[serde(rename = "scalesAgeSecs")]
    scales_age_secs: Option<u64>,
    #[serde(rename = "scalesLastError")]
    scales_last_error: Option<&'a str>,
    // The fast-lane X-ray (2026-10-08); absent from older hosts, which Jimmy treats as "none".
    xray: Option<XrayWire>,
    #[serde(rename = "xrayAgeSecs")]
    xray_age_secs: Option<u64>,
    #[serde(rename = "xrayLastError")]
    xray_last_error: Option<&'a str>,
    // KC2G ionosondes (2026-10-08): null until first read; absent from older hosts.
    ionosondes: Option<Vec<IonosondeWire<'a>>>,
    #[serde(rename = "ionosondesAgeSecs")]
    ionosondes_age_secs: Option<u64>,
    #[serde(rename = "ionosondesLastError")]
    ionosondes_last_error: Option<&'a str>,
}

#[cfg(test)]
mod space_wx_wire_tests {
    use super::*;

    #[test]
    fn wire_field_names_are_camel_case_matching_jimmy_tests_expectations() {
        let wx = SpaceWx {
            sfi: 130.5,
            ssn: Some(45.0),
            kp: 2.0,
            a_index: 8.0,
            xray_long: 1e-6,
        };
        let wire = SpaceWxWire::from(&wx);
        let json = serde_json::to_string(&wire).unwrap();
        // The exact bug: "a_index"/"xray_long" (Rust default) vs "aIndex"/"xrayLong" (what
        // Jimmy Next's JsonNamingPolicy.CamelCase actually looks for).
        assert!(json.contains("\"aIndex\":8.0"), "got: {json}");
        assert!(json.contains("\"xrayLong\":"), "got: {json}");
        assert!(!json.contains("a_index"), "must not regress to the snake_case name: {json}");
        assert!(!json.contains("xray_long"), "must not regress to the snake_case name: {json}");
        assert!(json.contains("\"xrayClass\":\"C\""), "1e-6 is C-class: {json}");
        assert!(json.contains("\"rScale\":0"), "1e-6 is below the R1 threshold (1e-5): {json}");
    }

    #[test]
    fn observed_ssn_is_nexus_today_count() {
        // 2026-11-15 00:00 UT = 1_794_700_800. Nexus's rule: only a count dated today is kept.
        let records = propagation::parse_observed_ssn(
            r#"[{"Obsdate":"2026-11-14T00:00:00","swpc_ssn":121},{"Obsdate":"2026-11-15T00:00:00","swpc_ssn":96}]"#,
        )
        .unwrap();
        let today = propagation::ssn_today(&records, 1_794_700_800 + 3600);
        assert_eq!(today.as_ref().map(|t| (t.day_unix, t.ssn)), Some((1_794_700_800, 96.0)));
        assert!(propagation::ssn_today(&records, 1_794_700_800 + 86_400).is_none(), "no row for the 16th yet");

        let cache = SharedCache::new("EN52");
        cache.observed_ssn.write().unwrap().value = Some(today);
        let v: serde_json::Value = serde_json::from_str(&cache.solar_history_json()).unwrap();
        assert_eq!(v["observedSsn"]["dayUnix"].as_i64(), Some(1_794_700_800));
        assert_eq!(v["observedSsn"]["ssn"].as_f64(), Some(96.0));
        cache.observed_ssn.write().unwrap().value = Some(None);
        let v: serde_json::Value = serde_json::from_str(&cache.solar_history_json()).unwrap();
        assert!(v.get("observedSsn").is_none(), "no count for today: nothing shown");
    }

    #[test]
    fn space_wx_json_dates_the_flux_and_daily_a_and_carries_the_a_estimate_now() {
        let cache = SharedCache::new("EN52");
        {
            let mut guard = cache.space_wx.write().unwrap();
            guard.value = Some(SpaceWx::default());
            guard.last_ok = Some(Instant::now());
            guard.sfi_at = Some(1_763_064_000);
            guard.a_day = Some(1_762_992_000);
            guard.ap_now = Some(3.0);
        }
        let v: serde_json::Value = serde_json::from_str(&cache.space_wx_json()).unwrap();
        assert_eq!(v["sfiAt"].as_i64(), Some(1_763_064_000));
        assert_eq!(v["aDay"].as_i64(), Some(1_762_992_000));
        assert_eq!(v["apNow"].as_f64(), Some(3.0));
        assert!(v.get("aStandIn").is_none(), "a measured daily A is not a stand-in");

        // NOAA's daily A did not answer: the A is Nexus's stand-in and says so.
        cache.space_wx.write().unwrap().a_day = None;
        let v: serde_json::Value = serde_json::from_str(&cache.space_wx_json()).unwrap();
        assert_eq!(v["aStandIn"].as_bool(), Some(true));
        assert!(v.get("aDay").is_none());
    }

    #[test]
    fn space_wx_json_includes_representative_muf_when_grid_and_wx_are_both_known() {
        let cache = SharedCache::new("EN52");
        {
            let mut guard = cache.space_wx.write().unwrap();
            guard.value = Some(SpaceWx {
                sfi: 150.0,
                ssn: None,
                kp: 2.0,
                a_index: 8.0,
                xray_long: 1e-7,
            });
            guard.last_ok = Some(Instant::now());
        }
        let json = cache.space_wx_json();
        let v: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert!(
            v["mufNow"].as_f64().unwrap_or(0.0) > 0.0,
            "a resolvable grid + real SpaceWx must produce a positive representative MUF: {json}"
        );
    }

    #[test]
    fn space_wx_json_omits_muf_when_grid_does_not_parse() {
        // No fabricated MUF when the operator's grid isn't set/valid -- None, not a 0 that
        // could misread as "MUF is zero" (the same "missing vs misleading zero" bug class this
        // whole tab was already fixed for once).
        let cache = SharedCache::new("not a grid");
        {
            let mut guard = cache.space_wx.write().unwrap();
            guard.value = Some(SpaceWx::default());
            guard.last_ok = Some(Instant::now());
        }
        let json = cache.space_wx_json();
        let v: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert!(v["mufNow"].is_null(), "got: {json}");
    }

    #[test]
    fn space_wx_json_includes_noaa_scales_but_not_a_redundant_r() {
        let cache = SharedCache::new("EN52");
        {
            let mut guard = cache.scales.write().unwrap();
            guard.value = Some(NoaaScalesView {
                r: 1,
                s: 0,
                g: 1,
                g_tomorrow: Some(propagation::GForecast { level: 2, date: "2026-11-07".to_string() }),
                as_of: None,
            });
            guard.last_ok = Some(Instant::now());
        }
        let json = cache.space_wx_json();
        let v: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert_eq!(v["scales"]["gScale"], 1, "got: {json}");
        assert_eq!(v["scales"]["gScaleTomorrow"], 2, "got: {json}");
        assert_eq!(v["scales"]["sScale"], 0, "got: {json}");
        // R deliberately not re-surfaced here -- see NoaaScalesWire's own comment on why it
        // would just be a second source for the same number SpaceWxWire.rScale already carries.
        assert!(
            v["scales"].get("rScale").is_none() && v["scales"].get("r").is_none(),
            "R must not be duplicated from the NOAA scales fetch: {json}"
        );
    }

    // KC2G ionosondes (2026-10-08): Nexus's parse per station plus name/code; a missing time is
    // "not known", never age 0; ages grow from the measurement time; nearest first with a grid.
    #[test]
    fn ionosondes_keep_name_code_and_an_honest_measurement_time() {
        let v: serde_json::Value = serde_json::from_str(r#"[
            {"mufd": 28.8, "fof2": 8.6, "time": "2026-10-08T09:10:01",
             "station": {"name": "Austin, TX, USA", "code": "AU930", "latitude": "30.4", "longitude": "262.3"}},
            {"mufd": null, "fof2": "6.1", "time": "garbled",
             "station": {"name": "Boulder, CO, USA", "code": "BC840", "latitude": "40.0", "longitude": "254.7"}},
            {"mufd": 20.0, "station": {"latitude": "51.7", "longitude": "-1.3"}},
            {"mufd": 25.0, "station": {"name": "No position", "code": "XX000"}}
        ]"#).unwrap();
        let list = parse_ionosondes(&v);
        assert_eq!(list.len(), 3, "a station with no position is dropped: {list:?}");
        let austin = &list[0];
        assert_eq!((austin.name.as_deref(), austin.code.as_deref()), (Some("Austin, TX, USA"), Some("AU930")));
        assert!((austin.lon + 97.7).abs() < 0.01, "longitude 262.3 is 97.7 west (Nexus's normalizing): {}", austin.lon);
        assert_eq!(austin.measured_unix, Some(1_791_450_601), "2026-10-08T09:10:01 UTC");
        assert_eq!(list[1].measured_unix, None, "a garbled time is not known, not 'just now'");
        assert_eq!((list[1].muf_mhz, list[1].fof2_mhz), (None, Some(6.1)), "null MUF stays null; a string foF2 is read");
        assert_eq!((list[2].name.as_deref(), list[2].measured_unix), (None, None), "no name, no time");

        let cache = SharedCache::new("EM10");   // Austin's grid
        store(&cache.ionosondes, Ok(list));
        let json = cache.space_wx_json();
        let w: serde_json::Value = serde_json::from_str(&json).unwrap();
        let first = &w["ionosondes"][0];
        assert_eq!(first["code"], "AU930", "nearest first: {json}");
        assert!(first["distanceKm"].as_f64().unwrap() < 200.0, "{json}");
        assert!(first["measuredAgeSecs"].as_i64().unwrap() > 0, "age counted from the measurement: {json}");
        assert_eq!(first["measuredUnix"], 1_791_450_601, "the measurement time itself: {json}");
        assert!(w["ionosondes"][1]["measuredAgeSecs"].is_null() || w["ionosondes"][2]["measuredAgeSecs"].is_null(), "{json}");
        assert!(json.contains("\"mufMhz\"") && json.contains("\"fof2Mhz\"") && json.contains("\"ionosondesAgeSecs\""), "camelCase: {json}");
    }

    // DXpeditions (2026-10-08): announced dates kept, the whole end day counted, Club Log's moved
    // dates said to be Club Log's, bands as "20m", an unannounced mode left empty.
    #[test]
    fn dxpeditions_keep_announced_dates_and_mark_club_log_moves() {
        use propagation::dxped::DxpeditionPlan;
        let oct7 = 1_791_331_200; // 2026-10-07 00:00 UTC
        let plan = |call: &str, start: i64, end: i64| DxpeditionPlan {
            call: call.into(), entity: "Solomon Is".into(), grid: None, start_unix: start, end_unix: end,
            bands: vec![propagation::Band::B20, propagation::Band::B6], modes: vec!["FT8".into()], ft8_mode: None,
            most_wanted_rank: None, website: Some("https://solomon2026.com/".into()),
        };
        let cache = SharedCache::new("EN52");
        store(&cache.dxpeditions, Ok(vec![
            plan("H49A", oct7, oct7 + 14 * 86_400),
            plan("3Y0J", oct7 + 5 * 86_400 - 3600 - 17, oct7 + 30 * 86_400),   // Club Log moved the start
        ]));
        let v: serde_json::Value = serde_json::from_str(&cache.dxpeditions_json()).unwrap();
        let a = &v["plans"][0];
        assert_eq!(a["startUnix"], oct7);
        assert_eq!(a["endUnix"], oct7 + 15 * 86_400 - 1, "the whole end day");
        assert_eq!(a["onAirPerClubLog"], false);
        assert_eq!(a["bands"], serde_json::json!(["20m", "6m"]));
        assert_eq!(a["website"], "https://solomon2026.com/");
        let b = &v["plans"][1];
        assert!(b["startUnix"].is_null() && b["onAirPerClubLog"] == true, "a moved start is Club Log's: {b}");
        assert!(v["checkedAgeSecs"].as_u64().is_some());
    }

    // Manual, real network (like tests/external_data_live_check.rs):
    //   cargo test --release --bin jimmy-engine-host ionosondes_live -- --ignored --nocapture
    #[test]
    #[ignore]
    fn ionosondes_live_reach_kc2g() {
        let list = fetch_ionosondes().expect("KC2G fetch failed");
        let named = list.iter().filter(|s| s.name.is_some()).count();
        let timed = list.iter().filter(|s| s.measured_unix.is_some()).count();
        println!("KC2G: {} stations, {} named, {} with a time; first: {:?}", list.len(), named, timed, list.first());
        assert!(list.len() > 10 && named > 0 && timed > 0);
    }

    // 2026-11-09: Nexus's own "now" facts and the measured Kp ride along; nothing on = absent.
    #[test]
    fn space_now_and_measured_kp_ride_along_only_when_there_is_something_to_say() {
        let cache = SharedCache::new("EN52");
        let json = cache.space_wx_json();
        assert!(!json.contains("spaceNow") && !json.contains("kpMeasured"), "quiet: {json}");

        let now = now_unix();
        *cache.xray_sample.write().unwrap() = Some(propagation::pathnow::XraySample { flux: 5e-5, at: now - 30 });
        store(&cache.protons, Ok(propagation::live::protons::ProtonFlux { j1: 500.0, j5: 200.0, j10: 120.0, at: Some(now - 60) }));
        let period = (now / 10_800) * 10_800 - 10_800;   // the last whole three-hour period
        store(&cache.kp_series, Ok(propagation::kpforecast::KpForecast {
            points: vec![propagation::kpforecast::KpPoint {
                time_unix: period, kp: 5.33, kind: propagation::kpforecast::KpKind::Observed, noaa_scale: Some("G1".into()),
            }],
            fetched_at: None,
        }));
        let v: serde_json::Value = serde_json::from_str(&cache.space_wx_json()).unwrap();
        assert_eq!(v["spaceNow"]["flare"]["r"], 2, "M5 is R2: {v}");
        assert!(v["spaceNow"]["flare"]["recovery"]["at"].as_i64().unwrap() > now, "{v}");
        assert_eq!(v["spaceNow"]["protons"]["s"], 2, "120 pfu is S2: {v}");
        assert_eq!(v["kpMeasured"]["fromUnix"], period, "{v}");
        assert_eq!(v["kpMeasured"]["toUnix"], period + 10_800, "{v}");

        // A measured period that ended over three hours ago is not said as now's.
        let old = propagation::kpforecast::KpForecast {
            points: vec![propagation::kpforecast::KpPoint {
                time_unix: period - 2 * 10_800, kp: 2.0, kind: propagation::kpforecast::KpKind::Observed, noaa_scale: None,
            }],
            fetched_at: None,
        };
        assert_eq!(kp_measured_now(&old, now), None);
    }

    // 2026-11-09: Nexus's path model, both ways round, to a station by its grid.
    #[test]
    fn path_to_answers_both_routes_with_headings_and_the_bands_day() {
        let cache = SharedCache::new("EN52");
        let t = Instant::now();
        let v: serde_json::Value = serde_json::from_str(&cache.path_to_json("PM95", "20m", "p533", Some(100.0))).unwrap();
        println!("PATH_TO took {:?}: {v}", t.elapsed());
        assert!(v["error"].is_null(), "{v}");
        let short = v["shortBearingDeg"].as_f64().unwrap();
        let long = v["longBearingDeg"].as_f64().unwrap();
        assert!((short - 330.0).abs() < 20.0, "EN52 to Japan is about northwest: {v}");
        assert!(((short + 180.0) % 360.0 - long).abs() < 1.0, "{v}");
        assert_eq!(v["longModelled"], true, "P.533 models the long path: {v}");
        assert!(v["window"].is_string() && v["workability"].is_string(), "{v}");

        let quick: serde_json::Value = serde_json::from_str(&cache.path_to_json("PM95", "20m", "heuristic", None)).unwrap();
        assert_eq!(quick["longModelled"], false, "the quick model has no long path: {quick}");
        assert!(quick["verdict"].is_null(), "{quick}");

        let none: serde_json::Value = serde_json::from_str(&SharedCache::new("").path_to_json("PM95", "20m", "p533", None)).unwrap();
        assert_eq!(none["error"], "My Grid is not set");
    }

    // 2026-11-12 (Nexus 1.24): Best times to a station by its grid, licence bands honoured, and no
    // answer under 300 km.
    #[test]
    fn best_times_answers_now_windows_and_week_and_honours_the_licence() {
        use propagation::besttimes::BestMode;
        let cache = SharedCache::new("EN52");
        let t = Instant::now();
        let v: serde_json::Value =
            serde_json::from_str(&cache.best_times_json("PM95", BestMode::Ft8, "p533", Some(100.0), None)).unwrap();
        println!("BEST_TIMES took {:?}: {v}", t.elapsed());
        assert_eq!(v["state"], "answer", "{v}");
        let a = &v["answer"];
        assert!(a["now"]["kind"].is_string() && a["windows"].is_array() && a["week"].is_object(), "{v}");
        assert_eq!(a["mode"], "FT8");

        let only_10m: serde_json::Value = serde_json::from_str(&cache.best_times_json(
            "PM95", BestMode::Ft8, "p533", Some(100.0), Some(vec!["10m".to_string()]))).unwrap();
        for w in only_10m["answer"]["windows"].as_array().unwrap() {
            assert_eq!(w["band"], "10m", "only a licensed band is offered: {only_10m}");
        }

        let near: serde_json::Value =
            serde_json::from_str(&cache.best_times_json("EN53", BestMode::Ft8, "p533", None, None)).unwrap();
        assert_eq!(near["state"], "tooClose", "{near}");
    }

    // The fast-lane X-ray (2026-10-08): its own camelCase fields, Nexus's own class and R, and
    // a failed refresh keeps the last good reading and its age, with the error beside it.
    #[test]
    fn space_wx_json_carries_the_fast_lane_xray_with_its_own_age_and_error() {
        let cache = SharedCache::new("EN52");
        let json = cache.space_wx_json();
        let v: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert!(v["xray"].is_null() && v["xrayAgeSecs"].is_null(), "nothing read yet: {json}");

        store(&cache.xray, Ok(2.0e-5));   // M2
        store(&cache.xray, Err("timeout".to_string()));
        let json = cache.space_wx_json();
        let v: serde_json::Value = serde_json::from_str(&json).unwrap();
        assert_eq!(v["xray"]["xrayClass"], "M", "got: {json}");
        assert_eq!(v["xray"]["rScale"], 1, "M2 is R1: {json}");
        assert!(v["xray"]["xrayLong"].as_f64().unwrap() > 1.9e-5, "got: {json}");
        assert!(v["xrayAgeSecs"].as_u64().is_some(), "the last good reading keeps its age: {json}");
        assert_eq!(v["xrayLastError"], "timeout", "got: {json}");
        assert!(!json.contains("xray_long") && !json.contains("last_error"), "camelCase only: {json}");
    }
}

// ---------------------------------------------------------------------------------------------
// On-demand, credential-bearing: eQSL upload/download, HamQTH lookup.
// Never cached, never logged, never written to disk here -- credentials arrive with the request
// and live only as long as this one function call.
// ---------------------------------------------------------------------------------------------

/// EQSL_UPLOAD wire args (Jimmy Next sends the whole ADIF record it already built for its own
/// local logbook -- EngineHost does not construct ADIF, that stays Jimmy Next's job).
#[derive(serde::Deserialize)]
pub struct EqslUploadArgs {
    pub username: String,
    pub password: String,
    pub record_adif: String,
}

/// Uploads one QSO to eQSL. Returns a wire-tagged outcome ("pending"/"accepted"/"duplicate"/
/// "rejected"/"authfail") on a successful round trip, or Err with a redacted (never
/// credential-bearing) message on transport failure.
/// QRZ_LOGBOOK_STATUS wire args: the QRZ Logbook API key to check.
#[derive(serde::Deserialize)]
pub struct QrzLogbookStatusArgs {
    pub key: String,
}

/// The Options page's "Test key" (2026-10-17): QRZ Logbook's STATUS action, which proves the API
/// key and names the logbook it opens WITHOUT adding or changing anything (Nexus's own "Test
/// connection" uses it). Ok: `{"owner":..,"count":..}`. QRZ echoes the request in its reason, so
/// the key is taken out of any message before it leaves here.
pub fn qrz_logbook_status(args: &QrzLogbookStatusArgs) -> Result<serde_json::Value, String> {
    let key = args.key.trim();
    if key.is_empty() {
        return Err("no QRZ Logbook API key".to_string());
    }
    let scrub = |s: &str| s.replace(key, "(key)");
    let body = propagation::live::qrz::post_form(tempo_core::qrz::QRZ_LOGBOOK_URL, EQSL_PROGRAM_VERSION, tempo_core::qrz::build_status_body(key))
        .map_err(|e| scrub(&e))?;
    let st = tempo_core::qrz::parse_status_response(&body);
    if st.ok {
        Ok(serde_json::json!({ "owner": st.owner, "count": st.count }))
    } else {
        Err(scrub(st.reason.as_deref().unwrap_or("QRZ refused the key")))
    }
}

/// The version an eQSL upload names (Nexus 1.19: every upload's header carries `PROGRAMID` Nexus and
/// this `PROGRAMVERSION`, as eQSL asks of client programs), and since Nexus 1.20 the version in the
/// `Nexus/<version>` User-Agent QRZ is sent. The Nexus release EngineHost is built from -- keep it
/// with `nexus-compat/pin.txt`.
pub const EQSL_PROGRAM_VERSION: &str = "1.27.0-beta.3";

/// Best times gives no answer for a station nearer than this (the Nexus desktop's
/// `best_times::TOO_CLOSE_KM`, which lives in its app crate, not a library EngineHost links).
pub const BEST_TIMES_TOO_CLOSE_KM: f64 = 300.0;

pub fn eqsl_upload(args: &EqslUploadArgs) -> Result<&'static str, String> {
    // qth_nickname: `None` -- Jimmy Next has no UI for eQSL's multi-profile "QTH Nickname"
    // (new upstream field, Nexus 93b9f012) and single-profile accounts don't need it; wiring
    // it up end-to-end (wire args + Options UI) is a separate feature, not part of this
    // compatibility upgrade.
    let body = tempo_core::eqsl::build_upload_body(&args.username, &args.password, &args.record_adif, None, EQSL_PROGRAM_VERSION);
    let html = eqsl::post_form(tempo_core::eqsl::EQSL_IMPORT_URL, body)?;
    match tempo_core::eqsl::classify_upload(&html) {
        Some((outcome, _)) => Ok(outcome.code()),
        None => Err("eQSL: could not classify the upload response".to_string()),
    }
}

/// EQSL_DOWNLOAD wire args. `since_unix` is the last-reconciled watermark (Jimmy Next's own
/// local logbook already tracks a per-service "last synced" time the same way it does for
/// LoTW/Club Log) -- eQSL's own `format_rcvd_since` turns it into the InBox query's date filter,
/// so this never re-downloads a operator's entire confirmation history on every sync.
#[derive(serde::Deserialize)]
pub struct EqslDownloadArgs {
    pub username: String,
    pub password: String,
    pub since_unix: Option<i64>,
}

/// Downloads eQSL InBox confirmations as raw ADIF text. Jimmy Next parses/reconciles this
/// against its own logbook (dedup by its own dedup_key, same as every other import path) --
/// EngineHost does not touch Jimmy Next's database.
pub fn eqsl_download(args: &EqslDownloadArgs) -> Result<String, String> {
    let query = tempo_core::eqsl::EqslQuery {
        username: args.username.clone(),
        password: args.password.clone(),
        // See eqsl_upload's own comment -- Jimmy Next has no multi-profile QTH Nickname UI yet.
        qth_nickname: None,
        rcvd_since: args.since_unix.map(tempo_core::eqsl::format_rcvd_since),
    };
    let url = tempo_core::eqsl::build_inbox_url(&query);
    let body = eqsl::fetch_inbox(&url)?;
    if !tempo_core::eqsl::is_eqsl_adif(&body) {
        return Err("eQSL: response was not a recognizable ADIF InBox".to_string());
    }
    // A truncated-but-HTTP-200 body (partial final record) must never reach Jimmy Next as if
    // it were a complete download -- Jimmy's own reconciliation would otherwise treat a missing
    // trailing record as "not confirmed" rather than "not yet received", and (if it also
    // advances a since_unix watermark from this response) could permanently skip the record on
    // every later sync too. See tempo_core::eqsl::is_complete_eqsl_body's own doc comment.
    if !tempo_core::eqsl::is_complete_eqsl_body(&body) {
        return Err("eQSL: download appears truncated -- try again".to_string());
    }
    Ok(body)
}

/// LOTW_DOWNLOAD wire args (2026-10-02): LoTW's report fetched by Nexus's own code -- the
/// request the Nexus desktop builds (tempo_core::lotw), its fetch (propagation::live::lotw) and
/// its checks -- instead of Jimmy Next's own copy. Jimmy keeps the high-water and its pairing
/// guard, and merges through LOG_MERGE as before.
#[derive(serde::Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LotwDownloadArgs {
    pub username: String,
    pub password: String,
    /// Confirmations matched since this LoTW high-water (`qso_qslsince`). None (a full download)
    /// is everything: Nexus's `build_report_url` then asks from 1900-01-01 itself (#399).
    #[serde(default)]
    pub since: Option<String>,
    /// The own-records report (`qso_qsl=no`) from this QSO date (`YYYY-MM-DD`), instead of
    /// confirmations -- what tells which uploads LoTW holds.
    #[serde(default)]
    pub own_from: Option<String>,
    /// One piece of a whole-history download: the confirmations of this year's contacts, out of
    /// the years `newest` down to `oldest` (Nexus's `build_year_report_url`; the walk itself is
    /// Nexus desktop's `lotw_history_by_year`, kept in Jimmy's LotwConfirmations.cs).
    #[serde(default)]
    pub year: Option<LotwYear>,
}

#[derive(serde::Deserialize, Clone, Copy)]
pub struct LotwYear {
    pub year: i32,
    pub newest: i32,
    pub oldest: i32,
}

#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LotwDownloadReply {
    pub adif: String,
    /// LoTW's `APP_LoTW_LASTQSL` from a complete confirmations report: what Jimmy may store as the
    /// next `since` once the merge is made. None when absent (an empty incremental answer), or
    /// for the own-records report -- the caller then keeps the high-water it has.
    pub high_water: Option<String>,
}

pub fn lotw_download(args: &LotwDownloadArgs) -> Result<LotwDownloadReply, String> {
    LOTW_RECEIVED.store(0, Ordering::Relaxed);
    let reply = lotw_download_watched(args);
    LOTW_RECEIVED.store(-1, Ordering::Relaxed);
    reply
}

/// How many bytes of the LoTW report being downloaded have arrived (LOTW_PROGRESS), as Nexus's
/// Sync tray shows them; -1 with no download running.
pub static LOTW_RECEIVED: AtomicI64 = AtomicI64::new(-1);

fn lotw_download_watched(args: &LotwDownloadArgs) -> Result<LotwDownloadReply, String> {
    let query = tempo_core::lotw::LotwQuery {
        username: args.username.clone(),
        password: args.password.clone(),
        qsl_since: args.since.clone().filter(|s| !s.trim().is_empty()),
    };
    let own_from = args.own_from.as_deref().filter(|s| !s.trim().is_empty());
    let body = {
        let url = match (own_from, args.year) {
            (Some(from), _) => tempo_core::lotw::build_own_report_url(&query, Some(from)),
            (None, Some(y)) => tempo_core::lotw::build_year_report_url(&query, y.year, y.newest, y.oldest),
            (None, None) => tempo_core::lotw::build_report_url(&query),
        };
        lotw::fetch_report_watched(&url, &|got| {
            LOTW_RECEIVED.store(i64::try_from(got).unwrap_or(i64::MAX), Ordering::Relaxed);
            true
        })?
    }; // the URL carries the password -- dropped here, never logged
    checked_lotw_report(body, own_from.is_some())
}

/// What LOTW_DOWNLOAD hands on, or why not: a real LoTW report, complete to its end marker; the
/// high-water only from a confirmations report. Separate from the fetch so it is tested offline.
fn checked_lotw_report(body: String, own_records: bool) -> Result<LotwDownloadReply, String> {
    if tempo_core::lotw::is_login_refused(&body) {
        // LoTW sends its sign-in page with HTTP 200 for a wrong username or password.
        return Err("LoTW did not accept your username or password (your LoTW website login).".to_string());
    }
    if !tempo_core::lotw::is_lotw_adif(&body) {
        // As the Nexus desktop: any other page says nothing about the login either way.
        return Err("LoTW answered with a page that is not a report. LoTW may be down for maintenance. \
                    Try again shortly."
            .to_string());
    }
    // Complete only with LoTW's end marker (the Nexus desktop's is_complete_lotw_body): every
    // confirmation in a cut-off tail is dated at or before LASTQSL, so handing it on and storing
    // the high-water would skip them on every later download. Nothing is handed on instead.
    if !body.to_ascii_lowercase().contains("<app_lotw_eof>") {
        return Err("LoTW: the download was cut off -- nothing was merged; try again.".to_string());
    }
    let high_water = if own_records { None } else { tempo_core::lotw::extract_last_qsl(&body) };
    Ok(LotwDownloadReply { adif: body, high_water })
}

#[cfg(test)]
mod lotw_download_tests {
    use super::checked_lotw_report;

    const HEAD: &str = "ARRL Logbook of the World Status Report
<PROGBUGS:4>xxxx
<APP_LoTW_LASTQSL:19>2026-10-02 18:40:11
<eoh>
";
    const ROW: &str = "<CALL:5>C91RU<BAND:3>17M<MODE:3>FT8<QSO_DATE:8>20261002<TIME_ON:6>183000<QSL_RCVD:1>Y<eor>
";

    #[test]
    fn complete_report_gives_its_high_water() {
        let r = checked_lotw_report(format!("{HEAD}{ROW}<APP_LoTW_EOF>
"), false).expect("complete report");
        assert_eq!(r.high_water.as_deref(), Some("2026-10-02 18:40:11"));
        assert!(r.adif.contains("C91RU"));
    }

    #[test]
    fn cut_off_report_is_refused() {
        assert!(checked_lotw_report(format!("{HEAD}{ROW}"), false).is_err());
    }

    #[test]
    fn error_page_is_refused() {
        assert!(checked_lotw_report("<html><body>LoTW is down for maintenance</body></html>".into(), false).is_err());
    }

    #[test]
    fn a_refused_login_is_called_that() {
        let page = "<html><body><p>Username/password incorrect</p></body></html>";
        let e = checked_lotw_report(page.into(), false).err().expect("refused");
        assert!(e.contains("did not accept your username or password"), "{e}");
    }

    #[test]
    fn jimmys_year_request_is_read() {
        let a: super::LotwDownloadArgs = serde_json::from_str(
            r#"{"username":"u","password":"p","since":null,"ownFrom":null,"year":{"year":2026,"newest":2027,"oldest":2025}}"#,
        ).expect("args");
        let y = a.year.expect("year");
        assert_eq!((y.year, y.newest, y.oldest), (2026, 2027, 2025));
    }

    #[test]
    fn own_records_report_never_moves_the_high_water() {
        let r = checked_lotw_report(format!("{HEAD}{ROW}<APP_LoTW_EOF>
"), true).expect("complete report");
        assert_eq!(r.high_water, None);
    }
}

/// QRZ_DOWNLOAD wire args (2026-10-02): the whole QRZ Logbook, fetched by Nexus's own code
/// (tempo_core::qrz FETCH + parse, propagation::live::qrz). Always the whole book: QRZ's
/// MODSINCE follows a record's own edit date, not its confirmation, and lost confirmations that
/// way (2026-07-09).
#[derive(serde::Deserialize)]
pub struct QrzDownloadArgs {
    pub key: String,
}

pub fn qrz_download(args: &QrzDownloadArgs) -> Result<String, String> {
    let resp = qrz::post_form(tempo_core::qrz::QRZ_LOGBOOK_URL, EQSL_PROGRAM_VERSION, tempo_core::qrz::build_fetch_body(&args.key))?;
    let fetched = tempo_core::qrz::parse_fetch(&resp);
    if !fetched.ok {
        // An empty logbook answers FAIL with COUNT=0 and no reason -- not an error.
        if fetched.count == 0 && fetched.reason.is_none() {
            return Ok(String::new());
        }
        return Err(format!("QRZ refused the download: {}", fetched.reason.unwrap_or_else(|| "no reason given".into())));
    }
    Ok(fetched.adif)
}

/// HAMQTH_LOOKUP wire args. Combined login+lookup per call (no session-id caching across
/// requests) -- simpler and more robust than threading HamQTH's ~1h session lifetime through
/// this process's own state for what is, in Jimmy Next's usage, an occasional operator-driven
/// lookup rather than a per-decode hot path.
#[derive(serde::Deserialize)]
pub struct HamQthLookupArgs {
    pub username: String,
    pub password: String,
    pub callsign: String,
}

// Full shape of tempo_core::hamqth::HamQthLookup -- previously this DTO dropped dxcc/cq_zone/
// itu_zone (obtained the data, then discarded it before it ever reached Jimmy Next). dxcc is
// the numeric ADIF/DXCC entity ID from HamQTH's own <adif> element (the operator's self-reported
// profile address, resolved by HamQTH -- NOT a prefix-algorithm resolution the way
// ClubLogProvider is). image/lat/lon are left out: nothing in Jimmy Next's accessible lookup
// dialog currently has a slot for a photo or a map, and adding one is out of scope here -- see
// ARCHITECTURE.md if a future pass wants them.
#[derive(serde::Serialize)]
pub struct HamQthLookupResult {
    pub call: String,
    pub name: Option<String>,
    pub qth: Option<String>,
    pub grid: Option<String>,
    pub state: Option<String>,
    pub country: Option<String>,
    pub dxcc: Option<u32>,
    pub cq_zone: Option<u32>,
    pub itu_zone: Option<u32>,
}

pub fn hamqth_lookup(args: &HamQthLookupArgs) -> Result<HamQthLookupResult, String> {
    let session_id = hamqth_login(&args.username, &args.password)?;

    let lookup_url = tempo_core::hamqth::build_lookup_url(&session_id, &args.callsign, tempo_core::hamqth::HAMQTH_PRG);
    let lookup_xml = hamqth::fetch(&lookup_url)?;
    let parsed = tempo_core::hamqth::parse_callsign(&lookup_xml)
        .ok_or_else(|| format!("HamQTH: no record found for {}", args.callsign))?;
    Ok(HamQthLookupResult {
        call: parsed.call,
        name: parsed.name,
        qth: parsed.qth,
        grid: parsed.grid,
        state: parsed.state,
        country: parsed.country,
        dxcc: parsed.dxcc,
        cq_zone: parsed.cq_zone,
        itu_zone: parsed.itu_zone,
    })
}

/// HAMQTH_TEST wire args -- login only, no lookup. Mirrors QrzProvider's own TestAsync (Jimmy
/// Test side): proves the username/password are accepted without spending a lookup on an
/// arbitrary callsign.
#[derive(serde::Deserialize)]
pub struct HamQthTestArgs {
    pub username: String,
    pub password: String,
}

pub fn hamqth_test(args: &HamQthTestArgs) -> Result<(), String> {
    hamqth_login(&args.username, &args.password).map(|_| ())
}

/// N3FJP_TEST wire args: where N3FJP's TCP API listens.
#[derive(serde::Deserialize)]
pub struct N3fjpTestArgs {
    pub host: String,
    pub port: u16,
}

/// N3FJP_TEST: Nexus's own handshake (`tempo_net::n3fjp::test_connection`). Ok is the program
/// N3FJP names ("N3FJP's Amateur Contact Log 7.0"); Err is a code Jimmy words -- "refused",
/// "unreachable", "hostnotfound", as the Nexus desktop tells them apart -- or the reason itself.
pub fn n3fjp_test(args: &N3fjpTestArgs) -> Result<String, String> {
    use tempo_net::n3fjp::{ConnectFailure, TestError};
    tempo_net::n3fjp::test_connection(args.host.trim(), args.port).map_err(|e| match &e {
        TestError::Connect { failure: ConnectFailure::Refused, .. } => "refused".to_string(),
        TestError::Connect { failure: ConnectFailure::Unreachable, .. } => "unreachable".to_string(),
        TestError::Connect { failure: ConnectFailure::HostNotFound, .. } => "hostnotfound".to_string(),
        _ => e.to_string(),
    })
}

/// QRZ_LOOKUP / QRZ_TEST wire args: the QRZ XML account (never stored or logged here).
#[derive(serde::Deserialize)]
pub struct QrzLookupArgs {
    pub username: String,
    pub password: String,
    #[serde(default)]
    pub callsign: String,
}

/// QRZ_LOOKUP's answer. `found: false`: QRZ has no such call (Jimmy caches that too).
#[derive(serde::Serialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct QrzLookupResult {
    pub found: bool,
    pub call: String,
    pub name: Option<String>,
    pub grid: Option<String>,
    pub state: Option<String>,
    pub county: Option<String>,
    pub country: Option<String>,
    pub cq_zone: Option<u32>,
    pub itu_zone: Option<u32>,
    pub qsl_via: Option<String>,
    pub email: Option<String>,
    /// Two tags Nexus's parser does not keep, read the same simple way: the lookup window shows
    /// the licence class, and the continent fills a record Club Log left without one.
    pub license_class: Option<String>,
    pub continent: Option<String>,
}

/// The QRZ session key, kept for the account it belongs to so each lookup does not log in
/// again (QRZ keeps a session about a day); a session error logs in once more.
static QRZ_SESSION: std::sync::Mutex<Option<(String, String)>> = std::sync::Mutex::new(None);

const QRZ_AGENT: &str = "JimmyNext";

/// Log in to QRZ (Nexus's `tempo_core::qrz`): the session key and the call QRZ signed in.
fn qrz_login(username: &str, password: &str) -> Result<(String, Option<String>), String> {
    let login = tempo_core::qrz::QrzLogin {
        username: username.trim().to_string(),
        password: password.to_string(),
        agent: QRZ_AGENT.to_string(),
    };
    let xml = qrz::fetch(&tempo_core::qrz::build_login_url(&login), EQSL_PROGRAM_VERSION)?;
    if !tempo_core::qrz::is_qrz_xml(&xml) {
        return Err("QRZ did not answer with its XML".to_string());
    }
    let session = tempo_core::qrz::parse_session(&xml);
    let key = session
        .key
        .ok_or_else(|| session.error.unwrap_or_else(|| "QRZ login failed".to_string()))?;
    *QRZ_SESSION.lock().unwrap_or_else(|e| e.into_inner()) = Some((username.trim().to_ascii_lowercase(), key.clone()));
    Ok((key, xml_tag(&xml, "Call")))
}

/// The text of the first `<name>...</name>` in `xml`, trimmed; None when absent or empty.
fn xml_tag(xml: &str, name: &str) -> Option<String> {
    let open = format!("<{name}>");
    let start = xml.find(&open)? + open.len();
    let end = xml[start..].find(&format!("</{name}>"))? + start;
    Some(xml[start..end].trim().to_string()).filter(|s| !s.is_empty())
}

pub fn qrz_test(args: &QrzLookupArgs) -> Result<Option<String>, String> {
    qrz_login(&args.username, &args.password).map(|(_, call)| call)
}

pub fn qrz_lookup(args: &QrzLookupArgs) -> Result<QrzLookupResult, String> {
    let user = args.username.trim().to_ascii_lowercase();
    let held = QRZ_SESSION.lock().unwrap_or_else(|e| e.into_inner()).clone().filter(|(u, _)| *u == user).map(|(_, k)| k);
    let mut key = match held {
        Some(k) => k,
        None => qrz_login(&args.username, &args.password)?.0,
    };
    for attempt in 0..2 {
        let xml = qrz::fetch(&tempo_core::qrz::build_lookup_url(&key, &args.callsign, QRZ_AGENT), EQSL_PROGRAM_VERSION)?;
        if !tempo_core::qrz::is_qrz_xml(&xml) {
            return Err("QRZ did not answer with its XML".to_string());
        }
        let session = tempo_core::qrz::parse_session(&xml);
        if let Some(r) = tempo_core::qrz::parse_callsign(&xml) {
            return Ok(QrzLookupResult {
                found: true,
                call: r.call,
                name: r.name,
                grid: r.grid,
                state: r.state,
                county: r.county,
                country: r.country,
                cq_zone: r.cq_zone,
                itu_zone: r.itu_zone,
                qsl_via: r.qsl_via,
                email: r.email,
                license_class: xml_tag(&xml, "class"),
                continent: xml_tag(&xml, "cont"),
            });
        }
        if session.needs_login() && attempt == 0 {
            key = qrz_login(&args.username, &args.password)?.0;
            continue;
        }
        let error = session.error.unwrap_or_else(|| "QRZ returned no record".to_string());
        if error.to_ascii_lowercase().contains("not found") {
            return Ok(QrzLookupResult { call: args.callsign.trim().to_ascii_uppercase(), ..Default::default() });
        }
        return Err(error);
    }
    Err("QRZ session could not be renewed".to_string())
}

/// CALLOOK_LOOKUP: Nexus's callook.info lookup -- the FCC's own licence data, one US call at a
/// time, no account. Jimmy asks it only while its downloaded FCC file is missing. Ok(None): not
/// a US call, or not licensed; Err: callook.info did not answer (its daily update), ask later.
pub fn callook_lookup(call: &str) -> Result<Option<tempo_core::callook::CallookLookup>, String> {
    let call = call.trim();
    if !tempo_core::callook::is_us_call(call) {
        return Ok(None);
    }
    let json = propagation::live::callook::fetch(&tempo_core::callook::build_lookup_url(call))?;
    if !tempo_core::callook::answered(&json) {
        return Err("callook.info did not answer".to_string());
    }
    Ok(tempo_core::callook::parse_callsign(&json))
}

/// CLUBLOG_TEST wire args: the four values the upload sends.
#[derive(serde::Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ClubLogTestArgs {
    pub email: String,
    pub password: String,
    pub callsign: String,
    pub app_key: String,
}

/// CLUBLOG_TEST: Nexus's own read-only sign-in check (`tempo_core::clublog`): the matches
/// page, with a date no contact has, so nothing is sent or changed. Club Log's own words come
/// back with the password and key masked, cut to Nexus's length.
pub fn clublog_test(a: &ClubLogTestArgs) -> Result<(), String> {
    use tempo_core::login_check::{capped, LoginCheck};
    let url = tempo_core::clublog::build_login_test_url(&a.email, &a.password, &a.callsign, &a.app_key);
    let resp = reqwest::blocking::Client::builder()
        .timeout(std::time::Duration::from_secs(20))
        .build()
        .and_then(|c| c.get(&url).send())
        .map_err(|e| format!("could not reach Club Log: {}", e.without_url()))?;
    let status = resp.status().as_u16();
    let body = resp.text().unwrap_or_default();
    let unechoed = |w: &str| {
        let mut w = w.to_string();
        for (secret, marker) in [(a.password.as_str(), "(password)"), (a.app_key.trim(), "(key)")] {
            if !secret.is_empty() {
                w = w.replace(secret, marker);
            }
        }
        capped(&w)
    };
    match tempo_core::clublog::classify_login_test(status, &body) {
        LoginCheck::Accepted => Ok(()),
        LoginCheck::Refused(w) => Err(format!("Club Log said: {}", unechoed(&w))),
        LoginCheck::Unrecognised(w) => Err(match w {
            Some(w) => format!("Club Log answered HTTP {status}: {}", unechoed(&w)),
            None => format!("Club Log answered HTTP {status}"),
        }),
    }
}

fn hamqth_login(username: &str, password: &str) -> Result<String, String> {
    let login = tempo_core::hamqth::HamQthLogin {
        username: username.to_string(),
        password: password.to_string(),
    };
    let login_url = tempo_core::hamqth::build_login_url(&login);
    let login_xml = hamqth::fetch(&login_url)?;
    let session = tempo_core::hamqth::parse_session(&login_xml);
    session
        .session_id
        .ok_or_else(|| "HamQTH: login failed -- check username/password".to_string())
}


#[cfg(test)]
mod spot_state_tests {
    use super::{spot_states, SpotWire};
    use propagation::pota::OtaSpot;

    // The activation's states reach Jimmy: Nexus's own for the spot first, else the park
    // directory's, and nothing at all for a place that is no US state or Canadian province.
    #[test]
    fn a_spot_carries_the_states_of_its_activation() {
        let mut spot: OtaSpot = serde_json::from_value(serde_json::json!({
            "program": "POTA", "reference": "US-0003", "name": "", "activator": "K1ABC", "freqKhz": 14074.0, "mode": "FT8",
            "spotter": null, "comment": null, "grid": null, "spotTimeUnix": null
        }))
        .unwrap();
        assert!(spot_states(&spot, None).is_empty(), "not known: nothing");
        assert_eq!(spot_states(&spot, Some("US-MT,US-ND")), ["US-MT", "US-ND"], "from the park directory");
        assert!(spot_states(&spot, Some("FR-ARA")).is_empty(), "another country's region is not a state");
        spot.states = vec!["US-ID".to_string()];
        assert_eq!(spot_states(&spot, Some("US-MT")), ["US-ID"], "Nexus's own answer for the spot comes first");
        let wire = serde_json::to_value(SpotWire::new(&spot, None)).unwrap();
        assert_eq!(wire["states"], serde_json::json!(["US-ID"]));
        assert_eq!(propagation::pota::sota_state("W7M/MT-001"), Some("US-MT"), "a summit is placed by SOTA's own data");
    }
}
