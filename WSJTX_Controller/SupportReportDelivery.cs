using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Getting a support report to KB0UZT. Since 2026-10-07 it is sent from inside Jimmy Next to the
    // support service (SupportService) with the sender's callsign, name and email, and the
    // service's ticket number is shown once it has the report. The report stays saved where the
    // operator chose either way, so a failed send loses nothing. A failed send is tried again only
    // when the operator says so (a send that timed out may have arrived; trying again then makes a
    // second ticket, which is harmless).
    internal static class SupportReportDelivery
    {
        private const string Title = "Support Report";

        // True when the report is finished with -- saved (save only), or sent. False leaves the
        // form open with what was typed: it could not be sent, and the operator chose not to try
        // again (the ZIP is still saved, and the message says where).
        public static async Task<bool> Deliver(IWin32Window owner, bool upload, string zipPath, string callsign, string name, string email, string problemType, Control busy)
        {
            if (!upload)
            {
                ShowSaved(owner, "Support report saved.", zipPath);
                return true;
            }
            if (!SupportService.Available)
            {
                ShowSaved(owner, SupportService.NotAvailable, zipPath);
                return false;
            }
            byte[] bytes;
            try { bytes = File.ReadAllBytes(zipPath); }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"Could not read the saved report to send it: {ex.Message}\n\n{zipPath}", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            string call = SupportService.BaseCallsign(callsign);
            while (true)
            {
                var r = await Controller.RunSupportBusy(busy, ct => new SupportService().SubmitSupport(call, name, email, SupportNames.TypeLabel(problemType), bytes, ct));
                if (r.Ok)
                {
                    try { SupportLocal.SenderName = name; SupportLocal.SenderEmail = email; } catch { }
                    ShowSaved(owner, "Support request sent.", zipPath);
                    return true;
                }
                // A limit, a block or a duplicate (2026-12-18): sending again would only be refused
                // again, so no Retry; the form stays open with what was typed.
                if (SupportService.IsFinal(r))
                {
                    MessageBox.Show(owner, $"The report was not sent: {r.Error}\n\nIt is saved on this computer:\n{zipPath}",
                        Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (MessageBox.Show(owner,
                        $"The report was not sent: {r.Error}\n\nIt is saved on this computer:\n{zipPath}\n\nTry sending it again?",
                        Title, MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Retry)
                    return false;
            }
        }

        // The last screen (operator, 2026-12-07): the message, then where the report is saved in a
        // read-only field the screen reader can read and Control+C can copy, then Close. Focus
        // starts in that field with the location selected. Enter or Escape closes.
        private static void ShowSaved(IWin32Window owner, string message, string zipPath)
        {
            using (var dlg = new Form
            {
                Text = Title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new System.Drawing.Size(520, 140),
                AccessibleDescription = message,
            })
            {
                var msg = new Label { Text = message, Location = new System.Drawing.Point(12, 12), AutoSize = true, MaximumSize = new System.Drawing.Size(496, 0) };
                var where = new Label { Text = "Saved on this computer:", Location = new System.Drawing.Point(12, 52), AutoSize = true };
                var path = new TextBox
                {
                    ReadOnly = true, TabStop = true, TabIndex = 0, Text = zipPath,
                    Location = new System.Drawing.Point(12, 72), Width = 496, AccessibleName = "Saved on this computer",
                };
                var close = new Button { Text = "Close", DialogResult = DialogResult.OK, TabIndex = 1, Location = new System.Drawing.Point(433, 104), Width = 75 };
                dlg.Controls.AddRange(new Control[] { msg, where, path, close });
                dlg.AcceptButton = close;
                dlg.CancelButton = close;
                dlg.Shown += (s, e) => { path.Focus(); path.SelectAll(); };
                dlg.ShowDialog(owner);
            }
        }
    }
}
