using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace WSJTX_Controller
{
    // Logging a chat-mode contact (2026-12-25, Jim; Nexus's log strip in JS8, JTTY, PSK, RTTY and
    // CW): the Add QSO dialog filled from the station picked, then the same live path an FT
    // contact takes, so the Nexus logbook keeps it and the uploads go as for FT8.
    public partial class WsjtxClient
    {
        // What the chat window has heard of a station this visit: its report, grid and audio
        // frequency (JS8 offset, JTTY frequency), and when it was first heard.
        internal sealed class ChatStationInfo
        {
            internal int? Snr;
            internal string Grid;
            internal long? AudioHz;
            internal DateTime FirstUtc;
        }

        private readonly Dictionary<string, ChatStationInfo> _chatStations = new Dictionary<string, ChatStationInfo>(StringComparer.OrdinalIgnoreCase);

        private ChatStationInfo NoteChatStation(string call, DateTime atUtc)
        {
            if (string.IsNullOrWhiteSpace(call)) return null;
            call = call.Trim().ToUpperInvariant();
            if (!_chatStations.TryGetValue(call, out var s)) _chatStations[call] = s = new ChatStationInfo { FirstUtc = atUtc };
            else if (atUtc < s.FirstUtc) s.FirstUtc = atUtc;
            return s;
        }

        internal ChatStationInfo ChatStation(string call) =>
            call != null && _chatStations.TryGetValue(call.Trim(), out var s) ? s : null;

        // One Heard row's station: report, grid, audio frequency and when it was heard.
        private void NoteHeardStation(JsonElement h)
        {
            string call = h.TryGetProperty("call", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (string.IsNullOrEmpty(call)) return;
            long Num(string n) => h.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long x) ? x : long.MinValue;
            long at = Num("atMs");
            var s = NoteChatStation(call, at > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime : DateTime.UtcNow);
            if (s == null) return;
            long snr = Num("snr");
            if (snr != long.MinValue) s.Snr = (int)snr;
            if (h.TryGetProperty("grid", out var g) && g.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(g.GetString())) s.Grid = g.GetString().Trim().ToUpperInvariant();
            long hz = Num("offsetHz");   // JS8; JTTY's freqHz is the whole radio frequency, not a tone
            if (hz > 0) s.AudioHz = hz;
        }

        // The mode a chat contact is logged as, as Nexus logs it (JS8 is written MFSK / JS8 by the
        // logbook): PSK by the PSK mode picked in Options.
        internal string ChatLogMode(ChatMode m)
        {
            if (m == ChatModes.Psk) return ChatModes.Pick(ReadSetting, ChatModes.PskModeKey, ChatModes.PskModes, 0);
            return m?.Label ?? "";
        }

        // A report in dB as JS8 and JTTY give it: "-07", "+05".
        internal static string DbReport(int snr) => (snr < 0 ? "-" : "+") + Math.Abs(snr).ToString("00", CultureInfo.InvariantCulture);

        // The Add QSO dialog's starting values for a call: its first time heard (or when it was
        // picked) to now, the band, the mode, the report sent and its grid.
        internal QsoRecord ChatContactDraft(string call, DateTime? pickedUtc)
        {
            var m = CurrentChatMode;
            var now = DateTime.UtcNow;
            var info = ChatStation(call);
            DateTime start = pickedUtc ?? info?.FirstUtc ?? now;
            if (start > now || now - start > TimeSpan.FromHours(6)) start = now;
            string rst = (m == ChatModes.Js8 || m == ChatModes.Jtty) && info?.Snr is int s ? DbReport(s) : "599";
            return new QsoRecord
            {
                Callsign = (call ?? "").Trim().ToUpperInvariant(),
                Band = FreqToBandStr(dialFrequency / 1e6) ?? "",
                Mode = ChatLogMode(m),
                QsoDate = start.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                TimeOn = start.ToString("HHmm", CultureInfo.InvariantCulture),
                TimeOff = now.ToString("HHmm", CultureInfo.InvariantCulture),
                RstSent = rst,
                Grid = info?.Grid ?? "",
            };
        }

        // How far from the dial a contact logs in the mode, from the engine.
        private (ChatMode Mode, int Hz) _chatLogOffset;

        // The frequency logged, as Nexus logs it; a JS8 station at its own offset.
        internal long ChatContactFreqHz(string call)
        {
            var m = CurrentChatMode;
            return ContactFreqHz((long)dialFrequency, m == ChatModes.Js8 ? ChatStation(call)?.AudioHz : null, _chatLogOffset.Mode == m ? _chatLogOffset.Hz : 0);
        }

        internal static long ContactFreqHz(long dialHz, long? stationHz, int logOffsetHz) => dialHz + (stationHz ?? logOffsetHz);

        // The contact, logged as an FT contact is: the Nexus logbook, then the uploads. Null when
        // it is saved or queued; otherwise why not, for the dialog to show.
        internal string LogChatContact(QsoRecord r, long freqHz)
        {
            if (r == null || string.IsNullOrWhiteSpace(r.Callsign)) return "Callsign cannot be blank.";
            string call = r.Callsign.Trim().ToUpperInvariant();
            string band = (r.Band ?? "").Trim().ToLowerInvariant();
            string mode = (r.Mode ?? "").Trim().ToUpperInvariant();
            string date = (r.QsoDate ?? "").Trim();
            string timeOn = Hms(r.TimeOn), timeOff = Hms(r.TimeOff);
            if (date.Length != 8 || timeOn.Length != 6) return "Date must be YYYYMMDD and time on HHMM.";
            string operatorCall = string.IsNullOrWhiteSpace(ctrl?.Station?.OperatorCallsign) ? myCall : ctrl.Station.OperatorCallsign.Trim().ToUpperInvariant();
            string dateOff = string.CompareOrdinal(timeOff, timeOn) < 0 ? DateTime.ParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture).AddDays(1).ToString("yyyyMMdd") : date;
            string adif = AdifRecordBuilder.Build(call, band, freqHz, mode, date, timeOn, timeOff,
                r.RstSent ?? "", r.RstRcvd ?? "", r.Grid ?? "", r.Name ?? "", r.Comment ?? "",
                txPwr: "", operatorCall: operatorCall, stationCall: myCall, myGrid: myGrid, qsoDateOff: dateOff, state: r.State ?? "");
            string key = AdifImporter.BuildDedupKey(call, band, mode, date, timeOn);
            if (!ClaimLiveLoggedQso(key)) return $"{call} is already logged at that time.";
            var fields = new Dictionary<string, string>
            {
                ["CALL"] = call,
                ["BAND"] = band,
                ["FREQ"] = (freqHz / 1e6).ToString("F6", CultureInfo.InvariantCulture),
                ["MODE"] = mode,
                ["QSO_DATE"] = date,
                ["TIME_ON"] = timeOn,
                ["QSO_DATE_OFF"] = dateOff,
                ["TIME_OFF"] = timeOff,
                ["RST_SENT"] = r.RstSent ?? "",
                ["RST_RCVD"] = r.RstRcvd ?? "",
                ["GRIDSQUARE"] = r.Grid ?? "",
                ["NAME"] = r.Name ?? "",
                ["COMMENT"] = r.Comment ?? "",
                ["STATE"] = r.State ?? "",
                ["COUNTRY"] = r.Country ?? "",
                ["OPERATOR"] = operatorCall,
                ["STATION_CALLSIGN"] = myCall,
                ["MY_GRIDSQUARE"] = myGrid,
            };
            EnrichWithClubLogGeoData(fields, call);
            if (!ImportLiveLoggedQso(call, fields, adif, key))
            {
                ReleaseFailedLiveLoggedQsoClaim(key);
                Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, $"Contact with {call} NOT saved", "the logbook did not take it"));
                return $"{call} was not saved: the logbook did not take it.";
            }
            MarkLiveLoggedQsoCommitted(key);
            DebugOutput($"{Time()} [CHAT] logged {call} {band} {mode} {date} {timeOn}");
            if (ctrl != null) Sounds.PlaySoundEvent(ctrl.soundEnabled_Logged, ctrl.soundFile_Logged);
            StatusView?.ShowMessage($"Logged {call}.", false);
            ctrl?.RefreshStillNeedCache();
            return null;
        }

        // What a macro's words in braces are for a call: the report is 599 in RTTY, PSK and CW,
        // the station's signal in dB in JTTY; JTTY sends a four-character grid, as FT8 does.
        internal ChatMacros.Fillers ChatMacroFillers(string call)
        {
            var m = CurrentChatMode;
            string rst = m == ChatModes.Jtty || m == ChatModes.Js8 ? (ChatStation(call)?.Snr is int s ? DbReport(s) : null) : "599";
            string grid = (myGrid ?? "").Trim().ToUpperInvariant();
            if (m == ChatModes.Jtty && grid.Length > 4) grid = grid.Substring(0, 4);
            return new ChatMacros.Fillers { MyCall = myCall, Call = call, Rst = rst, MyGrid = grid, Exch = ReadSetting(ChatMacros.ExchKey) };
        }

        // "1234" or "123456" as HHMMSS.
        private static string Hms(string t)
        {
            t = (t ?? "").Trim().Replace(":", "");
            return t.Length == 4 ? t + "00" : t.Length == 6 ? t : "";
        }
    }
}
