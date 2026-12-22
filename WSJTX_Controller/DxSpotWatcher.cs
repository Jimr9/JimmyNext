using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // Last-known reception report for one watched callsign.
    public class SpotInfo
    {
        public string Band;
        public string Mode;
        public DateTime UtcTime;
        public string SpotterCall;
        public string SpotterGrid;
        // Signal report (dB) the spotter heard the watched station at -- null if not reported.
        public int?   Snr;
        // The watched station's own grid square, as PSK Reporter has it.
        public string SenderGrid;
        // Exact frequency in Hz -- null if not reported.
        public long?  Frequency;
        // The spotter's DXCC entity number, by Nexus's country list (2026-12-17; was PSK
        // Reporter's own "ra"). Null when the spotter's call places it nowhere.
        public int?   SpotterDxccEntity;
    }

    // Station Watch's reports (2026-12-17): the engine follows the watched calls on its own PSK
    // Reporter connection -- the one it already keeps for who hears us -- instead of a second
    // MQTT connection of Jimmy's. This class sends the list (WATCH_CALLS) and reads each call's
    // newest report (WATCH_SPOTS) every 5 seconds; the list is sent again whenever the engine
    // does not hold it (a restarted engine starts empty).
    //
    // Updated fires on a timer thread -- subscribers must marshal back to the UI thread (e.g.
    // Control.BeginInvoke) before touching any control.
    public class DxSpotWatcher : IDisposable, ILookupProvider
    {
        public string SourceName => "DX Spot Watch";
        public bool   IsEnabled  => true;

        private readonly Dictionary<string, SpotInfo> _lastSpots = new Dictionary<string, SpotInfo>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new object();
        private readonly Timer _poll;
        private int _polling;

        // Raised whenever any watched call's last-seen data changes, or the watch list itself
        // changes. Fires on a timer thread -- see class remarks above.
        public event Action Updated;

        public DxSpotWatcher()
        {
            _poll = new Timer(_ => Poll(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }

        // The calls to watch. Safe to call repeatedly (e.g. every Options save); the engine is told
        // at the next poll. Returns a Task for its callers' fire-and-observe use.
        public Task UpdateWatchList(HashSet<string> calls)
        {
            lock (_lock)
            {
                _desired = new HashSet<string>(calls ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
                foreach (var gone in _lastSpots.Keys.Where(k => !_desired.Contains(k)).ToList()) _lastSpots.Remove(gone);
            }
            Updated?.Invoke();
            Task.Run(Poll);
            return Task.CompletedTask;
        }

        private void Poll()
        {
            if (TestModeGuard.IsTestMode || Interlocked.Exchange(ref _polling, 1) == 1) return;
            try
            {
                HashSet<string> desired;
                lock (_lock) desired = _desired;
                var client = new ExternalDataClient();
                var answer = client.GetWatchSpots();
                if (answer == null) return;   // engine not answering: try again at the next poll
                if (!answer.Calls.SetEquals(desired))
                {
                    client.SetWatchCalls(desired);
                    return;
                }
                bool changed = false;
                lock (_lock)
                {
                    foreach (var kv in answer.Spots)
                    {
                        if (!_desired.Contains(kv.Key)) continue;
                        if (_lastSpots.TryGetValue(kv.Key, out var old) && old.UtcTime >= kv.Value.UtcTime) continue;
                        _lastSpots[kv.Key] = kv.Value;
                        changed = true;
                    }
                }
                if (changed) Updated?.Invoke();
            }
            catch { /* a background feature: a failed poll waits for the next one */ }
            finally { Interlocked.Exchange(ref _polling, 0); }
        }

        // Even/Odd transmit-period parity for a spot, derived the same way Jimmy
        // already computes it for its own live decodes (WsjtxClient.IsEvenPeriod) --
        // FT4's period is irregular (four ~7-second windows per 30s) so it's
        // special-cased identically; every other mode (FT8 being the overwhelming
        // majority of PSKReporter spots) uses the standard 15-second period
        // division. This is a display-only field with no award/logic consequences
        // (unlike the live-decode version), so modes outside FT8/FT4 (e.g. WSPR,
        // whose own 2-minute cycle isn't a simple even/odd split) just fall through
        // to the same 15-second division as a best-effort label, not a precise one.
        public static bool IsEvenPeriod(DateTime utcTime, string mode)
        {
            // Fix, 2026-09-14 (Stage 7c timing audit): the FT4 window table now lives in the one
            // shared WsjtxClient.IsFt4EvenWindow, no longer duplicated here and in
            // WsjtxClient's own instance IsEvenPeriod independently.
            if (string.Equals(mode, "FT4", StringComparison.OrdinalIgnoreCase))
            {
                int secPastMinute = (int)(utcTime.TimeOfDay.TotalSeconds % 60);
                return WsjtxClient.IsFt4EvenWindow(secPastMinute);
            }
            if (string.Equals(mode, "FT2", StringComparison.OrdinalIgnoreCase))
                return WsjtxClient.IsFt2EvenWindow((int)(utcTime.TimeOfDay.TotalSeconds % 60));
            int secPastHour = (int)(utcTime.TimeOfDay.TotalSeconds % 3600);
            return (secPastHour / 15) % 2 == 0;
        }

        // Snapshot for rendering: one entry per currently-watched call, alphabetical -- a
        // screen-reader-navigated list should have a stable order, not reshuffle every time one
        // entry updates. SpotInfo is null for calls not yet seen this session.
        public List<KeyValuePair<string, SpotInfo>> Snapshot()
        {
            lock (_lock)
            {
                var calls = new List<string>(_desired);
                calls.Sort(StringComparer.OrdinalIgnoreCase);
                return calls
                    .Select(c => new KeyValuePair<string, SpotInfo>(c, _lastSpots.TryGetValue(c, out var s) ? s : null))
                    .ToList();
            }
        }

        // Dictionary lookup only, already lock-protected -- safe for the
        // per-decode hot path. Only ever contributes for calls actually on the
        // watch list; a no-op for everything else.
        public void Contribute(LookupRecord record, string call)
        {
            SpotInfo spot;
            lock (_lock)
            {
                if (!_lastSpots.TryGetValue(call, out spot)) return;
            }
            record.LastSpot = spot;
            record.Sources.Add(SourceName);
        }

        public void Dispose()
        {
            _poll.Dispose();
        }
    }
}
