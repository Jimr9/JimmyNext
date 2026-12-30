using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The Radio window (Ctrl+R; Jim, 2026-12-29): the radio's status and every setting Nexus can
    // read or change on it, one per line. Up and Down move, Left and Right change, Space switches
    // on or off, Enter types a value. The window opens on Readings: the meters, what is only shown,
    // and what the radio does not have. Tab goes on to what can be changed. The line the operator is on
    // never leaves its list. All of it is Nexus's own report
    // and Nexus's own controls, then what else Hamlib offers for the radio (RadioControls.cs).
    internal sealed class RadioWindow : Form
    {
        // A held arrow key repeats about 30 times a second: far too fast for a radio setting.
        private const int RepeatStepMs = 200;

        private sealed class Pending
        {
            internal RadioChange Change;
            internal DateTime Until;
        }

        private readonly WsjtxClient _client;
        private readonly TextBox _status;
        private readonly ListBox _list, _readings;
        private readonly Button _tune, _tuner, _set, _close;
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>();
        private readonly (HotkeyAction Action, Control Target, string Name)[] _keyTargets;
        private DateTime _lastStepUtc, _sayDialUntil, _messageUntil;
        private double _lastDial;
        private string _message;
        private readonly List<RadioItem> _all = new List<RadioItem>(RadioControls.Items);
        private sealed class Pane
        {
            internal ListBox Box;
            internal readonly List<RadioItem> Items = new List<RadioItem>();
            internal RadioItem Current => Box.SelectedIndex >= 0 && Box.SelectedIndex < Items.Count ? Items[Box.SelectedIndex] : null;
        }
        // A row as drawn (Text) and as Windows and a screen reader have it (Told). Windows can only
        // change a row by taking it out and putting it back, and JAWS then reads the operator's own
        // line again, once for each row (Jim, 2026-12-29: "Frequency, 7.074 MHz" nine times). So the
        // other rows are only drawn again, and told when the operator gets to them.
        private sealed class ListRow
        {
            internal string Text, Told;
            public override string ToString() => Text;
        }
        private readonly Pane _settingsPane, _readingsPane;
        private Pane _active;
        private readonly HashSet<string> _had = new HashSet<string>();                            // has had a value
        private readonly Dictionary<string, object> _held = new Dictionary<string, object>();     // RadioControls.Holds
        private HamlibRigCaps _moreFrom;
        private readonly Dictionary<string, DateTime> _readUtc = new Dictionary<string, DateTime>();

        public RadioWindow(WsjtxClient client)
        {
            _client = client;
            Text = "Radio";
            AccessibleName = "Radio";
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            ClientSize = new Size(560, 560);
            MinimumSize = new Size(480, 460);
            KeyPreview = true;
            Font = new Font("Microsoft Sans Serif", 9F);

            _status = new TextBox
            {
                ReadOnly = true, Multiline = true, TabIndex = 6, Location = new Point(8, 8), Size = new Size(544, 36),
                AccessibleName = "Radio status", BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _list = new ListBox
            {
                Location = new Point(8, 244), Size = new Size(544, 270), TabIndex = 1, IntegralHeight = false, HorizontalScrollbar = true,
                AccessibleName = "Radio settings",
                AccessibleDescription = "Left and Right change a setting, with Ctrl a percent moves by 5, Space turns it on or off, Enter opens its choices or types a value.",
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            _readings = new ListBox
            {
                Location = new Point(8, 66), Size = new Size(544, 152), TabIndex = 0, IntegralHeight = false, HorizontalScrollbar = true,
                AccessibleName = "Readings",
                AccessibleDescription = "What can only be read, then what is not available on this radio.",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _settingsPane = new Pane { Box = _list };
            _readingsPane = new Pane { Box = _readings };
            _active = _readingsPane;
            _list.SelectedIndexChanged += (s, e) => NameSetButton();
            MouseRows.DoubleClickDoes(_list, TypeValue);
            MouseRows.DoubleClickDoes(_readings, TypeValue);
            _list.Enter += (s, e) => Entered(_settingsPane);
            _readings.Enter += (s, e) => Entered(_readingsPane);
            Label Head(string text, int y) => new Label { Text = text, Location = new Point(8, y), AutoSize = true };
            Button Btn(string text, int x, int width, int tab, Action click)
            {
                var b = new Button { Text = text, AccessibleName = text, Location = new Point(x, 524), Width = width, TabIndex = tab, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
                b.Click += (s, e) => click();
                return b;
            }
            _set = Btn("Set value", 8, 110, 2, SetPressed);
            _tune = Btn("Tune", 126, 90, 3, () => Key(HotkeyAction.TuneMode));
            _tuner = Btn("Antenna tuner", 224, 130, 4, () => Key(HotkeyAction.AntennaTuner));
            _close = Btn("Close", 462, 90, 5, CloseOrStop);
            _close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.AddRange(new Control[] { _status, Head("Readings", 48), _readings, Head("Radio settings", 226), _list, _set, _tune, _tuner, _close });

            _keyTargets = new (HotkeyAction, Control, string)[] { (HotkeyAction.NavStatus, _status, "Radio status") };
            var view = _client.CurrentRadioView();
            Arrange(view);
            ApplyKeyNames();
            NameWindow(view);

            _timer.Tick += (s, e) => RefreshView();
            Load += (s, e) => { RefreshView(); _list.SelectedIndex = 0; if (_readings.Items.Count > 0) _readings.SelectedIndex = 0; _readings.Focus(); _timer.Start(); };
            FormClosed += (s, e) => { _timer.Stop(); _timer.Dispose(); };
            AppLook.MainList(_readings);
            AppLook.MainList(_list);
            AppLook.Attach(this);
            AppLook.RememberBounds(this, "Radio");
        }

        // "Radio, Xiegu X6100": the radio picked in Options, Radio.
        private void NameWindow(RadioView view)
        {
            string name = view.Caps?.RadioName is string radio ? "Radio, " + radio : "Radio";
            if (Text == name) return;
            Text = name;
            AccessibleName = name;
        }

        // The Set value button works on the line picked in Radio settings, wherever the focus was.
        private void NameSetButton()
        {
            if (_settingsPane.Current is RadioItem i) _set.AccessibleName = "Set value, " + i.Name;
        }

        private void SetPressed()
        {
            _active = _settingsPane;
            TypeValue();
        }

        internal void ApplyKeyNames()
        {
            if (_client.ctrl == null || IsDisposed) return;
            _status.AccessibleName = _client.ctrl.ProtocolKeyName("Radio status", HotkeyAction.NavStatus);
            _tune.AccessibleName = _client.ctrl.ProtocolKeyName("Tune", HotkeyAction.TuneMode);
            _tuner.AccessibleName = _client.ctrl.ProtocolKeyName("Antenna tuner", HotkeyAction.AntennaTuner);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { CloseOrStop(); return true; }
            bool repeat = ((long)msg.LParam & 0x40000000L) != 0;
            if (_list.Focused || _readings.Focused)
            {
                TellBeforeMove(keyData);
                switch (keyData)
                {
                    case Keys.Left: Step(-1, repeat); return true;
                    case Keys.Right: Step(1, repeat); return true;
                    case Keys.Control | Keys.Left: Step(-1, repeat, true); return true;
                    case Keys.Control | Keys.Right: Step(1, repeat, true); return true;
                    case Keys.Space: if (!repeat) Toggle(); return true;
                    case Keys.Enter: if (!repeat) TypeValue(); return true;
                }
            }
            if (ProtocolWindowKeys.Handle(_client.ctrl, _keyTargets, keyData)) return true;
            if (_client.ctrl != null && _client.ctrl.HandleRadioWindowKey(ref msg, keyData, repeat)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // The Tune and tuner buttons do exactly what their keys do.
        private void Key(HotkeyAction action) => _client.ctrl?.RunFromRadioWindow(action);

        // A tune or tune-up is ended first; the window closes on the next press.
        private void CloseOrStop()
        {
            if (_client.TuneOrTunerRunning) { _client.ctrl?.WithHotkeyOrigin("Radio", _client.StopTuneAndTuner); return; }
            Close();
        }

        private RadioItem Current => _active.Current;
        private object AskedFor(RadioItem i) => _pending.TryGetValue(i.Id, out var p) ? p.Change.Asked
            : _held.TryGetValue(i.Id, out var held) && RadioControls.Holds(i, held, i.Now(_client.CurrentRadioView())) ? held : null;

        private void Step(int dir, bool repeat, bool big = false)
        {
            var i = Current;
            if (i == null) return;
            // Transmit power and microphone gain: one press, one step.
            if (repeat && (i.OnePressOneStep || (DateTime.UtcNow - _lastStepUtc).TotalMilliseconds < RepeatStepMs)) return;
            _lastStepUtc = DateTime.UtcNow;
            var change = RadioControls.Step(i, _client.CurrentRadioView(), dir, AskedFor(i), out string why, big);
            Send(i, change, why);
        }

        private void Toggle()
        {
            var i = Current;
            if (i == null) return;
            var change = RadioControls.Toggle(i, _client.CurrentRadioView(), AskedFor(i), out string why);
            Send(i, change, why);
        }

        private void TypeValue()
        {
            var i = Current;
            if (i == null) return;
            var view = _client.CurrentRadioView();
            string why = RadioControls.WhyNot(i, view);
            if (why == null && i.Kind == RadioItemKind.OnOff) { Toggle(); return; }
            if (why == null && i.Kind == RadioItemKind.Choice) { ChooseValue(i, view); return; }
            if (why != null || !RadioControls.CanType(i)) { if (why != null) Say(why); else Reread(); return; }
            string unit = i.Id == "frequency" ? "MHz" : i.Id == "split" ? "transmit frequency in MHz, or off" : i.Kind == RadioItemKind.Percent ? "percent" : i.Unit;
            if (i.Id != "frequency" && i.Id != "split" && i.Range(view.R) is (double, double, double) range)
            {
                double scale = i.Kind == RadioItemKind.Percent ? 100 : 1;
                unit = $"{unit}, {range.Item1 * scale:0.##} to {range.Item2 * scale:0.##}".TrimStart(',', ' ');
            }
            object now = AskedFor(i) ?? i.Now(view);
            string start = now is double d ? (i.Id == "frequency" ? d.ToString("0.000###", System.Globalization.CultureInfo.InvariantCulture) : i.Id == "split" ? (d > 0 ? d.ToString("0.000###", System.Globalization.CultureInfo.InvariantCulture) : "off")
                : Math.Round(i.Kind == RadioItemKind.Percent ? d * 100 : d).ToString(System.Globalization.CultureInfo.InvariantCulture)) : "";
            using (var dlg = new TextPromptDlg(i.Name, $"{i.Name}, {unit}:", start, $"{i.Name}, {unit}"))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var change = RadioControls.Typed(i, _client.CurrentRadioView(), dlg.Value, out why);
                Send(i, change, why);
            }
        }

        private void ChooseValue(RadioItem i, RadioView view)
        {
            var choices = i.List(view);
            if (choices == null || choices.Count == 0) { Say($"{i.Name}, the radio gives no choices"); return; }
            int at = (AskedFor(i) ?? i.Now(view)) is string now ? choices.IndexOf(now) : -1;
            using (var dlg = new ChoiceDlg(i.Name, choices.Select(c => i.Label(RadioControls.ValueText(i, c))), at))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Picked < 0) return;
                var change = RadioControls.Pick(i, _client.CurrentRadioView(), choices[dlg.Picked], out string why);
                Send(i, change, why);
            }
        }

        private void Send(RadioItem i, RadioChange change, string why)
        {
            if (change == null)
            {
                if (why != null) Say(why); else Reread();   // at the end of its range: the line again
                return;
            }
            if (i.Transmits && (string)change.Asked == "on"
                && MessageBox.Show(this, $"{i.Name} lets sound from the computer make the radio transmit. Turn it on?", i.Name,
                       MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _pending[i.Id] = new Pending { Change = change, Until = DateTime.UtcNow.AddSeconds(i.ConfirmSeconds) };
            if (change.Asked is double) _held[i.Id] = change.Asked;
            Reread();
            if (i.Id == "band") BandKeyPressed();
            _client.SendRadioChange(change, problem =>
            {
                _readUtc.Remove(i.Id);   // look at it again soon
                if (problem == null || IsDisposed || !_pending.TryGetValue(i.Id, out var p) || p.Change != change) return;
                _pending.Remove(i.Id);
                _held.Remove(i.Id);
                Say(problem);
                UpdateRow(i);
            });
        }

        // Writes the current line again so the screen reader reads it: the selection leaves and
        // comes back once, on the new text.
        private void Reread()
        {
            var box = _active.Box;
            int at = box.SelectedIndex;
            if (at < 0) return;
            box.BeginUpdate();
            box.SelectedIndex = -1;
            var row = (ListRow)box.Items[at];
            row.Text = row.Told = Row(_active.Items[at]);
            box.Items[at] = row;
            box.EndUpdate();
            box.SelectedIndex = at;
            if (!InUse(box)) Say(Row(_active.Items[at]));   // from the Set value button
        }

        // Whether the operator is on this list now. (A test has no focus to give.)
        internal Func<ListBox, bool> InUse = box => box.Focused;

        private string Row(RadioItem i) => RadioControls.RowText(i, _client.CurrentRadioView(), AskedFor(i));

        // The operator came to a list: everything in it is brought up to date first.
        private void Entered(Pane pane)
        {
            _active = pane;
            Arrange(_client.CurrentRadioView(), true);
            for (int k = 0; k < pane.Items.Count; k++) { UpdateRow(pane.Items[k]); Tell(pane, k); }
        }

        // The row a key is about to go to; all of them for a key that can go anywhere.
        private void TellBeforeMove(Keys key)
        {
            var pane = _active;
            int at = pane.Box.SelectedIndex;
            if (key == Keys.Up || key == Keys.Down)
            {
                at += key == Keys.Up ? -1 : 1;
                if (at < 0 || at >= pane.Items.Count) return;
                UpdateRow(pane.Items[at]);
                Tell(pane, at);
            }
            else if (key == Keys.Home || key == Keys.End || key == Keys.PageUp || key == Keys.PageDown || (key >= Keys.A && key <= Keys.Z))
                for (int k = 0; k < pane.Items.Count; k++) { UpdateRow(pane.Items[k]); Tell(pane, k); }
        }

        // Gives Windows, and so the screen reader, a row's new text.
        private static void Tell(Pane pane, int at)
        {
            var row = (ListRow)pane.Box.Items[at];
            if (row.Told == row.Text) return;
            bool selected = at == pane.Box.SelectedIndex;
            pane.Box.BeginUpdate();
            row.Told = row.Text;
            pane.Box.Items[at] = row;
            if (selected) pane.Box.SelectedIndex = at;
            pane.Box.EndUpdate();
        }

        // Every line is kept current on the screen, and the one the operator is on for the screen
        // reader as well (Jim, 2026-12-29): it may say the new value, and Space reads it. A change on
        // its way keeps its own value (AskedFor), so an old reading never talks over it.
        private void UpdateRow(RadioItem i)
        {
            var pane = _settingsPane.Items.Contains(i) ? _settingsPane : _readingsPane;
            int at = pane.Items.IndexOf(i);
            if (at < 0) return;
            string text = Row(i);
            var row = (ListRow)pane.Box.Items[at];
            if (row.Text != text)
            {
                row.Text = text;
                if (pane.Box.IsHandleCreated) pane.Box.Invalidate(pane.Box.GetItemRectangle(at));
            }
            if (at == pane.Box.SelectedIndex && InUse(pane.Box)) Tell(pane, at);
        }

        // Puts every item in its list. With no radio control nothing moves, nor while the operator is
        // in either list: that waits until he leaves it, or comes to one (now).
        private void Arrange(RadioView view, bool now = false)
        {
            if (!view.CatUp && _settingsPane.Items.Count > 0) return;
            if (view.CatUp)
                foreach (var i in _all)
                    if ((i.Kind == RadioItemKind.Info ? i.Info(view) : i.Now(view)) != null) _had.Add(i.Id);
            if (!now && (InUse(_list) || InUse(_readings))) return;
            var place = _all.ToDictionary(i => i, i => RadioControls.Place(i, view, _had.Contains(i.Id)));
            if (_settingsPane.Current is RadioItem s && place.ContainsKey(s)) place[s] = 0;
            if (_readingsPane.Current is RadioItem r && place.TryGetValue(r, out int p) && p == 0) place[r] = 2;
            Fill(_settingsPane, _all.Where(i => place[i] == 0).ToList());
            Fill(_readingsPane, _all.Where(i => place[i] > 0).OrderBy(i => place[i]).ToList());
        }

        private void Fill(Pane pane, List<RadioItem> want)
        {
            if (pane.Items.SequenceEqual(want)) return;
            var on = pane.Current;
            int was = pane.Box.SelectedIndex;
            pane.Box.BeginUpdate();
            for (int k = pane.Items.Count - 1; k >= 0; k--)
                if (!want.Contains(pane.Items[k])) { pane.Items.RemoveAt(k); pane.Box.Items.RemoveAt(k); }
            for (int k = 0; k < want.Count; k++)
            {
                if (k < pane.Items.Count && pane.Items[k] == want[k]) continue;
                int from = pane.Items.IndexOf(want[k]);
                if (from >= 0) { pane.Items.RemoveAt(from); pane.Box.Items.RemoveAt(from); }
                pane.Items.Insert(k, want[k]);
                string text = Row(want[k]);
                pane.Box.Items.Insert(k, new ListRow { Text = text, Told = text });
            }
            if (was >= 0)
            {
                int at = on == null ? -1 : pane.Items.IndexOf(on);
                if (at < 0) at = Math.Min(was, pane.Items.Count - 1);
                if (pane.Box.SelectedIndex != at) pane.Box.SelectedIndex = at;
            }
            pane.Box.EndUpdate();
        }

        private void RefreshView()
        {
            if (IsDisposed) return;
            var view = _client.CurrentRadioView();
            AddMore(view);
            ReadNext();
            foreach (var p in _pending.Values.Where(p => DateTime.UtcNow >= p.Until).ToList()) Settle(p.Change, view);
            foreach (string id in _held.Keys.Where(id => !_pending.ContainsKey(id) && _all.Find(i => i.Id == id) is var i
                         && (i == null || i.Now(view) != null && !RadioControls.Holds(i, _held[id], i.Now(view)))).ToList()) _held.Remove(id);
            Arrange(view);
            NameWindow(view);
            foreach (var i in _all) UpdateRow(i);
            if (DateTime.UtcNow >= _messageUntil) _message = null;
            ShowStatus(_message ?? RadioControls.StatusText(view));
            // The band keys: the new frequency, once the radio is there.
            double dial = view.R?.DialMhz ?? 0;
            if (dial > 0 && Math.Abs(dial - _lastDial) > 1e-6)
            {
                if (_lastDial > 0 && DateTime.UtcNow < _sayDialUntil) { _sayDialUntil = DateTime.MinValue; Say(RadioControls.Mhz(dial)); }
                _lastDial = dial;
            }
        }

        // What else this radio has goes after the other lines, once Hamlib has said.
        private void AddMore(RadioView view)
        {
            if (view.Caps == null || ReferenceEquals(view.Caps, _moreFrom)) return;
            _moreFrom = view.Caps;
            _all.Clear();
            _all.AddRange(RadioControls.Items);
            _all.AddRange(RadioControls.MoreFor(view.Caps));
            _had.Clear();   // maybe another radio
        }

        // One setting a second at most: each line once, then the one the operator is on.
        private void ReadNext()
        {
            bool Due(RadioItem i) => i != null && i.JimmyReads && !(_readUtc.TryGetValue(i.Id, out var at) && (i != Current || (DateTime.UtcNow - at).TotalSeconds < 5))
                && !(_client.CurrentRadioView().HamlibUnread.Contains(i.Id));
            var next = Due(Current) ? Current : _all.FirstOrDefault(Due);
            if (next != null && _client.ReadHamlibSetting(next)) _readUtc[next.Id] = DateTime.UtcNow;
        }

        // The radio has had its time: say so only when it shows something else.
        private void Settle(RadioChange change, RadioView view)
        {
            _pending.Remove(change.Item.Id);
            if (view.R == null) return;   // the status line already says there is no answer
            object now = change.Item.Now(view);
            if (change.Item.Id == "tunerOut" ? Equals(now, "off") : now != null && RadioControls.Took(change.Item, change.Asked, now)) return;
            if (now == null && change.Item.SetWhenUnread) return;   // taken, and never read back from this radio
            _held.Remove(change.Item.Id);
            Say(RadioControls.NotTaken(change.Item, change.Asked, now));
            UpdateRow(change.Item);
        }

        private void ShowStatus(string text)
        {
            if (_status.Text == text) return;
            _status.Text = text;
            _status.SelectionStart = 0;
        }

        // say: a band's own key, which may leave the frequency as it was.
        internal void BandKeyPressed(string say = null)
        {
            _sayDialUntil = DateTime.UtcNow.AddSeconds(10);
            if (say != null) Say(say);
        }

        // Said by the screen reader wherever the focus is in this window, and only while this
        // window is in front. Shown in the status box for a few seconds as well.
        internal void Say(string text)
        {
            if (IsDisposed || !IsHandleCreated || string.IsNullOrWhiteSpace(text)) return;
            _message = text;
            _messageUntil = DateTime.UtcNow.AddSeconds(5);
            ShowStatus(text);
            if (Form.ActiveForm != this) return;
            try
            {
                _list.AccessibilityObject.RaiseAutomationNotification(
                    System.Windows.Forms.Automation.AutomationNotificationKind.ActionCompleted,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.All, text);
            }
            catch { }   // no UI Automation: the status box still has it
        }
    }
}
