using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WSJTX_Controller
{
    // JS8 in the chat window (2026-12-24): its own lists in place of the received text (Watch,
    // Activity and Conversation; Activity has CQs too, each line with the station's details), the
    // switches, a reply waiting for the operator's yes, the inbox, and its sounds. Newest lines
    // first; the window keeps the operator's place when lines arrive.
    public partial class WsjtxClient
    {
        internal const int Js8ActivityMax = 500, Js8WatchMax = 200, Js8ConversationMax = 300;

        internal readonly List<Js8Line> Js8Activity = new List<Js8Line>();
        internal readonly List<Js8Line> Js8Watch = new List<Js8Line>();
        internal readonly List<Js8Line> Js8Conversation = new List<Js8Line>();
        internal int Js8ListsRevision { get; private set; }

        // Stations I am in conversation with: their messages go in Conversation.
        internal readonly Js8.Talk Js8Talk = new Js8.Talk();
        private readonly HashSet<string> _js8SeenStations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _js8StationsPrimed;
        private int _js8UnreadToMe = -1;
        private DateTime _callingMeSoundUtc = DateTime.MinValue;

        // From the engine, each poll.
        internal Dictionary<string, bool> Js8SwitchStates { get; private set; } = new Dictionary<string, bool>();
        internal (string To, string Display, long FiresAtMs)? Js8Pending { get; private set; }
        internal List<Js8InboxItem> Js8Inbox { get; private set; } = new List<Js8InboxItem>();
        internal bool Js8IdleTripped { get; private set; }
        internal int Js8InboxRevision { get; private set; }

        internal sealed class Js8InboxItem
        {
            internal long Id;
            internal string From, To, Text, State;
            internal List<string> Path;
            internal DateTime AtUtc;
            public override string ToString() =>
                $"From {From} to {To}, {(State == "Unread" ? "unread" : State == "Read" ? "read" : State == "Store" ? "held for them" : "handed over")}, {AtUtc:HH:mm} UTC: {Text}";
        }

        private static void PushFront(List<Js8Line> list, Js8Line line, int max)
        {
            list.Insert(0, line);
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
        }

        private void Js8ResetSession()
        {
            Js8Activity.Clear(); Js8Watch.Clear(); Js8Conversation.Clear();
            Js8ListsRevision++;
            Js8Pending = null;
            _js8QueryFrom = null;
            Js8Inbox = new List<Js8InboxItem>();
            _js8StationsPrimed = false;
            _js8SeenStations.Clear();
            _js8UnreadToMe = -1;
        }

        // Entering JS8: Options' JS8 settings and the switches the operator left on, to the engine.
        private void Js8OnEnter()
        {
            Js8ResetSession();
            EnqueueDirectCommand($"CHAT_JS8 SET {Js8.SettingsJson(ReadSetting)}", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_JS8 SET: {(resp ?? "<no response>")}");
            });
            // The engine keeps its selected call while JS8 is closed: it follows ours again.
            EnqueueDirectCommand($"CHAT_JS8 SELECT {Js8Talk.Working}".TrimEnd(), resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_JS8 SELECT: {(resp ?? "<no response>")}");
            });
            foreach (var sw in Js8.Switches)
                if (sw.Key != null && sw.Wire != "confirm")
                    EnqueueDirectCommand($"CHAT_JS8 ARM {sw.Wire} {(ChatModes.Flag(ReadSetting, sw.Key, sw.Default) ? 1 : 0)}", resp =>
                    {
                        if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_JS8 ARM {sw.Wire}: {(resp ?? "<no response>")}");
                    });
        }

        // One whole JS8 message from the engine: which lists it goes in, what is spoken and played.
        // details: the station's details for its Activity line (null: none). Returns true when the
        // lists changed.
        private bool Js8Message(ChatMode m, string from, string text, bool toMe, bool lowConf, string details = null)
        {
            var now = DateTime.UtcNow;
            string line = string.IsNullOrEmpty(from) || text.StartsWith(from) ? text : $"{from}: {text}";
            line = line.TrimEnd();
            var item = new Js8Line(from, line, now);
            bool shown = ChatModes.Js8Shown(text, toMe, lowConf, ReadSetting);
            bool watched = Js8.IsWatched(text, toMe, myCall, Js8WatchWords());
            bool talk = Js8.IsConversation(from, text, toMe, myCall, Js8Talk.Followed);
            var kind = ChatModes.KindOf(text, false);
            bool cq = kind == Js8Kind.Cq && !string.IsNullOrEmpty(from);
            if (shown) PushFront(Js8Activity, details == null ? item : new Js8Line(from, line, now, details), Js8ActivityMax);
            if (watched) PushFront(Js8Watch, item, Js8WatchMax);
            if (talk) PushFront(Js8Conversation, item, Js8ConversationMax);
            if (!string.IsNullOrEmpty(from)) ChatLastCall = from;
            // In the log, so a tester's report shows what was heard and what became of it.
            if (toMe || talk) DebugOutput($"{Time()} [CHAT] JS8 heard{(talk ? "" : ", not for Conversation")}: {line}");
            if (toMe && Js8.IsQuery(text, myCall)) _js8QueryFrom = from;

            // Speech: Watch and Conversation lines are what the operator asked to hear; the rest
            // follows Speak what. "Nothing" is silent.
            var speak = ChatSpeakFor(m);
            if (speak != ChatSpeak.Nothing)
            {
                if (watched || talk) SpeakChat(line);
                else if (speak == ChatSpeak.Everything && shown) SpeakChat(line);
            }

            // Sounds: my call (the calling-me sound), then Nexus's JS8 sounds.
            if (toMe || ChatModes.HasCall(text, myCall)) PlayCallingMe();
            if (toMe && (" " + text.ToUpperInvariant() + " ").Contains(" ACK ")) Js8Sound("chatJs8SoundAck");
            else if (cq) Js8Sound("chatJs8SoundCq");
            else if (kind == Js8Kind.Heartbeat) Js8Sound("chatJs8SoundHb");
            bool changed = shown || watched || talk;
            if (changed) Js8ListsRevision++;
            return changed;
        }

        // What the engine sent by itself, as it goes on the air (typed messages are shown by
        // Js8Sent): a reply in Conversation and Activity, a CQ or a heartbeat in Activity.
        private void Js8SentByEngine(string from, string text)
        {
            var item = new Js8Line(from, text, DateTime.UtcNow);
            PushFront(Js8Activity, item, Js8ActivityMax);
            bool reply = ChatModes.KindOf(text, false) == Js8Kind.Other;
            if (reply) PushFront(Js8Conversation, item, Js8ConversationMax);
            Js8ListsRevision++;
            DebugOutput($"{Time()} [CHAT] JS8 sent automatically or by a button: {text}");
            if (reply && ChatSpeakFor(ChatModes.Js8) != ChatSpeak.Nothing)
                SpeakChat("Sent: " + (text.StartsWith(from + ":") ? text.Substring(from.Length + 1).Trim() : text));
        }

        // The station whose query to me this poll brought, until its reply is known to be coming.
        private string _js8QueryFrom;
        // The waiting reply the operator answered, by its time.
        private long _js8AnsweredAtMs;

        private void Js8ReplyNotSent(string why)
        {
            DebugOutput($"{Time()} [CHAT] JS8 {why}");
            Js8Say(why);
        }

        // JS8Call's message words for a macro used for `call` (null: no station), as Nexus makes
        // them: the CQ, reply, INFO and STATUS as they are sent to the engine, and <CALL> and <SNR>
        // once the station has been heard. Idle is 0, as in Nexus's own compose box.
        internal List<KeyValuePair<string, string>> Js8WordValues(string call)
        {
            var input = new Js8Words.Input
            {
                MyCall = myCall ?? "", Grid = myGrid ?? "",
                Info = Js8.Text(ReadSetting, Js8.InfoKey, ""), Status = Js8.Text(ReadSetting, Js8.StatusKey, ""),
                Cq = Js8.Text(ReadSetting, Js8.CqTextKey, Js8.DefaultCqText), Reply = Js8.Text(ReadSetting, Js8.ReplyTextKey, Js8.DefaultReplyText),
            };
            var heard = string.IsNullOrWhiteSpace(call) ? null : ChatStation(call);
            if (heard != null)
            {
                input.SelectedCall = call.Trim().ToUpperInvariant();
                input.SelectedSnrDb = heard.Snr ?? -99;
            }
            return Js8Words.Values(input);
        }

        private List<string> Js8WatchWords()
        {
            var words = Js8.Words(ReadSetting(Js8.WatchKey));
            words.AddRange(Js8.Groups(ReadSetting));
            return words;
        }

        // The calling-me sound (Options > Sounds), in every chat mode, at most every 5 seconds.
        internal void PlayCallingMe()
        {
            var now = DateTime.UtcNow;
            if ((now - _callingMeSoundUtc).TotalSeconds < 5 || ctrl == null) return;
            _callingMeSoundUtc = now;
            Sounds?.PlaySoundEvent(ctrl.soundEnabled_CallingMe, ctrl.soundFile_CallingMe);
        }

        private void Js8Sound(string key)
        {
            string file = ReadSetting(key);
            if (!string.IsNullOrWhiteSpace(file) && ChatModes.Flag(ReadSetting, key + "On", false)) Sounds?.PlaySoundEvent(true, file);
        }

        // The rest of the JS8 state: switches, a waiting reply, the inbox, a new station.
        private bool Js8State(JsonElement js8, JsonElement heardList)
        {
            bool changed = false;
            var sw = new Dictionary<string, bool>();
            bool B(string name) => js8.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            sw["hbnet"] = B("hbNet"); sw["hb"] = B("hbOn"); sw["hback"] = B("hbAck"); sw["autoreply"] = B("autoreply");
            sw["confirm"] = B("confirm"); sw["relay"] = B("relay"); sw["cq"] = B("cqOn");
            if (!sw.SequenceEqual(Js8SwitchStates)) { Js8SwitchStates = sw; changed = true; }
            bool tripped = B("idleTripped");
            if (tripped != Js8IdleTripped) { Js8IdleTripped = tripped; changed = true; }

            (string, string, long)? pending = null;
            if (js8.TryGetProperty("pending", out var p) && p.ValueKind == JsonValueKind.Object)
                pending = (p.GetProperty("to").GetString() ?? "", p.GetProperty("display").GetString() ?? "", p.GetProperty("firesAtMs").GetInt64());
            if (!Nullable.Equals(pending, Js8Pending))
            {
                // Its 89 seconds ran out with no answer.
                if (Js8Pending is var was && was.HasValue && was.Value.FiresAtMs != _js8AnsweredAtMs
                    && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= was.Value.FiresAtMs - 1000)
                    Js8ReplyNotSent($"Reply to {was.Value.To} not sent, not answered in time.");
                bool isNew = pending.HasValue && (!Js8Pending.HasValue || Js8Pending.Value.FiresAtMs != pending.Value.Item3);
                Js8Pending = pending;
                changed = true;
                if (isNew)
                {
                    string yes = ctrl?.hotkeyConfig != null ? HotkeyConfig.FormatKeysForHelp(ctrl.hotkeyConfig[HotkeyAction.ChatReplyYes]) : "";
                    string no = ctrl?.hotkeyConfig != null ? HotkeyConfig.FormatKeysForHelp(ctrl.hotkeyConfig[HotkeyAction.ChatReplyNo]) : "";
                    Notify?.Publish(new ChatTextEvent(SpaceCallsAndGrids($"Auto-reply to {pending.Value.Item1} waiting: {pending.Value.Item2}.", ctrl?.spaceCallsignsAndGrids ?? true) +
                        (yes.Length > 0 ? $" {yes} sends" : "") + (no.Length > 0 ? $", {no} drops." : ""), "JS8"));
                }
            }

            if (_js8QueryFrom is string asked)
            {
                _js8QueryFrom = null;
                string stop = js8.TryGetProperty("notArmed", out var na) && na.ValueKind == JsonValueKind.String ? na.GetString() : null;
                bool asking = pending.HasValue && string.Equals(pending.Value.Item1, asked, StringComparison.OrdinalIgnoreCase);
                if (Js8.WhyNotAnswered(tripped, sw["autoreply"], sw["confirm"], stop) is string why && !asking)
                    Js8ReplyNotSent($"{asked} not answered: {why}");
            }

            var inbox = new List<Js8InboxItem>();
            if (js8.TryGetProperty("inbox", out var ib) && ib.ValueKind == JsonValueKind.Array)
                foreach (var e in ib.EnumerateArray())
                    inbox.Add(new Js8InboxItem
                    {
                        Id = e.GetProperty("id").GetInt64(),
                        From = e.GetProperty("from").GetString() ?? "",
                        To = e.GetProperty("to").GetString() ?? "",
                        Text = e.GetProperty("text").GetString() ?? "",
                        State = e.GetProperty("state").GetString() ?? "",
                        Path = e.TryGetProperty("path", out var pv) && pv.ValueKind == JsonValueKind.Array
                            ? pv.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToList() : new List<string>(),
                        AtUtc = DateTimeOffset.FromUnixTimeMilliseconds(e.GetProperty("atMs").GetInt64()).UtcDateTime,
                    });
            if (inbox.Count != Js8Inbox.Count || inbox.Zip(Js8Inbox, (a, b) => a.Id != b.Id || a.State != b.State).Any(x => x))
            {
                Js8Inbox = inbox;
                Js8InboxRevision++;
                changed = true;
            }
            int unreadToMe = inbox.Count(x => x.State == "Unread" && ChatModes.HasCall(x.To, myCall));
            if (_js8UnreadToMe >= 0 && unreadToMe > _js8UnreadToMe) Js8Sound("chatJs8SoundInbox");
            _js8UnreadToMe = unreadToMe;

            // A new station: the first poll only learns who is already there.
            if (heardList.ValueKind == JsonValueKind.Array)
            {
                bool any = false;
                foreach (var h in heardList.EnumerateArray())
                    if (h.TryGetProperty("call", out var c) && c.GetString() is string call && _js8SeenStations.Add(call)) any = true;
                if (any && _js8StationsPrimed) Js8Sound("chatJs8SoundNew");
                _js8StationsPrimed = true;
            }
            return changed;
        }

        internal string Js8StatusExtra()
        {
            string s = Js8Talk.StatusText();
            if (Js8Pending is var p && p.HasValue) s += $" Auto-reply to {p.Value.To} waiting: {p.Value.Display}.";
            if (Js8IdleTripped) s += " The idle watchdog stopped automatic sending; any send turns it back on.";
            int unread = Js8Inbox.Count(x => x.State == "Unread" && ChatModes.HasCall(x.To, myCall));
            if (unread > 0) s += $" {unread} inbox message{(unread == 1 ? "" : "s")} for you.";
            return s;
        }

        // ── The window's JS8 actions. Each reports a refusal by speech and in the status box.
        private void Js8Verb(string verb, string what)
        {
            EnqueueDirectCommand($"CHAT_JS8 {verb}", resp =>
            {
                if (resp != null && resp.StartsWith("OK")) return;
                string why = resp == null ? "the engine did not answer" : resp.StartsWith("ERR ") ? resp.Substring(4) : resp;
                DebugOutput($"{Time()} [CHAT] CHAT_JS8 {verb}: {why}");
                Notify?.Publish(new ChatTextEvent($"{what}: {why}", "JS8"));
            }, isTxArm: verb == "CQ" || verb == "HB" || verb.StartsWith("REPLY yes"));
        }

        internal void Js8CallCq() { if (CurrentChatMode == ChatModes.Js8) Js8Verb("CQ", "CQ not sent"); }
        internal void Js8HeartbeatNow() { if (CurrentChatMode == ChatModes.Js8) Js8Verb("HB", "Heartbeat not sent"); }

        internal void Js8SetSwitch(Js8.Switch sw, bool on)
        {
            if (CurrentChatMode != ChatModes.Js8) return;
            // A repeat with no minutes set would send once and stop: say where to set them.
            if (on && (sw.Wire == "hb" || sw.Wire == "cq")
                && ChatModes.Int(ReadSetting, sw.Wire == "hb" ? Js8.HbMinKey : Js8.CqMinKey, 0, 1440, 0) == 0)
            {
                Notify?.Publish(new ChatTextEvent($"Set the {(sw.Wire == "hb" ? "heartbeat" : "CQ")} repeat minutes in Options, Chat Modes, JS8 first.", "JS8"));
                _chatWindow?.RefreshStatus();
                return;
            }
            if (on && (sw.Wire == "hb" || sw.Wire == "cq")) Js8EndAllConversations($"{sw.Name} turned on");
            if (sw.Key != null) ctrl?.SettingsIni?.Write(sw.Key, on ? "1" : "0");
            if (sw.Wire == "confirm")
                Js8Verb($"SET {{\"confirm\":{(on ? "true" : "false")}}}", "Ask before auto-reply not changed");
            else
                Js8Verb($"ARM {sw.Wire} {(on ? 1 : 0)}", $"{sw.Name} not changed");
        }

        internal void Js8AnswerReply(bool yes)
        {
            if (!(Js8Pending is var p) || !p.HasValue) { Notify?.Publish(new ChatTextEvent("No auto-reply is waiting.", "JS8")); return; }
            _js8AnsweredAtMs = p.Value.FiresAtMs;
            Js8Verb($"REPLY {(yes ? "yes" : "no")} {p.Value.FiresAtMs} {p.Value.Display}", yes ? "Reply not sent" : "Reply not dropped");
        }

        // The station I am working (JS8Call's selected call): heartbeats pause while I talk with it.
        internal void Js8Select(string call)
        {
            if (CurrentChatMode != ChatModes.Js8 || string.IsNullOrWhiteSpace(call)) return;
            Js8Talk.Start(call);
            Js8Verb($"SELECT {Js8Talk.Working}", "Station not selected");
            _chatWindow?.RefreshStatus();
        }

        // End conversation (2026-12-28, Jim): nothing is sent. The engine's selected call clears when
        // it was this one, so a paused heartbeat repeat goes on again, as emptying Nexus's To box does.
        internal void Js8EndConversation(string call)
        {
            if (CurrentChatMode != ChatModes.Js8) return;
            if (!Js8Talk.Has(call))
            {
                Js8Say(string.IsNullOrWhiteSpace(call) ? "No conversation to end." : $"No conversation with {call}.");
                return;
            }
            if (Js8Talk.End(call)) Js8Verb("SELECT", "Conversation not ended");
            if (string.Equals(ChatLastCall, call, StringComparison.OrdinalIgnoreCase)) ChatLastCall = null;
            _chatWindow?.RefreshStatus();
            DebugOutput($"{Time()} [CHAT] JS8 conversation with {call} ended by the operator");
            Js8Say($"Conversation with {call} ended.");
        }

        // A band change, or the heartbeat or CQ repeat turned on, ends them all, unspoken, as each
        // empties Nexus's To box.
        internal void Js8EndAllConversations(string why)
        {
            if (Js8Talk.Working == null && Js8Talk.Followed.Count == 0) return;
            DebugOutput($"{Time()} [CHAT] JS8 conversations ended: {why}");
            // Outside JS8 the engine is told on the way back in (Js8OnEnter).
            if (Js8Talk.EndAll() && CurrentChatMode == ChatModes.Js8) Js8Verb("SELECT", "Conversation not ended");
            _chatWindow?.RefreshStatus();
        }

        private void Js8Say(string text) =>
            Notify?.Publish(new ChatTextEvent(SpaceCallsAndGrids(text, ctrl?.spaceCallsignsAndGrids ?? true), "JS8"));

        internal void Js8InboxRead(long id) => Js8Verb($"READ {id}", "Message not marked read");
        internal void Js8InboxDelete(long id) => Js8Verb($"DELETE {id}", "Message not deleted");
        internal void Js8Store(string to, string text) => Js8Verb($"STORE {to.Trim().ToUpperInvariant()} {text.Trim()}", "Message not stored");

        // What I sent goes in Activity and Conversation; the call it is to joins Conversation.
        private void Js8Sent(string text)
        {
            string mine = string.IsNullOrEmpty(myCall) ? "Me" : myCall;
            var item = new Js8Line(mine, $"{mine}: {text.Trim()}", DateTime.UtcNow);
            PushFront(Js8Activity, item, Js8ActivityMax);
            PushFront(Js8Conversation, item, Js8ConversationMax);
            if (Js8.AddressOf(text) is string to) Js8Select(to);
            Js8ListsRevision++;
        }

        private void Js8Clear()
        {
            Js8Activity.Clear(); Js8Watch.Clear(); Js8Conversation.Clear();
            Js8ListsRevision++;
        }
    }
}
