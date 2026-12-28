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

        // Whole lines (saved messages, 2026-12-25): each line one entry, kept as typed.
        private readonly bool _wholeLines;

        // The entries typed, one per line: words upper-cased, no repeats, joined by spaces; or
        // whole lines joined by | as saved messages are kept.
        internal string Value => _wholeLines
            ? string.Join("|", _box.Lines.Select(l => l.Replace("|", " ").Trim()).Where(l => l.Length > 0))
            : Js8.WordsFromLines(_box.Text);

        // words: the fill-in words a macro can use, for the box's right-click menu (null: none).
        internal Js8WordListDlg(string title, string prompt, string saved, bool wholeLines = false, (string Word, string Meaning)[] words = null)
        {
            _wholeLines = wholeLines;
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
                Text = wholeLines ? string.Join(Environment.NewLine, (saved ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0))
                    : Js8.LinesFromWords(saved),
            };
            var ok = new Button { Text = "OK", Location = new Point(184, 210), Size = new Size(80, 28), DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Location = new Point(268, 210), Size = new Size(80, 28), DialogResult = DialogResult.Cancel };
            Controls.AddRange(new Control[] { label, _box, ok, cancel });
            CancelButton = cancel;
            _box.TabIndex = 0; ok.TabIndex = 1; cancel.TabIndex = 2;
            Shown += (s, e) => { _box.Focus(); _box.SelectionStart = _box.Text.Length; };
            if (words != null) MacroWordsMenu.Attach(_box, words);
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }
    }
}
