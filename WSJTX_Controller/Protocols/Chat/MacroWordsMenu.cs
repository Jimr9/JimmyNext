using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The right-click menu (or the Applications key, or Shift+F10) of a box a macro is typed in
    // (2026-12-27, Jim): the usual edit commands, then Insert fill-in word, a submenu of the words
    // the macro can use, each with what it stands for. Picking one puts it where the cursor is.
    internal static class MacroWordsMenu
    {
        internal static void Attach(TextBox box, IReadOnlyList<(string Word, string Meaning)> words)
        {
            bool byMouse = false;
            box.MouseDown += (s, e) => byMouse = e.Button == MouseButtons.Right;
            box.KeyDown += (s, e) => byMouse = false;
            // A menu of our own in place of Windows' edit menu: its Opening is cancelled and ours
            // is shown, for the mouse and the keyboard alike.
            var strip = new ContextMenuStrip();
            strip.Opening += (s, e) =>
            {
                e.Cancel = true;
                Point at = byMouse ? box.PointToClient(Control.MousePosition)
                    : Caret(box);
                box.BeginInvoke((Action)(() => { if (!box.IsDisposed) Build(box, words).Show(box, at); }));
            };
            box.ContextMenuStrip = strip;
            box.Disposed += (s, e) => strip.Dispose();
        }

        // Where the cursor is, just under its line.
        private static Point Caret(TextBox box)
        {
            var p = box.GetPositionFromCharIndex(Math.Max(0, Math.Min(box.SelectionStart, box.TextLength - 1)));
            if (box.TextLength == 0) p = new Point(4, 0);
            return new Point(Math.Max(4, p.X), Math.Min(box.Height - 4, p.Y + box.Font.Height + 2));
        }

        internal static NativeMenu Build(TextBox box, IReadOnlyList<(string Word, string Meaning)> words)
        {
            bool sel = box.SelectionLength > 0, ro = box.ReadOnly;
            var menu = new NativeMenu();
            menu.Add("&Undo", box.Undo, enabled: box.CanUndo && !ro);
            menu.Separator();
            menu.Add("Cu&t", box.Cut, enabled: sel && !ro);
            menu.Add("&Copy", box.Copy, enabled: sel);
            menu.Add("&Paste", box.Paste, enabled: !ro && Clipboard.ContainsText());
            menu.Add("&Delete", () => box.SelectedText = "", enabled: sel && !ro);
            menu.Separator();
            menu.Add("Select &all", box.SelectAll, enabled: box.TextLength > 0);
            menu.Separator();
            var sub = new NativeMenu();
            foreach (var w in words)
            {
                string word = w.Word;
                sub.Add($"{word}, {w.Meaning}", () => Insert(box, word));
            }
            menu.AddSub("Insert &fill-in word", sub, enabled: !ro && words.Count > 0);
            return menu;
        }

        // The word where the cursor is, in place of anything selected, with a space either side
        // when the text runs right up against it.
        internal static void Insert(TextBox box, string word)
        {
            int at = box.SelectionStart;
            string before = box.Text.Substring(0, at), after = box.Text.Substring(at + box.SelectionLength);
            string put = (before.Length > 0 && !char.IsWhiteSpace(before[before.Length - 1]) ? " " : "") + word
                + (after.Length > 0 && !char.IsWhiteSpace(after[0]) ? " " : "");
            box.SelectedText = put;
            box.Focus();
        }
    }
}
