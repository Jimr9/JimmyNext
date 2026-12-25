using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // JS8 watch words or groups, one per line (Jim, 2026-12-24). Saved as the same setting as the
    // Options box (spaces between), so the two always agree. Enter starts a new line; Tab reaches
    // OK; Escape cancels.
    internal sealed class Js8WordListDlg : Form
    {
        private readonly TextBox _box;

        // The entries typed, one per line, upper-cased, no repeats, joined by spaces.
        internal string Value => string.Join(" ", Js8.Words(_box.Text.Replace("\r", " ").Replace("\n", " ")));

        internal Js8WordListDlg(string title, string prompt, string saved)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(360, 250);
            var label = new Label { Text = prompt, Location = new Point(12, 12), AutoSize = true };
            _box = new TextBox
            {
                Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
                Location = new Point(12, 36), Size = new Size(336, 160), AccessibleName = title + ", one per line",
                Text = string.Join(Environment.NewLine, Js8.Words(saved)),
            };
            var ok = new Button { Text = "OK", Location = new Point(184, 210), Size = new Size(80, 28), DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Location = new Point(268, 210), Size = new Size(80, 28), DialogResult = DialogResult.Cancel };
            Controls.AddRange(new Control[] { label, _box, ok, cancel });
            CancelButton = cancel;
            _box.TabIndex = 0; ok.TabIndex = 1; cancel.TabIndex = 2;
            Shown += (s, e) => { _box.Focus(); _box.SelectionStart = _box.Text.Length; };
        }
    }
}
