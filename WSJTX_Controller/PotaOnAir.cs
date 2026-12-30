using System;
using System.Collections.Generic;
using System.Linq;

namespace WSJTX_Controller
{
    // What was known about a POTA activator while working it (KC1QXL/WA9TT, 2026-12-30: listed
    // and picked from a spot, but the spot was gone two minutes later when the contact was
    // logged, and his CQ POTA heard during our calls was not kept -- logged with no POTA, no
    // park, and listed again at his next CQ POTA). Two facts, by station and band:
    //   - the parks it was spotted at when it was picked and when we began calling it;
    //   - when it was last heard calling CQ POTA.
    // An activator may be in several parks at once; one contact counts for each of them.
    internal sealed class PotaOnAir
    {
        // Parks kept from a pick are used by a contact logged within this long.
        internal static readonly TimeSpan KeepParks = TimeSpan.FromHours(1);

        private sealed class Kept
        {
            public string Band;
            public DateTime Utc;
            public List<OtaSpot> Parks;
        }

        private readonly Dictionary<string, Kept> _picked = new Dictionary<string, Kept>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Band, DateTime Utc)> _cqPota = new Dictionary<string, (string, DateTime)>(StringComparer.OrdinalIgnoreCase);

        private static bool SameBand(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        internal void HeardCqPota(string call, string band, DateTime utc)
        {
            if (!string.IsNullOrEmpty(call) && !string.IsNullOrEmpty(band)) _cqPota[ParkChoices.CallKey(call)] = (band, utc);
        }

        // Picked, or our calls to it begin. A fresh spot replaces what was kept, so an activator
        // who moved while waiting in Smart Mode is at the new park only.
        internal void Picked(string call, string band, DateTime utc)
        {
            if (string.IsNullOrEmpty(call) || string.IsNullOrEmpty(band)) return;
            var parks = StationLocation.SpotParks(call, band, utc);
            if (parks.Count > 0) _picked[ParkChoices.CallKey(call)] = new Kept { Band = band, Utc = utc, Parks = parks };
        }

        // Every park it is spotted at now or was when picked, newest spot first, each once.
        internal List<OtaSpot> Parks(string call, string band, DateTime utc)
        {
            var parks = StationLocation.SpotParks(call, band, utc);
            if (_picked.TryGetValue(ParkChoices.CallKey(call), out var k) && SameBand(k.Band, band) && utc - k.Utc <= KeepParks)
                parks.AddRange(k.Parks);
            return parks.GroupBy(s => s.Reference.Trim().ToUpperInvariant())
                .Select(g => g.OrderByDescending(s => s.SpotTimeUnix ?? 0).First())
                .OrderByDescending(s => s.SpotTimeUnix ?? 0).ToList();
        }

        internal bool CalledCqPota(string call, string band, DateTime utc) =>
            _cqPota.TryGetValue(ParkChoices.CallKey(call), out var c) && SameBand(c.Band, band) && utc - c.Utc <= StationLocation.SuggestWithin;

        internal void Logged(string call) => _picked.Remove(ParkChoices.CallKey(call));
    }
}
