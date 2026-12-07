using System;
using System.Collections.Generic;
using System.Linq;

namespace WSJTX_Controller
{
    // The Open Spotting Network (Nexus 1.26.0-beta.6; operator, 2026-12-06): Jimmy's two switches
    // and the scores the engine host hands over in each snapshot (osnScores). Every rule about what
    // is sent and when -- the four-character locator only, nothing during a contest, nothing with
    // both switches off -- is Nexus's own, run by EngineHost (osn_host.rs). Jimmy only turns the
    // switches and shows the scores: the "Contact chance" row field and the "Best contact chance
    // first" sort, both hidden while Show scores is off (they keep their place for when it is on).
    internal static class OpenSpotting
    {
        public const string TakePartKey = "osnTakePart";
        public const string ShowScoresKey = "osnShowScores";
        // The row field and the sort entry (RowDisplayOrderDlg, RankOrderDlg).
        public const string RowField = "score";

        public static volatile bool TakePart;
        public static volatile bool ShowScores;

        // Base call -> chance (0..1) on the engine's current band. Replaced whole on each snapshot,
        // never changed in place, so the UI thread can read it while the poll thread swaps it.
        private static volatile Dictionary<string, double> _scores = new Dictionary<string, double>();

        // The snapshot's osnScores (EngineHost already sends only this band's, and none unless
        // Show scores is on).
        public static void ApplyScores(IEnumerable<DirectOsnScore> scores)
        {
            var next = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (scores != null)
                foreach (var s in scores)
                    if (!string.IsNullOrWhiteSpace(s?.Call) && s.P >= 0 && s.P <= 1)
                        next[BaseCall(s.Call)] = s.P;
            _scores = next;
        }

        public static double? Chance(string call)
        {
            if (!ShowScores || string.IsNullOrWhiteSpace(call)) return null;
            return _scores.TryGetValue(BaseCall(call), out double p) ? p : (double?)null;
        }

        // The row field: ", 34%" -- nothing when the station has no score, so nothing extra is read.
        public static string RowText(string call)
        {
            var p = Chance(call);
            return p.HasValue ? $", {Math.Round(p.Value * 100)}%" : "";
        }

        // "Best contact chance first": higher first; a station with no score after every scored
        // one, and the next sort method decides among those. 0 for everyone while Show scores is
        // off, so a checked entry then changes nothing.
        public static int SortScore(string call)
        {
            if (!ShowScores) return 0;
            var p = Chance(call);
            return p.HasValue ? (int)Math.Round(p.Value * 1000) : -1;
        }

        // EngineHost's OSN_SET. The version names the program to the network ("jimmynext/<version>").
        public static string Command(bool takePart, bool showScores, string version)
        {
            string v = (version ?? "").Split('+')[0].Trim();
            if (v.Length == 0) v = "0";
            return $"OSN_SET {(takePart ? 1 : 0)} {(showScores ? 1 : 0)} {v}";
        }

        // Nexus's own base call (tempo_core::message::base_call), so a station matches the score the
        // network gave its base call: "KH8/W1AW" -> "W1AW", "W9XYZ/P" -> "W9XYZ", "<K1ABC>" -> "K1ABC".
        public static string BaseCall(string call)
        {
            string up = (call ?? "").Trim().TrimStart('<').TrimEnd('>').Trim().ToUpperInvariant();
            if (!up.Contains('/')) return up;
            bool LooksFull(string s)
            {
                int d = s.IndexOfAny("0123456789".ToCharArray());
                return d >= 0 && s.Skip(d + 1).Any(c => c >= 'A' && c <= 'Z');
            }
            var parts = up.Split('/');
            var full = parts.LastOrDefault(LooksFull);
            if (full != null) return full;
            // Rust's max_by_key: the LAST of equally long parts.
            string longest = null;
            foreach (var s in parts)
                if (s.Length > 0 && (longest == null || s.Length >= longest.Length)) longest = s;
            return longest ?? up;
        }
    }
}
