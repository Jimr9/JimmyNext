using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WSJTX_Controller
{
    // POTA/SOTA activator spot, normalized across both programs (mirrors Nexus's own
    // propagation::pota::OtaSpot -- see EngineHost/src/external_data.rs).
    public class OtaSpot
    {
        public string Program { get; set; }      // "POTA" | "SOTA"
        public string Reference { get; set; }     // e.g. "K-1234" / "W7A/MN-001"
        public string Name { get; set; }
        public string Activator { get; set; }
        public double FreqKhz { get; set; }
        public string Mode { get; set; }
        public string Spotter { get; set; }
        public string Comment { get; set; }
        public string Grid { get; set; }
        public long? SpotTimeUnix { get; set; }
        // The park's location in the POTA directory ("US-ID"; "US-ID,US-WY" for a park in two),
        // added by Jimmy's engine (EngineHost external_data.rs); null until it has looked it up.
        public string Location { get; set; }
        // Where the activation is, as the engine worked it out (2026-10-12): US states and
        // Canadian provinces as "US-ID" / "CA-ON"; several for a park on a state line; null or
        // empty when it is not known. Never the activator's home address.
        public List<string> States { get; set; }
        // Where the activator is (Nexus 1.25 spot_country, 2026-11-22): the DXCC entity as cty.dat
        // names it, and its continent code ("NA", "EU", ...). Null when nothing places the spot.
        public string Country { get; set; }
        public string Continent { get; set; }
    }

    public class OtaSpotsResult
    {
        public OtaSpot[] Spots { get; set; } = Array.Empty<OtaSpot>();
        public long? AgeSecs { get; set; }
        public string LastError { get; set; }
    }

    public class SpaceWx
    {
        public float Sfi { get; set; }
        public float? Ssn { get; set; }
        public float Kp { get; set; }
        public float AIndex { get; set; }
        public float XrayLong { get; set; }
        // NOAA flare-class letter (A/B/C/M/X) and R-scale (0-5 radio-blackout risk), both
        // Nexus's own existing classifications of XrayLong (SpaceWx::xray_class()/
        // propagation::model::r_scale() -- see EngineHost's external_data.rs), not a Jimmy
        // Test interpretation.
        public string XrayClass { get; set; }
        public int RScale { get; set; }
    }

    // NOAA's own G (geomagnetic storm) and S (solar radiation storm) scales, each 0-5, from
    // EngineHost's own separate propagation::live::swpc_scales fetch -- a different SWPC
    // product from Value's own SFI/Kp/X-ray, so it has its own age/error rather than sharing
    // SpaceWxResult's. R is deliberately not included: NOAA defines it purely as a function of
    // X-ray flux, which Value.RScale already carries from the same raw reading -- see
    // EngineHost's NoaaScalesWire for the full reasoning.
    public class NoaaScales
    {
        public int GScale { get; set; }
        public int GScaleTomorrow { get; set; }
        public int SScale { get; set; }
    }

    // Nexus's own "now" facts (pathnow::space_now, 2026-11-09): absent when nothing is happening.
    public class SpaceNow
    {
        public NowFlare Flare { get; set; }
        public NowProtons Protons { get; set; }
        public NowWatch Watch { get; set; }
    }

    // A flare at M1+: Out = the highest band out under the sun (10 dB or more), Weak = the highest
    // weakened (1 dB or more), each "20m" or null; Recovery = when HF recovers.
    public class NowFlare
    {
        public int R { get; set; }
        public float XrayLong { get; set; }
        public long XrayAt { get; set; }
        public string Out { get; set; }
        public string Weak { get; set; }
        public NowRecovery Recovery { get; set; }
    }

    public class NowRecovery
    {
        public long At { get; set; }
        public string Source { get; set; }   // "noaa" or "ruleOfThumb"
    }

    public class NowProtons
    {
        public int S { get; set; }
        public float J10 { get; set; }
        public long At { get; set; }
    }

    // A NOAA geomagnetic watch in force or ahead: G level, its first G1+ day's start and its
    // last one's end (Unix seconds UTC), and NOAA's issue time.
    public class NowWatch
    {
        public int G { get; set; }
        public long From { get; set; }
        public long To { get; set; }
        public long Issued { get; set; }
    }

    // NOAA's measured three-hour Kp while its period ended within the last three hours (Nexus
    // 1.23's rule); null = the Kp in Value is the one-minute estimate.
    public class KpMeasured
    {
        public float Kp { get; set; }
        public long FromUnix { get; set; }
        public long ToUnix { get; set; }
    }

    // PATH_TO (2026-11-09): Nexus's path model to one station, both ways round. Verdict "short" |
    // "long" | "either" | "unknown" (both closed), null when the model gave no route call (the quick
    // model, or near the antipode). Window is Nexus's own, e.g. "1400–1700Z", or "—" for none.
    public class PathToResult
    {
        public string Engine { get; set; }
        public string Band { get; set; }
        public double ShortBearingDeg { get; set; }
        public double LongBearingDeg { get; set; }
        public double ShortKm { get; set; }
        public double LongKm { get; set; }
        public bool LongModelled { get; set; }
        public string Verdict { get; set; }
        public string Confidence { get; set; }
        public string Workability { get; set; }
        public string Window { get; set; }
        public string LongWorkability { get; set; }
        public string LongWindow { get; set; }
        public bool MeasuredSpaceWeather { get; set; }
        public string Error { get; set; }
    }

    // BEST_TIMES (Nexus 1.24, propagation::besttimes): can I work the station now and on which
    // band, the next good windows over the coming day, and the week's Kp days on this path.
    public class BestTimesResult
    {
        public string State { get; set; }          // "answer" | "tooClose"
        public double Km { get; set; }
        public double BearingDeg { get; set; }
        public BestTimesAnswer Answer { get; set; }
        public bool MeasuredSpaceWeather { get; set; }
        public string Error { get; set; }
    }

    public class BestTimesAnswer
    {
        public string Engine { get; set; }
        public string Mode { get; set; }
        public BestTimesNow Now { get; set; }
        public List<BestTimesWindow> Windows { get; set; }
        public BestTimesWeek Week { get; set; }
        public bool NoTxBand { get; set; }
    }

    public class BestTimesNow
    {
        public string Kind { get; set; }           // "try" | "longShot" | "notNow"
        public string Band { get; set; }
        public string Word { get; set; }
        public string Route { get; set; }
        public long? UntilUnix { get; set; }
        public bool AllDay { get; set; }
        public BestTimesBandWord RunnerUp { get; set; }
        public BestTimesAbsorbed PassedOver { get; set; }
    }

    public class BestTimesBandWord { public string Band { get; set; } public string Word { get; set; } }
    public class BestTimesAbsorbed { public string Band { get; set; } public int Db { get; set; } }

    public class BestTimesWindow
    {
        public string Band { get; set; }
        public long FromUnix { get; set; }
        public long ToUnix { get; set; }
        public string Word { get; set; }
        public string Route { get; set; }
        public bool Greyline { get; set; }
        public bool LongShot { get; set; }
        public double? StormKp { get; set; }
    }

    public class BestTimesWeek
    {
        public long? ForecastUntilUnix { get; set; }
        public List<BestTimesWeekFlag> Flags { get; set; }
    }

    public class BestTimesWeekFlag { public long DayUnix { get; set; } public double Kp { get; set; } }

    public class SpaceWxResult
    {
        public SpaceNow SpaceNow { get; set; }
        public KpMeasured KpMeasured { get; set; }
        public SpaceWx Value { get; set; }
        // 2026-11-13: when Value's solar flux was measured (unix), 00:00 UT of the day its daily A
        // is for, and Nexus's own estimate of the A index now (from the current Kp). AStandIn:
        // NOAA's daily A did not answer, so Value.AIndex is a stand-in. All absent from older hosts.
        public long? SfiAt { get; set; }
        public long? ADay { get; set; }
        public bool AStandIn { get; set; }
        public float? ApNow { get; set; }
        public long? AgeSecs { get; set; }
        public string LastError { get; set; }
        // Nexus's own representative MUF (ring-max over 8 long-haul directions from the
        // operator's grid, ~9000 km, current SpaceWx) -- NOT a specific DX path. Null when the
        // operator's grid doesn't resolve or no SpaceWx reading is available yet.
        public float? MufNow { get; set; }
        public NoaaScales Scales { get; set; }
        public long? ScalesAgeSecs { get; set; }
        public string ScalesLastError { get; set; }
        // The fast-lane X-ray (2026-10-08): EngineHost reads GOES X-ray every minute on its own,
        // so a flare's radio blackout shows within about a minute rather than with the 10-minute
        // SFI/Kp reading above. Its own age (from the last good read) and error. All null from an
        // older EngineHost, which then shows Value's X-ray as before.
        public XrayNow Xray { get; set; }
        public long? XrayAgeSecs { get; set; }
        public string XrayLastError { get; set; }
        // KC2G's ionosondes (2026-10-08): measured MUF and foF2 per station, nearest first when
        // My Grid is set. Null until EngineHost has read the list (and from older hosts).
        public Ionosonde[] Ionosondes { get; set; }
        public long? IonosondesAgeSecs { get; set; }
        public string IonosondesLastError { get; set; }
    }

    // DXpedition calendars (2026-10-08), as EngineHost's dxpeditions_json sends them: Nexus's
    // NG3K + Club Log plans. Plans null until first read. CheckedAgeSecs is when Jimmy last
    // asked -- not proof the calendar itself changed then.
    public class DxpeditionsResult
    {
        public DxpeditionPlan[] Plans { get; set; }
        public long? CheckedAgeSecs { get; set; }
        public string Error { get; set; }
    }

    // StartUnix/EndUnix: the announced dates (midnight UTC; the end covers its whole day), null
    // when Club Log's on-air list moved them (OnAirPerClubLog). Modes empty = none announced.
    public class DxpeditionPlan
    {
        public string Call { get; set; }
        public string Entity { get; set; }
        public string Grid { get; set; }
        public long? StartUnix { get; set; }
        public long? EndUnix { get; set; }
        public bool OnAirPerClubLog { get; set; }
        public string[] Bands { get; set; } = Array.Empty<string>();
        public string[] Modes { get; set; } = Array.Empty<string>();
        public string Ft8Mode { get; set; }
        public string Website { get; set; }
    }

    // One ionosonde as EngineHost sends it: Nexus's reading plus the station's name and code
    // from KC2G. MeasuredAgeSecs null = KC2G gave no readable time (never "just now");
    // DistanceKm null = My Grid not set.
    public class Ionosonde
    {
        public string Name { get; set; }
        public string Code { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public double? MufMhz { get; set; }
        public double? Fof2Mhz { get; set; }
        public long? MeasuredAgeSecs { get; set; }
        public long? MeasuredUnix { get; set; }
        public double? DistanceKm { get; set; }
    }

    // Same three facts as SpaceWx's own X-ray (Nexus's flux, class and R scale).
    public class XrayNow
    {
        public float XrayLong { get; set; }
        public string XrayClass { get; set; }
        public int RScale { get; set; }
    }

    // Mirrors EngineHost's RegionReportPayload (live_feeds.rs) -- the strongest region on a
    // band, with a compass heading from the operator.
    public class RegionReport
    {
        public string Region { get; set; }
        public string Octant { get; set; }
        public float BearingDeg { get; set; }
        public uint Stations { get; set; }
        public bool Bidirectional { get; set; }
    }

    // Mirrors EngineHost's BandReportPayload -- one band's nowcast, from Nexus's own
    // PropAdvisor (propagation::advisor). Tier/Confidence arrive as plain strings
    // ("Active"/"Moderate"/"Quiet"/"Closed", "Strong"/"Likely"/"Marginal") -- Nexus's own
    // ActivityTier/Confidence enums' .label() text, not re-parsed into a C# enum, since nothing
    // here needs to branch on them beyond display.
    public class BandReport
    {
        public string Band { get; set; }
        public string Tier { get; set; }
        public float Score { get; set; }
        public uint NHearMe { get; set; }
        public uint NIHear { get; set; }
        public string Confidence { get; set; }
        public string Reason { get; set; }
        public string Modeled { get; set; }
        public string ModeledReason { get; set; }
        public RegionReport BestRegion { get; set; }
    }

    // Mirrors EngineHost's BandConditionsPayload -- Nexus's plain-language "what's open now"
    // nowcast, built from the operator's own PSK Reporter reciprocal-spot window (see
    // live_feeds.rs). Always-on: no credentials or configuration needed, since mycall/mygrid
    // are already known to EngineHost at startup.
    public class BandConditionsResult
    {
        public string Headline { get; set; }
        public BandReport[] Bands { get; set; } = Array.Empty<BandReport>();
        public string[] Banners { get; set; } = Array.Empty<string>();
        public int SpotCount { get; set; }
        public bool Connected { get; set; }
        public long? LastEventAgeSecs { get; set; }
        public string Error { get; set; }
    }

    // Mirrors EngineHost's SolarHistoryPayload / SolarWindPayload (external_data.rs, 2026-10-04):
    // NOAA's daily solar indices and DSCOVR solar wind through Nexus's own fetchers. Every value
    // NOAA did not give is null -- never 0.
    public class SolarHistoryResult
    {
        public SolarDay[] Days { get; set; } = Array.Empty<SolarDay>();   // oldest first
        public long? FetchedAgeSecs { get; set; }
        public string Error { get; set; }
        // Today's sunspot count so far with its day, one day newer than Days -- Nexus 1.25's own
        // fetch and "today so far" rule (kd9taw/Nexus#523); null until read and while NOAA has no
        // row for today yet.
        public SolarDay ObservedSsn { get; set; }
    }

    public class SolarDay
    {
        public long DayUnix { get; set; }
        public float? Sfi { get; set; }
        public float? Ssn { get; set; }
    }

    // The WA7BNM contest calendar (EngineHost CONTEST_CALENDAR, Nexus's own feed adapter).
    public class ContestCalendarEvent
    {
        public string Name { get; set; }
        public long StartUnix { get; set; }
        public long EndUnix { get; set; }
        public string Url { get; set; }
    }

    public class ContestCalendarResult
    {
        public List<ContestCalendarEvent> Events { get; set; } = new List<ContestCalendarEvent>();
        public long? FetchedUnix { get; set; }   // when the list was last read successfully
        public long? TriedUnix { get; set; }     // the newest try, good or not
        public string Error { get; set; }        // why the newest try failed; null when it worked
    }

    // Nexus's contest rules: the version in force, the bundled one, a downloaded one.
    public class ContestRulesStatus
    {
        public int RulesYear { get; set; }
        public string ActiveGenerated { get; set; }
        public string BundledGenerated { get; set; }
        public string DownloadedGenerated { get; set; }
        public int DownloadedRulesYear { get; set; }
        public long CheckedUnix { get; set; }
        public bool WaitingForRestart { get; set; }
        public bool SessionActive { get; set; }
    }

    public class SolarWindResult
    {
        public float? BzNt { get; set; }
        public float? BtNt { get; set; }
        public float? SpeedKms { get; set; }
        public float? Density { get; set; }
        public long? MeasuredAgeSecs { get; set; }   // the READING's age, not the fetch's
        public bool Stale { get; set; }
        public long? FetchedAgeSecs { get; set; }
        public string Error { get; set; }
    }

    // Mirrors EngineHost's GettingOutPayload (live_feeds.rs) -- "Who hears me?": the stations that
    // reported decoding the operator, from Nexus's own propagation::getting_out (2026-10-04).
    public class GettingOutResult
    {
        public int Count { get; set; }
        public int MaxKm { get; set; }
        public HeardMe[] Reports { get; set; } = Array.Empty<HeardMe>();
        public int WindowMinutes { get; set; }
        public long? SinceUnix { get; set; }      // the Start fresh time, when one was asked for
        public int? CoveredMinutes { get; set; }   // set only when the kept reports don't reach back the whole window
        public bool Connected { get; set; }
        public long? LastEventAgeSecs { get; set; }
        public string Error { get; set; }
    }

    public class HeardMe
    {
        public string Call { get; set; }
        public string Grid { get; set; }
        public string Band { get; set; }
        public int? Snr { get; set; }              // null = not reported, never 0
        public float BearingDeg { get; set; }
        public int Km { get; set; }                // 0 with no grid = distance unknown
        public string Octant { get; set; }
        public long AgeSecs { get; set; }
    }

    // Mirrors EngineHost's DxSpotPayload -- one DX-cluster/RBN telnet spot (tempo_net::cluster).
    public class DxSpot
    {
        public string Spotter { get; set; }
        public string DxCall { get; set; }
        public double FreqKhz { get; set; }
        public string Comment { get; set; }
        public string TimeUtc { get; set; }
        public long? AgeSecs { get; set; }
        public bool Rbn { get; set; }
        public string SkimmerMode { get; set; }
    }

    // Mirrors EngineHost's DxSpotsPayload. RBN's digital skimmer feed (FT8/FT4/RTTY/PSK) is
    // ALWAYS on -- no configuration needed, mirroring official Nexus's own default -- so
    // Configured=false is a normal, complete state (RBN-only) and does NOT mean the tab will be
    // empty. Configured=true means the operator has ALSO set up an optional human DX-cluster
    // node (Options > Decode Engine) for SSB/phone and human-typed spots RBN's automated
    // skimmers don't cover. Connected reflects EITHER source being currently reachable.
    public class DxSpotsResult
    {
        public bool Configured { get; set; }
        public bool Connected { get; set; }
        public bool Stale { get; set; }
        public long? LastEventAgeSecs { get; set; }
        public DxSpot[] Spots { get; set; } = Array.Empty<DxSpot>();
    }

    public class QrzLookupResult
    {
        public bool Found { get; set; }
        public string Call { get; set; }
        public string Name { get; set; }
        public string Grid { get; set; }
        public string State { get; set; }
        public string County { get; set; }
        public string Country { get; set; }
        public int? CqZone { get; set; }
        public int? ItuZone { get; set; }
        public string QslVia { get; set; }
        public string Email { get; set; }
        public string LicenseClass { get; set; }
        public string Continent { get; set; }
    }

    public class HamQthLookupResult
    {
        public string Call { get; set; }
        public string Name { get; set; }
        public string Qth { get; set; }
        public string Grid { get; set; }
        public string State { get; set; }
        public string Country { get; set; }
        public int? Dxcc { get; set; }
        public int? CqZone { get; set; }
        public int? ItuZone { get; set; }
    }

    // Standalone client for the Nexus-backed facts EngineHost exposes beyond the FT8/FT4 engine
    // itself (release-candidate pass: "use Nexus for what it already does well" -- POTA/SOTA
    // spots, space weather, eQSL, HamQTH). Deliberately independent of WsjtxClient/Controller --
    // no ctrl reference, no WinForms -- so it's testable on its own and doesn't grow
    // WsjtxClient.Direct.cs's already-large surface for a feature that isn't part of the core
    // engine contract. Talks to the SAME control port DirectEngineClient already uses
    // (NativeEngineClient.ControlPort) -- one control server, one port, shared rather than
    // duplicated, same convention as every other Direct command.
    //
    // Not thread-safe by design, same convention as RigctldClient/DirectSendCommand: each call
    // opens and closes its own short-lived TCP connection, so concurrent calls from different
    // threads are fine as long as callers don't share a single instance's internal state (there
    // isn't any -- this class carries no fields at all).
    public class ExternalDataClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };

        // POTA/SOTA + space weather are cache-only reads on EngineHost's side (see
        // external_data.rs) -- always fast, same short timeout as SNAPSHOT.
        private const int FastTimeoutMs = 3000;
        // eQSL specifically can take up to ~60s (it builds the file server-side, per Nexus's own
        // transport comment) -- HamQTH's two-step login+lookup is much faster but shares the same
        // generous ceiling for simplicity. Real network calls, not a per-second poll, so a long
        // timeout here costs nothing during normal operation.
        private const int SlowTimeoutMs = 65_000;

        public OtaSpotsResult GetOtaSpots(out string error)
        {
            error = null;
            string json = SendCommand("OTA_SPOTS", FastTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try
            {
                return JsonSerializer.Deserialize<OtaSpotsResult>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                error = $"Could not parse OTA_SPOTS response: {ex.Message}";
                return null;
            }
        }

        // Nexus's grid -> US state table from the engine (GRID_STATES): {"DN43":"ID",...}.
        public Dictionary<string, string> GetGridStates(out string error)
        {
            error = null;
            string json = SendCommand("GRID_STATES", FastTimeoutMs);
            if (json == null || !json.StartsWith("{")) { error = json ?? "No response from engine host."; return null; }
            try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
            catch (Exception ex) { error = $"Could not parse GRID_STATES response: {ex.Message}"; return null; }
        }

        public SpaceWxResult GetSpaceWx(out string error)
        {
            error = null;
            string json = SendCommand("SPACE_WX", FastTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try
            {
                return JsonSerializer.Deserialize<SpaceWxResult>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                error = $"Could not parse SPACE_WX response: {ex.Message}";
                return null;
            }
        }

        public BandConditionsResult GetBandConditions(out string error)
        {
            error = null;
            string json = SendCommand("BAND_CONDITIONS", FastTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try
            {
                return JsonSerializer.Deserialize<BandConditionsResult>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                error = $"Could not parse BAND_CONDITIONS response: {ex.Message}";
                return null;
            }
        }

        public SolarHistoryResult GetSolarHistory(out string error) => GetJson<SolarHistoryResult>("SOLAR_HISTORY", out error);
        public SolarWindResult GetSolarWind(out string error) => GetJson<SolarWindResult>("SOLAR_WIND", out error);

        // Output to other programs: the engine's own account, as JSON, or null when it does not answer.
        internal static string WsjtxOutStatus() => SendCommand("WSJTX_OUT_STATUS", 3000);

        // WSPR window "Heard me" (2026-12-22): EngineHost asks wspr.live, up to 20 seconds.
        internal static string WsprHeardMe() => SendCommand("WSPR_HEARD_ME", 25000);

        // The calendar as EngineHost last read it (refreshed there every 15 minutes); refreshNow
        // reads the feed first (the Refresh Calendar button), which can take up to 20 seconds.
        public DxpeditionsResult GetDxpeditions(out string error) => GetJson<DxpeditionsResult>("DXPEDITIONS", out error);

        public ContestCalendarResult GetContestCalendar(bool refreshNow, out string error)
        {
            if (!refreshNow) return GetJson<ContestCalendarResult>("CONTEST_CALENDAR", out error);
            error = null;
            string json = SendCommand("CONTEST_CALENDAR_REFRESH", SlowTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try { return JsonSerializer.Deserialize<ContestCalendarResult>(json, JsonOptions); }
            catch (Exception ex) { error = $"Could not parse CONTEST_CALENDAR_REFRESH response: {ex.Message}"; return null; }
        }

        public ContestRulesStatus GetContestRulesStatus(out string error) => GetJson<ContestRulesStatus>("CONTEST_RULES_STATUS", out error);

        // Check for Rules Updates: downloads and keeps a newer rules file; it never changes the
        // rules in force (they change only when Jimmy Next starts with no contest running).
        public ContestRulesStatus CheckContestRules(out string error)
        {
            error = null;
            string reply = SendCommand("CONTEST_RULES_CHECK", SlowTimeoutMs);
            if (reply == null) { error = "No response from engine host."; return null; }
            if (reply.StartsWith("ERR ", StringComparison.Ordinal)) { error = reply.Substring(4); return null; }
            if (!reply.StartsWith("OK ", StringComparison.Ordinal)) { error = "Unexpected reply: " + reply; return null; }
            try { return JsonSerializer.Deserialize<ContestRulesStatus>(reply.Substring(3), JsonOptions); }
            catch (Exception ex) { error = $"Could not parse CONTEST_RULES_CHECK response: {ex.Message}"; return null; }
        }

        private T GetJson<T>(string command, out string error) where T : class
        {
            error = null;
            string json = SendCommand(command, FastTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try { return JsonSerializer.Deserialize<T>(json, JsonOptions); }
            catch (Exception ex) { error = $"Could not parse {command} response: {ex.Message}"; return null; }
        }

        // Nexus's path model to the station at `grid` on `band` (a second or less of work).
        public PathToResult GetPathTo(string grid, string band, bool fullModel, out string error)
        {
            error = null;
            string json = SendCommand($"PATH_TO {grid} {band} {(fullModel ? "p533" : "heuristic")}", 15_000);
            if (json == null) { error = "No response from engine host."; return null; }
            try { return JsonSerializer.Deserialize<PathToResult>(json, JsonOptions); }
            catch (Exception ex) { error = $"Could not parse PATH_TO response: {ex.Message}"; return null; }
        }

        // Nexus 1.25 Record CAT traffic (EngineHost CAT_TRACE_*): the radio-control commands and the
        // radio's answers go into nexus-diag.log for 30 minutes or 2 MB, then it ends by itself.
        // Start returns the minutes it will run, or null when the engine did not answer.
        public int? StartCatTrace()
        {
            string r = SendCommand("CAT_TRACE_START", FastTimeoutMs)?.Trim();
            return r != null && r.StartsWith("OK ") && int.TryParse(r.Substring(3), out int m) ? m : (int?)null;
        }
        public bool StopCatTrace() => SendCommand("CAT_TRACE_STOP", FastTimeoutMs)?.Trim() == "OK";
        // Seconds left while a recording runs; 0 when none is; null when the engine did not answer.
        public long? CatTraceSecondsLeft()
        {
            string r = SendCommand("CAT_TRACE_STATUS", FastTimeoutMs)?.Trim();
            if (r == "off") return 0;
            return r != null && r.StartsWith("on ") && long.TryParse(r.Substring(3), out long s) ? s : (long?)null;
        }

        // Open Spotting Network (EngineHost OSN_VIEW / OSN_DELETE_UNSENT): the status line, the
        // records the server has accepted and the outbox as it will be sent. Null when the engine
        // did not answer.
        public OsnViewResult GetOsnView()
        {
            string json = SendCommand("OSN_VIEW", FastTimeoutMs);
            if (json == null) return null;
            try { return JsonSerializer.Deserialize<OsnViewResult>(json, JsonOptions); }
            catch { return null; }
        }
        public bool DeleteOsnUnsent() => SendCommand("OSN_DELETE_UNSENT", FastTimeoutMs)?.Trim() == "OK";

        public class OsnViewResult
        {
            public string Status { get; set; }
            public int CountedSent { get; set; }
            public string Outbox { get; set; }
            // The station details as they would be posted (JSON), or null without a callsign and
            // a 4-character grid.
            public string Station { get; set; }
            // Records waiting to go: one per line of the outbox.
            public int Waiting
            {
                get
                {
                    int n = 0;
                    foreach (var line in (Outbox ?? "").Split('\n'))
                        if (line.Trim().Length > 0) n++;
                    return n;
                }
            }
        }

        public BestTimesResult GetBestTimes(string grid, string mode, bool fullModel, out string error)
        {
            error = null;
            string json = SendCommand($"BEST_TIMES {grid} {mode} {(fullModel ? "p533" : "heuristic")}", 15_000);
            if (json == null) { error = "No response from engine host."; return null; }
            try { return JsonSerializer.Deserialize<BestTimesResult>(json, JsonOptions); }
            catch (Exception ex) { error = $"Could not parse BEST_TIMES response: {ex.Message}"; return null; }
        }

        public GettingOutResult GetGettingOut(int windowMinutes, out string error, long? sinceUnix = null)
        {
            error = null;
            string json = SendCommand("GETTING_OUT " + windowMinutes + (sinceUnix != null ? " since " + sinceUnix.Value : ""), FastTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try
            {
                return JsonSerializer.Deserialize<GettingOutResult>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                error = $"Could not parse GETTING_OUT response: {ex.Message}";
                return null;
            }
        }

        public DxSpotsResult GetDxSpots(out string error)
        {
            error = null;
            string json = SendCommand("DX_SPOTS", FastTimeoutMs);
            if (json == null) { error = "No response from engine host."; return null; }
            try
            {
                return JsonSerializer.Deserialize<DxSpotsResult>(json, JsonOptions);
            }
            catch (Exception ex)
            {
                error = $"Could not parse DX_SPOTS response: {ex.Message}";
                return null;
            }
        }

        // Returns the raw ADIF InBox body (Jimmy's own AdifImporter reconciles it against the
        // local logbook, same dedup-by-dedup_key path every other ADIF import already uses --
        // EngineHost never touches Jimmy's database). sinceUnix is Jimmy's own last-synced
        // watermark for this service, same idea as its existing LoTW/Club Log refresh tracking.
        public string DownloadEqsl(string username, string password, long? sinceUnix, out string error)
        {
            error = null;
            var args = new { username, password, sinceUnix };
            string json = JsonSerializer.Serialize(args, JsonOptions);
            string resp = SendCommand("EQSL_DOWNLOAD " + json, SlowTimeoutMs);
            return ParseOkOrError(resp, out error);
        }

        // LoTW and QRZ Logbook downloads, fetched by Nexus's own code in the engine host
        // (LOTW_DOWNLOAD / QRZ_DOWNLOAD, 2026-10-02) instead of Jimmy's own HTTP clients. A first
        // full LoTW pull can take long: Nexus goes on for up to an hour while data keeps arriving
        // (1.27.0-beta.3, #791) and ends it itself, so our limit only has to be past that.
        private const int DownloadTimeoutMs = 11 * 60_000, LotwTimeoutMs = 65 * 60_000;

        public sealed class LotwDownloadResult
        {
            public string Adif { get; set; }
            public string HighWater { get; set; }   // LoTW's APP_LoTW_LASTQSL; null = keep the old one
        }

        // One year of contacts out of a whole-history download (see LotwConfirmations).
        public sealed class LotwYear
        {
            public int Year { get; set; }
            public int Newest { get; set; }
            public int Oldest { get; set; }
        }

        // since: confirmations matched since this LoTW high-water (null = everything). ownFrom:
        // instead, the own-records report (which uploads LoTW holds) from this QSO date.
        public LotwDownloadResult DownloadLotw(string username, string password, string since, DateTime? ownFrom, out string error, LotwYear year = null)
        {
            if (TestModeGuard.IsTestMode) { error = "Blocked in test mode -- no real LoTW traffic."; return null; }
            var args = new { username = (username ?? "").Trim(), password = (password ?? "").Trim(), since, ownFrom = ownFrom?.ToString("yyyy-MM-dd"), year };
            string payload = ParseOkOrError(SendCommand("LOTW_DOWNLOAD " + JsonSerializer.Serialize(args, JsonOptions), LotwTimeoutMs), out error);
            if (payload == null) return null;
            try { return JsonSerializer.Deserialize<LotwDownloadResult>(payload, JsonOptions); }
            catch (Exception ex) { error = "Could not read the LoTW download: " + ex.Message; return null; }
        }

        // How many bytes of the LoTW report now downloading have arrived; null with none running.
        public long? LotwReceivedBytes() =>
            long.TryParse(ParseOkOrError(SendCommand("LOTW_PROGRESS", FastTimeoutMs), out _), out long n) && n >= 0 ? n : (long?)null;

        internal static string LotwReceivedText(long bytes) =>
            bytes <= 0 ? "Still waiting for LoTW to answer."
            : bytes < 1_000_000 ? $"{Math.Max(1, bytes / 1000)} kilobytes received from LoTW so far."
            : $"{(bytes / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} megabytes received from LoTW so far.";

        // The whole QRZ Logbook as ADIF ("" for an empty logbook), or null with the reason.
        public string DownloadQrzLogbook(string apiKey, out string error)
        {
            if (TestModeGuard.IsTestMode) { error = "Blocked in test mode -- no real QRZ traffic."; return null; }
            var args = new { key = (apiKey ?? "").Trim() };
            string payload = ParseOkOrError(SendCommand("QRZ_DOWNLOAD " + JsonSerializer.Serialize(args, JsonOptions), DownloadTimeoutMs), out error);
            if (payload == null) return null;
            try { return JsonSerializer.Deserialize<string>(payload) ?? ""; }
            catch (Exception ex) { error = "Could not read the QRZ download: " + ex.Message; return null; }
        }

        // QRZ_LOOKUP: one QRZ XML lookup through the engine (Nexus's tempo_core::qrz).
        public QrzLookupResult LookupQrz(string username, string password, string callsign, out string error)
        {
            string json = JsonSerializer.Serialize(new { username, password, callsign }, JsonOptions);
            string resultJson = ParseOkOrError(SendCommand("QRZ_LOOKUP " + json, SlowTimeoutMs), out error);
            if (resultJson == null) return null;
            try { return JsonSerializer.Deserialize<QrzLookupResult>(resultJson, JsonOptions); }
            catch (Exception ex) { error = $"Could not parse QRZ lookup result: {ex.Message}"; return null; }
        }

        // QRZ_TEST: log in only; call is the callsign QRZ signed in.
        public bool TestQrz(string username, string password, out string call, out string error)
        {
            call = null;
            string json = JsonSerializer.Serialize(new { username, password }, JsonOptions);
            string resultJson = ParseOkOrError(SendCommand("QRZ_TEST " + json, SlowTimeoutMs), out error);
            if (resultJson == null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(resultJson))
                    call = doc.RootElement.TryGetProperty("call", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            }
            catch (JsonException) { }
            return true;
        }

        public HamQthLookupResult LookupHamQth(string username, string password, string callsign, out string error)
        {
            error = null;
            var args = new { username, password, callsign };
            string json = JsonSerializer.Serialize(args, JsonOptions);
            string resultJson = ParseOkOrError(SendCommand("HAMQTH_LOOKUP " + json, SlowTimeoutMs), out error);
            if (resultJson == null) return null;
            try
            {
                return JsonSerializer.Deserialize<HamQthLookupResult>(resultJson, JsonOptions);
            }
            catch (Exception ex)
            {
                error = $"Could not parse HamQTH lookup result: {ex.Message}";
                return null;
            }
        }

        // Our own MY_STATE / MY_CNTY for a new contact, by Nexus's rule (EngineHost OWN_LOCATION,
        // 2026-12-17): in the US and Canada only a state or province code, the county only behind
        // it; elsewhere as typed. Null for a field Nexus writes nothing in.
        public bool OwnLocation(string call, string state, string county, out string myState, out string myCnty, out string error)
        {
            myState = null; myCnty = null;
            string json = JsonSerializer.Serialize(new { call = call ?? "", state = state ?? "", county = county ?? "" }, JsonOptions);
            string payload = ParseOkOrError(SendCommand("OWN_LOCATION " + json, FastTimeoutMs), out error);
            if (error != null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    if (doc.RootElement.TryGetProperty("myState", out var s) && s.ValueKind == JsonValueKind.String) myState = s.GetString();
                    if (doc.RootElement.TryGetProperty("myCnty", out var c) && c.ValueKind == JsonValueKind.String) myCnty = c.GetString();
                }
            }
            catch (JsonException ex) { error = $"Could not parse OWN_LOCATION result: {ex.Message}"; return false; }
            return true;
        }

        // Options' QRZ Logbook "Test key" (2026-10-17): QRZ's STATUS action -- proves the key and
        // names the logbook it opens, adding nothing. owner: that logbook's callsign; count: its QSOs.
        public bool TestQrzLogbook(string apiKey, out string owner, out int count, out string error)
        {
            owner = null; count = 0;
            string json = JsonSerializer.Serialize(new { key = apiKey ?? "" }, JsonOptions);
            string payload = ParseOkOrError(SendCommand("QRZ_LOGBOOK_STATUS " + json, SlowTimeoutMs), out error);
            if (error != null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    if (doc.RootElement.TryGetProperty("owner", out var o) && o.ValueKind == JsonValueKind.String) owner = o.GetString();
                    if (doc.RootElement.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number) count = c.GetInt32();
                }
            }
            catch (JsonException) { }
            return true;
        }

        // N3FJP's TCP API, through Nexus's own handshake (EngineHost N3FJP_TEST). Adds nothing to
        // the N3FJP log. On success `program` is what N3FJP calls itself; on failure `error` is
        // "refused", "unreachable", "hostnotfound" or the reason itself.
        public bool TestN3fjp(string host, int port, out string program, out string error)
        {
            string json = JsonSerializer.Serialize(new { host = host ?? "", port }, JsonOptions);
            program = ParseOkOrError(SendCommand("N3FJP_TEST " + json, SlowTimeoutMs), out error);
            return error == null;
        }

        // Login only, no lookup spent -- mirrors QrzProvider.TestAsync's own "prove the
        // credentials work" shape, used by the Options dialog's Test Login button.
        // Station Watch through the engine's PSK Reporter connection (WATCH_CALLS / WATCH_SPOTS).
        public bool SetWatchCalls(IEnumerable<string> calls)
        {
            ParseOkOrError(SendCommand("WATCH_CALLS " + JsonSerializer.Serialize(new List<string>(calls ?? new string[0])), FastTimeoutMs), out string error);
            return error == null;
        }

        public sealed class WatchAnswer
        {
            public HashSet<string> Calls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, SpotInfo> Spots = new Dictionary<string, SpotInfo>(StringComparer.OrdinalIgnoreCase);
        }

        // Null when the engine did not answer.
        public WatchAnswer GetWatchSpots()
        {
            string payload = ParseOkOrError(SendCommand("WATCH_SPOTS", FastTimeoutMs), out _);
            if (payload == null) return null;
            try
            {
                var a = new WatchAnswer();
                using (var doc = JsonDocument.Parse(payload))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                        foreach (var c in calls.EnumerateArray()) if (c.ValueKind == JsonValueKind.String) a.Calls.Add(c.GetString());
                    if (root.TryGetProperty("spots", out var spots) && spots.ValueKind == JsonValueKind.Array)
                        foreach (var e in spots.EnumerateArray())
                        {
                            string Str(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                            double? Num(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : (double?)null;
                            string call = Str("call");
                            if (string.IsNullOrEmpty(call)) continue;
                            double? snr = Num("snr"), mhz = Num("freqMhz"), dxcc = Num("spotterDxcc"), t = Num("time");
                            a.Spots[call] = new SpotInfo
                            {
                                Band = Str("band"), Mode = Str("mode"),
                                SpotterCall = Str("spotter"), SpotterGrid = Str("spotterGrid"), SenderGrid = Str("senderGrid"),
                                Snr = snr.HasValue ? (int?)Math.Round(snr.Value) : null,
                                Frequency = mhz.HasValue ? (long?)Math.Round(mhz.Value * 1_000_000) : null,
                                SpotterDxccEntity = dxcc.HasValue && dxcc.Value > 0 ? (int?)dxcc.Value : null,
                                UtcTime = t.HasValue ? DateTimeOffset.FromUnixTimeSeconds((long)t.Value).UtcDateTime : DateTime.UtcNow,
                            };
                        }
                }
                return a;
            }
            catch (JsonException) { return null; }
        }

        // DXCC_RESOLVE: a call's DXCC number (0 for none), continent and CQ zone by Nexus's country
        // list. False when the engine did not answer. A short wait: it is asked on the decode path.
        public bool ResolveDxcc(string call, out int dxcc, out string cont, out int cqZone)
        {
            dxcc = 0; cont = null; cqZone = 0;
            string payload = ParseOkOrError(SendCommand("DXCC_RESOLVE " + (call ?? "").Trim(), 1000), out _);
            if (payload == null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("dxcc", out var d) && d.ValueKind == JsonValueKind.Number) dxcc = d.GetInt32();
                    if (root.TryGetProperty("cont", out var c) && c.ValueKind == JsonValueKind.String) cont = c.GetString();
                    if (root.TryGetProperty("cqZone", out var z) && z.ValueKind == JsonValueKind.Number) cqZone = z.GetInt32();
                    return true;
                }
            }
            catch (JsonException) { return false; }
        }

        // LOTW_USER: whether a call is a LoTW user by Nexus's rule (uploaded within 365 days) and its
        // last upload date. False when the engine did not answer. A short wait: Smart Mode asks it.
        public bool LotwUser(string call, out bool user, out DateTime? lastUpload)
        {
            user = false; lastUpload = null;
            string payload = ParseOkOrError(SendCommand("LOTW_USER " + (call ?? "").Trim(), 1000), out _);
            if (payload == null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    var root = doc.RootElement;
                    user = root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.True;
                    if (root.TryGetProperty("lastUpload", out var d) && d.ValueKind == JsonValueKind.String
                        && DateTime.TryParseExact(d.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                               System.Globalization.DateTimeStyles.AssumeLocal, out DateTime dt))
                        lastUpload = dt;
                    return true;
                }
            }
            catch (JsonException) { return false; }
        }

        // LOTW_USERS_STATUS / LOTW_USERS_REFRESH: how many calls the engine's LoTW user list holds and
        // when it was last checked (UTC). Refresh downloads ARRL's list only when it is newer.
        public bool LotwUsersStatus(out int count, out DateTime fetchedUtc) =>
            ParseLotwStatus(ParseOkOrError(SendCommand("LOTW_USERS_STATUS", FastTimeoutMs), out _), out count, out fetchedUtc);

        public bool RefreshLotwUsers(out int count, out DateTime fetchedUtc, out string error) =>
            ParseLotwStatus(ParseOkOrError(SendCommand("LOTW_USERS_REFRESH", SlowTimeoutMs), out error), out count, out fetchedUtc);

        private static bool ParseLotwStatus(string payload, out int count, out DateTime fetchedUtc)
        {
            count = 0; fetchedUtc = DateTime.MinValue;
            if (payload == null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number) count = c.GetInt32();
                    if (root.TryGetProperty("fetchedAt", out var f) && f.ValueKind == JsonValueKind.Number && f.GetInt64() > 0)
                        fetchedUtc = DateTimeOffset.FromUnixTimeSeconds(f.GetInt64()).UtcDateTime;
                    return true;
                }
            }
            catch (JsonException) { return false; }
        }

        // CALLOOK_LOOKUP: Nexus's callook.info lookup of one US call. True when callook.info
        // answered (state/name null: not a US call or not licensed); false when it did not.
        public bool LookupCallook(string call, out string state, out string name, out string error)
        {
            state = null; name = null;
            string payload = ParseOkOrError(SendCommand("CALLOOK_LOOKUP " + (call ?? "").Trim(), 20_000), out error);
            if (payload == null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    string Text(string k) => doc.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    state = Text("state"); name = Text("name");
                    return true;
                }
            }
            catch (JsonException) { error = "Unexpected response from engine host."; return false; }
        }

        // CLUBLOG_TEST: Nexus's read-only Club Log sign-in check -- nothing is uploaded.
        public bool TestClubLog(string email, string password, string callsign, string appKey, out string error)
        {
            var args = new { email, password, callsign, appKey };
            string json = JsonSerializer.Serialize(args, JsonOptions);
            ParseOkOrError(SendCommand("CLUBLOG_TEST " + json, SlowTimeoutMs), out error);
            return error == null;
        }

        // CAT_TEST: Nexus's Test CAT. True when the radio answered; detail is Nexus's own words.
        public bool TestCat(out string detail, out string error)
        {
            detail = null;
            string payload = ParseOkOrError(SendCommand("CAT_TEST", 30_000), out error);
            if (payload == null) return false;
            try
            {
                using (var doc = JsonDocument.Parse(payload))
                {
                    detail = doc.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : null;
                    return doc.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                }
            }
            catch (JsonException) { error = "Unexpected response from engine host."; return false; }
        }

        public bool TestHamQth(string username, string password, out string error)
        {
            var args = new { username, password };
            string json = JsonSerializer.Serialize(args, JsonOptions);
            ParseOkOrError(SendCommand("HAMQTH_TEST " + json, SlowTimeoutMs), out error);
            return error == null;
        }

        // "OK <payload>" -> payload (trimmed leading space); "ERR <message>" -> error set,
        // returns null; anything else (no response, garbled) -> generic error, returns null.
        private static string ParseOkOrError(string resp, out string error)
        {
            error = null;
            if (resp == null) { error = "No response from engine host."; return null; }
            if (resp.StartsWith("OK", StringComparison.Ordinal))
                return resp.Length > 2 ? resp.Substring(3) : "";
            if (resp.StartsWith("ERR", StringComparison.Ordinal))
            {
                error = resp.Length > 4 ? resp.Substring(4) : "Unknown error.";
                return null;
            }
            error = resp.Length == 0 ? "The engine ended the request without an answer." : "Unexpected response from engine host.";
            return null;
        }

        // Same one-connection-per-command shape as DirectSendCommand (WsjtxClient.Direct.cs) --
        // deliberately not shared code with it (that method is private to WsjtxClient and this
        // class is intentionally standalone), but the same bounded-timeout, never-throws
        // discipline, since a hung/slow engine host must never hang the caller either.
        internal static int? TestControlPortOverride;

        internal static string SendCommand(string command, int timeoutMs)
        {
            using (var client = new TcpClient())
            {
                // Codex Audit 02/03 findings (OTA refresh in-flight exception wedge): everything
                // from the connect attempt through the read loop is now inside ONE try, closed by
                // the single catch-all below -- Codex Audit 03 finding 6 confirmed the earlier,
                // narrower fix (connect-only, plus a Write catch that only caught IOException) was
                // incomplete: client.GetStream() sat outside any try at all, and
                // client.Client.Shutdown() can throw SocketException, which does NOT derive from
                // IOException in .NET, so it slipped past that catch clause too. Any of those
                // throwing escaped SendCommand entirely -- straight out of GetOtaSpots/
                // GetBandConditions/GetDxSpots/GetSpaceWx and the Task.Run body around them in
                // OtaSpotsWindow, before SafeBeginInvoke could ever run and reset the relevant
                // _xxxInFlight guard, wedging that tab's refresh forever (the exact class of bug
                // the connect-phase fix addressed one release ago, just reachable from later in
                // the same call). This makes SendCommand genuinely never-throw for any reason,
                // matching DirectSendCommandSafe's own "any exception becomes an ordinary null
                // response" contract (WsjtxClient.Direct.cs).
                try
                {
                    var connectTask = client.ConnectAsync(System.Net.IPAddress.Loopback, TestControlPortOverride ?? NativeEngineClient.ControlPort).ObserveFault();
                    if (!connectTask.Wait(Math.Min(timeoutMs, 3000)) || !client.Connected) return null;

                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = 3000;
                        stream.ReadTimeout = timeoutMs;
                        byte[] cmd = Encoding.UTF8.GetBytes(command + "\n");
                        stream.Write(cmd, 0, cmd.Length);
                        // Our sending side stays open (2027-01-01, KF4CCG): Windows cuts a half-closed
                        // connection off after 120 seconds, which lost every answer slower than that.

                        using (var ms = new MemoryStream())
                        {
                            byte[] buf = new byte[8192];
                            int n;
                            try
                            {
                                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                                    ms.Write(buf, 0, n);
                            }
                            catch (IOException)
                            {
                                // Read timeout or connection reset -- best-effort, matches
                                // DirectSendCommand's own tolerance. Deliberately its own narrow
                                // catch, not folded into the outer one below: a read that times
                                // out after already receiving SOME data should still return that
                                // partial response, not be treated as a total failure.
                            }
                            return Encoding.UTF8.GetString(ms.ToArray()).TrimEnd('\r', '\n');
                        }
                    }
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }
    }
}
