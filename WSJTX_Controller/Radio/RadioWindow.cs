using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The Radio window (Ctrl+R; Jim, 2026-12-29): the radio's status and every setting Nexus can
    // read or change on it, one per line. Up and Down move, Left and Right change, Space switches
    // on or off, Enter types a value. What the radio does not have says "unavailable" and keeps
    // its place, so the list never moves under a screen reader. All of it is Nexus's own report
    // and Nexus's own controls (RadioControls.cs).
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
        private readonly ListBox _list;
        private readonly Button _tune, _tuner, _set, _close;
        private readonly Timer _timer = new Timer { Interval = 1000 };
        private readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>();
        private readonly (HotkeyAction Action, Control Target, string Name)[] _keyTargets;
        private DateTime _lastStepUtc, _sayDialUntil, _messageUntil;
        private double _lastDial;
        private string _message;

        public RadioWindow(WsjtxClient client)
        {
            _client = client;
            Text = "Radio";
            AccessibleName = "Radio";
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            ClientSize = new Size(560, 560);
            MinimumSize = new Size(420, 300);
            KeyPreview = true;
            Font = new Font("Microsoft Sans Serif", 9F);

            _status = new TextBox
            {
                ReadOnly = true, Multiline = true, TabIndex = 0, Location = new Point(8, 8), Size = new Size(544, 36),
                AccessibleName = "Radio status", BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _list = new ListBox
            {
                Location = new Point(8, 50), Size = new Size(544, 464), TabIndex = 1, IntegralHeight = false, HorizontalScrollbar = true,
                AccessibleName = "Radio settings",
                AccessibleDescription = "Left and Right change a setting, Space turns it on or off, Enter types a value.",
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            Button Btn(string text, int x, int width, int tab, Action click)
            {
                var b = new Button { Text = text, AccessibleName = text, Location = new Point(x, 524), Width = width, TabIndex = tab, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
                b.Click += (s, e) => click();
                return b;
            }
            _set = Btn("Set value", 8, 110, 2, TypeValue);
            _tune = Btn("Tune", 126, 90, 3, () => Key(HotkeyAction.TuneMode));
            _tuner = Btn("Antenna tuner", 224, 130, 4, () => Key(HotkeyAction.AntennaTuner));
            _close = Btn("Close", 462, 90, 5, CloseOrStop);
            _close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.AddRange(new Control[] { _status, _list, _set, _tune, _tuner, _close });

            _keyTargets = new (HotkeyAction, Control, string)[] { (HotkeyAction.NavStatus, _status, "Radio status") };
            var view = _client.CurrentRadioView();
            foreach (var i in RadioControls.Items) _list.Items.Add(RadioControls.RowText(i, view));
            ApplyKeyNames();

            _timer.Tick += (s, e) => RefreshView();
            Load += (s, e) => { _list.SelectedIndex = 0; _list.Focus(); RefreshView(); _timer.Start(); };
            FormClosed += (s, e) => { _timer.Stop(); _timer.Dispose(); };
            AppLook.Attach(this);
            AppLook.RememberBounds(this, "Radio");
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
            if (_list.Focused)
            {
                switch (keyData)
                {
                    case Keys.Left: Step(-1, repeat); return true;
                    case Keys.Right: Step(1, repeat); return true;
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

        private RadioItem Current => _list.SelectedIndex >= 0 ? RadioControls.Items[_list.SelectedIndex] : null;
        private object AskedFor(RadioItem i) => _pending.TryGetValue(i.Id, out var p) ? p.Change.Asked : null;

        private void Step(int dir, bool repeat)
        {
            var i = Current;
            if (i == null) return;
            // Transmit power and microphone gain: one press, one step.
            if (repeat && (i.OnePressOneStep || (DateTime.UtcNow - _lastStepUtc).TotalMilliseconds < RepeatStepMs)) return;
            _lastStepUtc = DateTime.UtcNow;
            var change = RadioControls.Step(i, _client.CurrentRadioView(), dir, AskedFor(i), out string why);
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
            if (why != null || !RadioControls.CanType(i)) { if (why != null) Say(why); else Reread(); return; }
            string unit = i.Id == "split" ? "transmit frequency in MHz, or off" : i.Kind == RadioItemKind.Percent ? "percent" : i.Unit;
            object now = AskedFor(i) ?? i.Read(view.R);
            string start = now is double d ? (i.Id == "split" ? (d > 0 ? d.ToString("0.000###", System.Globalization.CultureInfo.InvariantCulture) : "off")
                : Math.Round(i.Kind == RadioItemKind.Percent ? d * 100 : d).ToString(System.Globalization.CultureInfo.InvariantCulture)) : "";
            using (var dlg = new TextPromptDlg(i.Name, $"{i.Name}, {unit}:", start, $"{i.Name}, {unit}"))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var change = RadioControls.Typed(i, _client.CurrentRadioView(), dlg.Value, out why);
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
            Reread();
            _client.SendRadioChange(change, problem =>
            {
                if (problem == null || IsDisposed || !_pending.TryGetValue(i.Id, out var p) || p.Change != change) return;
                _pending.Remove(i.Id);
                Say(problem);
                UpdateRow(i);
            });
        }

        // Writes the current line again so the screen reader reads it: the selection leaves and
        // comes back once, on the new text.
        private void Reread()
        {
            int at = _list.SelectedIndex;
            if (at < 0) return;
            _list.BeginUpdate();
            _list.SelectedIndex = -1;
            _list.Items[at] = Row(at);
            _list.EndUpdate();
            _list.SelectedIndex = at;
        }

        private string Row(int at) => RadioControls.RowText(RadioControls.Items[at], _client.CurrentRadioView(), AskedFor(RadioControls.Items[at]));

        private void UpdateRow(RadioItem i)
        {
            int at = Array.IndexOf(RadioControls.Items, i);
            string text = Row(at);
            if ((string)_list.Items[at] == text) return;
            // The operator's own line is rewritten only by a key press or by Reread below: a
            // moving S-meter must not talk by itself.
            if (at == _list.SelectedIndex) return;
            _list.Items[at] = text;
        }

        private void RefreshView()
        {
            if (IsDisposed) return;
            var view = _client.CurrentRadioView();
            foreach (var p in _pending.Values.Where(p => DateTime.UtcNow >= p.Until).ToList()) Settle(p.Change, view);
            foreach (var i in RadioControls.Items) UpdateRow(i);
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

        // The radio has had its time: say so only when it shows something else.
        private void Settle(RadioChange change, RadioView view)
        {
            _pending.Remove(change.Item.Id);
            if (view.R == null) return;   // the status line already says there is no answer
            object now = change.Item.Read(view.R);
            if (change.Item.Id == "tunerOut" ? Equals(now, "off") : now != null && RadioControls.Took(change.Item, change.Asked, now)) return;
            Say($"{change.Item.Name}: the radio did not take {RadioControls.ValueText(change.Item, change.Asked)}"
                + (now == null ? "" : $", it is at {RadioControls.ValueText(change.Item, now)}"));
            int at = Array.IndexOf(RadioControls.Items, change.Item);
            if (at != _list.SelectedIndex) return;
            _list.BeginUpdate();
            _list.Items[at] = Row(at);
            _list.SelectedIndex = at;
            _list.EndUpdate();
        }

        private void ShowStatus(string text)
        {
            if (_status.Text == text) return;
            _status.Text = text;
            _status.SelectionStart = 0;
        }

        internal void BandKeyPressed() => _sayDialUntil = DateTime.UtcNow.AddSeconds(10);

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
