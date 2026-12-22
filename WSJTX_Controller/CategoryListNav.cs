using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // The accessible "one category list, one visible page" navigation mechanism shared by
    // Options (OptionsDlg._categoryListBox/_categoryDetailHost), Logbook Center
    // (LogbookWindow._categoryListBox/_categoryDetailHost), and Contesting
    // (ContestingWindow._categoryListBox/_categoryDetailHost) -- a plain ListBox driving exactly
    // one visible page at a time, proven with real JAWS/NVDA testing in Options first. Extracted
    // here once three near-identical copies of the same ~10-line method existed, rather than
    // adding a fourth.
    //
    // Adds/Removes the active page instead of toggling Visible: live JAWS testing (Options,
    // 2026-08-10; Contesting, 2026-09-25) found that a hidden-but-still-parented sibling page can
    // still bleed stale content into what JAWS announces for the newly selected one -- its
    // accessibility cache does not reliably invalidate for a merely-hidden sibling still present
    // in the tree. Only ever parenting the ONE currently-selected page avoids that class of bug
    // entirely, and is also what makes it safe for each page to carry its own real
    // AccessibleName (see each caller's own page-panel setup).
    public static class CategoryListNav
    {
        public static void Wire(ListBox listBox, Control host, List<Control> panels)
        {
            Control current = null;
            void UpdateVisibility()
            {
                if (current != null) host.Controls.Remove(current);
                int idx = listBox.SelectedIndex;
                current = (idx >= 0 && idx < panels.Count) ? panels[idx] : null;
                if (current != null) host.Controls.Add(current);
            }
            listBox.SelectedIndexChanged += (s, e) => UpdateVisibility();
            if (listBox.Items.Count > 0) listBox.SelectedIndex = 0;
            UpdateVisibility();
        }
            // 2026-12-21 (Jim): the windows that still used tabs (Row Display Order, Rank Order, the
        // award rule editor) get the same page list as Options, Logbook Center and Contesting.
        // Takes a built TabControl that sits directly on its form, moves each tab's controls
        // into a plain page Panel (a TabPage cannot be parented anywhere but a TabControl), puts
        // the page list and host where the tabs were, widens the window by the list's width, and
        // shifts controls to the right of the tabs along with it. Returns the page list, in tab
        // order, so a window can still bring a page forward (for example to show a problem).
        public static ListBox ReplaceTabs(TabControl tabs, string listName = "Pages", int listWidth = 180)
        {
            Control parent = tabs.Parent;
            Form form = tabs.FindForm();
            int oldWidth = tabs.Width;
            var others = parent.Controls.Cast<Control>().Where(c => c != tabs).ToList();

            if (form != null)
                form.ClientSize = new Size(form.ClientSize.Width + listWidth, form.ClientSize.Height);
            foreach (var c in others)
                if ((c.Anchor & AnchorStyles.Right) == 0 && c.Left >= tabs.Left) c.Left += listWidth;

            var list = new ListBox
            {
                Dock           = DockStyle.Left,
                Width          = listWidth,
                IntegralHeight = false,
                AccessibleName = listName,
                TabIndex       = 0,
            };
            var host = new Panel
            {
                Dock           = DockStyle.Fill,
                AccessibleName = "",
                AccessibleRole = AccessibleRole.None,
                TabIndex       = 1,
            };
            var panels = new List<Control>();
            foreach (TabPage tp in tabs.TabPages.Cast<TabPage>().ToList())
            {
                string name = string.IsNullOrEmpty(tp.AccessibleName) ? tp.Text.Replace("&&", "&") : tp.AccessibleName;
                // The page starts at the tab's own size, so controls that stretch with the window
                // keep their margins (seen: the rule editor's text boxes shrank to nothing when the
                // page began at a plain Panel's default size); it fills the host once shown.
                var page = new Panel
                {
                    Size           = tp.Size,
                    AccessibleName = name,
                    AccessibleRole = AccessibleRole.Grouping,
                    Padding        = tp.Padding,
                    AutoScroll     = tp.AutoScroll,
                };
                foreach (Control c in tp.Controls.Cast<Control>().ToList()) page.Controls.Add(c);
                page.Dock = DockStyle.Fill;
                panels.Add(page);
                list.Items.Add(name);
            }

            var area = new Panel
            {
                Bounds         = new Rectangle(tabs.Left, tabs.Top, oldWidth + listWidth, tabs.Height),
                Anchor         = tabs.Anchor,
                TabIndex       = tabs.TabIndex,
                AccessibleName = "",
                AccessibleRole = AccessibleRole.None,
            };
            area.Controls.Add(host);
            area.Controls.Add(list);
            int z = parent.Controls.GetChildIndex(tabs);
            parent.Controls.Remove(tabs);
            parent.Controls.Add(area);
            parent.Controls.SetChildIndex(area, z);
            Wire(list, host, panels);
            return list;
        }
    }
}
