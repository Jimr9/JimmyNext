using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Logbook Center's bulk edit (operator, 2026-10-01): the same value into one field across all
    // the selected contacts. Only fields that are about MY station or my own remarks -- the ones
    // that really are the same for a run of contacts (power, rig, grid, my park, comment, notes).
    // Never the contact itself (call, time, band, mode, reports), the station worked or
    // confirmations: those differ contact to contact, and a wrong bulk value there would quietly
    // change awards or uploads. A checked field left blank is cleared. Two protected fields, behind
    // "Allow editing protected fields" as in the contact window (operator, 2026-12-21, G3VSH: 13
    // contacts held for LoTW, one at a time with JAWS): the TQSL location, and clearing my county.
    internal class BulkEditDlg : Form
    {
        // Change keys for the protected fields (Apply). The location's details and callsign ride
        // along so each contact gets exactly what TQSL says, and one for another callsign fails.
        internal const string TqslLocationKey = "tqslLocation", TqslDetailsKey = "tqslLocation.details",
            TqslCallKey = "tqslLocation.call", ClearMyCountyKey = "clearMyCounty";
        internal static readonly (string Field, string Label)[] Fields =
        {
            ("power",     "Power watts"),
            ("myRig",     "My rig"),
            ("myGrid",    "My grid"),
            ("myProgram", "My park program"),
            ("myRef",     "My park reference"),
            ("comment",   "Comment, shared"),
            ("notes",     "Notes, private"),
        };

        // "Mark not sent to" (operator, 2026-10-06): the next upload to each checked service sends
        // the selected contacts again (NexusLogbookService.MarkNotSent). Only "not sent" -- a wrong
        // "sent" mark is what kept 1,116 contacts from ever reaching LoTW.
        internal static readonly (string Service, string Label)[] NotSentServices =
        {
            ("lotw", "LoTW"), ("qrz", "QRZ"), ("eqsl", "eQSL"), ("clublog", "Club Log"), ("hrdlog", "HRDLog"),
        };

        // field -> new value (null = clear); only the fields the operator checked.
        internal Dictionary<string, string> Changes { get; private set; }

        // The services checked under "Mark not sent to" (NotSentServices' Service names).
        internal List<string> NotSent { get; private set; }
        private readonly List<(string Service, CheckBox Box)> _notSent = new List<(string, CheckBox)>();

        private readonly List<(string Field, CheckBox Box, Control Value)> _rows = new List<(string, CheckBox, Control)>();
        private readonly TextBox _status;
        private readonly CheckBox _allowProtected, _changeTqsl, _clearMyCounty;
        private readonly ComboBox _tqslList;
        private readonly TextBox _tqslReview;
        private Dictionary<string, TqslStationData.Location> _locations;

        public BulkEditDlg(int count)
        {
            Text = $"Edit {count} contacts";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(8) };
            Controls.Add(flow);
            int tab = 0;

            var intro = new TextBox
            {
                Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                Width = 460, Height = 110, TabIndex = tab++, AccessibleName = "About bulk edit",
                Text = $"Check each field to change on all {count} selected contacts and type its new value. " +
                       "A checked field left blank is cleared. Power, rig, grid and a POTA or SOTA park are one change " +
                       "that Clean Up, Undo a change takes back; for the other fields the logbook is backed up first. " +
                       "Field changes are not sent again to QRZ, Club Log or LoTW; to send contacts again, " +
                       "check the services under Mark not sent to.",
            };
            flow.Controls.Add(intro);

            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, TabIndex = tab++ };
            flow.Controls.Add(grid);
            foreach (var (field, label) in Fields)
            {
                var cb = new CheckBox { Text = "Change " + label.ToLowerInvariant(), AccessibleName = "Change " + label.ToLowerInvariant(), AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
                Control value;
                if (field == "myProgram")
                {
                    var combo = new ComboBox { Width = 200, AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDown };
                    combo.Items.AddRange(new object[] { "POTA", "SOTA", "WWFF" });
                    combo.TextChanged += (s, e) => { if (combo.Text.Length > 0) cb.Checked = true; };
                    value = combo;
                }
                else
                {
                    var tb = new TextBox { Width = field == "comment" || field == "notes" ? 260 : 200, AccessibleName = label };
                    tb.TextChanged += (s, e) => { if (tb.Text.Length > 0) cb.Checked = true; };   // typing a value means change it
                    value = tb;
                }
                cb.TabIndex = grid.Controls.Count;
                grid.Controls.Add(cb);
                value.TabIndex = grid.Controls.Count;
                grid.Controls.Add(value);
                _rows.Add((field, cb, value));
            }

            var protGroup = new GroupBox { Text = "Protected fields", AccessibleName = "Protected fields", AutoSize = true, TabIndex = tab++ };
            var protFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Padding = new Padding(4, 18, 4, 4) };
            _allowProtected = new CheckBox { Text = "Allow editing protected fields", AccessibleName = "Allow editing protected fields", AutoSize = true, TabIndex = 0 };
            _changeTqsl = new CheckBox { Text = "Change TQSL location", AccessibleName = "Change TQSL location", AutoSize = true, TabIndex = 1 };
            _tqslList = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 440, AccessibleName = "TQSL location", TabIndex = 2 };
            _tqslReview = new TextBox
            {
                ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Width = 440, Height = 70,
                AccessibleName = "About this location", TabIndex = 3,
            };
            _clearMyCounty = new CheckBox
            {
                Text = "Clear my county", AccessibleName = "Clear my county", AutoSize = true, TabIndex = 4,
                AccessibleDescription = "TQSL takes my county only as a US county, so outside the US it makes LoTW refuse the contact.",
            };
            _allowProtected.CheckedChanged += (s, e) => { if (_allowProtected.Checked) LoadLocations(); };
            _tqslList.SelectedIndexChanged += (s, e) => ShowLocation();
            protFlow.Controls.AddRange(new Control[] { _allowProtected, _changeTqsl, _tqslList, _tqslReview, _clearMyCounty });
            protGroup.Controls.Add(protFlow);
            flow.Controls.Add(protGroup);

            var notSentGroup = new GroupBox
            {
                Text = "Mark not sent to (the next upload sends these contacts again)",
                AccessibleName = "Mark not sent to", AutoSize = true, TabIndex = tab++,
            };
            var notSentFlow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Dock = DockStyle.Fill, Padding = new Padding(4, 18, 4, 4) };
            foreach (var (service, label) in NotSentServices)
            {
                var cb = new CheckBox { Text = label, AccessibleName = "Mark not sent to " + label, AutoSize = true, TabIndex = notSentFlow.Controls.Count };
                notSentFlow.Controls.Add(cb);
                _notSent.Add((service, cb));
            }
            notSentGroup.Controls.Add(notSentFlow);
            flow.Controls.Add(notSentGroup);

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, TabIndex = tab++ };
            var apply = new Button { Text = "Apply...", AutoSize = true, AccessibleName = "Apply to the selected contacts" };
            apply.Click += Apply_Click;
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(apply);
            buttons.Controls.Add(cancel);
            flow.Controls.Add(buttons);
            CancelButton = cancel;

            _status = new TextBox
            {
                Width = 460, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                TabIndex = tab++, AccessibleName = "Status",
            };
            flow.Controls.Add(_status);
            Shown += (s, e) => _rows[0].Box.Focus();
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }

        // TQSL's station locations, read when protected fields are first allowed.
        private void LoadLocations()
        {
            if (_locations != null) return;
            _locations = (ContactEditDlg.TestLocations != null ? ContactEditDlg.TestLocations() : TqslStationData.Load(out string error))
                         ?? new Dictionary<string, TqslStationData.Location>();
            _tqslList.Items.Clear();
            foreach (string name in _locations.Values.Select(l => l.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                _tqslList.Items.Add(name);
            if (_tqslList.Items.Count > 0) _tqslList.SelectedIndex = 0;
            else _tqslReview.Text = "TQSL has no station locations on this computer. Create one in TQSL first.";
        }

        private TqslStationData.Location SelectedLocation() =>
            _locations != null && _tqslList.SelectedItem is string name && _locations.TryGetValue(name, out var loc) ? loc
            : _locations?.Values.FirstOrDefault(l => string.Equals(l.Name, _tqslList.SelectedItem as string, StringComparison.OrdinalIgnoreCase));

        private void ShowLocation()
        {
            var loc = SelectedLocation();
            if (loc == null) return;
            _tqslReview.Text = $"Location '{loc.Name}': {TqslStationData.Describe(loc)}. " +
                "Choosing it says these contacts were made from this location; a contact with another station callsign is not changed.";
        }

        private void Apply_Click(object sender, EventArgs e)
        {
            var changes = new Dictionary<string, string>();
            foreach (var (field, box, value) in _rows)
            {
                if (!box.Checked) continue;
                string v = value.Text.Trim();
                changes[field] = v.Length == 0 ? null : v;
            }
            if ((_changeTqsl.Checked || _clearMyCounty.Checked) && !_allowProtected.Checked)
            {
                _status.Text = "Check Allow editing protected fields first.";
                return;
            }
            if (_changeTqsl.Checked)
            {
                var loc = SelectedLocation();
                if (loc == null) { _status.Text = "Choose a TQSL location first."; return; }
                changes[TqslLocationKey] = loc.Name;
                changes[TqslDetailsKey] = loc.Fingerprint;
                changes[TqslCallKey] = loc.Call ?? "";
            }
            if (_clearMyCounty.Checked) changes[ClearMyCountyKey] = null;
            var notSent = _notSent.Where(x => x.Box.Checked).Select(x => x.Service).ToList();
            if (changes.Count == 0 && notSent.Count == 0) { _status.Text = "Check at least one field to change, or a service to mark not sent."; return; }
            string error = Validate(changes);
            if (error != null) { _status.Text = error; return; }
            Changes = changes;
            NotSent = notSent;
            DialogResult = DialogResult.OK;
            Close();
        }

        internal static string Validate(Dictionary<string, string> changes)
        {
            if (changes.TryGetValue("power", out string p) && p != null
                && !(double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) && w >= 0))
                return "Power is not a number of watts.";
            return null;
        }

        // "power watts and my rig"
        internal static string Describe(IEnumerable<string> fields)
        {
            var names = fields.Where(f => f != TqslDetailsKey && f != TqslCallKey)
                .Select(f => f == TqslLocationKey ? "TQSL location" : f == ClearMyCountyKey ? "my county (cleared)"
                           : Fields.First(x => x.Field == f).Label.ToLowerInvariant()).ToList();
            return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }

        // "LoTW and QRZ" -- the services checked under "Mark not sent to", by their labels.
        internal static string DescribeNotSent(IEnumerable<string> services)
        {
            var names = services.Select(s => NotSentServices.First(x => x.Service == s).Label).ToList();
            return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }

        // The changes Nexus's own bulk edit makes (2026-10-31, Nexus 1.21: one change, one Undo;
        // tempo_core cleanup::BULK_FIELDS): power, rig, grid, and a POTA or SOTA park set or
        // cleared with its program. Taken out of `changes`; what is left (comment, notes, another
        // program's park, a park reference without its program) stays Jimmy Next's own edit.
        internal static List<(string Field, string Value)> TakeNexusChanges(Dictionary<string, string> changes)
        {
            var nexus = new List<(string, string)>();
            void Move(string key, string field, Func<string, string> form)
            {
                if (!changes.TryGetValue(key, out string v)) return;
                nexus.Add((field, v == null ? null : form(v)));
                changes.Remove(key);
            }
            Move("power", "TX_PWR", v => v);
            Move("myRig", "MY_RIG", v => v);
            Move("myGrid", "MY_GRIDSQUARE", v => v.ToUpperInvariant());
            if (changes.TryGetValue("myProgram", out string program) && changes.ContainsKey("myRef"))
            {
                string field = string.Equals(program, "POTA", StringComparison.OrdinalIgnoreCase) ? "MY_POTA_REF"
                             : string.Equals(program, "SOTA", StringComparison.OrdinalIgnoreCase) ? "MY_SOTA_REF" : null;
                if (field != null)
                {
                    string r = changes["myRef"];
                    nexus.Add((field, r == null ? null : NormalizeParks(r)));
                    changes.Remove("myProgram");
                    changes.Remove("myRef");
                }
            }
            return nexus;
        }

        // "us-1234; US-5678" -> "US-1234,US-5678", as an activation stamps a two-fer.
        private static string NormalizeParks(string text) =>
            string.Join(",", text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim().ToUpperInvariant()));

        // Puts the changes into one contact; true when anything actually changed. Touches only the
        // fields above -- everything else the contact holds is left exactly as it was.
        internal static bool Apply(NexusQso q, Dictionary<string, string> changes)
        {
            bool changed = false;
            void Set(string current, string value, Action<string> assign)
            {
                if (string.Equals(current ?? "", value ?? "", StringComparison.Ordinal)) return;
                assign(value);
                changed = true;
            }
            q.Ota = q.Ota ?? new NexusOta();
            foreach (var kv in changes)
            {
                string v = kv.Value;
                switch (kv.Key)
                {
                    case "power":
                        double? watts = v == null ? (double?)null : double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture);
                        if (q.TxPower != watts) { q.TxPower = watts; changed = true; }
                        break;
                    case "myRig":     Set(q.MyRig, v, x => q.MyRig = x); break;
                    case "myGrid":    Set(q.MyGrid, v?.ToUpperInvariant(), x => q.MyGrid = x); break;
                    case "myProgram": Set(q.Ota.MyProgram, v?.ToUpperInvariant(), x => q.Ota.MyProgram = x); break;
                    case "myRef":     Set(q.Ota.MyRef, v?.ToUpperInvariant(), x => q.Ota.MyRef = x); break;
                    case "comment":   Set(q.Comment, v, x => q.Comment = x); break;
                    case "notes":     Set(q.Notes, v, x => q.Notes = x); break;
                    case ClearMyCountyKey:
                        Set(q.ExtraValue("MY_CNTY"), null, x => ContactEditDlg.SetExtra(q, "MY_CNTY", null));
                        break;
                    case TqslLocationKey:
                    {
                        // As the contact window's Choose TQSL Location: never a location for another
                        // callsign (the bulk save counts it failed and names it).
                        string locCall = changes.TryGetValue(TqslCallKey, out string lc) ? lc ?? "" : "";
                        string station = (q.StationCallsign ?? "").Trim();
                        if (locCall.Length > 0 && !string.Equals(locCall, station, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"{q.Call}: location '{v}' is for {locCall}, the contact's station callsign is {(station.Length == 0 ? "not set" : station)}");
                        string details = changes.TryGetValue(TqslDetailsKey, out string d) ? d : null;
                        Set(q.ExtraValue(ContactEditDlg.TqslLocationTag), v, x => ContactEditDlg.SetExtra(q, ContactEditDlg.TqslLocationTag, x));
                        Set(q.ExtraValue(ContactEditDlg.TqslDetailsTag), details, x => ContactEditDlg.SetExtra(q, ContactEditDlg.TqslDetailsTag, x));
                        break;
                    }
                }
            }
            return changed;
        }
    }
}
