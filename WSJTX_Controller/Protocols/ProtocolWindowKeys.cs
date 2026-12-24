using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The chat and WSPR windows' own keys (2026-12-24), set in Options > Hotkeys like the main
    // window's. A key for a button presses it; a key for any other control moves there.
    internal static class ProtocolWindowKeys
    {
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
