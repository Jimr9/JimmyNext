using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Options > Chat Frequencies and Chat Modes (2026-12-23), right after WSPR. Each page has a
    // protocol box at the top and shows only that protocol below it, so each page stays short.
    // Saved per profile; the engine gets the settings at once when a chat mode is running.
    public partial class OptionsDlg
    {
        private static readonly ChatMode[] ChatListModes = { ChatModes.Rtty, ChatModes.Psk, ChatModes.Jtty, ChatModes.Js8 };

        private ComboBox _chatFreqMode, _chatSetMode, _chatReading, _chatSpeak;
        private readonly TextBox[] _chatFreqBoxes = new TextBox[11];
        // Edits not yet saved, by settings key (a page switch keeps them until OK).
        private readonly Dictionary<string, string> _chatFreqEdits = new Dictionary<string, string>();
        private readonly Dictionary<string, int> _chatReadingEdits = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _chatSpeakEdits = new Dictionary<string, int>();
        private ChatMode _chatFreqShown;
        private readonly Dictionary<ChatMode, Panel> _chatModeGroups = new Dictionary<ChatMode, Panel>();
        private ComboBox _chatRttyBaud, _chatRttyShift, _chatPskMode, _chatJttyStyle, _chatJs8Speed, _chatCwKeyer, _chatCwDecoder;
        private CheckBox _chatRttyReverse, _chatJttyWholeBand, _chatJs8Heartbeats, _chatJs8Cq, _chatJs8Others, _chatJs8LowConf;
        private NumericUpDown _chatCwWpm, _chatCwPitch;

        private string ChatRead(string key) => ctrl.SettingsIni?.Read(key);

        private void AddChatCategories(List<Control> panels)
        {
            if (InSetupMode) return;
            var font = SupportFont;
            var freq = BuildChatFrequenciesPage(font);
            var modes = BuildChatModesPage(font);
            int at = panels.FindIndex(c => c.Name == "wsprPanel") + 1;
            if (at <= 0 || at > panels.Count) at = panels.Count;
            panels.Insert(at, freq);
            _categoryListBox.Items.Insert(at, "Chat Frequencies");
            panels.Insert(at + 1, modes);
            _categoryListBox.Items.Insert(at + 1, "Chat Modes");
        }

        private static TextBox ChatAbout(string name, string text, Font font, int y, int tab, int height) => new TextBox
        {
            ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control, TabStop = true, TabIndex = tab,
            AccessibleName = name, Font = font, Location = new Point(8, y), Size = new Size(560, height), Text = text,
        };

        private Panel BuildChatFrequenciesPage(Font font)
        {
            var p = new Panel { AccessibleName = "Chat Frequencies", AutoScroll = true, Dock = DockStyle.Fill, Name = "chatFreqPanel" };
            int tab = 0, y = 8;
            p.Controls.Add(ChatAbout("About chat frequencies",
                "Each chat mode's frequency on each band, in MHz, from Nexus's lists. Change one and press OK. " +
                "Empty puts Nexus's frequency back; 0 means no frequency on that band. " +
                "CW has no list: tune the radio yourself, or use Go to frequency in the chat window.", font, y, tab++, 62));
            y += 70;
            p.Controls.Add(new Label { Text = "Protocol:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _chatFreqMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(120, y), Width = 120, TabIndex = tab++, Font = font, AccessibleName = "Protocol" };
            _chatFreqMode.Items.AddRange(ChatListModes);
            p.Controls.Add(_chatFreqMode);
            y += 34;
            for (int i = 0; i < _chatFreqBoxes.Length; i++)
            {
                string band = $"{WsjtxClient.BandMeters[i]}m";
                p.Controls.Add(new Label { Text = band + ":", Location = new Point(8, y + 3), AutoSize = true, Font = font });
                var box = new TextBox { Location = new Point(120, y), Width = 120, TabIndex = tab++, Font = font, AccessibleName = band };
                int bandIdx = i;
                box.Leave += (s, e) => ChatFreqBox_Leave(bandIdx);
                _chatFreqBoxes[i] = box;
                p.Controls.Add(box);
                y += 28;
            }
            _chatFreqMode.SelectedIndexChanged += (s, e) => ShowChatFrequencies(_chatFreqMode.SelectedItem as ChatMode);
            _chatFreqMode.SelectedIndex = 0;
            return p;
        }

        // What a box shows: the unsaved edit, else the saved or Nexus frequency, empty for none.
        private string ChatFreqText(ChatMode m, int band)
        {
            string key = ChatModes.FreqKey(m, band);
            if (_chatFreqEdits.TryGetValue(key, out var edit)) return edit;
            return ChatModes.DialHz(m, band, ChatRead) is long hz ? ChatModes.MHzText(hz) : "";
        }

        private void ShowChatFrequencies(ChatMode m)
        {
            if (m == null) return;
            _chatFreqShown = m;
            for (int i = 0; i < _chatFreqBoxes.Length; i++)
            {
                _chatFreqBoxes[i].Text = ChatFreqText(m, i);
                string band = $"{WsjtxClient.BandMeters[i]}m";
                _chatFreqBoxes[i].AccessibleName = $"{m.Label} {band}";
            }
        }

        private void ChatFreqBox_Leave(int band)
        {
            var m = _chatFreqShown;
            if (m == null) return;
            var box = _chatFreqBoxes[band];
            string text = box.Text.Trim();
            if (text.Length > 0 && text != "0" && ChatModes.ParseFrequency(text) == null)
            {
                MessageBox.Show(this, "Type a frequency in MHz, such as 14.083, or leave it empty for Nexus's frequency.",
                    "Chat Frequencies", MessageBoxButtons.OK, MessageBoxIcon.Information);
                box.Text = ChatFreqText(m, band);
                return;
            }
            if (text != ChatFreqText(m, band)) _chatFreqEdits[ChatModes.FreqKey(m, band)] = text;
        }

        private Panel BuildChatModesPage(Font font)
        {
            var p = new Panel { AccessibleName = "Chat Modes", AutoScroll = true, Dock = DockStyle.Fill, Name = "chatModesPanel" };
            int tab = 0, y = 8;
            p.Controls.Add(ChatAbout("About chat modes",
                "Settings for each chat mode: pick the protocol, then its settings show below. " +
                "Reading is how received text is spoken: by word is usual; the text stays in the chat window to review with the arrow keys. " +
                "Speak picks what is spoken: everything, only text with your call in it, or nothing. " +
                "For JS8, the Show boxes choose which messages appear at all; messages to you always do.",
                font, y, tab++, 80));
            y += 88;
            p.Controls.Add(new Label { Text = "Protocol:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _chatSetMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, y), Width = 120, TabIndex = tab++, Font = font, AccessibleName = "Protocol" };
            _chatSetMode.Items.AddRange(ChatModes.All);
            p.Controls.Add(_chatSetMode);
            y += 32;
            p.Controls.Add(new Label { Text = "Reading:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _chatReading = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, y), Width = 150, TabIndex = tab++, Font = font, AccessibleName = "Reading" };
            _chatReading.Items.AddRange(ChatModes.ReadingNames);
            _chatReading.SelectedIndexChanged += (s, e) =>
            {
                if (_chatSetMode.SelectedItem is ChatMode m && _chatReading.SelectedIndex >= 0)
                    _chatReadingEdits[ChatModes.ReadingKey(m)] = _chatReading.SelectedIndex;
            };
            p.Controls.Add(_chatReading);
            y += 32;
            p.Controls.Add(new Label { Text = "Speak:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _chatSpeak = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, y), Width = 240, TabIndex = tab++, Font = font, AccessibleName = "Speak" };
            _chatSpeak.Items.AddRange(ChatModes.SpeakNames);
            _chatSpeak.SelectedIndexChanged += (s, e) =>
            {
                if (_chatSetMode.SelectedItem is ChatMode m && _chatSpeak.SelectedIndex >= 0)
                    _chatSpeakEdits[ChatModes.SpeakKey(m)] = _chatSpeak.SelectedIndex;
            };
            p.Controls.Add(_chatSpeak);
            y += 34;

            int gy = y;
            Panel Group(ChatMode m)
            {
                var g = new Panel { Location = new Point(0, gy), Size = new Size(580, 200), TabIndex = tab++, AccessibleName = $"{m.Label} settings" };
                _chatModeGroups[m] = g;
                p.Controls.Add(g);
                return g;
            }
            ComboBox Combo(Panel g, string label, string name, string[] items, string key, int fallback, int row)
            {
                g.Controls.Add(new Label { Text = label, Location = new Point(8, 3 + row * 32), AutoSize = true, Font = font });
                var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, row * 32), Width = 240, Font = font, AccessibleName = name, TabIndex = row };
                c.Items.AddRange(items);
                c.SelectedItem = ChatModes.Pick(ChatRead, key, items, fallback);
                g.Controls.Add(c);
                return c;
            }
            NumericUpDown Number(Panel g, string label, string name, int min, int max, int value, int row)
            {
                g.Controls.Add(new Label { Text = label, Location = new Point(8, 3 + row * 32), AutoSize = true, Font = font });
                var n = new NumericUpDown { Minimum = min, Maximum = max, Value = value, Location = new Point(200, row * 32), Width = 80, Font = font, AccessibleName = name, TabIndex = row };
                g.Controls.Add(n);
                return n;
            }

            CheckBox Check(Panel g, string text, string key, bool fallback, int row)
            {
                var c = new CheckBox { Text = text, AccessibleName = text, Location = new Point(8, row * 32), AutoSize = true, Font = font, TabIndex = row,
                    Checked = ChatModes.Flag(ChatRead, key, fallback) };
                g.Controls.Add(c);
                return c;
            }

            var rtty = Group(ChatModes.Rtty);
            _chatRttyBaud = Combo(rtty, "Speed, baud:", "RTTY speed, baud", ChatModes.RttyBauds, ChatModes.RttyBaudKey, 0, 0);
            _chatRttyShift = Combo(rtty, "Shift, Hz:", "RTTY shift, Hz", ChatModes.RttyShifts, ChatModes.RttyShiftKey, 0, 1);
            _chatRttyReverse = Check(rtty, "Reverse, for a signal sent upside down", ChatModes.RttyReverseKey, false, 2);
            var psk = Group(ChatModes.Psk);
            _chatPskMode = Combo(psk, "Mode:", "PSK mode", ChatModes.PskModes, ChatModes.PskModeKey, 0, 0);
            var jtty = Group(ChatModes.Jtty);
            _chatJttyStyle = Combo(jtty, "F-key message style:", "JTTY message style", ChatModes.JttyStyles, ChatModes.JttyStyleKey, 0, 0);
            _chatJttyWholeBand = Check(jtty, "Show messages from the whole band, not only near my audio tone", ChatModes.JttyWholeBandKey, true, 1);
            var js8 = Group(ChatModes.Js8);
            _chatJs8Speed = Combo(js8, "Speed:", "JS8 speed", ChatModes.Js8Speeds, ChatModes.Js8SpeedKey, 1, 0);
            _chatJs8Heartbeats = Check(js8, "Show heartbeats", ChatModes.Js8HeartbeatsKey, false, 1);
            _chatJs8Cq = Check(js8, "Show CQs", ChatModes.Js8CqKey, true, 2);
            _chatJs8Others = Check(js8, "Show messages between other stations", ChatModes.Js8OthersKey, true, 3);
            _chatJs8LowConf = Check(js8, "Show weak, uncertain decodes", ChatModes.Js8LowConfKey, false, 4);
            var cw = Group(ChatModes.Cw);
            _chatCwKeyer = Combo(cw, "Keyer:", "CW keyer", ChatModes.CwKeyers, ChatModes.CwKeyerKey, 0, 0);
            _chatCwWpm = Number(cw, "Sending speed, words per minute:", "CW speed, words per minute", 5, 50, ChatModes.Int(ChatRead, ChatModes.CwWpmKey, 5, 50, 20), 1);
            _chatCwPitch = Number(cw, "Pitch, Hz:", "CW pitch, Hz", 300, 1200, ChatModes.Int(ChatRead, ChatModes.CwPitchKey, 300, 1200, 600), 2);
            _chatCwDecoder = Combo(cw, "Decoder:", "CW decoder", ChatModes.CwDecoders, ChatModes.CwDecoderKey, 0, 3);

            _chatSetMode.SelectedIndexChanged += (s, e) => ShowChatModeSettings(_chatSetMode.SelectedItem as ChatMode);
            _chatSetMode.SelectedIndex = 0;
            return p;
        }

        private void ShowChatModeSettings(ChatMode m)
        {
            if (m == null) return;
            foreach (var kv in _chatModeGroups) kv.Value.Visible = kv.Key == m;
            string key = ChatModes.ReadingKey(m);
            _chatReading.SelectedIndex = _chatReadingEdits.TryGetValue(key, out int r) ? r : (int)ChatModes.Reading(m, ChatRead);
            string sk = ChatModes.SpeakKey(m);
            _chatSpeak.SelectedIndex = _chatSpeakEdits.TryGetValue(sk, out int sp) ? sp : (int)ChatModes.Speak(m, ChatRead);
        }

        private void SaveChat()
        {
            if (_chatFreqMode == null || ctrl.SettingsIni == null) return;
            // The box with focus has not had its Leave yet.
            for (int i = 0; i < _chatFreqBoxes.Length; i++)
                if (_chatFreqBoxes[i].Focused) ChatFreqBox_Leave(i);
            foreach (var kv in _chatFreqEdits)
            {
                string text = kv.Value.Trim();
                string value = text.Length == 0 ? "" : text == "0" ? "0" : ChatModes.ParseFrequency(text)?.ToString() ?? null;
                if (value == null) continue;
                // Nexus's own frequency is saved as empty, so a later Nexus change still reaches it.
                var parts = kv.Key.Split('.');
                var m = ChatModes.All.FirstOrDefault(x => x.Key == parts[1]);
                if (m != null && int.TryParse(parts[2], out int band) && value.Length > 0 && value != "0"
                    && ChatModes.DefaultDialHz(m, band)?.ToString() == value)
                    value = "";
                ctrl.SettingsIni.Write(kv.Key, value);
            }
            _chatFreqEdits.Clear();
            foreach (var kv in _chatReadingEdits) ctrl.SettingsIni.Write(kv.Key, kv.Value.ToString());
            _chatReadingEdits.Clear();
            foreach (var kv in _chatSpeakEdits) ctrl.SettingsIni.Write(kv.Key, kv.Value.ToString());
            _chatSpeakEdits.Clear();
            ctrl.SettingsIni.Write(ChatModes.RttyReverseKey, _chatRttyReverse.Checked ? "1" : "0");
            ctrl.SettingsIni.Write(ChatModes.JttyWholeBandKey, _chatJttyWholeBand.Checked ? "1" : "0");
            ctrl.SettingsIni.Write(ChatModes.Js8HeartbeatsKey, _chatJs8Heartbeats.Checked ? "1" : "0");
            ctrl.SettingsIni.Write(ChatModes.Js8CqKey, _chatJs8Cq.Checked ? "1" : "0");
            ctrl.SettingsIni.Write(ChatModes.Js8OthersKey, _chatJs8Others.Checked ? "1" : "0");
            ctrl.SettingsIni.Write(ChatModes.Js8LowConfKey, _chatJs8LowConf.Checked ? "1" : "0");
            ctrl.SettingsIni.Write(ChatModes.CwDecoderKey, _chatCwDecoder.SelectedItem as string ?? ChatModes.CwDecoders[0]);
            ctrl.SettingsIni.Write(ChatModes.RttyBaudKey, _chatRttyBaud.SelectedItem as string ?? ChatModes.RttyBauds[0]);
            ctrl.SettingsIni.Write(ChatModes.RttyShiftKey, _chatRttyShift.SelectedItem as string ?? ChatModes.RttyShifts[0]);
            ctrl.SettingsIni.Write(ChatModes.PskModeKey, _chatPskMode.SelectedItem as string ?? ChatModes.PskModes[0]);
            ctrl.SettingsIni.Write(ChatModes.JttyStyleKey, _chatJttyStyle.SelectedItem as string ?? ChatModes.JttyStyles[0]);
            ctrl.SettingsIni.Write(ChatModes.Js8SpeedKey, _chatJs8Speed.SelectedItem as string ?? ChatModes.Js8Speeds[1]);
            ctrl.SettingsIni.Write(ChatModes.CwKeyerKey, _chatCwKeyer.SelectedItem as string ?? ChatModes.CwKeyers[0]);
            ctrl.SettingsIni.Write(ChatModes.CwWpmKey, ((int)_chatCwWpm.Value).ToString());
            ctrl.SettingsIni.Write(ChatModes.CwPitchKey, ((int)_chatCwPitch.Value).ToString());
            ctrl.wsjtxClient?.ApplyChatSettings();
        }
    }
}
