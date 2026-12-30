using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The JS8 inbox (2026-12-24), Nexus's: messages held for me and for others, newest first.
    // Enter marks one read; Delete removes it. Store a message leaves one for a station who is
    // not on, handed over when it asks (QUERY MSGS). Escape closes.
    internal sealed class Js8InboxDlg : Form
    {
        private readonly WsjtxClient _client;
        private readonly ListBox _list;
        private readonly TextBox _to, _text;
        private readonly Timer _refresh = new Timer { Interval = 1000 };
        private int _shownRevision = -1;

        public Js8InboxDlg(WsjtxClient client)
        {
            _client = client;
            Text = "JS8 inbox";
            AccessibleName = "JS8 inbox";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, 400);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft Sans Serif", 9F);
            KeyPreview = true;
            int tab = 0;
            Controls.Add(new Label { Text = "Messages, newest first:", AutoSize = true, Location = new Point(8, 8), TabIndex = tab++ });
            _list = new ListBox
            {
                Location = new Point(8, 28), Size = new Size(624, 200), TabIndex = tab++, IntegralHeight = false, HorizontalScrollbar = true,
                AccessibleName = "Messages", AccessibleDescription = "Enter marks a message read. Delete removes it.",
            };
            _list.KeyDown += List_KeyDown;
            MouseRows.DoubleClickDoes(_list, MarkRead);
            Controls.Add(_list);
            var read = new Button { Text = "Mark read", AccessibleName = "Mark read", Location = new Point(8, 234), Width = 100, TabIndex = tab++ };
            read.Click += (s, e) => MarkRead();
            Controls.Add(read);
            var del = new Button { Text = "Delete", AccessibleName = "Delete", Location = new Point(116, 234), Width = 100, TabIndex = tab++ };
            del.Click += (s, e) => DeleteSelected();
            Controls.Add(del);

            Controls.Add(new Label { Text = "Store a message for a station who is not on:", AutoSize = true, Location = new Point(8, 276), TabIndex = tab++ });
            Controls.Add(new Label { Text = "To call:", AutoSize = true, Location = new Point(8, 303), TabIndex = tab++ });
            _to = new TextBox { Location = new Point(90, 300), Width = 120, TabIndex = tab++, AccessibleName = "To call", CharacterCasing = CharacterCasing.Upper };
            Controls.Add(_to);
            Controls.Add(new Label { Text = "Message:", AutoSize = true, Location = new Point(8, 333), TabIndex = tab++ });
            _text = new TextBox { Location = new Point(90, 330), Width = 430, TabIndex = tab++, AccessibleName = "Message to store", CharacterCasing = CharacterCasing.Upper };
            Controls.Add(_text);
            var store = new Button { Text = "Store", AccessibleName = "Store message", Location = new Point(530, 328), Width = 100, TabIndex = tab++ };
            store.Click += (s, e) => Store();
            Controls.Add(store);
            var close = new Button { Text = "Close", AccessibleName = "Close", Location = new Point(530, 366), Width = 100, TabIndex = tab++, DialogResult = DialogResult.Cancel };
            Controls.Add(close);
            CancelButton = close;
            _refresh.Tick += (s, e) => Fill();
            Fill();
            _refresh.Start();
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _refresh.Stop();
            _refresh.Dispose();
            base.OnFormClosed(e);
        }

        private void Fill()
        {
            if (_shownRevision == _client.Js8InboxRevision) return;
            _shownRevision = _client.Js8InboxRevision;
            long? keep = (_list.SelectedItem as WsjtxClient.Js8InboxItem)?.Id;
            var items = _client.Js8Inbox.OrderByDescending(x => x.AtUtc).ToList();
            _list.BeginUpdate();
            _list.Items.Clear();
            if (items.Count == 0) _list.Items.Add("No messages.");
            foreach (var it in items) _list.Items.Add(it);
            if (keep.HasValue)
            {
                int i = items.FindIndex(x => x.Id == keep.Value);
                if (i >= 0) _list.SelectedIndex = i;
            }
            _list.EndUpdate();
        }

        private void List_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None) { e.SuppressKeyPress = true; MarkRead(); }
            else if (e.KeyCode == Keys.Delete && e.Modifiers == Keys.None) { e.SuppressKeyPress = true; DeleteSelected(); }
        }

        private void MarkRead()
        {
            if (_list.SelectedItem is WsjtxClient.Js8InboxItem it) _client.Js8InboxRead(it.Id);
        }

        private void DeleteSelected()
        {
            if (_list.SelectedItem is WsjtxClient.Js8InboxItem it) _client.Js8InboxDelete(it.Id);
        }

        private void Store()
        {
            string to = _to.Text.Trim(), text = _text.Text.Trim();
            if (to.Length == 0 || text.Length == 0)
            {
                MessageBox.Show(this, "Type the call it is for and the message.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _client.Js8Store(to, text);
            _text.Clear();
            _text.Focus();
        }
    }
}
