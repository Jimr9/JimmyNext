using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WSJTX_Controller
{
    // What Hamlib says a radio model can do: rigctl's own model dump (-u), which never opens a
    // port. A claim, not proof -- a value the radio really reported always outranks it.
    internal sealed class HamlibRigCaps
    {
        internal readonly HashSet<string> GetFuncs = new HashSet<string>(), SetFuncs = new HashSet<string>();
        internal readonly HashSet<string> GetLevels = new HashSet<string>(), SetLevels = new HashSet<string>();
        internal readonly HashSet<string> SetParms = new HashSet<string>();
        internal readonly List<string> Modes = new List<string>();
        internal readonly List<string> AgcSpeeds = new List<string>();
        internal readonly Dictionary<string, (double Min, double Max, double Step)> Ranges = new Dictionary<string, (double, double, double)>();
        // A radio's own extra settings, with the names Hamlib gives them.
        internal sealed class Extra { internal string Name, Type, Label; internal bool Func; internal (double Min, double Max, double Step)? Range; internal readonly List<(int Value, string Text)> Values = new List<(int, string)>(); }
        internal readonly List<Extra> Extras = new List<Extra>();
        private readonly Dictionary<string, bool> _can = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // "Can set RIT" and the like; null when the dump has no such line.
        internal string Maker, Model;
        // "Xiegu X6100"; null when the dump does not name it.
        internal string RadioName => string.IsNullOrEmpty(Model) ? null : string.IsNullOrEmpty(Maker) ? Model : $"{Maker} {Model}";

        internal bool? Can(string what) => _can.TryGetValue(what, out bool v) ? v : (bool?)null;

        // Null when the text is not a model dump, so a failed run never reads as "supports nothing".
        internal static HamlibRigCaps Parse(string dump)
        {
            var c = new HamlibRigCaps();
            string section = null;
            foreach (string raw in (dump ?? "").Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.Length > 0 && line[0] != '\t') section = line == "Extra functions:" ? "func" : line == "Extra levels:" ? "level" : null;
                else if (section != null && line.Length > 0) { c.ReadExtra(line, section == "func"); continue; }
                int colon = raw.IndexOf(':');
                if (colon < 0) continue;
                string key = raw.Substring(0, colon).Trim(), val = raw.Substring(colon + 1).Trim();
                if (key == "Get functions") Names(val, c.GetFuncs);
                else if (key == "Model name") c.Model = val;
                else if (key == "Mfg name") c.Maker = val;
                else if (key == "Set functions") Names(val, c.SetFuncs);
                else if (key == "Get level") Names(val, c.GetLevels);
                else if (key == "Set level") { Names(val, c.SetLevels); c.ReadRanges(val); }
                else if (key == "Set parameters") { Names(val, c.SetParms); c.ReadRanges(val); }
                else if (key == "Mode list" && raw[0] == 'M') c.Modes.AddRange(val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                else if (key == "AGC levels") c.ReadAgc(val);
                // E (emulated) still does it.
                else if (key.StartsWith("Can ", StringComparison.Ordinal) && val.Length > 0) c._can[key.Substring(4)] = val[0] != 'N';
            }
            return c._can.Count == 0 ? null : c;
        }

        private static bool Num(string s, out double d) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);

        // "0.05..1.0/0.01": lowest, highest and step; null where Hamlib leaves them at zero.
        private static (double, double, double)? RangeOf(string text)
        {
            int dots = text.IndexOf("..", StringComparison.Ordinal), slash = text.IndexOf('/');
            if (dots < 0 || slash < dots || !Num(text.Substring(0, dots), out double min) || !Num(text.Substring(dots + 2, slash - dots - 2), out double max)
                || !Num(text.Substring(slash + 1), out double step) || max <= min) return null;
            return (min, max, step);
        }

        private void ReadRanges(string list)
        {
            foreach (string t in list.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int p = t.IndexOf('(');
                if (p > 0 && t.EndsWith(")", StringComparison.Ordinal) && RangeOf(t.Substring(p + 1, t.Length - p - 2)) is (double, double, double) r) Ranges[t.Substring(0, p)] = r;
            }
        }

        // "0=OFF 3=SLOW 5=MEDIUM", as the speeds Nexus can ask for.
        private void ReadAgc(string list)
        {
            foreach (var (word, speed) in new[] { ("OFF", "off"), ("SLOW", "slow"), ("MEDIUM", "mid"), ("FAST", "fast"), ("AUTO", "auto") })
                if (list.Split(' ').Any(t => t.EndsWith("=" + word, StringComparison.Ordinal))) AgcSpeeds.Add(speed);
        }

        private void ReadExtra(string line, bool func)
        {
            if (!line.StartsWith("\t\t", StringComparison.Ordinal)) { Extras.Add(new Extra { Name = line.Trim(), Func = func }); return; }
            int colon = line.IndexOf(':');
            if (Extras.Count == 0 || colon < 0) return;
            var x = Extras[Extras.Count - 1];
            string key = line.Substring(0, colon).Trim(), val = line.Substring(colon + 1).Trim();
            if (key == "Type") x.Type = val;
            else if (key == "Label") x.Label = val;
            else if (key == "Range") x.Range = RangeOf(val);
            else if (key == "Values")
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(val, "(\\d+)=\"([^\"]*)\""))
                    x.Values.Add((int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value));
        }

        private static void Names(string list, HashSet<string> into)
        {
            foreach (string t in list.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int p = t.IndexOf('(');
                into.Add(p < 0 ? t : t.Substring(0, p));
            }
        }
    }

    // The transmit meters of the last transmission (or tune), kept to be read after it: the highest
    // power and ALC, and the last SWR taken with real power out, as SWR jumps while a radio starts
    // and stops. The next transmission replaces them; another band or radio clears them.
    internal sealed class TxReadings
    {
        internal double? Power, Swr, Alc;
        internal bool SwrVerified;
        private bool _sending;
        private int? _band;
        private double _dial;

        internal void Clear() { Power = Swr = Alc = null; }

        internal void Note(DirectRadioStatus r, int? band)
        {
            bool sending = r.Transmitting || r.Tuning || r.RigKeyed;
            if (sending && !_sending) { Clear(); _band = band; _dial = r.DialMhz; }
            _sending = sending;
            if (!sending)
            {
                if (r.DialMhz > 0 && (band != _band || Math.Abs(r.DialMhz - _dial) > 1)) Clear();
                return;
            }
            if (r.TxPoW is double w && w > 0) Power = Math.Max(w, Power ?? 0);
            if (r.AlcInZone is double a) Alc = Math.Max(a, Alc ?? 0);
            // With no power reading, a 1.0 after a real reading is the meter back at rest.
            if (r.TxSwr is double s && s >= 1 && (r.TxPoW == null ? s > 1 || Swr == null : (r.TxPoW > 0 && r.TxPoW >= Power * 0.3))) { Swr = s; SwrVerified = r.SwrScaleVerified; }
        }
    }

    // Everything the Radio window shows, at one moment.
    internal sealed class RadioView
    {
        internal DirectRadioStatus R;   // Nexus's report; null while there is none
        internal HamlibRigCaps Caps;    // null when not known
        // Nexus has had time to ask the radio for everything: what is still blank is not there.
        internal bool Settled;
        internal bool CatUp => R != null && R.CatOk == true;
        internal TxReadings LastTx;
        internal string Wanted;         // the mode Nexus's section calls for
        internal string Band;           // "40 meters"; null outside the bands
        internal IList<string> Bands = new string[0];
        internal IReadOnlyDictionary<string, string> Hamlib = new Dictionary<string, string>();   // read by Jimmy Next, by item Id
        internal ISet<string> HamlibUnread = new HashSet<string>();                                // asked for, and not given
        internal bool InDataMode => Wanted != null && Wanted.StartsWith("PKT", StringComparison.OrdinalIgnoreCase) || R?.RigMode != null
            && (R.RigMode.StartsWith("PKT", StringComparison.OrdinalIgnoreCase) || R.RigMode.IndexOf("DATA", StringComparison.OrdinalIgnoreCase) >= 0
                || R.RigMode.EndsWith("-D", StringComparison.OrdinalIgnoreCase));
    }

    internal enum RadioItemKind { Info, Percent, Number, Choice, OnOff }

    // One change on its way: what Nexus is sent, and what the radio should then report.
    internal sealed class RadioChange
    {
        internal RadioItem Item;
        internal object Asked;      // double, or string for a choice ("on"/"off" for a switch)
        internal string Command;
        internal string HamlibValue;
    }

    internal sealed class RadioItem
    {
        internal string Id, Name;
        internal RadioItemKind Kind;
        internal Func<DirectRadioStatus, object> Read;               // double, string, or null: not reported
        internal Func<HamlibRigCaps, bool?> Offers = c => null;      // null: Hamlib does not say
        internal Func<RadioView, string> Info;                       // Kind Info: the whole value
        internal Func<DirectRadioStatus, IList<string>> Choices = r => null;
        internal Func<DirectRadioStatus, (double Min, double Max, double Step)?> Range = r => null;
        internal string Unit = "";
        internal bool NotInDataMode, OnePressOneStep, Transmits, SetWhenUnread;
        internal bool EnterOnly;                                      // Left and Right do not change it
        internal string HamlibKind, HamlibName;                       // set through SET_HAMLIB, not Nexus's own control
        internal string HamlibLevel;                                  // whose step Hamlib may give, for one of Nexus's own levels
        internal string OnlyRead;                                     // why it is shown and not set
        internal bool JimmyReads;                                     // and read by GET_HAMLIB
        internal double? Tolerance;
        internal Func<RadioView, object> FromView;
        internal Func<RadioView, IList<string>> ViewChoices;
        internal Func<string, int> ChoiceNumber;                      // a choice Hamlib knows by number
        internal Func<string, string> Label = s => s;                 // how a choice reads in the list
        internal object Now(RadioView v) => v.R == null ? null : FromView != null ? FromView(v) : Read(v.R);
        internal IList<string> List(RadioView v) => ViewChoices != null ? ViewChoices(v) : Choices(v.R);
        internal int ConfirmSeconds = 10;                             // how long the radio has to show the change
    }

    // The Radio window's settings and their rules (2026-12-29), apart from the window so they can
    // be tested. The radio's control center: what is picked here is what the radio does, in any
    // protocol, and stays after the window closes; the next band change puts the band's own
    // frequency and mode back. Nexus's own controls go to its engine (EngineHost SET_RADIO), the
    // rest to Hamlib over Nexus's connection (SET_HAMLIB); nothing here knows any radio by name.
    internal static class RadioControls
    {
        private static object D(double? v) => v.HasValue ? (object)v.Value : null;
        private static object B(bool? v) => v.HasValue ? (v.Value ? "on" : "off") : null;
        private static Func<HamlibRigCaps, bool?> Level(string n) => c => c == null ? (bool?)null : c.GetLevels.Contains(n) || c.SetLevels.Contains(n);
        private static Func<HamlibRigCaps, bool?> Func(string n) => c => c == null ? (bool?)null : c.GetFuncs.Contains(n) || c.SetFuncs.Contains(n);
        private static Func<HamlibRigCaps, bool?> Can(string n) => c => c?.Can(n);
        private static readonly string[] OnOffChoices = { "off", "on" };

        private static RadioItem Percent(string id, string name, string level, Func<DirectRadioStatus, double?> read) => new RadioItem
        {
            Id = id, Name = name, Kind = RadioItemKind.Percent, Read = r => D(read(r)), Offers = Level(level), Range = r => (0, 1, 0.01), HamlibLevel = level,
        };
        private static RadioItem Switch(string id, string name, string func, Func<DirectRadioStatus, bool?> read) => new RadioItem
        {
            // Nexus shows a switch as asked at once and reads each one about every 21 seconds.
            Id = id, Name = name, Kind = RadioItemKind.OnOff, Read = r => B(read(r)), Offers = Func(func), Choices = r => OnOffChoices, ConfirmSeconds = 30,
        };
        private static RadioItem Number(string id, string name, string unit, Func<DirectRadioStatus, double?> read, double min, double max, double step) => new RadioItem
        {
            Id = id, Name = name, Kind = RadioItemKind.Number, Unit = unit, Read = r => D(read(r)), Range = r => (min, max, step),
        };
        private static RadioItem Show(string id, string name, Func<RadioView, string> info) => new RadioItem
        {
            Id = id, Name = name, Kind = RadioItemKind.Info, Info = info,
        };
        private static RadioItem With(this RadioItem i, Action<RadioItem> set) { set(i); return i; }

        private static IList<string> Steps(List<int> steps) =>
            steps == null ? null : new[] { "0" }.Concat(steps.Where(s => s > 0).Select(s => s.ToString(CultureInfo.InvariantCulture))).ToList();

        internal static readonly RadioItem[] Items =
        {
            new RadioItem { Id = "frequency", Name = "Frequency", Kind = RadioItemKind.Number, Unit = "MHz", EnterOnly = true, HamlibKind = "freq", Tolerance = 0.00001,
                Read = r => r.DialMhz > 0 ? D(r.DialMhz) : null },
            new RadioItem { Id = "band", Name = "Band", Kind = RadioItemKind.Choice, ConfirmSeconds = 15,
                FromView = v => v.Band ?? (v.R.DialMhz > 0 ? "outside the bands" : null), ViewChoices = v => v.Bands },
            new RadioItem { Id = "mode", Name = "Mode", Kind = RadioItemKind.Choice, EnterOnly = true, HamlibKind = "mode", ConfirmSeconds = 15,
                Read = r => string.IsNullOrEmpty(r.RigMode) ? null : r.RigMode, ViewChoices = v => v.Caps?.Modes.Count > 0 ? v.Caps.Modes : UsualModes, Label = ModeLabel },
            new RadioItem { Id = "vfo", Name = "VFO", Kind = RadioItemKind.Choice, Read = r => string.IsNullOrEmpty(r.ActiveVfo) ? null : r.ActiveVfo,
                Choices = r => new[] { "A", "B" }, Offers = Can("set VFO") },
            new RadioItem { Id = "split", Name = "Split", Kind = RadioItemKind.Number, Unit = "MHz", Read = r => D(r.SplitTxMhz ?? 0), Offers = Can("set Split VFO") },
            Number("ritHz", "RIT", "hertz", r => r.RitHz, -9990, 9990, 10).With(i => i.Offers = Can("set RIT")),
            Number("xitHz", "XIT", "hertz", r => r.XitUnsupported ? (double?)null : r.XitHz, -9990, 9990, 10).With(i => i.Offers = Can("set XIT")),
            Number("filterWidthHz", "Filter width", "hertz", r => r.FilterWidthHz, 100, 10000, 100).With(i => { i.HamlibKind = "width"; i.ConfirmSeconds = 15; }),
            new RadioItem { Id = "ifShiftHz", Name = "IF shift", Kind = RadioItemKind.Number, Unit = "hertz", HamlibKind = "level", HamlibName = "IF", ConfirmSeconds = 15,
                Read = r => r.IfShiftRange == null ? null : D(r.IfShiftHz),
                Range = r => r.IfShiftRange == null ? ((double, double, double)?)null : (r.IfShiftRange.MinHz, r.IfShiftRange.MaxHz, Math.Max(1, r.IfShiftRange.StepHz)) },
            Percent("afGain", "Volume", "AF", r => r.AfGain),
            Percent("rfGain", "RF gain", "RF", r => r.RfGain),
            Percent("squelch", "Squelch", "SQL", r => r.Squelch),
            new RadioItem { Id = "preampDb", Name = "Preamp", Kind = RadioItemKind.Choice, Unit = "dB", Offers = Level("PREAMP"),
                Read = r => r.PreampDb?.ToString(CultureInfo.InvariantCulture), Choices = r => Steps(r.PreampStepsDb) },
            new RadioItem { Id = "attDb", Name = "Attenuator", Kind = RadioItemKind.Choice, Unit = "dB", Offers = Level("ATT"),
                Read = r => r.AttDb?.ToString(CultureInfo.InvariantCulture), Choices = r => Steps(r.AttStepsDb) },
            new RadioItem { Id = "agc", Name = "AGC", Kind = RadioItemKind.Choice, Offers = Level("AGC"), Read = r => r.Agc,
                ViewChoices = v => AgcChoices(v) },
            Switch("nb", "Noise blanker", "NB", r => r.Nb),
            Switch("nr", "Noise reduction", "NR", r => r.Nr),
            Percent("nrLevel", "Noise reduction level", "NR", r => r.NrLevel),
            Switch("notch", "Automatic notch", "ANF", r => r.Notch),
            Switch("manualNotch", "Manual notch", "MN", r => r.ManualNotch),
            Number("notchFreqHz", "Manual notch frequency", "hertz", r => r.NotchFreqHz, 300, 3400, 50).With(i => i.Offers = Level("NOTCHF")),
            Contour("contour", "Contour", RadioItemKind.OnOff, "", r => B(r.Contour?.On), r => null),
            Contour("contourFreqHz", "Contour frequency", RadioItemKind.Number, "hertz", r => D(r.Contour?.FreqHz), r => r.Contour?.FreqRange),
            Contour("contourLevelDb", "Contour level", RadioItemKind.Number, "dB", r => D(r.Contour?.LevelDb), r => r.Contour?.LevelRange),
            // In line is only shown and switched out here: switching it in starts a tune-up, which
            // transmits, and has its own key and button.
            new RadioItem { Id = "tunerOut", Name = "Antenna tuner", Kind = RadioItemKind.OnOff, Read = r => B(r.Atu), Offers = Func("TUNER"),
                Choices = r => OnOffChoices, ConfirmSeconds = 15 },
            Percent("rfPower", "Transmit power", "RFPOWER", r => r.RfPower).With(i => { i.OnePressOneStep = true; i.SetWhenUnread = true; }),
            Percent("micGain", "Microphone gain", "MICGAIN", r => r.MicGain).With(i => i.OnePressOneStep = true),
            Switch("comp", "Compressor", "COMP", r => r.Comp),
            Percent("compLevel", "Compressor level", "COMP", r => r.CompLevel),
            Switch("vox", "VOX", "VOX", r => r.Vox).With(i => i.Transmits = true),
            Switch("monitor", "Transmit monitor", "MON", r => r.Monitor),
            Percent("monitorGain", "Transmit monitor level", "MONITOR_GAIN", r => r.MonitorGain),
            new RadioItem { Id = "txBw", Name = "Transmit bandwidth", Kind = RadioItemKind.Choice, Read = r => r.TxBw, Choices = r => r.TxBwSteps },
            Show("smeter", "S-meter", v => Sending(v.R) ? "shown while receiving" : v.R.SmeterDb.HasValue ? WsjtxClient.SmeterToSUnits(v.R.SmeterDb.Value) : null),
            Show("powerOut", "Power out", v => TxText(v, v.R.TxPoW, v.LastTx?.Power, w => $"{w.ToString("0.#", CultureInfo.InvariantCulture)} watts",
                v.Caps != null && !v.Caps.GetLevels.Any(l => l.StartsWith("RFPOWER_METER", StringComparison.Ordinal)))),
            Show("swr", "SWR", v => TxText(v, v.R.TxSwr, v.LastTx?.Swr, s => SwrText(s, Sending(v.R) ? v.R.SwrScaleVerified : v.LastTx.SwrVerified))),
            Show("alc", "ALC", v => TxText(v, v.R.AlcInZone, v.LastTx?.Alc, a => $"{Math.Round(a * 100)} percent")),
        };

        private static readonly string[] UsualModes = { "USB", "LSB", "CW", "CWR", "AM", "FM", "RTTY", "RTTYR", "PKTUSB", "PKTLSB" };
        private static readonly Dictionary<string, string> ModeNames = new Dictionary<string, string>
        {
            ["CWR"] = "CW reverse", ["RTTYR"] = "RTTY reverse", ["PKTUSB"] = "USB data", ["PKTLSB"] = "LSB data", ["PKTFM"] = "FM data", ["PKTAM"] = "AM data",
            ["FM-D"] = "FM data", ["AM-D"] = "AM data", ["FMN"] = "FM narrow", ["WFM"] = "FM wide", ["AMN"] = "AM narrow", ["AMS"] = "AM synchronous", ["PKTFMN"] = "FM narrow data",
        };
        private static string ModeLabel(string m) => ModeNames.TryGetValue(m, out string n) ? $"{m}, {n}" : m;

        // The speeds Hamlib lists for the model, or all of Nexus's where it lists none.
        private static IList<string> AgcChoices(RadioView v)
        {
            var list = (v.Caps?.AgcSpeeds.Count > 1 ? v.Caps.AgcSpeeds : new List<string> { "off", "slow", "mid", "fast", "auto" }).ToList();
            if (!string.IsNullOrEmpty(v.R.Agc) && !list.Contains(v.R.Agc)) list.Add(v.R.Agc);
            return list;
        }

        // Hamlib's settings that Nexus has no control for: a plain name, a unit, and a range for the
        // radios Hamlib gives none for. Percent where the unit is null.
        private static readonly (string Level, string Name, string Unit, double Min, double Max, double Step)[] MoreLevels =
        {
            ("KEYSPD", "CW speed", "words per minute", 5, 50, 1), ("CWPITCH", "CW pitch", "hertz", 300, 1000, 10),
            ("BKINDL", "Break-in delay", "tenths of a dot", 20, 130, 1), ("BKIN_DLYMS", "Break-in delay", "milliseconds", 0, 1000, 50),
            ("VOXGAIN", "VOX gain", null, 0, 1, 0.01), ("VOXDELAY", "VOX delay", "tenths of a second", 0, 20, 1), ("ANTIVOX", "Anti-VOX", null, 0, 1, 0.01),
            ("PBT_IN", "Passband tuning, inside", null, 0, 1, 0.01), ("PBT_OUT", "Passband tuning, outside", null, 0, 1, 0.01),
            ("SLOPE_LOW", "Low cut", "hertz", 0, 2400, 50), ("SLOPE_HIGH", "High cut", "hertz", 0, 5000, 100),
            ("NB", "Noise blanker level", null, 0, 1, 0.01), ("NOTCHF_RAW", "Manual notch position", null, 0, 1, 0.01),
            ("APF", "Audio peak filter level", null, 0, 1, 0.01), ("BAL", "Balance", null, 0, 1, 0.01),
            ("USB_AF", "USB audio output level", null, 0, 1, 0.1), ("USB_AF_INPUT", "USB audio input level", null, 0, 1, 0.1),
        };
        private static readonly (string Func, string Name)[] MoreFuncs =
        {
            ("FBKIN", "Full break-in"), ("SBKIN", "Semi break-in"), ("NB2", "Noise blanker 2"), ("BC", "Beat cancel"), ("BC2", "Beat cancel 2"), ("MBC", "Manual beat cancel"),
            ("APF", "Audio peak filter"), ("AIP", "Intercept point improvement"), ("FAGC", "Fast AGC"), ("LOCK", "Dial lock"), ("MUTE", "Mute"),
            ("TONE", "Repeater tone"), ("TSQL", "Tone squelch"), ("CSQL", "Digital code squelch"), ("DSQL", "Digital squelch"), ("VSC", "Voice squelch"),
            ("ARO", "Automatic repeater offset"), ("REV", "Reverse repeater"), ("AFC", "Automatic frequency control"), ("DUAL_WATCH", "Dual watch"), ("DIVERSITY", "Diversity"),
        };
        private static readonly (string Parm, string Name, string Unit, double Min, double Max, double Step)[] MoreParms =
        {
            ("BACKLIGHT", "Backlight", null, 0, 1, 0.1), ("KEYLIGHT", "Key light", null, 0, 1, 0.1), ("BEEP", "Beeps", "", 0, 1, 1), ("APO", "Automatic power off", "minutes", 0, 120, 10),
        };
        // Nexus's own lines above, meters, and a spectrum display's settings.
        private static readonly HashSet<string> NotMore = new HashSet<string>
        {
            "PREAMP", "ATT", "AF", "RF", "SQL", "NR", "RFPOWER", "MICGAIN", "COMP", "AGC", "NOTCHF", "MONITOR_GAIN", "IF", "METER", "RAWSTR", "BAND_SELECT",
        };

        private static object ReadNumber(RadioView v, string id) =>
            v.Hamlib.TryGetValue(id, out string s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? (object)d : null;

        private static RadioItem More(string kind, string name, string label, string unit, (double Min, double Max, double Step) range)
        {
            string id = kind + ":" + name;
            var (min, max, step) = range;
            bool percent = unit == null && min >= 0 && max <= 1;
            // A radio's own steps can be as fine as 1 in 255: whole percents, as elsewhere.
            step = percent ? Math.Max(step, 0.01) : step > 0 ? step : 1;
            return new RadioItem
            {
                Id = id, Name = label, Kind = percent ? RadioItemKind.Percent : RadioItemKind.Number, Unit = unit ?? "", HamlibKind = kind, HamlibName = name,
                JimmyReads = true, SetWhenUnread = true, Tolerance = percent ? Math.Max(0.03, step * 0.6) : step * 0.6,
                FromView = v => ReadNumber(v, id), Range = r => (min, max, step),
            };
        }

        private static RadioItem MoreSwitch(string kind, string name, string label)
        {
            string id = kind + ":" + name;
            return new RadioItem
            {
                Id = id, Name = label, Kind = RadioItemKind.OnOff, HamlibKind = kind, HamlibName = name, JimmyReads = true, SetWhenUnread = true,
                FromView = v => ReadNumber(v, id) is double d ? (d != 0 ? "on" : "off") : null, Choices = r => OnOffChoices,
            };
        }

        // The rest of what Hamlib says this radio can set, after the lines every radio has.
        internal static List<RadioItem> MoreFor(HamlibRigCaps caps)
        {
            var list = new List<RadioItem>();
            if (caps == null) return list;
            bool usbExtras = caps.Extras.Any(x => x.Name.StartsWith("USB_AUDIO_", StringComparison.Ordinal));
            foreach (var l in MoreLevels)
            {
                if (!caps.SetLevels.Contains(l.Level) || (l.Level == "NOTCHF_RAW" && caps.SetLevels.Contains("NOTCHF"))
                    || (usbExtras && l.Level.StartsWith("USB_AF", StringComparison.Ordinal))) continue;
                var item = More("level", l.Level, l.Name, l.Unit, caps.Ranges.TryGetValue(l.Level, out var r) ? r : (l.Min, l.Max, l.Step));
                // Hamlib 4.7.1's rigctld crashes when CW speed is set on the radios it has no range
                // for (all the Xiegu models), and the radio is lost with it.
                if (l.Level == "KEYSPD" && !caps.Ranges.ContainsKey(l.Level)) { item.OnlyRead = "Hamlib can't set it on this radio"; item.SetWhenUnread = false; }
                list.Add(item);
            }
            foreach (string l in caps.SetLevels.OrderBy(x => x, StringComparer.Ordinal))
                if (!NotMore.Contains(l) && !l.StartsWith("SPECTRUM", StringComparison.Ordinal) && MoreLevels.All(m => m.Level != l) && caps.Ranges.TryGetValue(l, out var r))
                    list.Add(More("level", l, l.Substring(0, 1) + l.Substring(1).ToLowerInvariant().Replace('_', ' '), null, r));
            foreach (var f in MoreFuncs) if (caps.SetFuncs.Contains(f.Func)) list.Add(MoreSwitch("func", f.Func, f.Name));
            foreach (var x in caps.Extras)
            {
                string label = string.IsNullOrEmpty(x.Label) ? x.Name : x.Label, kind = x.Func ? "func" : "level", id = kind + ":" + x.Name;
                if (x.Type == "CHECKBUTTON") list.Add(MoreSwitch(kind, x.Name, label));
                else if (x.Type == "NUMERIC" && x.Range.HasValue) list.Add(More(kind, x.Name, label, x.Range.Value.Max <= 1 ? null : "", x.Range.Value));
                else if (x.Type == "COMBO" && x.Values.Count > 0)
                    list.Add(new RadioItem
                    {
                        Id = id, Name = label, Kind = RadioItemKind.Choice, HamlibKind = kind, HamlibName = x.Name, JimmyReads = true, SetWhenUnread = true,
                        FromView = v => ReadNumber(v, id) is double d ? x.Values.Where(t => t.Value == (int)d).Select(t => t.Text).FirstOrDefault() : null,
                        Choices = r => x.Values.Select(t => t.Text).ToList(), ChoiceNumber = s => x.Values.First(t => t.Text == s).Value,
                    });
            }
            foreach (var p in MoreParms)
                if (caps.SetParms.Contains(p.Parm))
                    list.Add(p.Unit == "" ? MoreSwitch("parm", p.Parm, p.Name) : More("parm", p.Parm, p.Name, p.Unit, caps.Ranges.TryGetValue(p.Parm, out var r) ? r : (p.Min, p.Max, p.Step)));
            return list;
        }

        private static RadioItem Contour(string id, string name, RadioItemKind kind, string unit, Func<DirectRadioStatus, object> read, Func<DirectRadioStatus, DirectRadioRange> range) => new RadioItem
        {
            Id = id, Name = name, Kind = kind, Unit = unit, Read = read, NotInDataMode = true,
            Choices = r => kind == RadioItemKind.OnOff ? OnOffChoices : null,
            Range = r => range(r) is DirectRadioRange g ? (g.Min, g.Max, Math.Max(1, g.Step)) : ((double, double, double)?)null,
        };

        private static bool Sending(DirectRadioStatus r) => r.Transmitting || r.Tuning || r.RigKeyed;
        internal static string Mhz(double mhz) => mhz.ToString("0.000###", CultureInfo.InvariantCulture) + " MHz";

        // A transmit meter: live while transmitting, then what the last transmission left.
        private static string TxText(RadioView v, double? now, double? last, Func<double, string> text, bool notOffered = false) =>
            Sending(v.R) && now.HasValue ? text(now.Value)
            : !Sending(v.R) && last.HasValue ? text(last.Value) + ", last transmission"
            : notOffered ? "Hamlib does not offer it for this radio"
            : Sending(v.R) ? "no reading" : "shown while transmitting";

        // Nexus says whether it can put a true number to this radio's SWR meter.
        internal static string SwrText(DirectRadioStatus r) => SwrText(r.TxSwr.Value, r.SwrScaleVerified);
        private static string SwrText(double swr, bool verified) =>
            swr.ToString("0.0", CultureInfo.InvariantCulture) + (verified ? "" : ", may not match the radio's own meter");

        // The value on its own, for a list line or a message.
        internal static string ValueText(RadioItem i, object v)
        {
            if (v is string s) return i.Unit.Length == 0 ? s : s == "0" ? "off" : $"on, {s} {i.Unit}";
            double d = (double)v;
            if (i.Id == "frequency") return Mhz(d);
            if (i.Id == "split") return d <= 0 ? "off" : "on, transmit " + Mhz(d);
            if (i.Kind == RadioItemKind.Percent) return $"{Math.Round(d * 100)} percent";
            return $"{Math.Round(d).ToString(CultureInfo.InvariantCulture)} {i.Unit}".TrimEnd();
        }

        private const string Unavailable = "unavailable";

        // With the reason where it is known.
        private static string NotThere(RadioItem i, RadioView v)
        {
            if (i.Offers(v.Caps) == false) return Unavailable + ", Hamlib does not offer it for this radio";
            if (i.Id == "notchFreqHz" && v.R.ManualNotch == false) return Unavailable + ", Manual notch may need to be on";
            return i.Offers(v.Caps) == true || i.JimmyReads ? Unavailable + ", the radio gives no answer" : Unavailable;
        }

        private static bool Locked(RadioItem i, RadioView v) => i.NotInDataMode && v.InDataMode;

        // Where an item goes: 0 the settings, which can be changed; then the readings, in this order:
        // 1 the meters, 2 what is only shown, 3 what is not there. had: it has had a value, so one
        // missed answer does not move it.
        internal static int Place(RadioItem i, RadioView v, bool had)
        {
            bool gone = !had && Missing(i, v)?.StartsWith(Unavailable, StringComparison.Ordinal) == true;
            if (i.Kind == RadioItemKind.Info) return gone ? 3 : 1;
            if (gone) return 3;
            return i.OnlyRead != null || (v.CatUp && Locked(i, v)) ? 2 : 0;
        }

        // Why an item has no value, or null when it has one.
        internal static string Missing(RadioItem i, RadioView v)
        {
            if (v.R == null) return "no answer from the engine";
            if (i.Id == "frequency") return i.Now(v) == null ? "no answer yet" : null;
            if (!v.CatUp) return v.R.CatOk == false ? "the radio is not answering" : "no radio control";
            if (i.Kind == RadioItemKind.Info) return i.Info(v) != null ? null : v.Settled ? Unavailable : "no answer yet";
            // RIT, XIT, split and VFO are Nexus's last command, never read, so Hamlib decides them.
            bool commandedOnly = i.Id == "ritHz" || i.Id == "xitHz" || i.Id == "split" || i.Id == "vfo";
            if (commandedOnly && i.Offers(v.Caps) == false) return NotThere(i, v);
            if (i.Now(v) != null) return null;
            if (i.JimmyReads) return !v.HamlibUnread.Contains(i.Id) ? "no answer yet" : i.OnlyRead != null ? NotThere(i, v) : "not read from this radio, " + (i.Kind == RadioItemKind.OnOff ? "Space turns it on" : "Enter sets it");
            if (i.SetWhenUnread && (v.Settled || i.Offers(v.Caps) != false)) return "not read from this radio, Enter sets it";
            return v.Settled || i.Offers(v.Caps) == false || commandedOnly ? NotThere(i, v) : "no answer yet";
        }

        // One line of the list. asked: a change the radio has not shown yet.
        internal static string RowText(RadioItem i, RadioView v, object asked = null)
        {
            string missing = Missing(i, v);
            if (missing != null && asked == null) return $"{i.Name}, {missing}";
            if (i.Kind == RadioItemKind.Info) return $"{i.Name}, {i.Info(v)}";
            object now = asked ?? i.Now(v);
            string text = $"{i.Name}, {ValueText(i, now)}";
            if ((i.Id == "afGain" || i.Id == "rfGain") && now is double d && d <= 0) text += ", decoding may stop";
            if (i.OnlyRead != null) text += ", " + i.OnlyRead;
            else if (Locked(i, v)) text += ", can't be changed in data modes";
            return text;
        }

        // Why this item cannot be changed now, or null.
        internal static string WhyNot(RadioItem i, RadioView v)
        {
            string missing = Missing(i, v);
            if (missing != null && !(i.SetWhenUnread && v.CatUp && i.Offers(v.Caps) != false)) return $"{i.Name}, {missing}";
            if (!v.CatUp) return $"{i.Name}, no radio control";
            if (i.OnlyRead != null) return $"{i.Name}: {i.OnlyRead}";
            if (i.Kind == RadioItemKind.Info) return $"{i.Name} is a reading";
            if (Locked(i, v)) return $"{i.Name} can't be changed in data modes";
            return null;
        }

        // Left (-1) or Right (+1). Null with no reason: already at the end.
        internal static RadioChange Step(RadioItem i, RadioView v, int dir, object asked, out string why, bool big = false)
        {
            why = WhyNot(i, v);
            if (why != null) return null;
            object now = asked ?? i.Now(v);
            if (i.EnterOnly) { why = i.Kind == RadioItemKind.Choice ? $"Press Enter to choose the {i.Name.ToLowerInvariant()}" : $"Press Enter to type the {i.Name.ToLowerInvariant()}"; return null; }
            if (now == null && i.Kind == RadioItemKind.OnOff) { why = "Press Space to turn it on"; return null; }
            if (now == null && i.Kind == RadioItemKind.Choice) { why = "Press Enter to choose from the list"; return null; }
            if (i.Id == "split" || now == null)
            {
                if (i.Id == "split" && dir < 0 && now is double s && s > 0) return Change(i, 0.0);
                why = $"Press Enter to type {i.Name.ToLowerInvariant()}";
                return null;
            }
            if (i.Kind == RadioItemKind.Choice || i.Kind == RadioItemKind.OnOff)
            {
                var list = i.List(v);
                if (list == null || list.Count == 0) { why = $"{i.Name}, the radio gives no choices"; return null; }
                int at = list.IndexOf((string)now);
                int to = at < 0 ? (dir > 0 ? list.Count - 1 : 0) : at + dir;
                if (to < 0 || to >= list.Count) return null;
                return Choose(i, list[to], out why);
            }
            var range = i.Range(v.R);
            if (range == null) { why = $"{i.Name} can't be changed"; return null; }
            var (min, max, step) = range.Value;
            double d = (double)now;
            if (i.Kind == RadioItemKind.Percent)
            {
                // By 1, or by 5 with Ctrl; a radio with coarser steps moves by its own.
                if (i.HamlibLevel != null && v.Caps != null && v.Caps.Ranges.TryGetValue(i.HamlibLevel, out var own) && own.Max <= 1 && own.Step <= 0.5) step = Math.Max(step, own.Step);
                if (big) step = Math.Max(step, 0.05);
            }
            // To the next whole step, so 52 percent goes to 55 and not 57 with Ctrl.
            double next = dir > 0 ? (Math.Floor(d / step + 0.001) + 1) * step : (Math.Ceiling(d / step - 0.001) - 1) * step;
            next = Math.Round(Math.Max(min, Math.Min(max, next)), 4);
            return Math.Abs(next - d) < 1e-6 ? null : Change(i, next);
        }

        // Space: the other way for a switch, the other VFO. Null with no reason: Space does nothing here.
        internal static RadioChange Toggle(RadioItem i, RadioView v, object asked, out string why)
        {
            why = null;
            if (i.Kind != RadioItemKind.OnOff && i.Id != "vfo") return null;
            why = WhyNot(i, v);
            if (why != null) return null;
            string now = (string)(asked ?? i.Now(v));
            return Choose(i, i.Id == "vfo" ? (now == "A" ? "B" : "A") : now == "on" ? "off" : "on", out why);
        }

        private static RadioChange Choose(RadioItem i, string value, out string why)
        {
            why = null;
            if (i.Id == "tunerOut" && value == "on") { why = "Use the Antenna tuner button to tune, it transmits"; return null; }
            return Change(i, value);
        }

        // Enter on a list: the one picked.
        internal static RadioChange Pick(RadioItem i, RadioView v, string value, out string why)
        {
            why = WhyNot(i, v);
            return why != null ? null : Choose(i, value, out why);
        }

        // Enter: what the operator typed. Percent as 0 to 100; split in MHz, or off.
        internal static RadioChange Typed(RadioItem i, RadioView v, string text, out string why)
        {
            why = WhyNot(i, v);
            if (why != null) return null;
            text = (text ?? "").Trim().TrimEnd('%').Trim();
            if (i.Id == "frequency")
            {
                long? dial = ChatModes.ParseFrequency(text);
                if (dial == null) { why = "Type a frequency such as 14.205"; return null; }
                return Change(i, dial.Value / 1e6);
            }
            if (i.Id == "split")
            {
                if (text == "0" || text.Equals("off", StringComparison.OrdinalIgnoreCase)) return Change(i, 0.0);
                long? hz = ChatModes.ParseFrequency(text);
                if (hz == null) { why = "Type a frequency such as 14.205, or off"; return null; }
                return Change(i, hz.Value / 1e6);
            }
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d)) { why = "Type a number"; return null; }
            var range = i.Range(v.R);
            if (range == null) { why = $"{i.Name} can't be changed"; return null; }
            double scale = i.Kind == RadioItemKind.Percent ? 100 : 1;
            if (d < range.Value.Min * scale || d > range.Value.Max * scale) { why = $"Type a number from {range.Value.Min * scale} to {range.Value.Max * scale}"; return null; }
            return Change(i, d / scale);
        }

        internal static bool CanType(RadioItem i) => i.Kind == RadioItemKind.Percent || i.Kind == RadioItemKind.Number;

        private static RadioChange Change(RadioItem i, object value)
        {
            if (i.Id == "band") return new RadioChange { Item = i, Asked = value };   // the band keys' own way (WsjtxClient.SendRadioChange)
            if (i.HamlibKind != null)
            {
                string v = value is double n ? (i.Id == "frequency" ? n * 1e6 : n).ToString("0.####", CultureInfo.InvariantCulture)
                    : i.Kind == RadioItemKind.OnOff ? (Equals(value, "on") ? "1" : "0")
                    : i.ChoiceNumber != null ? i.ChoiceNumber((string)value).ToString(CultureInfo.InvariantCulture) : (string)value;
                return new RadioChange
                {
                    Item = i, Asked = value, HamlibValue = v,
                    Command = $"SET_HAMLIB {{\"kind\":\"{i.HamlibKind}\",\"name\":\"{i.HamlibName}\",\"value\":\"{v}\"}}",
                };
            }
            string json;
            string item = $"{{\"item\":\"{i.Id}\"";
            if (value is double d)
                json = i.Id == "split" && d <= 0 ? item + "}" : $"{item},\"number\":{d.ToString("0.######", CultureInfo.InvariantCulture)}}}";
            else if (i.Id == "tunerOut") json = item + "}";
            else if (i.Kind == RadioItemKind.OnOff) json = $"{item},\"on\":{(string.Equals((string)value, "on") ? "true" : "false")}}}";
            else if (i.Unit == "dB") json = $"{item},\"number\":{value}}}";
            else json = item + ",\"text\":" + System.Text.Json.JsonSerializer.Serialize((string)value) + "}";
            return new RadioChange { Item = i, Asked = value, Command = "SET_RADIO " + json };
        }

        // Does the radio now report what was asked? Radios round a level to their own steps.
        internal static bool Took(RadioItem i, object asked, object now)
        {
            if (asked is double x && now is double y && i.Tolerance is double near) return Math.Abs(x - y) <= near + 1e-9;
            if (asked is double a && now is double n)
                return Math.Abs(a - n) <= (i.Kind == RadioItemKind.Percent ? 0.03 : i.Id == "split" ? 0.00001 : Math.Max(1, (i.Id == "filterWidthHz" ? 50 : 10)));
            return Equals(asked, now);
        }

        // A radio keeps a level in steps of its own, so 5 percent may read back as 4: what was asked
        // stands while the radio reads that near, or a slow Right would never get past it.
        internal static bool Holds(RadioItem i, object asked, object now) =>
            asked is double a && now is double n && (i.Kind == RadioItemKind.Percent ? Math.Abs(a - n) <= 0.021 : i.JimmyReads && Took(i, asked, now));

        // What to say when the radio shows something else than was asked. now: null when not read.
        internal static string NotTaken(RadioItem i, object asked, object now)
        {
            bool off = i.Kind == RadioItemKind.OnOff ? Equals(asked, "off") : i.Unit == "dB" && Equals(asked, "0");
            if (off || i.Kind == RadioItemKind.OnOff) return $"{i.Name}: the radio did not turn it {(off ? "off" : "on")}";
            string Value(object x) => i.Unit == "dB" && x is string s && s != "0" ? $"{s} dB" : ValueText(i, x);
            return $"{i.Name}: the radio did not take {Value(asked)}" + (now == null ? "" : (Value(now) == "off" ? ", it is off" : $", it is at {Value(now)}"));
        }

        // The status line at the top of the window.
        internal static string StatusText(RadioView v)
        {
            var r = v.R;
            if (r == null) return "No answer from the engine";
            var p = new List<string>();
            if (r.DialMhz > 0) p.Add(Mhz(r.DialMhz));
            if (r.CatOk != true) { p.Add(r.CatOk == false ? "the radio is not answering" : "no radio control, set the radio up in Options, Radio"); return string.Join(", ", p); }
            if (!string.IsNullOrEmpty(r.RigMode)) p.Add(r.RigMode);
            if (!string.IsNullOrEmpty(r.ActiveVfo)) p.Add("VFO " + r.ActiveVfo);
            if (r.SplitTxMhz.HasValue) p.Add("split");
            if (Sending(r))
            {
                p.Add(r.Tuning ? "tuning" : "transmitting");
                if (r.TxPoW.HasValue) p.Add($"power {r.TxPoW.Value.ToString("0.#", CultureInfo.InvariantCulture)} watts");
                if (r.TxSwr.HasValue) p.Add("SWR " + SwrText(r));
                if (r.AlcInZone.HasValue) p.Add($"ALC {Math.Round(r.AlcInZone.Value * 100)} percent");
            }
            else
            {
                p.Add("receiving");
                if (r.SmeterDb.HasValue) p.Add(WsjtxClient.SmeterToSUnits(r.SmeterDb.Value));
            }
            return string.Join(", ", p);
        }
    }
}
