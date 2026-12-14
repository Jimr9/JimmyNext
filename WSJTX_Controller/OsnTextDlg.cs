using System;
using System.Drawing;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The Open Spotting Network's read-only texts (2026-12-10, as Nexus 1.26.1 shows them): the
    // "What taking part sends" question, answered Yes or No with No the default (Enter and Escape
    // both answer No), and the plain "What is sent and kept" and "Waiting to be sent" views with
    // Close. Focus starts in the text, so a screen reader reads it line by line.
    internal class OsnTextDlg : Form
    {
        private readonly TextBox _text;

        private OsnTextDlg(string title, string intro, string body, bool askYesNo)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 440);
            MinimumSize = new Size(360, 240);

            var lbl = new Label
            {
                Text = intro,
                Location = new Point(12, 10),
                Size = new Size(536, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                Text = body,
                AccessibleName = title,
                Location = new Point(12, 48),
                Size = new Size(536, 340),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                TabIndex = 0,
            };
            Controls.Add(lbl);
            Controls.Add(_text);

            if (askYesNo)
            {
                var yes = new Button { Text = "&Yes", Size = new Size(90, 28), Location = new Point(362, 400), TabIndex = 1,
                                       DialogResult = DialogResult.Yes, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
                var no = new Button { Text = "&No", Size = new Size(90, 28), Location = new Point(458, 400), TabIndex = 2,
                                      DialogResult = DialogResult.No, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
                Controls.Add(yes);
                Controls.Add(no);
                AcceptButton = no;   // Enter while reading answers No: only Yes turns it on
                CancelButton = no;
            }
            else
            {
                var close = new Button { Text = "Close", Size = new Size(90, 28), Location = new Point(458, 400), TabIndex = 1,
                                         DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
                Controls.Add(close);
                AcceptButton = close;
                CancelButton = close;
            }
            AppLook.Attach(this);
            Shown += (s, e) => { _text.SelectionStart = 0; _text.SelectionLength = 0; _text.Focus(); };
        }

        // The question asked the first time either switch is turned on. True only for Yes.
        public static bool AskConsent(IWin32Window owner)
        {
            using var dlg = new OsnTextDlg("What taking part sends",
                "Read what the Open Spotting Network is sent, then choose Yes to turn it on, or No to leave it off.",
                OpenSpotting.FullText, askYesNo: true);
            return dlg.ShowDialog(owner) == DialogResult.Yes;
        }

        public static void ShowText(IWin32Window owner, string title, string intro, string body)
        {
            using var dlg = new OsnTextDlg(title, intro, body, askYesNo: false);
            dlg.ShowDialog(owner);
        }
    }
}
