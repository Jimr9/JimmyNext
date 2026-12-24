using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The chat and WSPR windows' own keys (2026-12-24), set in Options > Hotkeys like the main
    // window's. A key for a button presses it; a key for any other control moves there.
    internal static class ProtocolWindowKeys
    {
        // The call on the line the operator is on, in a list of a protocol window; null elsewhere.
        internal static string FocusedListCall(Control active) =>
            active is ListBox lb && lb.SelectedItem != null ? Js8.CallOf(lb.SelectedItem) : null;

        // Ctrl+C on a list line copies its call, as in the main window's lists.
        internal static bool CopyCall(Control active, Keys keyData)
        {
            if (keyData != (Keys.Control | Keys.C) || !(active is ListBox)) return false;
            string call = FocusedListCall(active);
            if (string.IsNullOrEmpty(call)) return true;
            try { Clipboard.SetText(call); } catch { }
            return true;
        }

        internal static bool Handle(Controller ctrl, (HotkeyAction Action, Control Target, string Name)[] targets, Keys keyData)
        {
            if (ctrl?.hotkeyConfig == null || targets == null || keyData == Keys.None) return false;
            bool matched = false;
            foreach (var t in targets)
            {
                Keys k = ctrl.hotkeyConfig[t.Action];
                if (k == Keys.None || k != keyData) continue;
                matched = true;
                // A box this mode does not show (JS8's Audio tone): try the next one with the
                // same key (in JS8 the Received key goes to All activity).
                if (!t.Target.Visible || !t.Target.Enabled) continue;
                if (t.Target is Button b) b.PerformClick();
                else t.Target.Focus();
                return true;
            }
            return matched;
        }
    }
}
