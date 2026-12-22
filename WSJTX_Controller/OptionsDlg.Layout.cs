using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // 2026-12-21 (Jim): the Options layout shown to testers on December 19 ("Options suggested.txt"
    // in the testers' Options folder), made without waiting for their answers. Every setting keeps
    // its own control, saved value and code; only the page and group it sits in change. The pages
    // are still built as before (BuildGeneralTab and the rest); ApplyOptionsLayout then moves the
    // settings, right after ReparentControlsToDialog and before the page list is wired.
    //
    // Where things went:
    //   General keeps Check for updates, Check clock, Log diagnostic info.
    //   Receive / Auto Reply: a Call list group at the top (max calls, max age, move focus).
    //   Spotting Networks (new, after Spot Watch): PSK Reporter, Open Spotting Network, DX Cluster.
    //   Audio: the Decode Engine page renamed; its DX Cluster box went to Spotting Networks.
    //   Logbooks and Lookups, General: space weather and path prediction.
    //   Appearance: a How things are shown group (time zone, distance, spacing, U.S. state, on top).
    //   Station & Operator: a My station group (power, amplifier, antenna) before Open Contesting.
    //
    // Text size: a control already on a window when the shared look was applied (the Designer's
    // own and the main window's borrowed ones) is placed in pixels at the current size, as
    // ReparentTo does; every control built when Options loads is placed in pixels at 100 percent
    // and brought to size with its page. AppLook scales each control from wherever it stands.
    public partial class OptionsDlg
    {
        private Panel spottingNetworksPanel;

        // Built before the window's look was applied: placed at the current text size.
        private bool AlreadySized(Control c) =>
            c == udpOnTopCheckBox || c == udpDiagLogCheckBox || c == ctrl.showUsStateCheckBox;

        private void PlaceAt(Control c, Control parent, int x, int y, int tab)
        {
            c.Parent?.Controls.Remove(c);
            parent.Controls.Add(c);
            c.Location = AlreadySized(c) ? AppLook.Px(new Point(x, y)) : new Point(x, y);
            c.TabIndex = tab;
            c.Visible = true;
        }

        // A titled group of settings, one per row: a label with its field, or a field alone (a
        // checkbox, a button, a read-only line). The labels line up in one column.
        private GroupBox SettingsGroup(string title, int x, int y, int width, Font font,
            params (string Label, Control Field)[] rows)
        {
            var g = new GroupBox { Text = title, Location = new Point(x, y), Font = font, TabStop = false };
            int column = 10;
            foreach (var r in rows)
                if (r.Label != null) column = Math.Max(column, 10 + TextRenderer.MeasureText(r.Label, font).Width + 20);
            int top = 20, tab = 0;
            foreach (var (label, field) in rows)
            {
                int step = field is Button ? 30 : 26;
                if (label != null)
                {
                    g.Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(10, top + 3), Font = font, TabStop = false });
                    PlaceAt(field, g, column, top, tab++);
                    step = 28;
                }
                else PlaceAt(field, g, 10, top, tab++);
                top += step;
            }
            g.Size = new Size(width, top + 6);
            return g;
        }

        // Puts a group into a page at `top`: whatever sat at or below it moves down by the group's
        // height, and one place later in the Tab order from `tab` on.
        private static void InsertGroup(Control page, GroupBox g, int top, int tab, bool pageAlreadySized)
        {
            int shift = g.Height + 8;
            foreach (Control c in page.Controls)
            {
                int cTop = pageAlreadySized ? AppLook.At100(c.Location).Y : c.Top;
                if (cTop >= top) c.Top += pageAlreadySized ? AppLook.Px(shift) : shift;
                if (c.TabIndex >= tab) c.TabIndex++;
            }
            g.Top = top;
            g.TabIndex = tab;
            page.Controls.Add(g);
        }

        private static Control FindByName(Control root, string accessibleName) =>
            root.Controls.Cast<Control>().FirstOrDefault(c => c.AccessibleName == accessibleName);

        private static Label FindLabel(Control root, string text) =>
            root.Controls.OfType<Label>().FirstOrDefault(l => l.Text == text);

        private void ApplyOptionsLayout()
        {
            var font = new Font("Microsoft Sans Serif", 8.25F);

            // ── Receive / Auto Reply: Call list group at the top ──
            // The page's groups are the Designer's own; they are numbered here in their order so
            // the new group is first.
            var rcvGroups = new Control[] { rcvCallingGroupBox, rcvReplyingGroupBox, rcvDirectedCqGroupBox, rcvReplyBehaviorGroupBox, rcvBlockListGroupBox };
            for (int i = 0; i < rcvGroups.Length; i++) rcvGroups[i].TabIndex = i + 1;
            var callList = SettingsGroup("Call list", 5, 5, 650, font,
                ("Max calls shown in the list:", _maxQueuedCallsNumeric),
                ("Max call-queue age (periods):", _maxCallQueueAgeNumeric),
                (null, moveFocusToStatusCheckBox));
            InsertGroup(receiveReplyPanel, callList, 5, 0, pageAlreadySized: true);

            // ── Spotting Networks (new page) ──
            spottingNetworksPanel = new Panel { AccessibleName = "Spotting Networks", AutoScroll = true, Dock = DockStyle.Fill };
            var intro = new Label
            {
                Text = "Networks that share what you hear and how your calls go. Each is off unless you turn it on.",
                AutoSize = true, Location = new Point(10, 10), Font = font, TabStop = false,
            };
            spottingNetworksPanel.Controls.Add(intro);
            spottingNetworksPanel.AccessibleDescription = intro.Text;
            pskReporterCheckBox.Text = "Send the stations I hear to PSK Reporter";
            pskReporterCheckBox.AccessibleName = "Send the stations I hear to PSK Reporter";
            var psk = SettingsGroup("PSK Reporter", 5, 34, 650, font, (null, pskReporterCheckBox));
            psk.TabIndex = 0;
            spottingNetworksPanel.Controls.Add(psk);
            _antennaRotatableCheckBox.Text = "My beam is on a rotator";
            _antennaRotatableCheckBox.AccessibleName = "My beam is on a rotator";
            var osn = SettingsGroup("Open Spotting Network", 5, psk.Bottom + 8, 650, font,
                (null, _osnTakePartCheckBox),
                (null, _osnShowScoresCheckBox),
                ("Antenna type:", _antennaKindCombo),
                (null, _antennaRotatableCheckBox),
                ("Antenna gain (dBi):", _antennaGainUpDown),
                (null, _osnStatusBox),
                (null, _osnDeleteButton),
                (null, _osnFullTextButton),
                (null, _osnWaitingButton),
                (null, _osnStationBox));
            osn.TabIndex = 1;
            spottingNetworksPanel.Controls.Add(osn);
            _antennaKindCombo.AccessibleDescription = "Not chosen: worked out from your antenna on Station & Operator. Only sent to the Open Spotting Network.";
            _osnStationBox.AccessibleDescription = "From Station power and Antenna on Station & Operator, and the antenna settings above, sent while Share how my calls end is on.";
            var clusterLabel = FindLabel(decodeEnginePanel, "Additional human DX Cluster server (optional, host:port):");
            if (clusterLabel != null) { decodeEnginePanel.Controls.Remove(clusterLabel); clusterLabel.Dispose(); }
            var cluster = SettingsGroup("DX Cluster", 5, osn.Bottom + 8, 650, font,
                ("Additional human DX Cluster server (optional, host:port):", _dxClusterAddressTextBox));
            cluster.TabIndex = 2;
            spottingNetworksPanel.Controls.Add(cluster);

            // ── Audio: the Decode Engine page, by what is on it ──
            decodeEnginePanel.AccessibleName = "Audio";

            // ── Audio: the FT8/FT4 transmit tone level, from Radio (Jim, 2026-12-22) ──
            // It is the audio drive level, so it goes below the audio levels. The two meter
            // settings under it stay on Radio, closing the gap: they are about the radio's meter.
            // Both pages are built in Load, so these are 100% coordinates.
            int toneTop = _radioTxLevelGroupBox.Top, toneShift = _radioTxLevelGroupBox.Height + 8;
            radioPanel.Controls.Remove(_radioTxLevelGroupBox);
            foreach (Control c in radioPanel.Controls) if (c.Top > toneTop) c.Top -= toneShift;
            var audioControls = decodeEnginePanel.Controls.Cast<Control>().ToList();
            _radioTxLevelGroupBox.TabIndex = audioControls.Count == 0 ? 0 : audioControls.Max(c => c.TabIndex) + 1;
            _radioTxLevelGroupBox.Location = new Point(5, (audioControls.Count == 0 ? 0 : audioControls.Max(c => c.Bottom)) + 12);
            decodeEnginePanel.Controls.Add(_radioTxLevelGroupBox);

            // ── Logbooks and Lookups, General entry: two settings about saved and predicted data ──
            int gBottom = _svcGeneral.Controls.Cast<Control>().Max(c => c.Bottom);
            int gTab = _svcGeneral.Controls.Cast<Control>().Max(c => c.TabIndex) + 1;
            PlaceAt(_logSpaceWeatherCheckBox, _svcGeneral, 10, gBottom + 8, gTab);
            PlaceAt(_pathModelFullCheckBox, _svcGeneral, 10, gBottom + 32, gTab + 1);

            // ── Appearance: How things are shown group at the end ──
            int aBottom = appearancePanel.Controls.Cast<Control>().Max(c => c.Bottom);
            int aTab = appearancePanel.Controls.Cast<Control>().Max(c => c.TabIndex) + 1;
            var shown = SettingsGroup("How things are shown", 5, aBottom + 10, 650, font,
                (null, _displayInZoneCheckBox),
                ("Distance units:", _distanceUnitsCombo),
                (null, spaceCallsignsAndGridsCheckBox),
                (null, ctrl.showUsStateCheckBox),
                (null, udpOnTopCheckBox));
            shown.TabIndex = aTab;
            appearancePanel.Controls.Add(shown);

            // ── Station & Operator: My station group, logged with each contact, before Open Contesting ──
            var contesting = FindByName(stationOperatorPanel, "Open Contesting");
            int sTop = contesting?.Top ?? (stationOperatorPanel.Controls.Cast<Control>().Max(c => c.Bottom) + 10);
            int sTab = contesting?.TabIndex ?? (stationOperatorPanel.Controls.Cast<Control>().Max(c => c.TabIndex) + 1);
            var myStation = SettingsGroup("My station: logged with each contact", 5, sTop, 650, font,
                ("Station power (W):", _stationPowerUpDown),
                (null, _ampInlineCheckBox),
                ("Antenna:", _antennaTextBox));
            InsertGroup(stationOperatorPanel, myStation, sTop, sTab, pageAlreadySized: false);

            // ── General: only what is about the program itself ──
            foreach (var old in generalPanel.Controls.OfType<Label>().ToList()) { generalPanel.Controls.Remove(old); old.Dispose(); }
            PlaceAt(checkForUpdatesCheckBox, generalPanel, 10, 12, 0);
            PlaceAt(_clockCheckCheckBox, generalPanel, 10, 36, 1);
            PlaceAt(udpDiagLogCheckBox, generalPanel, 10, 60, 2);
        }
    }
}
