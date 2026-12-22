using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Three-tab row field editor: "Stations Available" (the main call queue / TX1 / TX2
    // rows), "Raw Decodes", and "Spot Watch". Each tab is independent -- its own field
    // universe, its own checked/ordered list, its own Restore Default -- sharing only
    // the dialog's OK/Cancel. Replaces the old single-purpose CallWaitingRowOrderDlg.
    public partial class RowDisplayOrderDlg : Form
    {
        // ── Stations Available (call queue / TX1 / TX2) row fields ──────────────
        // The full field UNIVERSE: the ParseRowOrder whitelist and the "available to add"
        // list in this dialog. Never trimmed -- shrinking it would silently strip fields an
        // existing operator has already chosen.
        public static readonly string[] CallWaitingDefaultFields =
            { "callp", "pri", "tag", "cqType", "grid", "snr", "freq", "country", "distAz", "age", "oe", "descr", "rankStr", "score", "park" };

        // The DEFAULT ORDER (which fields are checked, and in what order) for a fresh install,
        // a missing INI key, and the "Restore Default" button. Must stay identical to
        // WsjtxClient.callWaitingRowOrderFields' own initializer and to the master defaults
        // file's callWaitingRowOrder -- RowOrderDefaultsSyncTests guards that.
        public static readonly string[] CallWaitingDefaultOrder =
            { "tag", "pri", "country", "callp", "snr", "distAz" };

        public static readonly Dictionary<string, string> CallWaitingFieldLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "callp", "Call Sign" }, { "pri", "Reply Status" }, { "tag", "Alert" }, { "grid", "Grid" },
            { "snr", "SNR" }, { "freq", "Audio Frequency" }, { "country", "Country" }, { "distAz", "Distance and Direction" },
            // "age" (2026-09-09): operating periods since the station was last heard --
            // "Now" / "1 period" / "N periods". Optional, unchecked by default, movable to any
            // row position. Distinct from the debug-only "oe" (raw decode timestamp), which is
            // relabelled here so the two are not both called "Age".
            { "age", "Age" }, { "oe", "Decode time" }, { "descr", "Reason" }, { "rankStr", "Rank" },
            // "cqType" (2026-10-04): the CQ the station is calling, as received -- "CQ DX",
            // "CQ POTA", "CQ" -- or nothing when it is not calling CQ. Optional, unchecked by default.
            { "cqType", "CQ type" },
            // "score" (2026-12-06): the Open Spotting Network's chance that a call to the station
            // ends in a contact, ", 34%". Listed only while Show scores is on; unchecked by default.
            { "score", "Contact chance" },
            // "park" (2026-12-19): the POTA park the station is spotted at on this band, ", park US-1234",
            // or nothing when not spotted. Unchecked by default.
            { "park", "Park" }
        };

        // ── Raw Decodes row fields ────────────────────────────────────────────────
        // Callsign first by default -- lets first-letter type-ahead jump in the Raw
        // Decodes list land on a callsign instead of always hitting the TX1:/TX2: side
        // label every row otherwise starts with.
        public static readonly string[] RawDecodeDefaultFields =
            { "callsign", "side", "tag", "message", "snr", "freq", "grid", "country", "distAz", "score", "park" };

        // Default order for fresh install / missing key / Restore Default -- see
        // CallWaitingDefaultOrder's comment. Matches WsjtxClient.rawDecodeRowOrderFields and
        // the master defaults file's rawDecodeRowOrder (RowOrderDefaultsSyncTests guards it).
        public static readonly string[] RawDecodeDefaultOrder =
            { "callsign", "side", "tag", "message", "snr", "grid", "country", "distAz" };

        public static readonly Dictionary<string, string> RawDecodeFieldLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "callsign", "Call Sign" }, { "side", "TX1/TX2" }, { "tag", "Alert" },
            { "message", "Raw Message" }, { "snr", "SNR" }, { "freq", "Audio Frequency" }, { "grid", "Grid" },
            { "country", "Country/State" }, { "distAz", "Distance and Direction" }, { "score", "Contact chance" },
            { "park", "Park" }
        };

        // ── Spot Watch row fields ─────────────────────────────────────────────────
        // Callsign first, matching the same first-letter-navigation rationale as
        // Raw Decodes.
        public static readonly string[] SpotWatchDefaultFields =
            { "callsign", "age", "band", "frequency", "mode", "evenOdd", "snr", "senderGrid", "country",
              "spottercall", "spottercountry", "spottergrid" };

        // The DEFAULT ORDER (which fields are checked, and in what order) for a fresh install, a
        // missing INI key, and the "Restore Default" button -- see CallWaitingDefaultOrder's own
        // comment. Fix, 2026-09-14: Spot Watch used to have no curated subset at all, so both
        // paths fell back to the full field universe above (all 12 fields, every one checked) --
        // "Restore Default" restored everything instead of a sane starting point. This subset
        // keeps the essential identifying/propagation fields; the spotter-detail fields
        // (spottercall/spottercountry/spottergrid) and evenOdd/senderGrid stay in the field
        // universe, available to add, just unchecked by default.
        public static readonly string[] SpotWatchDefaultOrder =
            { "callsign", "age", "band", "frequency", "mode", "snr", "country" };

        public static readonly Dictionary<string, string> SpotWatchFieldLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "callsign", "Call Sign" }, { "age", "Last Spotted" }, { "band", "Band" }, { "frequency", "Frequency" },
            { "mode", "Mode" }, { "evenOdd", "Even/Odd" }, { "snr", "SNR" }, { "senderGrid", "Grid" },
            { "country", "Country" }, { "spottercall", "Spotted By" },
            { "spottercountry", "Spotter Country/State" }, { "spottergrid", "Spotter Grid" }
        };

        // ── Auto-logged row fields (operator, 2026-12-21) ─────────────────────────
        // Default: the row as it always was (callsign, country or state, band, mode, park,
        // reports), Mode now on every row, FT8 included. Time, grid, frequency, distance and
        // direction, and the callbook name are there to add, unchecked.
        public static readonly string[] LoggedDefaultFields =
            { "callsign", "country", "band", "mode", "park", "reports", "time", "grid", "frequency", "distAz", "name" };

        public static readonly string[] LoggedDefaultOrder =
            { "callsign", "country", "band", "mode", "park", "reports" };

        public static readonly Dictionary<string, string> LoggedFieldLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "callsign", "Call Sign" }, { "country", "Country/State" }, { "band", "Band" }, { "mode", "Mode" },
            { "park", "Park" }, { "reports", "Reports (R received, S sent)" }, { "time", "Time (UTC)" },
            { "grid", "Grid" }, { "frequency", "Frequency" }, { "distAz", "Distance and Direction" }, { "name", "Name" }
        };

        public List<string> SelectedCallWaitingFields { get; private set; }
        public List<string> SelectedRawDecodeFields { get; private set; }
        public List<string> SelectedSpotWatchFields { get; private set; }

        // The whole order of each list, checked and unchecked, hidden fields included, so an
        // unchecked field keeps its place next time (OrderedListMigration.ArrangeChecked).
        public List<string> AllCallWaitingFields { get; private set; }
        public List<string> AllRawDecodeFields { get; private set; }
        public List<string> AllSpotWatchFields { get; private set; }
        public List<string> SelectedLoggedFields { get; private set; }
        public List<string> AllLoggedFields { get; private set; }

        private CheckedListBox loggedListBox;
        private Button loggedMoveUpButton, loggedMoveDownButton;

        private readonly bool _debug;

        public RowDisplayOrderDlg(List<string> currentCallWaitingOrder, List<string> currentRawDecodeOrder,
            List<string> currentSpotWatchOrder, bool debug,
            List<string> allCallWaitingOrder = null, List<string> allRawDecodeOrder = null, List<string> allSpotWatchOrder = null,
            List<string> currentLoggedOrder = null, List<string> allLoggedOrder = null)
        {
            _debug = debug;
            InitializeComponent();
            BuildLoggedTab();
            // 2026-12-21: a page list like Options instead of tabs.
            CategoryListNav.ReplaceTabs(tabControl);
            PopulateList(callWaitingListBox, CallWaitingDefaultFields, CallWaitingFieldLabels, currentCallWaitingOrder,
                callWaitingMoveUpButton, callWaitingMoveDownButton, allCallWaitingOrder);
            PopulateList(rawDecodeListBox, RawDecodeDefaultFields, RawDecodeFieldLabels, currentRawDecodeOrder,
                rawDecodeMoveUpButton, rawDecodeMoveDownButton, allRawDecodeOrder);
            PopulateList(spotWatchListBox, SpotWatchDefaultFields, SpotWatchFieldLabels, currentSpotWatchOrder,
                spotWatchMoveUpButton, spotWatchMoveDownButton, allSpotWatchOrder);
            PopulateList(loggedListBox, LoggedDefaultFields, LoggedFieldLabels, currentLoggedOrder ?? new List<string>(LoggedDefaultOrder),
                loggedMoveUpButton, loggedMoveDownButton, allLoggedOrder);
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }

        // The fourth tab, laid out exactly as the Spot Watch tab (RowDisplayOrderDlg.Designer.cs).
        private void BuildLoggedTab()
        {
            var page = new TabPage { Text = "Auto-logged Row", AccessibleName = "Auto-logged Row", UseVisualStyleBackColor = true };
            var label = new Label
            {
                AutoSize = false, Location = new Point(8, 8), Size = new Size(336, 40),
                Text = "Checked fields are shown; use Move Up/Move Down to change display order.",
            };
            loggedListBox = new CheckedListBox
            {
                FormattingEnabled = true, Location = new Point(8, 60), Size = new Size(336, 190), TabIndex = 0,
                CheckOnClick = true, AccessibleName = "Auto-logged Row Fields",
            };
            loggedMoveUpButton = new Button { Location = new Point(8, 256), Size = new Size(100, 28), TabIndex = 1, Text = "Move Up", UseVisualStyleBackColor = true, AccessibleName = "Move selected field up" };
            loggedMoveDownButton = new Button { Location = new Point(114, 256), Size = new Size(100, 28), TabIndex = 2, Text = "Move Down", UseVisualStyleBackColor = true, AccessibleName = "Move selected field down" };
            var restore = new Button { Location = new Point(220, 256), Size = new Size(124, 28), TabIndex = 3, Text = "Restore Default", UseVisualStyleBackColor = true, AccessibleName = "Restore default order for Auto-logged rows" };
            loggedListBox.SelectedIndexChanged += (s, e) => UpdateMoveButtons(loggedListBox, loggedMoveUpButton, loggedMoveDownButton);
            loggedMoveUpButton.Click += (s, e) =>
            {
                MoveSelectedItem(loggedListBox, -1);
                BeginInvoke((Action)(() => (loggedMoveUpButton.Enabled ? (Control)loggedMoveUpButton : loggedListBox).Focus()));
            };
            loggedMoveDownButton.Click += (s, e) =>
            {
                MoveSelectedItem(loggedListBox, 1);
                BeginInvoke((Action)(() => (loggedMoveDownButton.Enabled ? (Control)loggedMoveDownButton : loggedListBox).Focus()));
            };
            restore.Click += (s, e) => PopulateList(loggedListBox, LoggedDefaultFields, LoggedFieldLabels, new List<string>(LoggedDefaultOrder),
                loggedMoveUpButton, loggedMoveDownButton);
            page.Controls.AddRange(new Control[] { label, loggedListBox, loggedMoveUpButton, loggedMoveDownButton, restore });
            tabControl.Controls.Add(page);
        }

        private static void UpdateMoveButtons(CheckedListBox listBox, Button moveUpButton, Button moveDownButton)
        {
            int index = listBox.SelectedIndex;
            moveUpButton.Enabled = index > 0;
            moveDownButton.Enabled = index >= 0 && index < listBox.Items.Count - 1;
        }

        private void PopulateList(CheckedListBox listBox, string[] defaultFields,
            Dictionary<string, string> fieldLabels, List<string> currentOrder,
            Button moveUpButton, Button moveDownButton, List<string> allOrder = null)
        {
            var selectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (currentOrder != null)
                foreach (var field in currentOrder)
                    if (!string.IsNullOrWhiteSpace(field) && defaultFields.Contains(field.Trim(), StringComparer.OrdinalIgnoreCase))
                        selectedSet.Add(field.Trim());

            // Checked fields in their saved order, unchecked ones where they were left.
            var orderedFields = OrderedListMigration.ArrangeChecked(allOrder, currentOrder, defaultFields);

            // The order as it stands, hidden fields included, so OK can put a hidden field back
            // where it was (KeepHiddenFields).
            _savedOrder[listBox] = orderedFields.Where(f => selectedSet.Contains(f)).ToList();
            _savedAll[listBox] = orderedFields;

            listBox.Items.Clear();
            foreach (var field in orderedFields)
            {
                if (IsHidden(field)) continue;
                listBox.Items.Add(new FieldItem(field, fieldLabels), selectedSet.Contains(field));
            }

            if (listBox.Items.Count > 0) listBox.SelectedIndex = 0;
            UpdateMoveButtons(listBox, moveUpButton, moveDownButton);
        }

        private static void MoveSelectedItem(CheckedListBox listBox, int direction)
        {
            int index = listBox.SelectedIndex;
            if (index < 0) return;

            int targetIndex = index + direction;
            if (targetIndex < 0 || targetIndex >= listBox.Items.Count) return;

            object currentItem = listBox.Items[index];
            bool currentChecked = listBox.GetItemChecked(index);
            object targetItem = listBox.Items[targetIndex];
            bool targetChecked = listBox.GetItemChecked(targetIndex);

            listBox.Items[targetIndex] = currentItem;
            listBox.Items[index] = targetItem;
            listBox.SetItemChecked(targetIndex, currentChecked);
            listBox.SetItemChecked(index, targetChecked);
            listBox.SelectedIndex = targetIndex;
        }

        // The checked order each list was filled from, hidden fields included.
        private readonly Dictionary<CheckedListBox, List<string>> _savedOrder = new Dictionary<CheckedListBox, List<string>>();
        // The whole order each list was filled from, checked and unchecked, hidden fields included.
        private readonly Dictionary<CheckedListBox, List<string>> _savedAll = new Dictionary<CheckedListBox, List<string>>();

        // A field the dialog does not list right now: the debug-only fields while Debug is off, and
        // Contact chance while Open Spotting Network's Show scores is off. It stays in the saved
        // order, in its place, and is listed again when shown.
        private bool IsHidden(string field) =>
            (!_debug && (string.Equals(field, "descr", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(field, "oe", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(field, "rankStr", StringComparison.OrdinalIgnoreCase)))
            || (!OpenSpotting.ShowScores && string.Equals(field, OpenSpotting.RowField, StringComparison.OrdinalIgnoreCase));

        private List<string> CheckedFields(CheckedListBox listBox)
        {
            var result = new List<string>();
            for (int i = 0; i < listBox.Items.Count; i++)
                if (listBox.GetItemChecked(i))
                    result.Add(((FieldItem)listBox.Items[i]).Id);
            return _savedOrder.TryGetValue(listBox, out var saved) ? KeepHiddenFields(saved, result, IsHidden) : result;
        }

        // Every field in the list's order, checked or not, hidden fields put back in their place.
        private List<string> AllFields(CheckedListBox listBox)
        {
            var result = new List<string>();
            for (int i = 0; i < listBox.Items.Count; i++)
                result.Add(((FieldItem)listBox.Items[i]).Id);
            return _savedAll.TryGetValue(listBox, out var saved) ? KeepHiddenFields(saved, result, IsHidden) : result;
        }

        // Puts each hidden field of `savedOrder` back into `visibleChecked` (the fields the operator
        // left checked in the list), right after the nearest field before it in `savedOrder` that is
        // still there, or first when there is none. Visible fields keep the operator's new order.
        public static List<string> KeepHiddenFields(IList<string> savedOrder, IList<string> visibleChecked, Func<string, bool> isHidden)
        {
            var result = new List<string>(visibleChecked);
            for (int i = 0; i < savedOrder.Count; i++)
            {
                string field = savedOrder[i];
                if (!isHidden(field) || result.Contains(field, StringComparer.OrdinalIgnoreCase)) continue;
                int insertAt = 0;
                for (int j = i - 1; j >= 0; j--)
                {
                    int at = result.FindIndex(s => string.Equals(s, savedOrder[j], StringComparison.OrdinalIgnoreCase));
                    if (at >= 0) { insertAt = at + 1; break; }
                }
                result.Insert(insertAt, field);
            }
            return result;
        }

        // ── Stations Available tab handlers ──────────────────────────────────────
        private void CallWaitingMoveUpButton_Click(object sender, EventArgs e)
        {
            MoveSelectedItem(callWaitingListBox, -1);
            BeginInvoke((Action)(() => (callWaitingMoveUpButton.Enabled ? (Control)callWaitingMoveUpButton : callWaitingListBox).Focus()));
        }

        private void CallWaitingMoveDownButton_Click(object sender, EventArgs e)
        {
            MoveSelectedItem(callWaitingListBox, 1);
            BeginInvoke((Action)(() => (callWaitingMoveDownButton.Enabled ? (Control)callWaitingMoveDownButton : callWaitingListBox).Focus()));
        }

        private void CallWaitingRestoreDefaultButton_Click(object sender, EventArgs e)
        {
            // Restore to the approved DEFAULT ORDER (subset), not the full field universe --
            // the other fields stay listed/available-to-add, just unchecked.
            PopulateList(callWaitingListBox, CallWaitingDefaultFields, CallWaitingFieldLabels, new List<string>(CallWaitingDefaultOrder),
                callWaitingMoveUpButton, callWaitingMoveDownButton);
        }

        // ── Raw Decodes tab handlers ──────────────────────────────────────────────
        private void RawDecodeMoveUpButton_Click(object sender, EventArgs e)
        {
            MoveSelectedItem(rawDecodeListBox, -1);
            BeginInvoke((Action)(() => (rawDecodeMoveUpButton.Enabled ? (Control)rawDecodeMoveUpButton : rawDecodeListBox).Focus()));
        }

        private void RawDecodeMoveDownButton_Click(object sender, EventArgs e)
        {
            MoveSelectedItem(rawDecodeListBox, 1);
            BeginInvoke((Action)(() => (rawDecodeMoveDownButton.Enabled ? (Control)rawDecodeMoveDownButton : rawDecodeListBox).Focus()));
        }

        private void RawDecodeRestoreDefaultButton_Click(object sender, EventArgs e)
        {
            PopulateList(rawDecodeListBox, RawDecodeDefaultFields, RawDecodeFieldLabels, new List<string>(RawDecodeDefaultOrder),
                rawDecodeMoveUpButton, rawDecodeMoveDownButton);
        }

        // ── Spot Watch tab handlers ────────────────────────────────────────────────
        private void SpotWatchMoveUpButton_Click(object sender, EventArgs e)
        {
            MoveSelectedItem(spotWatchListBox, -1);
            BeginInvoke((Action)(() => (spotWatchMoveUpButton.Enabled ? (Control)spotWatchMoveUpButton : spotWatchListBox).Focus()));
        }

        private void SpotWatchMoveDownButton_Click(object sender, EventArgs e)
        {
            MoveSelectedItem(spotWatchListBox, 1);
            BeginInvoke((Action)(() => (spotWatchMoveDownButton.Enabled ? (Control)spotWatchMoveDownButton : spotWatchListBox).Focus()));
        }

        private void SpotWatchRestoreDefaultButton_Click(object sender, EventArgs e)
        {
            // Fix, 2026-09-14: restore to the curated DEFAULT ORDER (subset), not the full field
            // universe -- see SpotWatchDefaultOrder's own comment. Matches CallWaiting/RawDecode's
            // own Restore Default handlers above.
            PopulateList(spotWatchListBox, SpotWatchDefaultFields, SpotWatchFieldLabels, new List<string>(SpotWatchDefaultOrder),
                spotWatchMoveUpButton, spotWatchMoveDownButton);
        }

        private void OkButton_Click(object sender, EventArgs e)
        {
            var callWaitingFields = CheckedFields(callWaitingListBox);
            var rawDecodeFields = CheckedFields(rawDecodeListBox);
            var spotWatchFields = CheckedFields(spotWatchListBox);
            var loggedFields = CheckedFields(loggedListBox);

            if (callWaitingFields.Count == 0 || rawDecodeFields.Count == 0 || spotWatchFields.Count == 0 || loggedFields.Count == 0)
            {
                MessageBox.Show(this, "Select at least one field on each tab.", "Selection Required", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SelectedCallWaitingFields = callWaitingFields;
            SelectedRawDecodeFields = rawDecodeFields;
            SelectedSpotWatchFields = spotWatchFields;
            AllCallWaitingFields = AllFields(callWaitingListBox);
            AllRawDecodeFields = AllFields(rawDecodeListBox);
            AllSpotWatchFields = AllFields(spotWatchListBox);
            SelectedLoggedFields = loggedFields;
            AllLoggedFields = AllFields(loggedListBox);
            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        private void CallWaitingListBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateMoveButtons(callWaitingListBox, callWaitingMoveUpButton, callWaitingMoveDownButton);
        }

        private void RawDecodeListBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateMoveButtons(rawDecodeListBox, rawDecodeMoveUpButton, rawDecodeMoveDownButton);
        }

        private void SpotWatchListBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateMoveButtons(spotWatchListBox, spotWatchMoveUpButton, spotWatchMoveDownButton);
        }

        private class FieldItem
        {
            public string Id { get; }
            public string Label { get; }

            public FieldItem(string id, Dictionary<string, string> labels)
            {
                Id = id;
                Label = labels.TryGetValue(id, out var label) ? label : id;
            }

            public override string ToString() => Label;
        }
    }
}
