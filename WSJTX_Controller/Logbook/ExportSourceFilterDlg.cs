using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Lets the user choose which logging services' QSOs to include before an ADIF
    // export runs. The checkbox list is built from QsoRecord.KnownSources, so a new
    // logging service shows up here automatically once it's added to that one array --
    // no further UI changes needed.
    internal class ExportSourceFilterDlg : Form
    {
        private readonly CheckedListBox _listBox;
        private readonly ComboBox _kindBox;
        private readonly Button _okButton, _cancelButton;

        public List<string> SelectedSources { get; private set; }

        // The kind of file (2026-12-18), first in the window: Full, Standard or Spreadsheet.
        internal static readonly string[] KindNames =
        {
            "Full ADIF: everything, for backups and Jimmy Next",
            "Standard ADIF: for LoTW, QRZ, Club Log, other loggers",
            "Spreadsheet for Excel: for reading, not importing",
        };
        public NexusLogbookService.ExportKind Kind => (NexusLogbookService.ExportKind)Math.Max(0, _kindBox.SelectedIndex);

        public ExportSourceFilterDlg() : this(NexusLogbookService.ExportKind.Full) { }

        public ExportSourceFilterDlg(NexusLogbookService.ExportKind lastKind)
        {
            Text            = "Export";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox     = false;
            MinimizeBox     = false;
            ShowInTaskbar   = false;
            StartPosition   = FormStartPosition.CenterParent;
            ClientSize      = new Size(360, 280);

            Controls.Add(new Label { Text = "File type:", Location = new Point(12, 10), Size = new Size(336, 16) });
            _kindBox = new ComboBox
            {
                DropDownStyle  = ComboBoxStyle.DropDownList,
                Location       = new Point(12, 28),
                Size           = new Size(336, 23),
                TabIndex       = 0,
                AccessibleName = "File type",
            };
            _kindBox.Items.AddRange(KindNames);
            _kindBox.SelectedIndex = Math.Min(Math.Max((int)lastKind, 0), KindNames.Length - 1);
            Controls.Add(_kindBox);

            var lbl = new Label
            {
                Text     = "Include QSOs logged from:",
                Location = new Point(12, 60),
                Size     = new Size(336, 16),
            };
            Controls.Add(lbl);

            _listBox = new CheckedListBox
            {
                Location       = new Point(12, 80),
                Size           = new Size(336, 140),
                TabIndex       = 1,
                AccessibleName = "Logging services to include",
                CheckOnClick   = true,
            };
            foreach (var source in QsoRecord.KnownSources)
                _listBox.Items.Add(source, true);
            Controls.Add(_listBox);

            _okButton = new Button
            {
                Text     = "OK",
                Location = new Point(180, 232),
                Size     = new Size(80, 26),
                TabIndex = 2,
            };
            _okButton.Click += OkButton_Click;
            Controls.Add(_okButton);

            _cancelButton = new Button
            {
                Text         = "Cancel",
                Location     = new Point(268, 232),
                Size         = new Size(80, 26),
                TabIndex     = 3,
                DialogResult = DialogResult.Cancel,
            };
            Controls.Add(_cancelButton);

            AcceptButton = _okButton;
            CancelButton = _cancelButton;
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }

        private void OkButton_Click(object sender, EventArgs e)
        {
            var sources = new List<string>();
            for (int i = 0; i < _listBox.Items.Count; i++)
                if (_listBox.GetItemChecked(i))
                    sources.Add((string)_listBox.Items[i]);

            if (sources.Count == 0)
            {
                MessageBox.Show(this, "Select at least one logging service.", "Selection Required",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SelectedSources = sources;
            DialogResult = DialogResult.OK;
        }
    }
}
