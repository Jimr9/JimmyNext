using System;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    // Options > Logbooks and Lookups > Automatic log copy (Nexus 1.27, #700, 2026-12-26). Nexus keeps
    // one ADIF file of the whole log in a folder you choose, by itself: a couple of minutes after a
    // change, at most every 10 minutes, and when Jimmy Next closes. A Dropbox, Google Drive or NAS
    // folder makes it a copy off this computer. The choice is kept beside the log, not in the
    // profile, so each button acts at once (as in Nexus), not on OK. All of the rules are Nexus's
    // (tempo_app::logcopy): a copy is whole or not there, never written over a file it did not
    // write, and never an empty or much smaller log over a good copy.
    public partial class OptionsDlg
    {
        private CheckBox _logCopyOn;
        private TextBox _logCopyFolder, _logCopyStatus;
        private bool _logCopyLoading;

        private GroupBox LogCopyEntry(Font font)
        {
            var box = MakeServiceGroupBox("Automatic log copy", font);
            var intro = MakeWrapLabel("Keeps a copy of your whole log, as one ADIF file, in a folder you choose, by " +
                "itself: a couple of minutes after a change and when Jimmy Next closes. Choose a Dropbox, Google " +
                "Drive or network folder to keep it off this computer. Changes here take effect at once.",
                10, 20, ServiceDetailContentWidth, font);
            box.Controls.Add(intro);
            int y = intro.Bottom + 8;
            _logCopyOn = new CheckBox
            {
                Text = "Keep a copy of my log", Location = new Point(10, y), AutoSize = true, Font = font,
                TabIndex = 0, AccessibleName = "Keep a copy of my log",
            };
            box.Controls.Add(_logCopyOn);
            y += 26;
            box.Controls.Add(new Label { Text = "Folder:", Location = new Point(10, y + 3), AutoSize = true, Font = font });
            _logCopyFolder = new TextBox
            {
                Location = new Point(60, y), Size = new Size(ServiceDetailContentWidth - 60, 20), ReadOnly = true,
                Font = font, TabIndex = 1, AccessibleName = "Folder", Text = "None chosen",
            };
            box.Controls.Add(_logCopyFolder);
            y += 28;
            var choose = new Button
            {
                Text = "Choose folder…", Location = new Point(10, y), Size = new Size(110, 24), Font = font,
                TabIndex = 2, AccessibleName = "Choose folder",
            };
            var now = new Button
            {
                Text = "Copy now", Location = new Point(128, y), Size = new Size(90, 24), Font = font,
                TabIndex = 3, AccessibleName = "Copy now",
            };
            box.Controls.Add(choose);
            box.Controls.Add(now);
            y += 32;
            _logCopyStatus = new TextBox
            {
                Location = new Point(10, y), Size = new Size(ServiceDetailContentWidth, 80), Multiline = true,
                WordWrap = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = font, TabIndex = 4,
                AccessibleName = "Log copy status",
            };
            box.Controls.Add(_logCopyStatus);

            _logCopyOn.CheckedChanged += (s, e) =>
            {
                if (_logCopyLoading) return;
                LogCopyRun("LOG_COPY_ON " + (_logCopyOn.Checked ? "1" : "0"), said: true);
            };
            choose.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog { Description = "Folder for the copy of your log", UseDescriptionForTitle = true })
                {
                    string now0 = _logCopyFolder.Tag as string;
                    if (!string.IsNullOrEmpty(now0)) dlg.SelectedPath = now0;
                    if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;
                    LogCopyRun("LOG_COPY_FOLDER " + dlg.SelectedPath, said: true);
                }
            };
            now.Click += (s, e) => LogCopyRun("LOG_COPY_NOW", said: true);
            // The entry is put on the page when it is chosen in the list: read how things stand then.
            box.ParentChanged += (s, e) => { if (box.Parent != null) LogCopyRun("LOG_COPY_VIEW", said: false); };
            return box;
        }

        // Asks the engine off this window's thread (a copy of a big log takes a moment), then shows
        // the answer.
        private async void LogCopyRun(string command, bool said)
        {
            if (said) _logCopyStatus.Text = command == "LOG_COPY_NOW" ? "Copying…" : "Working…";
            string reply = await System.Threading.Tasks.Task.Run(() => LogCopySend(command));
            ShowLogCopy(reply, said);
        }

        private static string LogCopySend(string command)
        {
            try { return NexusLogbook.Client.LogCopy(command); }
            catch (Exception) { return null; }
        }

        // Shows the engine's answer. `said`: the operator pressed something, so the status box takes
        // the focus and a screen reader reads the result (as the Test buttons on this page do).
        private void ShowLogCopy(string reply, bool said)
        {
            if (IsDisposed) return;
            string text;
            _logCopyLoading = true;
            try
            {
                text = LogCopyText(reply, out bool? on, out string folder);
                if (on.HasValue) _logCopyOn.Checked = on.Value;
                _logCopyFolder.Tag = folder;
                _logCopyFolder.Text = string.IsNullOrEmpty(folder) ? "None chosen" : folder;
            }
            finally { _logCopyLoading = false; }
            _logCopyStatus.Text = text;
            if (said) _logCopyStatus.Focus();
        }

        // The engine's answer as plain sentences; on and folder as the view has them (null when the
        // answer has no view).
        internal static string LogCopyText(string reply, out bool? on, out string folder)
        {
            on = null; folder = null;
            if (string.IsNullOrWhiteSpace(reply)) return "Jimmy Next's engine did not answer. Try again in a moment.";
            try
            {
                using (var doc = JsonDocument.Parse(reply))
                {
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                        return "Not done: " + LogCopyWhy(LcStr(root, "why"), LcStr(root, "detail")) + ".";
                    var v = root.GetProperty("view");
                    on = v.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
                    folder = LcStr(v, "folder");
                    var lines = new System.Collections.Generic.List<string>();
                    lines.Add(on == true ? "On." : "Off.");
                    if (v.TryGetProperty("last", out var last) && last.ValueKind == JsonValueKind.Object)
                        lines.Add($"Last copy {LcWhen(last)}, {LcNum(last, "contacts"):N0} contacts, {LcStr(last, "path")}.");
                    else if (on == true) lines.Add("No copy made yet.");
                    if (v.TryGetProperty("failed", out var f) && f.ValueKind == JsonValueKind.Object)
                        lines.Add($"The last try, {LcWhen(f)}, did not work: {LogCopyWhy(LcStr(f, "why"), LcStr(f, "detail"))}. The last good copy is kept.");
                    if (v.TryGetProperty("kept", out var k) && k.ValueKind == JsonValueKind.Object)
                        lines.Add($"Your log became much smaller ({LcNum(k, "had"):N0} contacts, now {LcNum(k, "has"):N0}), so the copy before it was kept as {LcStr(k, "path")}.");
                    if (v.TryGetProperty("missing", out var m) && m.ValueKind == JsonValueKind.Object)
                        lines.Add($"The earlier copy was not in the folder when the last one was made: {LcStr(m, "path")}.");
                    long held = LcNum(v, "held");
                    if (held > 0) lines.Add($"{held:N0} changes the logbook could not save are not in the copy.");
                    return string.Join(" ", lines);
                }
            }
            catch (Exception) { return "Unexpected answer from the engine: " + reply; }
        }

        private static string LogCopyWhy(string why, string detail)
        {
            string words;
            switch (why)
            {
                case "noFolder": words = "no folder is chosen"; break;
                case "folderGone": words = "the folder is not there (unplugged, renamed, or the share is away)"; break;
                case "nexusFolder": words = "that folder is Jimmy Next's own; choose another"; break;
                case "readOnly": words = "the folder cannot be written to"; break;
                case "full": words = "the disk is full"; break;
                case "held": words = "another program has the copy open"; break;
                case "logUnread": words = "the logbook could not be read"; break;
                case "busy": words = "a copy is being made; try again in a moment"; break;
                default: words = string.IsNullOrWhiteSpace(detail) ? "it could not be done" : detail; return words;
            }
            return words;
        }

        private static string LcStr(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

        private static long LcNum(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out long n) ? n : 0;

        private static string LcWhen(JsonElement e)
        {
            long at = LcNum(e, "at");
            return at <= 0 ? "at an unknown time" : DateTimeOffset.FromUnixTimeSeconds(at).LocalDateTime.ToString("MMM d, h:mm tt");
        }
    }
}
