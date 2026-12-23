using System;
using System.Collections.Generic;
using System.Linq;

namespace WSJTX_Controller
{
    // WSPR (2026-12-22): the two lists in the WSPR window, kept apart from the FT station list.
    // Heard: beacons decoded here, one row per call per band, newest first.
    // Heard me: who reported our beacon, from wspr.live (EngineHost WSPR_HEARD_ME).
    internal sealed class WsprStation
    {
        public string Call, Grid, Band;
        public int Snr;
        public DateTime LastUtc;
        public int Times;
    }

    internal sealed class WsprHeardList
    {
        private readonly Dictionary<string, WsprStation> _byKey = new Dictionary<string, WsprStation>(StringComparer.OrdinalIgnoreCase);

        // True the first time this call is heard on this band this session (the one time it is
        // spoken); a repeat only refreshes the row.
        public bool Add(string call, string grid, int snr, string band, DateTime utc)
        {
            if (string.IsNullOrWhiteSpace(call)) return false;
            string key = call + "|" + band;
            if (_byKey.TryGetValue(key, out var s))
            {
                s.Snr = snr;
                s.LastUtc = utc;
                s.Times++;
                if (!string.IsNullOrEmpty(grid)) s.Grid = grid;
                return false;
            }
            _byKey[key] = new WsprStation { Call = call, Grid = grid, Snr = snr, Band = band, LastUtc = utc, Times = 1 };
            return true;
        }

        public void Clear() => _byKey.Clear();

        public int Count => _byKey.Count;

        public List<WsprStation> Newest() => _byKey.Values.OrderByDescending(s => s.LastUtc).ToList();

        // "K1ABC, FN42, 1200 mi, 45°, -18 dB, 20m, 14:32 UTC" -- the station list's own
        // distance-and-direction wording (WsjtxClient.Display.cs distAz).
        public static string RowText(WsprStation s, string myGrid)
        {
            var parts = new List<string> { s.Call };
            if (!string.IsNullOrEmpty(s.Grid)) parts.Add(s.Grid);
            string dist = DistanceText(myGrid, s.Grid);
            if (dist != null) parts.Add(dist);
            parts.Add($"{s.Snr} dB");
            parts.Add(s.Band);
            parts.Add(Clock(s.LastUtc));
            return string.Join(", ", parts);
        }

        // "14:30 UTC", or in the operator's own zone when Options asks for it ("08:30 CST"):
        // DisplayTime, as every other window shows times.
        public static string Clock(DateTime utc)
        {
            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            var zone = DisplayTime.Zone;
            var t = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            return t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " " + DisplayTime.Abbreviation(utc, zone);
        }

        public static string DistanceText(string myGrid, string theirGrid)
        {
            if (string.IsNullOrEmpty(myGrid) || string.IsNullOrEmpty(theirGrid)) return null;
            var da = GeoMath.DistanceAndAzimuth(myGrid, theirGrid);
            if (!da.HasValue) return null;
            int az = (int)Math.Round(da.Value.azimuthDeg) % 360;
            if (az < 0) az += 360;
            return $"{DistanceUnits.FromKm(da.Value.distanceKm)}{DistanceUnits.ShortName}, {az}°";
        }

        // Spoken once per new station: "K1ABC, 1200 mi, minus 18" is built by the template;
        // this is the distance part only, or empty when the grid is unknown.
        public static string SpokenDistance(string myGrid, string theirGrid)
        {
            if (string.IsNullOrEmpty(myGrid) || string.IsNullOrEmpty(theirGrid)) return "";
            var da = GeoMath.DistanceAndAzimuth(myGrid, theirGrid);
            if (!da.HasValue) return "";
            return $"{DistanceUnits.FromKm(da.Value.distanceKm)} {DistanceUnits.LongName}";
        }

        // One "Heard me" report (EngineHost WSPR_HEARD_ME row), newest first by the caller.
        public static string HeardMeRowText(string rxCall, string rxGrid, int? snr, string band, long unixTime, string myGrid)
        {
            var parts = new List<string> { rxCall };
            if (!string.IsNullOrEmpty(rxGrid)) parts.Add(rxGrid);
            string dist = DistanceText(myGrid, rxGrid);
            if (dist != null) parts.Add(dist);
            if (snr.HasValue) parts.Add($"{snr.Value} dB");
            if (!string.IsNullOrEmpty(band)) parts.Add(band);
            parts.Add(Clock(DateTimeOffset.FromUnixTimeSeconds(unixTime).UtcDateTime));
            return string.Join(", ", parts);
        }
    }
}
