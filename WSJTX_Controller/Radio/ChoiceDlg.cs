using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Pick one from a list, opened on the present one. Enter picks, Escape leaves things as they are.
    internal class ChoiceDlg : Form
    {
        private readonly ListBox _list;

        public int Picked => _list.SelectedIndex;

        public ChoiceDlg(string title, IEnumerable<string> choices, int current)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(300, 300);
            _list = new ListBox { Location = new Point(12, 12), Size = new Size(276, 236), IntegralHeight = false, AccessibleName = title };
            foreach (string c in choices) _list.Items.Add(c);
            if (_list.Items.Count > 0) _list.SelectedIndex = current >= 0 && current < _list.Items.Count ? current : 0;
            _list.DoubleClick += (s, e) => { if (_list.SelectedIndex >= 0) DialogResult = DialogResult.OK; };
            var ok = new Button { Text = "OK", Location = new Point(124, 262), Size = new Size(80, 26), DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Location = new Point(208, 262), Size = new Size(80, 26), DialogResult = DialogResult.Cancel };
            Controls.AddRange(new Control[] { _list, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            Shown += (s, e) => _list.Focus();
            AppLook.Attach(this);
        }
    }
}
