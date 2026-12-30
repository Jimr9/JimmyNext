using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // The bundled Hamlib copy (see scripts/fetch-hamlib.ps1): where it is, its version and its
    // rig model list.
    //
    // No longer a live radio connection: the engine host's Nexus radio loop owns CAT, and Jimmy
    // reads frequency and meters from the engine's SNAPSHOT. What still uses this class:
    // Options > Radio's rig model list (ListRigModels) and the bundled Hamlib version in the
    // debug log (GetBundledHamlibVersion). Options' Test button is Nexus's own Test CAT now
    // (CAT_TEST, 2026-12-17), so the throwaway rigctld session it used is gone.
    public static class RigctldClient
    {
        // Locates the bundled rigctld.exe next to Jimmy.exe (Resources\hamlib\rigctld.exe,
        // staged by scripts/fetch-hamlib.ps1 and packaged by the WiX installer). Returns null,
        // not an exception, if it isn't there -- callers degrade to "use external rigctld
        // instead" guidance rather than crash.
        public static string LocateBundledExe()
        {
            string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(exeDir)) return null;
            string path = Path.Combine(exeDir, "Resources", "hamlib", "rigctld.exe");
            return File.Exists(path) ? path : null;
        }

        // The Hamlib release Jimmy bundles. Kept in lockstep with fetch-hamlib.ps1's own $Ver
        // by RigctldClient's own sync test (BundledHamlibVersionMatchesFetchScriptTests). The
        // MinGW libhamlib-4.dll carries no embedded version resource, so this constant is the
        // authoritative record; GetBundledHamlibVersion prefers the DLL's resource if a future
        // build ever adds one, and falls back to this.
        public const string BundledHamlibVersion = "4.7.1";

        // The Hamlib version Jimmy actually ships. Returns null only when the bundled runtime
        // isn't present next to the executable (e.g. a bare dev/test tree). Diagnostics only --
        // used for the engine-launch log line and Alt+Q's meter-data diagnostic, never for any
        // behavioral decision, and never a Hamlib upgrade trigger.
        public static string GetBundledHamlibVersion()
        {
            try
            {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(exeDir)) return null;
                string dll = Path.Combine(exeDir, "Resources", "hamlib", "libhamlib-4.dll");
                if (!File.Exists(dll)) return null;
                var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(dll);
                string v = fvi.ProductVersion ?? fvi.FileVersion;
                return string.IsNullOrWhiteSpace(v) ? BundledHamlibVersion : v.Trim();
            }
            catch { return null; }
        }

        // One row of the bundled rigctl.exe's own --list output -- the live-supported rig
        // catalog for whichever Hamlib version Jimmy actually ships, not a separately
        // maintained/hardcoded list that could silently drift out of sync with it.
        public class RigModelInfo
        {
            public int Id;
            public string Mfg;
            public string Model;
            public string Display => $"{Mfg} {Model} ({Id})";
        }

        // Runs the bundled rigctl.exe --list once and parses its fixed-column table (verified
        // directly against a real run: " Rig #  Mfg                    Model  ..." with Rig#
        // in columns 1-8, Mfg in 9-31, Model in 32-55 -- some manufacturer names contain spaces
        // themselves, e.g. "N2ADR James Ahlstrom" and "Vertex Standard", so this cannot be a
        // plain whitespace split). Returns an empty list (never throws, never null) if the
        // bundled exe is missing or the process fails for any reason -- callers must degrade to
        // "type the number directly" rather than crash Options.
        public static System.Collections.Generic.List<RigModelInfo> ListRigModels()
        {
            var result = new System.Collections.Generic.List<RigModelInfo>();
            try
            {
                string dir = Path.GetDirectoryName(LocateBundledExe() ?? "");
                if (string.IsNullOrEmpty(dir)) return result;
                string rigctlPath = Path.Combine(dir, "rigctl.exe");
                if (!File.Exists(rigctlPath)) return result;

                var psi = new ProcessStartInfo
                {
                    FileName = rigctlPath,
                    Arguments = "--list",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var proc = Process.Start(psi))
                {
                    // Independent audit finding, 2026-08-30: ReadToEnd() blocks until stdout hits
                    // EOF, so the WaitForExit(10_000) that used to follow it bounded NOTHING -- a
                    // rigctl.exe that hangs (or whose unread stderr pipe fills and back-pressures
                    // its stdout writes) froze this call, and with it the Options Radio tab and
                    // the screen reader, until Jimmy was killed. Bound the read and kill the
                    // process on overrun so the rig-model list always degrades to free-text
                    // entry instead. Same shape as NativeEngineClient.ListDevices' own fix.
                    string stdout = ReadStdoutBounded(proc, 10_000);

                    foreach (string rawLine in stdout.Split('\n'))
                    {
                        string line = rawLine.TrimEnd('\r');
                        if (line.Length < 32) continue;
                        string idStr = line.Substring(0, 8).Trim();
                        if (!int.TryParse(idStr, out int id)) continue;   // skips the header row too
                        string mfg = line.Substring(8, 23).Trim();
                        string model = line.Substring(31, Math.Min(24, line.Length - 31)).Trim();
                        if (mfg.Length == 0 && model.Length == 0) continue;
                        result.Add(new RigModelInfo { Id = id, Mfg = mfg, Model = model });
                    }
                }
            }
            catch
            {
                // Degrade to an empty list -- Options falls back to free-text entry.
            }
            return result;
        }

        // What Hamlib says this model can do (rigctl -u), for HamlibRigCaps. No port is given and
        // none is opened. "" when it cannot be had.
        internal static string DumpModelCaps(int model)
        {
            try
            {
                string dir = Path.GetDirectoryName(LocateBundledExe() ?? "");
                string exe = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "rigctl.exe");
                if (exe == null || !File.Exists(exe)) return "";
                var psi = new ProcessStartInfo
                {
                    FileName = exe, Arguments = $"-m {model} -u", UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                };
                using (var proc = Process.Start(psi)) return ReadStdoutBounded(proc, 10_000);
            }
            catch { return ""; }
        }

        // Reads a short-lived child process's stdout with a real upper bound. ReadToEndAsync()
        // still has no timeout of its own, so it is raced against timeoutMs; on overrun the
        // process is killed (which lets the read complete) and whatever was captured so far --
        // usually nothing -- is returned. stderr is left redirected but undrained, matching
        // NativeEngineClient.ListDevices: rigctl --list writes its table to stdout and is
        // effectively silent on stderr, and the kill-on-overrun path clears any pipe-fill
        // deadlock. internal (not private): RigctldClientBoundedReadTests drives it directly
        // with a deliberately-hanging stand-in process, which the real rigctl.exe can't be.
        internal static string ReadStdoutBounded(Process proc, int timeoutMs)
        {
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            if (!stdoutTask.Wait(timeoutMs))
            {
                try { proc.Kill(); } catch { }
            }
            proc.WaitForExit(1_000);
            return stdoutTask.Status == TaskStatus.RanToCompletion ? stdoutTask.Result : "";
        }
    }
}
