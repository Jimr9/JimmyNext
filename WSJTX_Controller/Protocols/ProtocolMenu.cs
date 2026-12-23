using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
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
            string[] labels = Labels;
            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return;
            try
            {
                for (int i = 0; i < labels.Length; i++)
                    AppendMenu(menu, MF_STRING | (IsCurrent(labels[i], client) ? MF_CHECKED : 0), (UIntPtr)(uint)(i + 1), labels[i]);
                var at = owner.PointToScreen(new Point(Math.Max(0, owner.ClientSize.Width / 2 - 60), Math.Max(0, owner.ClientSize.Height / 3)));
                // Windows needs its owner in front for the menu to close when focus moves away.
                SetForegroundWindow(owner.Handle);
                // Opens on the first line, FT8, so it reads from the top; the current one is said
                // as "checked" (Jim, 2026-12-22). A menu opened from the keyboard starts with no
                // line chosen; the Down key it finds waiting chooses the first.
                PostMessage(owner.Handle, WM_KEYDOWN, (IntPtr)VK_DOWN, IntPtr.Zero);
                int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_LEFTALIGN | TPM_TOPALIGN, at.X, at.Y, owner.Handle, IntPtr.Zero);
                PostMessage(owner.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);   // as Windows' TrackPopupMenu notes ask
                if (cmd > 0 && cmd <= labels.Length) Pick(labels[cmd - 1], client);
            }
            finally
            {
                DestroyMenu(menu);
            }
        }

        private const uint MF_STRING = 0x0000, MF_CHECKED = 0x0008;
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
