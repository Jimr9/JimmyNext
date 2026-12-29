using System;
using System.Collections.Generic;
using System.Linq;

namespace WSJTX_Controller
{
    // One line in a JS8 list: who it is from (for Enter and the commands menu) and what it says.
    internal sealed class Js8Line
    {
        internal readonly string Call;
        internal readonly string Text;
        internal readonly DateTime AtUtc;
        // Activity's lines: the station's details as they were when the message came (2026-12-26).
        internal readonly string Details;
        internal Js8Line(string call, string text, DateTime atUtc, string details = null)
        {
            Call = call ?? ""; Text = text ?? ""; AtUtc = atUtc; Details = string.IsNullOrEmpty(details) ? null : details;
        }
        // Shown with "Space callsigns and grids" (Options > General); Call and Text stay compact.
        internal static bool Spaced = true;
        // "Time on each message" (Options > Chat Modes, JS8): Off, Time heard or Age, after the text.
        internal static string TimeShown = Js8.LineTimes[0];
        // The text the list box was last given, so a list can refresh the age when it changes.
        internal string Drawn;
        public override string ToString()
        {
            string t = WsjtxClient.SpaceCallsAndGrids(Details == null ? Text : Text + ", " + Details, Spaced);
            if (TimeShown == Js8.LineTimes[1]) return t + ", " + WsprHeardList.Clock(AtUtc);
            if (TimeShown == Js8.LineTimes[2]) return t + ", " + ChatHeardFields.Age(DateTime.UtcNow, AtUtc);
            return t;
        }
    }

    // JS8 the Nexus way, made easy to reach (2026-12-24, Jerry's ideas and Jim's "have what Nexus
    // has"): the settings Options > Chat Modes keeps for JS8, the commands menu, and which of the
    // window's lists a message goes in. Every setting is Nexus's own (tempo-app settings.rs), with
    // Nexus's default; EngineHost chat_host.rs passes them on with CHAT_JS8.
    internal static class Js8
    {
        internal const string WatchKey = "chatJs8Watch", CqTextKey = "chatJs8CqText", ReplyTextKey = "chatJs8ReplyText",
            SavedKey = "chatJs8Saved", InfoKey = "chatJs8Info", StatusKey = "chatJs8Status",
            HbMinKey = "chatJs8HbMin", CqMinKey = "chatJs8CqMin", IdleMinKey = "chatJs8IdleMin",
            ConfirmKey = "chatJs8Confirm", AllowKey = "chatJs8Allow", DenyKey = "chatJs8Deny",
            GroupsKey = "chatJs8Groups", AvoidAllcallKey = "chatJs8AvoidAllcall", BlockKey = "chatJs8Block",
            RxSpeedsKey = "chatJs8RxSpeeds", FilterOnKey = "chatJs8FilterOn", FilterCenterKey = "chatJs8FilterCenter",
            FilterWidthKey = "chatJs8FilterWidth",
            AutoreplyKey = "chatJs8Autoreply", RelayKey = "chatJs8Relay", HbAckKey = "chatJs8HbAck", HbNetKey = "chatJs8HbNet";

        // Nexus's defaults (settings.rs): JS8Call's.
        internal const string DefaultCqText = "CQ CQ CQ <MYGRID4>", DefaultReplyText = "HW CPY?", DefaultSaved = "TNX 73 GL";

        // The sounds Nexus has for JS8, besides a message to me (which plays the calling-me sound).
        internal static readonly (string Key, string Name)[] Sounds =
        {
            ("chatJs8SoundCq", "A CQ is heard"),
            ("chatJs8SoundHb", "A heartbeat is heard"),
            ("chatJs8SoundAck", "An acknowledgement to me"),
            ("chatJs8SoundInbox", "A message is held for me"),
            ("chatJs8SoundNew", "A new station is heard"),
        };

        // Saved messages are kept one per line in Options, joined by | in the settings file. A
        // setting never saved reads as blank, so blank is the default; a list the operator emptied
        // is saved as a lone | and stays empty (2026-12-28).
        internal static List<string> SavedMessages(Func<string, string> read)
        {
            string v = read?.Invoke(SavedKey);
            if (string.IsNullOrWhiteSpace(v)) v = DefaultSaved;
            return v.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        internal static string SavedValue(IEnumerable<string> messages)
        {
            string v = string.Join("|", (messages ?? Enumerable.Empty<string>()).Select(l => l.Replace("|", " ").Trim()).Where(l => l.Length > 0));
            return v.Length == 0 ? "|" : v;
        }

        // Blank (never saved, or cleared) is the fallback.
        internal static string Text(Func<string, string> read, string key, string fallback) =>
            read?.Invoke(key) is string v && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        internal const string LineTimeKey = "chatJs8LineTime";
        internal static readonly string[] LineTimes = { "Off", "Time heard", "Age" };
        internal static string LineTime(Func<string, string> read) => ChatModes.Pick(read, LineTimeKey, LineTimes, 0);

        // Calls, groups or words separated by spaces or commas, upper-cased, no repeats.
        internal static List<string> Words(string text) =>
            (text ?? "").ToUpperInvariant().Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Distinct().ToList();

        // A list typed one per line (the Options boxes and the message box's editor), saved as the
        // words with spaces between, as before.
        internal static string WordsFromLines(string text) => string.Join(" ", Words((text ?? "").Replace("\r", " ").Replace("\n", " ")));
        internal static string LinesFromWords(string saved) => string.Join(Environment.NewLine, Words(saved));

        private static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        private static string List(IEnumerable<string> items) => "[" + string.Join(",", items.Select(i => $"\"{Esc(i)}\"")) + "]";

        // CHAT_JS8 SET's JSON, from the saved settings: all of them at once.
        internal static string SettingsJson(Func<string, string> read)
        {
            int mask = ChatModes.Int(read, RxSpeedsKey, 1, 31, 31);
            return "{" + string.Join(",",
                $"\"cqText\":\"{Esc(Text(read, CqTextKey, DefaultCqText))}\"",
                $"\"replyText\":\"{Esc(Text(read, ReplyTextKey, DefaultReplyText))}\"",
                $"\"info\":\"{Esc(Text(read, InfoKey, ""))}\"",
                $"\"status\":\"{Esc(Text(read, StatusKey, ""))}\"",
                $"\"hbIntervalMin\":{ChatModes.Int(read, HbMinKey, 0, 1440, 0)}",
                $"\"cqIntervalMin\":{ChatModes.Int(read, CqMinKey, 0, 1440, 0)}",
                $"\"idleMin\":{ChatModes.Int(read, IdleMinKey, 0, 1440, 60)}",
                $"\"confirm\":{(ChatModes.Flag(read, ConfirmKey, true) ? "true" : "false")}",
                $"\"allow\":{List(Words(read?.Invoke(AllowKey)))}",
                $"\"deny\":{List(Words(read?.Invoke(DenyKey)))}",
                $"\"groups\":{List(Groups(read))}",
                $"\"avoidAllcall\":{(ChatModes.Flag(read, AvoidAllcallKey, false) ? "true" : "false")}",
                $"\"blocklist\":{List(Words(read?.Invoke(BlockKey)))}",
                $"\"rxSpeeds\":{mask}",
                $"\"filterOn\":{(ChatModes.Flag(read, FilterOnKey, true) ? "true" : "false")}",
                $"\"filterCenter\":{ChatModes.Int(read, FilterCenterKey, 120, 4880, 1500)}",
                $"\"filterWidth\":{ChatModes.Int(read, FilterWidthKey, 120, 5000, 2000)}") + "}";
        }

        // Joined groups, each starting with one @.
        internal static List<string> Groups(Func<string, string> read) =>
            Words(read?.Invoke(GroupsKey)).Select(g => "@" + g.TrimStart('@')).Where(g => g.Length > 1).Distinct().ToList();

        // ── The switches in the window. Persisted ones keep Nexus's defaults; the heartbeat and
        // CQ repeats are for this session only, as in Nexus, so Jimmy Next never starts up beaconing.
        internal sealed class Switch
        {
            internal readonly string Wire, Name, Key;   // Key null: this session only
            internal readonly bool Default;
            internal Switch(string wire, string name, string key, bool fallback) { Wire = wire; Name = name; Key = key; Default = fallback; }
            public override string ToString() => Name;
        }

        internal static readonly Switch[] Switches =
        {
            new Switch("hbnet", "Heartbeat networking", HbNetKey, false),
            new Switch("hb", "Heartbeat repeat", null, false),
            new Switch("hback", "Answer heartbeats", HbAckKey, false),
            new Switch("autoreply", "Auto-reply", AutoreplyKey, true),
            new Switch("confirm", "Ask before auto-reply", ConfirmKey, true),
            new Switch("relay", "Relay for other stations", RelayKey, true),
            new Switch("cq", "CQ repeat", null, false),
        };

        // ── The commands menu (Applications key on a call), JS8Call's 32, the usual ones first.
        // Text is what goes after the call in the message box (Nexus's Command::text).
        internal static readonly (string Name, string Text)[] CommonCommands =
        {
            ("73", " 73"),
        };

        // The requests a station answers by itself, in the Ask submenu (2026-12-28, Jim).
        internal static readonly (string Name, string Text)[] Asks =
        {
            ("SNR?, how well they hear you", " SNR?"), ("GRID?, their location", " GRID?"),
            ("INFO?, their station information", " INFO?"), ("STATUS?, their status", " STATUS?"),
            ("HEARING?, which stations they hear", " HEARING?"), ("QUERY MSGS, whether they hold messages for you", " QUERY MSGS"),
        };

        // Ask W1ABC: each request, which `put` puts in the message box, call and all.
        internal static void AddAsk(NativeMenu menu, string call, Action<string> put)
        {
            if (string.IsNullOrWhiteSpace(call)) { menu.Add("Ask, needs a call", null, enabled: false); return; }
            var sub = new NativeMenu();
            foreach (var a in Asks) { string text = CommandText(call, a.Text); sub.Add(a.Name, () => put(text)); }
            menu.AddSub($"Ask {call.Trim().ToUpperInvariant()}", sub);
        }

        internal static readonly (string Name, string Text)[] OtherCommands =
        {
            ("ACK", " ACK"), ("AGN?", " AGN?"), ("CMD", " CMD "), ("DIT DIT", " DIT DIT"), ("FB", " FB"),
            ("GRID", " GRID "), ("HEARING", " HEARING "), ("HEARTBEAT SNR", " HEARTBEAT SNR"), ("HW CPY?", " HW CPY?"),
            ("INFO", " INFO "), ("MSG, a message to hold", " MSG "), ("MSG TO:, a message for another station", " MSG TO:"),
            ("NACK", " NACK"), ("NO", " NO"), ("QSL", " QSL"), ("QSL?", " QSL?"), ("QUERY", " QUERY "),
            ("QUERY CALL", " QUERY CALL "), ("RR", " RR"), ("SK", " SK"), ("SNR", " SNR "), ("STATUS", " STATUS "),
            ("YES", " YES"), ("Relay, > then the station to relay to", ">"), ("Free text", " "),
        };

        // What the message box holds after a command is picked for a call.
        internal static string CommandText(string call, string commandText) =>
            string.IsNullOrWhiteSpace(call) ? "" : call.Trim().ToUpperInvariant() + commandText;

        // A macro for a call: a space between them, the call not said twice when the macro starts
        // with it, and a relay's > right against the call.
        internal static string MacroText(string call, string macro)
        {
            string text = (macro ?? "").Trim();
            if (string.IsNullOrWhiteSpace(call)) return text;
            string to = call.Trim().ToUpperInvariant();
            if (text.StartsWith(to, StringComparison.OrdinalIgnoreCase)
                && (text.Length == to.Length || text[to.Length] == ' ' || text[to.Length] == '>' || text[to.Length] == ':')) return text;
            return text.StartsWith(">") ? to + text : (to + " " + text).TrimEnd();
        }

        // ── Which lists a message goes in.
        internal static bool IsCq(string text) => ChatModes.KindOf(text, false) == Js8Kind.Cq;

        // My call, a joined group, or a watch word, as a whole word.
        internal static bool IsWatched(string text, bool toMe, string myCall, IEnumerable<string> words)
        {
            if (toMe || ChatModes.HasCall(text, myCall)) return true;
            string up = " " + (text ?? "").ToUpperInvariant().Replace(':', ' ') + " ";
            foreach (var w in words ?? Enumerable.Empty<string>())
                if (w.Length > 0 && System.Text.RegularExpressions.Regex.IsMatch(up,
                        $@"(?<![A-Z0-9@]){System.Text.RegularExpressions.Regex.Escape(w)}(?![A-Z0-9])"))
                    return true;
            return false;
        }

        // A question JS8 answers by itself, asked of my call.
        private static readonly HashSet<string> AnsweredQueries = new HashSet<string> { "SNR?", "GRID?", "INFO?", "STATUS?", "HEARING?", "AGN?", "QUERY" };
        internal static bool IsQuery(string text, string myCall) =>
            ChatModes.HasCall(text, myCall) && (text ?? "").ToUpperInvariant().Split(' ').Any(AnsweredQueries.Contains);

        // Why a query gets no automatic answer, in the operator's words; null: it does, or the
        // operator turned Auto-reply off. stop is the engine's own reason ("txOff", "idle").
        internal static string WhyNotAnswered(bool idleTripped, bool autoreply, bool confirm, string stop)
        {
            if (idleTripped || stop == "idle") return "the idle watchdog stopped automatic sending. Any send turns it back on.";
            if (autoreply && !confirm && stop == "txOff") return "transmit is off. Send a message to turn it on.";
            return null;
        }

        // The stations I am in conversation with, and the one I am working now (JS8Call's selected
        // call, Nexus's To box). Starting with another keeps the first one followed; each is ended
        // on its own (2026-12-28, Jim).
        internal sealed class Talk
        {
            internal readonly HashSet<string> Followed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal string Working { get; private set; }

            internal void Start(string call)
            {
                Working = call.Trim().ToUpperInvariant();
                if (!Working.StartsWith("@")) Followed.Add(Working);
            }

            internal bool Has(string call) => !string.IsNullOrWhiteSpace(call)
                && (Followed.Contains(call.Trim()) || string.Equals(call.Trim(), Working, StringComparison.OrdinalIgnoreCase));

            // True when it was the one being worked, so the engine has to be told.
            internal bool End(string call)
            {
                Followed.Remove(call.Trim());
                if (!string.Equals(call.Trim(), Working, StringComparison.OrdinalIgnoreCase)) return false;
                Working = null;
                return true;
            }

            internal bool EndAll()
            {
                bool was = Working != null;
                Followed.Clear();
                Working = null;
                return was;
            }

            // For the Status box; empty when there is no conversation.
            internal string StatusText()
            {
                int others = Followed.Count(c => !string.Equals(c, Working, StringComparison.OrdinalIgnoreCase));
                if (Working == null) return others == 0 ? "" : $" Following {others} station{(others == 1 ? "" : "s")}.";
                return $" Working {Working}{(others == 0 ? "" : $", following {others} other{(others == 1 ? "" : "s")}")}.";
            }
        }

        // To me, or from a station I have sent to.
        internal static bool IsConversation(string from, string text, bool toMe, string myCall, ICollection<string> workedCalls) =>
            toMe || ChatModes.HasCall(text, myCall) || (!string.IsNullOrEmpty(from) && workedCalls != null && workedCalls.Contains(from.ToUpperInvariant()));

        // The call a message I send is to: its first word when that is a call or a group.
        internal static string AddressOf(string text)
        {
            string first = (text ?? "").Trim().Split(new[] { ' ', '>' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
            if (first == null) return null;
            return ChatModes.IsCallToken(first) || (first.StartsWith("@") && first.Length > 1) ? first : null;
        }

        // The call a list line is about: a Js8Line's, or the first field of a Heard row.
        internal static string CallOf(object item)
        {
            if (item is Js8Line l) return string.IsNullOrEmpty(l.Call) ? null : l.Call;
            string s = item as string;
            if (string.IsNullOrEmpty(s)) return null;
            // A Heard row may show the call spaced ("K D 0 L S E"); a call never has a space.
            string c = s.Split(',')[0].Replace(" ", "");
            return c.Length == 0 ? null : c;
        }
    }
}
