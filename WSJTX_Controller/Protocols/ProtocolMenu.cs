using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The protocol menu (Alt+Shift+M, 2026-12-22): every protocol Jimmy Next can run, one per
    // line, the current one checked. Enter switches; Escape closes with no change. Alt+M still
    // cycles FT8, FT4 and FT2. Later protocols (each in its own Protocols folder) add a line here.
    //
    // A standard Windows popup menu (2026-12-23, Jim: the drawn menu was slow to open and to move
    // in with JAWS): the kind a right-click menu is, which JAWS and NVDA read the moment it opens.
    // Windows runs it; Jimmy Next's timers and the engine keep going underneath, as with Options.
    internal static class ProtocolMenu
    {
        private static readonly string[] Ft = { "FT8", "FT4", "FT2" };
        internal const string Wspr = "WSPR";

        // The menu's lines, in order.
        internal static string[] Labels => Ft.Concat(new[] { Wspr }).Concat(ChatModes.All.Select(m => m.Label)).ToArray();

        internal static bool IsCurrent(string label, WsjtxClient client)
        {
            if (label == Wspr) return client.InWspr;
            if (ChatModes.ByLabel(label) is ChatMode cm) return client.CurrentChatMode == cm;
            return client.CurrentMode == label && !client.InWspr && !client.InChat;
        }

        private static void Pick(string label, WsjtxClient client)
        {
            if (label == Wspr) { client.EnterWspr(); return; }
            if (ChatModes.ByLabel(label) is ChatMode cm) { client.EnterChat(cm); return; }
            if (client.InChat) client.LeaveChat(label);
            else if (client.InWspr) client.LeaveWspr(label);
            else if (client.CurrentMode != label) client.SetOperatingMode(label);
        }

        internal static void Show(Control owner, WsjtxClient client)
        {
            if (owner == null || client == null || !owner.IsHandleCreated) return;
            // After the key handler has returned, so the hotkey's own keys are done with.
            owner.BeginInvoke(new Action(() => ShowNow(owner, client)));
        }

        private static void ShowNow(Control owner, WsjtxClient client)
        {
            if (owner.IsDisposed || !owner.IsHandleCreated) return;
            // Opens on the first line, FT8, so it reads from the top; the current one is said as
            // "checked" (Jim, 2026-12-22).
            var menu = new NativeMenu();
            foreach (string label in Labels)
            {
                string chosen = label;
                menu.Add(label, () => Pick(chosen, client), isChecked: IsCurrent(label, client));
            }
            menu.Show(owner, new Point(Math.Max(0, owner.ClientSize.Width / 2 - 60), Math.Max(0, owner.ClientSize.Height / 3)));
        }
    }
}
