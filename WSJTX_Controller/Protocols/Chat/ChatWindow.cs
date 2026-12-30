using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The chat window (2026-12-23), one for RTTY, PSK31, JTTY, JS8 and CW. Read top to bottom:
    // what it is doing now, the band, Go to frequency, the audio tone, the reading choice, what
    // is spoken (everything, only text with my call, or nothing), the received text (review it with the arrows), the stations heard (JTTY and JS8), the box to
    // type in (Enter sends), and the buttons. Escape stops sending at once; Close goes back to FT.
    // Its keys are set in Options > Hotkeys (Chat Window group, 2026-12-24), as the main window's are.
    // JS8 (2026-12-24, Jerry's ideas): Speed and the JS8 switches after Band, and lists in place of
    // the received text: Watch, Activity and Conversation, newest first. Activity is every message
    // heard, CQs included, each line with the station's details (2026-12-26, Jim: one list in place
    // of All activity, CQ and Heard; a line never changes once it is there). Enter on a call starts
    // the message with it; the Applications key on a call gives the JS8 commands.
    internal sealed class ChatWindow : Form, IProtocolStatusWindow
    {
        private readonly WsjtxClient _client;
        private readonly TextBox _status, _goTo, _received, _compose;
        private readonly ComboBox _band, _reading, _speak, _speed, _macroSet;
        private readonly NumericUpDown _tone;
        private readonly Label _decoderLabel;
        private readonly ComboBox _decoder;
        private bool _updatingDecoder;
        private readonly Label _bandLabel, _goToLabel, _toneLabel, _readingLabel, _speakLabel, _speedLabel, _switchesLabel,
            _receivedLabel, _activityLabel, _watchLabel, _heardLabel, _convLabel, _composeLabel, _macroSetLabel;
        private readonly ListBox _heard, _activity, _watch, _conversation;
        private readonly CheckedListBox _switches;
        private readonly Button _send, _stop, _clear, _close, _callCq, _heartbeat, _saved, _inbox;
        private bool _leaving, _updatingBand, _updatingReading, _updatingSpeak, _updatingSpeed, _updatingSwitches;
        private readonly Timer _bandSettle = new Timer { Interval = 1000 };
        private int? _chosenBand;
        private DateTime _chosenAt;
        private string _shownMode;
        private int _shownJs8Revision = -1;
        private readonly Dictionary<int, DateTime> _switchHeld = new Dictionary<int, DateTime>();
        private (HotkeyAction Action, Control Target, string Name)[] _keyTargets;
        private readonly FrequencyBox _freq;

        public ChatWindow(WsjtxClient client)
        {
            _client = client;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;
            ProtocolWindowKeys.StandInForMain(this, client);   // the operating window while a chat mode runs (as WSPR's)
            Font = new Font("Microsoft Sans Serif", 9F);
            int tab = 0;
            Label L(string text) { var l = new Label { Text = text, AutoSize = true, TabIndex = tab++ }; Controls.Add(l); return l; }
            ListBox List(string name)
            {
                var lb = new ListBox { TabIndex = tab++, IntegralHeight = false, AccessibleName = name, HorizontalScrollbar = true };
                Controls.Add(lb);
                return lb;
            }

            _status = new TextBox
            {
                ReadOnly = true, Multiline = true, TabIndex = tab++, AccessibleName = "Status",
                BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
            };
            Controls.Add(_status);
            StatusLine = new ProtocolStatusLine(_status, () => _client.ChatStatusText());

            _bandLabel = L("Band:");
            _band = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, TabIndex = tab++, AccessibleName = "Band" };
            _band.SelectedIndexChanged += (s, e) => { if (!_updatingBand) { _bandSettle.Stop(); _bandSettle.Start(); } };
            _bandSettle.Tick += Band_Changed;
            Controls.Add(_band);

            _speedLabel = L("Speed:");
            _speed = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, TabIndex = tab++, AccessibleName = "Speed" };
            _speed.Items.AddRange(ChatModes.Js8Speeds);
            _speed.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingSpeed || !(_speed.SelectedItem is string sp) || _client.ctrl?.SettingsIni == null) return;
                _client.ctrl.SettingsIni.Write(ChatModes.Js8SpeedKey, sp);
                _client.ApplyChatSettings();
            };
            Controls.Add(_speed);

            _goToLabel = L("Frequency, MHz:");
            _goTo = new TextBox { Width = 110, TabIndex = tab++, AccessibleName = "Frequency, MHz" };
            Controls.Add(_goTo);
            _freq = new FrequencyBox(_goTo, () => _client.ChatDialHz, () => _client.ChatFreqStepHz(), hz => _client.ChatGoToHz(hz), t => _client.SayChat(t));

            _toneLabel = L("Audio tone, Hz:");
            _tone = new NumericUpDown
            {
                Minimum = 200, Maximum = 5000, Increment = 10, Value = 1500, Width = 80, TabIndex = tab++,
                AccessibleName = "Audio tone, Hz",
                AccessibleDescription = "The tone you listen and send on. Type it and press Enter.",
            };
            _tone.KeyDown += Tone_KeyDown;
            Controls.Add(_tone);

            _readingLabel = L("Reading:");
            _reading = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, TabIndex = tab++, AccessibleName = "Reading" };
            _reading.Items.AddRange(ChatModes.ReadingNames);
            _reading.SelectedIndexChanged += (s, e) =>
            {
                if (!_updatingReading && _reading.SelectedIndex >= 0) _client.SetChatReading((ChatReading)_reading.SelectedIndex);
            };
            Controls.Add(_reading);

            _speakLabel = L("Speak what:");
            _speak = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, TabIndex = tab++, AccessibleName = "Speak what" };
            _speak.Items.AddRange(ChatModes.SpeakNames);
            _speak.SelectedIndexChanged += (s, e) =>
            {
                if (!_updatingSpeak && _speak.SelectedIndex >= 0) _client.SetChatSpeak((ChatSpeak)_speak.SelectedIndex);
            };
            Controls.Add(_speak);

            // RTTY, PSK and JTTY: which macros Shift+F1 to Shift+F8 and the menus use (2026-12-25).
            _macroSetLabel = L("Macro set:");
            _macroSet = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, TabIndex = tab++, AccessibleName = "Macro set" };
            _macroSet.Items.AddRange(ChatMacros.SetNames);
            _macroSet.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingMacroSet || _macroSet.SelectedIndex < 0 || !(_client.CurrentChatMode is ChatMode mm)) return;
                _client.ctrl?.SettingsIni?.Write(ChatMacros.SetKey(mm), ChatMacros.SetNames[_macroSet.SelectedIndex]);
            };
            Controls.Add(_macroSet);

            // CW: the decoder, changed while it runs (Jim, 2026-12-29); the same setting as in Options.
            _decoderLabel = L("Decoder:");
            _decoder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 216, TabIndex = tab++, AccessibleName = "Decoder" };
            _decoder.Items.AddRange(ChatModes.CwDecoders);
            _decoder.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingDecoder || !(_decoder.SelectedItem is string d) || _client.ctrl?.SettingsIni == null) return;
                _client.ctrl.SettingsIni.Write(ChatModes.CwDecoderKey, d);
                _client.ApplyChatSettings();
            };
            Controls.Add(_decoder);

            _switchesLabel = L("JS8 switches:");
            _switches = new CheckedListBox
            {
                TabIndex = tab++, IntegralHeight = false, CheckOnClick = true, AccessibleName = "JS8 switches",
                AccessibleDescription = "Space turns a switch on or off.",
            };
            _switches.Items.AddRange(Js8.Switches);
            _switches.ItemCheck += Switches_ItemCheck;
            Controls.Add(_switches);

            _receivedLabel = L("Received:");
            _received = new TextBox
            {
                ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, TabIndex = tab++,
                AccessibleName = "Received text", BackColor = SystemColors.Window,
            };
            Controls.Add(_received);

            // Watch first: it sits beside the switches, Activity under them (Jim, 2026-12-24).
            // Heard is JTTY's (JS8's stations are in Activity).
            _watchLabel = L("Watch:");
            _watch = List("Watch");
            _activityLabel = L("Activity:");
            _activity = List("Activity");
            _heardLabel = L("Heard:");
            _heard = List("Heard");
            _convLabel = L("Conversation:");
            _conversation = List("Conversation");
            foreach (var lb in new[] { _activity, _watch, _heard, _conversation })
            {
                lb.KeyDown += CallList_KeyDown;
                lb.MouseUp += CallList_MouseUp;
                MouseRows.DoubleClickDoes(lb, () => PutSelectedCall(lb));
            }

            _composeLabel = L("Type a message, Enter sends:");
            _compose = new TextBox { TabIndex = tab++, AccessibleName = "Message" };
            _compose.KeyDown += Compose_KeyDown;
            _compose.MouseUp += Compose_MouseUp;
            Controls.Add(_compose);

            _send = MakeButton("Send", "Send", tab++);
            _send.Click += (s, e) => Send();
            _stop = MakeButton("Stop", "Stop sending", tab++);
            _stop.Click += (s, e) => _client.ChatStop();
            _callCq = MakeButton("Call CQ", "Call CQ", tab++);
            _callCq.Click += (s, e) => _client.Js8CallCq();
            _heartbeat = MakeButton("Heartbeat", "Heartbeat", tab++);
            _heartbeat.Click += (s, e) => _client.Js8HeartbeatNow();
            _saved = MakeButton("Macros", "Macros", tab++);
            _saved.Click += (s, e) => ShowSavedMessages();
            _inbox = MakeButton("Inbox", "Inbox", tab++);
            _inbox.Click += (s, e) => { using (var d = new Js8InboxDlg(_client)) d.ShowDialog(this); };
            _clear = MakeButton("Clear", "Clear received text and message", tab++);
            _clear.Click += (s, e) => _client.ChatClear();
            _close = MakeButton("Close", "Close, back to FT", tab++);
            _close.Click += (s, e) => Close();
            // The shared look (theme, text size, list colours). The layout below is in pixels at
            // normal text size, so it is laid out again whenever the text size changes.
            AppLook.Attach(this);
            AppLook.AfterChange(this, () => { if (!IsDisposed && _client.CurrentChatMode is ChatMode lm) LayoutFor(lm); });
            ModeChanged();
        }

        // The window's keys for the mode shown. The lists go by position, as Ctrl+1 to 4 do in
        // the main window: first list Ctrl+1, second Ctrl+2 and so on (Jim, 2026-12-24).
        private void BuildKeyTargets(ChatMode m)
        {
            var lists = m == ChatModes.Js8
                ? new (HotkeyAction, Control, string)[]
                {
                    (HotkeyAction.ChatList1, _watch, "Watch"),
                    (HotkeyAction.ChatList2, _activity, "Activity"),
                    (HotkeyAction.ChatList3, _conversation, "Conversation"),
                    (HotkeyAction.ChatList4, _switches, "JS8 switches"),
                }
                : m.HasHeardList
                    ? new (HotkeyAction, Control, string)[] { (HotkeyAction.ChatList1, _received, "Received text"), (HotkeyAction.ChatList2, _heard, "Heard") }
                    : new (HotkeyAction, Control, string)[] { (HotkeyAction.ChatList1, _received, "Received text") };
            var all = new System.Collections.Generic.List<(HotkeyAction, Control, string)>
            {
                (HotkeyAction.NavStatus, _status, "Status"),
                (HotkeyAction.ChatFocusBand, _band, "Band"),
                (HotkeyAction.ChatFocusSpeed, _speed, "Speed"),
                (HotkeyAction.ChatFocusGoTo, _goTo, "Frequency, MHz"),
                (HotkeyAction.ChatFocusTone, _tone, m == ChatModes.Cw ? "CW pitch, Hz" : "Audio tone, Hz"),
                (HotkeyAction.ChatFocusReading, _reading, "Reading"),
                (HotkeyAction.ChatFocusSpeak, _speak, "Speak what"),
                (HotkeyAction.ChatFocusMacroSet, _macroSet, "Macro set"),
                (HotkeyAction.ChatFocusCwDecoder, _decoder, "Decoder"),
            };
            all.AddRange(lists);
            all.AddRange(new (HotkeyAction, Control, string)[]
            {
                (HotkeyAction.ChatFocusMessage, _compose, "Message"),
                (HotkeyAction.ChatSend, _send, "Send"),
                (HotkeyAction.ChatStopSend, _stop, "Stop sending"),
                (HotkeyAction.ChatCallCq, _callCq, "Call CQ"),
                (HotkeyAction.ChatHeartbeat, _heartbeat, "Heartbeat"),
                (HotkeyAction.ChatSavedMessages, _saved, "Macros"),
                (HotkeyAction.ChatInbox, _inbox, "Inbox"),
                (HotkeyAction.ChatClear, _clear, "Clear received text and message"),
                (HotkeyAction.ChatClose, _close, "Close, back to FT"),
            });
            _keyTargets = all.ToArray();
        }

        private Button MakeButton(string text, string name, int tab)
        {
            var b = new Button { Text = text, AccessibleName = name, TabIndex = tab };
            Controls.Add(b);
            return b;
        }

        // Each control's name with its key after it when Prompts is on (Options > Hotkeys keys).
        // In JS8, Clear empties the lists, and an empty list says so (Jim, 2026-12-24).
        public ProtocolStatusLine StatusLine { get; }

        internal void ApplyKeyNames()
        {
            if (_keyTargets == null || _client.ctrl == null) return;
            bool js8 = _client.CurrentChatMode == ChatModes.Js8;
            foreach (var t in _keyTargets)
            {
                string name = t.Name;
                if (t.Target == _clear && js8) name = "Clear lists and message";
                else if (t.Target is ListBox lb && lb.Items.Count == 0) name += ", none yet";
                string full = _client.ctrl.ProtocolKeyName(name, t.Action);
                if (t.Target.AccessibleName != full) t.Target.AccessibleName = full;
            }
        }

        internal string FocusedListCall() => ProtocolWindowKeys.FocusedListCall(ActiveControl);

        // The station being worked: the one the focus is on in a list, else the call typed at the
        // start of the message (2026-12-28, Jim), else the one last picked (Enter on a call, a JS8
        // command), else the last call heard.
        private string _pickedCall;
        private DateTime _pickedAt;
        private void Picked(string call) { if (!string.Equals(call, _pickedCall, StringComparison.OrdinalIgnoreCase)) { _pickedCall = call; _pickedAt = DateTime.UtcNow; } }
        private string TypedCall() => ChatModes.TypedCall(_compose.Text, _client.myCall, _client.CurrentChatMode == ChatModes.Js8);
        private string WorkingCall() => FocusedListCall() ?? TypedCall() ?? _pickedCall ?? _client.ChatLastCall;

        // The station is no longer the one being worked, nor the one a message box with only its
        // call in it is for.
        private void EndConversation(string call)
        {
            if (_client.Js8Talk.Has(call))
            {
                if (string.Equals(call, _pickedCall, StringComparison.OrdinalIgnoreCase)) _pickedCall = null;
                if (string.Equals(call, _compose.Text.Trim(), StringComparison.OrdinalIgnoreCase)) _compose.Clear();
            }
            _client.Js8EndConversation(call);
        }

        private void AddEndConversation(NativeMenu menu, string call)
        {
            if (_client.CurrentChatMode == ChatModes.Js8 && _client.Js8Talk.Has(call))
                menu.Add($"End conversation with {call}", () => EndConversation(call));
        }

        // Log contact (2026-12-25, Jim; Nexus's log strip): the Add QSO dialog filled in for the
        // station, the report received left to type; logged as an FT contact is, uploads and all.
        internal void LogContact(string call)
        {
            call = call ?? WorkingCall();
            if (call != null && call.StartsWith("@")) call = null;   // a JS8 group is not a station to log
            var m = _client.CurrentChatMode;
            if (m == null) return;
            DateTime? picked = call != null && string.Equals(call, _pickedCall, StringComparison.OrdinalIgnoreCase) ? _pickedAt : (DateTime?)null;
            var draft = _client.ChatContactDraft(call ?? "", picked);
            var back = ActiveControl;
            using (var dlg = new EditQsoDlg(draft, $"Log contact, {m.Label}", c => _client.ctrl?.LookupForLog(c), isNewEntry: true,
                onSubmit: q => _client.LogChatContact(q, _client.ChatContactFreqHz(q.Callsign)), oneContact: true))
            {
                dlg.ShowDialog(this);
            }
            if (back != null && !back.IsDisposed && back.CanFocus) back.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { _freq.Restore(); _client.ProtocolHalt(); return true; }
            var hk = _client.ctrl?.hotkeyConfig;
            // Shift+F1 to Shift+F8: that macro in the message box, for the station being worked.
            if (hk != null && keyData != Keys.None)
                for (int i = 0; i < ChatMacros.Count; i++)
                    if (keyData == hk[HotkeyAction.ChatMacro1 + i]) { UseMacro(i, WorkingCall(), send: false); return true; }
            // Add Manual QSO's key (Options > Hotkeys) logs the station being worked here.
            if (hk != null && keyData != Keys.None && keyData == hk[HotkeyAction.AddManualQso]) { LogContact(null); return true; }
            if (hk != null && _client.CurrentChatMode == ChatModes.Js8 && keyData != Keys.None)
            {
                if (keyData == hk[HotkeyAction.ChatReplyYes]) { _client.Js8AnswerReply(true); return true; }
                if (keyData == hk[HotkeyAction.ChatReplyNo]) { _client.Js8AnswerReply(false); return true; }
                if (keyData == hk[HotkeyAction.ChatEndConversation]) { EndConversation(FocusedListCall() ?? TypedCall() ?? _client.Js8Talk.Working); return true; }
            }
            if (ProtocolWindowKeys.CopyCall(ActiveControl, keyData)) return true;
            if (ProtocolWindowKeys.Handle(_client.ctrl, _keyTargets, keyData)) return true;
            // This protocol's band keys (Options > Chat Frequencies): the same as picking the band.
            if (_client.CurrentChatMode is ChatMode bm)
            {
                Func<string, string> read = k => _client.ctrl?.SettingsIni?.Read(k);
                int b = ProtocolBandKeys.BandFor(keyData, ChatModes.BandIndexes(bm, read), i => ProtocolBandKeys.ChatKey(bm, i), read);
                if (b >= 0) { _client.ChatSelectBand(b); return true; }
            }
            if (_client.ctrl != null && _client.ctrl.HandleProtocolWindowKey(ref msg, keyData, this)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _bandSettle.Stop();
            _bandSettle.Dispose();
            base.OnFormClosed(e);
            if (!_leaving) _client.ChatWindowClosedByUser();
        }

        internal void CloseWithoutLeaving()
        {
            _leaving = true;
            Close();
        }

        // ── Layout: JS8 has its own; the other modes keep the received text. Every number is in
        // pixels at normal text size; AppLook.Px makes it larger with Options' text size.
        private static void Place(Control c, int x, int y, int w = -1, int h = -1)
        {
            c.Location = AppLook.Px(new Point(x, y));
            if (w > 0 && h > 0) c.Size = new Size(AppLook.Px(w), AppLook.Px(h));
            else if (w > 0) c.Width = AppLook.Px(w);
        }

        private void LayoutFor(ChatMode m)
        {
            bool js8 = m == ChatModes.Js8;
            SuspendLayout();
            foreach (var c in new Control[] { _speedLabel, _speed, _switchesLabel, _switches, _activityLabel, _activity, _watchLabel, _watch,
                _convLabel, _conversation, _callCq, _heartbeat, _saved, _inbox })
                c.Visible = js8;
            _receivedLabel.Visible = _received.Visible = !js8;
            ShowTone(m);
            // JS8 messages arrive whole, so Reading has nothing to gather there (Jim, 2026-12-24).
            _readingLabel.Visible = _reading.Visible = !js8;
            _macroSetLabel.Visible = _macroSet.Visible = !js8 && ChatMacros.SetCount(m) > 1;
            _decoderLabel.Visible = _decoder.Visible = m == ChatModes.Cw;
            ShowDecoder();
            _updatingMacroSet = true;
            _macroSet.SelectedIndex = ChatMacros.SetCount(m) > 1 ? ChatMacros.CurrentSet(m, k => _client.ctrl?.SettingsIni?.Read(k)) : -1;
            _updatingMacroSet = false;
            _heardLabel.Visible = _heard.Visible = m.HasHeardList && !js8;
            if (js8)
            {
                MinimumSize = Size.Empty;
                ClientSize = new Size(AppLook.Px(780), AppLook.Px(744));
                Place(_status, 8, 8, 764, 36);
                Place(_bandLabel, 8, 53); Place(_band, 60, 50, 170);
                Place(_speedLabel, 250, 53); Place(_speed, 300, 50, 100);
                Place(_goToLabel, 420, 53); Place(_goTo, 530, 50, 110);
                Place(_speakLabel, 8, 85); Place(_speak, 100, 82, 220);
                Place(_switchesLabel, 8, 114); Place(_switches, 8, 134, 300, 110);
                Place(_watchLabel, 320, 114); Place(_watch, 320, 134, 452, 110);
                Place(_activityLabel, 8, 250); Place(_activity, 8, 270, 764, 266);
                Place(_convLabel, 8, 542); Place(_conversation, 8, 562, 764, 90);
                Place(_composeLabel, 8, 658); Place(_compose, 8, 678, 764);
                int x = 8;
                foreach (var b in new[] { _send, _stop, _callCq, _heartbeat, _saved, _inbox, _clear, _close })
                {
                    Place(b, x, 710, 76);
                    x += 76 + 8;
                }
                MinimumSize = Size;
            }
            else
            {
                MinimumSize = Size.Empty;
                ClientSize = new Size(AppLook.Px(640), AppLook.Px(634));
                Place(_status, 8, 8, 620, 36);
                Place(_bandLabel, 8, 53); Place(_band, 70, 50, 170);
                Place(_goToLabel, 260, 53); Place(_goTo, 370, 50, 110);
                Place(_toneLabel, 8, 85); Place(_tone, 110, 82, 80);
                Place(_readingLabel, 260, 85); Place(_reading, 330, 82, 150);
                Place(_speakLabel, 8, 117); Place(_speak, 110, 114, 220);
                Place(_macroSetLabel, 350, 117); Place(_macroSet, 440, 114, 150);
                Place(_decoderLabel, 350, 117); Place(_decoder, 412, 114, 216);
                Place(_receivedLabel, 8, 148);
                Place(_heardLabel, 8, 394); Place(_heard, 8, 414, 620, 80);
                int bottom = m.HasHeardList ? 388 : 488;
                Place(_received, 8, 168, 620, bottom - 168);
                Place(_composeLabel, 8, 500); Place(_compose, 8, 520, 620);
                Place(_send, 8, 600, 90); Place(_stop, 104, 600, 90);
                Place(_clear, 200, 600, 90); Place(_close, 538, 600, 90);
                MinimumSize = Size;
            }
            ResumeLayout();
            // Larger text can make the window taller than the screen: it then fits and scrolls.
            if (IsHandleCreated && Visible) AppLook.FitToScreen(this);
        }

        // The tone box, only where the tone does something; in CW it is the pitch.
        private void ShowTone(ChatMode m)
        {
            bool show = ChatModes.HasTone(m, k => _client.ctrl?.SettingsIni?.Read(k));
            if (!show && _tone.ContainsFocus) _compose.Focus();
            _toneLabel.Visible = _tone.Visible = show;
            _toneLabel.Text = m == ChatModes.Cw ? "CW pitch, Hz:" : "Audio tone, Hz:";
            _tone.AccessibleDescription = m == ChatModes.Cw ? "Type it and press Enter." : "The tone you listen and send on. Type it and press Enter.";
            var (min, max) = ChatModes.ToneRange(m);
            _tone.Minimum = min;
            _tone.Maximum = max;
        }

        private void ShowDecoder()
        {
            _updatingDecoder = true;
            _decoder.SelectedItem = ChatModes.Pick(k => _client.ctrl?.SettingsIni?.Read(k), ChatModes.CwDecoderKey, ChatModes.CwDecoders, 0);
            _updatingDecoder = false;
        }

        private ChatMode _toneShownFor;

        // The tone the engine is really on. A tone being typed is left alone.
        internal void ShowToneInUse(ChatMode m, int hz)
        {
            if (IsDisposed || hz <= 0 || (_toneShownFor == m && _tone.ContainsFocus)) return;
            _toneShownFor = m;
            decimal v = Math.Max(_tone.Minimum, Math.Min(_tone.Maximum, hz));
            if (_tone.Value != v) _tone.Value = v;
        }

        // Options OK: the CW decoder or keyer may have changed.
        internal void ChatSettingsChanged()
        {
            if (IsDisposed || !(_client.CurrentChatMode is ChatMode m)) return;
            ShowTone(m);
            ShowDecoder();
            if (m == ChatModes.Cw) _tone.Value = ChatModes.Int(k => _client.ctrl?.SettingsIni?.Read(k), ChatModes.CwPitchKey, 300, 1200, 600);
        }

        // A different chat mode in the same window: its title, bands, tone, reading and lists.
        internal void ModeChanged()
        {
            var m = _client.CurrentChatMode;
            if (m == null) return;
            if (_shownMode == m.Label) return;
            _shownMode = m.Label;
            BuildKeyTargets(m);
            Text = AccessibleName = WsjtxClient.WindowTitle(_client.pgmName, m.Label);
            _updatingBand = true;
            _band.Items.Clear();
            Func<string, string> read = k => _client.ctrl?.SettingsIni?.Read(k);
            foreach (int i in ChatModes.BandIndexes(m, read))
            {
                string label = $"{WsjtxClient.BandMeters[i]}m";
                if (m.HasFrequencyList && ChatModes.DialHz(m, i, read) is long hz) label += $", {ChatModes.MHzText(hz)}";
                _band.Items.Add(new BandItem(i, label));
            }
            _updatingBand = false;
            LayoutFor(m);
            ApplyKeyNames();
            if (m == ChatModes.Cw)
                _tone.Value = ChatModes.Int(read, ChatModes.CwPitchKey, 300, 1200, 600);
            if (m == ChatModes.Js8)
            {
                _updatingSpeed = true;
                _speed.SelectedItem = ChatModes.Pick(read, ChatModes.Js8SpeedKey, ChatModes.Js8Speeds, 1);
                _updatingSpeed = false;
                _shownJs8Revision = -1;
                RefreshJs8Lists();
            }
            _updatingReading = true;
            _reading.SelectedIndex = (int)_client.ChatReadingFor(m);
            _updatingReading = false;
            _updatingSpeak = true;
            _speak.SelectedIndex = (int)_client.ChatSpeakFor(m);
            _updatingSpeak = false;
            _displayed = "";
            _received.Text = "";
        }

        internal void RefreshAll()
        {
            ModeChanged();
            RefreshTranscript();
            RefreshJs8Lists();
            RefreshStatus();
        }

        internal void RefreshStatus()
        {
            if (IsDisposed) return;
            StatusLine.Refresh();
            _freq.Refresh();
            var heard = _client.ChatHeard;
            if (_heard.Visible && !_heard.Items.Cast<string>().SequenceEqual(heard))
            {
                string sel = _heard.SelectedItem as string;
                string key = sel?.Split(',')[0];
                _heard.BeginUpdate();
                var shownCalls = _heard.Items.Cast<string>().Select(h => h.Split(',')[0]);
                if (shownCalls.SequenceEqual(heard.Select(h => h.Split(',')[0])))
                {
                    // The same stations in the same order: only the rows that changed (an age, a
                    // report) are rewritten, so the place in the list stays put.
                    for (int i = 0; i < heard.Count; i++)
                        if ((string)_heard.Items[i] != heard[i]) _heard.Items[i] = heard[i];
                }
                else
                {
                    _heard.Items.Clear();
                    foreach (var h in heard) _heard.Items.Add(h);
                    int keep = key == null ? -1 : heard.FindIndex(h => h.Split(',')[0] == key);
                    if (keep >= 0) _heard.SelectedIndex = keep;
                }
                _heard.EndUpdate();
                _heardLabel.Text = heard.Count == 0 ? "Heard: none yet" : $"Heard: {heard.Count}";
                ApplyKeyNames();
            }
            if (_switches.Visible) RefreshSwitches();
            RefreshLineTimes();
            int? idx = _client.CurrentBandIndex;
            if (_chosenBand.HasValue && (idx == _chosenBand || DateTime.UtcNow - _chosenAt > TimeSpan.FromSeconds(15)))
                _chosenBand = null;
            if (_band.Focused || _bandSettle.Enabled || _chosenBand.HasValue) return;
            _updatingBand = true;
            for (int i = 0; i < _band.Items.Count; i++)
                if (((BandItem)_band.Items[i]).Index == idx && _band.SelectedIndex != i) { _band.SelectedIndex = i; break; }
            _updatingBand = false;
        }

        // The switches follow what the engine says, except one the operator just changed, which
        // waits a moment for the engine to catch up (or to refuse it).
        private void RefreshSwitches()
        {
            var states = _client.Js8SwitchStates;
            if (states == null || states.Count == 0) return;
            _updatingSwitches = true;
            for (int i = 0; i < _switches.Items.Count; i++)
            {
                if (_switchHeld.TryGetValue(i, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(3)) continue;
                var sw = (Js8.Switch)_switches.Items[i];
                if (states.TryGetValue(sw.Wire, out bool on) && _switches.GetItemChecked(i) != on) _switches.SetItemChecked(i, on);
            }
            _updatingSwitches = false;
        }

        private void Switches_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_updatingSwitches) return;
            _switchHeld[e.Index] = DateTime.UtcNow;
            _client.Js8SetSwitch((Js8.Switch)_switches.Items[e.Index], e.NewValue == CheckState.Checked);
        }

        // JS8's lists: new lines go in at the top without moving the operator's place.
        internal void RefreshJs8Lists()
        {
            if (IsDisposed || _client.CurrentChatMode != ChatModes.Js8) return;
            if (_shownJs8Revision == _client.Js8ListsRevision) return;
            _shownJs8Revision = _client.Js8ListsRevision;
            Sync(_activity, _client.Js8Activity);
            Sync(_watch, _client.Js8Watch);
            Sync(_conversation, _client.Js8Conversation);
            _activityLabel.Text = $"Activity: {_client.Js8Activity.Count}";
            _watchLabel.Text = $"Watch: {_client.Js8Watch.Count}";
            _convLabel.Text = $"Conversation: {_client.Js8Conversation.Count}";
            ApplyKeyNames();
        }

        // "Time on each message": an age changes as the minutes pass, and every line changes when
        // the setting does. The line being read keeps its text until the focus leaves it.
        private string _timesShownAs = Js8Line.TimeShown;
        private int _timesMinute = -1;
        private void RefreshLineTimes()
        {
            int minute = (int)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute);
            if (_timesShownAs == Js8Line.TimeShown && (Js8Line.TimeShown != Js8.LineTimes[2] || minute == _timesMinute)) return;
            _timesShownAs = Js8Line.TimeShown;
            _timesMinute = minute;
            foreach (var lb in new[] { _activity, _watch, _conversation })
            {
                if (!lb.Visible) continue;
                lb.BeginUpdate();
                for (int i = 0; i < lb.Items.Count; i++)
                {
                    if (lb.Focused && i == lb.SelectedIndex) continue;
                    if (!(lb.Items[i] is Js8Line l)) continue;
                    string t = l.ToString();
                    if (t == l.Drawn) continue;
                    l.Drawn = t;
                    lb.Items[i] = l;
                }
                lb.EndUpdate();
            }
        }

        private static void Sync(ListBox lb, List<Js8Line> items)
        {
            var want = new HashSet<Js8Line>(items);
            var have = lb.Items.Cast<object>().OfType<Js8Line>().ToList();
            lb.BeginUpdate();
            // Lines no longer in the list (trimmed, or cleared).
            for (int i = lb.Items.Count - 1; i >= 0; i--)
                if (!(lb.Items[i] is Js8Line l) || !want.Contains(l)) lb.Items.RemoveAt(i);
            // New lines are the ones before the first line already shown.
            var shown = new HashSet<Js8Line>(lb.Items.Cast<Js8Line>());
            int firstShown = items.FindIndex(shown.Contains);
            int newCount = firstShown < 0 ? items.Count : firstShown;
            for (int i = newCount - 1; i >= 0; i--) lb.Items.Insert(0, items[i]);
            // Anything still out of order (after Clear): show the list as it is.
            if (!lb.Items.Cast<Js8Line>().SequenceEqual(items))
            {
                object sel = lb.SelectedItem;
                lb.Items.Clear();
                foreach (var l in items) lb.Items.Add(l);
                if (sel != null && lb.Items.Contains(sel)) lb.SelectedItem = sel;
            }
            foreach (var l in items) if (l.Drawn == null) l.Drawn = l.ToString();
            lb.EndUpdate();
        }

        private string _displayed = "";

        // New text is added at the end without moving the place of someone reading the box.
        internal void ShowCleared()
        {
            if (IsDisposed) return;
            _compose.Clear();
            RefreshTranscript();
            RefreshJs8Lists();
            RefreshStatus();
        }

        internal void RefreshTranscript()
        {
            if (IsDisposed) return;
            string all = _client.ChatTranscript;
            if (all == _displayed) return;
            if (all.StartsWith(_displayed) && _displayed.Length > 0)
            {
                string add = all.Substring(_displayed.Length);
                if (_received.Focused)
                {
                    int start = _received.SelectionStart, len = _received.SelectionLength;
                    _received.Select(_received.TextLength, 0);
                    _received.SelectedText = add;
                    _received.Select(start, len);
                }
                else _received.AppendText(add);
            }
            else
            {
                _received.Text = all;
                if (!_received.Focused) { _received.SelectionStart = _received.TextLength; _received.ScrollToCaret(); }
            }
            _displayed = all;
        }

        private void Send()
        {
            string text = _compose.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            _send.Enabled = false;
            _client.ChatSend(text, why =>
            {
                if (IsDisposed) return;
                _send.Enabled = true;
                if (why == null) _compose.Clear();
                else MessageBox.Show(this, why, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }

        // JS8: the message box's own menu edits the watch words and groups (the same
        // settings as Options > Chat Modes, JS8), saved and sent to the engine at once (Jim, 2026-12-24).
        private void Compose_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && _client.CurrentChatMode == ChatModes.Js8) ShowMessageMenu(e.Location);
        }

        private void ShowMessageMenu(Point at)
        {
            var menu = new NativeMenu();
            string call = TypedCall() ?? WorkingCall();   // a right-click can leave the focus in a list
            menu.Add(call == null || call.StartsWith("@") ? "Log contact…" : $"Log contact with {call}…", () => LogContact(call));
            AddEndConversation(menu, TypedCall() ?? _client.Js8Talk.Working);
            AddMacroItems(menu, call);
            if (_client.CurrentChatMode != ChatModes.Js8) { menu.Show(_compose, at); return; }
            menu.Separator();
            menu.Add("Edit watch words", () => EditJs8Words(Js8.WatchKey, "Watch words", "Watch words and calls, one per line:"));
            menu.Add("Edit groups", () => EditJs8Words(Js8.GroupsKey, "Groups", "Groups you join, one per line, such as @ARES:"));
            menu.Add("Edit allow list", () => EditJs8Words(Js8.AllowKey, "Allow list", "Auto-reply only to these calls, one per line, empty is everyone:"));
            menu.Add("Edit deny list", () => EditJs8Words(Js8.DenyKey, "Deny list", "Never auto-reply to these calls, one per line:"));
            menu.Add("Edit block list", () => EditJs8Words(Js8.BlockKey, "Block list", "Blocked stations, hidden, one per line:"));
            menu.Show(_compose, at);
        }

        private void EditJs8Words(string key, string title, string prompt)
        {
            var ini = _client.ctrl?.SettingsIni;
            if (ini == null) return;
            using (var dlg = new Js8WordListDlg(title, prompt, ini.Read(key)))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                ini.Write(key, dlg.Value);
            }
            _client.ApplyChatSettings();
            _compose.Focus();
        }

        private void Compose_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Modifiers == Keys.Shift))
            {
                e.Handled = e.SuppressKeyPress = true;
                ShowMessageMenu(new Point(20, _compose.Height));
                return;
            }
            if (e.KeyCode == Keys.Enter && !e.Shift && !e.Control && !e.Alt)
            {
                e.SuppressKeyPress = true;
                Send();
            }
        }

        // Enter on a call in a list: the call goes at the start of the message, and the cursor
        // to its end, ready to type the rest (Jim, 2026-12-24). The Applications key (or Shift+F10)
        // in a JS8 list gives the JS8 commands for that call.
        private void CallList_KeyDown(object sender, KeyEventArgs e)
        {
            var lb = (ListBox)sender;
            if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
            {
                if (PutSelectedCall(lb)) e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Modifiers == Keys.Shift))
            {
                e.Handled = e.SuppressKeyPress = true;
                var r = lb.SelectedIndex >= 0 ? lb.GetItemRectangle(lb.SelectedIndex) : new Rectangle(0, 0, 0, 0);
                ShowCommands(lb, new Point(r.Left + 20, r.Bottom));
            }
        }

        // Enter or a double-click on a call; false when the line has no call.
        private bool PutSelectedCall(ListBox lb)
        {
            string call = Js8.CallOf(lb.SelectedItem);
            if (call == null) return false;
            PutCallInMessage(call);
            return true;
        }

        private void CallList_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var lb = (ListBox)sender;
            int i = lb.IndexFromPoint(e.Location);
            if (i >= 0) lb.SelectedIndex = i;
            ShowCommands(lb, e.Location);
        }

        private void PutCallInMessage(string call)
        {
            string rest = _compose.Text.TrimStart();
            if (!rest.StartsWith(call + " ", StringComparison.OrdinalIgnoreCase) && !rest.Equals(call, StringComparison.OrdinalIgnoreCase))
                _compose.Text = rest.Length == 0 ? call + " " : call + " " + rest;
            else if (!_compose.Text.EndsWith(" ")) _compose.Text += " ";
            Picked(call);
            if (_client.CurrentChatMode == ChatModes.Js8) _client.Js8Select(call);
            FocusMessageEnd();
        }

        private void FocusMessageEnd()
        {
            _compose.Focus();
            _compose.SelectionStart = _compose.Text.Length;
            _compose.SelectionLength = 0;
        }

        // The JS8 commands for the call picked: the call and the command go in the message box,
        // to hear and change before Enter sends it (Jerry, 2026-12-24).
        private void ShowCommands(ListBox lb, Point at)
        {
            string call = Js8.CallOf(lb.SelectedItem);
            var menu = new NativeMenu();
            if (call == null)
            {
                menu.Add("No call here", null, enabled: false);
                menu.Show(lb, at);
                return;
            }
            // Log contact first (2026-12-25), then, in JS8, the commands.
            menu.Add("Log contact…", () => LogContact(call));
            AddEndConversation(menu, call);
            AddMacroItems(menu, call);
            if (_client.CurrentChatMode != ChatModes.Js8) { menu.Show(lb, at); return; }
            menu.Separator();
            // Each line reads only the command; the call goes in the message with it (Jim, 2026-12-24).
            void Add((string Name, string Text) c) => menu.Add(c.Name, () => PutCommand(call, Js8.CommandText(call, c.Text)));
            foreach (var c in Js8.CommonCommands) Add(c);
            menu.Separator();
            foreach (var c in Js8.OtherCommands) Add(c);
            menu.Show(lb, at);
        }

        // A JS8 command or request for a call, in the message box to check before Enter sends it.
        private void PutCommand(string call, string text)
        {
            _compose.Text = text;
            Picked(call);
            _client.Js8Select(call);
            FocusMessageEnd();
        }

        // Macros (2026-12-25, Jim): Insert puts one in the message box to hear and change before
        // Enter sends it; Send sends it at once. JS8's are its saved messages, after the call.
        private bool _updatingMacroSet;

        // Insert macro and Send macro each open a submenu of the macros, Right arrow to open it
        // (2026-12-27, Jim), which ends with Add or edit macros.
        private void AddMacroItems(NativeMenu menu, string call)
        {
            if (_client.CurrentChatMode == ChatModes.Js8)
            {
                Js8.AddAsk(menu, call, text => PutCommand(call, text));
                menu.AddSub("Insert quick message", QuickMenu(call, false));
                menu.AddSub("Send quick message", QuickMenu(call, true));
            }
            menu.AddSub("Insert macro", MacroMenu(call, false));
            menu.AddSub("Send macro", MacroMenu(call, true));
        }

        // JS8's quick messages (2026-12-27, Jim), made by Js8Words.QuickMessages for `call` (the
        // station, or the call at the start of the message; null: none). Insert puts one in the
        // message box, Send sends it; Send's Call CQ is the Call CQ button. Each line reads what it
        // will send; one that cannot be made yet says why, greyed.
        internal NativeMenu QuickMenu(string call, bool send)
        {
            string c = string.IsNullOrWhiteSpace(call) ? null : call.Trim().ToUpperInvariant();
            int? snr = c == null ? null : _client.ChatStation(c)?.Snr;
            var menu = new NativeMenu();
            foreach (var q in Js8Words.QuickMessages(c, snr, Read, _client.Js8WordValues(c), _client.Js8WordValues(null)))
            {
                if (q.Text == null) { menu.Add($"{q.Name}, {q.Why}", null, enabled: false); continue; }
                string text = q.Text;
                bool cq = q.Name == Js8Words.QuickCq;
                menu.Add($"{q.Name}: {text}", send && cq ? (Action)(() => _client.Js8CallCq()) : () => UseQuick(text, cq ? null : c, send));
            }
            return menu;
        }

        // A quick message: in the message box in place of what is there, or sent at once.
        private void UseQuick(string text, string call, bool send)
        {
            if (call != null) { Picked(call); _client.Js8Select(call); }
            if (send)
            {
                _client.ChatSend(text, why => { if (!IsDisposed && why != null) StatusLine.Show(why); });
                return;
            }
            _compose.Text = text;
            FocusMessageEnd();
        }

        private Func<string, string> Read => k => _client.ctrl?.SettingsIni?.Read(k);

        // A macro submenu: each macro (JS8's with its words filled in where known, as Nexus shows
        // them), then Add or edit macros.
        internal NativeMenu MacroMenu(string call, bool send)
        {
            var m = _client.CurrentChatMode;
            var menu = new NativeMenu();
            if (m == ChatModes.Js8)
            {
                var saved = Js8.SavedMessages(Read);
                var values = _client.Js8WordValues(call);
                if (saved.Count == 0) menu.Add("No macros", null, enabled: false);
                for (int i = 0; i < saved.Count; i++) { int n = i; menu.Add(Js8Words.Replace(saved[i], values, false), () => UseMacro(n, call, send)); }
                menu.Separator();
                menu.Add("Add or edit macros…", EditSavedMessages);
            }
            else if (ChatMacros.Has(m))
            {
                var f = _client.ChatMacroFillers(call);
                var list = ChatMacros.Load(m, ChatMacros.CurrentSet(m, Read), Read);
                for (int i = 0; i < list.Count; i++)
                {
                    int n = i;
                    menu.Add(ChatMacros.MenuLine(i, list[i], f), () => UseMacro(n, call, send), enabled: !string.IsNullOrWhiteSpace(list[i].Text));
                }
                menu.Separator();
                menu.Add("Add or edit macros…", EditMacros);
            }
            else menu.Add("No macros", null, enabled: false);
            return menu;
        }

        // Macro i (0 to 7) for a call: in the message box, or sent. A word that is not known yet
        // (their call, the report) is said on the Status line and nothing is put in or sent.
        private void UseMacro(int i, string call, bool send)
        {
            var m = _client.CurrentChatMode;
            string text, what;
            if (m == ChatModes.Js8)
            {
                var saved = Js8.SavedMessages(Read);
                if (i >= saved.Count) { StatusLine.Show($"No macro {i + 1}. Add them in Options, Chat Modes, JS8."); return; }
                // Its words filled in as Nexus fills a saved message: any without a value removed.
                string filled = Js8Words.Replace(saved[i], _client.Js8WordValues(call), true);
                text = Js8.MacroText(call, filled);
                what = "Macro";
            }
            else if (ChatMacros.Has(m))
            {
                var list = ChatMacros.Load(m, ChatMacros.CurrentSet(m, Read), Read);
                var mac = list[i];
                what = string.IsNullOrWhiteSpace(mac.Name) ? $"Macro {i + 1}" : mac.Name.Trim();
                if (string.IsNullOrWhiteSpace(mac.Text)) { StatusLine.Show($"Macro {i + 1} is empty."); return; }
                text = ChatMacros.Fill(mac.Text, _client.ChatMacroFillers(call), out string missing);
                if (text == null) { StatusLine.Show($"{what} needs {missing}."); return; }
            }
            else return;
            if (call != null) Picked(call);
            if (m == ChatModes.Js8 && call != null) _client.Js8Select(call);
            if (send)
            {
                _client.ChatSend(text, why => { if (!IsDisposed && why != null) StatusLine.Show(why); });
                return;
            }
            string now = _compose.Text.Trim();
            _compose.Text = now.Length == 0 || (call != null && string.Equals(now, call, StringComparison.OrdinalIgnoreCase)) || m == ChatModes.Js8
                ? text : now + " " + text;
            FocusMessageEnd();
        }

        // JS8's saved messages, one per line (the same setting as Options > Chat Modes, JS8).
        private void EditSavedMessages()
        {
            var ini = _client.ctrl?.SettingsIni;
            if (ini == null) return;
            var back = ActiveControl;
            string now = string.Join("|", Js8.SavedMessages(Read));
            using (var dlg = new Js8WordListDlg("JS8 macros", "JS8 macros, one per line; the first eight are Shift+F1 to Shift+F8:", now, wholeLines: true, words: Js8Words.Menu))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK) ini.Write(Js8.SavedKey, Js8.SavedValue((dlg.Value ?? "").Split('|')));
            }
            if (back != null && !back.IsDisposed && back.CanFocus) back.Focus();
        }

        private void EditMacros()
        {
            var m = _client.CurrentChatMode;
            var ini = _client.ctrl?.SettingsIni;
            if (!ChatMacros.Has(m) || ini == null) return;
            int set = ChatMacros.CurrentSet(m, Read);
            var back = ActiveControl;
            using (var dlg = new ChatMacroEditDlg(m, set, ChatMacros.Load(m, set, Read), ini.Read(ChatMacros.ExchKey)))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ini.Write(ChatMacros.TextsKey(m, set), ChatMacros.Save(dlg.Macros));
                    ini.Write(ChatMacros.ExchKey, dlg.Exchange);
                }
            }
            if (back != null && !back.IsDisposed && back.CanFocus) back.Focus();
        }

        // Saved messages (Options > Chat Modes, JS8): the one picked goes in the message box,
        // after a call already there.
        private void ShowSavedMessages()
        {
            Func<string, string> read = k => _client.ctrl?.SettingsIni?.Read(k);
            var saved = Js8.SavedMessages(read);
            var menu = new NativeMenu();
            if (saved.Count == 0) menu.Add("No macros. Add them in Options, Chat Modes, JS8.", null, enabled: false);
            foreach (var t in saved)
                menu.Add(t, () =>
                {
                    string now = _compose.Text.TrimEnd();
                    _compose.Text = now.Length == 0 ? t : now + " " + t;
                    FocusMessageEnd();
                });
            menu.Show(_saved, new Point(0, _saved.Height));
        }

        private void Tone_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            int hz = (int)_tone.Value;
            _client.ChatNet(hz, why =>
            {
                if (IsDisposed) return;
                if (why != null) MessageBox.Show(this, why, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }

        private void Band_Changed(object sender, EventArgs e)
        {
            _bandSettle.Stop();
            if (!(_band.SelectedItem is BandItem item)) return;
            if (item.Index == _client.CurrentBandIndex) return;
            _chosenBand = item.Index;
            _chosenAt = DateTime.UtcNow;
            _client.ChatSelectBand(item.Index);
        }

        private sealed class BandItem
        {
            public readonly int Index;
            private readonly string _label;
            public BandItem(int index, string label) { Index = index; _label = label; }
            public override string ToString() => _label;
        }
    }
}
