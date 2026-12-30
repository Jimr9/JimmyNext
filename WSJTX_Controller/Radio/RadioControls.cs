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
        private readonly Dictionary<string, bool> _can = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // "Can set RIT" and the like; null when the dump has no such line.
        internal bool? Can(string what) => _can.TryGetValue(what, out bool v) ? v : (bool?)null;

        // Null when the text is not a model dump, so a failed run never reads as "supports nothing".
        internal static HamlibRigCaps Parse(string dump)
        {
            var c = new HamlibRigCaps();
            foreach (string raw in (dump ?? "").Split('\n'))
            {
                int colon = raw.IndexOf(':');
                if (colon < 0) continue;
                string key = raw.Substring(0, colon).Trim(), val = raw.Substring(colon + 1).Trim();
                if (key == "Get functions") Names(val, c.GetFuncs);
                else if (key == "Set functions") Names(val, c.SetFuncs);
                else if (key == "Get level") Names(val, c.GetLevels);
                else if (key == "Set level") Names(val, c.SetLevels);
                // E (emulated) still does it.
                else if (key.StartsWith("Can ", StringComparison.Ordinal) && val.Length > 0) c._can[key.Substring(4)] = val[0] != 'N';
            }
            return c._can.Count == 0 ? null : c;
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

    // Everything the Radio window shows, at one moment.
    internal sealed class RadioView
    {
        internal DirectRadioStatus R;   // Nexus's report; null while there is none
        internal HamlibRigCaps Caps;    // null when not known
        // Nexus has had time to ask the radio for everything: what is still blank is not there.
        internal bool Settled;
        internal bool CatUp => R != null && R.CatOk == true;
        internal bool InDataMode => R?.RigMode != null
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
        internal int ConfirmSeconds = 10;                             // how long the radio has to show the change
    }

    // The Radio window's settings and their rules (2026-12-29), apart from the window so they can
    // be tested. Every value comes from Nexus's report and every change goes to Nexus's engine
    // (EngineHost SET_RADIO); nothing here knows any radio by name.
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
            Id = id, Name = name, Kind = RadioItemKind.Percent, Read = r => D(read(r)), Offers = Level(level), Range = r => (0, 1, 0.05),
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
            Show("frequency", "Frequency", v => v.R.DialMhz > 0 ? Mhz(v.R.DialMhz) : null),
            Show("mode", "Mode", v => string.IsNullOrEmpty(v.R.RigMode) ? null : v.R.RigMode),
            new RadioItem { Id = "vfo", Name = "VFO", Kind = RadioItemKind.Choice, Read = r => string.IsNullOrEmpty(r.ActiveVfo) ? null : r.ActiveVfo,
                Choices = r => new[] { "A", "B" }, Offers = Can("set VFO") },
            new RadioItem { Id = "split", Name = "Split", Kind = RadioItemKind.Number, Unit = "MHz", Read = r => D(r.SplitTxMhz ?? 0), Offers = Can("set Split VFO") },
            Number("ritHz", "RIT", "hertz", r => r.RitHz, -9990, 9990, 10).With(i => i.Offers = Can("set RIT")),
            Number("xitHz", "XIT", "hertz", r => r.XitUnsupported ? (double?)null : r.XitHz, -9990, 9990, 10).With(i => i.Offers = Can("set XIT")),
            Number("filterWidthHz", "Filter width", "hertz", r => r.FilterWidthHz, 100, 10000, 100).With(i => i.NotInDataMode = true),
            new RadioItem { Id = "ifShiftHz", Name = "IF shift", Kind = RadioItemKind.Number, Unit = "hertz", NotInDataMode = true,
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
                Choices = r => new[] { "off", "slow", "mid", "fast", "auto" } },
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
            Show("smeter", "S-meter", v => v.R.Transmitting || v.R.Tuning ? "shown while receiving" : v.R.SmeterDb.HasValue ? WsjtxClient.SmeterToSUnits(v.R.SmeterDb.Value) : null),
            Show("powerOut", "Power out", v => !Sending(v.R) ? "shown while transmitting" : v.R.TxPoW.HasValue ? $"{v.R.TxPoW.Value.ToString("0.#", CultureInfo.InvariantCulture)} watts" : null),
            Show("swr", "SWR", v => !Sending(v.R) ? "shown while transmitting" : v.R.TxSwr.HasValue ? SwrText(v.R) : null),
            Show("alc", "ALC", v => !Sending(v.R) ? "shown while transmitting" : v.R.AlcInZone.HasValue ? $"{Math.Round(v.R.AlcInZone.Value * 100)} percent" : null),
        };

        private static RadioItem Contour(string id, string name, RadioItemKind kind, string unit, Func<DirectRadioStatus, object> read, Func<DirectRadioStatus, DirectRadioRange> range) => new RadioItem
        {
            Id = id, Name = name, Kind = kind, Unit = unit, Read = read, NotInDataMode = true,
            Choices = r => kind == RadioItemKind.OnOff ? OnOffChoices : null,
            Range = r => range(r) is DirectRadioRange g ? (g.Min, g.Max, Math.Max(1, g.Step)) : ((double, double, double)?)null,
        };

        private static bool Sending(DirectRadioStatus r) => r.Transmitting || r.Tuning;
        internal static string Mhz(double mhz) => mhz.ToString("0.000###", CultureInfo.InvariantCulture) + " MHz";

        // Nexus says whether it can put a true number to this radio's SWR meter.
        internal static string SwrText(DirectRadioStatus r) =>
            r.TxSwr.Value.ToString("0.0", CultureInfo.InvariantCulture) + (r.SwrScaleVerified ? "" : ", may not match the radio's own meter");

        // The value on its own, for a list line or a message.
        internal static string ValueText(RadioItem i, object v)
        {
            if (v is string s) return i.Unit.Length == 0 ? s : s == "0" ? "off" : $"{s} {i.Unit}";
            double d = (double)v;
            if (i.Id == "split") return d <= 0 ? "off" : "on, transmit " + Mhz(d);
            if (i.Kind == RadioItemKind.Percent) return $"{Math.Round(d * 100)} percent";
            return $"{Math.Round(d).ToString(CultureInfo.InvariantCulture)} {i.Unit}";
        }

        // Why an item has no value, or null when it has one.
        internal static string Missing(RadioItem i, RadioView v)
        {
            if (v.R == null) return "no answer from the engine";
            if (i.Id == "frequency") return i.Info(v) == null ? "no answer yet" : null;
            if (!v.CatUp) return v.R.CatOk == false ? "the radio is not answering" : "no radio control";
            if (i.Kind == RadioItemKind.Info) return i.Info(v) != null ? null : v.Settled ? "unavailable" : "no answer yet";
            // RIT, XIT, split and VFO are Nexus's last command, never read, so Hamlib decides them.
            bool commandedOnly = i.Id == "ritHz" || i.Id == "xitHz" || i.Id == "split" || i.Id == "vfo";
            if (commandedOnly && i.Offers(v.Caps) == false) return "unavailable";
            if (i.Read(v.R) != null) return null;
            if (i.SetWhenUnread && (v.Settled || i.Offers(v.Caps) != false)) return "not read from this radio, Enter sets it";
            return v.Settled || i.Offers(v.Caps) == false || commandedOnly ? "unavailable" : "no answer yet";
        }

        // One line of the list. asked: a change the radio has not shown yet.
        internal static string RowText(RadioItem i, RadioView v, object asked = null)
        {
            string missing = Missing(i, v);
            if (missing != null && asked == null) return $"{i.Name}, {missing}";
            if (i.Kind == RadioItemKind.Info) return $"{i.Name}, {i.Info(v)}";
            object now = asked ?? i.Read(v.R);
            string text = $"{i.Name}, {ValueText(i, now)}";
            if ((i.Id == "afGain" || i.Id == "rfGain") && now is double d && d <= 0) text += ", decoding may stop";
            return text;
        }

        // Why this item cannot be changed now, or null.
        internal static string WhyNot(RadioItem i, RadioView v)
        {
            string missing = Missing(i, v);
            if (missing != null && !(i.SetWhenUnread && v.CatUp && i.Offers(v.Caps) != false)) return $"{i.Name}, {missing}";
            if (i.Kind == RadioItemKind.Info) return i.Id == "frequency" || i.Id == "mode" ? $"{i.Name} is changed with the band and mode keys" : $"{i.Name} is a reading";
            if (i.NotInDataMode && v.InDataMode) return $"{i.Name} can't be changed in a data mode";
            return null;
        }

        // Left (-1) or Right (+1). Null with no reason: already at the end.
        internal static RadioChange Step(RadioItem i, RadioView v, int dir, object asked, out string why)
        {
            why = WhyNot(i, v);
            if (why != null) return null;
            object now = asked ?? i.Read(v.R);
            if (i.Id == "split" || now == null)
            {
                if (i.Id == "split" && dir < 0 && now is double s && s > 0) return Change(i, 0.0);
                why = $"Press Enter to type {i.Name.ToLowerInvariant()}";
                return null;
            }
            if (i.Kind == RadioItemKind.Choice || i.Kind == RadioItemKind.OnOff)
            {
                var list = i.Choices(v.R);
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
            // To the next whole step, so 52 percent goes to 55 and not 57.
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
            string now = (string)(asked ?? i.Read(v.R));
            return Choose(i, i.Id == "vfo" ? (now == "A" ? "B" : "A") : now == "on" ? "off" : "on", out why);
        }

        private static RadioChange Choose(RadioItem i, string value, out string why)
        {
            why = null;
            if (i.Id == "tunerOut" && value == "on") { why = "Use the Antenna tuner button to tune, it transmits"; return null; }
            return Change(i, value);
        }

        // Enter: what the operator typed. Percent as 0 to 100; split in MHz, or off.
        internal static RadioChange Typed(RadioItem i, RadioView v, string text, out string why)
        {
            why = WhyNot(i, v);
            if (why != null) return null;
            text = (text ?? "").Trim().TrimEnd('%').Trim();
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
            if (asked is double a && now is double n)
                return Math.Abs(a - n) <= (i.Kind == RadioItemKind.Percent ? 0.03 : i.Id == "split" ? 0.00001 : Math.Max(1, (i.Id == "filterWidthHz" ? 50 : 10)));
            return Equals(asked, now);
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
