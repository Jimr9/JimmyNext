using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace WSJTX_Controller
{
    // The chat window's modes (2026-12-23): RTTY, PSK31, JTTY, JS8 and CW, each run by Nexus's own
    // engine code (EngineHost chat_host.rs). One window serves them all; each mode brings its own
    // frequency list, settings and reading choice (Options > Chat Frequencies and Chat Modes).
    internal sealed class ChatMode
    {
        internal readonly string Label;     // what Jimmy calls it, and its `mode` while it runs
        internal readonly string Key;       // the settings key part, and CHAT_ENTER's name
        internal readonly string Spoken;    // how speech says it
        internal readonly bool HasFrequencyList;
        internal readonly bool HasHeardList;
        internal readonly ChatReading DefaultReading;

        internal ChatMode(string label, string key, string spoken, bool list, bool heard, ChatReading reading)
        {
            Label = label; Key = key; Spoken = spoken; HasFrequencyList = list; HasHeardList = heard; DefaultReading = reading;
        }

        public override string ToString() => Label;
    }

    // How received text is read out. Word is the usual choice: CW and RTTY sound like speech,
    // not one letter at a time. The text always stays in the window to review with the arrows.
    internal enum ChatReading { Word, Character, Line, Sentence }

    // What received text is spoken (2026-12-23, Jim: "hear only the things we want"). The text is
    // shown in the window either way, unless a mode's own Show choices hide it.
    internal enum ChatSpeak { Everything, MyCall, Nothing }

    // A JS8 message, by what it is: a heartbeat, a CQ, one to me, or anything else.
    internal enum Js8Kind { ToMe, Heartbeat, Cq, Other }

    internal static class ChatModes
    {
        internal static readonly ChatMode Rtty = new ChatMode("RTTY", "rtty", "RTTY", true, false, ChatReading.Word);
        internal static readonly ChatMode Psk = new ChatMode("PSK31", "psk", "PSK 31", true, false, ChatReading.Word);
        internal static readonly ChatMode Jtty = new ChatMode("JTTY", "jtty", "J T T Y", true, true, ChatReading.Word);
        internal static readonly ChatMode Js8 = new ChatMode("JS8", "js8", "J S 8", true, true, ChatReading.Line);
        internal static readonly ChatMode Cw = new ChatMode("CW", "cw", "C W", false, false, ChatReading.Word);

        internal static readonly ChatMode[] All = { Rtty, Psk, Jtty, Js8, Cw };

        internal static ChatMode ByLabel(string label) => All.FirstOrDefault(m => m.Label == label);
        internal static bool IsChat(string mode) => ByLabel(mode) != null;

        internal static readonly string[] ReadingNames = { "By word", "By character", "By line", "By sentence" };
        internal static readonly string[] SpeakNames = { "Everything", "Only text with my call", "Nothing, show only" };

        // ── Frequencies: Nexus's own tables (tempo-app bandplan.rs at v1.27.0-beta.1: rtty_band_plan,
        // psk_band_plan, jtty_band_plan, js8_band_plan), index-aligned with WsjtxClient.BandMeters
        // (160, 80, 60, 40, 30, 20, 17, 15, 12, 10, 6 m). Where Nexus lists a US and a DX dial for
        // 40 m, this is the US one. Options > Chat Frequencies can change any of them.
        private static readonly Dictionary<string, long?[]> DefaultHz = new Dictionary<string, long?[]>
        {
            ["rtty"] = new long?[] { 1838000, 3590000, null, 7080000, 10142000, 14083000, 18105000, 21083000, 24920000, 28083000, null },
            ["psk"] = new long?[] { 1838000, 3580000, null, 7070000, 10141000, 14070000, 18097000, 21070000, 24920000, 28120000, 50290000 },
            ["jtty"] = new long?[] { 1838000, 3575000, null, 7090000, 10140000, 14090000, 18100000, 21090000, 24920000, 28090000, 50160000 },
            ["js8"] = new long?[] { 1843500, 3578000, 5363000, 7078000, 10130000, 14078000, 18104000, 21078000, 24922000, 28078000, 50318000 },
        };

        // CW has no list (Nexus keeps none: CW is spread across the bottom of each band). The band
        // keys go to the CW part of the band and the operator tunes from there.
        private static readonly long?[] CwStartHz =
            { 1810000, 3530000, null, 7030000, 10110000, 14030000, 18080000, 21030000, 24900000, 28030000, 50090000 };

        // RTTY's list in Nexus gives where the signal is. In LSB with sound card tones (AFSK) the
        // radio hears below its dial, so the dial is the signal plus the mark tone: Nexus's
        // rtty_plan_dial / rtty_channel_plan, which its RTTY channel list shows. 2125 Hz is
        // Nexus's default mark (rtty_low_tone_hz). 40 m: signal 7.080, dial 7.082125.
        internal const int RttyAfskMarkHz = 2125;

        internal static long? DefaultDialHz(ChatMode m, int bandIdx)
        {
            if (m == null || bandIdx < 0) return null;
            if (m == Cw) return bandIdx < CwStartHz.Length ? CwStartHz[bandIdx] : null;
            var t = DefaultHz[m.Key];
            long? hz = bandIdx < t.Length ? t[bandIdx] : null;
            return m == Rtty && hz.HasValue ? hz + RttyAfskMarkHz : hz;
        }

        // Entering a mode: whether to move the radio to that mode's dial. A list mode goes to its
        // own dial unless already there (within 500 Hz). CW has no list: it goes to the CW part of
        // the band only when the radio is not already near it (within 25 kHz of the CW start), so
        // a CW frequency the operator tuned is kept, but FT8's 7.074 is left.
        internal static bool RetuneOnEntry(ChatMode m, long dialHz, long targetHz) =>
            Math.Abs(dialHz - targetHz) > (m == Cw ? 25000 : 500);

        internal static string FreqKey(ChatMode m, int bandIdx) => $"chatFreq.{m.Key}.{bandIdx}";

        // The operator's dial for this band, else Nexus's. A saved 0 means "no dial on this band".
        internal static long? DialHz(ChatMode m, int bandIdx, Func<string, string> read)
        {
            if (m == null) return null;
            if (m.HasFrequencyList && read != null
                && long.TryParse(read(FreqKey(m, bandIdx)), NumberStyles.Integer, CultureInfo.InvariantCulture, out long saved))
                return saved > 0 ? (long?)saved : null;
            return DefaultDialHz(m, bandIdx);
        }

        internal static IEnumerable<int> BandIndexes(ChatMode m, Func<string, string> read)
        {
            for (int i = 0; i < 11; i++)
                if (DialHz(m, i, read) != null) yield return i;
        }

        // "14.083" -> 14083000; "14083" (kHz) -> 14083000; "14083000" (Hz) as is. Null if unreadable.
        internal static long? ParseFrequency(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string t = text.Trim().ToLowerInvariant().Replace("mhz", "").Replace("khz", "").Trim().Replace(',', '.');
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0) return null;
            if (v < 1000) return (long)Math.Round(v * 1_000_000);      // MHz
            if (v < 1_000_000) return (long)Math.Round(v * 1000);      // kHz
            return (long)Math.Round(v);                                 // Hz
        }

        internal static string MHzText(long hz) => (hz / 1_000_000.0).ToString("0.000###", CultureInfo.InvariantCulture);

        // ── Settings (per profile), Options > Chat Modes.
        internal static string ReadingKey(ChatMode m) => $"chatRead.{m.Key}";

        internal static ChatReading Reading(ChatMode m, Func<string, string> read)
        {
            if (m == null) return ChatReading.Word;
            return int.TryParse(read?.Invoke(ReadingKey(m)), out int i) && i >= 0 && i < ReadingNames.Length
                ? (ChatReading)i : m.DefaultReading;
        }

        // The Frequency box's Up and Down step: 100 Hz in CW, 10 Hz in the others, unless set.
        internal static string FreqStepKey(ChatMode m) => $"chatFreqStep.{m.Key}";
        internal static int DefaultFreqStepHz(ChatMode m) => m == Cw ? 100 : 10;
        internal static int FreqStepHz(ChatMode m, Func<string, string> read) => Int(read, FreqStepKey(m), 1, 10000, DefaultFreqStepHz(m));

        internal static string SpeakKey(ChatMode m) => $"chatSpeak.{m.Key}";
        internal static ChatSpeak Speak(ChatMode m, Func<string, string> read)
        {
            if (m == null) return ChatSpeak.Everything;
            return int.TryParse(read?.Invoke(SpeakKey(m)), out int i) && i >= 0 && i < SpeakNames.Length
                ? (ChatSpeak)i : ChatSpeak.Everything;
        }

        // Show choices, each mode its own. JS8 as JS8Call users expect: heartbeats hidden (they
        // are automatic beacons, many a minute on a busy band), CQs and other stations' messages
        // shown, low-confidence decodes hidden. Messages to me always show.
        internal const string Js8HeartbeatsKey = "chatJs8Heartbeats", Js8CqKey = "chatJs8Cq",
            Js8OthersKey = "chatJs8Others", Js8LowConfKey = "chatJs8LowConf";
        internal const string JttyWholeBandKey = "chatJttyWholeBand", RttyReverseKey = "chatRttyReverse";
        internal const string CwDecoderKey = "chatCwDecoder";
        internal static readonly string[] CwDecoders = { "AI decoder, better on weak signals", "Regular decoder, faster" };

        internal static bool Flag(Func<string, string> read, string key, bool fallback)
        {
            string v = read?.Invoke(key);
            return v == "1" || v == "True" || v == "true" ? true : v == "0" || v == "False" || v == "false" ? false : fallback;
        }

        internal static Js8Kind KindOf(string text, bool toMe)
        {
            if (toMe) return Js8Kind.ToMe;
            var words = (text ?? "").ToUpperInvariant().Split(new[] { ' ', ':', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Any(w => w == "HB" || w == "@HB" || w == "HEARTBEAT")) return Js8Kind.Heartbeat;
            if (words.Any(w => w == "CQ")) return Js8Kind.Cq;
            return Js8Kind.Other;
        }

        // Whether a JS8 message is shown (and so may be spoken), by the Show choices.
        internal static bool Js8Shown(string text, bool toMe, bool lowConf, Func<string, string> read)
        {
            var kind = KindOf(text, toMe);
            if (kind == Js8Kind.ToMe) return true;
            if (lowConf && !Flag(read, Js8LowConfKey, false)) return false;
            switch (kind)
            {
                case Js8Kind.Heartbeat: return Flag(read, Js8HeartbeatsKey, false);
                case Js8Kind.Cq: return Flag(read, Js8CqKey, true);
                default: return Flag(read, Js8OthersKey, true);
            }
        }

        // Whether my call is in some text, as a whole word (KB0UZT, KB0UZT/P; not KB0UZTX).
        internal static bool HasCall(string text, string myCall)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(myCall)) return false;
            string call = System.Text.RegularExpressions.Regex.Escape(myCall.Trim().ToUpperInvariant());
            return System.Text.RegularExpressions.Regex.IsMatch(text.ToUpperInvariant(), $@"(?<![A-Z0-9]){call}(?![A-Z0-9])");
        }

        internal const string RttyBaudKey = "chatRttyBaud", RttyShiftKey = "chatRttyShift";
        internal const string PskModeKey = "chatPskMode", JttyStyleKey = "chatJttyStyle", Js8SpeedKey = "chatJs8Speed";
        internal const string CwWpmKey = "chatCwWpm", CwPitchKey = "chatCwPitch", CwKeyerKey = "chatCwKeyer";

        internal static readonly string[] RttyBauds = { "45.45", "50", "75" };
        internal static readonly string[] RttyShifts = { "170", "200", "425", "850" };
        internal static readonly string[] PskModes = { "PSK31", "QPSK31" };
        internal static readonly string[] JttyStyles = { "Contest", "FT8" };
        internal static readonly string[] Js8Speeds = { "Slow", "Normal", "Fast", "Turbo", "Ultra" };
        internal static readonly string[] CwKeyers = { "Radio's keyer, through CAT", "Sound card tone, radio in USB" };

        // The mode the engine puts the radio in for CW, as Nexus's cwSectionMode: CW for the radio's
        // keyer, a sideband for the sound card's tone, LSB below 10 MHz and USB above.
        // CW's tone is the pitch the regular decoder listens on and the sound card keyer sends. The
        // AI decoder hears the whole passband, and the radio's keyer has the radio's own pitch.
        internal static bool HasTone(ChatMode m, Func<string, string> read) =>
            m != Js8 && (m != Cw || SoundCardKeyer(read) || Pick(read, CwDecoderKey, CwDecoders, 0) == CwDecoders[1]);

        // The tones Nexus takes in each mode.
        internal static (int Min, int Max) ToneRange(ChatMode m) =>
            m == Cw ? (300, 1200) : m == Jtty ? (200, 5000) : (300, 3700);

        internal static bool SoundCardKeyer(Func<string, string> read) => Pick(read, CwKeyerKey, CwKeyers, 0) == CwKeyers[1];
        internal static string CwRadioMode(bool soundCard, long dialHz) => !soundCard ? "CW" : dialHz < 10000000 ? "LSB" : "USB";

        internal static string Pick(Func<string, string> read, string key, string[] choices, int fallback)
        {
            string v = read?.Invoke(key);
            return choices.Contains(v) ? v : choices[fallback];
        }

        internal static int Int(Func<string, string> read, string key, int min, int max, int fallback) =>
            int.TryParse(read?.Invoke(key), out int v) && v >= min && v <= max ? v : fallback;

        // CHAT_SET's JSON, from the saved settings: everything at once, so the engine always
        // matches Options whichever mode is entered.
        internal static string SettingsJson(Func<string, string> read)
        {
            string baud = Pick(read, RttyBaudKey, RttyBauds, 0);
            string shift = Pick(read, RttyShiftKey, RttyShifts, 0);
            string psk = Pick(read, PskModeKey, PskModes, 0) == "QPSK31" ? "qpsk31" : "psk31";
            string style = Pick(read, JttyStyleKey, JttyStyles, 0) == "FT8" ? "ft8" : "contest";
            int js8 = Array.IndexOf(Js8Speeds, Pick(read, Js8SpeedKey, Js8Speeds, 1));
            int wpm = Int(read, CwWpmKey, 5, 50, 20);
            int pitch = Int(read, CwPitchKey, 300, 1200, 600);
            string keyer = SoundCardKeyer(read) ? "soundcard" : "cat";
            string decoder = Pick(read, CwDecoderKey, CwDecoders, 0) == CwDecoders[1] ? "classic" : "ai";
            string reverse = Flag(read, RttyReverseKey, false) ? "true" : "false";
            return "{" + string.Join(",",
                $"\"rttyBaud\":{baud}", $"\"rttyShift\":{shift}", $"\"pskMode\":\"{psk}\"", $"\"jttyStyle\":\"{style}\"",
                $"\"js8Speed\":{js8}", $"\"cwWpm\":{wpm}", $"\"cwPitch\":{pitch}", $"\"cwKeyer\":\"{keyer}\"",
                $"\"cwDecoder\":\"{decoder}\"", $"\"rttyReverse\":{reverse}") + "}";
        }

        // The last callsign in some received text, for "spell the last call": letters and a digit,
        // as a callsign has, 3 to 10 characters, portable endings allowed.
        private static readonly System.Text.RegularExpressions.Regex CallRe = new System.Text.RegularExpressions.Regex(
            @"\b(?:[A-Z0-9]{1,4}/)?[A-Z]{0,2}[0-9]?[A-Z]{1,2}[0-9][A-Z0-9]{0,3}[A-Z](?:/[A-Z0-9]{1,4})?\b",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        internal static string LastCall(string text, string myCall)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string mine = (myCall ?? "").ToUpperInvariant();
            var hits = CallRe.Matches(text.ToUpperInvariant()).Cast<System.Text.RegularExpressions.Match>()
                .Select(x => x.Value).Where(v => v != mine && v.Any(char.IsDigit) && v.Count(char.IsLetter) >= 2).ToList();
            return hits.Count > 0 ? hits[hits.Count - 1] : null;
        }

        // A whole word that is a call sign, by the same rule as LastCall.
        internal static bool IsCallToken(string word)
        {
            if (string.IsNullOrEmpty(word)) return false;
            string w = word.ToUpperInvariant();
            var x = CallRe.Match(w);
            return x.Success && x.Value == w && w.Any(char.IsDigit) && w.Count(char.IsLetter) >= 2;
        }

        // The station a message being typed is for: the call it starts with, or in JS8 a group such
        // as @ARES; null when it starts with neither. Longer special-event calls (TM2024JO) count:
        // a typed call missed here would send a macro to some other station.
        private static readonly System.Text.RegularExpressions.Regex TypedCallRe = new System.Text.RegularExpressions.Regex(
            "^[A-Z0-9]{1,3}[0-9]{1,4}[A-Z0-9]*[A-Z]$", System.Text.RegularExpressions.RegexOptions.Compiled);

        internal static string TypedCall(string message, string myCall, bool js8)
        {
            string w = (message ?? "").Trim().ToUpperInvariant().Split(' ', '>', ':', ',')[0];
            if (js8 && w.Length > 1 && w[0] == '@') return w;
            if (w.Length == 0 || w == (myCall ?? "").Trim().ToUpperInvariant() || !w.All(c => char.IsLetterOrDigit(c) || c == '/')) return null;
            return IsCallToken(w) || w.Split('/').Any(p => TypedCallRe.IsMatch(p) && p.Count(char.IsLetter) >= 2) ? w : null;
        }

        // Who sent a JTTY message, as Nexus names a heard station: the call after CQ, DE or QRZ,
        // else the second of "<to> <from>". Null when the message names no sender.
        internal static string JttySender(string text)
        {
            var w = (text ?? "").ToUpperInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (w.Length < 2) return null;
            if (w[0] == "CQ" || w[0] == "DE" || w[0] == "QRZ")
                return w.Skip(1).FirstOrDefault(IsCallToken);
            return IsCallToken(w[0]) && IsCallToken(w[1]) ? w[1] : null;
        }

    }

    // Turns received text into what is spoken, by the reading choice. Text comes in pieces as it
    // is heard; a piece is spoken when its unit is complete (a word at the space after it, a line
    // at its end, a sentence at . ? or !), or when nothing more has come for a moment, so the
    // last word of an over is never left unsaid.
    internal sealed class ChatReader
    {
        private readonly System.Text.StringBuilder _pending = new System.Text.StringBuilder();
        internal ChatReading Reading { get; set; }
        internal DateTime LastInputUtc { get; private set; } = DateTime.MinValue;

        internal ChatReader(ChatReading reading) { Reading = reading; }

        internal void Clear() => _pending.Clear();

        // Seconds of quiet before a partial unit is spoken anyway.
        internal double IdleSeconds => Reading == ChatReading.Word || Reading == ChatReading.Character ? 1.5 : 4.0;

        // Adds received text; returns what to speak now (null for nothing).
        internal string Add(string text, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(text)) return null;
            LastInputUtc = nowUtc;
            if (Reading == ChatReading.Character)
            {
                var chars = text.Where(c => !char.IsWhiteSpace(c)).Select(c => c.ToString()).ToList();
                return chars.Count == 0 ? null : string.Join(" ", chars);
            }
            _pending.Append(text);
            string s = _pending.ToString();
            int cut = LastBoundary(s);
            // A runaway unit (no space, no line end) is spoken rather than held for ever.
            if (cut < 0 && s.Length > 300) cut = s.Length - 1;
            if (cut < 0) return null;
            string ready = s.Substring(0, cut + 1);
            _pending.Remove(0, cut + 1);
            return Tidy(ready);
        }

        // What is still held, if it has waited long enough.
        internal string FlushIfIdle(DateTime nowUtc)
        {
            if (_pending.Length == 0 || (nowUtc - LastInputUtc).TotalSeconds < IdleSeconds) return null;
            string s = _pending.ToString();
            _pending.Clear();
            return Tidy(s);
        }

        private int LastBoundary(string s)
        {
            for (int i = s.Length - 1; i >= 0; i--)
            {
                char c = s[i];
                bool end = Reading == ChatReading.Word ? char.IsWhiteSpace(c)
                    : Reading == ChatReading.Line ? c == '\n' || c == '\r'
                    : c == '\n' || c == '\r' || ((c == '.' || c == '?' || c == '!') && (i == s.Length - 1 || char.IsWhiteSpace(s[i + 1])));
                if (end) return i;
            }
            return -1;
        }

        private static string Tidy(string s)
        {
            string t = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            return t.Length == 0 ? null : t;
        }
    }
}
