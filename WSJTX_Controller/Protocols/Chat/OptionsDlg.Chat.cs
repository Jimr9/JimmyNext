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
        private Label _chatReadingLabel;
        private readonly TextBox[] _chatFreqBoxes = new TextBox[11];
        // Edits not yet saved, by settings key (a page switch keeps them until OK).
        private readonly Dictionary<string, string> _chatFreqEdits = new Dictionary<string, string>();
        private readonly HotkeyCaptureBox[] _chatBandKeyBoxes = new HotkeyCaptureBox[11];
        private readonly Dictionary<string, Keys> _chatBandKeyEdits = new Dictionary<string, Keys>();
        private readonly Dictionary<string, int> _chatReadingEdits = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _chatSpeakEdits = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _chatStepEdits = new Dictionary<string, int>();
        private NumericUpDown _chatStep;
        private ChatMode _chatFreqShown;
        private readonly Dictionary<ChatMode, Panel> _chatModeGroups = new Dictionary<ChatMode, Panel>();
        private ComboBox _chatRttyBaud, _chatRttyShift, _chatPskMode, _chatJttyStyle, _chatJs8Speed, _chatCwKeyer, _chatCwDecoder;
        private CheckBox _chatRttyReverse, _chatJttyWholeBand, _chatJs8Heartbeats, _chatJs8Cq, _chatJs8Others, _chatJs8LowConf;
        private NumericUpDown _chatCwWpm, _chatCwPitch, _chatCwSilence;
        private TextBox _chatCwAfterPause, _chatCwNow;
        // Heard list fields and last-message length, JTTY and JS8 (2026-12-24).
        private readonly Dictionary<ChatMode, CheckedListBox> _chatHeardFields = new Dictionary<ChatMode, CheckedListBox>();
        private readonly Dictionary<ChatMode, NumericUpDown> _chatHeardLength = new Dictionary<ChatMode, NumericUpDown>();
        private readonly Dictionary<ChatMode, ComboBox> _chatHeardSort = new Dictionary<ChatMode, ComboBox>();
        private readonly Dictionary<ChatMode, NumericUpDown> _chatHeardAgeOut = new Dictionary<ChatMode, NumericUpDown>();
        private ComboBox _chatJs8LineTime;
        // Macros (2026-12-25): the set picked per mode, and edits held until OK.
        private readonly Dictionary<ChatMode, ComboBox> _chatMacroSet = new Dictionary<ChatMode, ComboBox>();
        private readonly Dictionary<string, List<ChatMacro>> _chatMacroEdits = new Dictionary<string, List<ChatMacro>>();
        private string _chatMacroExch;

        // JS8's other settings, Nexus's (2026-12-24): texts, numbers and check boxes by settings key.
        private readonly Dictionary<string, TextBox> _js8Texts = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, TextBox> _js8Lines = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, NumericUpDown> _js8Numbers = new Dictionary<string, NumericUpDown>();
        private readonly Dictionary<string, CheckBox> _js8Checks = new Dictionary<string, CheckBox>();
        private TextBox _js8Saved;
        private CheckedListBox _js8RxSpeeds;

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
                "CW has no list: tune the radio yourself, or use Go to frequency in the chat window. " +
                "Each band can have a hotkey: press it in the chat window to go to that band. It works only for that protocol, " +
                "so the same keys can be used in FT and WSPR too. Delete clears a hotkey.", font, y, tab++, 96));
            y += 104;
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
                var keyBox = new HotkeyCaptureBox { Location = new Point(260, y), Width = 150, TabIndex = tab++, Font = font, AccessibleName = band + " hotkey" };
                keyBox.KeyCaptured += (s, e) => ChatBandKey_Captured(bandIdx, e.Keys);
                _chatBandKeyBoxes[i] = keyBox;
                p.Controls.Add(keyBox);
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
                _chatBandKeyBoxes[i].SetValue(ChatBandKeyValue(m, i));
                _chatBandKeyBoxes[i].AccessibleName = $"{m.Label} {band} hotkey";
            }
        }

        private Keys ChatBandKeyValue(ChatMode m, int band)
        {
            string key = ProtocolBandKeys.ChatKey(m, band);
            return _chatBandKeyEdits.TryGetValue(key, out var k) ? k : ProtocolBandKeys.Read(ChatRead, key);
        }

        // A key the Hotkeys page has (unsaved changes first).
        private Keys PendingHotkey(HotkeyAction a) =>
            _pendingKeys != null && _pendingKeys.TryGetValue(a, out var k) ? k : ctrl.hotkeyConfig?[a] ?? Keys.None;

        private void ChatBandKey_Captured(int band, Keys keys)
        {
            var m = _chatFreqShown;
            if (m == null) return;
            if (keys == Keys.Delete || keys == Keys.Back) keys = Keys.None;
            var others = new List<(string, Keys)>();
            for (int i = 0; i < _chatBandKeyBoxes.Length; i++)
                if (i != band) others.Add(($"{m.Label} {WsjtxClient.BandMeters[i]}m", ChatBandKeyValue(m, i)));
            string problem = ProtocolBandKeys.Problem(keys, HotkeyWindow.Chat, PendingHotkey, others);
            if (problem != null)
            {
                MessageBox.Show(problem, ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _chatBandKeyBoxes[band].SetValue(ChatBandKeyValue(m, band));
                return;
            }
            _chatBandKeyEdits[ProtocolBandKeys.ChatKey(m, band)] = keys;
            _chatBandKeyBoxes[band].SetValue(keys);
        }

        // A chat or WSPR band key already on this key, for the Hotkeys page's check.
        internal string ProtocolBandKeyUsing(Keys keys, HotkeyWindow window)
        {
            if (keys == Keys.None) return null;
            if (window == HotkeyWindow.Chat)
                foreach (var m in ChatListModes)
                    for (int i = 0; i < _chatBandKeyBoxes.Length; i++)
                        if (ChatBandKeyValue(m, i) == keys) return $"the {m.Label} {WsjtxClient.BandMeters[i]}m band key";
            if (window == HotkeyWindow.Wspr)
                foreach (int i in WsprBandPlan.BandIndexes())
                    if (WsprBandKeyValue(i) == keys) return $"the WSPR {WsjtxClient.BandMeters[i]}m band key";
            return null;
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
                "For JS8, the Show boxes choose which messages appear at all; messages to you always do. " +
                "For JTTY, Heard list fields choose what each station's row says, and in what order; the list's order and how long a station stays are below them. " +
                "For JS8, Activity line details choose what follows each message in the Activity list, and in what order. " +
                "For JS8, Time on each message adds the time heard or the age after each message in the lists. " +
                "RTTY, PSK, JTTY and CW have eight macros each, Shift+F1 to Shift+F8; RTTY, PSK and JTTY an Everyday and a Contest set. " +
                "JS8 has more below: watch words, groups, CQ and reply texts, macros, repeats, auto-reply lists and the receive filter.",
                font, y, tab++, 96));
            y += 104;
            p.Controls.Add(new Label { Text = "Protocol:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _chatSetMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, y), Width = 120, TabIndex = tab++, Font = font, AccessibleName = "Protocol" };
            _chatSetMode.Items.AddRange(ChatModes.All);
            p.Controls.Add(_chatSetMode);
            y += 32;
            _chatReadingLabel = new Label { Text = "Reading:", Location = new Point(8, y + 3), AutoSize = true, Font = font };
            p.Controls.Add(_chatReadingLabel);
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
            y += 32;
            p.Controls.Add(new Label { Text = "Frequency box step, Hz:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _chatStep = new NumericUpDown { Minimum = 1, Maximum = 10000, Value = 10, Location = new Point(200, y), Width = 80, TabIndex = tab++, Font = font,
                AccessibleName = "Frequency box step, Hz", AccessibleDescription = "How far Up and Down move the frequency in the chat window's Frequency box." };
            _chatStep.ValueChanged += (s, e) =>
            {
                if (_chatSetMode.SelectedItem is ChatMode m) _chatStepEdits[ChatModes.FreqStepKey(m)] = (int)_chatStep.Value;
            };
            p.Controls.Add(_chatStep);
            y += 34;

            int gy = y;
            Panel Group(ChatMode m)
            {
                var g = new Panel { Location = new Point(0, gy), Size = new Size(580, 480), TabIndex = tab++, AccessibleName = $"{m.Label} settings" };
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
            // The Heard list: which fields each row has, in order, and how much of the last message.
            // JS8 has no Heard list (2026-12-26): the same fields are the details after each message
            // in Activity, so its list order, ageing and message length are not shown.
            void HeardFields(Panel g, ChatMode m, int row)
            {
                int top = row * 32;
                bool lineDetails = m == ChatModes.Js8;
                g.Controls.Add(new Label
                {
                    Text = lineDetails ? "Activity line details, checked are shown, in this order:" : "Heard list fields, checked are shown, in this order:",
                    Location = new Point(8, top + 3), AutoSize = true, Font = font,
                });
                var list = new CheckedListBox
                {
                    Location = new Point(8, top + 24), Size = new Size(260, 170), Font = font, CheckOnClick = true, IntegralHeight = false,
                    AccessibleName = lineDetails ? $"{m.Label} Activity line details" : $"{m.Label} Heard list fields", TabIndex = row,
                    AccessibleDescription = lineDetails
                        ? "Space shows or hides a detail. Ctrl+Up and Ctrl+Down, or the Move buttons, change the order. Last message, Age, Time last heard, What they last sent and Calling CQ are not shown after a message."
                        : "Space shows or hides a field. Ctrl+Up and Ctrl+Down, or the Move buttons, change the order. The call sign is always first.",
                };
                foreach (var (f, on) in ChatHeardFields.Load(m, ChatRead)) list.Items.Add(f, on);
                if (list.Items.Count > 0) list.SelectedIndex = 0;
                void Move(int by)
                {
                    int i = list.SelectedIndex, j = i + by;
                    if (i < 0 || j < 0 || j >= list.Items.Count) return;
                    object item = list.Items[i];
                    bool on = list.GetItemChecked(i);
                    list.Items.RemoveAt(i);
                    list.Items.Insert(j, item);
                    list.SetItemChecked(j, on);
                    list.SelectedIndex = j;
                }
                list.KeyDown += (s, e) =>
                {
                    if (e.Control && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) { Move(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = e.SuppressKeyPress = true; }
                };
                g.Controls.Add(list);
                var up = new Button { Text = "Move up", AccessibleName = "Move up", Location = new Point(280, top + 24), Width = 100, Font = font, TabIndex = row + 1 };
                up.Click += (s, e) => { Move(-1); list.Focus(); };
                g.Controls.Add(up);
                var down = new Button { Text = "Move down", AccessibleName = "Move down", Location = new Point(280, top + 56), Width = 100, Font = font, TabIndex = row + 2 };
                down.Click += (s, e) => { Move(1); list.Focus(); };
                g.Controls.Add(down);
                var lenLabel = new Label { Text = "Last message length, characters, 0 is the whole message:", Location = new Point(8, top + 204), AutoSize = true, Font = font };
                g.Controls.Add(lenLabel);
                var len = new NumericUpDown
                {
                    Minimum = 0, Maximum = 1000, Value = ChatHeardFields.MessageLength(m, ChatRead), Location = new Point(400, top + 201), Width = 80, Font = font,
                    AccessibleName = "Last message length, characters, 0 is the whole message", TabIndex = row + 3,
                };
                g.Controls.Add(len);
                var sortLabel = new Label { Text = "Heard list order:", Location = new Point(8, top + 239), AutoSize = true, Font = font };
                g.Controls.Add(sortLabel);
                var sort = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(400, top + 236), Width = 160, Font = font,
                    AccessibleName = "Heard list order", TabIndex = row + 4,
                };
                sort.Items.AddRange(ChatHeardFields.Sorts);
                sort.SelectedItem = ChatHeardFields.Sort(m, ChatRead);
                g.Controls.Add(sort);
                var ageLabel = new Label { Text = "Remove stations not heard for, minutes, 0 keeps them:", Location = new Point(8, top + 271), AutoSize = true, Font = font };
                g.Controls.Add(ageLabel);
                var ageOut = new NumericUpDown
                {
                    Minimum = 0, Maximum = 1440, Value = ChatHeardFields.AgeOutMinutes(m, ChatRead), Location = new Point(400, top + 268), Width = 80, Font = font,
                    AccessibleName = "Remove stations not heard for, minutes, 0 keeps them", TabIndex = row + 5,
                };
                g.Controls.Add(ageOut);
                if (lineDetails)
                    foreach (Control c in new Control[] { lenLabel, len, sortLabel, sort, ageLabel, ageOut }) c.Visible = false;
                _chatHeardFields[m] = list;
                _chatHeardLength[m] = len;
                _chatHeardSort[m] = sort;
                _chatHeardAgeOut[m] = ageOut;
            }
            HeardFields(jtty, ChatModes.Jtty, 2);
            HeardFields(js8, ChatModes.Js8, 5);
            // The time after each line of the Watch, Activity and Conversation lists.
            js8.Controls.Add(new Label { Text = "Time on each message:", Location = new Point(8, 463), AutoSize = true, Font = font });
            _chatJs8LineTime = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(400, 460), Width = 160, Font = font,
                AccessibleName = "Time on each message", TabIndex = 11,
            };
            _chatJs8LineTime.Items.AddRange(Js8.LineTimes);
            _chatJs8LineTime.SelectedItem = Js8.LineTime(ChatRead);
            js8.Controls.Add(_chatJs8LineTime);
            Js8Settings(js8, font, 500, 20);

            var cw = Group(ChatModes.Cw);
            _chatCwKeyer = Combo(cw, "Keyer:", "CW keyer", ChatModes.CwKeyers, ChatModes.CwKeyerKey, 0, 0);
            _chatCwWpm = Number(cw, "Sending speed, words per minute:", "CW speed, words per minute", 5, 50, ChatModes.Int(ChatRead, ChatModes.CwWpmKey, 5, 50, 20), 1);
            _chatCwPitch = Number(cw, "Pitch, Hz:", "CW pitch, Hz", 300, 1200, ChatModes.Int(ChatRead, ChatModes.CwPitchKey, 300, 1200, 600), 2);
            _chatCwDecoder = Combo(cw, "Decoder:", "CW decoder", ChatModes.CwDecoders, ChatModes.CwDecoderKey, 0, 3);

            // Each mode's macros: its set (RTTY, PSK, JTTY) and Edit macros, saved with OK.
            void Macros(Panel g, ChatMode m, int row)
            {
                int top = row * 32;
                ComboBox set = null;
                if (ChatMacros.SetCount(m) > 1)
                {
                    g.Controls.Add(new Label { Text = "Macro set:", Location = new Point(8, top + 3), AutoSize = true, Font = font });
                    set = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, top), Width = 150, Font = font,
                        AccessibleName = $"{m.Label} macro set", TabIndex = row };
                    set.Items.AddRange(ChatMacros.SetNames);
                    set.SelectedIndex = ChatMacros.CurrentSet(m, ChatRead);
                    g.Controls.Add(set);
                    _chatMacroSet[m] = set;
                }
                var edit = new Button { Text = "Edit macros…", AccessibleName = $"Edit {m.Label} macros", Location = new Point(set != null ? 360 : 8, top),
                    Width = 130, Font = font, TabIndex = row + 1 };
                edit.Click += (s, e) =>
                {
                    int which = set?.SelectedIndex ?? 0;
                    string key = ChatMacros.TextsKey(m, which);
                    var now = _chatMacroEdits.TryGetValue(key, out var held) ? held : ChatMacros.Load(m, which, ChatRead);
                    using (var dlg = new ChatMacroEditDlg(m, which, now, _chatMacroExch ?? ChatRead(ChatMacros.ExchKey)))
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        _chatMacroEdits[key] = dlg.Macros;
                        _chatMacroExch = dlg.Exchange;
                    }
                    edit.Focus();
                };
                g.Controls.Add(edit);
            }
            Macros(rtty, ChatModes.Rtty, 3);
            Macros(psk, ChatModes.Psk, 1);
            Macros(jtty, ChatModes.Jtty, 12);
            Macros(cw, ChatModes.Cw, 4);
            // Where received CW starts a new line, one ending per line (Jim, 2026-12-28).
            TextBox Endings(string label, string name, string key, string fallback, int top, int height, int tabAt)
            {
                cw.Controls.Add(new Label { Text = label, Location = new Point(8, top + 3), AutoSize = true, Font = font });
                var t = new TextBox { Location = new Point(250, top), Size = new Size(120, height), Multiline = true, ScrollBars = ScrollBars.Vertical,
                    AcceptsReturn = true, Font = font, AccessibleName = name, AccessibleDescription = "One ending per line. Enter starts a new line.",
                    TabIndex = tabAt, CharacterCasing = CharacterCasing.Upper, Text = CwLines.BoxText(ChatRead(key), fallback) };
                cw.Controls.Add(t);
                return t;
            }
            _chatCwAfterPause = Endings("New line after, when they pause:", "New line after, when they pause", CwLines.PauseKey, CwLines.DefaultPause, 168, 130, 6);
            _chatCwNow = Endings("New line after, right away:", "New line after, right away", CwLines.NowKey, CwLines.DefaultNow, 306, 64, 7);
            cw.Controls.Add(new Label { Text = "New line after silence, seconds:", Location = new Point(8, 381), AutoSize = true, Font = font });
            _chatCwSilence = new NumericUpDown { Minimum = 0, Maximum = CwLines.MaxSilence, Location = new Point(250, 378), Width = 80, Font = font, TabIndex = 8,
                Value = ChatModes.Int(ChatRead, CwLines.SilenceKey, 0, CwLines.MaxSilence, CwLines.DefaultSilence),
                AccessibleName = "New line after silence, seconds, 0 is off" };
            cw.Controls.Add(_chatCwSilence);
            var cwDefaults = new Button { Text = "Put the CW line defaults back", AccessibleName = "Put the CW line defaults back", Location = new Point(8, 412),
                AutoSize = true, Font = font, TabIndex = 9 };
            cwDefaults.Click += (s, e) =>
            {
                _chatCwAfterPause.Text = CwLines.BoxText(null, CwLines.DefaultPause);
                _chatCwNow.Text = CwLines.BoxText(null, CwLines.DefaultNow);
                _chatCwSilence.Value = CwLines.DefaultSilence;
                _chatCwAfterPause.Focus();
            };
            cw.Controls.Add(cwDefaults);

            _chatSetMode.SelectedIndexChanged += (s, e) => ShowChatModeSettings(_chatSetMode.SelectedItem as ChatMode);
            _chatSetMode.SelectedIndex = 0;
            return p;
        }

        private void ShowChatModeSettings(ChatMode m)
        {
            if (m == null) return;
            foreach (var kv in _chatModeGroups) kv.Value.Visible = kv.Key == m;
            _chatReadingLabel.Visible = _chatReading.Visible = m != ChatModes.Js8;   // JS8 messages arrive whole
            string key = ChatModes.ReadingKey(m);
            _chatReading.SelectedIndex = _chatReadingEdits.TryGetValue(key, out int r) ? r : (int)ChatModes.Reading(m, ChatRead);
            string sk = ChatModes.SpeakKey(m);
            _chatSpeak.SelectedIndex = _chatSpeakEdits.TryGetValue(sk, out int sp) ? sp : (int)ChatModes.Speak(m, ChatRead);
            string fk = ChatModes.FreqStepKey(m);
            int step = _chatStepEdits.TryGetValue(fk, out int st) ? st : ChatModes.FreqStepHz(m, ChatRead);
            _chatStepEdits.Remove(fk);
            _chatStep.Value = step;
            if (step != ChatModes.FreqStepHz(m, ChatRead)) _chatStepEdits[fk] = step;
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
            foreach (var kv in _chatBandKeyEdits) ctrl.SettingsIni.Write(kv.Key, kv.Value == Keys.None ? "" : ((int)kv.Value).ToString());
            _chatBandKeyEdits.Clear();
            foreach (var kv in _chatReadingEdits) ctrl.SettingsIni.Write(kv.Key, kv.Value.ToString());
            _chatReadingEdits.Clear();
            foreach (var kv in _chatSpeakEdits) ctrl.SettingsIni.Write(kv.Key, kv.Value.ToString());
            _chatSpeakEdits.Clear();
            foreach (var kv in _chatStepEdits) ctrl.SettingsIni.Write(kv.Key, kv.Value.ToString());
            _chatStepEdits.Clear();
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
            ctrl.SettingsIni.Write(CwLines.PauseKey, CwLines.Saved(_chatCwAfterPause.Text));
            ctrl.SettingsIni.Write(CwLines.NowKey, CwLines.Saved(_chatCwNow.Text));
            ctrl.SettingsIni.Write(CwLines.SilenceKey, ((int)_chatCwSilence.Value).ToString());
            foreach (var kv in _chatHeardFields)
            {
                var fields = Enumerable.Range(0, kv.Value.Items.Count).Select(i => ((HeardField)kv.Value.Items[i], kv.Value.GetItemChecked(i)));
                ctrl.SettingsIni.Write(ChatHeardFields.FieldsKey(kv.Key), ChatHeardFields.Save(fields));
            }
            foreach (var kv in _chatHeardLength)
                ctrl.SettingsIni.Write(ChatHeardFields.LengthKey(kv.Key), ((int)kv.Value.Value).ToString());
            foreach (var kv in _chatHeardSort)
                ctrl.SettingsIni.Write(ChatHeardFields.SortKey(kv.Key), kv.Value.SelectedItem as string ?? ChatHeardFields.Sorts[0]);
            foreach (var kv in _chatHeardAgeOut)
                ctrl.SettingsIni.Write(ChatHeardFields.AgeOutKey(kv.Key), ((int)kv.Value.Value).ToString());
            foreach (var kv in _chatMacroSet)
                if (kv.Value.SelectedIndex >= 0) ctrl.SettingsIni.Write(ChatMacros.SetKey(kv.Key), ChatMacros.SetNames[kv.Value.SelectedIndex]);
            foreach (var kv in _chatMacroEdits) ctrl.SettingsIni.Write(kv.Key, ChatMacros.Save(kv.Value));
            if (_chatMacroExch != null) ctrl.SettingsIni.Write(ChatMacros.ExchKey, _chatMacroExch);
            if (_chatJs8LineTime != null)
                ctrl.SettingsIni.Write(Js8.LineTimeKey, _chatJs8LineTime.SelectedItem as string ?? Js8.LineTimes[0]);
            foreach (var kv in _js8Texts) ctrl.SettingsIni.Write(kv.Key, kv.Value.Text.Trim());
            foreach (var kv in _js8Lines) ctrl.SettingsIni.Write(kv.Key, Js8.WordsFromLines(kv.Value.Text));
            foreach (var kv in _js8Numbers) ctrl.SettingsIni.Write(kv.Key, ((int)kv.Value.Value).ToString());
            foreach (var kv in _js8Checks) ctrl.SettingsIni.Write(kv.Key, kv.Value.Checked ? "1" : "0");
            if (_js8Saved != null)
                ctrl.SettingsIni.Write(Js8.SavedKey, Js8.SavedValue(_js8Saved.Lines));
            if (_js8RxSpeeds != null)
            {
                int mask = 0;
                for (int i = 0; i < _js8RxSpeeds.Items.Count; i++) if (_js8RxSpeeds.GetItemChecked(i)) mask |= 1 << i;
                ctrl.SettingsIni.Write(Js8.RxSpeedsKey, (mask == 0 ? 31 : mask).ToString());
            }
            ctrl.wsjtxClient?.ApplyChatSettings();
        }

        // JS8's settings beyond speed and Show (2026-12-24), each Nexus's own with Nexus's default.
        private void Js8Settings(Panel g, Font font, int y, int tab)
        {
            void Label(string text) => g.Controls.Add(new Label { Text = text, Location = new Point(8, y + 3), AutoSize = true, Font = font });
            void Text(string label, string name, string key, string fallback)
            {
                Label(label);
                var t = new TextBox { Location = new Point(250, y), Width = 320, Font = font, AccessibleName = name, TabIndex = tab++,
                    CharacterCasing = CharacterCasing.Upper, Text = Js8.Text(ChatRead, key, fallback) };
                g.Controls.Add(t);
                _js8Texts[key] = t;
                y += 32;
            }
            // A list, one per line (Jim, 2026-12-24): Enter starts a new line, Tab moves on.
            void Lines(string label, string name, string key)
            {
                Label(label);
                var t = new TextBox { Location = new Point(250, y), Size = new Size(320, 80), Multiline = true, ScrollBars = ScrollBars.Vertical,
                    AcceptsReturn = true, Font = font, AccessibleName = name, TabIndex = tab++, CharacterCasing = CharacterCasing.Upper,
                    Text = Js8.LinesFromWords(ChatRead(key)) };
                g.Controls.Add(t);
                _js8Lines[key] = t;
                y += 88;
            }
            void Number(string label, string name, string key, int min, int max, int fallback)
            {
                Label(label);
                var n = new NumericUpDown { Location = new Point(250, y), Width = 80, Font = font, AccessibleName = name, TabIndex = tab++,
                    Minimum = min, Maximum = max, Value = ChatModes.Int(ChatRead, key, min, max, fallback) };
                g.Controls.Add(n);
                _js8Numbers[key] = n;
                y += 32;
            }
            void Check(string text, string key, bool fallback)
            {
                var c = new CheckBox { Text = text, AccessibleName = text, Location = new Point(8, y), AutoSize = true, Font = font, TabIndex = tab++,
                    Checked = ChatModes.Flag(ChatRead, key, fallback) };
                g.Controls.Add(c);
                _js8Checks[key] = c;
                y += 32;
            }
            Lines("Watch words and calls:", "Watch words and calls, one per line", Js8.WatchKey);
            Lines("Groups you join, such as @ARES:", "Groups you join, one per line", Js8.GroupsKey);
            Check("Do not take part in @ALLCALL", Js8.AvoidAllcallKey, false);
            Text("CQ text:", "CQ text", Js8.CqTextKey, Js8.DefaultCqText);
            Text("Reply text:", "Reply text", Js8.ReplyTextKey, Js8.DefaultReplyText);
            Label("Macros, one per line:");
            _js8Saved = new TextBox { Location = new Point(250, y), Size = new Size(320, 80), Multiline = true, ScrollBars = ScrollBars.Vertical,
                AcceptsReturn = true, Font = font, AccessibleName = "JS8 macros, one per line", TabIndex = tab++, CharacterCasing = CharacterCasing.Upper,
                Text = string.Join(Environment.NewLine, Js8.SavedMessages(ChatRead)) };
            MacroWordsMenu.Attach(_js8Saved, Js8Words.Menu);   // right-click: Insert fill-in word
            g.Controls.Add(_js8Saved);
            y += 88;
            Text("Info, sent when asked INFO?:", "Info, sent when asked INFO?", Js8.InfoKey, "");
            Text("Status, sent when asked STATUS?:", "Status, sent when asked STATUS?", Js8.StatusKey, "");
            Number("Heartbeat repeat, minutes:", "Heartbeat repeat, minutes", Js8.HbMinKey, 0, 1440, 0);
            Number("CQ repeat, minutes:", "CQ repeat, minutes", Js8.CqMinKey, 0, 1440, 0);
            Number("Idle watchdog, minutes, 0 is off:", "Idle watchdog, minutes, 0 is off", Js8.IdleMinKey, 0, 1440, 60);
            Lines("Auto-reply only to these calls:", "Auto-reply only to these calls, one per line, empty is everyone", Js8.AllowKey);
            Lines("Never auto-reply to these calls:", "Never auto-reply to these calls, one per line", Js8.DenyKey);
            Lines("Blocked stations, hidden:", "Blocked stations, hidden, one per line", Js8.BlockKey);
            Label("Receive speeds:");
            _js8RxSpeeds = new CheckedListBox { Location = new Point(250, y), Size = new Size(160, 90), Font = font, CheckOnClick = true,
                IntegralHeight = false, AccessibleName = "Receive speeds", TabIndex = tab++ };
            int mask = ChatModes.Int(ChatRead, Js8.RxSpeedsKey, 1, 31, 31);
            for (int i = 0; i < ChatModes.Js8Speeds.Length; i++) _js8RxSpeeds.Items.Add(ChatModes.Js8Speeds[i], (mask & (1 << i)) != 0);
            g.Controls.Add(_js8RxSpeeds);
            y += 98;
            Check("Receive filter on", Js8.FilterOnKey, true);
            Number("Filter centre, Hz:", "Filter centre, Hz", Js8.FilterCenterKey, 120, 4880, 1500);
            Number("Filter width, Hz:", "Filter width, Hz", Js8.FilterWidthKey, 120, 5000, 2000);
            g.Height = y + 16;
        }
    }
}
