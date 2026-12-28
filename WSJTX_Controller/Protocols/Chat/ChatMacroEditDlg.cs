using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // A chat mode's eight macros, one set (2026-12-25, Jim): a name and a text for each, the
    // contest exchange that {EXCH} sends, and Restore defaults for Nexus's own texts. Tab moves
    // through the boxes; Enter is OK; Escape cancels.
    internal sealed class ChatMacroEditDlg : Form
    {
        private readonly TextBox[] _names = new TextBox[ChatMacros.Count];
        private readonly TextBox[] _texts = new TextBox[ChatMacros.Count];
        private readonly TextBox _exch;
        private readonly ChatMode _mode;
        private readonly int _set;

        internal List<ChatMacro> Macros =>
            Enumerable.Range(0, ChatMacros.Count).Select(i => new ChatMacro(_names[i].Text.Trim(), _texts[i].Text.Trim())).ToList();
        internal string Exchange => _exch.Text.Trim().ToUpperInvariant();

        internal ChatMacroEditDlg(ChatMode mode, int set, List<ChatMacro> macros, string exchange)
        {
            _mode = mode;
            _set = set;
            string setName = ChatMacros.SetCount(mode) > 1 ? $", {ChatMacros.SetNames[set]} set" : "";
            Text = $"{mode.Label} macros{setName}";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(660, 420);
            int tab = 0, y = 12;
            Controls.Add(new Label { Text = "Fill-in words: " + ChatMacros.TokenHelp, Location = new Point(12, y), Size = new Size(636, 34) });
            y += 40;
            for (int i = 0; i < ChatMacros.Count; i++)
            {
                Controls.Add(new Label { Text = $"Macro {i + 1}, Shift+F{i + 1}:", Location = new Point(12, y + 3), AutoSize = true });
                _names[i] = new TextBox { Location = new Point(140, y), Width = 150, TabIndex = tab++, AccessibleName = $"Macro {i + 1} name",
                    Text = i < macros.Count ? macros[i].Name : "" };
                _texts[i] = new TextBox { Location = new Point(298, y), Width = 350, TabIndex = tab++, AccessibleName = $"Macro {i + 1} text",
                    AccessibleDescription = ChatMacros.TokenHelp, Text = i < macros.Count ? macros[i].Text : "" };
                MacroWordsMenu.Attach(_texts[i], ChatMacros.FillIns);   // right-click: Insert fill-in word
                Controls.Add(_names[i]);
                Controls.Add(_texts[i]);
                y += 32;
            }
            y += 4;
            Controls.Add(new Label { Text = "Contest exchange, for {EXCH}:", Location = new Point(12, y + 3), AutoSize = true });
            _exch = new TextBox { Location = new Point(298, y), Width = 200, TabIndex = tab++, AccessibleName = "Contest exchange, for EXCH",
                CharacterCasing = CharacterCasing.Upper, Text = exchange ?? "" };
            Controls.Add(_exch);
            y += 40;
            var restore = new Button { Text = "Restore defaults", Location = new Point(12, y), Size = new Size(130, 28), TabIndex = tab++ };
            restore.Click += (s, e) =>
            {
                var d = ChatMacros.Load(_mode, _set, k => null);
                for (int i = 0; i < ChatMacros.Count; i++) { _names[i].Text = d[i].Name; _texts[i].Text = d[i].Text; }
                _names[0].Focus();
            };
            var ok = new Button { Text = "OK", Location = new Point(484, y), Size = new Size(80, 28), DialogResult = DialogResult.OK, TabIndex = tab++ };
            var cancel = new Button { Text = "Cancel", Location = new Point(568, y), Size = new Size(80, 28), DialogResult = DialogResult.Cancel, TabIndex = tab++ };
            Controls.AddRange(new Control[] { restore, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
            ClientSize = new Size(660, y + 40);
            Shown += (s, e) => _names[0].Focus();
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }
    }
}
