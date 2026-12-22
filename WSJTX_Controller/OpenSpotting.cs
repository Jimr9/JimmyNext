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

        public const string ConsentedKey = "osnConsented";

        public static volatile bool TakePart;
        public static volatile bool ShowScores;
        // Nexus's OsnSettings.consented (2026-12-10): the operator answered Yes to "What taking part
        // sends". Set once, never cleared by turning the switches off, so it is asked only once.
        // A settings file from before the question with a switch on counts as an earlier yes
        // (Nexus's count_an_earlier_osn_yes ruling): see Load.
        public static volatile bool Consented;

        public static void Load(Func<string, string> read)
        {
            TakePart = read(TakePartKey) == "True";
            ShowScores = read(ShowScoresKey) == "True";
            string c = read(ConsentedKey);
            Consented = c == null || c.Length == 0 ? (TakePart || ShowScores) : c == "True";
        }

        // Nexus 1.26.1's "What taking part sends" and "What is sent and kept, in full", in its words,
        // for Jimmy Next: Jimmy sends the station power from Options and has no antenna setting.
        public const string FullText =
            "The Open Spotting Network is an open amateur radio research project. It studies propagation, spotting activity "
          + "and the chance that a call to a station ends in a contact, from what operators share on FT8 and FT4. Jimmy Next can take part.\r\n\r\n"
          + "What it gives you: with Show contact chance scores on, a score for each station, the chance that calling it ends in a contact. "
          + "The scores are still being learned, so most stations show none for now. The server holds back about half of the scores it has, "
          + "so that calls made with and without a score can be compared; a held-back score looks exactly like no score.\r\n\r\n"
          + "What either switch sends: about once a minute Jimmy Next sends your callsign, 4-character grid, band and mode, and the callsigns "
          + "you are decoding with how strongly each is heard, to ask for scores. The server keeps them with its copy of each reply for eight days; "
          + "after that, only the part for a station you called, for as long as that call's record.\r\n\r\n"
          + "What Share how my calls end also sends: each time you call a station at least twice, Jimmy Next writes one record and later sends it. "
          + "It carries your callsign, when you first called, the band and mode, your 4-character grid, the station you called, how strongly you "
          + "last decoded it, how many times you transmitted, who started the contact, the score you had for that station and whether you could "
          + "see it, whether a contact was made within ten minutes and whether it was logged, and the program's name and version. "
          + "Records are sent at most every five minutes.\r\n\r\n"
          + "A contact counts when it is logged, or when the other station ends the exchange with RR73, RRR or 73 to you; the record says which. "
          + "Each record carries your callsign, so it shows when you were on the air and whom you called.\r\n\r\n"
          + "Station details: while records are sent, your station power and antenna from Options, Station & Operator, and the antenna settings on Options, Spotting Networks, are sent too: "
          + "the antenna as you describe it, its type, its gain, and whether it radiates all round (a vertical) or can be turned "
          + "(a beam you can turn). Anything you have not set is left out.\r\n\r\n"
          + "What is published: after each test of the score, every call made between the start of the tested version and the test is published "
          + "without your callsign: a number in its place (the same for all your calls in that test), the hour, band and mode, the score, "
          + "the signal report, whether a contact was made, and the callsign of the station you called. Published calls cannot be taken back.\r\n\r\n"
          + "Someone who compares these calls with public reception reports, or the station you called, may be able to tell which number is you, "
          + "and so see all your calls in that test. This is more likely while few operators take part.\r\n\r\n"
          + "The server sees your internet address, as any server does. With each record it stores a scrambled marker of the address instead "
          + "of the address itself: the same for one address on one day, and it cannot be turned back into the address.\r\n\r\n"
          + "Not sent: audio, your logbook or your exact location. Nothing is sent during a contest, or until Jimmy Next has your callsign "
          + "and a grid of at least 4 characters.\r\n\r\n"
          + "To stop, turn off both Share how my calls end and Show contact chance scores in Options, Spotting Networks. With both off, nothing is sent. "
          + "You can see the records waiting to be sent, and delete them, in Options, Spotting Networks.\r\n\r\n"
          + "To have your records removed, write to hello@openspotting.org and name your callsign.";

        // The outbox as shown (Nexus's maskHidden): a record whose score the operator was not shown
        // ("shown":false) has its "p" written as hidden. Only the screen changes; the file is sent as it is.
        private static readonly System.Text.RegularExpressions.Regex HiddenP =
            new System.Text.RegularExpressions.Regex(@"(?<=[{,])""p"":\s*-?[0-9.eE+-]+");
        public static string MaskHidden(string file)
        {
            var lines = (file ?? "").Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(lines[i]);
                    var r = doc.RootElement;
                    if (r.ValueKind == System.Text.Json.JsonValueKind.Object
                        && r.TryGetProperty("shown", out var shown) && shown.ValueKind == System.Text.Json.JsonValueKind.False
                        && r.TryGetProperty("p", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Number)
                        lines[i] = HiddenP.Replace(lines[i], "\"p\":hidden", 1);
                }
                catch { }   // not a record: shown as it is
            }
            return string.Join("\r\n", lines).Trim();
        }

        // The station details line, read from the bytes that would be posted: "Power 100 W. No antenna."
        public static string StationText(string station)
        {
            if (string.IsNullOrWhiteSpace(station))
                return "Nothing is sent until Jimmy Next has your callsign and a 4-character grid.";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(station);
                var r = doc.RootElement;
                string power = r.TryGetProperty("powerW", out var w) && w.ValueKind == System.Text.Json.JsonValueKind.Number
                    ? $"Power {w.GetDouble():0.##} W." : "No power set.";
                string ant = "No antenna.";
                if (r.TryGetProperty("antenna", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    var parts = new List<string>();
                    string Str(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                    string note = Str("note"), kind = Str("kind"), dir = Str("direction");
                    if (!string.IsNullOrWhiteSpace(note)) parts.Add(note.Trim());
                    if (kind != null)
                    {
                        int i = Array.FindIndex(NativeEngineSettings.AntennaKinds, k => k.Kind == kind);
                        parts.Add(i >= 0 ? NativeEngineSettings.AntennaKinds[i].Name : kind);
                    }
                    if (a.TryGetProperty("gainDbi", out var g) && g.ValueKind == System.Text.Json.JsonValueKind.Number)
                        parts.Add($"{g.GetDouble():0.#} dBi");
                    if (dir == "omni") parts.Add("all round");
                    else if (dir == "rotatable") parts.Add("can be turned");
                    ant = "Antenna: " + string.Join(", ", parts) + ".";
                }
                return $"{power} {ant}";
            }
            catch { return station.Trim(); }
        }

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
