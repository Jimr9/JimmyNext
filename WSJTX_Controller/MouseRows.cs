using System;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The mouse in lists (operator, 2026-12-30): a click selects, a double-click does what Enter
    // does. Windows decides what a double-click is, at the speed set in Mouse settings (it was a
    // fixed quarter second in the call list, so a normal double-click often only selected).
    internal static class MouseRows
    {
        // The row double-clicked with the left button; -1 for any other click, or not on a row.
        // Read at MouseDown: MouseDoubleClick is not raised when another program's window (a
        // magnifier's) is over the list.
        internal static int DoubleClicked(ListBox lb, MouseEventArgs e) =>
            e.Button == MouseButtons.Left && e.Clicks == 2 ? RowAt(lb, e) : -1;

        internal static int RowAt(ListBox lb, MouseEventArgs e)
        {
            int i = lb.IndexFromPoint(e.Location);
            return i >= 0 && i < lb.Items.Count && lb.GetItemRectangle(i).Contains(e.Location) ? i : -1;
        }

        // `enter` is what Enter does on the selected row. Run after the click itself is finished,
        // so a window it opens or closes does not interrupt the list's own handling.
        internal static void DoubleClickDoes(ListBox lb, Action enter) => lb.MouseDown += (s, e) =>
        {
            int row = DoubleClicked(lb, e);
            if (row < 0) return;
            if (lb.SelectedIndex != row) lb.SelectedIndex = row;
            lb.BeginInvoke(new Action(() => { if (!lb.IsDisposed) enter(); }));
        };

        internal static void DoubleClickDoes(ListView lv, Action enter) => lv.MouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Left || e.Clicks != 2 || lv.HitTest(e.Location).Item == null) return;
            lv.BeginInvoke(new Action(() => { if (!lv.IsDisposed && lv.SelectedItems.Count == 1) enter(); }));
        };
    }
}
