﻿﻿using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace WSJTX_Controller
{
    // The chat window (2026-12-23): RTTY, PSK31, JTTY, JS8 and CW. Like WSPR it is its own
    // operating window and one protocol runs at a time; the FT station list, Smart Mode and
    // calling never see chat text. Entering a chat mode puts Nexus in that mode's section (or
    // JS8's tier) and arms its decoder (EngineHost chat_host.rs, CHAT_ENTER); leaving goes back to
    // the FT mode, and the dial, it came from. Nothing transmits until the operator sends.
    public partial class WsjtxClient
    {
        internal bool InChat => ChatModes.IsChat(mode);
        internal ChatMode CurrentChatMode => ChatModes.ByLabel(mode);

        private string _chatReturnMode = "FT8";
        private ulong _chatReturnDialHz;
        private int? _chatReturnBandIdx;
        private bool _chatReturnPending;
        private bool _chatEnterInFlight;
        private ChatWindow _chatWindow;

        // The chat or WSPR window now open, if any: the main window stays hidden while one is.
        internal System.Windows.Forms.Form OpenProtocolWindow =>
            _chatWindow != null && !_chatWindow.IsDisposed && _chatWindow.Visible ? _chatWindow
            : _wsprWindow != null && !_wsprWindow.IsDisposed && _wsprWindow.Visible ? (System.Windows.Forms.Form)_wsprWindow : null;
        private System.Windows.Forms.Timer _chatPollTimer;
        private bool _chatPollInFlight;
        private ChatReader _chatReader;
        private readonly CwLines _cwLines = new CwLines();
        private bool _cwSoundCardKeyer;
        private int _chatClearsPending;
        private long _chatHeardClearedMs;   // JTTY's Heard list shows only stations heard since
        // "Only text with my call": received text gathered by line, each line spoken if it has
        // my call in it.
        private ChatReader _chatCallReader;
        // Received text by line, for the calling-me sound in every mode (2026-12-24).
        private ChatReader _chatSoundReader;
        private bool _chatFocusHooked;
        private long _chatJttyLastId = -1;
        // Each station's last message, by mode then call, for the Heard list (2026-12-24).
        private readonly Dictionary<string, Dictionary<string, string>> _chatLastMessage = new Dictionary<string, Dictionary<string, string>>();
        // JTTY's messages come in pieces, by id; the whole message so far, to find who sent it.
        private readonly Dictionary<long, string> _chatJttyLines = new Dictionary<long, string>();

        private void KeepLastMessage(ChatMode m, string call, string text)
        {
            if (string.IsNullOrEmpty(call) || string.IsNullOrWhiteSpace(text)) return;
            if (!_chatLastMessage.TryGetValue(m.Key, out var byCall)) _chatLastMessage[m.Key] = byCall = new Dictionary<string, string>();
            byCall[call.ToUpperInvariant()] = text.Trim();
        }

        private string LastMessageOf(ChatMode m, string call) =>
            call != null && _chatLastMessage.TryGetValue(m.Key, out var byCall) && byCall.TryGetValue(call.ToUpperInvariant(), out var t) ? t : null;

        // What the window shows, kept here so it survives the window being closed and reopened
        // in the same session (each mode its own).
        private readonly Dictionary<string, StringBuilder> _chatTranscripts = new Dictionary<string, StringBuilder>();
        internal string ChatTranscript => CurrentChatMode is ChatMode m && _chatTranscripts.TryGetValue(m.Key, out var sb) ? sb.ToString() : "";
        internal List<string> ChatHeard { get; private set; } = new List<string>();
        internal bool ChatSending { get; private set; }
        internal string ChatSendingText { get; private set; } = "";
        internal string ChatError { get; private set; }
        internal int ChatWpm { get; private set; }
        // The last call heard; each one is noted, with when it was first heard, for logging.
        private string _chatLastCall;
        internal string ChatLastCall
        {
            get => _chatLastCall;
            private set { _chatLastCall = value; if (value != null) NoteChatStation(value, DateTime.UtcNow); }
        }

        private string ReadSetting(string key) => ctrl?.SettingsIni?.Read(key);

        internal ChatReading ChatReadingFor(ChatMode m) => ChatModes.Reading(m, ReadSetting);
        internal ChatSpeak ChatSpeakFor(ChatMode m) => ChatModes.Speak(m, ReadSetting);

        // The protocol menu and the chat window come here.
        internal void EnterChat(ChatMode m)
        {
            if (m == null) return;
            if (CurrentChatMode == m) { ShowChatWindow(); return; }
            if (_chatEnterInFlight) return;
            if (!_directConnected)
            {
                Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, $"{m.Label} is not available", "the engine is not connected"));
                return;
            }
            if (!InChat)
            {
                // Remember where FT was, coming from FT or from WSPR (which has its own memory).
                _chatReturnMode = InWspr ? _wsprReturnMode : (supportedModes.Contains(mode) ? mode : "FT8");
                _chatReturnDialHz = InWspr ? _wsprReturnDialHz : dialFrequency;
                _chatReturnBandIdx = InWspr ? _wsprReturnBandIdx : bandIdx;
            }
            if (transmitting || txEnabled) HaltTx();
            if (InWspr) _wsprTxOn = false;
            StopChatPoll();
            EnqueueDirectCommand($"CHAT_SET {ChatModes.SettingsJson(ReadSetting)}", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_SET: {(resp ?? "<no response>")}");
            });
            string wire = m == ChatModes.Psk && ChatModes.Pick(ReadSetting, ChatModes.PskModeKey, ChatModes.PskModes, 0) == "QPSK31" ? "qpsk" : m.Key;
            _chatEnterInFlight = true;
            ulong dialBefore = dialFrequency;
            MoveDialFirst(m.Label);
            EnqueueDirectCommand($"CHAT_ENTER {wire}", resp =>
            {
                _chatEnterInFlight = false;
                if (resp == null || !resp.StartsWith("OK"))
                {
                    DebugOutput($"{Time()} [CHAT] CHAT_ENTER {wire}: {(resp ?? "<no response>")}");
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, $"{m.Label} could not start",
                        resp != null && resp.StartsWith("ERR ") ? resp.Substring(4) : "the engine did not confirm"));
                    if (_dialMovedFirstHz > 0)
                    {
                        _dialMovedFirstHz = (long)dialBefore;   // and back to its dial
                        FinishDialMovedFirst(mode);
                    }
                    if (InChat) StartChatPoll();   // still in the mode we were in
                    return;
                }
                string previousMode = mode;
                mode = m.Label;
                newMode = true;
                trPeriod = null;
                ClearCalls();
                EndContact(ContactEndReason.ContextReset);
                ResetBandSession();
                ShowStatus();
                OnOperatingModeApplied(previousMode, mode);
            });
        }

        // toMode null: back to the FT mode and dial the chat window was entered from.
        internal void LeaveChat(string toMode = null)
        {
            if (!InChat) return;
            string target = string.IsNullOrEmpty(toMode) ? _chatReturnMode : toMode;
            if (target != WsprMode && !supportedModes.Contains(target)) target = "FT8";
            _chatReturnPending = target == _chatReturnMode;
            if (target == WsprMode) { EnterWspr(); return; }
            SetOperatingMode(target);   // sends CHAT_LEAVE first (ChatLeaveBeforeTierChange)
        }

        // SetOperatingMode calls this before it switches the engine's tier away from a chat mode:
        // the engine leaves the chat section, its decoders and any sending, then the tier follows.
        private void ChatLeaveBeforeTierChange()
        {
            StopChatPoll();
            EnqueueDirectCommand("CHAT_LEAVE", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_LEAVE: {(resp ?? "<no response>")}");
            });
        }

        // Called from OnOperatingModeApplied (WSPR's) for every confirmed mode change.
        private void OnChatModeApplied(string previousMode, string newMode)
        {
            // The engine sets the radio's mode itself on a mode change into or out of a chat mode
            // (RTTY LSB, FT8 and WSPR USB): the CAT mode check expects that one from now on, not
            // the one Jimmy Next last asked for (Jim, 2026-12-23: RTTY to WSPR warned "commanded LSB").
            if (ExpectedSidebandAfterModeChange(previousMode, newMode, bandToSideband(bandIdx)) is string sb)
            {
                _lastCommandedSideband = sb;
                _lastCommandedSidebandChangedUtc = DateTime.UtcNow;
                _sidebandMismatchStreak = 0;
                _sidebandMismatchAnnounced = false;
            }
            var now = ChatModes.ByLabel(newMode);
            if (now != null)
            {
                _chatReader = new ChatReader(ChatReadingFor(now));
                _chatCallReader = new ChatReader(ChatReading.Line);
                _chatSoundReader = new ChatReader(ChatReading.Line);
                ChatHeard = new List<string>();
                ChatSending = false;
                ChatError = null;
                ChatLastCall = null;
                _chatStations.Clear();
                if (!_chatTranscripts.ContainsKey(now.Key)) _chatTranscripts[now.Key] = new StringBuilder();
                if (now == ChatModes.Cw)
                {
                    var was = _chatTranscripts[now.Key];
                    if (was.Length > 0 && was[was.Length - 1] != '\n') was.Append("\r\n");
                    _cwLines.Clear();
                    _cwLines.Apply(ReadSetting);
                    _cwDecoder = ChatModes.Pick(ReadSetting, ChatModes.CwDecoderKey, ChatModes.CwDecoders, 0);
                    _cwSoundCardKeyer = ChatModes.SoundCardKeyer(ReadSetting);
                }
                // The mode's dial for this band (Options > Chat Frequencies, or Nexus's), where the
                // radio is not already there; CW goes to the CW part of the band.
                if (bandIdx is int b && ChatModes.DialHz(now, b, ReadSetting) is long hz
                    && (_dialMovedFirstHz == hz || ChatModes.RetuneOnEntry(now, (long)dialFrequency, hz)))
                {
                    _dialMovedFirstHz = 0;
                    RetuneBand(b, (uint)hz, "ChatEnter", ChatSideband(now));
                }
                if (now == ChatModes.Js8) Js8OnEnter();
                ShowChatWindow();
                StartChatPoll();
            }
            else if (ChatModes.IsChat(previousMode))
            {
                StopChatPoll();
                CloseChatWindowQuietly();
                bool retune = _chatReturnPending && newMode == _chatReturnMode && bandIdx is int b
                    && b == _chatReturnBandIdx && _chatReturnDialHz > 0
                    && bandToFreq(b) is decimal homeKHz && (ulong)(homeKHz * 1000) != _chatReturnDialHz;
                if (retune)
                {
                    _dialMovedFirstHz = 0;
                    RetuneBand((int)bandIdx, (uint)_chatReturnDialHz, "ChatReturn", bandToSideband((int)bandIdx));
                }
                if (newMode != WsprMode) HoldFtDialForReturn(retune ? _chatReturnDialHz : 0);
                _chatReturnPending = false;
            }
        }

        // The rig mode the engine is told with a chat dial; the section decides the rest
        // (Nexus's rig_mode: RTTY LSB, the keyboard modes USB, CW by its band rule).
        internal static string ChatSideband(ChatMode m) => m == ChatModes.Rtty ? "LSB" : "USB";

        // The sideband the radio is in after a mode change, when a chat mode is on either side:
        // the chat mode's own, or the new mode's band sideband when leaving chat; null otherwise.
        internal static string ExpectedSidebandAfterModeChange(string previousMode, string newMode, string newBandSideband)
        {
            var now = ChatModes.ByLabel(newMode);
            if (now != null) return ChatSideband(now);
            return ChatModes.IsChat(previousMode) ? newBandSideband : null;
        }

        private void StartChatPoll()
        {
            if (_chatPollTimer == null)
            {
                _chatPollTimer = new System.Windows.Forms.Timer { Interval = 500 };
                _chatPollTimer.Tick += (s, e) => ChatPollTick();
            }
            _chatPollTimer.Start();
        }

        private void StopChatPoll() => _chatPollTimer?.Stop();

        private void ChatPollTick()
        {
            if (!InChat) { StopChatPoll(); return; }
            // A partial word or line that has waited long enough is said now.
            if (_chatReader?.FlushIfIdle(DateTime.UtcNow) is string idle) SpeakChat(idle);
            if (_chatCallReader?.FlushIfIdle(DateTime.UtcNow) is string line) SpeakIfMine(line);
            if (_chatSoundReader?.FlushIfIdle(DateTime.UtcNow) is string heardLine && ChatModes.HasCall(heardLine, myCall)) PlayCallingMe();
            if (CurrentChatMode == ChatModes.Cw && _cwLines.Tick(DateTime.UtcNow, ChatWpm) is string ended && ended.Length > 0)
            {
                AddReceived(_chatTranscripts[ChatModes.Cw.Key], ended);
                _chatWindow?.RefreshTranscript();
            }
            if (_chatPollInFlight) return;
            _chatPollInFlight = true;
            EnqueueDirectCommand("CHAT_STATE", resp =>
            {
                _chatPollInFlight = false;
                if (resp == null || !resp.StartsWith("{") || !InChat) return;
                if (_chatClearsPending > 0) return;   // asked for before the clear: old text
                try { ApplyChatState(resp); }
                catch (Exception ex) { DebugOutput($"{Time()} [CHAT] state unreadable: {ex.Message}"); }
            });
        }

        private void ApplyChatState(string json)
        {
            var m = CurrentChatMode;
            if (m == null) return;
            using (var doc = JsonDocument.Parse(json))
            {
                var r = doc.RootElement;
                if (r.TryGetProperty("mode", out var md) && md.GetString() is string wire && wire != m.Key && !(m == ChatModes.Psk && wire == "qpsk"))
                    return;   // an answer from before a mode change
                bool wasSending = ChatSending;
                ChatSending = r.TryGetProperty("sending", out var sd) && sd.ValueKind == JsonValueKind.True;
                ChatSendingText = r.TryGetProperty("txText", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : "";
                string err = r.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String ? er.GetString() : null;
                if (!string.IsNullOrEmpty(err) && err != ChatError) DebugOutput($"{Time()} [CHAT] {m.Label}: {err}");
                bool errChanged = err != ChatError;
                ChatError = err;
                ChatWpm = r.TryGetProperty("wpm", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 0;
                int Hz(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
                _chatLogOffset = (m, Hz("logOffsetHz"));
                _chatWindow?.ShowToneInUse(m, Hz("toneHz"));
                var transcript = _chatTranscripts[m.Key];
                bool added = false, js8Changed = false;
                if (m == ChatModes.Js8 && string.IsNullOrEmpty(err) && r.TryGetProperty("js8", out var j8e)
                    && j8e.ValueKind == JsonValueKind.Object && j8e.TryGetProperty("lastError", out var le) && le.ValueKind == JsonValueKind.String)
                {
                    err = le.GetString();
                    errChanged = err != ChatError;
                    ChatError = err;
                }
                // JS8: each station's row in this same poll, for the details on its Activity line.
                Dictionary<string, JsonElement> js8Stations = null;
                ChatHeardFields.Context js8Ctx = null;
                if (m == ChatModes.Js8 && r.TryGetProperty("heard", out var hs) && hs.ValueKind == JsonValueKind.Array)
                {
                    js8Stations = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                    foreach (var h in hs.EnumerateArray())
                        if (h.TryGetProperty("call", out var hc) && hc.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(hc.GetString()))
                            js8Stations[hc.GetString()] = h;
                    js8Ctx = HeardContext(m);
                }
                if (r.TryGetProperty("new", out var nl) && nl.ValueKind == JsonValueKind.Array)
                    foreach (var n in nl.EnumerateArray())
                    {
                        string text = n.TryGetProperty("text", out var t) ? t.GetString() : null;
                        if (string.IsNullOrEmpty(text)) continue;
                        string from = n.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : "";
                        if (m == ChatModes.Js8)
                        {
                            if (n.TryGetProperty("mine", out var mn) && mn.ValueKind == JsonValueKind.True)
                            {
                                Js8SentByEngine(from, text);
                                js8Changed = true;
                                continue;
                            }
                            bool toMe = n.TryGetProperty("toMe", out var tm) && tm.ValueKind == JsonValueKind.True;
                            bool lowConf = n.TryGetProperty("lowConf", out var lc0) && lc0.ValueKind == JsonValueKind.True;
                            // Kept for the Heard list whether shown or not; a heartbeat does not replace a message.
                            if (!string.IsNullOrEmpty(from) && ChatModes.KindOf(text, false) != Js8Kind.Heartbeat)
                                KeepLastMessage(m, from, text.StartsWith(from + ":") ? text.Substring(from.Length + 1) : text);
                            // JS8 comes as whole messages, each to its lists (WsjtxClient.Js8.cs).
                            string details = js8Stations != null && !string.IsNullOrEmpty(from) && js8Stations.TryGetValue(from, out var st)
                                ? ChatHeardFields.LineDetails(m, st, ReadSetting, DateTime.UtcNow, js8Ctx) : null;
                            if (Js8Message(m, from, text, toMe, lowConf, details)) js8Changed = true;
                            continue;
                        }
                        else
                        {
                            // JTTY: "Whole band" off shows only messages near my audio tone.
                            if (m == ChatModes.Jtty && n.TryGetProperty("rx", out var rxv) && rxv.ValueKind == JsonValueKind.False
                                && !ChatModes.Flag(ReadSetting, ChatModes.JttyWholeBandKey, true))
                                continue;
                            added = true;
                            // JTTY's messages grow as they are heard: a new message starts a new line.
                            long id = n.TryGetProperty("id", out var idv) && idv.ValueKind == JsonValueKind.Number ? idv.GetInt64() : -1;
                            if (m == ChatModes.Jtty && id >= 0)
                            {
                                _chatJttyLines.TryGetValue(id, out var sofar);
                                sofar = (sofar ?? "") + text;
                                _chatJttyLines[id] = sofar;
                                if (_chatJttyLines.Count > 200) _chatJttyLines.Remove(System.Linq.Enumerable.Min(_chatJttyLines.Keys));
                                KeepLastMessage(m, ChatModes.JttySender(sofar), sofar.Replace("\r", " ").Replace("\n", " "));
                            }
                            if (m == ChatModes.Jtty && id != _chatJttyLastId)
                            {
                                if (transcript.Length > 0 && transcript[transcript.Length - 1] != '\n') transcript.Append("\r\n");
                                _chatJttyLastId = id;
                            }
                            AddReceived(transcript, m == ChatModes.Cw ? _cwLines.Add(text, DateTime.UtcNow, ChatWpm) : text);
                        }
                        if (ChatModes.LastCall(text, myCall) is string lc) ChatLastCall = lc;
                    }
                bool js8StateChanged = m == ChatModes.Js8 && r.TryGetProperty("js8", out var j8) && j8.ValueKind == JsonValueKind.Object
                    && Js8State(j8, r.TryGetProperty("heard", out var hl2) ? hl2 : default);
                // The Heard list, built after this poll's messages and inbox so each row has its newest:
                // the call, then the fields chosen on Options > Chat Modes, aged and sorted as chosen there.
                var nowUtc = DateTime.UtcNow;
                var heard = new List<string>();
                if (r.TryGetProperty("heard", out var hl) && hl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in hl.EnumerateArray()) NoteHeardStation(h);
                }
                if (r.TryGetProperty("heard", out hl) && hl.ValueKind == JsonValueKind.Array)
                    foreach (var row in ChatHeardFields.Rows(m, System.Linq.Enumerable.Where(hl.EnumerateArray(), h => m != ChatModes.Jtty || HeardSinceClear(h)), call => LastMessageOf(m, call), ReadSetting, nowUtc, HeardContext(m)))
                        heard.Add(SpaceCallsAndGrids(row, ctrl?.spaceCallsignsAndGrids ?? true));
                ChatHeard = heard;
                Js8Line.Spaced = ctrl?.spaceCallsignsAndGrids ?? true;
                Js8Line.TimeShown = Js8.LineTime(ReadSetting);
                if (js8Changed) _chatWindow?.RefreshJs8Lists();
                // The window keeps the last 20,000 characters.
                if (transcript.Length > 24000) transcript.Remove(0, transcript.Length - 20000);
                if (added) _chatWindow?.RefreshTranscript();
                if (added || js8Changed || js8StateChanged || errChanged || wasSending != ChatSending || heard.Count > 0) _chatWindow?.RefreshStatus();
            }
        }

        // What a Heard row can know beyond the station: our grid, and for JS8 the block list, the
        // stations named by relayed messages to us (Nexus's mark) and those with an unread message.
        private ChatHeardFields.Context HeardContext(ChatMode m)
        {
            var ctx = new ChatHeardFields.Context { MyGrid = myGrid };
            if (m != ChatModes.Js8) return ctx;
            ctx.Blocked = Js8.Words(ReadSetting(Js8.BlockKey));
            foreach (var e in Js8Inbox)
            {
                if (e.State != "Unread" && e.State != "Read") continue;
                if (e.State == "Unread" && !string.IsNullOrEmpty(e.From)) ctx.Keep.Add(e.From.Trim().ToUpperInvariant());
                if (e.Path == null || e.Path.Count < 2) continue;
                long at = new DateTimeOffset(DateTime.SpecifyKind(e.AtUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                foreach (var c in System.Linq.Enumerable.Skip(e.Path, 1))
                {
                    string b = ChatHeardFields.BaseCall(c);
                    if (b.Length == 0) continue;
                    if (!ctx.Relayed.TryGetValue(b, out var was) || was.AtMs < at) ctx.Relayed[b] = (e.Path[0].Trim().ToUpperInvariant(), at);
                }
            }
            return ctx;
        }

        private bool HeardSinceClear(JsonElement h) =>
            !h.TryGetProperty("atMs", out var at) || at.ValueKind != JsonValueKind.Number || at.GetDouble() > _chatHeardClearedMs;

        // Received text (RTTY, PSK31, JTTY, CW) into the window's text, the speech and my-call sound.
        private void AddReceived(StringBuilder transcript, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            string shown = text.Replace(CwLines.Wrap, '\n'), message = text.Replace(CwLines.Wrap, ' ');
            transcript.Append(shown.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            SpeakReceived(shown, message);
            if (_chatSoundReader?.Add(message, DateTime.UtcNow) is string soundLine && ChatModes.HasCall(soundLine, myCall)) PlayCallingMe();
        }

        // Received text as it arrives (RTTY, PSK31, JTTY, CW), by the Speak choice.
        // message: without CW's long-line breaks, so a message with my call is spoken to its end.
        private void SpeakReceived(string text, string message)
        {
            var now = DateTime.UtcNow;
            switch (ChatSpeakFor(CurrentChatMode))
            {
                case ChatSpeak.Everything: SpeakChat(_chatReader?.Add(text, now)); break;
                case ChatSpeak.MyCall: SpeakIfMine(_chatCallReader?.Add(message, now)); break;
            }
        }

        private void SpeakIfMine(string line)
        {
            if (line != null && ChatModes.HasCall(line, myCall)) SpeakChat(line);
        }

        private void SpeakChat(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            Notify?.Publish(new ChatTextEvent(SpaceCallsAndGrids(text, ctrl?.spaceCallsignsAndGrids ?? true), CurrentChatMode?.Label ?? ""));
        }

        // The window's Send (Enter in the compose box). Null on success, else why not.
        internal void ChatSend(string text, Action<string> done)
        {
            if (!InChat) { done?.Invoke("No chat mode is on."); return; }
            if (string.IsNullOrWhiteSpace(text)) { done?.Invoke(null); return; }
            string one = text.Replace("\r\n", " ").Replace("\n", " ");
            EnqueueDirectCommand($"CHAT_SEND {one}", resp =>
            {
                if (resp != null && resp.StartsWith("OK"))
                {
                    DebugOutput($"{Time()} [CHAT] {CurrentChatMode?.Label} sent: {one}");
                    // What I send shows in the window too, so it reads like a chat room (Jim, 2026-12-24).
                    if (CurrentChatMode == ChatModes.Js8) { Js8Sent(one); _chatWindow?.RefreshJs8Lists(); }
                    else if (CurrentChatMode is ChatMode sm && _chatTranscripts.TryGetValue(sm.Key, out var sb))
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append("\r\n");
                        sb.Append($"{(string.IsNullOrEmpty(myCall) ? "Me" : myCall)}: {one.Trim()}\r\n");
                        if (sm == ChatModes.Cw) _cwLines.LineStarted();
                        _chatWindow?.RefreshTranscript();
                    }
                    done?.Invoke(null);
                }
                else
                {
                    string why = resp == null ? "the engine did not answer" : resp.StartsWith("ERR ") ? resp.Substring(4) : resp;
                    DebugOutput($"{Time()} [CHAT] {CurrentChatMode?.Label} send refused: {why}");
                    done?.Invoke(why);
                }
            }, isTxArm: true);
        }

        // Escape in the chat window: stop sending now (Nexus's Stop TX).
        internal void ChatStop()
        {
            if (!InChat) return;
            EnqueueDirectCommand("CHAT_STOP", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_STOP: {(resp ?? "<no response>")}");
            }, isPriority: true);
        }

        // Halt in a protocol window (Escape, or the Halt Transmit hotkey): stops a chat send,
        // a tune carrier and the radio's antenna tuner. Changes nothing in the FT lists.
        internal void ProtocolHalt()
        {
            ChatStop();
            WsprHalt();
            if (tuning) ToggleTuningProcess();
            StopAntennaTunerForHalt();
        }

        // The Clear key, and a band change (Jim, 2026-12-28): the received text or lists, the message
        // being typed and what waits to be spoken. A band change clears every chat mode's, so none
        // shows the old band when it is entered next.
        internal void ChatClear(bool bandChanged = false)
        {
            var m = CurrentChatMode;
            if (m == null && !bandChanged) return;
            foreach (var kv in _chatTranscripts) if (bandChanged || kv.Key == m.Key) kv.Value.Clear();
            if (bandChanged || m == ChatModes.Cw) _cwLines.Clear();
            if (bandChanged || m == ChatModes.Js8) Js8Clear();
            if (bandChanged || m == ChatModes.Jtty)
            {
                _chatJttyLines.Clear();
                _chatHeardClearedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                ChatHeard = new List<string>();
            }
            if (bandChanged) ChatLastCall = null;   // the menus must not offer the old band's station
            _chatReader?.Clear();
            _chatCallReader?.Clear();
            _chatSoundReader?.Clear();
            if (m != null)
            {
                _chatClearsPending++;
                EnqueueDirectCommand(bandChanged ? "CHAT_CLEAR band" : "CHAT_CLEAR", resp => _chatClearsPending--);
            }
            _chatWindow?.ShowCleared();
        }

        // The window's Audio tone box: puts the decoder (and the transmit tone) on that tone.
        // CW's pitch is the one in Options too, so it is kept there.
        internal void ChatNet(int hz, Action<string> done)
        {
            var m = CurrentChatMode;
            EnqueueDirectCommand($"CHAT_NET {hz}", resp =>
            {
                bool ok = resp != null && resp.StartsWith("OK");
                if (ok && m == ChatModes.Cw) ctrl?.SettingsIni?.Write(ChatModes.CwPitchKey, hz.ToString());
                if (ok) SayChat($"{(m == ChatModes.Cw ? "CW pitch" : "Audio tone")} {hz} hertz");
                done?.Invoke(ok ? null : resp == null ? "the engine did not answer" : resp.StartsWith("ERR ") ? resp.Substring(4) : resp);
            });
        }

        // Options OK, or the window's own quick settings: the engine gets them at once.
        internal void ApplyChatSettings()
        {
            if (_chatReader != null && CurrentChatMode is ChatMode m) _chatReader.Reading = ChatReadingFor(m);
            _cwLines.Apply(ReadSetting);
            _cwSoundCardKeyer = ChatModes.SoundCardKeyer(ReadSetting);
            string decoder = ChatModes.Pick(ReadSetting, ChatModes.CwDecoderKey, ChatModes.CwDecoders, 0);
            bool newDecoder = CurrentChatMode == ChatModes.Cw && _cwDecoder != null && decoder != _cwDecoder;
            _cwDecoder = decoder;
            if (_directConnected) EnqueueDirectCommand($"CHAT_SET {ChatModes.SettingsJson(ReadSetting)}", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_SET: {(resp ?? "<no response>")}");
                else if (newDecoder) CwDecoderChanged(decoder);
            });
            if (_directConnected && CurrentChatMode == ChatModes.Js8) EnqueueDirectCommand($"CHAT_JS8 SET {Js8.SettingsJson(ReadSetting)}", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [CHAT] CHAT_JS8 SET: {(resp ?? "<no response>")}");
            });
            _chatWindow?.ChatSettingsChanged();
            _chatWindow?.RefreshStatus();
        }

        private string _cwDecoder;

        // The received text names the decoder from here on, so copied text tells which one wrote it.
        // Shown, not spoken: the Decoder box has just been read.
        private void CwDecoderChanged(string decoder)
        {
            DebugOutput($"{Time()} [CHAT] CW decoder: {decoder}");
            if (!_chatTranscripts.TryGetValue(ChatModes.Cw.Key, out var sb)) return;
            sb.Append(DecoderLine(sb.ToString(), _cwLines.Rest(), decoder));
            _cwLines.LineStarted();
            _chatWindow?.RefreshTranscript();
        }

        internal static string DecoderLine(string before, string rest, string decoder)
        {
            string all = before + rest;
            return rest + (all.Length > 0 && !all.EndsWith("\n") ? "\r\n" : "") + $"CW decoder: {decoder.Split(',')[0]}\r\n";
        }

        internal void SetChatSpeak(ChatSpeak speak)
        {
            if (!(CurrentChatMode is ChatMode m) || ctrl?.SettingsIni == null) return;
            ctrl.SettingsIni.Write(ChatModes.SpeakKey(m), ((int)speak).ToString());
            _chatReader?.Clear();
            _chatCallReader?.Clear();
        }

        internal void SetChatReading(ChatReading reading)
        {
            if (!(CurrentChatMode is ChatMode m) || ctrl?.SettingsIni == null) return;
            ctrl.SettingsIni.Write(ChatModes.ReadingKey(m), ((int)reading).ToString());
            if (_chatReader != null) _chatReader.Reading = reading;
        }

        // The Frequency box (FrequencyBox): any frequency the radio's band list knows.
        internal long ChatDialHz => (long)dialFrequency;

        internal string ChatGoToHz(long hz)
        {
            if (!(CurrentChatMode is ChatMode m)) return "No chat mode is on.";
            int? b = FreqToBandIdx(hz / 1e6);
            if (b == null) return $"{ChatModes.MHzText(hz)} is not on a band Jimmy Next knows.";
            RetuneBand((int)b, (uint)hz, "ChatGoTo", ChatSideband(m));
            return null;
        }

        // Up and Down in the Frequency box step by this (Options > Chat Modes, each mode its own).
        internal int ChatFreqStepHz() => CurrentChatMode is ChatMode m ? ChatModes.FreqStepHz(m, ReadSetting) : 10;

        internal void SayChat(string text) => Notify?.Publish(new ChatTextEvent(text, CurrentChatMode?.Label ?? ""));

        internal string ChatStatusText()
        {
            var m = CurrentChatMode;
            if (m == null) return "";
            string band = CurrentBandStr ?? "band unknown";
            string mhz = dialFrequency > 0 ? $"{ChatModes.MHzText((long)dialFrequency)} MHz" : "";
            string what = ChatSending ? "sending" : "receiving";
            string wpm = m == ChatModes.Cw && ChatWpm > 0 ? $", heard at {ChatWpm} words per minute" : "";
            string err = string.IsNullOrEmpty(ChatError) ? "" : $" {ChatError}";
            string js8 = m == ChatModes.Js8 ? Js8StatusExtra() : "";
            return $"{LinkProblemText()}{m.Label}, {band}{(mhz.Length > 0 ? ", " + mhz : "")}, {what}{wpm}.{err}{js8}";
        }

        // A protocol window's status box starts with a link problem, so it is heard first
        // (Jim, 2026-12-24). Empty when the engine and the radio are answering.
        internal string LinkProblemText()
        {
            if (!_directConnected) return "Engine not connected. ";
            if (_lastCatOk == false) return "Radio not answering on CAT. ";
            return "";
        }

        // Options > Hotkeys or Prompts changed: the windows' control names follow.
        internal void RefreshProtocolKeyNames()
        {
            if (_chatWindow != null && !_chatWindow.IsDisposed) _chatWindow.ApplyKeyNames();
            if (_wsprWindow != null && !_wsprWindow.IsDisposed) _wsprWindow.ApplyKeyNames();
            ctrl?.RefreshRadioWindowKeyNames();
        }

        // The chat and WSPR status boxes, updated as a link problem starts or clears.
        private void RefreshProtocolStatus()
        {
            if (ctrl == null || ctrl.IsDisposed || !ctrl.IsHandleCreated) return;
            ctrl.BeginInvoke(new Action(() =>
            {
                if (_chatWindow != null && !_chatWindow.IsDisposed) _chatWindow.RefreshStatus();
                if (_wsprWindow != null && !_wsprWindow.IsDisposed) _wsprWindow.RefreshStatus();
            }));
        }

        private void ShowChatWindow()
        {
            if (!_chatFocusHooked && ctrl != null)
            {
                _chatFocusHooked = true;
                ctrl.Activated += (s, e) =>
                {
                    var w = _chatWindow;
                    if (InChat && w != null && !w.IsDisposed && w.Visible)
                        ctrl.BeginInvoke(new Action(() => { if (InChat && !w.IsDisposed) w.Activate(); }));
                };
            }
            if (_chatWindow == null || _chatWindow.IsDisposed)
            {
                _chatWindow = new ChatWindow(this);
                _chatWindow.Show(ctrl);
            }
            else
            {
                _chatWindow.ModeChanged();
                if (_chatWindow.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                    _chatWindow.WindowState = System.Windows.Forms.FormWindowState.Normal;
                _chatWindow.Activate();
            }
            _chatWindow.RefreshAll();
        }

        private void CloseChatWindowQuietly()
        {
            if (_chatWindow == null || _chatWindow.IsDisposed) { _chatWindow = null; return; }
            var w = _chatWindow;
            _chatWindow = null;
            w.CloseWithoutLeaving();
        }

        internal void ChatWindowClosedByUser()
        {
            _chatWindow = null;
            LeaveChat();
        }

        internal bool ChatSelectBand(int idx) => SelectBand(idx);

        // Back on an FT mode from a chat mode or WSPR (Jim, 2026-12-24): for a moment the engine is on
        // the FT mode while the radio is still on the chat or WSPR dial, and that dial was saved as the
        // last FT dial -- closing in JS8 made the next start's FT2 sit on JS8's 7.078. The dial going
        // back to is saved now, and the radio's readings are not until it is there (or the band changes).
        private ulong _ftDialHoldHz;
        private int? _ftDialHoldBand;
        private void HoldFtDialForReturn(ulong returnHz)
        {
            if (!(bandIdx is int b)) return;
            ulong hz = returnHz > 0 ? returnHz : bandToFreq(b) is decimal kHz ? (ulong)(kHz * 1000) : 0;
            if (hz == 0) return;
            _ftDialHoldHz = hz;
            _ftDialHoldBand = b;
            if (ctrl?.Radio != null)
            {
                ctrl.Radio.LastBandIdx = b;
                ctrl.Radio.LastDialFrequencyHz = hz;
            }
        }

        // The status tick's question: may this dial be saved as the last FT dial?
        internal bool FtDialMaySave(ulong dialHz, int? band)
        {
            if (_ftDialHoldHz == 0) return true;
            if (band != _ftDialHoldBand || (dialHz > _ftDialHoldHz ? dialHz - _ftDialHoldHz : _ftDialHoldHz - dialHz) < 50)
            {
                _ftDialHoldHz = 0;
                _ftDialHoldBand = null;
                return true;
            }
            return false;
        }
    }
}
