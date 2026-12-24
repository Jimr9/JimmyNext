using System;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The Frequency box of the chat and WSPR windows (2026-12-24, Jim: like Nexus's typed dial,
    // made easy to use). It shows where the radio is, except while it has focus, so the number
    // never changes under the operator. Type a frequency and press Enter to go there; Up and Down
    // step it by the step set in Options, saying only the new frequency; Escape puts back where
    // the radio is. A run of steps tunes the radio once, when the steps stop.
    internal sealed class FrequencyBox
    {
        internal readonly TextBox Box;
        private readonly Func<long> _currentHz;
        private readonly Func<int> _stepHz;
        private readonly Func<long, string> _go;        // null when done, else why not
        private readonly Action<string> _say;
        private readonly Timer _settle = new Timer { Interval = 400 };
        private long _pendingHz;

        internal FrequencyBox(TextBox box, Func<long> currentHz, Func<int> stepHz, Func<long, string> go, Action<string> say)
        {
            Box = box; _currentHz = currentHz; _stepHz = stepHz; _go = go; _say = say;
            Box.AccessibleDescription = "Where the radio is. Type a frequency in MHz, such as 7.040, and press Enter. Up and Down step it. Escape puts it back.";
            Box.KeyDown += Box_KeyDown;
            Box.Leave += (s, e) => Refresh();
            _settle.Tick += (s, e) => { _settle.Stop(); Problem(_go(_pendingHz)); };
            Box.Disposed += (s, e) => _settle.Dispose();
        }

        internal static string Text(long hz) => hz > 0 ? ChatModes.MHzText(hz) : "";

        // Shows where the radio is, unless the operator is in the box.
        internal void Refresh()
        {
            if (Box.IsDisposed || Box.Focused || _settle.Enabled) return;
            string t = Text(_currentHz());
            if (Box.Text != t) Box.Text = t;
        }

        // Escape: put back where the radio is. True when there was something to put back.
        internal bool Restore()
        {
            if (!Box.Focused) return false;
            _settle.Stop();
            string t = Text(_currentHz());
            if (Box.Text == t) return false;
            Box.Text = t;
            Box.SelectionStart = Box.TextLength;
            return true;
        }

        // The frequency after one step up (+1) or down (-1) from what the box holds.
        internal static long Step(long fromHz, int stepHz, int direction) =>
            Math.Max(0, (fromHz / stepHz + direction) * stepHz + (direction < 0 && fromHz % stepHz != 0 ? stepHz : 0));

        private void Box_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Modifiers != Keys.None) return;
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _settle.Stop();
                long? hz = ChatModes.ParseFrequency(Box.Text);
                if (hz == null) { Problem("Type a frequency such as 14.083 or 14083."); return; }
                Box.Text = Text(hz.Value);
                Box.SelectionStart = Box.TextLength;
                Problem(_go(hz.Value));
            }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = e.Handled = true;
                long from = ChatModes.ParseFrequency(Box.Text) ?? _currentHz();
                if (from <= 0) return;
                int step = Math.Max(1, _stepHz());
                long hz = Step(from, step, e.KeyCode == Keys.Up ? 1 : -1);
                Box.Text = Text(hz);
                Box.SelectionStart = Box.TextLength;
                _say?.Invoke(Text(hz));
                _pendingHz = hz;
                _settle.Stop();
                _settle.Start();
            }
        }

        private void Problem(string why)
        {
            if (why != null) MessageBox.Show(Box.FindForm(), why, Box.FindForm()?.Text ?? "Frequency", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
