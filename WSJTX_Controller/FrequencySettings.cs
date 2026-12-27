using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // A single calling-frequency entry: which mode it's for, its frequency in kHz, an optional
    // hotkey that jumps straight to it (retunes and switches mode if needed), and (T18 fix,
    // 2026-08-23) the logical sideband/data-mode to command the radio into when this entry is
    // selected.
    public class FrequencyEntry
    {
        public string Mode { get; set; }        // "FT8", "FT4" or "FT2"
        // kHz, to the tenth (2026-12-26): Nexus's 40 m FT4 dial is 7047.5.
        public decimal FreqKHz { get; set; }
        // A default row follows Nexus's own dial for its band and mode (WsjtxClient's FT_BANDPLAN,
        // with Nexus's 60 m rule for the station's call); a typed one keeps what the operator
        // set. Rows saved before 2026-12-26 load as typed: nobody's frequency moves by itself
        // until Options > Frequencies' Reset this band / Reset all frequencies.
        public bool IsDefault { get; set; }
        // The band's main frequency for this mode (where band keys, band up and down and a return
        // from another protocol go), chosen by the operator; at most one per band and mode.
        public bool IsMain { get; set; }
        public Keys Hotkey { get; set; } = Keys.None;
        // T18 fix, 2026-08-23 (CONFIRMED bug -- Jimmy test fix list item 17-18): FrequencyEntry
        // previously had no way to represent sideband at all -- RetuneBand (WsjtxClient.
        // BandAudio.cs) hardcoded the literal "USB" for every single entry regardless of band,
        // matching Nexus's own "force USB-side PKTUSB for Digital operation" convention
        // (settings.rs's own comment) but leaving no way to configure the rare rig/wiring
        // combination that genuinely needs something else. "USB" is the default for every
        // existing/migrated entry -- preserves the exact previous behavior for anyone who never
        // touches this new field. Values: "USB" or "LSB" (matches the exact literal strings
        // Engine::set_frequency/settings.rs's own rig_mode_on_sideband already expects verbatim
        // -- see WsjtxClient.Direct.cs's own DirectSetFrequency comment).
        public string Sideband { get; set; } = "USB";

        public FrequencyEntry Clone() => new FrequencyEntry { Mode = Mode, FreqKHz = FreqKHz, Hotkey = Hotkey, Sideband = Sideband, IsDefault = IsDefault, IsMain = IsMain };

        internal static string KHzText(decimal kHz) => kHz.ToString("0.###", CultureInfo.InvariantCulture);
    }

    // Options > Frequencies tab, rebuilt 2026-08-12 from the old fixed one-override-per-band
    // model (a single NumericUpDown per band per mode, 22 fixed fields to tab through) into a
    // real per-band list the operator arrows through, with Add/Remove and a per-entry hotkey.
    // Replaces the 11 old fixed per-band hotkeys (HotkeyAction.Band160m..Band6m, removed
    // entirely) -- every frequency row, not just one per band, can now carry its own direct-jump
    // hotkey. No migration path for the old fixed hotkeys or the old override values: all 11 old
    // hotkeys defaulted to Keys.None (operator request: not worth the code to carry forward
    // whatever few may have been manually set).
    public class FrequencySettings
    {
        // Index-aligned with WsjtxClient.bands (11: 160/80/60/40/30/20/17/15/12/10/6). Empty for
        // a band the operator has never customized -- WsjtxClient.BandAudio.cs's bandToFreq()
        // falls back to WsjtxClient.FreqsDictDefaults in that case, so this class never needs to
        // duplicate those built-in values itself. When non-empty, kept sorted ascending by
        // FreqKHz; the FIRST entry matching the current mode is that band's primary/canonical
        // frequency (what Band Up/Down/SelectBand tune to) -- every other entry is a direct-jump
        // extra, reachable only via its own assigned hotkey (WsjtxClient.SelectFrequency).
        public List<FrequencyEntry>[] Bands { get; } = InitBands();

        private static List<FrequencyEntry>[] InitBands()
        {
            var arr = new List<FrequencyEntry>[11];
            for (int i = 0; i < arr.Length; i++) arr[i] = new List<FrequencyEntry>();
            return arr;
        }

        public void LoadFromIni(IniFile ini)
        {
            for (int i = 0; i < Bands.Length; i++) Bands[i].Clear();
            string raw = ini.Read("freqEntries");
            if (string.IsNullOrEmpty(raw)) return;
            foreach (string entry in raw.Split(';'))
            {
                string[] parts = entry.Split(':');
                // T18 fix, 2026-08-23: 4-part legacy rows (no Sideband field yet) still load
                // fine -- Sideband simply keeps FrequencyEntry's own "USB" default, an exact,
                // silent migration with no behavior change for anyone who never touches the new
                // field. New rows are written with 5 parts (SaveToIni below).
                if (parts.Length != 4 && parts.Length != 5) continue;
                if (!int.TryParse(parts[0], out int bandIdx) || bandIdx < 0 || bandIdx >= Bands.Length) continue;
                string mode = parts[1];
                if (mode != "FT8" && mode != "FT4" && mode != "FT2") continue;
                if (!decimal.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal freqKHz) || freqKHz <= 0) continue;
                if (!int.TryParse(parts[3], out int hotkeyVal)) continue;
                string sideband = "USB";
                if (parts.Length == 5 && (parts[4] == "USB" || parts[4] == "LSB")) sideband = parts[4];
                Bands[bandIdx].Add(new FrequencyEntry { Mode = mode, FreqKHz = freqKHz, Hotkey = (Keys)hotkeyVal, Sideband = sideband });
            }
            // Which rows are default and which are main: kept in their own keys, so a row stays the
            // five fields every earlier build reads ("band:mode:kHz" each, separated by ";").
            MarkRows(ini.Read("freqDefaultRows"), e => e.IsDefault = true);
            MarkRows(ini.Read("freqMainRows"), e => e.IsMain = true);
            for (int i = 0; i < Bands.Length; i++)
                Bands[i].Sort((a, b) => a.FreqKHz.CompareTo(b.FreqKHz));
        }

        private void MarkRows(string raw, System.Action<FrequencyEntry> mark)
        {
            if (string.IsNullOrEmpty(raw)) return;
            foreach (string row in raw.Split(';'))
            {
                string[] p = row.Split(':');
                if (p.Length != 3 || !int.TryParse(p[0], out int b) || b < 0 || b >= Bands.Length) continue;
                if (!decimal.TryParse(p[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal khz)) continue;
                var e = Bands[b].Find(x => x.Mode == p[1] && x.FreqKHz == khz);
                if (e != null) mark(e);
            }
        }

        public void SaveToIni(IniFile ini)
        {
            var parts = new List<string>();
            var defaults = new List<string>();
            var mains = new List<string>();
            for (int i = 0; i < Bands.Length; i++)
                foreach (var e in Bands[i])
                {
                    string id = $"{i}:{e.Mode}:{FrequencyEntry.KHzText(e.FreqKHz)}";
                    parts.Add($"{id}:{(int)e.Hotkey}:{e.Sideband}");
                    if (e.IsDefault) defaults.Add(id);
                    if (e.IsMain) mains.Add(id);
                }
            ini.Write("freqEntries", string.Join(";", parts));
            ini.Write("freqDefaultRows", string.Join(";", defaults));
            ini.Write("freqMainRows", string.Join(";", mains));
        }

        // A band's main row for a mode: the one the operator marked main, else the default row,
        // else the lowest (the rows are kept sorted). null when the band has no row for it.
        internal static FrequencyEntry MainFor(List<FrequencyEntry> band, string mode)
        {
            if (band == null) return null;
            return band.Find(e => e.Mode == mode && e.IsMain)
                ?? band.Find(e => e.Mode == mode && e.IsDefault)
                ?? band.Find(e => e.Mode == mode);
        }
    }
}
