using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // A standard Windows popup menu, the kind a right-click menu is (2026-12-23, Jim: the menus
    // Windows Forms draws itself were slow to open and to move in with JAWS; this kind JAWS and
    // NVDA read the moment it opens). Used by the protocol menu (Alt+Shift+M) and the Logbook's
    // Clean Up and QSL menus. Windows runs it while it is open; Jimmy Next's timers and the engine
    // keep going underneath, as with Options. It opens on its first line that can be chosen;
    // letter keys (the & in an item's text) work; Escape closes with no change. A line can open a
    // submenu (2026-12-27, Jim): Right arrow opens it, Left arrow or Escape goes back.
    internal sealed class NativeMenu
    {
        private sealed class Item
        {
            internal string Text;        // null: a separator
            internal bool Enabled, Checked;
            internal Action Pick;
            internal NativeMenu Sub;     // a submenu, opened with the Right arrow
        }

        private readonly List<Item> _items = new List<Item>();

        internal NativeMenu Add(string text, Action pick, bool enabled = true, bool isChecked = false)
        {
            _items.Add(new Item { Text = text, Pick = pick, Enabled = enabled, Checked = isChecked });
            return this;
        }

        // A line that opens `sub`, a menu of its own.
        internal NativeMenu AddSub(string text, NativeMenu sub, bool enabled = true)
        {
            _items.Add(new Item { Text = text, Sub = sub ?? new NativeMenu(), Enabled = enabled });
            return this;
        }

        internal NativeMenu Separator()
        {
            _items.Add(new Item());
            return this;
        }

        // The lines as they read, separators as "-", a submenu's lines after its own, indented (for tests).
        internal IReadOnlyList<string> Lines => _items.SelectMany(i => i.Text == null ? new[] { "-" }
            : new[] { i.Text.Replace("&", "") }.Concat(i.Sub == null ? Enumerable.Empty<string>() : i.Sub.Lines.Select(l => "  " + l))).ToList();

        // Every line that can be picked, this menu's and its submenus', numbered from 1 for Windows.
        private void Build(IntPtr menu, List<Item> picks)
        {
            foreach (var it in _items)
            {
                if (it.Text == null) { AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null); continue; }
                uint state = (it.Checked ? MF_CHECKED : 0) | (it.Enabled ? 0 : MF_GRAYED);
                if (it.Sub != null)
                {
                    IntPtr sub = CreatePopupMenu();
                    if (sub == IntPtr.Zero) continue;
                    it.Sub.Build(sub, picks);
                    AppendMenu(menu, MF_STRING | MF_POPUP | state, (UIntPtr)(ulong)sub.ToInt64(), it.Text);
                    continue;
                }
                picks.Add(it);
                AppendMenu(menu, MF_STRING | state, (UIntPtr)(uint)picks.Count, it.Text);
            }
        }

        // Shows the menu at `at` (in owner's client coordinates) and runs the chosen item's action
        // after the menu has closed. Returns once the menu is closed.
        internal void Show(Control owner, Point at)
        {
            if (owner == null || owner.IsDisposed || !owner.IsHandleCreated || _items.Count == 0) return;
            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return;
            Item chosen = null;
            var picks = new List<Item>();
            try
            {
                // A submenu belongs to its line once appended: DestroyMenu below takes it too.
                Build(menu, picks);
                var screen = owner.PointToScreen(at);
                // Windows needs the owner in front for the menu to close when focus moves away.
                SetForegroundWindow(owner.FindForm()?.Handle ?? owner.Handle);
                // A menu opened from the keyboard starts with no line chosen; the Down key it finds
                // waiting chooses the first line that can be chosen.
                PostMessage(owner.Handle, WM_KEYDOWN, (IntPtr)VK_DOWN, IntPtr.Zero);
                int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_LEFTALIGN | TPM_TOPALIGN, screen.X, screen.Y, owner.Handle, IntPtr.Zero);
                PostMessage(owner.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);   // as Windows' TrackPopupMenu notes ask
                if (cmd > 0 && cmd <= picks.Count) chosen = picks[cmd - 1];
            }
            finally
            {
                DestroyMenu(menu);
            }
            if (chosen != null && chosen.Enabled) chosen.Pick?.Invoke();
        }

        private const uint MF_STRING = 0x0000, MF_GRAYED = 0x0001, MF_CHECKED = 0x0008, MF_POPUP = 0x0010, MF_SEPARATOR = 0x0800;
        private const uint TPM_LEFTALIGN = 0x0000, TPM_TOPALIGN = 0x0000, TPM_NONOTIFY = 0x0080, TPM_RETURNCMD = 0x0100;
        private const int WM_NULL = 0x0000, WM_KEYDOWN = 0x0100, VK_DOWN = 0x28;

        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr hMenu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr hMenu, uint flags, int x, int y, IntPtr hWnd, IntPtr tpm);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}
