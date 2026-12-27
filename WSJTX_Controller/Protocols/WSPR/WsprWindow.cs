using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // WSPR (2026-12-22): read top to bottom -- what it is doing now, the band, Transmit, the
    // stations heard, who heard me, and Close (back to the FT mode it came from). Escape closes.
    // Its lists are its own, never the FT station list, and read one station per line.
    internal sealed class WsprWindow : Form, IProtocolStatusWindow
    {
        private readonly WsjtxClient _client;
        private readonly TextBox _status;
        private readonly ComboBox _band;
        private readonly CheckBox _transmit;
        private readonly ListBox _heard, _heardMe;
        private readonly Label _heardLabel, _heardMeLabel;
        private readonly TextBox _heardMeStatus;
        private readonly FrequencyBox _freq;
        private bool _leaving, _updatingBand, _updatingTx;
        // Arrowing through the band list must not retune on every press: the radio moves once
        // the choice has rested for a second.
        private readonly Timer _bandSettle = new Timer { Interval = 1000 };
        // The band the operator chose, until the radio is there (or 15 seconds pass): the
        // status refresh must not put the list back on the old band meanwhile.
        private int? _chosenBand;
        private DateTime _chosenAt;

        public WsprWindow(WsjtxClient client)
        {
            _client = client;
            Text = WsjtxClient.WindowTitle(client.pgmName, "WSPR");
            AccessibleName = Text;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(620, 520);
            MinimumSize = new Size(480, 400);
            KeyPreview = true;
            // While WSPR runs this is the operating window, with the taskbar button; the main window hides.
            ProtocolWindowKeys.StandInForMain(this, client);
            Font = new Font("Microsoft Sans Serif", 9F);
            int tab = 0, y = 8;

            _status = new TextBox
            {
                ReadOnly = true, Multiline = true, TabIndex = tab++, Location = new Point(8, y), Size = new Size(600, 36),
                AccessibleName = "WSPR status", BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            Controls.Add(_status);
            StatusLine = new ProtocolStatusLine(_status, () => _client.WsprStatusText());
            y += 42;

            Controls.Add(new Label { Text = "Band:", AutoSize = true, Location = new Point(8, y + 3), TabIndex = tab++ });
            _band = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(70, y), Width = 120, TabIndex = tab++,
                AccessibleName = "Band",
            };
            foreach (int i in WsprBandPlan.BandIndexes())
                _band.Items.Add(new BandItem(i, $"{WsjtxClient.BandMeters[i]}m"));
            _band.SelectedIndexChanged += (s, e) => { if (!_updatingBand) { _bandSettle.Stop(); _bandSettle.Start(); } };
            _bandSettle.Tick += Band_Changed;
            Controls.Add(_band);

            Controls.Add(new Label { Text = "Frequency, MHz:", AutoSize = true, Location = new Point(205, y + 3), TabIndex = tab++ });
            var freqBox = new TextBox { Location = new Point(310, y), Width = 100, TabIndex = tab++, AccessibleName = "Frequency, MHz" };
            Controls.Add(freqBox);
            _freq = new FrequencyBox(freqBox, () => _client.WsprDialHz, () => _client.WsprFreqStepHz(), hz => _client.WsprGoToHz(hz),
                t => _client.Notify?.Publish(new ChatTextEvent(t, "WSPR")));

            _transmit = new CheckBox
            {
                Text = "Transmit beacon", AutoSize = true, Location = new Point(430, y + 2), TabIndex = tab++,
                AccessibleName = "Transmit beacon",
                AccessibleDescription = "Sends your WSPR beacon on part of the periods, as set on the WSPR page in Options.",
            };
            _transmit.CheckedChanged += Transmit_Changed;
            Controls.Add(_transmit);
            y += 34;

            _heardLabel = new Label { Text = "Heard:", AutoSize = true, Location = new Point(8, y), TabIndex = tab++ };
            Controls.Add(_heardLabel);
            y += 20;
            _heard = new ListBox
            {
                Location = new Point(8, y), Size = new Size(600, 170), TabIndex = tab++, IntegralHeight = false,
                AccessibleName = "Heard", HorizontalScrollbar = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            Controls.Add(_heard);
            y += 176;

            _heardMeLabel = new Label { Text = "Heard me, last hour, from wspr.live:", AutoSize = true, Location = new Point(8, y), TabIndex = tab++ };
            Controls.Add(_heardMeLabel);
            y += 20;
            _heardMeStatus = new TextBox
            {
                ReadOnly = true, TabIndex = tab++, Location = new Point(8, y), Width = 480, AccessibleName = "Heard me status",
                BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
            };
            Controls.Add(_heardMeStatus);
            var check = new Button { Text = "Check now", Location = new Point(500, y - 3), Width = 108, TabIndex = tab++, AccessibleName = "Check heard me now" };
            check.Click += (s, e) => _client.RefreshWsprHeardMe();
            Controls.Add(check);
            y += 26;
            _heardMe = new ListBox
            {
                Location = new Point(8, y), Size = new Size(600, 150), TabIndex = tab++, IntegralHeight = false,
                AccessibleName = "Heard me", HorizontalScrollbar = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            };
            Controls.Add(_heardMe);

            var close = new Button
            {
                Text = "Close", Width = 90, TabIndex = tab++, AccessibleName = "Close, back to FT",
                Location = new Point(518, ClientSize.Height - 34), Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            };
            close.Click += (s, e) => Close();
            Controls.Add(close);
            _heardMe.Height = close.Top - 8 - _heardMe.Top;
            _keyTargets = new (HotkeyAction, Control, string)[]
            {
                (HotkeyAction.NavStatus, _status, "WSPR status"),
                (HotkeyAction.WsprFocusBand, _band, "Band"),
                (HotkeyAction.WsprFocusFrequency, freqBox, "Frequency, MHz"),
                (HotkeyAction.WsprFocusBeacon, _transmit, "Transmit beacon"),
                (HotkeyAction.WsprFocusHeard, _heard, "Heard"),
                (HotkeyAction.WsprFocusHeardMe, _heardMe, "Heard me"),
                (HotkeyAction.WsprCheckNow, check, "Check heard me now"),
                (HotkeyAction.WsprClose, close, "Close, back to FT"),
            };
            ApplyKeyNames();
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }

        private (HotkeyAction Action, Control Target, string Name)[] _keyTargets;
        private string _heardName = "Heard";

        // Each control's name with its key after it when Prompts is on (Options > Hotkeys keys).
        internal void ApplyKeyNames()
        {
            if (_keyTargets == null || _client.ctrl == null) return;
            foreach (var t in _keyTargets)
                t.Target.AccessibleName = _client.ctrl.ProtocolKeyName(t.Target == _heard ? _heardName : t.Name, t.Action);
        }

        internal string FocusedListCall() => ProtocolWindowKeys.FocusedListCall(ActiveControl);

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Escape in a changed Frequency box puts it back; otherwise it closes the window.
            if (keyData == Keys.Escape) { if (!_freq.Restore()) Close(); return true; }
            if (ProtocolWindowKeys.Handle(_client.ctrl, _keyTargets, keyData)) return true;
            if (ProtocolWindowKeys.CopyCall(ActiveControl, keyData)) return true;
            // WSPR band keys (Options > WSPR): the same as picking the band.
            int b = ProtocolBandKeys.BandFor(keyData, WsprBandPlan.BandIndexes(), ProtocolBandKeys.WsprKey, k => _client.ctrl?.SettingsIni?.Read(k));
            if (b >= 0) { _client.WsprSelectBand(b); return true; }
            if (_client.ctrl != null && _client.ctrl.HandleProtocolWindowKey(ref msg, keyData, this)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _bandSettle.Stop();
            _bandSettle.Dispose();
            base.OnFormClosed(e);
            if (!_leaving) _client.WsprWindowClosedByUser();
        }

        // The mode changed elsewhere (Alt+M, the protocol menu): close without switching again.
        internal void CloseWithoutLeaving()
        {
            _leaving = true;
            Close();
        }

        internal void RefreshAll()
        {
            RefreshStatus();
            RefreshHeard();
            RefreshHeardMe();
        }

        public ProtocolStatusLine StatusLine { get; }

        internal void RefreshStatus()
        {
            if (IsDisposed) return;
            StatusLine.Refresh();
            _freq.Refresh();
            _updatingTx = true;
            if (_transmit.Checked != _client.WsprTxOn) _transmit.Checked = _client.WsprTxOn;
            _updatingTx = false;
            // The band list follows the radio only while the operator is not using it: not while
            // it has focus, not while a choice is settling, not while a chosen band is on its way.
            int? idx = _client.CurrentBandIndex;
            if (_chosenBand.HasValue && (idx == _chosenBand || DateTime.UtcNow - _chosenAt > TimeSpan.FromSeconds(15)))
                _chosenBand = null;
            if (_band.Focused || _bandSettle.Enabled || _chosenBand.HasValue) return;
            _updatingBand = true;
            for (int i = 0; i < _band.Items.Count; i++)
                if (((BandItem)_band.Items[i]).Index == idx && _band.SelectedIndex != i) { _band.SelectedIndex = i; break; }
            _updatingBand = false;
        }

        // Keeps the selected row on the same station while rows are added above it.
        internal void RefreshHeard()
        {
            if (IsDisposed) return;
            var rows = _client.WsprHeard.Newest().Select(s => WsjtxClient.SpaceCallsAndGrids(WsprHeardList.RowText(s, _client.myGrid), _client.ctrl?.spaceCallsignsAndGrids ?? true)).ToList();
            FillKeepingPlace(_heard, rows);
            _heardLabel.Text = rows.Count == 0 ? "Heard: none yet" : $"Heard: {rows.Count}";
            _heardName = rows.Count == 0 ? "Heard, none yet" : "Heard";
            _heard.AccessibleName = _client.ctrl?.ProtocolKeyName(_heardName, HotkeyAction.WsprFocusHeard) ?? _heardName;
            RefreshStatus();
        }

        internal void RefreshHeardMe()
        {
            if (IsDisposed) return;
            if (_heardMeStatus.Text != _client.WsprHeardMeStatus) _heardMeStatus.Text = _client.WsprHeardMeStatus;
            FillKeepingPlace(_heardMe, _client.WsprHeardMeRows.Select(r => WsjtxClient.SpaceCallsAndGrids(r, _client.ctrl?.spaceCallsignsAndGrids ?? true)).ToList());
        }

        private static void FillKeepingPlace(ListBox box, System.Collections.Generic.List<string> rows)
        {
            if (box.Items.Cast<string>().SequenceEqual(rows)) return;
            string selected = box.SelectedItem as string;
            string key = selected?.Split(',')[0];
            box.BeginUpdate();
            box.Items.Clear();
            foreach (var r in rows) box.Items.Add(r);
            int keep = key == null ? -1 : rows.FindIndex(r => r.Split(',')[0] == key);
            if (keep >= 0) box.SelectedIndex = keep;
            else if (rows.Count > 0 && box.Focused) box.SelectedIndex = 0;
            box.EndUpdate();
        }

        private void Band_Changed(object sender, EventArgs e)
        {
            _bandSettle.Stop();
            if (!(_band.SelectedItem is BandItem item)) return;
            if (item.Index == _client.CurrentBandIndex) return;
            _chosenBand = item.Index;
            _chosenAt = DateTime.UtcNow;
            _client.WsprSelectBand(item.Index);
        }

        private void Transmit_Changed(object sender, EventArgs e)
        {
            if (_updatingTx) return;
            string problem = _client.SetWsprTransmit(_transmit.Checked);
            if (problem != null)
            {
                _updatingTx = true;
                _transmit.Checked = false;
                _updatingTx = false;
                MessageBox.Show(this, problem, "WSPR", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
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
