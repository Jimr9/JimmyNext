using System;
using System.Drawing;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The protocol menu (Alt+Shift+M, 2026-12-22): every protocol Jimmy Next can run, one per
    // line, the current one checked. Enter switches; Escape closes with no change. Alt+M still
    // cycles FT8, FT4 and FT2. Later protocols (each in its own Protocols folder) add a line here.
    internal static class ProtocolMenu
    {
        private static readonly string[] Ft = { "FT8", "FT4", "FT2" };

        internal static void Show(Control owner, WsjtxClient client)
        {
            if (owner == null || client == null) return;
            var menu = new ContextMenuStrip { AccessibleName = "Protocols", ShowCheckMargin = true, ShowImageMargin = false };
            string current = client.CurrentMode;
            foreach (string m in Ft)
            {
                string target = m;
                var item = new ToolStripMenuItem(m) { Checked = current == m, AccessibleName = m };
                item.Click += (s, e) =>
                {
                    if (client.InChat) client.LeaveChat(target);
                    else if (client.InWspr) client.LeaveWspr(target);
                    else if (client.CurrentMode != target) client.SetOperatingMode(target);
                };
                menu.Items.Add(item);
            }
            var wspr = new ToolStripMenuItem("WSPR") { Checked = client.InWspr, AccessibleName = "WSPR" };
            wspr.Click += (s, e) => client.EnterWspr();
            menu.Items.Add(wspr);
            // The chat window's modes (Protocols\Chat, 2026-12-23).
            foreach (var cm in ChatModes.All)
            {
                var chosen = cm;
                var chat = new ToolStripMenuItem(cm.Label) { Checked = client.CurrentChatMode == cm, AccessibleName = cm.Label };
                chat.Click += (s, e) => client.EnterChat(chosen);
                menu.Items.Add(chat);
            }
            menu.Closed += (s, e) => owner.BeginInvoke(new Action(menu.Dispose));
            var at = new Point(Math.Max(0, owner.ClientSize.Width / 2 - 60), Math.Max(0, owner.ClientSize.Height / 3));
            menu.Show(owner, at);
            // Always opens on the first line, FT8, so it reads from the top; the current one is
            // said as "checked" (Jim, 2026-12-22: opening on the current one was hard to place).
            if (menu.Items.Count > 0) menu.Items[0].Select();
        }
    }
}
