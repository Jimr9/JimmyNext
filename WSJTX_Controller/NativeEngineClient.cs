using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // Launches/stops Jimmy's own native FT8 engine host (self-sufficiency plan, Phase 4g) -- a
    // long-running child process that captures real audio, decodes it through the real native
    // FT8 decoder (reusing Nexus's own libtempo/ft8/tempo-core crates rather than reimplementing
    // any of it), and reports decodes to Jimmy over the same stock WSJT-X UDP protocol Jimmy
    // already speaks -- WsjtxProtocolAdapter needs no changes to receive it.
    // Mirrors RigctldClient's bundled-process lifecycle exactly (LocateBundledExe / LaunchBundled
    // / StopBundled): only ever kills the process THIS client started, never an externally-run
    // instance.
    //
    // Self-sufficiency plan Phase 5: the engine host is now a thin wrapper around Nexus's own
    // production tempo_audio::service::run_radio, driven against a real tempo_app::engine::Engine
    // -- real decode, real QSO sequencing, real TX scheduling, AND real CAT/PTT (it builds and
    // owns its own Rig directly, from the --rig-*/--ptt-method args below). There is no private
    // protocol of any kind anymore: run_radio's own built-in WSJT-X UDP server handles standard
    // Reply/HaltTx inbound and Decode/Status/Heartbeat outbound, which is why Launch no longer
    // takes a pttControlPort -- NativeTxPttListener.cs (Stage 3/4's own PTT relay) is retired
    // entirely, superseded by the engine owning PTT in-process. See EngineHost/src/main.rs's own
    // header comment for the full reasoning.
    public class NativeEngineClient : IDisposable
    {
        public string LastError { get; private set; }
        private Process _process;

        public bool Running => _process != null && !_process.HasExited;

        // See BuildArgs / Launch.
        public string LaunchKey { get; private set; }
        // A setting that is part of the key was changed on the running engine: it no longer
        // matches any launch, so a later profile switch starts a new engine.
        internal void InvalidateLaunchKey() => LaunchKey = null;

        // Started with --no-radio (radio not set up yet): the logbook only. Radio and audio
        // settings cannot be applied to it live -- the full engine is started instead.
        public bool LogbookOnly { get; private set; }

        // Where this engine's output and an unexpected exit are reported. A profile switch hands the
        // running engine to a new main window, which points these at itself (Rebind).
        private Action<string> _debugOutput;
        private Action _onUnexpectedExit;
        public void Rebind(Action<string> debugOutput, Action onUnexpectedExit)
        {
            _debugOutput = debugOutput;
            _onUnexpectedExit = onUnexpectedExit;
        }

        // For ProcessAudioSessionVolume.cs -- finding the engine's own OS-level audio session
        // (Options > Decode Engine tab's per-device volume controls, added 2026-08-09) needs its
        // process ID. 0 when not running, matching Running's own null-safety.
        public int ProcessId => Running ? _process.Id : 0;

        // Local-loopback-only port the engine host's own control server (EngineHost/src/main.rs's
        // run_control_server) listens on for the lifetime of a session. Fixed rather than derived
        // from jimmyPort: only one engine session ever runs at a time (Controller's own
        // nativeEngineClient field + Stop()-before-Launch() discipline), so there's nothing to
        // collide with, and a fixed value lets the static ListDevices() below reach it without
        // needing the live session's own settings threaded through. Loopback-only binds don't
        // trigger a Windows Firewall prompt. Internal (not private): WsjtxClient.Direct.cs's
        // DirectEngineClient uses this exact same port for its SNAPSHOT/REPLY/HALT_TX/
        // SET_TX_ENABLED commands -- one control server, one port, shared rather than duplicated.
        internal const int ControlPort = 58239;

        // Locates jimmy-engine-host.exe: first the bundled release location (Resources\EngineHost\,
        // staged at release/publish time -- see Jimmy.csproj), then the dev-build location next
        // to this checkout's own EngineHost\ folder, so this also works against a local
        // `cargo build --release` with no packaging step while developing.
        public static string LocateExe()
        {
            string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (string.IsNullOrEmpty(exeDir)) return null;

            string bundled = Path.Combine(exeDir, "Resources", "EngineHost", "jimmy-engine-host.exe");
            if (File.Exists(bundled)) return bundled;

            try
            {
                // exeDir is WSJTX_Controller\bin\<Config>\<TFM> -- the repo root is 4 levels up.
                string repoRoot = Path.GetFullPath(Path.Combine(exeDir, "..", "..", "..", ".."));
                // EngineHost/.cargo/config.toml pins the build target to x86_64-pc-windows-gnu
                // explicitly (native libtempo linking needs the MinGW toolchain, not MSVC's) --
                // cargo therefore always builds under target\<triple>\release\, never plain
                // target\release\, even though that triple matches every dev machine's host.
                string devBuild = Path.Combine(repoRoot, "EngineHost", "target", "x86_64-pc-windows-gnu", "release", "jimmy-engine-host.exe");
                if (File.Exists(devBuild)) return devBuild;
            }
            catch
            {
                // Best-effort only -- fall through to null.
            }
            return null;
        }

        // Standard Maidenhead locator shape check -- 4 or 6 chars, field letters A-R, square
        // digits 0-9, optional subsquare letters A-X. Same bounds as propagation::geo::
        // maidenhead_to_latlon / tempo-app's own maidenhead_center (EngineHost's vendored Nexus
        // source), kept in sync deliberately -- see Launch()'s own comment on why this exists.
        // Case-insensitive (Launch's caller already normalizes to uppercase, but this doesn't
        // assume that).
        internal static bool IsValidGridFormat(string grid)
        {
            if (grid == null || (grid.Length != 4 && grid.Length != 6)) return false;
            if (!IsFieldLetter(grid[0]) || !IsFieldLetter(grid[1])) return false;
            if (!char.IsDigit(grid[2]) || !char.IsDigit(grid[3])) return false;
            if (grid.Length == 6 && (!IsSubsquareLetter(grid[4]) || !IsSubsquareLetter(grid[5]))) return false;
            return true;

            bool IsFieldLetter(char c) { char u = char.ToUpperInvariant(c); return u >= 'A' && u <= 'R'; }
            bool IsSubsquareLetter(char c) { char u = char.ToUpperInvariant(c); return u >= 'A' && u <= 'X'; }
        }

        // 2026-08-19 fresh-install usability fix (release blocker): single source of truth for
        // "is My Call/My Grid usable yet" -- used by BOTH Launch()'s own safety-net guard and
        // Controller.ApplyEngineMode's pre-check (called there BEFORE attempting Launch() at
        // all), so the two can never drift on what counts as "not configured". Returns a plain,
        // user-facing sentence with no "native engine"/implementation jargon (the operator should
        // never need to know this concept exists) -- null means configuration is valid. This is
        // deliberately a normal, expected, first-run condition, not an error: a fresh install
        // (or My Call/My Grid cleared) is not a malfunction.
        internal static string DescribeConfigProblem(string mycall, string mygrid)
        {
            // Wording, 2026-08-19 (release-blocker follow-up, project owner feedback): names the
            // specific Options category (OptionsDlg.Designer.cs's own _categoryListBox label,
            // where the My Call/My Grid fields actually live) rather than a generic "in Options",
            // so a screen-reader user knows exactly where to go without guessing which of the 19
            // categories to open. Deliberately NOT a hotkey instruction (e.g. "press Alt+O") --
            // names the destination, not a specific input method, since Options is also reachable
            // by mouse/other means.
            //
            // Corrected 2026-09-25 (live report): this said "Decode Engine tab" -- true when this
            // message was first written, but Station Callsign/Grid Locator moved to the new
            // Station & Operator category during the Nexus contesting foundation's own phase 1
            // (BuildStationOperatorTab, OptionsDlg.cs -- same _engineMyCallTextBox/
            // _engineMyGridTextBox field instances, same nativeEngineMyCall/nativeEngineMyGrid ini
            // keys, just built/parented on a different category page now). This message was never
            // updated when that move happened, so it kept sending the operator to the wrong page.
            if (string.IsNullOrWhiteSpace(mycall) || string.IsNullOrWhiteSpace(mygrid))
                return "Set your callsign and grid on the Station & Operator page in Options to begin operating.";
            // 2026-08-18 fresh-install audit: OptionsDlg's own FormatGridSquare is explicitly
            // cosmetic-only ("not this dialog's job to validate grid syntax" -- normalizes case,
            // returns malformed input unchanged), and the engine side degrades a malformed grid
            // silently rather than refusing to start (propagation::geo::maidenhead_to_latlon /
            // tempo-app's own maidenhead_center both return None for it, never panic -- confirmed
            // by reading both). So a typo'd grid ("ABC", "N", six random characters) previously
            // launched successfully with no indication anything was wrong, silently losing
            // distance/bearing-to-DX and grid-based propagation estimates for the whole session.
            // Real Maidenhead locators are 4 or 6 chars: 2 field letters (A-R), 2 square digits,
            // optionally 2 subsquare letters (A-X) -- same bounds propagation::geo enforces, kept
            // in sync here so Jimmy refuses exactly what the engine would have silently accepted-
            // but-ignored, not a stricter or looser rule.
            if (!IsValidGridFormat(mygrid.Trim()))
                return $"'{mygrid}' isn't a valid grid square (e.g. FN42 or FN42ab) -- fix it on the Station & Operator page in Options to begin operating.";
            return null;
        }

        // Launches the engine host against the given callsign/grid/audio device (empty device =
        // system default input) reporting to Jimmy's own UDP listener on 127.0.0.1:<jimmyPort>.
        // `outputDevice`: where TX audio actually plays (empty = system default output). Never
        // leave this unconsidered: before this parameter existed, TX audio ALWAYS went to the
        // system default regardless of what the operator expected, since there was nowhere to
        // configure it -- confirmed live during bench testing, 2026-08-06. `radio`: the whole
        // radio-control settings object, passed through as a unit rather than unpacked into a
        // long parameter list -- only consulted (rig model/COM port/baud/PTT method/external
        // rigctld host+port) when `radio.Mode == RadioControlMode.HamlibRigctld`; under
        // WsjtxCat the engine host gets NO rig args at all and runs receive-only for radio
        // (decode/QSO still fully work -- CAT/PTT is a separate concern from decoding, matching
        // Rig's own control/PTT separation). `radio.PttEnabled == false` forces PTT method to
        // Vox regardless of `radio.PttMethod`, so CAT/frequency tracking can stay live even with
        // PTT itself turned off. Returns false (LastError set) rather than throwing if the exe
        // is missing or mycall is unconfigured. `debugOutput`: every line the engine host prints
        // (heartbeats, decodes, run_radio's own diagnostics) is handed to this callback if
        // given. NOT optional in effect even when the caller passes null: the pipes are drained
        // either way (see below) -- only whether anyone's told about the lines is optional.
        // Set right before an intentional Stop()/Dispose() kills _process, and checked by the
        // Exited handler below -- distinguishes "we killed it on purpose" (mode switch, Options
        // save, app shutdown) from a genuine unexpected crash/exit, which onUnexpectedExit
        // should only ever fire for.
        private bool _stopping;

        // Repeat limit / TX watchdog authority split, 2026-08-24 (independent audit finding):
        // Jimmy's own "Repeat limit" (Controller.cs's timeoutNumUpDown) is now the sole
        // attempt-count-based stop (WsjtxClient.cs's DiscardCall actively sends SET_TX_ENABLED 0
        // once reached -- see its own comment); EngineHost's own directed_max_calls is disabled
        // outright (main.rs's own Settings construction). This is what sizes the ONE remaining
        // backstop -- the wall-clock-only TX watchdog (Settings.tx_watchdog_min) -- so it can
        // never silently override a legitimate Repeat Limit by firing first, while still staying
        // a genuine runaway-TX safety net if Jimmy's own stop command somehow never lands.
        //
        // Both stations transmit on alternating slots -- one real attempt costs TWO periods, not
        // one (confirmed two ways: a live SNAPSHOT capture showing periodSecs:15.0 for FT8, and
        // Nexus's own maintainer notes, ".nexus-src/scripts/create-issues.sh": "8 overs is 16
        // slots ~= 4 minutes on FT8, not 2 -- we transmit every other slot"). FT8's 30s/attempt is
        // used UNCONDITIONALLY, even under FT4 (15s/attempt) -- computing per-mode would need the
        // watchdog re-sent on every FT8<->FT4 switch, which (like a live Repeat-Limit change) has
        // no clean live-update path into an already-running Engine (see Launch's own
        // sessionToken-adjacent comments on tx_watchdog_min being startup-CLI-arg-only). Using the
        // slower basis is always safe in both directions: extra, harmless margin under FT4, exact
        // under FT8, and Jimmy's own live SET_TX_ENABLED 0 -- not this backstop -- is what
        // actually stops things on time either way.
        //
        // marginAttempts=2: one full cycle for detection lag (DiscardCall's own caller only
        // re-checks on the NEXT period boundary after the count is reached -- confirmed live, up
        // to one full attempt-cycle late in the worst case) plus one more for command round-trip
        // and ordinary timing jitter (observed directly: real period-boundary spacing in a live
        // diagnostic log drifted several seconds either side of the nominal 30s).
        //
        // ceil (not round): the field is whole minutes only (Settings.tx_watchdog_min: u32) --
        // rounding down could under-shoot Jimmy's own limit, which a BACKSTOP must never do.
        //
        // Bounds: floor of 2 minutes -- Nexus's own code treats 0 as "watchdog disabled entirely"
        // (`if limit_secs > 0`), which Automatic must never compute even at Repeat Limit's own
        // floor of 1; a hard 0-2 min backstop also isn't a genuine safety margin, just a
        // hair-trigger. Ceiling of 30 minutes is defensive headroom, not a real-world constraint
        // today -- Repeat Limit's own enforced UI range (Controller.cs's minSkipCount..
        // maxSkipCount, 1..20) only ever needs up to 11 minutes at the current ceiling; 30 leaves
        // generous room if that ceiling is ever raised without silently producing something absurd.
        internal const int TxWatchdogSecondsPerAttempt = 30;
        internal const int TxWatchdogMarginAttempts = 2;
        internal const int TxWatchdogMinMinutes = 2;
        internal const int TxWatchdogMaxMinutes = 30;

        internal static int ComputeAutomaticTxWatchdogMinutes(int repeatLimit)
        {
            int seconds = (repeatLimit + TxWatchdogMarginAttempts) * TxWatchdogSecondsPerAttempt;
            int minutes = (seconds + 59) / 60; // ceiling division -- see this method's own comment on why ceil, not round
            return Math.Max(TxWatchdogMinMinutes, Math.Min(TxWatchdogMaxMinutes, minutes));
        }

        // Frequency-override authority split, 2026-08-24: `args` (below) is handed to
        // ProcessStartInfo.Arguments as ONE raw command-line string, parsed by the OS the same
        // way any CommandLineToArgvW consumer does. Every other value quoted in this method
        // (device names, a DX-cluster address) is wrapped naively (`\"..\"`, no escaping of
        // embedded quotes) because none of them realistically contain a literal '"'. The
        // --working-frequencies JSON payload is different in kind, not just in size -- it always
        // contains many literal '"' characters, so that naive wrapping would truncate the
        // argument at the first one. This implements the real Win32 rule instead: each '"' needs
        // an odd number of '\' immediately before it (so it's read as an escaped quote, not an
        // argument terminator), and a run of '\' immediately before the closing quote must be
        // doubled so it isn't misread as escaping that quote.
        // ALL.TXT in Jimmy Next's own folder (%LOCALAPPDATA%\<program name>, where its log_*.txt
        // files are and where a support report reads from -- SupportReportBuilder.GetLogDir).
        internal const string AllTxtFileName = "ALL.TXT";
        internal static string AllTxtPath => Path.Combine(JimmyFolder, AllTxtFileName);
        internal const string DiagLogFileName = "nexus-diag.log";   // Nexus keeps nexus-diag.1.log beside it
        internal const string HeardReportsFileName = "heard-reports.sqlite";   // Nexus's own name
        internal static string DiagLogPath => Path.Combine(JimmyFolder, DiagLogFileName);
        private static string JimmyFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Assembly.GetExecutingAssembly().GetName().Name);

        internal static string EscapeCommandLineArg(string arg)
        {
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    backslashes = 0;
                    sb.Append('"');
                    continue;
                }
                if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                sb.Append(c);
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        // The engine host's command line. radioAndAudio: false leaves out what a running engine
        // takes live -- the radio and audio devices (APPLY_SETTINGS), the internet time check
        // (SET_CLOCK_CHECK) -- and the session token: the engine's LaunchKey.
        internal static string BuildArgs(string mycall, string mygrid, string audioDevice, int jimmyPort,
            string outputDevice, RadioSettings radio, DecodeSettings decode, bool pskreporter,
            string dxClusterAddress, string sessionToken, int? repeatLimit,
            List<WorkingFreqArg> workingFrequencies, int? tuneTimeoutSeconds, bool? clockCheck, bool radioAndAudio,
            bool logbookOnly = false, string licenseClass = null, string wsjtxOut = null, bool? logSpaceWeather = null,
            int? stationPowerW = null, bool? logStationPowerWithAmp = null)
        {
            // Launch-only settings that a running engine also takes live (like the time check):
            // left out of the LaunchKey, so a profile switch keeps the engine and sends them live.
            bool launching = radioAndAudio;
            var args = $"--mycall {mycall} --mygrid {mygrid} --jimmy-addr 127.0.0.1:{jimmyPort} --control-port {ControlPort}";
            if (radioAndAudio && !string.IsNullOrWhiteSpace(sessionToken))
                args += $" --session-token {sessionToken}";
            // This engine host keeps the Nexus log -- once this install's logbook has been moved
            // in (until then a contact waits in the outbox; see NexusLogbookMigration.AutoMove).
            if (NexusLogbook.Active && NexusLogbook.Moved)
                args += $" --log-dir {EscapeCommandLineArg(NexusLogbook.Folder)}";
            // Radio not set up yet (Controller.RadioSetUp, 2026-10-01): the logbook and the control
            // server only -- no radio loop, so no audio device (not even Windows' default), no CAT
            // and no PTT. The radio and audio arguments below are left out.
            if (logbookOnly) { args += " --no-radio"; radioAndAudio = false; }
            // The operator's licence class (StationSettings.EngineLicenseClass): the engine's own
            // transmit lockout from its first moment. Part of the LaunchKey too, so a profile with
            // another class never takes over an engine started with this one.
            if (!string.IsNullOrWhiteSpace(licenseClass))
                args += $" --license-class {licenseClass.Trim()}";
            // Output to other programs (OtherPrograms.EngineArg): "off", or the destinations --
            // commas only, no spaces, so it is one argument. Absent: the engine's own default,
            // the --jimmy-addr above, as before this was a setting.
            if (!string.IsNullOrWhiteSpace(wsjtxOut))
                args += $" --wsjtx-out {wsjtxOut.Trim()}";
            if (repeatLimit.HasValue)
                args += $" --tx-watchdog-min {ComputeAutomaticTxWatchdogMinutes(repeatLimit.Value)}";
            // Alt+T tune carrier auto-release (NativeEngineSettings.TuneTimeoutSeconds, ini only).
            if (tuneTimeoutSeconds.HasValue)
                args += $" --tune-timeout-secs {tuneTimeoutSeconds.Value}";
            // Nexus's internet time check (NativeEngineSettings.ClockCheck, Options > General).
            if (clockCheck.HasValue && radioAndAudio)
                args += clockCheck.Value ? " --clock-check on" : " --clock-check off";
            // ALL.TXT (2026-11-22, operator): always written, in Jimmy Next's own folder beside its
            // logs -- every decode, the JTDX decoder's unchecked "^" rows included (Jimmy itself is
            // never handed those), and every transmission. Support reports carry its last days.
            if (radioAndAudio)
                args += $" --all-txt {EscapeCommandLineArg(AllTxtPath)}";
            // Nexus's own diagnostic log (nexus-diag.log, ~8 MB at most, passwords masked by Nexus):
            // audio and CAT failures in Nexus's words, and Record CAT traffic (Create Support Report).
            args += $" --diag-log {EscapeCommandLineArg(DiagLogPath)}";
            // Nexus's country list from Jimmy Next's weekly copy of AD1C's cty.dat (2026-12-17).
            string ctyFile = Path.Combine(LookupManager.DataRoot, "ClubLog", "bigcty.dat");
            if (File.Exists(ctyFile)) args += $" --cty-file {EscapeCommandLineArg(ctyFile)}";
            // The LoTW user list, downloaded and judged by Nexus (2026-12-17), in the folder Jimmy
            // Next's own copy always lived in, so a list already downloaded is used at once.
            args += $" --lotw-dir {EscapeCommandLineArg(Path.Combine(LookupManager.DataRoot, "LoTW"))}";
            // Nexus 1.25's kept reports of who heard you (Who Hears Me, 24 hours and 7 days).
            args += $" --heard-reports {EscapeCommandLineArg(Path.Combine(JimmyFolder, HeardReportsFileName))}";
            // Options > Logbook "Save space weather with each contact" (NativeEngineSettings.
            // LogSpaceWeather) -- a logbook-only engine logs contacts too, so not tied to radioAndAudio.
            if (logSpaceWeather.HasValue && launching)
                args += logSpaceWeather.Value ? " --log-space-wx on" : " --log-space-wx off";
            // Options > General "Station power" and Nexus 1.25's "an amplifier is inline" (#534):
            // logging only. SET_STATION_POWER changes them live.
            if (stationPowerW.HasValue && launching)
                args += $" --station-power {Math.Max(0, stationPowerW.Value)}";
            if (logStationPowerWithAmp.HasValue && launching)
                args += logStationPowerWithAmp.Value ? " --amp-inline on" : " --amp-inline off";
            // Frequency-override authority split, 2026-08-24 -- see
            // WsjtxClient.BuildWorkingFrequencyEntries' own comment. Omitted entirely when
            // empty (no band customized), matching every other startup arg's "absent =
            // stock behavior" convention -- and unlike every other arg here, this one is
            // JSON containing many literal '"' characters, so it needs real command-line
            // escaping (EscapeCommandLineArg below), not the naive \"..\" wrapping the rest
            // of this method uses for plain device/address strings.
            if (workingFrequencies != null && workingFrequencies.Count > 0)
            {
                string wfJson = JsonSerializer.Serialize(workingFrequencies, WsjtxClient.DirectJsonOptions);
                args += $" --working-frequencies {EscapeCommandLineArg(wfJson)}";
            }
            if (radioAndAudio && !string.IsNullOrWhiteSpace(audioDevice))
                args += $" --device \"{audioDevice}\"";
            if (radioAndAudio && !string.IsNullOrWhiteSpace(outputDevice))
                args += $" --output-device \"{outputDevice}\"";

            // Options > Decode tab -- independent of Radio.Mode (decoding works the same
            // whether or not CAT is configured), so this is unconditional, unlike the
            // rig-specific block below. Only decode.DecodeDepth also has a live control-port
            // path (SET_DECODE_DEPTH) for mid-session changes; the other four are startup-
            // CLI-arg-only (see DecodeSettings.cs's own comment on why).
            if (decode != null)
            {
                args += $" --decode-depth {decode.DecodeDepth}";
                args += $" --decode-flow-hz {decode.DecodeFLowHz}";
                args += $" --decode-fhigh-hz {decode.DecodeFHighHz}";
                args += $" --ap-decode {(decode.ApDecode ? "1" : "0")}";
                args += $" --ap-cq-only {(decode.ApCqOnly ? "1" : "0")}";
                args += $" --single-decode {(decode.SingleDecode ? "1" : "0")}";
                args += $" --decoders {decode.DecoderSpec()}";
            }

            // Independent of Radio.Mode -- spotting works whether or not CAT is configured,
            // same reasoning as the decode block above. Root-caused live, 2026-08-11: this
            // was never wired at all before, in either transport (see TogglePskReporter's
            // own comment, WsjtxClient.Protocol.cs) -- the engine's own native PSK Reporter
            // spotting ran unconditionally regardless of what this checkbox said.
            if (pskreporter) args += " --pskreporter";

            // DX Spots (Alt+G window): an OPTIONAL additional human DX-cluster telnet node
            // (SSB/phone + human-typed spots). RBN's digital skimmer feed is always on and
            // needs no CLI arg at all (EngineHost/src/live_feeds.rs wires it unconditionally,
            // same "wired automatically" default official Nexus's own desktop app uses) --
            // this arg only adds a second, operator-picked source on top of it, since there
            // is no single universal default for a human cluster node (an independently-run
            // federation of nodes) the way there is for RBN. Startup-CLI-arg-only, same
            // reasoning as the decode block above -- changing it in Options requires the
            // usual engine restart.
            if (!string.IsNullOrWhiteSpace(dxClusterAddress))
                args += $" --dx-cluster \"{dxClusterAddress.Trim()}\"";

            if (radioAndAudio && radio != null && radio.Mode == RadioControlMode.HamlibRigctld)
            {
                // "network" here means "the RADIO is a network SDR" (Flex/SmartSDR via
                // rigctld's own -r host:port) -- an axis Jimmy has no setting for today
                // (only a serial COM port), NOT "rigctld itself runs elsewhere". That second
                // idea -- radio.UseExternalRigctld -- doesn't need its own flag here: the
                // engine's own open_cat() ALREADY auto-detects and shares any rigctld
                // already listening on --rigctld-port (127.0.0.1 only) instead of spawning a
                // second one, so pointing it at the SAME port Jimmy's own bundled/external
                // rigctld already uses is sufficient either way. Known gap: this auto-share
                // only checks loopback, so a genuinely remote (non-127.0.0.1) external
                // rigctld host can't be shared with the engine this way -- the engine's own
                // CAT/PTT would be receive-only in that specific configuration (2026-08-20:
                // Jimmy no longer runs its own live RigctldClient session that could reach a
                // remote host as a fallback; OptionsDlg's "Test connection" button still can,
                // but only as a one-shot diagnostic, not a runtime path). Not a concern for a
                // bundled/local rigctld, which is the common case this was tested against.
                args += " --rig-conn serial";
                if (!string.IsNullOrWhiteSpace(radio.RigModel))
                    args += $" --rig-model {radio.RigModel}";
                if (!radio.UseExternalRigctld && !string.IsNullOrWhiteSpace(radio.ComPort))
                    args += $" --rig-port {radio.ComPort}";
                if (!radio.UseExternalRigctld && !string.IsNullOrWhiteSpace(radio.BaudRate))
                    args += $" --rig-baud {radio.BaudRate}";
                PttMethod effectiveMethod = radio.PttEnabled ? radio.PttMethod : PttMethod.Vox;
                args += $" --ptt-method {effectiveMethod.ToCliString()}";
                args += $" --rigctld-port {radio.RigctldPort}";
                if (radio.TxMode == RadioTxMode.Usb) args += " --plain-ssb-data-modes";
                else if (radio.TxMode == RadioTxMode.None) args += " --dont-set-mode";
                if (radio.PttDataSource) args += " --ptt-data-source";
                if (!string.IsNullOrWhiteSpace(radio.PttSerialPort))
                    args += $" --ptt-serial-port {radio.PttSerialPort}";
                if (radio.SplitMode != RadioSplitMode.None)
                    args += $" --split-mode {radio.SplitMode.ToString().ToLowerInvariant()}";
            }

            return args;
        }

        // `onUnexpectedExit`: called (NOT marshalled to any particular thread -- Process.Exited
        // fires on a threadpool thread, so the caller must marshal to the UI thread itself if it
        // touches Windows Forms controls) if the engine host process exits on its own, outside
        // of a Stop() this client itself initiated. Before this existed, a real crash was
        // completely silent -- Jimmy kept showing whatever state it last had (decode, radio
        // status) with no indication the engine backing all of it was simply gone. Optional:
        // null is fine and skips the whole EnableRaisingEvents/Exited wiring.
        // sessionToken: EngineHost ownership / session identity, 2026-08-23 -- the per-launch
        // nonce this exact child process echoes back on every SNAPSHOT (main.rs's own
        // --session-token arg / sessionToken JSON field), so ConnectDirectEngine's caller can
        // refuse to trust a stale/orphan process answering on the fixed control port instead of
        // the one launched here. Optional/null keeps existing callers (and any future one that
        // doesn't care about authentication) working exactly as before -- no arg is passed and
        // the child simply reports an empty token, which ConnectDirectEngine(expectedSessionToken:
        // null) never checks.
        // repeatLimit: Controller.cs's own timeoutNumUpDown.Value at launch time -- feeds
        // ComputeAutomaticTxWatchdogMinutes above. Optional/null (rather than a required param)
        // for the same backward-compatibility reason sessionToken is: any existing/future caller
        // that doesn't pass one gets Nexus's own stock tx_watchdog_min (6) via
        // Args::tx_watchdog_min's own default, not a crash or a nonsensical computed value.
        public bool Launch(string mycall, string mygrid, string audioDevice, int jimmyPort,
                            string outputDevice = null, RadioSettings radio = null,
                            Action<string> debugOutput = null, Action onUnexpectedExit = null,
                            DecodeSettings decode = null, bool pskreporter = false,
                            string dxClusterAddress = null, string sessionToken = null,
                            int? repeatLimit = null,
                            List<WorkingFreqArg> workingFrequencies = null,
                            int? tuneTimeoutSeconds = null,
                            bool? clockCheck = null,
                            bool logbookOnly = false,
                            string licenseClass = null,
                            string wsjtxOut = null,
                            bool? logSpaceWeather = null,
                            int? stationPowerW = null,
                            bool? logStationPowerWithAmp = null)
        {
            LastError = null;
            try
            {
                string exePath = LocateExe();
                if (exePath == null)
                {
                    // "or switch Decode Engine back to WSJT-X External" used to be offered here as
                    // an escape hatch -- removed (found stale while auditing UDP-transport code,
                    // 2026-08-17): Jimmy Next's Form_Load always calls ApplyEngineMode(), which
                    // always launches the native engine host unconditionally (Controller.cs's own
                    // "Phase 4g: always launches the native engine host" comment) -- there is no
                    // remaining way to run against a separate, real external WSJT-X, so telling an
                    // operator to switch to it would send them looking for a setting that no
                    // longer exists.
                    LastError = "jimmy-engine-host.exe not found. Build EngineHost first (cargo build --release).";
                    return false;
                }
                // 2026-08-19 fresh-install usability fix: mycall/mygrid validity used to be
                // checked here only, inline -- Controller.ApplyEngineMode() now checks the exact
                // same condition (DescribeConfigProblem) BEFORE ever getting this far, so a
                // genuinely unconfigured install never reaches Launch() at all (no wasted
                // background Task/Process lookup, and a calmer, non-"Error"-severity status
                // message). This check stays here too -- as a real safety net, not the primary
                // gate -- since Launch() is public and must never spawn the real engine process
                // against invalid config no matter what calls it or in what order.
                string configProblem = DescribeConfigProblem(mycall, mygrid);
                if (configProblem != null)
                {
                    LastError = configProblem;
                    return false;
                }

                // --jimmy-addr: kept deliberately during the 2026-08-18 UDP-transport cleanup, even
                // though Jimmy itself no longer listens on it -- ConnectDirectEngine's Direct control
                // port replaced it as Jimmy's own transport back on 2026-08-12. This flag still makes
                // Nexus's run_radio broadcast standard WSJT-X UDP (decodes/status) to jimmyPort, which
                // is the same wire format third-party tools (JTAlert, GridTracker) expect if an
                // operator runs one of those alongside Jimmy for their own logging/mapping -- a real,
                // separate use case from Jimmy's own engine transport, confirmed via operator decision
                // (2026-08-18) not to remove. Do not treat this as leftover dead code in a future pass
                // without re-checking that decision first.
                var args = BuildArgs(mycall, mygrid, audioDevice, jimmyPort, outputDevice, radio, decode, pskreporter,
                    dxClusterAddress, sessionToken, repeatLimit, workingFrequencies, tuneTimeoutSeconds, clockCheck, radioAndAudio: true, logbookOnly: logbookOnly, licenseClass: licenseClass, wsjtxOut: wsjtxOut, logSpaceWeather: logSpaceWeather,
                    stationPowerW: stationPowerW, logStationPowerWithAmp: logStationPowerWithAmp);
                _sessionToken = sessionToken ?? "";
                LogbookOnly = logbookOnly;
                // What this engine was started with, less what can change live (radio, audio, the
                // session token): a new main window after a profile switch takes this engine over
                // only when its own launch would say exactly the same (Controller.TryAdoptHandedOffEngine).
                LaunchKey = BuildArgs(mycall, mygrid, audioDevice, jimmyPort, outputDevice, radio, decode, pskreporter,
                    dxClusterAddress, sessionToken, repeatLimit, workingFrequencies, tuneTimeoutSeconds, clockCheck, radioAndAudio: false, logbookOnly: logbookOnly, licenseClass: licenseClass, wsjtxOut: wsjtxOut);
                // 2.0.58 (item 13) -- record the bundled Hamlib/rigctld runtime version once per
                // engine launch, so a hardware tester's diag log shows exactly which Hamlib the
                // rig's CAT/meter behaviour was seen against. Diagnostic only.
                debugOutput?.Invoke($"[NativeEngine] bundled Hamlib version: {RigctldClient.GetBundledHamlibVersion() ?? "unknown"}");

                // 2.0.64 -- record the audio devices Jimmy is asking the engine to open, once per
                // launch. Audio devices are stored (and matched by the engine) as friendly-name
                // strings, so a driver update / Windows feature update / USB re-enumeration that
                // renames an endpoint ("Speakers (USB Audio CODEC)" -> "Speakers (2- USB Audio
                // CODEC)") leaves the stored name valid but no longer resolvable -- the engine
                // then falls back to the system default at runtime while the INI value is intact.
                // This line is the one piece of evidence that turns "audio changed after the
                // upgrade" into a diagnosable name mismatch. Jimmy never writes a resolved/fallback
                // device name back over the operator's stored selection (see NativeEngineSettings).
                debugOutput?.Invoke($"[NativeEngine] audio devices requested: input={(string.IsNullOrWhiteSpace(audioDevice) ? "(system default)" : "'" + audioDevice + "'")}, " +
                    $"output={(string.IsNullOrWhiteSpace(outputDevice) ? "(system default)" : "'" + outputDevice + "'")}");

                _process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    }
                };
                // Diagnostic-only: a real crash so far has never printed a Rust panic message
                // to stderr before dying (confirmed live, 2026-08-08 -- debug log shows nothing
                // between the last normal decode line and "stopped unexpectedly"), which usually
                // means either a genuine access violation/SEH crash (no Rust panic machinery
                // involved at all) or a panic whose message was lost in the pipe on abrupt exit.
                // RUST_BACKTRACE doesn't fix that by itself, but costs nothing and gives a real
                // backtrace for free the next time a panic *does* get to print.
                _process.StartInfo.EnvironmentVariables["RUST_BACKTRACE"] = "full";
                _debugOutput = debugOutput;
                _onUnexpectedExit = onUnexpectedExit;
                _process.OutputDataReceived += (s, e) => { if (e.Data != null) _debugOutput?.Invoke($"[NativeEngine] {e.Data}"); };
                _process.ErrorDataReceived += (s, e) => { if (e.Data != null) _debugOutput?.Invoke($"[NativeEngine] {e.Data}"); };
                _stopping = false;
                if (onUnexpectedExit != null)
                {
                    _process.EnableRaisingEvents = true;
                    // thisProcess: captured by value at the moment THIS process was launched,
                    // not read from the _process field inside the handler. Found live,
                    // 2026-08-10, auditing against production: if Stop() then Launch() ever ran
                    // back to back on this same client faster than this handler fired for the
                    // OLD process, reading the _process FIELD inside the handler would report
                    // the NEW process's exit code for the OLD process's exit. Checking identity
                    // against thisProcess (on top of the existing _stopping check) also covers
                    // the same race from the other side: a stale Exited firing after _stopping
                    // has already been reset to false for the new launch no longer gets
                    // misreported as an unexpected crash, since it no longer matches the
                    // now-current _process.
                    Process thisProcess = _process;
                    _process.Exited += (s, e) =>
                    {
                        if (_stopping || !ReferenceEquals(_process, thisProcess)) return;
                        // Diagnostic-only: exit code narrows down "genuine crash" (Rust panic
                        // aborts with 101; a Windows-level SEH exception like access violation
                        // shows as a large/negative code, e.g. 0xC0000005) vs a clean early exit.
                        int exitCode = -1;
                        try { exitCode = thisProcess.ExitCode; } catch { /* best-effort */ }
                        _debugOutput?.Invoke($"[NativeEngine] process exited unexpectedly, exit code: {exitCode} (0x{(uint)exitCode:X8})");
                        _onUnexpectedExit?.Invoke();
                    };
                }
                _process.Start();
                // Always drain both pipes asynchronously, whether or not debugOutput is given --
                // without this, jimmy-engine-host.exe's own stdout/stderr pipe buffers fill once
                // enough lines accumulate (heartbeats every 10s, decodes, TX_SCHEDULE/TX_CONTROL
                // lines), and its synchronous, explicitly-flushed println! calls (see its own
                // `log!` macro) BLOCK on a full pipe -- silently hanging the entire engine,
                // including the timed PTT_OFF release the TX scheduler depends on.
                //
                // (Corrected 2026-08-17: this comment used to cite "NativeTxPttListener's own
                // watchdog" as the backstop for that scenario; that class was already retired by
                // the time this comment was written -- Self-sufficiency Phase 5 moved PTT
                // in-process into jimmy-engine-host.exe itself, superseding it, and the reference
                // was never updated. The real backstops today, verified by reading the actual
                // code rather than trusting the old comment: (1) Nexus's own TX watchdog/abort
                // inside the radio loop (tempo-audio/src/service.rs) is independent of this
                // process's stdout pipe; (2) if jimmy-engine-host.exe itself dies -- crash, or a
                // hard Kill() from NativeEngineClient.Stop() -- rigctld.exe (its own spawned
                // child) cannot be left orphaned holding the radio: RigctldProc binds it to a
                // Windows Job Object with KILL_ON_JOB_CLOSE (tempo-audio/src/rigctld_proc.rs),
                // an OS-level guarantee that survives even a forceful parent termination; (3) on
                // Jimmy's own side, OnNativeEngineUnexpectedExit (Controller.cs) is what actually
                // notices a hang/crash via Process.Exited and drives the bounded auto-restart
                // (5 attempts per 5-minute window) -- a hung, silently-dead engine host does not
                // go unnoticed because THAT mechanism catches it, not a per-process watchdog.
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();
                return true;
            }
            catch (Exception ex)
            {
                LastError = $"Failed to launch jimmy-engine-host: {ex.Message}";
                return false;
            }
        }

        // Enumerates real audio input device names for Options > Radio's device picker. Returns
        // an empty list, never throws, if the exe is missing or enumeration fails -- the picker
        // degrades to "type a device name" rather than blocking the whole tab from opening.
        // `sessionActive`: pass true whenever a real engine-host session might currently be
        // running (e.g. `ctrl.nativeEngineClient?.Running == true`) -- see ListDevices' own
        // comment on why this must come from known state, not be guessed.
        public static List<string> ListAudioDevices(bool sessionActive) => ListDevices("--list-devices", sessionActive);

        // Stage 4: same idea, output side, for Options > Radio's TX audio-device picker. Launch's
        // own `outputDevice` argument expects one of these names verbatim (or empty = system
        // default).
        public static List<string> ListOutputAudioDevices(bool sessionActive) => ListDevices("--list-output-devices", sessionActive);

        private static List<string> ListDevices(string listArg, bool sessionActive)
        {
            string controlCommand = listArg == "--list-devices" ? "LIST_DEVICES" : "LIST_OUTPUT_DEVICES";

            // A live session means a jimmy-engine-host process already has the sound card open.
            // Spawning a SECOND one to answer a device-list query -- even as a "fallback" after a
            // failed control-port attempt -- recreates the exact crash this control port exists to
            // prevent (Nexus's own AUDIO_HOST_LOCK, tempo-audio/src/device.rs, only serializes
            // concurrent cpal/WASAPI callers WITHIN one process; it has no power over two SEPARATE
            // processes). Confirmed live, 2026-08-08: inferring "no session running" from a control-
            // port connect timeout was wrong during a restart storm -- the control server just
            // hadn't finished (re)starting yet, so the old code fell through to the spawn path
            // anyway and reproduced the identical crash. `sessionActive` is real state from the
            // caller, not a guess, so this can refuse to ever spawn instead of merely trying not
            // to. A few short retries ride out that same "control server not up yet" window
            // WITHOUT falling back to a second process -- worst case, the picker comes back empty
            // for this one open of Options, which is safe.
            if (sessionActive)
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    var viaControlPort = TryListDevicesViaControlPort(controlCommand);
                    if (viaControlPort != null) return viaControlPort;
                    System.Threading.Thread.Sleep(250);
                }
                return new List<string>();
            }

            var result = new List<string>();
            string exePath = LocateExe();
            if (exePath == null) return result;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = listArg,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    // ReadToEnd() alone has no timeout -- if the engine host hangs (or a crash-
                    // loop leaves antivirus scanning every fresh launch of it) this blocked
                    // forever with no way out, freezing Options on the UI thread despite this
                    // method's own doc comment promising it never blocks the tab from opening
                    // (found live, 2026-08-08, chasing an Options freeze during a real engine
                    // crash storm). Bound the wait and kill the process if it overruns so the
                    // device pickers always degrade to empty instead of hanging.
                    var outputTask = p.StandardOutput.ReadToEndAsync();
                    if (!outputTask.Wait(5000))
                    {
                        try { p.Kill(); } catch { }
                    }
                    p.WaitForExit(1000);
                    string output = outputTask.Status == TaskStatus.RanToCompletion ? outputTask.Result : string.Empty;
                    foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        result.Add(line);
                }
            }
            catch
            {
                // Best-effort only -- empty list on any failure.
            }
            return result;
        }

        // Connect timeout is short and deliberate: on loopback, "nothing listening" refuses the
        // connection almost instantly, so this only ever waits meaningfully long when a session
        // really is up and about to answer. Read timeout is generous (a fresh device enumeration
        // can briefly queue behind whatever run_radio itself is doing with AUDIO_HOST_LOCK).
        // Returns null (never throws, never returns empty-for-"nothing listening" -- empty is
        // reserved for "connected and it really has no devices") so ListDevices can tell "ask the
        // spawn-a-process fallback instead" apart from "control server answered with zero devices".
        private static List<string> TryListDevicesViaControlPort(string controlCommand)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(IPAddress.Loopback, ControlPort).ObserveFault();
                    if (!connectTask.Wait(300) || !client.Connected) return null;

                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = 1000;
                        stream.ReadTimeout = 5000;
                        byte[] cmd = System.Text.Encoding.ASCII.GetBytes(controlCommand + "\n");
                        stream.Write(cmd, 0, cmd.Length);

                        var result = new List<string>();
                        using (var reader = new StreamReader(stream, System.Text.Encoding.ASCII))
                        {
                            string line;
                            while ((line = reader.ReadLine()) != null)
                                result.Add(line);
                        }
                        return result;
                    }
                }
            }
            catch
            {
                // Nothing listening (no session running), or it timed out/dropped mid-response --
                // either way, fall back to the spawn-a-process path rather than failing outright.
                return null;
            }
        }

        // Best-effort "stop transmitting NOW" for the unhandled-exception path (Program.cs,
        // audit finding 2, 2026-08-27). After an unhandled UI exception Jimmy's own state is
        // unreliable, so this deliberately does NOT go through the live WsjtxClient / ordered
        // dispatcher -- it opens a fresh raw socket straight to the engine's fixed control port
        // and sends one HALT_TX line, bounded hard so a hung/absent engine can't stall the
        // crash dialog. Whatever the engine was transmitting (an active CQ or QSO over) stops
        // at the next slot boundary instead of continuing while the operator reads the dialog.
        //
        // Read-only audit finding 1, 2026-08-27: returning true merely because the bytes were
        // written was wrong -- a write landing in the socket buffer is not proof the engine
        // received, parsed, or acted on it. Now returns true ONLY after reading back
        // EngineHost's explicit "OK" line (its HALT_TX handler's response -- see
        // run_control_server in EngineHost/src/main.rs). A missing, malformed, or "ERR"
        // response, a closed connection, or a read timeout all mean "not confirmed" -> false,
        // so the crash dialog only tells the operator TX was halted when it really was. Every
        // step stays hard-bounded (500 ms connect, 500 ms write, 500 ms read) so a hung or
        // absent engine can never stall the crash handler -- the crash path's own best-effort
        // behavior is preserved: it ignores the return value on the fatal-background path and
        // only softens the dialog wording on the UI path.
        public static bool TryEmergencyHaltTx() => TryEmergencyHaltTx(ControlPort);

        // Item 5 (test-infra stabilisation, 2026-09-02): endpoint-taking overload so the
        // EmergencyHaltTx confirmation test can drive this against its own StubEngineHost's
        // ephemeral port instead of the fixed 58239. Production always calls the no-arg entry
        // point above -- behaviour is byte-identical.
        internal static bool TryEmergencyHaltTx(int controlPort)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(IPAddress.Loopback, controlPort).ObserveFault();
                    if (!connectTask.Wait(500) || !client.Connected) return false;
                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = 500;
                        stream.ReadTimeout = 500;
                        byte[] cmd = System.Text.Encoding.ASCII.GetBytes("HALT_TX\n");
                        stream.Write(cmd, 0, cmd.Length);
                        stream.Flush();

                        // One short bounded line read -- ReadByte honors ReadTimeout and throws
                        // IOException on expiry, which the catch below turns into false. Cap the
                        // length defensively so a chatty/garbled peer can't make this loop long.
                        var sb = new StringBuilder();
                        int b;
                        while (sb.Length < 64 && (b = stream.ReadByte()) != -1)
                        {
                            if (b == '\n') break;
                            if (b != '\r') sb.Append((char)b);
                        }
                        return sb.ToString().Trim() == "OK";
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        // How long to wait for the killed process (and, via its own Job Object, its child
        // rigctld) to actually release its COM port and rigctld TCP port before Stop() returns.
        private const int StopWaitMs = 3000;

        // Terminates the engine host process this client started. Never touches any other
        // process -- same "only clean up what I started" discipline as RigctldClient.StopBundled.
        // Waits for real OS-level exit (bounded) rather than firing Kill() and returning
        // immediately: ApplyEngineMode() disposes the old client and Launches a new one back to
        // back on the SAME COM port and rigctld port whenever radio settings are re-saved while
        // staying in JimmyNative mode. Kill() only requests termination -- without waiting, the
        // old process (and the child rigctld it owns) can still be holding the exclusive serial
        // port when the new one tries to open it, so the new engine's CAT link silently fails
        // and it falls back to no real control, with nothing surfacing the failure. Found live,
        // 2026-08-06: TX audio stayed on the radio's front mic even after CAT-mode tests passed
        // and settings looked correct, which a lost race here fully explains.
        // Logbook migration Phase 4 (the Nexus desktop's lifecycle): the radio/audio part of
        // Launch's command line, as APPLY_SETTINGS JSON -- the SAME conditions as the
        // "--rig-*"/"--ptt-*"/"--device" arguments above, and EngineHost's own parse_args defaults
        // wherever Launch passes nothing (receive-only mode passes no radio argument at all).
        // Applied live, Nexus's radio loop rebuilds CAT and reopens audio itself on its next tick.
        internal static string BuildApplySettingsJson(RadioSettings radio, string audioIn, string audioOut)
        {
            uint rigModel = 0, baud = 38_400;
            string rigPort = "", ptt = "vox", pttSerial = "", split = "none";
            int rigctldPort = 4532;
            bool plainSsb = false, dontSetMode = false, dataSource = false;
            if (radio != null && radio.Mode == RadioControlMode.HamlibRigctld)
            {
                if (!string.IsNullOrWhiteSpace(radio.RigModel)) uint.TryParse(radio.RigModel.Trim(), out rigModel);
                if (!radio.UseExternalRigctld && !string.IsNullOrWhiteSpace(radio.ComPort)) rigPort = radio.ComPort;
                if (!radio.UseExternalRigctld && !string.IsNullOrWhiteSpace(radio.BaudRate) && !uint.TryParse(radio.BaudRate.Trim(), out baud)) baud = 38_400;
                ptt = (radio.PttEnabled ? radio.PttMethod : PttMethod.Vox).ToCliString();
                rigctldPort = radio.RigctldPort;
                plainSsb = radio.TxMode == RadioTxMode.Usb;
                dontSetMode = radio.TxMode == RadioTxMode.None;
                dataSource = radio.PttDataSource;
                if (!string.IsNullOrWhiteSpace(radio.PttSerialPort)) pttSerial = radio.PttSerialPort;
                if (radio.SplitMode != RadioSplitMode.None) split = radio.SplitMode.ToString().ToLowerInvariant();
            }
            return JsonSerializer.Serialize(new
            {
                audioIn = audioIn?.Trim() ?? "", audioOut = audioOut?.Trim() ?? "",
                rigModel, rigConn = "serial", rigPort, rigAddr = "", rigBaud = baud, pttMethod = ptt,
                rigctldPort, plainSsbDataModes = plainSsb, dontSetMode, pttDataSource = dataSource,
                pttSerialPort = pttSerial, splitMode = split,
            });
        }

        // Sends APPLY_SETTINGS to this running engine. True only on its "OK".
        public bool ApplySettingsLive(RadioSettings radio, string audioIn, string audioOut) =>
            !LogbookOnly && SendControlLine("APPLY_SETTINGS " + BuildApplySettingsJson(radio, audioIn, audioOut));

        // Nexus's internet time check on the running engine. True only on its "OK".
        public bool SetClockCheckLive(bool on) => SendControlLine("SET_CLOCK_CHECK " + (on ? "on" : "off"));
        public bool SetLogSpaceWeatherLive(bool on) => SendControlLine("SET_LOG_SPACE_WX " + (on ? "on" : "off"));
        public bool SetStationPowerLive(int watts, bool ampInline) =>
            SendControlLine($"SET_STATION_POWER {Math.Max(0, watts)} {(ampInline ? "on" : "off")}");

        // The operator's licence class on the running engine, which stops transmitting first and
        // does not start again by itself. "" = no lockout. True only on its "OK".
        public bool SetLicenseClassLive(string engineClass) =>
            SendControlLine("SET_LICENSE_CLASS " + (string.IsNullOrWhiteSpace(engineClass) ? "open" : engineClass.Trim()));

        private bool SendControlLine(string line)
        {
            if (!Running) return false;
            try
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(IPAddress.Loopback, ControlPort).ObserveFault();
                    if (!connectTask.Wait(1000) || !client.Connected) return false;
                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = 1000;
                        stream.ReadTimeout = 5000;
                        byte[] cmd = Encoding.UTF8.GetBytes(line + "\n");
                        stream.Write(cmd, 0, cmd.Length);
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                            return reader.ReadLine()?.Trim() == "OK";
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        // The session token this process was launched with -- SHUTDOWN only obeys its owner.
        private string _sessionToken = "";

        // Logbook migration Phase 4: stop the engine the way the Nexus desktop quits -- SHUTDOWN
        // takes the transmitter off the air through the radio loop itself (and waits for the
        // loop to confirm it has unkeyed), puts any Nexus logbook changes on disk, answers, and
        // exits. True when that answer came back; the caller then only waits for the exit.
        private bool TryGracefulShutdown()
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(IPAddress.Loopback, ControlPort).ObserveFault();
                    if (!connectTask.Wait(300) || !client.Connected) return false;
                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = 1000;
                        // Up to 3 s for the radio loop to unkey, plus the logbook save when there is one.
                        stream.ReadTimeout = 8000;
                        byte[] cmd = System.Text.Encoding.ASCII.GetBytes("SHUTDOWN " + _sessionToken + "\n");
                        stream.Write(cmd, 0, cmd.Length);
                        using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8))
                        {
                            string reply = reader.ReadLine();
                            return reply != null && reply.StartsWith("{");
                        }
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public void Stop()
        {
            _stopping = true;
            try
            {
                if (_process != null && !_process.HasExited)
                {
                    // Graceful first (Phase 4); Kill only when that did not end the process.
                    if (TryGracefulShutdown() && _process.WaitForExit(StopWaitMs))
                        return;
                    _process.Kill();
                    // Found live, 2026-08-10, auditing against production: WaitForExit's own
                    // return value (did it actually exit within StopWaitMs, or time out) was
                    // never checked -- silently defeating this method's own documented purpose
                    // above (waiting for the real OS-level exit so a following Launch() doesn't
                    // race the old process for the same serial/rigctld port). If it times out,
                    // that race is still possible and nothing would ever have known.
                    bool exited = _process.WaitForExit(StopWaitMs);
                    if (!exited)
                        LastError = $"jimmy-engine-host did not exit within {StopWaitMs}ms after being killed -- a following Launch() may race it for the same serial port.";
                }
            }
            catch
            {
                // Best-effort shutdown -- matches RigctldClient.StopBundled's tolerant style.
            }
            finally
            {
                _process?.Dispose();
                _process = null;
            }
        }

        public void Dispose() => Stop();
    }
}
