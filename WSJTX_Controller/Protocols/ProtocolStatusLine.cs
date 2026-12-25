using System;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The Status box of a chat or WSPR window is the status line in use while that window is
    // open (Jim, 2026-12-24): messages -- Alt+Q's reading, the clock, a band or mode change, a
    // JS8 line read out -- show there for a moment, as in the main window's status line, then the
    // box goes back to the window's own status. Controller.CoordinatedSpeak shows them here and
    // speaks them by the main window's rule, with this box as the one that must have focus.
    internal interface IProtocolStatusWindow
    {
        ProtocolStatusLine StatusLine { get; }
    }

    internal sealed class ProtocolStatusLine
    {
        internal readonly TextBox Box;
        private readonly Func<string> _routine;
        private readonly Timer _expiry;
        private string _message;

        internal ProtocolStatusLine(TextBox box, Func<string> routine)
        {
            Box = box;
            _routine = routine;
            _expiry = new Timer { Interval = Controller.TransientMinMs };
            _expiry.Tick += (s, e) => { _expiry.Stop(); _message = null; Refresh(); };
            box.Disposed += (s, e) => _expiry.Dispose();
        }

        internal void Show(string message)
        {
            if (Box.IsDisposed || string.IsNullOrWhiteSpace(message)) return;
            _message = message;
            _expiry.Stop();
            _expiry.Start();
            Refresh();
        }

        // The message while it lasts, else the window's own status.
        internal void Refresh()
        {
            if (Box.IsDisposed) return;
            string text = _message ?? _routine() ?? "";
            if (Box.Text == text) return;
            Box.Text = text;
            Box.SelectionStart = 0;
            Box.SelectionLength = 0;
        }
    }
}
