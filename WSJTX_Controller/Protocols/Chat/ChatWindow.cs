using System;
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
    internal sealed class ChatWindow : Form
    {
        private readonly WsjtxClient _client;
        private readonly TextBox _status, _goTo, _received, _compose;
        private readonly ComboBox _band, _reading, _speak;
        private readonly NumericUpDown _tone;
        private readonly Label _toneLabel, _heardLabel;
        private readonly ListBox _heard;
        private readonly Button _send, _stop, _spell, _clear, _close;
        private bool _leaving, _updatingBand, _updatingReading, _updatingSpeak;
        private readonly Timer _bandSettle = new Timer { Interval = 1000 };
        private int? _chosenBand;
        private DateTime _chosenAt;
        private string _shownMode;
        private (HotkeyAction Action, Control Target, string Name)[] _keyTargets;

        public ChatWindow(WsjtxClient client)
        {
            _client = client;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 634);
            MinimumSize = new Size(500, 514);
            KeyPreview = true;
            ShowInTaskbar = false;   // the operating window while a chat mode runs (as WSPR's)
            Font = new Font("Microsoft Sans Serif", 9F);
            int tab = 0, y = 8;

            _status = new TextBox
            {
                ReadOnly = true, Multiline = true, TabIndex = tab++, Location = new Point(8, y), Size = new Size(620, 36),
                AccessibleName = "Status", BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            Controls.Add(_status);
            y += 42;

            Controls.Add(new Label { Text = "Band:", AutoSize = true, Location = new Point(8, y + 3), TabIndex = tab++ });
            _band = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(70, y), Width = 170, TabIndex = tab++, AccessibleName = "Band" };
            _band.SelectedIndexChanged += (s, e) => { if (!_updatingBand) { _bandSettle.Stop(); _bandSettle.Start(); } };
            _bandSettle.Tick += Band_Changed;
            Controls.Add(_band);

            Controls.Add(new Label { Text = "Go to frequency:", AutoSize = true, Location = new Point(260, y + 3), TabIndex = tab++ });
            _goTo = new TextBox
            {
                Location = new Point(370, y), Width = 110, TabIndex = tab++, AccessibleName = "Go to frequency",
                AccessibleDescription = "Type a frequency such as 14.083 and press Enter.",
            };
            _goTo.KeyDown += GoTo_KeyDown;
            Controls.Add(_goTo);
            y += 32;

            _toneLabel = new Label { Text = "Audio tone, Hz:", AutoSize = true, Location = new Point(8, y + 3), TabIndex = tab++ };
            Controls.Add(_toneLabel);
            _tone = new NumericUpDown
            {
                Minimum = 200, Maximum = 3000, Increment = 10, Value = 1500, Location = new Point(110, y), Width = 80, TabIndex = tab++,
                AccessibleName = "Audio tone, Hz",
                AccessibleDescription = "The tone the decoder listens on. Type it and press Enter.",
            };
            _tone.KeyDown += Tone_KeyDown;
            Controls.Add(_tone);

            Controls.Add(new Label { Text = "Reading:", AutoSize = true, Location = new Point(260, y + 3), TabIndex = tab++ });
            _reading = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(330, y), Width = 150, TabIndex = tab++, AccessibleName = "Reading" };
            _reading.Items.AddRange(ChatModes.ReadingNames);
            _reading.SelectedIndexChanged += (s, e) =>
            {
                if (!_updatingReading && _reading.SelectedIndex >= 0) _client.SetChatReading((ChatReading)_reading.SelectedIndex);
            };
            Controls.Add(_reading);
            y += 32;

            Controls.Add(new Label { Text = "Speak what:", AutoSize = true, Location = new Point(8, y + 3), TabIndex = tab++ });
            _speak = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(110, y), Width = 220, TabIndex = tab++, AccessibleName = "Speak what" };
            _speak.Items.AddRange(ChatModes.SpeakNames);
            _speak.SelectedIndexChanged += (s, e) =>
            {
                if (!_updatingSpeak && _speak.SelectedIndex >= 0) _client.SetChatSpeak((ChatSpeak)_speak.SelectedIndex);
            };
            Controls.Add(_speak);
            y += 34;

            Controls.Add(new Label { Text = "Received:", AutoSize = true, Location = new Point(8, y), TabIndex = tab++ });
            y += 20;
            _received = new TextBox
            {
                ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, TabIndex = tab++,
                Location = new Point(8, y), Size = new Size(620, 220), AccessibleName = "Received text", BackColor = SystemColors.Window,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            Controls.Add(_received);
            y += 226;

            _heardLabel = new Label { Text = "Heard:", AutoSize = true, Location = new Point(8, y), TabIndex = tab++, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            Controls.Add(_heardLabel);
            _heard = new ListBox
            {
                Location = new Point(8, y + 20), Size = new Size(620, 80), TabIndex = tab++, IntegralHeight = false, AccessibleName = "Heard",
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            _heard.KeyDown += Heard_KeyDown;
            Controls.Add(_heard);
            y += 106;

            Controls.Add(new Label { Text = "Type a message, Enter sends:", AutoSize = true, Location = new Point(8, y), TabIndex = tab++, Anchor = AnchorStyles.Bottom | AnchorStyles.Left });
            _compose = new TextBox
            {
                Location = new Point(8, y + 20), Width = 620, TabIndex = tab++, AccessibleName = "Message",
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            _compose.KeyDown += Compose_KeyDown;
            Controls.Add(_compose);

            int by = ClientSize.Height - 34;
            _send = MakeButton("Send", "Send", 8, by, tab++);
            _send.Click += (s, e) => Send();
            _stop = MakeButton("Stop", "Stop sending", 104, by, tab++);
            _stop.Click += (s, e) => _client.ChatStop();
            _spell = MakeButton("Spell last call", "Spell last call", 200, by, tab++, 120);
            _spell.Click += (s, e) => _client.ChatSpellLastCall();
            _clear = MakeButton("Clear", "Clear received text and message", 328, by, tab++);
            _clear.Click += (s, e) => { _client.ChatClear(); _compose.Clear(); };
            _close = MakeButton("Close", "Close, back to FT", 538, by, tab++);
            _close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _close.Click += (s, e) => Close();
            _keyTargets = new (HotkeyAction, Control, string)[]
            {
                (HotkeyAction.NavStatus, _status, "Status"),
                (HotkeyAction.ChatFocusBand, _band, "Band"),
                (HotkeyAction.ChatFocusGoTo, _goTo, "Go to frequency"),
                (HotkeyAction.ChatFocusTone, _tone, "Audio tone, Hz"),
                (HotkeyAction.ChatFocusReading, _reading, "Reading"),
                (HotkeyAction.ChatFocusSpeak, _speak, "Speak what"),
                (HotkeyAction.ChatFocusReceived, _received, "Received text"),
                (HotkeyAction.ChatFocusHeard, _heard, "Heard"),
                (HotkeyAction.ChatFocusMessage, _compose, "Message"),
                (HotkeyAction.ChatSend, _send, "Send"),
                (HotkeyAction.ChatStopSend, _stop, "Stop sending"),
                (HotkeyAction.ChatSpellCall, _spell, "Spell last call"),
                (HotkeyAction.ChatClear, _clear, "Clear received text and message"),
                (HotkeyAction.ChatClose, _close, "Close, back to FT"),
            };
            ApplyKeyNames();
            ModeChanged();
        }

        private Button MakeButton(string text, string name, int x, int y, int tab, int width = 90)
        {
            var b = new Button { Text = text, AccessibleName = name, Location = new Point(x, y), Width = width, TabIndex = tab, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            Controls.Add(b);
            return b;
        }

        // Each control's name with its key after it when Prompts is on (Options > Hotkeys keys).
        internal void ApplyKeyNames()
        {
            if (_keyTargets == null || _client.ctrl == null) return;
            foreach (var t in _keyTargets) t.Target.AccessibleName = _client.ctrl.ProtocolKeyName(t.Name, t.Action);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { _client.ProtocolHalt(); return true; }
            if (ProtocolWindowKeys.Handle(_client.ctrl, _keyTargets, keyData)) return true;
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

        // A different chat mode in the same window: its title, bands, tone, reading and lists.
        internal void ModeChanged()
        {
            var m = _client.CurrentChatMode;
            if (m == null) return;
            if (_shownMode == m.Label) return;
            _shownMode = m.Label;
            Text = m.Label;
            AccessibleName = m.Label;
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
            bool tone = m != ChatModes.Js8;
            _toneLabel.Visible = _tone.Visible = tone;
            if (m == ChatModes.Cw)
                _tone.Value = ChatModes.Int(read, ChatModes.CwPitchKey, 300, 1200, 600);
            _heardLabel.Visible = _heard.Visible = m.HasHeardList;
            _received.Height = (m.HasHeardList ? _heardLabel.Top : _heardLabel.Top + 100) - 6 - _received.Top;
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
            RefreshStatus();
        }

        internal void RefreshStatus()
        {
            if (IsDisposed) return;
            string text = _client.ChatStatusText();
            if (_status.Text != text) _status.Text = text;
            var heard = _client.ChatHeard;
            if (_heard.Visible && !_heard.Items.Cast<string>().SequenceEqual(heard))
            {
                string sel = _heard.SelectedItem as string;
                string key = sel?.Split(',')[0];
                _heard.BeginUpdate();
                _heard.Items.Clear();
                foreach (var h in heard) _heard.Items.Add(h);
                int keep = key == null ? -1 : heard.FindIndex(h => h.Split(',')[0] == key);
                if (keep >= 0) _heard.SelectedIndex = keep;
                _heard.EndUpdate();
                _heardLabel.Text = heard.Count == 0 ? "Heard: none yet" : $"Heard: {heard.Count}";
            }
            int? idx = _client.CurrentBandIndex;
            if (_chosenBand.HasValue && (idx == _chosenBand || DateTime.UtcNow - _chosenAt > TimeSpan.FromSeconds(15)))
                _chosenBand = null;
            if (_band.Focused || _bandSettle.Enabled || _chosenBand.HasValue) return;
            _updatingBand = true;
            for (int i = 0; i < _band.Items.Count; i++)
                if (((BandItem)_band.Items[i]).Index == idx && _band.SelectedIndex != i) { _band.SelectedIndex = i; break; }
            _updatingBand = false;
        }

        private string _displayed = "";

        // New text is added at the end without moving the place of someone reading the box.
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

        private void Compose_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift && !e.Control && !e.Alt)
            {
                e.SuppressKeyPress = true;
                Send();
            }
        }

        // Enter on a heard call: the call goes at the start of the message, and the cursor
        // to its end, ready to type the rest (Jim, 2026-12-24).
        private void Heard_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None) return;
            if (!(_heard.SelectedItem is string item)) return;
            e.SuppressKeyPress = true;
            string call = item.Split(',')[0].Trim();
            if (call.Length == 0) return;
            string rest = _compose.Text.TrimStart();
            if (!rest.StartsWith(call + " ", StringComparison.OrdinalIgnoreCase) && !rest.Equals(call, StringComparison.OrdinalIgnoreCase))
                _compose.Text = rest.Length == 0 ? call + " " : call + " " + rest;
            else if (!_compose.Text.EndsWith(" ")) _compose.Text += " ";
            _compose.Focus();
            _compose.SelectionStart = _compose.Text.Length;
            _compose.SelectionLength = 0;
        }

        private void GoTo_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            string problem = _client.ChatGoTo(_goTo.Text);
            if (problem != null) MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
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
