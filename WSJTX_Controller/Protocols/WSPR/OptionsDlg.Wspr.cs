using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Options > WSPR (2026-12-22), right after FT Frequencies: how often the beacon sends and the
    // power it reports. The WSPR window (Alt+Shift+M, WSPR) has the band and Transmit. Saved per
    // profile; the engine gets them at once when WSPR is running.
    public partial class OptionsDlg
    {
        private NumericUpDown _wsprPercent, _wsprPower, _wsprFreqStep;
        private readonly Dictionary<int, HotkeyCaptureBox> _wsprBandKeyBoxes = new Dictionary<int, HotkeyCaptureBox>();
        private readonly Dictionary<int, Keys> _wsprBandKeyEdits = new Dictionary<int, Keys>();

        private Keys WsprBandKeyValue(int band) =>
            _wsprBandKeyEdits.TryGetValue(band, out var k) ? k : ProtocolBandKeys.Read(x => ctrl.SettingsIni?.Read(x), ProtocolBandKeys.WsprKey(band));

        private void WsprBandKey_Captured(int band, Keys keys)
        {
            if (keys == Keys.Delete || keys == Keys.Back) keys = Keys.None;
            var others = new List<(string, Keys)>();
            foreach (int i in WsprBandPlan.BandIndexes())
                if (i != band) others.Add(($"WSPR {WsjtxClient.BandMeters[i]}m", WsprBandKeyValue(i)));
            string problem = ProtocolBandKeys.Problem(keys, HotkeyWindow.Wspr, PendingHotkey, others);
            if (problem != null)
            {
                MessageBox.Show(problem, ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _wsprBandKeyBoxes[band].SetValue(WsprBandKeyValue(band));
                return;
            }
            _wsprBandKeyEdits[band] = keys;
            _wsprBandKeyBoxes[band].SetValue(keys);
        }

        private void AddWsprCategory(List<Control> panels)
        {
            if (InSetupMode) return;
            var p = new Panel { AccessibleName = "WSPR", AutoScroll = true, Dock = DockStyle.Fill, Name = "wsprPanel" };
            var font = SupportFont;
            int tab = 0, y = 8;

            p.Controls.Add(new TextBox
            {
                ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control, TabStop = true, TabIndex = tab++,
                AccessibleName = "About WSPR", Font = font, Location = new Point(8, y), Size = new Size(560, 60),
                Text = "WSPR sends and hears small beacon signals, every 2 minutes, to show who hears you and where. " +
                       "Open it with the protocol menu, Alt+Shift+M. The beacon only sends when Transmit beacon is ticked in the WSPR window. " +
                       "Your power is published with every report, so it must be what you really send.",
            });
            y += 68;

            p.Controls.Add(new Label { Text = "Transmit on this percent of periods:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            string savedPct = ctrl.SettingsIni?.Read(WsjtxClient.WsprPercentKey);
            if (string.IsNullOrWhiteSpace(savedPct) || !int.TryParse(savedPct, out int pct) || pct < 0 || pct > 100)
                pct = WsjtxClient.DefaultWsprTxPercent;   // never saved yet: 20, as the window would use
            _wsprPercent = new NumericUpDown
            {
                Minimum = 0, Maximum = 100, Value = pct, Location = new Point(300, y), Width = 70, TabIndex = tab++, Font = font,
                AccessibleName = "Transmit percent",
                AccessibleDescription = "20 is usual. 0 means listen only.",
            };
            p.Controls.Add(_wsprPercent);
            y += 32;

            p.Controls.Add(new Label { Text = "Beacon power in dBm:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            int.TryParse(ctrl.SettingsIni?.Read(WsjtxClient.WsprPowerKey), out int dbm);
            if (dbm < 0 || dbm > 60) dbm = 0;
            _wsprPower = new NumericUpDown
            {
                Minimum = 0, Maximum = 60, Value = dbm, Location = new Point(300, y), Width = 70, TabIndex = tab++, Font = font,
                AccessibleName = "Beacon power, dBm",
                AccessibleDescription = "0 means not set, and the beacon will not send. 23 is 200 milliwatts, 30 is 1 watt, 37 is 5 watts, 40 is 10 watts.",
            };
            p.Controls.Add(_wsprPower);
            y += 30;

            p.Controls.Add(new TextBox
            {
                ReadOnly = true, Multiline = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control, TabStop = false, Font = font,
                Location = new Point(8, y), Size = new Size(560, 34),
                Text = "0 means not set. 23 dBm is 200 mW, 30 is 1 W, 37 is 5 W, 40 is 10 W.",
            });
            y += 40;

            p.Controls.Add(new Label { Text = "Frequency box step, Hz:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
            _wsprFreqStep = new NumericUpDown
            {
                Minimum = 1, Maximum = 10000, Value = ChatModes.Int(k => ctrl.SettingsIni?.Read(k), WsjtxClient.WsprFreqStepKey, 1, 10000, 10),
                Location = new Point(300, y), Width = 70, TabIndex = tab++, Font = font,
                AccessibleName = "Frequency box step, Hz",
                AccessibleDescription = "How far Up and Down move the frequency in the WSPR window's Frequency box.",
            };
            p.Controls.Add(_wsprFreqStep);
            y += 36;

            // A hotkey on each band: press it in the WSPR window to go there (Jim, 2026-12-24).
            p.Controls.Add(new Label { Text = "Band hotkeys, in the WSPR window. Delete clears one.", Location = new Point(8, y), AutoSize = true, Font = font });
            y += 26;
            foreach (int i in WsprBandPlan.BandIndexes())
            {
                string band = $"{WsjtxClient.BandMeters[i]}m";
                p.Controls.Add(new Label { Text = band + " hotkey:", Location = new Point(8, y + 3), AutoSize = true, Font = font });
                var box = new HotkeyCaptureBox { Location = new Point(300, y), Width = 150, TabIndex = tab++, Font = font, AccessibleName = $"WSPR {band} hotkey" };
                box.SetValue(WsprBandKeyValue(i));
                int bandIdx = i;
                box.KeyCaptured += (s, e) => WsprBandKey_Captured(bandIdx, e.Keys);
                _wsprBandKeyBoxes[i] = box;
                p.Controls.Add(box);
                y += 28;
            }

            // Right after FT Frequencies, in both the page list and the panels.
            int at = panels.IndexOf(frequenciesPanel) + 1;
            if (at <= 0 || at > panels.Count) at = panels.Count;
            panels.Insert(at, p);
            _categoryListBox.Items.Insert(at, "WSPR");
        }

        private void SaveWspr()
        {
            if (_wsprPercent == null || ctrl.SettingsIni == null) return;
            ctrl.SettingsIni.Write(WsjtxClient.WsprPercentKey, ((int)_wsprPercent.Value).ToString());
            ctrl.SettingsIni.Write(WsjtxClient.WsprPowerKey, ((int)_wsprPower.Value).ToString());
            ctrl.SettingsIni.Write(WsjtxClient.WsprFreqStepKey, ((int)_wsprFreqStep.Value).ToString());
            foreach (var kv in _wsprBandKeyEdits)
                ctrl.SettingsIni.Write(ProtocolBandKeys.WsprKey(kv.Key), kv.Value == Keys.None ? "" : ((int)kv.Value).ToString());
            _wsprBandKeyEdits.Clear();
            ctrl.wsjtxClient?.ApplyWsprSettings();
        }
    }
}
