//to-do
//- 
//
//NOTE CAREFULLY: Several message classes require the use of a slightly modified WSJT-X program.
//Further information is in the README file.

using System;
//using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WsjtxUdpLib.Messages;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    public partial class WsjtxClient : IDisposable
    {
        public Controller ctrl;
        // View seams (Phase 2.3/2.4 first wave) -- currently just point at ctrl (Controller
        // implements all three), but let ShowStatus/ShowQueue/ShowLogged stop touching ctrl's
        // controls directly. Kept alongside `ctrl` rather than replacing it outright: most of
        // WsjtxClient's ~450 other ctrl. touches are not migrated yet (see modernization plan).
        public IJimmyStatusView StatusView;
        public IJimmyQueueView QueueView;
        public IJimmyLogView LogView;
        public bool altListPaused = false;

        // Stage A6 (migration roadmap): cuts the queue/ranking/display/award consumers
        // over to ClassificationEngine's computed output. LogbookDb() (parameterless)
        // already respects JIMMY_TEST_DB_PATH (see LogbookDb.cs), so this is safe under
        // the replay test harness without any special-casing here. Held open for
        // WsjtxClient's whole lifetime -- disposed in Dispose() -- rather than opened
        // per-decode, since decodes can arrive many-at-once per FT8/FT4 cycle and
        // per-decode connection open/close would be wasteful; LogbookDb runs WAL mode
        // (LogbookDb.cs's InitSchema), which is safe for a persistent reader alongside
        // the app's existing short-lived writer connections elsewhere.
        //
        // _classificationEngine is constructed lazily (on first decode, not in this
        // constructor) because it needs `lookupManager`, which Controller doesn't
        // assign onto this instance until after WsjtxClient's own constructor returns
        // (Controller.cs, right after `new WsjtxClient(...)`) -- capturing it here
        // would freeze in a still-null reference. By the time any decode actually
        // arrives, Controller's startup sequence has long since finished.
        // ClassificationEngine only reads (HasWorkedBefore/HasWorkedDxcc).
        private readonly ILogbookReader _logbookDb = LogbookFactory.Open();
        private ClassificationEngine _classificationEngine;
        private ClassificationEngine Classifier => _classificationEngine ?? (_classificationEngine = new ClassificationEngine(_logbookDb, lookupManager));
        // udpClient/ipAddress/multicast (the classic UDP receive-socket's own identity) and
        // WsjtxProtocolAdapter itself were removed 2026-08-18 -- nothing left ever opens a UDP
        // socket, in production or in test mode. `port` stays: it is still genuinely read
        // (Controller.ApplyEngineMode's own jimmyPort) to build the real engine host's
        // --jimmy-addr argument -- see NativeEngineClient.Launch's own comment on why that
        // outbound WSJT-X-protocol announce itself was NOT touched in this pass (a separate,
        // Rust/EngineHost-side question flagged for the project owner, not a C#-side transport
        // question).
        public int port;
        public bool debug;
        public string pgmName;
        public string pgmVer;
        public bool diagLog = false;
        public bool cqPaused = true;
        public int offsetLoLimit = 300;
        public int offsetHiLimit = 2800;
        public bool useRR73 = false;                //applies to non-FT4 modes

        internal string nl = Environment.NewLine;

        private List<string> supportedModes = new List<string>() { "FT8", "FT4", "FT2" };

        public int maxPrevTo = 2;
        public int maxPrevPotaTo = 4;
        public int maxAutoGenEnqueue = 4;
        public bool suspendComm = false;
        // Operator continent as a 2-letter code (AF/AN/AS/EU/NA/OC/SA), or null = "not
        // specified" (the fallback -- ClassificationEngine only compares continents when BOTH
        // sides are known, so a null here preserves the conservative "not DX" default).
        public string myContinent = null;
        public string myCall = null, myGrid = null;

        // Accepts only a valid 2-letter continent code (case-insensitive, trimmed); anything
        // else -- a blank, a friendly name accidentally written into the ini, a typo -- becomes
        // null ("not specified"). Used on the ini read path so a hand-edited value can never
        // reach classification as something meaningless.
        public static readonly string[] ContinentCodes = { "AF", "AN", "AS", "EU", "NA", "OC", "SA" };
        public static string NormalizeContinent(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string c = raw.Trim().ToUpperInvariant();
            return System.Array.IndexOf(ContinentCodes, c) >= 0 ? c : null;
        }
        public bool cmdPrompts = true;
        public bool tuning = false;
        // new: optional INI-controlled order for call-waiting row fields.
        public List<string> callWaitingRowOrderFields = new List<string> { "tag", "pri", "country", "callp", "snr", "distAz" };
        // Optional INI-controlled order for Raw Decodes row fields. Callsign first by
        // default (not just embedded inside "message") so first-letter type-ahead jump
        // in the Raw Decodes list actually lands on a callsign instead of always hitting
        // "T" from the TX1:/TX2: side label every row used to start with.
        public List<string> rawDecodeRowOrderFields = new List<string> { "callsign", "side", "tag", "message", "snr", "grid", "country", "distAz" };

        private StreamWriter logSw = null;
        private bool settingChanged = false;
        // T15 fix, 2026-08-23: best-known location facts (country/continent/distance/azimuth)
        // seen so far this band session, per callsign -- see MergeBandSessionLocation's own call
        // site (ProcessDecodeMsg) for the full defect this guards against. Cleared on confirmed
        // band change (ClearCalls(true)), never on Halt -- band-session-scoped by design.
        private readonly Dictionary<string, ClassifiedCall> _bandSessionLocationCache =
            new Dictionary<string, ClassifiedCall>(StringComparer.OrdinalIgnoreCase);

        // Merges `fresh` (this decode's own newly computed classification) against whatever
        // this band session already knows about `call`, IN PLACE: a field fresh could not
        // resolve (Country/Continent empty, Distance/Azimuth still -1 -- ClassifiedCall's own
        // "unknown" sentinels, see that class's own comment) is filled in from the cache instead
        // of being left/rendered as unknown; a field fresh DID resolve updates the cache for next
        // time. Never downgrades a known fact to unknown, and never blocks a genuinely fresher
        // resolved value from taking over.
        private void MergeBandSessionLocation(string call, ClassifiedCall fresh)
        {
            if (string.IsNullOrEmpty(call) || fresh == null) return;

            _bandSessionLocationCache.TryGetValue(call, out ClassifiedCall known);

            bool freshHasGeo = fresh.Distance >= 0 && fresh.Azimuth >= 0;
            if (freshHasGeo)
            {
                // A newly resolved geo fact is always the freshest truth (a station can move
                // grids between decodes, however rare) -- update the cache rather than merge.
            }
            else if (known != null && known.Distance >= 0 && known.Azimuth >= 0)
            {
                fresh.Distance = known.Distance;
                fresh.Azimuth = known.Azimuth;
            }

            if (string.IsNullOrEmpty(fresh.Country) && known != null && !string.IsNullOrEmpty(known.Country))
                fresh.Country = known.Country;
            if (string.IsNullOrEmpty(fresh.Continent) && known != null && !string.IsNullOrEmpty(known.Continent))
                fresh.Continent = known.Continent;

            if (freshHasGeo || !string.IsNullOrEmpty(fresh.Country) || !string.IsNullOrEmpty(fresh.Continent))
            {
                _bandSessionLocationCache[call] = new ClassifiedCall
                {
                    Distance = fresh.Distance,
                    Azimuth = fresh.Azimuth,
                    Country = fresh.Country,
                    Continent = fresh.Continent,
                };
            }
        }

        // internal (not private): T15 regression coverage exercises the merge logic directly --
        // driving it through the full ProcessDecodeMsg admission pipeline (period gating,
        // weak-signal floor, DX-only filters, blocked-call tracking, etc.) would make the test
        // fragile against unrelated admission-gate changes when the actual behavior under test
        // is the merge semantics themselves, which this call reaches identically to the real
        // ProcessDecodeMsg call site.
        internal void TestMergeBandSessionLocation(string call, ClassifiedCall fresh) => MergeBandSessionLocation(call, fresh);

        internal Dictionary<string, EnqueueDecodeMessage> callDict = new Dictionary<string, EnqueueDecodeMessage>();
        internal Queue<string> callQueue = new Queue<string>();
        private readonly WinFormsNowBatchScheduler _nowBatchScheduler = new WinFormsNowBatchScheduler();

        // After the main window has closed: nothing of this client may run on. A profile switch
        // (Controller.SwitchProfileInPlace) keeps the program going for a new window, so a timer
        // left ticking here would reach a closed window -- stop and dispose them all, and cancel
        // pending speech.
        internal void StopTimersForClose()
        {
            Controller.StopAllTimers(this);
            _nowBatchScheduler.Dispose();
            Sounds?.Stop();
        }
        internal List<string> sentReportList = new List<string>();
        // 2026-09-26: the report value we actually TRANSMITTED to each call (dB), from the engine's
        // own outgoing message -- what the log's rst_sent must record. Kept in lockstep with
        // sentReportList (cleared/removed at the same points).
        internal Dictionary<string, int> sentReportDb = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal List<string> sentCallList = new List<string>();
        internal Dictionary<string, List<EnqueueDecodeMessage>> allCallDict = new Dictionary<string, List<EnqueueDecodeMessage>>();            //all calls to this station plus CQs (and replies: grids) processed
        internal Dictionary<string, int> timeoutCallDict = new Dictionary<string, int>();    //calls sent to myCall immed after timeout
        private List<string> blockList = new List<string>();
        internal List<string> unwantedCqList = new List<string>();      //caller is unwanted directed CQ
        private List<EnqueueDecodeMessage> _rawDecodeHistory = new List<EnqueueDecodeMessage>();
        // Retained display snapshots for advanced TX1/TX2 lists.
        // Only rebuilt by AddCall (for that call's side) and global clears.
        // Never rebuilt by RemoveCall/TrimCallQueue so the display persists across
        // opposite-side decode periods.
        private List<string> _tx1SnapshotRows  = new List<string>();
        private List<string> _tx1SnapshotCalls = new List<string>();
        private List<CallCategory> _tx1SnapshotCategories = new List<CallCategory>();
        private List<string> _tx2SnapshotRows  = new List<string>();
        private List<string> _tx2SnapshotCalls = new List<string>();
        private List<CallCategory> _tx2SnapshotCategories = new List<CallCategory>();
        // Per-side "stay suppressed" latch for ShowAdvancedQueue's Tx-side clearing (see its own
        // comment) -- true (even/tx1 or odd/tx2) once that side has been cleared for being our
        // live Tx slot, and stays true across any number of later full-rebuild calls until a
        // genuinely fresh decode for that same side arrives via AddCall.
        private bool _evenSideHeld;
        private bool _oddSideHeld;
        // Maps each normal-list display row index to its true callQueue position.
        // Rebuilt by ShowQueue whenever callInProg is filtered from the visible rows.
        private List<int> _callListBoxQueueIndices = new List<int>();
        internal bool _lastAddCallCategoryPlayed;
        private Dictionary<string, DateTime> _wantedAnywhereAlertTimes   = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, DateTime> _oppositePeriodAlertTimes    = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, DateTime> _awardAlertTimes             = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private const int WantedAnywhereAlertCooldownSecs  = 30;
        internal const int OppositePeriodAlertCooldownSecs  = 45;
        internal const int AwardAlertCooldownSecs           = 30;
        private bool txEnabled = false;
        private bool wsjtxTxEnableButton = false;
        private bool transmitting = false;
        // Read-only external view of `transmitting`, for callers (Controller.cs's Escape
        // handler) that need to know whether there was actually anything to halt before
        // announcing that Tx was halted -- see that handler's own comment.
        public bool IsTransmitting => transmitting;
        // Tracks `transmitting` across ShowStatus() calls specifically (not the same as
        // DirectApplyStatus's own local transmittingChanged, which only covers Direct mode) --
        // lets ShowStatus() detect "this is the first render right after Tx ended" so it can
        // avoid announcing a just-unsuppressed TX1/TX2 side's count as "0 available stations"
        // before that side has had a chance to actually reflect the real queue. See
        // WsjtxClient.Display.cs's ShowStatus() for the consuming logic.
        private bool _wasTransmittingLastShowStatus = false;
        private bool decoding = false;
        private string mode = "";
        private bool modeSupported = true;
        internal bool txFirst = false;
        internal int? trPeriod = null;       //msec
        private ulong dialFrequency = 0;
        private int? bandIdx = null;

        // Self-sufficiency plan: BandUp/BandDown are RELATIVE (current band +/- 1), unlike the
        // Alt+1-0 direct-band hotkeys (SelectBand), which are absolute and don't care whether
        // bandIdx is current. Under Jimmy Native + a real CAT-controlled radio, bandIdx only
        // updates once a full round-trip confirms it (retune -> radio physically moves -> the
        // engine's next poll cycle reads the new frequency -> next Status message -> line ~743
        // updates bandIdx) -- typically a few seconds. Without tracking a pending target
        // separately, a second Alt+PageUp pressed before that round-trip completes recomputes
        // from the SAME stale bandIdx and just re-requests the same band again, which reads as
        // "the hotkey did nothing" (confirmed live, 2026-08-07: Alt+1-0 "fire right away" while
        // Alt+PageUp "will do nothing for a while"). Tracks the last REQUESTED index so repeated
        // presses can keep advancing optimistically; cleared the moment a real confirmed bandIdx
        // arrives (line ~743) so it never drifts from reality for long.
        private int? _pendingBandIdx = null;
        // The key (if any) that asked for the pending band change / the running slot analysis:
        // carried over to their late announcements, so Notification History names the key and
        // the speech queue treats them as a key's answer (2026-10-01).
        private string _bandChangeOrigin;
        private string _slotAnalysisOrigin;
        internal static readonly IReadOnlyList<int> BandMeters = new[] { 160, 80, 60, 40, 30, 20, 17, 15, 12, 10, 6 };
        private List<int> bands = new List<int>(BandMeters);
        // Read-only view for Options > Frequencies (OptionsDlg.cs) -- index-aligned with
        // freqsDict's own per-mode lists and FrequencySettings' override arrays.
        internal IReadOnlyList<int> BandsMeters => bands;
        // In kHz, to the tenth. Only the fallback until the engine's FT_BANDPLAN answer arrives
        // (2026-12-26): Nexus's own stock tables at v1.27.0-beta.1, 60 m FT8 its US channel (the
        // dial Nexus keeps when it cannot tell the call's country). 0 = no dial: Nexus has no
        // 160 m or 60 m FT4 dial, and Jimmy's old ones (1840, 5357) sat on the FT8 dials.
        private Dictionary<string, List<decimal>> freqsDict = new Dictionary<string, List<decimal>>(){
            {"FT8", new List<decimal>(){ 1840, 3573, 5371.5m, 7074, 10136, 14074, 18100, 21074, 24915, 28074, 50313 }},
            {"FT4", new List<decimal>(){ 0, 3575, 0, 7047.5m, 10140, 14080, 18104, 21140, 24919, 28180, 50318 }},
            // FT2 (2026-12-22): Nexus's FT2 plan (bandplan.rs ft2_band_plan, from Decodium).
            {"FT2", new List<decimal>(){ 1843, 3578, 5360, 7062, 10144, 14084, 18108, 21144, 24923, 28184, 50316 }}};
        // Nexus's own dial for each band and mode (FT_BANDPLAN, its 60 m rule applied to this
        // station's call), index-aligned with `bands`; 0 where Nexus has none.
        private readonly Dictionary<string, decimal[]> _nexusFtDials = new Dictionary<string, decimal[]>();

        // A band's default dial for an FT mode: Nexus's, else the built-in one.
        internal decimal DefaultFtKHz(string ftMode, int bandIdx)
        {
            if (_nexusFtDials.TryGetValue(ftMode, out var n) && bandIdx >= 0 && bandIdx < n.Length && n[bandIdx] > 0) return n[bandIdx];
            return freqsDict.TryGetValue(ftMode, out var b) && bandIdx >= 0 && bandIdx < b.Count ? b[bandIdx] : 0;
        }

        // Read-only view for Options > Frequencies -- the default dials (Nexus's when known) a
        // default row shows and Reset this band / Reset all frequencies put back.
        internal IReadOnlyDictionary<string, IReadOnlyList<decimal>> FreqsDictDefaults =>
            freqsDict.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<decimal>)Enumerable.Range(0, kv.Value.Count).Select(i => DefaultFtKHz(kv.Key, i)).ToList());

        // The engine's FT_BANDPLAN answer: "OK FT8:160m=1.840000;...|FT4:...|FT2:...". Default
        // rows then follow it.
        internal void ApplyNexusFtBandPlan(string resp)
        {
            if (resp == null || !resp.StartsWith("OK ")) return;
            foreach (string mode in resp.Substring(3).Split('|'))
            {
                int colon = mode.IndexOf(':');
                if (colon <= 0) continue;
                string name = mode.Substring(0, colon);
                if (!freqsDict.ContainsKey(name)) continue;
                var dials = new decimal[bands.Count];
                foreach (string row in mode.Substring(colon + 1).Split(';'))
                {
                    string[] kv = row.Split('=');
                    if (kv.Length != 2 || !kv[0].EndsWith("m") || !int.TryParse(kv[0].TrimEnd('m'), out int meters)) continue;
                    int idx = bands.IndexOf(meters);
                    if (idx >= 0 && decimal.TryParse(kv[1], System.Globalization.NumberStyles.AllowDecimalPoint,
                            System.Globalization.CultureInfo.InvariantCulture, out decimal mhz) && mhz > 0)
                        dials[idx] = Math.Round(mhz * 1000m, 1);
                }
                _nexusFtDials[name] = dials;
            }
            var freq = ctrl.Frequencies;
            for (int i = 0; i < freq.Bands.Length; i++)
            {
                foreach (var e in freq.Bands[i])
                    if (e.IsDefault && DefaultFtKHz(e.Mode, i) is decimal d && d > 0) e.FreqKHz = d;
                // A default row for a mode with no dial on this band (FT4 160 m, 60 m) goes.
                freq.Bands[i].RemoveAll(e => e.IsDefault && DefaultFtKHz(e.Mode, i) <= 0);
                freq.Bands[i].Sort((a, b) => a.FreqKHz.CompareTo(b.FreqKHz));
            }
            DebugOutput($"{Time()} [BANDPLAN] Nexus FT dials: 40m FT4 {DefaultFtKHz("FT4", 3)}, 60m FT8 {DefaultFtKHz("FT8", 2)} kHz");
        }
        private UInt32 txOffset = 0;
        // RX audio offset (Hz) read back from the engine's SNAPSHOT every Direct poll (0 until
        // the first snapshot). Companion to txOffset above -- both are the read-back for the
        // accessible Rx/Tx frequency controls (announce, Tx<->Rx exchange, Set Tx frequency,
        // Tx nudge); Jimmy moves them only through DirectSetTxOffset / DirectSetRxOffset.
        private UInt32 rxOffset = 0;
        // Engine's own "Hold Tx Freq" state from SNAPSHOT -- informational only (Jimmy always
        // passes REPLY dxFreqHz=null and owns every offset move itself, so this never changes
        // Jimmy's behavior); surfaced by the announce hotkey / support report.
        private bool engineHoldTxFreq = false;
        // Set true when the operator has manually moved the Tx frequency for the current CQ /
        // QSO (any of the manual frequency hotkeys). While true, automatic "Best free
        // frequency" selection is suppressed -- Jimmy will not pick a different slot out from
        // under the operator mid-contact. Cleared on Halt, QSO completion/reset, band change,
        // mode change, and whenever the operator re-selects "Best free frequency" in Options.
        // Only meaningful when TxFreqMode == BestFree (the other modes never auto-pick anyway).
        private bool _manualFreqThisQso = false;

        // Operator finding, 2026-09-13 (KF8TOZ live session): the "Working {Callsign}" QsoStarted
        // clause is documented as "shown once, when Jimmy decides to reply to callInProg" -- but
        // the code that set replyFromInProg=true ran on EVERY reply to the SAME ongoing contact
        // (the roger-report reply, not just the initial one), so it announced "Working KF8TOZ"
        // a second time moments before the QSO logged, sounding like a duplicated notification.
        // Scoped exactly like _manualFreqThisQso above -- reset in SetCallInProg whenever
        // callInProg actually changes, so it is a genuine one-shot per contact, not per-reply.
        private bool _qsoStartedAnnouncedForCall = false;

        // Read-only audit finding 3, 2026-08-27: rapid Tx/Rx nudge presses must ACCUMULATE even
        // while earlier SET_TX_OFFSET / SET_RX_OFFSET commands are still in flight -- three +60
        // presses from 1500 must target 1560, 1620, 1680, not 1560 three times. txOffset/rxOffset
        // only update from a confirmed SNAPSHOT, so basing the next nudge on them alone made every
        // press in a burst read the same stale value. These hold the last REQUESTED (not yet
        // confirmed) offset, so a burst chains off itself; the in-flight counters clear them back
        // to null once every request in the burst has settled, resynchronizing the next nudge to
        // the engine's confirmed SNAPSHOT value (txOffset/rxOffset). Cleared on any failure path
        // too (see ApplyManualTxOffset/ApplyManualRxOffset) so pending state can never permanently
        // drift from the engine. UI-thread-only, like txOffset/rxOffset -- both the nudge hotkeys
        // and the marshaled Direct completion callbacks run there, so no locking is needed.
        private int? _pendingTxOffsetHz;
        private int? _pendingRxOffsetHz;
        private int _txOffsetRequestsInFlight;
        private int _rxOffsetRequestsInFlight;

        // ── QSO STATE: three lifetimes, three teardowns ──────────────────────────────────────
        // The state below splits into three scopes, each with ONE canonical reset (2026-08-31 --
        // before that the resets were open-coded, and drifting, at ~13 sites):
        //   1. Call QUEUE + per-decode-cycle scratch  -> ClearCalls()        (callQueue, callDict,
        //      decodeNum, the decode timers).
        //   2. The CONTACT (one QSO attempt)          -> EndContact(reason)  (callInProg + the
        //      last-command / last-Tx-text / per-attempt-cycle fields + the _contactEpoch bump;
        //      see EndContact's own comment for the per-reason table).
        //   3. The BAND SESSION (what we learned parked on this band+mode) -> ResetBandSession()
        //      (logList, the decode-history dicts, sent/report lists, the grid cache).
        // A confirmed band change, a tier switch, and ResetOpMode run all three (the "canonical
        // trio"). An operator abort / give-up / completed QSO run only EndContact. A Tx-period
        // tweak runs only ClearCalls. Halt runs none of them (it stops TX, it doesn't end the QSO).
        // A contest message by Nexus's reading: a CQ TEST / CQ RU, or a Field Day exchange. The other
        // contest exchanges the old text check knew (559 TX, R 559 0021, ...) carry no sender in
        // Nexus's reading, so ProcessDecodeMsg's null deCall already turns them away, as it did.
        internal static bool IsContestMessage(SemanticDecode s) =>
            s != null && ((s.IsCq && (s.CqTarget == "TEST" || s.CqTarget == "RU"))
                || string.Equals(s.Kind, "fieldDay", StringComparison.Ordinal));

        private string replyCmd = null;     //"reply to" cmd last sent (REPLY text); null = not replying
        private string curCmd = null;       //cmd last issued -- a REPLY text or a CQ
        private EnqueueDecodeMessage replyDecode = null;   //the decode replyCmd/curCmd derived from
        // Phase C (2026-09-14): curCmd's identity/kind, captured the SAME moment curCmd is set
        // -- either borrowed directly from the real decode it replies to (which already
        // carries its own canonical .Semantic from ingress, Phase B) or synthesized for a CQ
        // Jimmy built itself (Jimmy already knows exactly what it constructed). Every reader
        // that used to re-derive this by calling WsjtxMessage.DeCall()/IsCQ() on curCmd's TEXT
        // reads this instead, and it is cleared everywhere curCmd itself is cleared.
        private SemanticDecode _curCmdSemantic = null;
        public string callInProg = null;    //the station this contact is working; null = no contact
        // Monotonic "the current contact is no longer the one an in-flight async command belongs
        // to" counter. Explicitly bumped (Interlocked.Increment) at each point a contact/context
        // deliberately ends:
        //  - CancelQso() -- operator abort (AbortContact / Escape / Alt+H / Ctrl+W), a retune,
        //    the engine-restart interrupt, and the post-QSO CALL_CQ re-arm;
        //  - the confirmed-band-change handler (WsjtxClient.Direct.cs);
        //  - the tier-switch handler (WsjtxClient.Protocol.cs);
        //  - every HALT_TX send (DirectSendHaltTx / HaltTxAndWaitForShutdown) -- bare safety
        //    halts (high-SWR, the runaway-Tx backstop) that stop TX without clearing callInProg.
        // Deliberately NOT bumped inside SetCallInProg: that also runs during
        // ConnectDirectEngine's own startup sequence, whose DirectSetTier / DirectSetFrequency /
        // DirectSetTxEnabled callbacks legitimately capture this epoch and must not be
        // invalidated out from under themselves.
        //
        // Every TX-arming path captures it before sending and re-checks at completion:
        //  - ReplyTo / SetupCq (WsjtxClient.cs) around their DirectSendReply / DirectSendCq calls;
        //  - DirectSendReply / DirectSendCq / DirectSetTxEnabled(true) / DirectSetTuning(true)
        //    (WsjtxClient.Direct.cs).
        // A callback whose captured value no longer matches belongs to a contact/band/mode this
        // session has moved on from -- its "OK" must not be allowed to re-arm TX or resurrect
        // callInProg / curCmd / replyCmd.
        //
        // Replaces the two earlier single-purpose guards this unifies: _bandSessionEpoch (band
        // change only, WsjtxClient-layer) and _haltGeneration (halt only, Direct-layer) -- which
        // between them left a tier switch and a WsjtxClient-layer operator abort guarded by
        // neither. Interlocked because HALT_TX bumps can originate off the UI thread
        // (HaltTxAndWaitForShutdown blocks the UI thread during shutdown); every other access is
        // UI-thread.
        private long _contactEpoch;
        // The callsign callInProg is heard working (a decode addressed to someone else), and
        // the LITERAL message it sent that station this time -- the raw payload token: a report
        // ("-15"), a roger-report ("R-15"), "RRR", "73", "RR73", or a grid. ShowStatus() reads
        // it out verbatim ("HB9GWX to W2AAS, R R 7 3") so the operator hears exactly what that
        // QSO is doing, not a "working"/"signing with" paraphrase. Captured in ProcessDecodeMsg
        // (before AddAllCallDict's own to-me-or-CQ-only filter would otherwise discard the
        // decode entirely) and cleared whenever callInProg changes or replies to us again.
        private string otherPartyForCallInProg = null;
        private string otherPartyStage = null;
        // UTC of the decode that last set otherPartyForCallInProg/otherPartyStage. ShowStatus
        // only weaves the "callInProg to <peer>, <payload>" fragment in while it is still current
        // (5N0YEN live-radio audit, 2026-09-08): without this the field pinned a single "5N0YEN
        // to R6TA, 73" decode and ShowStatus glued it onto every render -- including every
        // "no response" line -- for the whole 20-call effort, long after the target had CQ'd and
        // moved to a different peer.
        private DateTime otherPartyForCallInProgUtc = default;
        // When callInProg was last heard at all (any message), for RewriteRoutineForCallInProg.
        private DateTime _callInProgHeardUtc = default;

        // When the station being called/worked was last heard calling CQ (operator, 2026-10-02):
        // the QSO line says "EA6AJW calling CQ, sending EN34" while that is current -- it used
        // to flash past only as a notification. Same freshness rule as the "to <peer>" fact;
        // cleared when the station answers us, works someone else, or callInProg changes.
        private DateTime callInProgCqUtc = default;

        // Shared target-activity unification (2026-09-11): whether the CURRENT
        // otherPartyForCallInProg/otherPartyStage fact is this ordinary path's turn to SPEAK this
        // period -- false whenever Smart Start or Station Watch already owns callInProg (their
        // own classification submits to the SAME shared tracker instead; see ProcessDecodeMsg),
        // or when the shared tracker itself says this exact fact was already announced. The
        // VISIBLE status line (otherStr in WsjtxClient.Display.cs) is deliberately UNAFFECTED by
        // this flag -- it keeps rendering the current fact unconditionally, exactly as before;
        // only the SPOKEN line (statusForSpeech) consults it.
        private bool otherPartyActivitySpeakable = false;
        // That fact is the same as the last one said for this station -- spoken with "still".
        private bool otherPartyActivityRepeat = false;
        // Test-only: precise observation of the ordinary path's own per-decode speech decision,
        // without relying on fragile string matching against the composed status line.
        internal bool TestOtherPartyActivitySpeakable => otherPartyActivitySpeakable;
        internal bool TestOtherPartyActivityRepeat => otherPartyActivityRepeat;

        // KA1BMF guard evidence counter (VP5/K5UR live incident, 2026-09-14): a big pileup-
        // running DX station can genuinely be juggling several simultaneous QSOs by hand
        // (CONFIRMED live: VP5/K5UR sent KB0UZT a report, then 30s later sent LU2NI an R-report,
        // then returned to close with KB0UZT) -- a single substantive other-party over is NOT,
        // by itself, proof the active partner has abandoned us. Counts DISTINCT other-station
        // transmit PERIODS (radio.Slot, via _directLastSlotSeen), not duplicate decodes -- a
        // period with more than one qualifying decode (should not happen post-
        // _directSeenDecodeSignatures dedup, but this is defense-in-depth) still counts as only
        // one strike. Reset to 0 the moment the partner addresses us again (same branch that
        // clears otherPartyForCallInProg, below) or callInProg changes (SetCallInProg). Compared
        // against ctrl.otherStationRepliesBeforeYielding (Options > Transmit > Smart QSO Start,
        // default 2) in the guard itself, below. Applies to BOTH manual/Enter-started QSOs and
        // Smart-Start-originated ones -- this is one shared guard, not a Smart-Start-only check
        // (see YieldActiveContactToOtherQso's own comment); it lives in that Options group only
        // because Smart Start is where a pileup interleave is most consequential, not because
        // the guard itself is scoped to it.
        private int _otherPartyOverStrikes = 0;
        private ulong? _otherPartyOverStrikeLastSlot = null;
        internal int TestOtherPartyOverStrikes => _otherPartyOverStrikes;
        internal TargetActivityTracker TestGetActivityTracker(string target) => GetActivityTracker(target);

        // One shared TargetActivityTracker per target callsign currently being narrated by any of
        // Smart Start / Station Watch / this ordinary path -- see TargetActivityTracker.cs's own
        // header. Defensively capped rather than precisely cleaned up per watcher stop/start (a
        // real band/mode/session change -- the only discontinuity that actually matters -- clears
        // it outright in ResetBandSession); a handful of stale single-target entries surviving
        // between unrelated efforts is harmless (worst case: one extra announce next time that
        // exact call comes up again, never a missed one).
        private readonly System.Collections.Generic.Dictionary<string, TargetActivityTracker> _targetActivityTrackers
            = new System.Collections.Generic.Dictionary<string, TargetActivityTracker>(StringComparer.OrdinalIgnoreCase);

        private TargetActivityTracker GetActivityTracker(string target)
        {
            if (!_targetActivityTrackers.TryGetValue(target, out var tracker))
            {
                if (_targetActivityTrackers.Count > 8) _targetActivityTrackers.Clear();
                tracker = new TargetActivityTracker();
                _targetActivityTrackers[target] = tracker;
            }
            return tracker;
        }

        private bool restartQueue = false;

        private ulong? lastDialFrequency = null;
        private string lastTxMsg = null;
        private string lastCallInProgDebug = null;
        private bool? lastTxTimeoutDebug = null;
        private string lastReplyCmdDebug = null;
        private string lastTxMsgDebug = null;
        private string lastLastTxMsgDebug = null;
        private bool lastTransmittingDebug = false;
        private bool lastRestartQueueDebug = false;
        private bool lastTxFirstDebug = false;

        private int xmitCycleCount = 0;
        private bool txTimeout = false;
        private bool newDirCq = false;
        private int specOp = 0;
        private string lCall = null;            //last call sign logged
        private string tCall = null;            //call sign being processed at timeout or completed
        private string txMsg = null;            //msg for the most-recent Tx
        internal List<string> logList = new List<string>();      //calls logged for current mode/band for this session

        // Logged calls we have since sent a fresh opening call to (grid or bare calls -- not a
        // report, roger or sign-off): a POTA activator on a new UTC day or a new park, or a
        // station picked by hand to work again. A report from one of them answers that new
        // call, so it is a new contact, not the closing exchange of the one already logged
        // (operator, 2026-12-21, KF4CCG/AA6PW across 00:00 UTC). Cleared when logged again.
        private readonly HashSet<string> _calledAgainSinceLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The contact with this station is the one already on record: logged this band and mode
        // this session, and not called again since (KC1QXL/WT8J, 2026-12-21: worked again from a
        // new park, the second contact was never logged and its reports were never kept, because
        // every "already logged" test asked only whether the CALL had been logged).
        private bool ContactOnRecord(string call) =>
            call != null && logList.Contains(call) && !_calledAgainSinceLogged.Contains(call);

        // Presentation only: the sent/received report pair captured at log time so the
        // auto-logged list can show what was exchanged on the same row as the callsign. A small
        // structured (Sent, Received) pair -- not a combined string -- so the row builder and the
        // QsoCompleted routine clause each read the value they need directly, instead of
        // re-parsing a shared "sent, rcvd" display string. Keyed by callsign, cleared in lockstep
        // with logList (ClearCalls). Never read by any machine-readable path.
        private readonly Dictionary<string, (string Sent, string Received)> _loggedReports
            = new Dictionary<string, (string Sent, string Received)>(StringComparer.OrdinalIgnoreCase);

        // 2026-09-26 (operator request): what the Auto-logged calls list SHOWS -- every contact
        // logged this Jimmy session, with its band (and mode when not FT8) and its own reports,
        // oldest first. Deliberately separate from logList: logList is also the per-band "already
        // worked" gate (re-call suppression, late RR73/73 handling, double-log guard) and MUST stay
        // cleared on a band change, or a station worked on 40m would read as worked on 20m. This
        // list is presentation only and is never cleared on a band change -- only by a restart.
        // Country/state is captured AT LOG TIME too: Country(call) reads the per-band decode
        // history (allCallDict), which a band change clears, so looking it up at display time lost
        // it for every earlier band's contacts (operator report 2026-09-27).
        // Park (2026-12-19, testers): the POTA park logged with the contact, "" when none.
        // Time, grid, frequency, distance and direction, and the callbook name (2026-12-21,
        // Options > Row Display Order > Auto-logged Row): captured at log time the same way.
        private readonly List<LoggedEntry> _sessionLogged = new List<LoggedEntry>();

        internal sealed class LoggedEntry
        {
            public string Call = "", Band = "", Mode = "", Sent = "", Received = "", Country = "", Park = "", Grid = "", Name = "";
            public DateTime TimeUtc;
            public double FreqMhz;
            public int DistKm = -1, Azimuth = -1;
        }

        // Dedup guard for a QSO logged via Direct mode's own real completion detection
        // (DirectApplyStatus's curTxMsg/callInProg/Is73orRR73 -> LogQso -> RequestLog,
        // WsjtxClient.Direct.cs/WsjtxClient.cs) -- RequestLog's own repeated-poll-tick calls
        // (Qso.TxNow can keep reporting the same completed exchange for several seconds) must
        // only actually write the database/trigger uploads once per real QSO. Keyed by the same
        // callsign/band/mode/date/time dedup key LogbookDb already uses. Until 2026-08-18 this
        // also deduped between WSJT-X's own QsoLoggedMessage/LoggedAdifMessage wire messages
        // (HandleLiveQsoLogged/HandleLiveAdifLogged, WsjtxClient.Uploads.cs) -- both removed
        // along with the rest of the classic UDP transport; this set's only remaining purpose is
        // the one above.
        // Codex Audit 03 release blocker #2 fix, 2026-08-21: was a plain HashSet<string>, whose
        // Add() claimed a dedupKey permanently the FIRST time RequestLog saw it, win or lose --
        // a failed local write left the key claimed forever, so the very next poll tick's retry
        // (Qso.TxNow repeats the same completed exchange for several seconds, see this class's
        // own comment above -- this is the NORMAL, expected re-entry path, not a rare race) found
        // ClaimLiveLoggedQso already returning false, skipped RequestLog's whole write block
        // entirely, left localWriteFailed at its default false, and fell straight into the
        // success branch: the logged sound, logList/loggedCall, and Still Need refresh all fired
        // for a QSO that had never actually been written to SQLite. Root-caused directly against
        // a real repeated-poll trace, not merely inferred from the audit. Now a dictionary: false
        // means "claimed, write attempted but not yet confirmed committed" (a transient state
        // that should never actually be observed outside the one synchronous call that sets it,
        // since ReleaseFailedLiveLoggedQsoClaim below removes it again immediately on failure --
        // kept explicit rather than folded into "absent" so a stray read mid-refactor fails loud
        // instead of silently behaving like "committed"); true means durably written. Only a
        // COMMITTED key blocks a future claim (the correct "already logged, do not repeat the
        // DB write" case) -- a released, failed key is indistinguishable from "never seen" to
        // ClaimLiveLoggedQso, so the very next retry can genuinely retry the write instead of
        // silently short-circuiting into false success.
        private readonly Dictionary<string, bool> _liveLoggedQsoKeys = new Dictionary<string, bool>();

        // Finding 2, 2026-08-28 (read-only audit): the callsign whose local logbook write was
        // ATTEMPTED and FAILED (SQLite locked, disk full, ...) on its most recent RequestLog.
        // RequestLog already releases the dedup claim and skips logList.Add on failure, so a
        // retry is possible -- but DirectApplyStatus used to clear callInProg unconditionally
        // right after LogQso, so the callInProg-gated completion branch could never re-enter to
        // retry. Now that branch keeps callInProg set while this matches, so the next poll tick
        // (curTxMsg is still the 73/RR73/RRR) re-attempts the write. Cleared on a successful
        // write and whenever callInProg moves to a different call. Null = no pending retry.
        private string _liveLogWriteFailedCall = null;

        private bool ClaimLiveLoggedQso(string dedupKey)
        {
            if (string.IsNullOrEmpty(dedupKey)) return true;
            if (_liveLoggedQsoKeys.TryGetValue(dedupKey, out bool committed) && committed)
                return false; // already durably logged -- a repeat trigger, not a failure to retry
            _liveLoggedQsoKeys[dedupKey] = false; // claim (or re-claim after a prior failed attempt)
            return true;
        }

        // Called only when a local write this call site owned actually failed -- releases the
        // claim so the next repeated-poll-tick retry (or any other later trigger) can genuinely
        // attempt the write again, rather than ClaimLiveLoggedQso permanently blocking every
        // future attempt for a QSO that was never actually saved.
        private void ReleaseFailedLiveLoggedQsoClaim(string dedupKey)
        {
            if (string.IsNullOrEmpty(dedupKey)) return;
            _liveLoggedQsoKeys.Remove(dedupKey);
        }

        // Called only once the local write actually succeeds -- marks this dedupKey durably
        // committed so a later repeat trigger for the same QSO is correctly recognized as
        // "already logged" (ClaimLiveLoggedQso returns false) instead of attempting a duplicate
        // insert or replaying success UI on top of an already-successful one.
        private void MarkLiveLoggedQsoCommitted(string dedupKey)
        {
            if (string.IsNullOrEmpty(dedupKey)) return;
            bool wasCommitted = _liveLoggedQsoKeys.TryGetValue(dedupKey, out bool c) && c;
            _liveLoggedQsoKeys[dedupKey] = true;
            if (wasCommitted) return;
            // Bounded (2026-10-12): the set used to grow for the window's whole life. A key names
            // one contact by call, band, mode and its START time, and a repeat trigger for it comes
            // within the same exchange (the completed 73 is seen for some seconds; an early-RRR
            // log is followed by its 73) -- never hundreds of contacts later. So only the oldest
            // COMMITTED keys are dropped, in the order they were committed; a claimed-but-not-
            // written key is never in this queue and is never dropped. The logbook itself still
            // refuses a second row with the same key.
            _liveLoggedQsoOrder.Enqueue(dedupKey);
            while (_liveLoggedQsoOrder.Count > LiveLoggedQsoKeysMax)
                _liveLoggedQsoKeys.Remove(_liveLoggedQsoOrder.Dequeue());
        }
        internal const int LiveLoggedQsoKeysMax = 500;
        private readonly Queue<string> _liveLoggedQsoOrder = new Queue<string>();
        // Tests: the three steps RequestLog takes, and how many keys are held.
        internal bool TestClaimLiveLoggedQso(string key) => ClaimLiveLoggedQso(key);
        internal void TestReleaseLiveLoggedQso(string key) => ReleaseFailedLiveLoggedQsoClaim(key);
        internal void TestCommitLiveLoggedQso(string key) => MarkLiveLoggedQsoCommitted(key);
        internal int TestLiveLoggedQsoKeyCount => _liveLoggedQsoKeys.Count;
        private static uint defaultAudioOffset = 1500;

        public const int maxQueueLines = 8, maxQueueWidth = 19, maxLogWidth = 9;
        private Random rnd = new Random();
        DateTime firstDecodeTime;
        internal const string spacer = "           *";
        private const int freqChangeThreshold = 200;
        private bool skipFirstDecodeSeries = true;
        // (The old wall-clock statusAnnounceTimer / _pendingStatus* batch was removed 2026-09-03:
        // routine-status SPEECH deferral is now SpeechCoordinator's job -- SpeakWhen.AfterRx,
        // released by the real end-of-decode-pass signal, not a timer. ShowStatus() renders the
        // visible line immediately every call and hands the text to the coordinator.)
        private System.Windows.Forms.Timer processDecodeTimer2 = new System.Windows.Forms.Timer();
        private System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer();
        private System.Windows.Forms.Timer statusTimer2 = new System.Windows.Forms.Timer();
        public System.Windows.Forms.Timer dialogTimer2 = new System.Windows.Forms.Timer();
        public System.Windows.Forms.Timer dialogTimer3 = new System.Windows.Forms.Timer();
        private bool _requireOffsetForActive = false;   // true after a band change; keeps CheckActive from firing before WSJT-X settles
        // Test-mode isolation gap found live, 2026-08-07: this path backs both the plain-text
        // diagnostic log (WsjtxClient.Debug.cs's SetLogFileState) and pota.txt (PotaLogTracker)
        // -- neither was ever gated by TestModeGuard the way the QSO logbook DB and radio
        // control already are, so every replay-test run with diag logging enabled wrote
        // synthetic test traffic straight into the operator's real log_<date>.txt. Same
        // JIMMY_TEST_DB_PATH signal TestModeGuard already reuses from LogbookDb -- one
        // isolated folder now covers this path too.
        internal string path = TestModeGuard.IsTestMode
            ? $"{Path.GetTempPath()}JimmyReplayTest_AppData"
            : $"{Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\\{Assembly.GetExecutingAssembly().GetName().Name.ToString()}";
        private List<int> audioOffsets = new List<int>();
        private int oddOffset = 0;
        private int lastOddOffsetDebug = 0;
        private int evenOffset = 0;
        private int lastEvenOffsetDebug = 0;
        public int cachedOddOffset = 0;
        public int cachedEvenOffset = 0;
        private bool analysisCompleted = false;
        private bool pendingCqAfterAnalysis = false;
        // Set by StartSlotAnalysis (the Analyze Transmit Slot hotkey, or the "run
        // recommended analysis now?" prompt before calling CQ) so CalcBestOffset still
        // runs an explicitly-requested one-time analysis even when "Use best Tx
        // frequency" is unchecked -- that checkbox governs the unprompted BACKGROUND
        // analysis only (see CalcBestOffset), not the on-demand hotkey.
        private bool _manualAnalysisRequested = false;
        // Transmit-slot analysis needs decodes in both the even and odd periods before it can
        // finish (see CalcBestOffset) -- on a quiet band that can take a long time, or never
        // happen at all, previously leaving the operator staring at "Analyzing transmit slot..."
        // forever with no further feedback and CQ never auto-starting. A flat wall-clock
        // timeout (not a decode-cycle count) is used because cycle length varies wildly by mode
        // (FT4 ~7.5s vs FST4 up to minutes) -- a cycle-count budget would be wildly inconsistent
        // in real wait time across modes.
        private System.Windows.Forms.Timer _slotAnalysisWatchdog;
        private int _slotAnalysisElapsedSeconds;
        private const int SlotAnalysisStatusIntervalSeconds = 20;
        private const int SlotAnalysisTimeoutSeconds = 60;
        private string cancelledCall = null;
        private int maxTxRepeat = 4;
        private bool _manualCallInProg = false;
        private int consecCqCount = 0;
        private int lastConsecCqCountDebug = 0;
        private const int maxConsecCqCount = 8;
        private int consecTimeoutCount = 0;
        private int lastConsecTimeoutCount = 0;
        private const int maxConsecTimeoutCount = 10;
        private int consecTxCount = 0;
        private int lastConsecTxCountDebug = 0;
        private bool lastPausedDebug = true;
        private const int maxConsecTxCount = 12;
        private const uint tuningAudioOffset = 3200;
        private uint prevOffset = defaultAudioOffset;

        public NotificationSounds Sounds;
        // Notification/accessibility architecture (see WSJTX_Controller/Notify/): the ONLY
        // entry point business logic should call is Notify.Publish(event) -- never build a
        // sentence and call StatusView.ShowMessage directly for anything migrated onto this.
        // Independent of and complementary to Sounds above (a WAV cue and a spoken
        // notification for the same real-world event are two separate, separately-configured
        // concerns, not merged).
        public NotificationCenter Notify;
        public LiveQsoUploadOrchestrator LiveQsoUploader;
        private readonly PotaLogTracker _potaLog;
        private readonly AwardTagger _awardTagger;
        private readonly CallQueueStore _callQueueStore;
        string toCallTxStart = null;
        DateTime txBeginTime = DateTime.MaxValue;
        bool shortTx = false;
        private int decodeNum = 0;
        private const int maxCheckTxRepeat = 2;
        private int decodeCycle = 0;
        private bool decodesProcessed = false;
        internal bool debugDetail = false;
        // Governs TrimAllCallDict (CallQueueStore.cs) -- how long allCallDict (the internal
        // per-callsign "everything heard from this station" history feeding LogQso/Country
        // lookups) keeps an entry with no activity. Checked 2026-08-18: this has been a plain
        // hardcoded constant since Jimmy's very first commit, never read from or written to any
        // .ini setting or Options control. Deliberately NOT the same knob as Controller.
        // maxCallQueueAgePeriods (Options > General "Max call-queue age (periods)") -- that one
        // is period-count-based, operator-configurable, and governs TrimCallQueue's pruning of
        // the visible operator-facing call queue (callQueue/callDict), an entirely different
        // data structure for an entirely different concern (queue staleness for the operator to
        // act on, vs. how long Jimmy privately remembers a station for its own logging lookups).
        internal int maxDecodeAgeMinutes = 15;
        public TxModes txMode;
        public bool usePskReporter = true;
        public bool rawPriorityTags = false;
        public LookupManager lookupManager;
        public bool lotwBoostEnabled = false;
        private TxModes lastTxModeDebug;
        private string discardCall = null;
        private string expiredCall = null;
        private int discardCallCycleCount = 0;

        //for status display only
        private string curTxPayload = null;
        private string loggedCall = null;
        // Captured alongside loggedCall, for the SAME completed QSO, so the QsoCompleted routine
        // clause can offer {SentReport}/{ReceivedReport}. Never invented: "" when RstRecd()
        // couldn't determine a received report. Reset alongside loggedCall (WsjtxClient.
        // Display.cs) so a later QSO can never inherit an earlier one's values.
        private string loggedSentReport = null;
        private string loggedReceivedReport = null;
        private string finalSignoffCall = null;
        private bool modePrompt = true;
        private bool replyFromInProg = false;
        private bool deletedAllCalls = false;
        private bool newTxFirst = false;
        private bool? lastCallListTxFirst = null;
        private bool newBand = false;
        private bool newMode = false;
        // Which period (even/odd) the most recently processed decode actually belongs to,
        // per that decode's own SinceMidnight -- not "what time is it right now". A decode
        // for the period that just ended can genuinely get processed a moment after the
        // next period's wall-clock window has already started (WSJT-X's own decode-compute
        // latency), so ShowStatus() must not re-derive "which side to announce" from the
        // current clock -- see ShowStatus()'s currentSideIsTx1 for the live-confirmed bug
        // this caused (2026-08-07: an announcement partway into the next period, using that
        // period's clock-parity before it had actually decoded anything). Null until the
        // first decode of the session arrives.
        private bool? lastDecodeEvenPeriod = null;
        private string uploadResult = null;
        private string tuneResult = null;
        private string timedOutCall = null;
        private string curTxMsg = null;
        // Phase C (2026-09-14): curTxMsg's TX semantics, captured the SAME poll curTxMsg is set
        // from that poll's own (then-fresh) snap.QsoTxSemantics -- reused on every LATER poll
        // where curTxMsg is retained unchanged, even if that poll's own envelope happens to be
        // transiently absent. Replaces re-deriving it from curTxMsg's TEXT on demand every read.
        private SemanticDecode _curTxMsgSemantic = null;
        private bool newSelection = false;
        private int decodeCount = 0;
        private int consecNoDecodes = 0;
        private int maxNoDecodes = 4;
        private List<double> timeOffsets = new List<double>();
        private double timeOffset = 0;
        private double maxTimeOffset = 1.20;
        // 2026-09-28: when the engine connection began (it is already capturing audio by then),
        // and whether the DT samples now in timeOffsets came from a period that started before
        // it. That period's audio is only its tail, so every station's DT reads ~2 s off
        // (live: -1.6 s "out of sync" 26 s after a restart, +0.17 s the next period) -- it says
        // nothing about the computer's clock and gets no clock verdict.
        private DateTime? _directAudioStartUtc;
        private bool _timeOffsetsFromPartialPeriod;
        // 2026-09-28: the clock check follows Nexus. With a time-server measurement Nexus is
        // already correcting TX / decode timing, so only a clock too far off to correct
        // (ClockGrossMs) is a problem. Without one, the signal estimate is Nexus's own rule
        // (engine.rs time_sync_ok): the MEDIAN DT of the last 16 decodes -- one station with a
        // bad clock on a quiet band (live: AF6I alone, DT 2.0) can no longer raise the alarm.
        private const int ClockDtWindow = 16, ClockDtMinSamples = 5;
        private readonly List<double> _recentDt = new List<double>();
        private DirectRadioStatus _nexusClock;
        // Meter feedback (TxMeterFeedback): wanted until this time after an F11/F12 press.
        internal const double MeterFeedbackAfterPressSeconds = 6.0;
        // A snapshot this long after a confirmed F11/F12 level change carries the new meters
        // (Nexus refreshes each TX meter about every 0.6 s: TX_METER_POLL_MS 150 x 4 meters).
        internal const int MeterFeedbackPollMs = 700;
        private System.Windows.Forms.Timer _meterPollTimer;
        // The hotkey (F11/F12, Alt+T) whose meter reading is pending, for Notification History.
        private string _meterFeedbackOrigin;
        private DateTime _meterFeedbackUntil = DateTime.MinValue;
        internal readonly TxMeterFeedback MeterFeedback = new TxMeterFeedback();
        // Clock-sync notification, 2026-08-12: null = not yet evaluated this session (the
        // clock's actual condition is unknown, not assumed good) -- see CalcAvgTimeOffset
        // (WsjtxClient.BandAudio.cs) for the transition-detection logic this backs. Deliberately
        // ONE shared threshold (maxTimeOffset above) for every mode: that field already existed
        // as a single, unconditional-on-mode value before this feature, already governing the
        // pre-existing ShowStatus() "check clock time" text (WsjtxClient.Display.cs) for
        // whatever real operating this app has seen -- inventing a second, FT4-specific number
        // now, with no engine-level evidence FT4 actually needs a tighter one, would be exactly
        // the "blindly choose a threshold" this feature was told not to do.
        private bool? _clockWasAcceptable;
        private bool txEnableChanged = false;
        private bool promptsChanged = false;
        private string toCallStatus = null;
        private string callInProgLastActivity = null;
        private bool newPskReporter = false;

        public enum TxModes
        {
            LISTEN,
            CALL_CQ
        }

        // Options > Transmit "Transmit frequency" -- how Jimmy chooses its transmit audio
        // offset when it starts a CQ or answers a station. BestFree is the automatic default
        // (analyze recent decodes, transmit in the widest quiet gap -- the long-standing "Use
        // best Tx frequency" behavior). Hold keeps the current Tx offset and only moves RX to
        // follow the station worked (identical to the old unchecked-checkbox behavior).
        // OnStation transmits (and receives) on the worked station's own frequency -- WSJT-X's
        // classic double-click-to-work with Hold Tx Freq off. BestFree <=> freqCheckBox.Checked
        // (kept in sync so the ~20 existing freqCheckBox.Checked call sites are untouched).
        public enum TxFreqMode
        {
            BestFree,
            Hold,
            OnStation
        }

        private enum OpModes
        {
            IDLE,
            START,
            ACTIVE
        }
        private OpModes opMode;

        public enum CallPriority
        {
            RESERVED,
            NEW_COUNTRY,            //1
            NEW_COUNTRY_ON_BAND,    //2
            TO_MYCALL,              //3
            MANUAL_SEL,             //4
            WANTED_CQ,              //5
            DEFAULT                 //6
        }

        // Ranking category: what type of call this is for queue-ordering purposes.
        // Separate from CallPriority so behavioral checks (aging, hold, logging, RR73,
        // admission gates) remain tied to CallPriority and are not affected by
        // user-configurable ranking weights.
        //
        // DEFAULT = 0 is intentional: an uninitialized Category field on a new
        // EnqueueDecodeMessage is safe — it ranks as DEFAULT (lowest tier) rather
        // than accidentally ranking as NEW_COUNTRY (highest tier).
        public enum CallCategory
        {
            DEFAULT = 0,         // all other calls — safe uninitialized value
            NEW_COUNTRY,         // 1 — maps from Priority NEW_COUNTRY (1)
            NEW_COUNTRY_ON_BAND, // 2 — maps from Priority NEW_COUNTRY_ON_BAND (2)
            TO_MYCALL,           // 3 — maps from Priority TO_MYCALL (3)
            MANUAL_SEL,          // 4 — maps from Priority MANUAL_SEL (4)
            WANTED_CQ,           // 5 — maps from Priority WANTED_CQ (5)
            POTA,                // 6 — DEFAULT priority + IsPotaCall
            SOTA,                // 7 — DEFAULT priority + IsSotaCall
            ALWAYS_WANTED,       // 8 — matches user-defined wanted callsign list
            WAS_NEEDED,          // 9 — US state needed for WAS award (HRC database)
            WAS_UNCONFIRMED,     // 10 — US state worked but unconfirmed (HRC database)
            DXCC_UNCONFIRMED,    // 11 — DXCC entity worked but unconfirmed (HRC database)
            ZONE_NEEDED,         // 12 — kept only so a persisted categoryWeights/callingPriorities
                                 //      INI value from before the HRC/Still-Need unification still
                                 //      parses; DeriveCategory never assigns 9-12 any more (see
                                 //      STILL_NEEDED/STILL_UNCONFIRMED below). Never renumber/remove
                                 //      an existing value here -- INI persistence is by enum name
                                 //      (Controller.FormatCategoryWeights/FormatCallingPriorities),
                                 //      and ParseCategoryWeights discards an operator's ENTIRE
                                 //      custom weight table on the first name it can't parse.
            STILL_NEEDED,        // 13 — matches the Rule Definition selected in the Still Need tab
                                 //      (any checked award, not just WAS/DXCC/WAZ)
            STILL_UNCONFIRMED,   // 14 — worked but not (yet) confirmed, for any checked award
                                 //      (RuleResult.WorkedUnconfirmed) -- the generalized
                                 //      replacement for the old WAS_UNCONFIRMED/DXCC_UNCONFIRMED
        }

        public enum RankMethods
        {
            //"sort order"
            CALL_ORDER,
            MOST_RECENT,    // 2026-09-09: now orders by real station freshness (the
                            // authoritative last-heard value), not SequenceNumber. Kept at
                            // value 1 and its "Most recent first" label so an existing saved
                            // config keeps loading and meaning "freshest station first".
            DIST_INCR,
            DIST_DECR,
            SNR_INCR,
            SNR_DECR,
            AZ_NQUAD,   //AZ order important
            AZ_NEQUAD,
            AZ_EQUAD,
            AZ_SEQUAD,
            AZ_SQUAD,
            AZ_SWQUAD,
            AZ_WQUAD,
            AZ_NWQUAD,  //AZ order important
            // Appended after the AZ block on purpose -- the AZ_* values must stay contiguous
            // at 6..13 for the beam-heading arithmetic (CalcAzRank) and the "not a beam
            // method" range checks. OLDEST_FIRST is the single opposite of MOST_RECENT:
            // same authoritative last-heard value, oldest station first.
            OLDEST_FIRST,
            // 2026-12-06: Open Spotting Network chance, best first (OpenSpotting.SortScore).
            // Appended for the same reason as OLDEST_FIRST.
            SCORE_DECR
        }
        // Ranking config (category weights, calling priorities, sort/rank-method state) now
        // lives in Ranker (CallQueueRanker.cs) so it's unit-testable outside a live Form.
        public CallQueueRanker Ranker = new CallQueueRanker();

        // Set by CallQueueStore.UpdateCall when an already-queued station's authoritative
        // last-heard advances AND the active sort order depends on it (Most recent / Oldest
        // first, primary or tie-break). Consumed once per receive-period boundary in
        // DirectApplyDecodes -- one re-sort per period, not one per decode -- so the queue
        // re-orders only when the selected sorting configuration actually requires it.
        internal bool lastHeardResortPending;

        // User-defined always-wanted callsigns. Calls matching this set get ALWAYS_WANTED category.
        public HashSet<string> wantedCalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // User-defined DX Spot Watch list -- deliberately separate from wantedCalls so a call
        // added here has no effect on call-queue ranking priority, only on which callsigns
        // DxSpotWatcher tracks for "last spotted" reporting via the PSKReporter MQTT feed.
        public HashSet<string> spotWatchCalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // One entry per Rule Definition currently checked for live tagging in the Logbook
        // window's Still Need tab (see Controller.RefreshStillNeedCache()) -- WAS/DXCC/WAZ are
        // just three ordinary entries here now (auto-checked for every install, see
        // Controller's activeAwardRuleIds migration), not a separate hardcoded HRC-database
        // cache the way they used to be. Any enabled Rule Definition can appear, and several
        // can be active at once. Only GroupBy kinds with a fast decode-time field are usable
        // (see RuleEngine.SupportsLiveTag). A rule is simply absent from this dictionary
        // whenever it isn't checked, its GroupBy isn't one of those kinds, or evaluation
        // failed (e.g. its universe couldn't be resolved).
        public class ActiveAwardTag
        {
            public string          RuleId;
            public string          RuleName;
            public string          ShortName;      // blank = RuleName (the award's own setting)
            public string          StatusName;     // blank = ShortName, then RuleName
            public bool            ShowInStatus = true;
            public RuleGroupBy     GroupBy;
            public HashSet<string> Set;              // still-needed (never worked); Target=All only
            public HashSet<string> UnconfirmedSet;    // worked but not confirmed; any Target type
            // An open-ended award (WPX: any prefix counts, so there is no checklist): what is
            // already worked -- a heard item NOT in it is needed. Null for every other award.
            public HashSet<string> WorkedSet;
        }
        public Dictionary<string, ActiveAwardTag> activeAwardTags = new Dictionary<string, ActiveAwardTag>();

        // Returns the ADIF-style band string for the current dial frequency (e.g. "20m"),
        // or null when the frequency is unknown or off-band.
        public string CurrentBandStr => FreqToBandStr(dialFrequency / 1e6);

        // The grid a station last sent us (a CQ or a reply this session), else the callbook's
        // (2026-11-09: Path to Selected Station). Null when neither is known.
        internal string GridHeardFrom(string call)
        {
            if (string.IsNullOrEmpty(call)) return null;
            if (allCallDict.TryGetValue(call, out var heard) && heard != null)
            {
                for (int i = heard.Count - 1; i >= 0; i--)
                {
                    var m = heard[i];
                    string g = m?.EffectiveSemantic(myCall).Grid;
                    if (!string.IsNullOrEmpty(g)) return g;
                }
            }
            if (callDict.TryGetValue(call, out var queued) && queued != null)
            {
                string g = queued.EffectiveSemantic(myCall).Grid;
                if (!string.IsNullOrEmpty(g)) return g;
            }
            if (lookupManager != null && lookupManager.Enabled)
            {
                string g = lookupManager.Build(call)?.Grid;
                if (!string.IsNullOrWhiteSpace(g)) return g.Trim();
            }
            return null;
        }

        // WSJT-X's current reported mode (e.g. "FT8", "FT4"), straight from the last
        // StatusMessage -- just a default suggestion for manual QSO entry, not a
        // restriction; the user can freely overtype it (e.g. with "SSB") there.
        public string CurrentMode => mode;

        // Replace the entire categoryWeight table (loaded from INI or set by Phase 4 UI).
        // Validates that all entries are present and DEFAULT is 0 (delegated to Ranker).
        public void ApplyCategoryWeights(Dictionary<CallCategory, int> weights)
        {
            if (!Ranker.ApplyCategoryWeights(weights)) return;
            if (debug) DebugOutput($"{Time()} ApplyCategoryWeights: {string.Join(", ", Ranker.categoryWeight.Select(kv => $"{kv.Key}={kv.Value}"))}");
            SortCalls();
        }

        // Apply calling priorities (loaded from INI or set by dialog).
        // Order determines Alt+N category preference; membership gates admission of DEFAULT and Alt+N.
        public void ApplyCallingPriorities(List<CallCategory> enabled)
        {
            Ranker.ApplyCallingPriorities(enabled);
        }

        // POTA, SOTA, and MANUAL_SEL are hidden from the Call Filters UI; they follow the Directed CQ entry.
        private bool IsCallingEnabled(CallCategory cat) => Ranker.IsCallingEnabled(cat);

        // Apply wanted callsign list (loaded from INI or set by Phase 5 UI).
        // Re-derives categories for any existing queue entries affected.
        public void ApplyWantedCalls(HashSet<string> wanted)
        {
            wantedCalls = wanted ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Re-derive category for all queued calls so existing entries pick up changes.
            foreach (var kv in callDict)
            {
                var d = kv.Value;
                if (d.Category == CallCategory.ALWAYS_WANTED || d.Priority == (int)CallPriority.DEFAULT)
                {
                    d.Category = _awardTagger.DeriveCategory(d);
                    Ranker.SetRank(d, debug ? (Action<string>)(s => DebugOutput($"{spacer}{s}")) : null);
                }
            }
            SortCalls();
        }

        // Apply DX Spot Watch callsign list (loaded from INI or set by Options UI). Unlike
        // ApplyWantedCalls, this list never affects call-queue ranking/category, so there is
        // nothing here to re-derive -- Controller.ApplyAndSaveSpotWatchCalls is what also kicks
        // DxSpotWatcher to update its MQTT subscriptions.
        public void ApplySpotWatchCalls(HashSet<string> watched)
        {
            spotWatchCalls = watched ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private enum Periods
        {
            UNK,
            ODD,
            EVEN
        }
        private Periods period;

        private enum autoFreqPauseModes
        {
            DISABLED,
            ENABLED,
            ACTIVE
        }
        private autoFreqPauseModes autoFreqPauseMode;
        private autoFreqPauseModes lastAutoFreqPauseModeDebug = autoFreqPauseModes.DISABLED;

        public enum ListenModeTxPeriods
        {
            EVEN,
            ODD,
            ANY
        }

        public enum NewCallBands
        {
            ANY,
            CURRENT
        }

        public enum WsjtxResultCodes
        {
            NONE,
            LOTW_UPL,
            PWR_SWR_RPT,
            PWR_SWR_END,
            PWR_SWR_SINGLE_RPT
        }

        public WsjtxClient(Controller c, int reqPort, bool reqDebug, bool reqLog, WsjtxClient.TxModes tMode)
        {
            ctrl = c;           //used for accessing/updating UI
            NotificationVariableRegistry.LiveValues = LiveCounterValues;
            StatusView = c;
            QueueView = c;
            LogView = c;
            _potaLog = new PotaLogTracker(this);
            _awardTagger = new AwardTagger(this);
            _callQueueStore = new CallQueueStore(this);
            Sounds = new NotificationSounds(() => ctrl.soundsEnabled) { Log = DebugOutput };
            Notify = new NotificationCenter(ctrl.Notifications,
                new UiaAlertNotificationDelivery(new StatusViewNotificationDelivery(StatusView), StatusView,
                    () => ctrl.announceImportantAlertsWhenFocusElsewhere),
                // 2026-09-03: a delivered notification's fact goes to Notification History HERE,
                // immediately, since it no longer passes through ShowMsg (which used to record it).
                recordHistory: text => ctrl.NotificationHistory?.Record(text, null),
                // Notification-joining support (2026-09-11): explicit real scheduler/clock,
                // owned for this WsjtxClient's lifetime (Timer.Tick fires on the UI thread, same
                // guarantee _directPollTimer already relies on -- see NowBatchScheduling.cs).
                scheduler: _nowBatchScheduler, clock: new SystemMonotonicClock(),
                // Batch lifecycle diagnostics (2026-09-11) -- routed through the same diagnostic
                // log every other [ANNOUNCE]/[DIRECT]/[SMART] tag already uses.
                logDiagnostic: text => DebugOutput(text));
            Notify.Speech.JoinEverything = ctrl.queueSpeechExperiment;   // speech experiment (Controller.queueSpeechExperiment)
            Notify.StatusProblemChanged = (key, text) => StatusView.SetStatusProblem(key, text);
            Notify.RoutineRewrite = RewriteRoutineForCallInProg;
            InitTargetMonitors();
            LiveQsoUploader = new LiveQsoUploadOrchestrator(
                credentials: () => new LiveUploadCredentials
                {
                    QrzUploadEnabled = ctrl.qrzUploadEnabled,
                    QrzUploadRealtime = ctrl.qrzUploadRealtime,
                    QrzLogbookApiKey = ctrl.qrzLogbookApiKey,
                    ClubLogUploadEnabled = ctrl.clubLogUploadEnabled,
                    ClubLogUploadRealtime = ctrl.clubLogUploadRealtime,
                    ClubLogUploadEmail = ctrl.clubLogUploadEmail,
                    ClubLogUploadPassword = ctrl.clubLogUploadPassword,
                    ClubLogUploadCallsign = ctrl.clubLogUploadCallsign,
                    HrdLogUploadEnabled = ctrl.hrdLogUploadEnabled,
                    HrdLogUploadRealtime = ctrl.hrdLogUploadRealtime,
                    HrdLogUploadCode = ctrl.hrdLogUploadCode,
                    HrdLogUploadCallsign = ctrl.hrdLogUploadCallsign,
                    EqslUploadEnabled = ctrl.eqslUploadEnabled,
                    EqslUploadRealtime = ctrl.eqslUploadRealtime,
                    EqslUsername = ctrl.eqslUsername,
                    EqslPassword = ctrl.eqslPassword,
                    N3fjpUploadEnabled = ctrl.n3fjpUploadEnabled,
                    N3fjpHost = ctrl.n3fjpHost,
                    N3fjpPort = ctrl.n3fjpPort,
                },
                notifyImported: () => ctrl.BeginInvoke(new Action(() =>
                {
                    ctrl.RefreshStillNeedCache();
                    ctrl.RefreshLogbookWindowIfOpen();
                })),
                debugLog: msg => DebugOutput($"{Time()} {msg}"),
                showStatus: (msg, sound) => ctrl.BeginInvoke(new Action(() => ctrl.ShowUploadStatus(msg, sound))),
                resolveUsState: call => lookupManager?.Build(call)?.State);
            port = reqPort;
            txMode = tMode;
            //major.minor.build.private
            string allVer = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).FileVersion;
            Version v;
            Version.TryParse(allVer, out v);
            string fileVer = $"{v.Major}.{v.Minor}";
            pgmVer = WsjtxMessage.PgmVersion = fileVer;
            debug = reqDebug;
            opMode = OpModes.IDLE;              //wait for WSJT-X running to read its .INI
            WsjtxMessage.NegoState = WsjtxMessage.NegoStates.INITIAL;
            ctrl.Text = pgmName = Assembly.GetExecutingAssembly().GetName().Name.ToString();

            if (reqLog)            //request log file open
            {
                diagLog = SetLogFileState(true);
                if (diagLog)
                {
                    DebugOutput($"{nl}{nl}{nl}{DateTime.UtcNow.ToString("yyyy-MM-dd HHmmss")} UTC ###################### {pgmName} v{pgmVer} starting....");
                    // Notification-joining timing (2026-09-11 semantic-boundary correction):
                    // hidden, INI-only settings (no Options UI) -- NotificationSettings.
                    // LoadFromIni has already validated/clamped/defaulted them. Logged once here
                    // so a support log always shows the effective values without needing to
                    // inspect the INI directly. Restart required for a changed value to take
                    // effect -- there is no live-reload path (NotificationCenter's constructor
                    // calls SpeechCoordinator.UpdateJoinTiming exactly once, at construction,
                    // unlike UpdateJoinOrder which Options can call again later).
                    DebugOutput($"{Time()} [NOTIFY-JOIN] quietMs={ctrl.Notifications.NotificationJoinQuietMs} " +
                        $"(source: {ctrl.Notifications.NotificationJoinQuietMsSource}) " +
                        $"maxMs={ctrl.Notifications.NotificationJoinMaxMs} (source: {ctrl.Notifications.NotificationJoinMaxMsSource}) " +
                        $"gapMs={ctrl.Notifications.NotificationJoinGapMs} (source: {ctrl.Notifications.NotificationJoinGapMsSource})");
                }
            }

            ClearAudioOffsets();
            if (ctrl.freqCheckBox.Checked) WsjtxSettingChanged();

            ResetNego();
            UpdateDebug();

            DebugOutput($"{Time()} NegoState:{WsjtxMessage.NegoState}");
            DebugOutput($"{Time()} opMode:{opMode}");
            DebugOutput($"{Time()} Waiting for WSJT-X to run...");

            ShowStatus();
            ShowQueue();
            if (ctrl.advancedCallLayout) ShowAdvancedQueue(null);
            ShowLogged();

            ctrl.verLabel.Text = $"by KB0UZT v{fileVer}";
            ctrl.verLabel2.Text = "Check for update";

            UpdateModeSelection();
            UpdateModeVisible();

            firstDecodeTime = DateTime.MinValue;

            processDecodeTimer2.Tick += new System.EventHandler(ProcessDecodeTimer2Tick);

            statusTimer.Tick += new System.EventHandler(StatusTimerTick);

            statusTimer2.Tick += new System.EventHandler(StatusTimer2Tick);       //restore previous status
            statusTimer2.Interval = 5000;

            dialogTimer2.Tick += new System.EventHandler(dialogTimer2_Tick);
            dialogTimer2.Interval = 20;

            dialogTimer3.Tick += new System.EventHandler(dialogTimer3_Tick);
            dialogTimer3.Interval = 20;

            _potaLog.Read();

            UpdateMaxTxRepeat();

            var dtNow = DateTime.UtcNow;

            UpdateBandComboBox();

            ShowLogged();

            UpdateBlockList(ctrl.exceptTextBox.Text);

            modePrompt = (txMode == TxModes.CALL_CQ);

            UpdateDebug();          //last before starting loop
        }

        // ── Contact lifecycle ────────────────────────────────────────────────────────────────
        // A "contact" is one QSO attempt: it BEGINS when a REPLY is confirmed accepted (ReplyTo's
        // success callback sets callInProg + curCmd/replyCmd/replyDecode) and ENDS through exactly
        // one path below. Every end path routes through EndContact(reason) so the teardown for all
        // of them is visible and comparable in one switch, instead of open-coded (and drifting)
        // at each site the way it was before 2026-08-31.
        //
        // What EndContact owns:  callInProg (via SetCallInProg(null), which also clears
        //   otherParty*, _manualCallInProg, _manualFreqThisQso, _liveLogWriteFailedCall, the
        //   RR73/write-fail retry counters, and the discard tracker via CancelDiscardCall), the
        //   per-attempt cycle fields (xmitCycleCount / txTimeout / timedOutCall / tCall), the
        //   last-command fields (curCmd / replyCmd / replyDecode), the last-Tx-text fields
        //   (curTxMsg / txMsg / curTxPayload), and the _contactEpoch bump that invalidates any
        //   TX-arming Direct command still in flight for the contact just ended.
        // What EndContact does NOT own:  the call QUEUE and per-decode-cycle state (ClearCalls),
        //   band-session history (ResetBandSession -- logList/sentReportList/etc.), engine-side
        //   TX (HaltTx/HaltAndDisableTx -- callers send that themselves where required), and
        //   dequeuing the just-worked call / CALL_CQ re-arm (Completed's caller does that, it
        //   needs the specific callsign).
        //
        // The reasons genuinely differ in WHICH of the above they clear -- that is real, current,
        // deliberately-preserved behavior (a band change flushes the last-Tx text so the final-73
        // announcement of the OLD band can't leak onto the new one; an operator Escape keeps it
        // so "Tx halted" is spoken against the message that was actually interrupted; a plain
        // completion keeps it so the final 73 is still announced as it finishes on the air). The
        // switch makes those differences auditable rather than scattered.
        internal enum ContactEndReason
        {
            Completed,       // QSO logged / finished on the air -- DirectApplyStatus 73/RR73 branch
            GaveUp,          // repeat limit reached -- DiscardCall
            OperatorAbort,   // Escape / Alt+H (AbortContact), Ctrl+W (ClearCallQueue), a retune,
                             // and the ApplyEngineMode mid-QSO restart interrupt -- all via CancelQso()
            ContextReset,    // confirmed band change / tier switch -- the band's whole context is new
            SessionReset,    // ResetOpMode -- construction, Closing, full re-negotiation
        }

        // Transmit-slot analysis outcome (2.0.58). Deliberately small: the three states the
        // operator actually needs to hear apart, the two per-period offsets, and enough
        // context (band/mode/time) to know what the result applies to. Held as
        // _lastSlotAnalysis so the "report latest transmit-slot analysis" command can read it
        // back without re-running the analysis.
        internal enum SlotAnalysisState
        {
            Unavailable,   // not enough decode data in either period
            Partial,       // one period produced a usable offset, the other did not
            Complete,      // both periods produced a usable offset
        }

        internal sealed class SlotAnalysisResult
        {
            public SlotAnalysisState State;
            public int EvenOffsetHz;      // 0 = this period had no usable data
            public int OddOffsetHz;       // 0 = this period had no usable data
            public DateTime TimeUtc;
            public string Band;           // e.g. "20m"; null/"" if unknown
            public string Mode;           // "FT8" / "FT4"

            // One concise spoken sentence, screen-reader friendly, no trailing chatter.
            public string Describe()
            {
                string ctx = "";
                if (!string.IsNullOrEmpty(Band) || !string.IsNullOrEmpty(Mode))
                    ctx = " " + Wording.Fill("Msg.SlotFor", ("BandMode", string.Join(" ", new[] { Band, Mode }.Where(s => !string.IsNullOrEmpty(s)))));
                string key = State == SlotAnalysisState.Complete ? "Msg.SlotResult"
                    : State == SlotAnalysisState.Partial ? (EvenOffsetHz > 0 ? "Msg.SlotEvenOnly" : "Msg.SlotOddOnly")
                    : "Msg.SlotNotEnough";
                return Wording.Fill(key, ("For", ctx), ("Even", EvenOffsetHz.ToString()), ("Odd", OddOffsetHz.ToString()));
            }
        }

        // Most recent transmit-slot analysis outcome (complete, partial, or unavailable), or
        // null if none has been attempted this session. Stamped with the band/mode/time it was
        // taken for -- NOT invalidated by a later band change, so the report command can still
        // say "that analysis was for 20m FT8".
        private SlotAnalysisResult _lastSlotAnalysis;

        private void EndContact(ContactEndReason reason)
        {
            // Common to every end: no call in progress, and any in-flight REPLY/CALL_CQ for the
            // contact just ended is now stale (see _contactEpoch). SetCallInProg(null) also tears
            // down the discard tracker, manual-call/-freq scoping, the failed-write retry marker,
            // and the RR73/write-fail retry counters.
            SetCallInProg(null);

            switch (reason)
            {
                case ContactEndReason.Completed:
                    // Minimal: the DirectApplyStatus completion branch keeps its own curTxMsg
                    // (so the final 73 still announces as it finishes), does its own dequeue of
                    // the worked call + _completedThisPollTick + conditional curCmd clear, and in
                    // CALL_CQ mode resets the cycle fields + re-arms CQ itself. Nothing extra here.
                    break;

                case ContactEndReason.GaveUp:
                    // DiscardCall has already captured expiredCall and (LISTEN) Pause()d / sent
                    // SET_TX_ENABLED 0; SetCallInProg(null) above cleared the discard tracker.
                    break;

                case ContactEndReason.OperatorAbort:
                    // Was CancelQso()'s body: also reset the per-attempt cycle fields. Last-command
                    // and last-Tx-text fields are deliberately left as they were -- the next real
                    // action (a new REPLY / CALL_CQ / band change) overwrites them, and an
                    // interrupted-message announcement may still want the interrupted text.
                    xmitCycleCount = 0;
                    txTimeout = false;
                    timedOutCall = null;
                    break;

                case ContactEndReason.ContextReset:
                    // Was the contact half of ClearCalls(true): the band/mode context is entirely
                    // new, so flush the last-command and last-Tx-text fields too (T16/T19 -- old-band
                    // "73" text must not survive onto the new band).
                    curCmd = null; replyCmd = null; replyDecode = null; _curCmdSemantic = null;
                    curTxMsg = null; txMsg = null; curTxPayload = null; _curTxMsgSemantic = null;
                    xmitCycleCount = 0;
                    timedOutCall = null;
                    break;

                case ContactEndReason.SessionReset:
                    // ContextReset plus what ResetOpMode also cleared on top of ClearCalls(true).
                    curCmd = null; replyCmd = null; replyDecode = null; _curCmdSemantic = null;
                    curTxMsg = null; txMsg = null; curTxPayload = null; _curTxMsgSemantic = null;
                    xmitCycleCount = 0;
                    timedOutCall = null;
                    txTimeout = false;
                    tCall = null;
                    break;
            }

            // Completed is the one reason that ENTERS "Finishing" (the completion branch sets
            // _finishingCall just before calling this) -- every other reason ends the QSO for
            // good, so the engine's RR73 tail is no longer expected: clear it.
            if (reason != ContactEndReason.Completed)
            {
                _finishingCall = null;
                _finishingTailExemptedOvers = 0;
            }

            // Invalidate any TX-arming Direct command still in flight for the contact that just
            // ended (ReplyTo / SetupCq / DirectSendReply / DirectSendCq / DirectSetTxEnabled(true)
            // / DirectSetTuning(true) all capture this before sending and re-check at completion).
            // Deliberately here and not in SetCallInProg: that also runs during ConnectDirectEngine's
            // startup sequence, whose own Direct-command callbacks legitimately capture the epoch.
            System.Threading.Interlocked.Increment(ref _contactEpoch);
        }

        public void CancelQso() => EndContact(ContactEndReason.OperatorAbort);

        // Escape / Alt+H ANNOUNCEMENT gate (Controller.cs). The halt + disable-TX + return-to-
        // Listen actions those two hotkeys run stay UNCONDITIONAL -- this decides only whether
        // "Tx halted" is spoken, so an Escape pressed in idle Listen mode with nothing on the
        // air stays silent (this project's own accessibility rule against redundant speech).
        //
        // Hardened per the Codex Nexus audit (Pass 9): the old gate was
        // `IsTransmitting || txMode == CALL_CQ`, which missed the "active QSO, listening between
        // slots" and "Tune carrier up" cases, and -- for a longer predicate -- would have
        // trusted `callInProg` / `txEnabled` mirrors that can be stale across an engine
        // reconnect or a just-completed contact. This prefers the FRESH facts
        // DirectApplyStatus reconciles from the engine snapshot every poll (`transmitting`,
        // `tuning` -- self-healing each tick), and only trusts Jimmy's own CQ/QSO intent
        // (`txMode == CALL_CQ`, `callInProg`) when the equally-fresh `txEnabled` fact agrees a
        // cycle is actually armed. Once Nexus disarms TX (completion, watchdog, reconnect),
        // `txEnabled` goes false within one poll and a leftover CALL_CQ / callInProg no longer
        // produces a phantom "Tx halted".
        //
        //   - active transmission        -> transmitting
        //   - active QSO between TX slots -> txEnabled && callInProg != null
        //   - active CQ cycle            -> txEnabled && txMode == CALL_CQ
        //   - Tune                       -> tuning
        //   - armed with no active call/CQ (an orphaned Finishing-tail retransmission
        //     that just ended, still armed to fire again) -> txEnabled, LISTEN, callInProg
        //     null -- added 2026-09-13 (CT2HEX live finding): this is exactly the state a
        //     stray post-QSO repeat leaves TX in, and the three conditions above all missed
        //     it, so Escape correctly disabled TX (preventing the next repeat) but never
        //     confirmed it -- silent "Tx halted". Genuine idle Listen never has txEnabled
        //     true with nothing armed, so this cannot produce a phantom halt announcement.
        //   - truly idle Listen          -> none of the above -> silent
        public bool HasActiveTxOrCycle =>
            transmitting
            || tuning
            || (txEnabled && (txMode == TxModes.CALL_CQ || callInProg != null))
            || (txEnabled && callInProg == null && txMode == TxModes.LISTEN);

        // Operator-initiated abort of the current contact / CQ cycle -- the single ordered
        // sequence behind Escape and Alt+H (Controller.cs), previously open-coded identically at
        // both call sites. Order matters: RequeueAbortedCall() must run while callInProg /
        // replyDecode are still valid (it re-enqueues the in-progress call so the Advanced-layout
        // TX row stays usable), THEN CancelQso() clears the QSO state, THEN HaltAndDisableTx()
        // sends HALT_TX + SET_TX_ENABLED 0. Callers own their own UI follow-up (return to Listen
        // mode, focus restore, the "Tx halted" announcement) -- listenModeButton_Click and the
        // announcement gating differ between the two hotkeys and stay in Controller.cs.
        // The engine-restart interrupt path (Controller.ApplyEngineMode) deliberately does NOT
        // use this -- there is no live engine left to HALT_TX, so it calls RequeueAbortedCall()
        // + CancelQso() directly without the halt.
        public void AbortContact()
        {
            // Station Watch / Smart QSO Start (2.0.63): Escape and Alt+H both route through here.
            // Cancel any pending automatic start, but do NOT stop a receive-only Station Watch --
            // that is the explicit toggle hotkey's job (user decision).
            CancelStationWatchPendingStart();
            RequeueAbortedCall();
            CancelQso();
            HaltAndDisableTx();
        }

        // Must be called BEFORE CancelQso() so callInProg/replyDecode are still valid.
        // In advanced layout, the TX1/TX2 snapshot is not cleared by RemoveCall, so the row
        // remains visible after ReplyTo dequeues it.  Re-adding the call keeps the row backed
        // by the real queue so Enter works again.  No-op if not in advanced layout, call
        // already gone, or call is already in the queue.
        public void RequeueAbortedCall()
        {
            if (!ctrl.advancedCallLayout) return;
            if (callInProg == null || replyDecode == null) return;
            if (FindCallIndexInQueue(callInProg) >= 0) return;
            SetRank(replyDecode);
            DebugOutput($"{Time()} RequeueAbortedCall: re-enqueuing '{callInProg}'");
            _callQueueStore.AddCall(callInProg, replyDecode, playSounds: false);
        }

        // KA1BMF live-radio audit (2026-09-08). Our active partner is demonstrably working a
        // third station -- a fresh signal report / R-report / RRR from it to a real peer, not to
        // us. Cease our attempt the same ordered way Escape / Alt+H does: requeue the call while
        // callInProg / replyDecode are still valid, end the contact (EndContact bumps
        // _contactEpoch so an in-flight REPLY cannot re-commit), then HALT_TX + SET_TX_ENABLED 0.
        // This is a real operating transition, not a narration change -- no further RF goes to
        // that station. Shared by every active-contact origin.
        //
        // If the contact ORIGINATED under Smart Start (it handed off when the target answered
        // us), Smart Start resumes ownership of the SAME target and waits for the next opening
        // under its existing policy -- carrying the cumulative Repeat-Limit count. Whether to
        // resume is decided BEFORE the teardown, because CancelQso -> SetCallInProg(null) clears
        // the _smartStartHandoffCall marker. An ordinary manual QSO (no Smart Start origin, even
        // with the feature merely enabled) just stops, exactly as before. The Smart Start
        // *calling* phase (still calling, target has not answered) keeps its own
        // YieldSmartStartToOtherQso -- it is never routed here.
        private void YieldActiveContactToOtherQso(string partner, string other)
        {
            bool resumeSmartStart = ShouldResumeSmartStartOnYield(partner);
            int carriedCallCount = _smartStartHandoffCallCount;

            DebugOutput($"{Time()} active partner '{partner}' is working '{other}' -- ceasing our call (no further TX to it)");
            RequeueAbortedCall();
            CancelQso();
            HaltAndDisableTx();
            ShowStatus();   // the line held to be spoken ("Sending ...") is replaced by the truth now

            if (resumeSmartStart)
                ResumeSmartStartAfterHandoffYield(partner, carriedCallCount);
            else
                StatusView.ShowMessage(Wording.Fill("Msg.PartnerWorkingOther", ("Call", SC(partner)), ("Other", SC(other))), true);
        }

        public bool EnableMode()              //cq/listen mode selected
        {
            HaltTuning();
            if (txMode == TxModes.CALL_CQ && !txEnabled)
            {
                DisableAutoFreqPause();
                consecNoDecodes = 0;

                if (callInProg != null)
                {
                    txTimeout = false;
                    xmitCycleCount = 0;
                    timedOutCall = null;
                    ClearCallTimeout(callInProg);
                    EnableTx();
                }
                else
                {
                    return false;
                }

                CancelDiscardCall();
                cqPaused = false;
                txEnableChanged = true;
                StartStatusTimer();
                Sounds.PlaySoundEvent(ctrl.soundEnabled_TxEnabled, ctrl.soundFile_TxEnabled);
                DebugOutput($"{Time()} EnableMode cqPaused:{cqPaused} txMode:{txMode} txTimeout:{txTimeout} xmitCycleCount:{xmitCycleCount}");
                UpdateDebug();
                return true;
            }

            if ((txMode == TxModes.LISTEN) && !txEnabled && callInProg != null) //listen mode, disabled or timed out
            {
                DisableAutoFreqPause();
                consecNoDecodes = 0;
                newSelection = true;
                txTimeout = false;
                xmitCycleCount = 0;
                timedOutCall = null;
                ClearCallTimeout(callInProg);
                EnableTx();
                cqPaused = false;
                modePrompt = true;
                txEnableChanged = true;
                StartStatusTimer();
                Sounds.PlaySoundEvent(ctrl.soundEnabled_TxEnabled, ctrl.soundFile_TxEnabled);
                StartDiscardCall(callInProg);
                DebugOutput($"{Time()} EnableMode txMode:{txMode} txTimeout:{txTimeout} xmitCycleCount:{xmitCycleCount}");
                UpdateDebug();
                return true;
            }

            return false;
        }

        // The native engine re-enabled its own "Enable Tx" without Jimmy having asked -- most
        // likely its "wait and reply" cooperation resuming a stalled QSO after the other station
        // finally replied (see StatusMessage.TxEnableClk handling above). Mirrors EnableMode()'s
        // resume bookkeeping for the stalled callInProg, but skips re-sending EnableTx() since
        // the engine already enabled itself -- and publishes the AutoTxResume notification so a
        // blind operator can tell transmission restarted automatically, not by their own action.
        private void HandleUnsolicitedTxResume()
        {
            if (callInProg == null) return;      //nothing Jimmy was waiting on to resume

            txTimeout = false;
            xmitCycleCount = 0;
            timedOutCall = null;
            ClearCallTimeout(callInProg);
            txEnabled = true;         //sync belief to match WSJT-X's actual state (no EnableTx() resend needed)
            cqPaused = false;
            UpdateMaxTxRepeat();
            StartStatusTimer();
            Sounds.PlaySoundEvent(ctrl.soundEnabled_TxEnabled, ctrl.soundFile_TxEnabled);
            // "Space callsigns and grids" (2026-09-12): extended to Notifications -- see SC()'s
            // own comment (WsjtxClient.StationWatch.cs) for scope/rationale.
            Notify?.Publish(new AutoTxResumeEvent(SC(callInProg)));
            DebugOutput($"{Time()} HandleUnsolicitedTxResume, callInProg:'{callInProg}' cqPaused:{cqPaused} txMode:{txMode}");
        }

        public void RankMethodIdxChanged(int idx)
        {
            Ranker.RankMethodIdxChanged(idx);
            DebugOutput($"{nl}{Time()} ApplySortOrder, order:{string.Join(",", Ranker.rankOrderList)} beam:{Ranker.rankBeamMethod?.ToString() ?? "none"}");
            SortCalls();
        }

        public void ApplySortOrder(List<RankMethods> orderList, RankMethods? beamMethod)
        {
            Ranker.ApplySortOrder(orderList, beamMethod);
            DebugOutput($"{nl}{Time()} ApplySortOrder, order:{string.Join(",", Ranker.rankOrderList)} beam:{Ranker.rankBeamMethod?.ToString() ?? "none"}");
            SortCalls();
        }

        private bool IsPrimarySort(RankMethods method) => Ranker.IsPrimarySort(method);

        internal int CompareRank(EnqueueDecodeMessage existing, EnqueueDecodeMessage incoming) =>
            Ranker.CompareRank(existing, incoming, lookupManager != null ? (Func<string, bool>)lookupManager.IsLoTWUser : null, lotwBoostEnabled);

        public void ReplyRR73Changed(bool state)
        {
            var calls = new List<string>() { };
            if (!state)     //'reply to RR73' unchecked
            {
                //remove any RR73 messages in call queue
                foreach (var entry in callDict)
                {
                    if (entry.Value.EffectiveSemantic(myCall).IsRr73) calls.Add(entry.Key);
                }
            }

            foreach (var call in calls)
            {
                _callQueueStore.RemoveCall(call);
            }
        }

        public void TxPeriodIdxChanged(int idx)
        {
            if (callQueue.Count == 0 || (txMode == TxModes.LISTEN && idx == (int)ListenModeTxPeriods.ANY)) return;
            if (ctrl.advancedCallLayout) return;

            CheckCallQueuePeriod((ListenModeTxPeriods)idx == ListenModeTxPeriods.EVEN);
        }

        public bool ConnectedToWsjtx()
        {
            return opMode == OpModes.ACTIVE;
        }

        public bool WsjtxConnecting()
        {
            return opMode  >= OpModes.START;
        }

        public void AutoFreqChanged(bool autoFreqEnabled, bool bandOrModeChanged)
        {
            DisableAutoFreqPause();
            if (autoFreqEnabled)
            {
                if (opMode != OpModes.ACTIVE)
                {
                    ctrl.freqCheckBox.Text = "Use best freq (pending)";
                    ctrl.freqCheckBox.ForeColor = Color.DarkGreen;
                    return;
                }
                if (oddOffset > 0 && evenOffset > 0)
                {
                    ctrl.freqCheckBox.Text = "Use best Tx frequency";
                    return;
                }

                ctrl.freqCheckBox.Text = "Use best freq (pending)";
                ctrl.freqCheckBox.ForeColor = Color.DarkGreen;

                cqPaused = true;
                StopDecodeTimers();
                DisableTx(false);
                opMode = OpModes.START;
                UpdateBandComboBox();
                // The bandOrModeChanged==true contact teardown that used to live here was
                // reachable only from ResetOpMode() (the other three AutoFreqChanged call sites
                // pass autoFreqEnabled==false or bandOrModeChanged==false), and ResetOpMode now
                // runs EndContact(SessionReset) -- a strict superset -- a dozen lines before it
                // calls this. Removed as dead duplication.
                UpdateModeVisible();
                UpdateModeSelection();
                DebugOutput($"{Time()} [BAND-AUDIT] AutoFreqChanged enabled:true, bandIdx:{bandIdx} bandOrModeChanged:{bandOrModeChanged} evenOffset:{evenOffset} oddOffset:{oddOffset} opMode:{opMode} NegoState:{WsjtxMessage.NegoState} cqPaused:{cqPaused}");
            }
            else
            {
                ctrl.freqCheckBox.Text = "Use best Tx frequency";
                ctrl.freqCheckBox.ForeColor = Color.Black;
                DebugOutput($"{Time()} [BAND-AUDIT] AutoFreqChanged enabled:false, bandIdx:{bandIdx}");
                CheckActive();
            }
            UpdateDebug();
        }

        // ---- Accessible Rx/Tx audio-frequency operating controls (2026-08-27) -----------------
        // The sighted WSJT-X/Nexus equivalents are dragging the red/green waterfall markers and
        // the Tx<->Rx / Rx<->Tx buttons. Jimmy exposes the same capability as hotkeys with
        // spoken confirmation. Jimmy is the sole authority on both offsets: it sends
        // SET_TX_OFFSET / SET_RX_OFFSET explicitly and never uses REPLY's dxFreqHz. txOffset /
        // rxOffset are refreshed from the engine SNAPSHOT every Direct poll (WsjtxClient.
        // Direct.cs) and updated optimistically here so the spoken value is right immediately.

        // Default step for the Tx/Rx up/down hotkeys -- about one FT8 "lane" x10, enough to
        // clear a caller in a press or two without overshooting a narrow gap. The operator can
        // change it on the Transmit tab ("Frequency step"), MinFreqStepHz..MaxFreqStepHz.
        public const int DefaultFreqStepHz = 60;
        public const int MinFreqStepHz = 5;
        public const int MaxFreqStepHz = 500;
        private const int MinAudioOffsetHz = 200;    // matches Engine::set_tx_offset's clamp
        private const int MaxAudioOffsetHz = 4000;

        // The live step, from Options (clamped defensively in case the ini was hand-edited).
        private int FreqStepHz => Math.Max(MinFreqStepHz, Math.Min(MaxFreqStepHz, ctrl.freqStepHz));

        public TxFreqMode TxFrequencyMode => ctrl.txFreqMode;
        public int CurrentTxOffsetHz => (int)txOffset;
        public int CurrentRxOffsetHz => (int)rxOffset;
        public int AudioOffsetMinHz => MinAudioOffsetHz;
        public int AudioOffsetMaxHz => MaxAudioOffsetHz;
        public int CurrentFreqStepHz => FreqStepHz;

        // Read-only operating context for the accessible RX/TX Audio Frequency Controls dialog
        // (RxTxFreqDlg). 0 = no confirmed dial frequency yet -- the dialog treats that as
        // "band/engine state unknown" and disables its adjustment controls.
        public ulong CurrentDialFrequencyHz => dialFrequency;

        // A manual Rx/Tx offset change is still awaiting engine confirmation. The dialog
        // disables the matching side's controls while one is in flight (same _pendingXxOffsetHz
        // burst accounting the Tx/Rx nudge hotkeys already use).
        public bool TxFrequencyChangeInFlight => _txOffsetRequestsInFlight > 0;
        public bool RxFrequencyChangeInFlight => _rxOffsetRequestsInFlight > 0;

        // Options > Transmit "Transmit frequency" radio group changed. Re-selecting "Best free
        // frequency" is an explicit request for automatic placement again, so it clears any
        // manual override that was suppressing the auto-pick.
        public void OnTxFreqModeChanged()
        {
            if (ctrl.txFreqMode == TxFreqMode.BestFree) _manualFreqThisQso = false;
            DebugOutput($"{Time()} OnTxFreqModeChanged txFreqMode:{ctrl.txFreqMode} _manualFreqThisQso:{_manualFreqThisQso}");
            UpdateDebug();
        }

        private int ClampAudioOffset(int hz) => Math.Max(MinAudioOffsetHz, Math.Min(MaxAudioOffsetHz, hz));

        // The offset a NEW Tx nudge should move from: the last requested-but-unconfirmed value if
        // a burst is still in flight (audit finding 3), otherwise the engine's last confirmed
        // SNAPSHOT value, otherwise the 1500 Hz default. Rx has an identical companion below.
        private int PendingOrConfirmedTxBaseHz => _pendingTxOffsetHz ?? (txOffset > 0 ? (int)txOffset : 1500);
        private int PendingOrConfirmedRxBaseHz => _pendingRxOffsetHz ?? (rxOffset > 0 ? (int)rxOffset : 1500);

        // Shared by every manual Tx-frequency hotkey. Marks this CQ/QSO as operator-placed
        // (suppresses the automatic best-free pick until Halt / QSO end / band / mode change),
        // sends the change, and -- audit finding 1, 2026-08-27 -- speaks the result only after
        // the engine confirms it, so a change that never landed (EngineHost restarting /
        // unreachable) is announced as such rather than as success.
        //
        // Audit finding 2, 2026-08-27: _manualFreqThisQso is now set ONLY in the confirmed-success
        // callback and left UNTOUCHED on failure -- a SET_TX_OFFSET the engine never confirmed
        // must not suppress subsequent automatic Best Free placement (previously it was set true
        // eagerly, before the command was sent, so a failed request permanently blocked Best Free
        // for the rest of the QSO). Leaving it untouched on failure both preserves its previous
        // state (a fresh Best Free QSO stays false) and never clobbers a true set by an earlier
        // successful press in the same burst.
        // Audit finding 3, 2026-08-27: _pendingTxOffsetHz is advanced synchronously here (before
        // the async command is even enqueued) so a rapid follow-up nudge chains off this request,
        // not off the stale confirmed value; the in-flight counter clears it once the whole burst
        // settles (success OR failure), resyncing the next nudge to the engine's confirmed
        // SNAPSHOT value so pending state can never permanently drift from the engine.
        // The most recent user-facing RX/TX audio-frequency outcome -- the SAME string
        // ApplyManualTx/RxOffset already put in the main-window status line. RxTxFreqDlg mirrors
        // it into its own status field so the operator sees the engine-confirmed result (or the
        // honest "not confirmed" failure) without the dialog re-implementing any command,
        // clamping, confirmation, or reporting logic. Seq bumps on every update so the dialog's
        // refresh tick can tell a new result from the previous one.
        internal string LastFreqControlResult { get; private set; } = "";
        internal int LastFreqControlResultSeq { get; private set; }

        // Announce an RX/TX audio-frequency outcome: main-window status line (unchanged), plus
        // record it for RxTxFreqDlg. Only the ApplyManualTx/RxOffset call sites use this -- all
        // of them already passed sound:false.
        private void AnnounceFreqControlResult(string msg)
        {
            StatusView.ShowMessage(msg, false);
            LastFreqControlResult = msg;
            LastFreqControlResultSeq++;
        }

        private void ApplyManualTxOffset(int hz, string prefix)
        {
            if (!_directConnected)
            {
                AnnounceFreqControlResult("Transmit frequency needs the native engine, which isn't currently reachable.");
                return;
            }
            int clamped = ClampAudioOffset(hz);

            // Parked on the rail: the operator kept stepping in a direction that cannot move any
            // further (confirmed live 2026-09-05 -- a held TxFreqUp at 4000 Hz issued
            // SET_TX_OFFSET + re-announced "Transmit 4000 hertz" ~7x/second for 74 s). When the
            // over-stepped request just re-clamps to the value we are already confirmed at and
            // nothing is legitimately in flight, do NOT round-trip another engine command or
            // re-publish the same number -- give one boundary cue and let StatusView's own
            // duplicate suppression keep a held key quiet after that. `clamped != hz` scopes
            // this to a genuine over-step (a real clamp), not an exact same-value request.
            if (clamped != hz && clamped == (int)txOffset
                && _txOffsetRequestsInFlight == 0 && _pendingTxOffsetHz == null)
            {
                string edge = clamped >= MaxAudioOffsetHz ? "maximum"
                    : clamped <= MinAudioOffsetHz ? "minimum" : null;
                if (edge != null)
                    AnnounceFreqControlResult($"{prefix} frequency at {edge}, {clamped} hertz");
                return;
            }

            _pendingTxOffsetHz = clamped;
            _txOffsetRequestsInFlight++;
            DebugOutput($"{Time()} {prefix}: manual txOffset request:{clamped} (pending, {_txOffsetRequestsInFlight} in flight)");
            DirectSetTxOffset(clamped, ok =>
            {
                bool burstSettled = --_txOffsetRequestsInFlight <= 0;
                if (burstSettled) { _txOffsetRequestsInFlight = 0; _pendingTxOffsetHz = null; }
                if (ok)
                {
                    txOffset = (uint)clamped;
                    _manualFreqThisQso = true;
                    DebugOutput($"{Time()} {prefix}: manual txOffset confirmed:{clamped} _manualFreqThisQso:true");
                    AnnounceFreqControlResult($"{prefix} {clamped} hertz");
                }
                else
                {
                    // Not confirmed -- _manualFreqThisQso deliberately left as-is so this failed
                    // request cannot suppress Best Free automatic placement.
                    DebugOutput($"{Time()} {prefix}: manual txOffset NOT confirmed -- _manualFreqThisQso left at {_manualFreqThisQso}");
                    AnnounceFreqControlResult($"{prefix} frequency change not confirmed -- engine not responding");
                }
            });
        }

        // Same as ApplyManualTxOffset for the receive marker. Moving Rx is "follow the station"
        // intent, not a Tx placement, so it does NOT set _manualFreqThisQso. Same audit finding 3
        // pending-offset accumulation as the Tx side.
        private void ApplyManualRxOffset(int hz)
        {
            if (!_directConnected)
            {
                AnnounceFreqControlResult("Receive frequency needs the native engine, which isn't currently reachable.");
                return;
            }
            int clamped = ClampAudioOffset(hz);

            // Same rail no-op as ApplyManualTxOffset -- see its comment.
            if (clamped != hz && clamped == (int)rxOffset
                && _rxOffsetRequestsInFlight == 0 && _pendingRxOffsetHz == null)
            {
                string edge = clamped >= MaxAudioOffsetHz ? "maximum"
                    : clamped <= MinAudioOffsetHz ? "minimum" : null;
                if (edge != null)
                    AnnounceFreqControlResult($"Receive frequency at {edge}, {clamped} hertz");
                return;
            }

            _pendingRxOffsetHz = clamped;
            _rxOffsetRequestsInFlight++;
            DebugOutput($"{Time()} Receive: manual rxOffset request:{clamped} (pending, {_rxOffsetRequestsInFlight} in flight)");
            DirectSetRxOffset(clamped, ok =>
            {
                bool burstSettled = --_rxOffsetRequestsInFlight <= 0;
                if (burstSettled) _rxOffsetRequestsInFlight = 0;
                if (ok)
                {
                    rxOffset = (uint)clamped;
                    if (burstSettled) _pendingRxOffsetHz = null;
                    AnnounceFreqControlResult($"Receive {clamped} hertz");
                }
                else
                {
                    if (burstSettled) _pendingRxOffsetHz = null;
                    AnnounceFreqControlResult("Receive frequency change not confirmed -- engine not responding");
                }
            });
        }

        // Shift+F12 / Shift+F11 -- move Tx by the configured Frequency step.
        public bool NudgeTxFrequency(int steps)
        {
            ApplyManualTxOffset(PendingOrConfirmedTxBaseHz + steps * FreqStepHz, "Transmit");
            return true;
        }

        // Ctrl+Shift+F12 / Ctrl+Shift+F11 -- move Rx by the configured Frequency step.
        public bool NudgeRxFrequency(int steps)
        {
            ApplyManualRxOffset(PendingOrConfirmedRxBaseHz + steps * FreqStepHz);
            return true;
        }

        // Ctrl+F11 -- "Rx <- Tx": set the receive frequency equal to the transmit frequency
        // (WSJT-X's Rx<-Tx button). Does not touch Tx, so it is not a manual Tx override.
        public bool SetRxFromTx()
        {
            ApplyManualRxOffset(txOffset > 0 ? (int)txOffset : 1500);
            return true;
        }

        // Ctrl+F12 -- "Tx <- Rx": set the transmit frequency equal to the current receive
        // frequency (WSJT-X's Tx<-Rx button). This IS a deliberate manual Tx placement.
        public bool SetTxFromRx()
        {
            int hz = rxOffset > 0 ? (int)rxOffset : (txOffset > 0 ? (int)txOffset : 1500);
            ApplyManualTxOffset(hz, "Transmit");
            return true;
        }

        // Alt+W -- exact type-in. hz is already validated by the caller dialog; clamp defensively.
        public bool SetTxFrequencyHz(int hz)
        {
            ApplyManualTxOffset(hz, "Transmit");
            return true;
        }

        // Exact receive-offset type-in for RxTxFreqDlg. Thin wrapper around the same
        // ApplyManualRxOffset path NudgeRxFrequency / SetRxFromTx already use -- no separate
        // clamping, pending-command, confirmation, or failure-reporting logic of its own.
        public bool SetRxFrequencyHz(int hz)
        {
            ApplyManualRxOffset(hz);
            return true;
        }

        // Alt+V -- speak the current Rx and Tx audio frequencies plus the active mode, no
        // engine round trip (the poll-refreshed cached values are at most ~1 s old).
        public bool AnnounceRxTxFrequencies()
        {
            string modeText;
            switch (ctrl.txFreqMode)
            {
                case TxFreqMode.BestFree:
                    modeText = _manualFreqThisQso ? "manual transmit frequency" : "best free frequency";
                    break;
                case TxFreqMode.OnStation: modeText = "transmit on station's frequency"; break;
                default: modeText = "hold transmit frequency"; break;
            }
            string rxText = rxOffset > 0 ? $"{rxOffset}" : "unknown";
            string txText = txOffset > 0 ? $"{txOffset}" : "unknown";
            StatusView.ShowMessage(Wording.Fill("Msg.Frequencies", ("Rx", rxText), ("Tx", txText), ("Mode", modeText)), false);
            return true;
        }
        // ------------------------------------------------------------------------------------

        // Alt+M's order: FT8, FT4, FT2, then FT8 again (FT2 added 2026-12-22, as Nexus offers
        // all three). Anything else goes to FT8.
        public static string NextOperatingMode(string mode) =>
            mode == "FT8" ? "FT4" : mode == "FT4" ? "FT2" : "FT8";

        public bool ToggleOperatingMode()
        {
            // From WSPR, Alt+M goes back to the FT mode WSPR was entered from.
            if (InWspr) { LeaveWspr(); return true; }
            if (InChat) { LeaveChat(); return true; }
            SetOperatingMode(NextOperatingMode(mode));
            return true;
        }

        public void UpdateCallInProg()
        {
            //placeholder
        }

        public void UpdateCallListAccessibleName(bool force = false)
        {
            if (!force && lastCallListTxFirst == txFirst) return;
            lastCallListTxFirst = txFirst;
            // Live-testing finding, 2026-08-21: this used to label callListBox "RX1"/"RX2"
            // Stations Available regardless of mode -- but callListBox is the BEGINNER/simple-
            // layout list only (Advanced Call Layout replaces it with the separate TX1/TX2
            // lists just below, which legitimately do need the RX/TX side distinction). A
            // beginner-mode operator never sees a TX1/TX2 split at all, so labeling their one
            // and only list with RX-side terminology that has no counterpart on screen was
            // actively confusing, not just redundant -- matches the "Focus Available Stations
            // List" hotkey's own plain DisplayName (HotkeyConfig.cs).
            // With Prompts on, each list's name ends with its key, as the buttons' do (Jim, 2026-12-24).
            ctrl.callListBox.AccessibleName = ctrl.ProtocolKeyName(ctrl.advancedCallLayout
                ? $"{(txFirst ? "RX2" : "RX1")} Stations Available"
                : "Stations Available", HotkeyAction.NavCallList);

            // Update advanced list labels to reflect the active transmit side.
            // txFirst=true  → user transmits on TX1 (even); TX2 is the receive side → label TX2 as RX2.
            // txFirst=false → user transmits on TX2 (odd);  TX1 is the receive side → label TX1 as RX1.
            // Label and spoken name from the wording file (Wording: List.Title, List.TitleSpoken,
            // Side.*), 2026-09-30 -- what is seen and what is heard follow the same entries.
            string side1 = Wording.Get(txFirst ? "Side.TX1" : "Side.RX1");
            string side2 = Wording.Get(txFirst ? "Side.RX2" : "Side.TX2");
            ctrl.advTx1Label.Text             = Wording.Fill("List.Title", ("Side", side1)) + ":";
            ctrl.advTx1ListBox.AccessibleName = ctrl.ProtocolKeyName(Wording.Fill("List.TitleSpoken", ("Side", side1), ("Count", _tx1SnapshotRows.Count.ToString())), HotkeyAction.NavAdvTx1);
            ctrl.advTx2Label.Text             = Wording.Fill("List.Title", ("Side", side2)) + ":";
            ctrl.advTx2ListBox.AccessibleName = ctrl.ProtocolKeyName(Wording.Fill("List.TitleSpoken", ("Side", side2), ("Count", _tx2SnapshotRows.Count.ToString())), HotkeyAction.NavAdvTx2);
            // Raw Decodes and Spot Watch: one entry each, the label and the spoken name alike.
            string raw = Wording.Get("List.RawTitle"), spot = Wording.Get("List.SpotWatchTitle");
            string rawName = ctrl.ProtocolKeyName(raw, HotkeyAction.NavAdvRaw), spotName = ctrl.ProtocolKeyName(spot, HotkeyAction.NavSpotWatch);
            if (ctrl.advRawListBox.AccessibleName != rawName)
            {
                ctrl.advRawLabel.Text = raw + ":";
                ctrl.advRawListBox.AccessibleName = rawName;
            }
            if (ctrl.spotWatchListBox.AccessibleName != spotName)
            {
                ctrl.spotWatchLabel.Text = spot + ":";
                ctrl.spotWatchListBox.AccessibleName = spotName;
            }
        }

        public void WsjtxSettingChanged()
        {
            settingChanged = true;
            newDirCq = true;
        }

        public string SpacifyMyCall()
        {
            return Spacify(myCall);
        }

        public void Pause(bool haltTx, bool showStatus)         //go to pause mode, optionally halt Tx
        {
            consecNoDecodes = 0;
            if (haltTx || tuning) HaltTx();

            StopDecodeTimers();
            DisableAutoFreqPause();

            if (txMode == TxModes.CALL_CQ) cqPaused = true;
            DebugOutput($"{spacer}cqPaused:{cqPaused} txEnabled:{txEnabled}");

            txEnableChanged = showStatus;
            if (showStatus && !transmitting) StartStatusTimer();
            modePrompt = true;
            UpdateMaxTxRepeat();
            UpdateDebug();
        }

        public void UpdateModeVisible()
        {
            // modeGroupBox (the 4-choice Listen/CQ-only/CQ-DX-only/CQ-and-DX radio group) is
            // superseded by the Call CQ button + dialog -- kept in the Designer only because
            // its radio buttons still back SyncCqSubtypeRadio()/cqIntentXxx_Click(), but it must
            // never actually be shown on screen anymore.
            ctrl.callCqOptionsButton.Visible = opMode == OpModes.ACTIVE;
            if (opMode == OpModes.ACTIVE)
            {
                ctrl.listenModeButton.Visible = true;
                ctrl.cqModeButton.Visible = true;
            }
            else
            {
                ctrl.listenModeButton.Visible = false;
                ctrl.cqModeButton.Visible = false;
            }
            ctrl.modeGroupBox.Visible = false;

            UpdateListenModeTxPeriod();
            DebugOutput($"{spacer}UpdateModeVisible, txMode:{txMode}");
        }

        private void ProcessDecodeMsg(EnqueueDecodeMessage dmsg, bool isSpecOp)
        {
            // Set unconditionally, before any early return below -- even a decode that gets
            // rejected still tells ShowStatus() which period is actually current right now.
            lastDecodeEvenPeriod = IsEvenCall(dmsg);

            if (dmsg.AutoGen && (dmsg.DeltaFrequency > offsetLoLimit && dmsg.DeltaFrequency < offsetHiLimit)) audioOffsets.Add(dmsg.DeltaFrequency);
            timeOffsets.Add(dmsg.DeltaTime);

            decodeCount++;
            consecNoDecodes = 0;

            if (opMode != OpModes.ACTIVE)
            {
                DebugOutput($"{spacer}ProcessDecodeMsg: skipped opMode:{opMode} msg:'{dmsg.Message}'");
                return;
            }

            if (dmsg.Message.Contains("..."))
            {
                DebugOutput($"{nl}{Time()}");
                DebugOutput($"{dmsg}{nl}{spacer}msg:'{dmsg.Message}'");
                DebugOutput($"{nl}{spacer}ProcessDecodeMsg(4), rejected: contains ...");
                return;
            }

            // Nexus semantic cutover, Stage 11 (2026-09-14): the single point every admission /
            // ranking / awards / reply decision below flows from. Nexus's own FT8/FT4 grammar
            // parser (tempo_core::message::Msg::parse) validates a message's real protocol
            // shape -- unlike WsjtxMessage's positional split, it never guesses a sender out of
            // text that matches no real message grammar. Root-caused live: a garbled/2-token
            // decode like "KP4PW RR73" (missing its real 3-token "<to> <de> RR73" middle field)
            // matches no Nexus grammar rule (RR73 needs exactly 3 tokens; the only 2-token form
            // is an i3=4 hashed/compound reply, which this isn't), so Nexus parses it Msg::Other
            // with From/To both null -- rejected right here, rather than being handed a fake
            // "RR73" sender the old heuristic accepted (later DXCC-classified via its "RR"
            // prefix as a phantom Russian station -- the live N6S/N7WRO/JF3RRP incidents).
            // WsjtxMessage.IsInvalidCall's own exact-match reserved-word rejection (RRR/RR73/73)
            // stays as defense-in-depth for whenever Nexus semantics aren't available (the .ini
            // rollback, an older EngineHost, or the UDP path).
            var idSem = dmsg.EffectiveSemantic(myCall);
            string deCall = idSem.From;
            // SemanticDecode.To is deliberately null for a CQ (see its own NullIfCq comment) --
            // materialized back to the literal "CQ" here so every downstream comparison in this
            // method (the isContest exception below, debug logging) keeps its existing
            // convention unchanged, without touching SemanticDecode's own canonical shape.
            string toCall = idSem.IsCq ? "CQ" : idSem.To;
            bool isContest = false;
            bool isInvalidType = false;

            isContest = IsContestMessage(idSem);
            if (isContest || (isInvalidType = string.Equals(idSem.Kind, "other", StringComparison.Ordinal)) || deCall == null || toCall == null)
            {
                // Contest/FD-format message directed to my callsign — the caller must reach the waiting list
                if (isContest && toCall == myCall && deCall != null) { }
                else
                {
                    DebugOutput($"{nl}{Time()}");
                    DebugOutput($"{dmsg}{nl}{spacer}msg:'{dmsg.Message}'");
                    DebugOutput($"{spacer}ProcessDecodeMsg(3), rejected: isContest:{isContest} isInvalidType:{isInvalidType} deCall:'{deCall}' toCall:'{toCall}'");
                    return;
                }
            }

            bool toMyCall = idSem.AddressedToMe;   // Stage 11 (was dmsg.IsCallTo(myCall))

            // Root-caused live, 2026-08-11: AddAllCallDict only ever keeps a decode addressed to
            // myCall or a CQ, so a callInProg decode heard working someone ELSE was silently
            // discarded before ShowStatus() could ever mention it -- the operator got no
            // indication callInProg was busy with another station, just unexplained silence.
            // Captured here, unconditionally, before that filter ever runs. Cleared the moment
            // callInProg replies to us again (the "someone else" info is stale at that point) or
            // callInProg itself changes (SetCallInProg).
            if (callInProg != null && string.Equals(deCall, callInProg, StringComparison.OrdinalIgnoreCase))
            {
                _callInProgHeardUtc = DecodeUtcOf(dmsg);
                if (toMyCall || idSem.IsCq)   // Stage 11 (was dmsg.IsCQ())
                {
                    // Turned to us, or now calling CQ -> it is no longer working that other
                    // station, so the "working <peer>" fact is stale immediately (5N0YEN live
                    // audit: 5N0YEN CQ'd mid-effort and the old "to R6TA, 73" kept rendering).
                    otherPartyForCallInProg = null;
                    otherPartyStage = null;
                    otherPartyForCallInProgUtc = default;
                    // The station being called is calling CQ again -- still not answering us
                    // (operator, 2026-10-05: W4DXR CQ'd every period while we called it and none
                    // of it was said; Smart Mode left it to this line, and this line left it out).
                    // Through the shared tracker, so "Repeat unchanged station progress each
                    // period" decides whether an unchanged CQ is said again ("still calling CQ").
                    otherPartyActivityRepeat = false;
                    otherPartyActivitySpeakable = idSem.IsCq && !toMyCall
                        && ShouldAnnounceTargetActivity(callInProg, "", TargetObservationKind.TargetCq, "", out otherPartyActivityRepeat);
                    callInProgCqUtc = (idSem.IsCq && !toMyCall) ? DecodeUtcOf(dmsg) : default;
                    // Any message from the target back to us resets the KA1BMF evidence count --
                    // it just proved it hasn't abandoned us, whatever it was doing in between.
                    _otherPartyOverStrikes = 0;
                    _otherPartyOverStrikeLastSlot = null;
                }
                else if (toCall != null)
                {
                    string other = WsjtxMessage.RemoveAngleBrackets(toCall);
                    otherPartyForCallInProg = (string.IsNullOrEmpty(other) || other.Contains(".")) ? null : other;
                    // The literal payload callInProg just sent that station -- report / roger-
                    // report / RRR / 73 / RR73 / grid -- read out verbatim by ShowStatus instead
                    // of Jimmy's own "working"/"signing with" wording. Last whitespace token of a
                    // TO DE PAYLOAD message; a bare 2-word short reply has no payload token.
                    string[] w = dmsg.Message.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    otherPartyStage = w.Length >= 3 ? w[w.Length - 1] : null;
                    // Recency stamp (5N0YEN live audit): the decode's own capture time when it
                    // carries one (Direct decodes always do), else now. ShowStatus renders the
                    // "to <peer>" fragment only while this is fresh.
                    otherPartyForCallInProgUtc = dmsg.RxDate > new DateTime(2000, 1, 1)
                        ? dmsg.RxDate.Add(dmsg.SinceMidnight)
                        : DateTime.UtcNow;
                    callInProgCqUtc = default;

                    // Shared target-activity unification (2026-09-11): the SPEECH decision for
                    // this identical fact, gated through the SAME per-target tracker Smart Start
                    // and Station Watch submit to. Deliberately deferred entirely to whichever
                    // watcher is active on this call -- when NEITHER is, this ordinary path is
                    // the sole narrator, exactly like today, just via the shared tracker so a
                    // later watcher hand-off inherits ledger continuity (no duplicate, no gap).
                    // The VISIBLE status line (otherStr) never reads this flag's producer path --
                    // only ShowStatus's own statusForSpeech consults otherPartyActivitySpeakable.
                    bool watcherOwnsThisTarget =
                        (_smartStart.IsActive && string.Equals(_smartStart.TargetCall, callInProg, StringComparison.OrdinalIgnoreCase)) ||
                        (_stationWatch.IsActive && string.Equals(_stationWatch.TargetCall, callInProg, StringComparison.OrdinalIgnoreCase));
                    otherPartyActivityRepeat = false;
                    if (watcherOwnsThisTarget)
                    {
                        otherPartyActivitySpeakable = false;
                    }
                    else
                    {
                        var fact = TargetActivityClassifier.ClassifyPeerActivity(dmsg, callInProg, myCall);
                        otherPartyActivitySpeakable = fact.HasValue &&
                            ShouldAnnounceTargetActivity(fact.Value.Target, fact.Value.Peer, fact.Value.Kind, fact.Value.Value);
                    }

                    // KA1BMF live-radio audit (2026-09-08), revised for the VP5/K5UR incident
                    // (2026-09-14): our active partner just sent a SUBSTANTIVE exchange message
                    // -- a signal report, R-report, or RRR -- to a real third station, not to us.
                    // That alone is no longer treated as conclusive: a busy pileup-running DX
                    // station can genuinely be juggling several simultaneous QSOs by hand (VP5/
                    // K5UR sent KB0UZT a report, then 30s later sent LU2NI an R-report, then
                    // returned to close with KB0UZT), so one such over is inconclusive evidence,
                    // not proof. Jimmy now requires ctrl.otherStationRepliesBeforeYielding (see
                    // _otherPartyOverStrikes's own comment) distinct other-station transmit
                    // periods in a row -- with nothing addressed to us in between -- before it
                    // stops sending another over and yields the contact exactly the way an
                    // operator Escape would (YieldActiveContactToOtherQso). One shared guard for
                    // every active-contact origin -- an ordinary Enter/queue-started QSO and a
                    // Smart Start QSO after hand-off alike -- BUT only with Smart Mode (the Smart
                    // QSO Start option) checked (operator, 2026-09-30): unchecked, Jimmy keeps
                    // calling whether or not the station is busy, until the Repeat Limit, as it
                    // did before Smart Start existed. The Smart Start *calling* phase keeps its own richer yield
                    // (ServiceSmartStartAwaitingEngagement -> YieldSmartStartToOtherQso, which
                    // carries the cumulative Repeat Limit / standby-round accounting and its own
                    // "standing by" narration), so it is deliberately left to that path. A
                    // partner -> peer RR73 / 73 is a QSO *close*, not an active exchange, and is
                    // never treated as busy evidence here (Smart Start / Work Now still read it
                    // as an opening). The existing Repeat Limit and Smart Start time limit remain
                    // the authoritative backstops regardless of this setting -- this only governs
                    // how eagerly Jimmy proactively yields, never whether it eventually gives up.
                    if (_directConnected && !isSpecOp && otherPartyForCallInProg != null && ctrl.smartQsoStartEnabled)
                    {
                        var partnerSem = dmsg.EffectiveSemantic(myCall);
                        bool smartStartCallingThisTarget =
                            _smartStart.IsActive && _smartStart.AwaitingEngagement
                            && string.Equals(callInProg, _smartStart.TargetCall, StringComparison.OrdinalIgnoreCase);
                        if ((partnerSem.IsReport || partnerSem.IsRReport || partnerSem.IsRrr)
                            && !partnerSem.AddressedToMe
                            && !smartStartCallingThisTarget)
                        {
                            // Distinct transmit PERIODS, not duplicate decodes -- only advance
                            // once per new slot, so re-processing within the same period (should
                            // never happen post-dedup, but defense-in-depth) can't inflate it.
                            if (_otherPartyOverStrikeLastSlot != _directLastSlotSeen)
                            {
                                _otherPartyOverStrikes++;
                                _otherPartyOverStrikeLastSlot = _directLastSlotSeen;
                            }

                            int threshold = Math.Max(1, Math.Min(6, ctrl.otherStationRepliesBeforeYielding));
                            if (_otherPartyOverStrikes >= threshold)
                            {
                                YieldActiveContactToOtherQso(callInProg, otherPartyForCallInProg);
                            }
                            else
                            {
                                DebugOutput($"{Time()} active partner '{callInProg}' working '{otherPartyForCallInProg}' -- " +
                                    $"{_otherPartyOverStrikes}/{threshold} other-station over(s), not yielding yet");
                            }
                        }
                    }
                }
            }

            dmsg.OffAir = true;     //default: play sound

            // Stage A6 (migration roadmap): compute Jimmy's own classification for this
            // decode once, here, before anything below reads a classification-derived
            // field. dmsg's own wire-supplied fields (IsDx/IsNewCallOnBand/etc.) are left
            // untouched -- every consumer downstream reads dmsg.EffectiveClassification()
            // instead (Classification/ClassificationCutover.cs), which returns this
            // computed value or falls back to the wire fields per the rollback flag.
            // Phase G-prep (2026-09-14): pass idSem.Grid (already computed above from Nexus
            // semantics, canonicalized the same way that closed the VP5/K5UR bracket bug) as
            // canonicalGrid so Classify() doesn't re-parse dmsg.Message's raw text for the grid
            // that drives its real Distance/Azimuth ranking output (CallQueueRanker's
            // DIST_DECR/DIST_INCR and beam ranking) -- confirmed via tracing this is not
            // display-only.
            dmsg.Classified = Classifier.Classify(deCall, CurrentBandStr, dmsg.Message, myGrid, myContinent, idSem.Grid);
            // Worked before, new country and new band: Nexus's facts for this decode decide when
            // the engine sent them (see NexusWorked).
            NexusWorked.Apply(dmsg.Classified, dmsg.NexusWorked, CurrentBandStr);
            // T15 fix, 2026-08-23 (LIKELY bug -- KJ5OUL, 2026-08-21): Classify() is stateless per
            // decode -- a CQ carrying a grid resolves real distance/bearing/country/continent,
            // but a later report/73/RR73 from the SAME station in the SAME band session often
            // has no grid at all, and (confirmed live) RequeueAbortedCall (Escape/Halt) re-enqueues
            // callInProg using its OWN captured decode, which CallQueueStore.UpdateCall's
            // priority-improvement branch can then fully REPLACE with that next gridless message
            // -- silently downgrading known location facts to ClassifiedCall's own -1/empty
            // "unknown" defaults. Merges the freshly computed classification against the
            // best-known facts seen so far THIS band session for the same call: a field already
            // resolved (grid-derived distance/azimuth, or a real country/continent) is never
            // overwritten by an unresolved/empty one, and a genuinely BETTER new value still
            // updates the cache. Cleared on confirmed band change (ClearCalls(true)), not on
            // Halt -- band-session-scoped, matching the required outcome exactly.
            MergeBandSessionLocation(deCall, dmsg.Classified);
            ClassifiedCall classification = dmsg.EffectiveClassification();

            //do some processing not directly related to replying immediately
            //set initial priority
            dmsg.SequenceNumber = NextMsgSeqNum();
            dmsg.Priority = (int)CallPriority.DEFAULT;
            if (toMyCall) dmsg.Priority = (int)CallPriority.TO_MYCALL;       //as opposed to a decode from anyone else
            if (classification.IsNewCountryOnBand) dmsg.Priority = (int)CallPriority.NEW_COUNTRY_ON_BAND;
            if (classification.IsNewCountry) dmsg.Priority = (int)CallPriority.NEW_COUNTRY;

            // Upgrade directed-alert CQ calls to WANTED_CQ unconditionally — whether a CQ is
            // directed (e.g. CQ POTA) is a property of the message, not of the operator's filter
            // settings.  The Call Filters decide whether the classified call is admitted; the
            // classification itself must not depend on filter state.
            if (dmsg.Priority == (int)CallPriority.DEFAULT && idSem.IsCq)   // Stage 11 (was dmsg.IsCQ())
            {
                string directedTo = idSem.CqTarget;   // Stage 9 (was WsjtxMessage.DirectedTo)
                if (IsDirectedAlert(directedTo, classification.IsDx))
                    dmsg.Priority = (int)CallPriority.WANTED_CQ;
            }

            dmsg.Category = _awardTagger.DeriveCategory(dmsg);   //after Priority set; before SetRank
            _awardTagger.CheckAwardAlert(dmsg);   // independent of Category/Call Filters admission -- see method comment
            SetRank(dmsg);      //only after priority set

            UpdateCallQueue(deCall, dmsg);      //newest call from station replaces older in call queue, so quality is kept current for sorting

            //detect previous signoff before adding call to allCallDict
            bool recdPrevSignoff = RecdSignoff(deCall);

            //if caller has not already signed off (with 73 or RR73) or already logged:
            //current msg (not to myCall) might be replaceable by a previous msg (to myCall)
            //rec'd later in the QSO cycle than this msg;
            //this is the case when a caller stops calling myCall
            // Stage 12 audit (2026-09-14): dead code (block comment) -- the DeCall()/ToCall()/
            // IsCQ() calls inside it never execute. Not converted.
            /*//and starts CQing again or is new country replying to another caller
            if (!toMyCall && dmsg.AutoGen && !logList.Contains(deCall) && !recdPrevSignoff && (dmsg.IsCQ() || dmsg.IsNewCountryOnBand))
            {
                List<EnqueueDecodeMessage> msgList;
                if (allCallDict.TryGetValue(deCall, out msgList))
                {
                    //find latest msg from deCall to myCall
                    EnqueueDecodeMessage rmsg;
                    if ((rmsg = msgList.FindLast(RogerReport)) != null || (rmsg = msgList.FindLast(Report)) != null || (rmsg = msgList.FindLast(Reply)) != null)
                    {
                        if (rmsg.DeCall() != null && rmsg.ToCall() != null)     //sanity check
                        {
                            DebugOutput($"{Time()}");
                            DebugOutput($"{dmsg}{nl}{spacer}msg:'{dmsg.Message}'");
                            DebugOutput($"{spacer}ProcessDecodeMsg(2), substitute msg found:");
                            DebugOutput($"{rmsg}{nl}{spacer}msg:'{rmsg.Message}'");
                            dmsg.Message = rmsg.Message;
                            dmsg.OffAir = false;        //flag no sound, no save
                            toMyCall = true;
                        }
                    }
                }
            }*/

            if (toMyCall && dmsg.AutoGen)
            {
                DebugOutput($"{nl}{Time()}");
                DebugOutput($"{dmsg}{nl}{spacer}msg:'{dmsg.Message}' decodeCycle:{CurrentDecodeCycleString()} decodesProcessed:{decodesProcessed} cqPaused:{cqPaused}");
                DebugOutput($"{spacer}ProcessDecodeMsg(1), deCall:'{deCall}' callInProg:'{CallPriorityString(callInProg)}' recdPrevSignoff:{recdPrevSignoff}");
                DebugOutput($"{spacer}txEnabled:{txEnabled} transmitting:{transmitting} restartQueue:{restartQueue} RecdAnyMsg:{RecdAnyMsg(deCall)}");

                consecTimeoutCount = 0;

                if (deCall == discardCall)      //reset count of periods with no call from discardCall
                {
                    discardCallCycleCount = 0;
                    DebugOutput($"{spacer}discardCall:'{discardCall}' discardCallCycleCount:{discardCallCycleCount}");
                }

                int prevTo = 0;
                bool tmpBlock = false;
                bool isPota = IsPotaCall(dmsg);
                int maxTo = MaxTimeoutsForMsg(isPota);
                timeoutCallDict.TryGetValue(deCall, out prevTo);
                DebugOutput($"{spacer}prevTo:{prevTo} maxTo:{maxTo}");
                if (!(idSem.Is73 || idSem.IsRr73) && !idSem.IsRrr && prevTo >= maxTo)        //trouble finishing signal report(s)
                {
                    StatusView.ShowMessage(Wording.Fill("Msg.BlockingTemporarily", ("Call", SC(deCall))), false);
                    DebugOutput($"{spacer}ignoring call, prevTo:{prevTo} restartQueue:{restartQueue}");
                    tmpBlock = true;
                }

                CheckLateLog(deCall, dmsg);
                UpdateDebug();

                //if call not already logged: save Report (...+03) and RogerReport (...R-02) decodes for out-of-order call processing
                //except save RR73 and 73 for later recdPrevSignoff check, also needed for status display
                //don't save if a substituted message
                if ((!ContactOnRecord(deCall) || idSem.Is73 || idSem.IsRr73) && dmsg.OffAir)
                {
                    AddAllCallDict(deCall, dmsg);
                }

                if (IsBlocked(deCall) || tmpBlock)
                {
                    StatusView.ShowMessage(Wording.Fill("Msg.IsBlocked", ("Call", SC(deCall))), false);
                    if (debugDetail) DebugOutput($"{spacer}{deCall} ignored, blocked");
                    return;
                }

                // Weak-signal floor: never suppress the station we're actively working —
                // SNR can dip on a final RR73/73 and we must not drop a QSO in progress.
                if (AtOrBelowSnrFloor(dmsg.Snr, deCall))
                {
                    KeepOutForSnrFloor(deCall, dmsg.Snr);
                    return;
                }

                DebugOutput($"{spacer}deCall:{deCall} dmsg.Priority:{dmsg.Priority} callQueue.Contains:{callQueue.Contains(deCall)} SentAnyMsg:{SentAnyMsg(deCall)}");
                //if calling CQ DX and ignore non-DX replies
                if (!classification.IsDx
                    && dmsg.Priority > (int)CallPriority.NEW_COUNTRY_ON_BAND
                    && txMode == TxModes.CALL_CQ
                    && ctrl.callCqDxCheckBox.Checked
                    && ctrl.ignoreNonDxCheckBox.Checked
                    && !callQueue.Contains(deCall)
                    && !SentAnyMsg(deCall)
                    && !(idSem.Is73 || idSem.IsRr73)
                    )
                {
                    StatusView.ShowMessage(Wording.Fill("Msg.IgnoredNotDx", ("Call", SC(deCall))), false);
                    DebugOutput($"{spacer}{deCall} ignored, DX only");
                    return;
                }

                consecTxCount = 0;          //reset Tx hold count since we're being heard
                DebugOutput($"{spacer}consecTxCount:0");

                bool isCorrectTimePeriod = IsCorrectTimePeriodForMode(dmsg);
                DebugOutput($"{spacer}isCorrectTimePeriod:{isCorrectTimePeriod}");

                // IsRogers() (bare "RRR") is included here alongside 73/RR73: per FT8/FT4
                // protocol, RRR just means "all received" -- it isn't itself a sign-off, so a
                // station can legitimately keep repeating it (e.g. auto-repeating because they
                // haven't yet decoded our final 73). But once we've already logged this call
                // this session/band, a repeat RRR is never a new contact opportunity -- it must
                // not silently re-add them to the queue as if unworked (see project notes,
                // 2026-07-07: AC7WY reappearing in the list after being logged).
                bool ignore = (idSem.Is73 || idSem.IsRrr || (idSem.IsRr73 && !ctrl.replyRR73CheckBox.Checked)) && ContactOnRecord(deCall);
                if (ignore)
                {
                    finalSignoffCall = deCall;
                    ShowStatus();
                }

                // KF0MZU, 2026-10-01: a station already logged this mode/band repeating its report
                // (R-NN or bare) did not copy our RR73 -- it belongs to the contact just logged, not
                // a new call (a new contact never opens with a report). Nexus keeps that contact
                // Confirming and answers the repeat with one RR73 (WSJT-X's own behaviour), so it is
                // not queued; it is noted for the runaway-Tx backstop, which must not count that
                // answering RR73 as an orphan (WsjtxClient.Direct.cs, _closingRepeatCall).
                // Not after a fresh call of ours to it since it was logged: a report then answers
                // the new call (_calledAgainSinceLogged).
                bool closingRepeat = !ignore && (idSem.IsRReport || idSem.IsReport) && ContactOnRecord(deCall);
                if (!ignore && (idSem.IsRReport || idSem.IsReport) && _calledAgainSinceLogged.Contains(deCall))
                    DebugOutput($"{spacer}'{deCall}' already logged, but its report answers our new call: a new contact");
                if (closingRepeat)
                {
                    DebugOutput($"{spacer}'{deCall}' already logged, repeating its report: the closing exchange, not a new call");
                    _closingRepeatCall = deCall;
                    _closingRepeatSlot = _directLastSlotSeen;
                }

                if (!txEnabled && deCall != null && !(idSem.Is73 || idSem.IsRr73) && !ignore && !closingRepeat)
                {
                    if (!callQueue.Contains(deCall))
                    {
                        if (isCorrectTimePeriod)
                        {
                            DebugOutput($"{spacer}'{deCall}' not in queue");
                            _callQueueStore.AddCall(deCall, dmsg);

                            //check for call after decodes "done"
                            if (decodesProcessed && !cqPaused)
                            {
                                DebugOutput($"{spacer}late decode(1), restartQueue:{restartQueue}");
                                StartProcessDecodeTimer2();
                            }
                            if (!_lastAddCallCategoryPlayed) Sounds.PlaySoundEvent(ctrl.soundEnabled_CallAdded, ctrl.soundFile_CallAdded);
                        }
                    }
                    else
                    {
                        DebugOutput($"{spacer}'{deCall}' already in queue");
                        _callQueueStore.UpdateCall(deCall, dmsg);
                    }
                    UpdateDebug();
                }

                //decode processing of calls to myCall requires txEnabled
                if (txEnabled && deCall != null)
                {
                    DebugOutput($"{spacer}'{deCall}' is to {myCall}");
                    if ((deCall == callInProg || (txTimeout && deCall == tCall)) && recdPrevSignoff)        //cancel call in progress
                    {
                        restartQueue = true;
                        DebugOutput($"{spacer}already rec'd signoff, restartQueue:{restartQueue}");
                    }
                    else
                    {
                        if (!(idSem.Is73 || idSem.IsRr73) && !ignore && !closingRepeat)       //not a 73 or RR73 (or an already-logged repeat signoff or report)
                        {
                            DebugOutput($"{spacer}not a 73 or RR73");
                            if (deCall != callInProg)
                            {
                                DebugOutput($"{spacer}{deCall} is not callInProg:{CallPriorityString(callInProg)}");
                                if (!callQueue.Contains(deCall))        //call not in queue, enqueue the call data
                                {
                                    if (isCorrectTimePeriod)
                                    {
                                        DebugOutput($"{spacer}'{deCall}' not already in queue");
                                        _callQueueStore.AddCall(deCall, dmsg);

                                        //check for high-priority call after decodes "done"
                                        DebugOutput($"{spacer}transmitting:{transmitting}");
                                        if (decodesProcessed && !cqPaused)
                                        {
                                            DebugOutput($"{spacer}late decode(2), restartQueue:{restartQueue}");
                                            StartProcessDecodeTimer2();
                                        }
                                        if (!_lastAddCallCategoryPlayed) Sounds.PlaySoundEvent(ctrl.soundEnabled_CallAdded, ctrl.soundFile_CallAdded);
                                    }

                                }
                                else       //call is already in queue, update the call data
                                {
                                    DebugOutput($"{spacer}'{deCall}' already in queue");
                                    _callQueueStore.UpdateCall(deCall, dmsg);
                                }
                            }
                            else        //call is in progress
                            {
                                DebugOutput($"{spacer}{CallPriorityString(deCall)} is callInProg, txTimeout:{txTimeout} cancelledCall:'{cancelledCall}' isSpecOp:{isSpecOp}");

                                if (isCorrectTimePeriod)
                                {
                                    // No station sound for a reply from the station already being
                                    // worked (operator, 2026-10-02: OM3DX's "-02" played the new-DXCC
                                    // crow mid-QSO, SP1TJ's grid the trumpet) -- that sound said "new
                                    // station" when it was first found; QSO replies are spoken.
                                    _callQueueStore.AddCall(deCall, dmsg, playSounds: deCall != callInProg);

                                    if ((txEnabled && txMode == TxModes.LISTEN) || (!cqPaused && txMode == TxModes.CALL_CQ))
                                    {
                                        // "Working {Callsign}" (QsoStarted) is meant to announce
                                        // ONCE per contact -- the moment Jimmy first commits to
                                        // replying -- not again on a later reply within the SAME
                                        // ongoing exchange (e.g. the roger-report reply). See
                                        // _qsoStartedAnnouncedForCall's own comment.
                                        if (!_qsoStartedAnnouncedForCall)
                                        {
                                            replyFromInProg = true;       //special status shown when callInProg will be replied to
                                            _qsoStartedAnnouncedForCall = true;
                                        }
                                        DebugOutput($"{spacer}replyFromInProg:{replyFromInProg}");
                                        ShowStatus();
                                    }

                                    //check for call after decodes "done"
                                    if (decodesProcessed && !cqPaused)
                                    {
                                        DebugOutput($"{spacer}late decode(3), restartQueue:{restartQueue}");
                                        StartProcessDecodeTimer2();
                                    }
                                    if (!_lastAddCallCategoryPlayed && deCall != callInProg) Sounds.PlaySoundEvent(ctrl.soundEnabled_CallAdded, ctrl.soundFile_CallAdded);
                                }
                            }
                        }
                        else        //decode is 73 or RR73 msg
                        {
                            DebugOutput($"{spacer}decode is 73 or RR73, IsRR73:{idSem.IsRr73} isSpecOp:{isSpecOp} checked:{ctrl.replyRR73CheckBox.Checked} priority:{Priority(deCall)} contains:{logList.Contains(deCall)}");
                            if (deCall == callInProg)       ///check for ignore 73 or RR73
                            {
                                //                 WSJT-X will not reply automatically to RR73 for F/H msg
                                if (idSem.Is73 || (idSem.IsRr73 && isSpecOp) || !ContactOnRecord(deCall) || (!ctrl.replyRR73CheckBox.Checked && Priority(deCall) > (int)CallPriority.NEW_COUNTRY_ON_BAND))     //if new country, RR73 gets a 73 reply
                                {
                                    if (idSem.IsRr73) DebugOutput($"{spacer}WSJT-X not replying to RR73");
                                    restartQueue = true;
                                    DebugOutput($"{spacer}call is in progress, restartQueue:{restartQueue}");
                                    if ((decodesProcessed && !cqPaused) || transmitting)
                                    {
                                        //prevent calling CQ when not wanted
                                        DebugOutput($"{spacer}late decode (RR)73, restartQueue:{restartQueue}");
                                        //StartProcessDecodeTimer2();
                                    }
                                }
                                else        //allow WSJT-X to reply automatically to RR73
                                {
                                    DebugOutput($"{spacer}WSJT-X is replying to RR73");
                                    AddTimeoutCall(deCall);
                                }
                            }
                            else        //deCall is not call in progress
                            {
                                //check for required reply to RR73
                                // T16 fix, 2026-08-23: !_completedThisPollTick.Contains(deCall) added --
                                // without it, a station whose own QSO CompleteQso just finished earlier
                                // in THIS SAME poll tick (DirectApplyStatus runs before this) could be
                                // immediately re-admitted here by its own trailing RR73 decode, exactly
                                // reproducing the W5PF post-completion queue-reappearance bug this same
                                // pass fixed in DirectApplyStatus. A DIFFERENT already-logged station's
                                // courtesy-RR73 (the case this branch exists for) is unaffected.
                                if (isCorrectTimePeriod && logList.Contains(deCall) && idSem.IsRr73 && !_completedThisPollTick.Contains(deCall) && (ctrl.replyRR73CheckBox.Checked || Priority(deCall) <= (int)CallPriority.NEW_COUNTRY_ON_BAND))        //call not in queue, enqueue the call data
                                {
                                    AddTimeoutCall(deCall);
                                    //allow RR73 to be processed
                                    if (!callQueue.Contains(deCall))
                                    {
                                        DebugOutput($"{spacer}'{deCall}' not already in queue");
                                        _callQueueStore.AddCall(deCall, dmsg);
                                        if (!_lastAddCallCategoryPlayed) Sounds.PlaySoundEvent(ctrl.soundEnabled_CallAdded, ctrl.soundFile_CallAdded);
                                    }
                                    else
                                    {
                                        _callQueueStore.UpdateCall(deCall, dmsg);
                                    }
                                }
                                else //don't process the 73 or RR73
                                {
                                    _callQueueStore.RemoveCall(deCall);     //may have been added manually
                                }
                            }
                        }
                    }
                    UpdateDebug();
                }
            }
            else    //not toMyCall or is not auto-generated
            {
                //only resulting action is to add call to callQueue, optionally restart queue
                AddSelectedCall(dmsg);              //known to be "new" and not "replay
                UpdateDebug();
            }

            return;
        }

        private bool CheckActive()
        {
            //*****************************************
            //check for transition from START to ACTIVE
            //****************************************
            // Stage A7: commConfirmed (the non-standard cmd:7 echo) is no longer
            // required here -- see the same note on the IDLE->START gate in
            // WsjtxClient.Protocol.cs.
            if (myCall != null && supportedModes.Contains(mode) && specOp == 0 && opMode == OpModes.START && (!ctrl.freqCheckBox.Checked || !_requireOffsetForActive || (oddOffset > 0 || evenOffset > 0)))
            {
                opMode = OpModes.ACTIVE;
                if (txMode == TxModes.LISTEN)
                {
                    Pause(true, false);
                }

                UpdateModeVisible();
                UpdateBandComboBox();
                UpdateCallListAccessibleName();
                ctrl.RefreshStillNeedCache();    //reload Still Need live-tag cache now that the current band is known
                ctrl.OnJimmyReachedActive();    //kicks off automatic logbook sync, once per session, after a short delay
                DebugOutput($"{Time()} opMode START -> ACTIVE");
                UpdateDebug();
                if (_cqWhenReady)
                {
                    // Alt+C was pressed while the slot check was running (CqRequestedBeforeReady):
                    // start CQ now, exactly as Alt+C does when ready. Deferred so this transition
                    // finishes first.
                    _cqWhenReady = false;
                    DebugOutput($"{spacer}starting the CQ asked for before ready");
                    ctrl.BeginInvoke(new Action(() => ctrl.cqModeButton_Click(null, null)));
                }
                return true;
            }
            return false;
        }

        // Alt+C before Jimmy Next is ready to call CQ (2026-11-17). It used to do nothing, silently.
        // While only the transmit slot check holds it back (opMode START with everything else in
        // place; CheckActive moves on once both periods are measured), CQ starts by itself when
        // that finishes. Anything else is said in a few words. Listen mode or a session reset
        // cancels a waiting CQ.
        private bool _cqWhenReady;

        internal void CqRequestedBeforeReady()
        {
            string key;
            if (opMode == OpModes.START && myCall != null && supportedModes.Contains(mode) && specOp == 0)
            {
                _cqWhenReady = true;
                key = "Msg.CqWhenSlotChecked";
            }
            else if (!_directConnected || opMode == OpModes.IDLE)
                key = "Msg.CqEngineNotReady";
            else if (myCall == null)
                key = "Msg.CqNoCallsign";
            else
                key = "Msg.CqNotReady";
            DebugOutput($"{Time()} Alt+C before ready: opMode:{opMode} myCall:'{myCall}' mode:'{mode}' -> {key}");
            StatusView.ShowMessage(Wording.Get(key), false);
        }

        // StartProcessDecodeTimer() and CheckMyCall(StatusMessage) were removed 2026-08-18:
        // StartProcessDecodeTimer's only caller was the dead ProcessTxStart (removed above);
        // CheckMyCall's only callers were inside the dead classic UDP dispatcher
        // (WsjtxClient.Protocol.cs) -- Direct mode learns myCall/myGrid from ConnectDirectEngine's
        // own parameters instead (WsjtxClient.Direct.cs), never from a parsed StatusMessage.

        private void CheckNextXmit()
        {
            //can be called anytime, but will be called at least once per decode period shortly before the tx period begins;
            //can result in tx enabled (or disabled)
            DebugOutput($"{Time()} CheckNextXmit, txTimeout:{txTimeout} callQueue.Count:{callQueue.Count}");
            DateTime dtNow = DateTime.UtcNow;      //helps with debugging to do this here

            //*******************
            //Best Tx freq update
            //*******************
            if (autoFreqPauseMode == autoFreqPauseModes.ENABLED)        //auto freq update started
            {
                DebugOutput($"{spacer}CheckNextXmit(4) start");
                autoFreqPauseMode = autoFreqPauseModes.ACTIVE;
                UpdateCallInProg();
                DebugOutput($"{spacer}auto freq update continue");
                DebugOutput($"{spacer}CheckNextXmit(4) end, autoFreqPauseMode:{autoFreqPauseMode}");
                return;
            }
            else if (autoFreqPauseMode == autoFreqPauseModes.ACTIVE)        //end auto freq update
            {
                DebugOutput($"{spacer}CheckNextXmit(5) start");
                DebugOutput($"{spacer}auto freq update end");
                DisableAutoFreqPause();
                if (txMode == TxModes.CALL_CQ || callInProg != null) EnableTx();
                DebugOutput($"{spacer}CheckNextXmit(5) end, autoFreqPauseMode:{autoFreqPauseMode}");
            }

            //********************
            //Tx state processing
            //********************
            //check for time to resume CQing mode,
            //or disable tx for listen mode
            if (txTimeout)        //important to sync qso logged to end of xmit, and manually-added call(s) to status msgs
            {
                DebugOutput($"{spacer}CheckNextXmit(1) start");
                DebugOutput($"{spacer}callQueue.Count:{callQueue.Count} ctrl.freqCheckBox.Checked:{ctrl.freqCheckBox.Checked} mode:'{mode}'");
                DebugOutput($"{_callQueueStore.CallQueueString()}");

                //start CQing (or if Listening: prepare for replying) 
                if (txMode == TxModes.LISTEN)
                {
                    Pause(true, false);
                    consecTxCount = 0;
                    DebugOutput($"{spacer}consecTxCount:0");
                }
                else        //CQ mode
                {
                    DebugOutput($"{spacer}no entries in queue, start CQing");
                    SetupCq(true);      //also sets WSJT-X "Tx Enable" button state
                }
                restartQueue = false;           //get ready for next decode phase
                txTimeout = false;              //ready for next timeout
                tCall = null;
                xmitCycleCount = 0;

                DebugOutputStatus();
                DebugOutput($"{spacer}CheckNextXmit(1) end, restartQueue:{restartQueue} txTimeout:{txTimeout}");
                UpdateDebug();      //unconditional
                return;             //don't process newDirCq
            }

            //*************************************
            //Directed CQ / new setting / best freq
            //*************************************
            if (txMode == TxModes.CALL_CQ)
            {
                DebugOutput($"{spacer}CheckNextXmit(4) start");
                if (callInProg == null)
                {

                    DebugOutput($"{spacer}CheckNextXmit(2) start");
                    if (ctrl.freqCheckBox.Checked && oddOffset > 0 && evenOffset > 0)
                    {
                        //set/show frequency offset for period after decodes started
                        if (settingChanged)
                        {
                            ctrl.WsjtxSettingConfirmed();
                            settingChanged = false;
                        }
                    }

                    if (newDirCq)
                    {
                        // Captured once (Phase C) so the SAME token both appears in curCmd's
                        // text AND feeds the cached semantic below -- calling NextDirCq() twice
                        // could hand each purpose a different random pick.
                        string dirCq = NextDirCq();
                        string cqMsg = $"CQ{dirCq} {myCall} {myGrid}";
                        replyCmd = null;        //invalidate last reply cmd since not replying
                        replyDecode = null;
                        curCmd = cqMsg;
                        _curCmdSemantic = BuildOwnCqSemantic(dirCq);
                        newDirCq = false;
                        DebugOutput($"{spacer}newDirCq:{newDirCq}");
                        if (settingChanged)
                        {
                            ctrl.WsjtxSettingConfirmed();
                            settingChanged = false;
                        }
                    }

                    UpdateWsjtxOptions();
                    DebugOutputStatus();
                    DebugOutput($"{spacer}CheckNextXmit(4) end");
                    UpdateDebug();      //unconditional
                    return;
                }
                else
                {
                    //LogBeep();
                    DebugOutput($"{spacer}CheckNextXmit(4) end, callInProg:{callInProg}");
                }
            }
        }

        // ProcessDecodes() -- the classic UDP dispatcher's own "receive period just ended" driver
        // (queue-age expiry, discard-count tracking, CheckNextXmit dispatch, the "resume after
        // timeout" ReplyTo(idx) auto-select, and the callAddedCheckBox chime) -- was removed
        // 2026-08-18. Only ever called from ProcessDecodeTimerTick, itself only ever started from
        // the now-deleted dispatcher. Direct mode's own per-period-boundary equivalent (queue-age
        // expiry, discard tracking, the Tx-hold safety net's recovery half) lives in
        // DirectApplyDecodes' own new-slot detection instead (WsjtxClient.Direct.cs) -- already
        // there. The "resume after timeout" auto-select has no Direct-mode equivalent because
        // Direct mode's whole call-selection model is operator-driven (double-click/Enter/Alt+N,
        // by accessible-app design, not an auto-CQ-answering bot) -- see WsjtxClient.Uploads.cs's
        // own comment on OnQsoLogged's removal for the fuller version of this same finding.

        // (ScheduleStatusAnnounce() -- the old wall-clock "N available stations" batch timer --
        // was removed 2026-09-03. Routine-status speech deferral is SpeechCoordinator's job now:
        // SpeakWhen.AfterRx, released by the real end-of-decode-pass signal from
        // DirectApplyDecodes' new-slot detection, coalesced to the latest, and dropped if
        // physical TX starts first. ctrl.statusBatchDelayMs no longer feeds anything here.)

        // ProcessTxStart()/ProcessTxEnd() -- the classic UDP dispatcher's own transmitting-
        // transition handlers (Tx-hold safety net, consecutive-CQ/timeout tracking, early/normal
        // QSO logging via LogQso below, xmit-cycle counting) -- were removed 2026-08-18. Only ever
        // called from the now-deleted dispatcher; Direct mode has had its own independent,
        // already-verified equivalent for every one of these since the 2026-08-12 UDP-to-Direct
        // parity pass (DirectApplyStatus/DirectApplyDecodes, WsjtxClient.Direct.cs -- Tx-hold
        // safety net, transmitting-edge Notify.OnTransmittingChanged, and its own curTxMsg/
        // callInProg/Is73orRR73 -> LogQso detection), not something this removal needs to add.

        //log a QSO (early or normal timing in QSO progress)
        private void LogQso(string call)
        {
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return;          //no previous call(s) from DX station
            EnqueueDecodeMessage rMsg;
            if ((rMsg = msgList.FindLast(RogerReport)) == null && (rMsg = msgList.FindLast(Report)) == null) return;        //the DX station never reported a signal
            if (!sentReportList.Contains(call)) return;         //never reported SNR to the DX station
            RequestLog(call, rMsg, null);
        }

        private bool IsEvenPeriod(int secPastHour)          //or seconds since midnight
        {
            // Fix, 2026-09-14 (Stage 7c timing audit): the FT4 window table now lives in the one
            // shared WsjtxClient.IsFt4EvenWindow, no longer duplicated here and in
            // DxSpotWatcher.IsEvenPeriod independently.
            if (mode == "FT4") return IsFt4EvenWindow(secPastHour);
            if (mode == "FT2") return IsFt2EvenWindow(secPastHour);

            return (secPastHour / (trPeriod / 1000)) % 2 == 0;
        }

        internal bool IsEvenCall(EnqueueDecodeMessage d)
        {
            return IsEvenPeriod((d.SinceMidnight.Minutes * 60) + d.SinceMidnight.Seconds);
        }

        // Phase C (2026-09-14): a synthetic SemanticDecode for a CQ Jimmy just built itself --
        // there is nothing to parse, since Jimmy already knows exactly what it constructed (a
        // CQ from myCall, optionally directed). `dirCqToken` is NextDirCq()'s own return shape
        // (either "" for a plain CQ, or a bare directed-CQ token like "DX"/"POTA" with no
        // surrounding whitespace) -- CqTarget mirrors WsjtxMessage.DirectedTo's null-for-plain
        // convention so a consumer reading either source sees the same shape.
        private SemanticDecode BuildOwnCqSemantic(string dirCqToken)
        {
            string dir = string.IsNullOrEmpty(dirCqToken) ? null : dirCqToken.Trim();
            bool directed = !string.IsNullOrEmpty(dir);
            return new SemanticDecode
            {
                Source = "jimmy-tx-cq",
                Kind = directed ? "directedCq" : "cq",
                IsCq = true,
                IsDirectedCq = directed,
                CqTarget = dir,
                From = myCall,
                To = null,
                CallForm = "standard",
            };
        }

        private string NextDirCq()
        {
            string dirCq = "";

            List<string> dirList = new List<string>();
            if (ctrl.callNonDirCqCheckBox.Checked)
            {
                dirList.Add("");            //note zero length
            }

            if (ctrl.callCqDxCheckBox.Checked)
            {
                dirList.Add("DX");
            }

            if ((ctrl.callDirCqCheckBox.Checked && ctrl.directedTextBox.Text.Trim().Length > 0))
            {
                // A locked entry (picked in the Call CQ dialog) always wins over rotation --
                // but only while it's still one of the currently-typed entries, so editing the
                // text box to drop a locked code falls back to Random instead of silently
                // repeating a code the operator no longer wants at all.
                string locked = ctrl.directedCqLockedEntry;
                string[] entries = ctrl.CallDirCqEntries();
                if (!string.IsNullOrEmpty(locked) && entries.Contains(locked, StringComparer.OrdinalIgnoreCase))
                    dirList.Add(locked);
                else
                    dirList.AddRange(entries);
            }

            if (dirList.Count > 0)
            {
                string s = dirList[rnd.Next(dirList.Count)];
                if (s.Length <= 4 && s.Length > 0) dirCq = " " + s;          //is directed else non-directed
                DebugOutput($"{spacer}dirCq:'{dirCq}'");
            }

            return dirCq;
        }

        private void ResetOpMode()
        {
            StopDecodeTimers();
            decodeCycle = 0;
            decodeCount = 0;
            consecNoDecodes = 0;
            DebugOutput($"{Time()} ResetOpMode, decodeCycle:{decodeCycle}");
            // The canonical trio: queue, then contact, then band session.
            ClearCalls();
            cqPaused = true;
            _cqWhenReady = false;
            if (WsjtxMessage.NegoState != WsjtxMessage.NegoStates.WAIT) HaltTx();
            opMode = OpModes.IDLE;
            bandIdx = null;
            decodesProcessed = false;
            myCall = null;
            myGrid = null;
            EndContact(ContactEndReason.SessionReset);
            ResetBandSession();     //logList/history/etc -- can re-log on new mode, band, or session
            restartQueue = false;
            newDirCq = false;
            UpdateModeVisible();
            UpdateModeSelection();
            UpdateDebug();
            UpdateBandComboBox();
            UpdateDblClkTip();
            AutoFreqChanged(ctrl.freqCheckBox.Checked, true);
            DebugOutput($"{nl}{Time()} ResetOpMode, opMode:{opMode} NegoState:{WsjtxMessage.NegoState} cqPaused:{cqPaused}");
        }

        // The call QUEUE and per-decode-cycle scratch state -- nothing else. (Was
        // ClearCalls(bool clearBandSpecific); the parameter was dead -- every one of the three
        // callers passed true. The band-session half moved to ResetBandSession(), the contact
        // half to EndContact(); all three callers now invoke the trio explicitly.)
        private void ClearCalls()
        {
            callQueue.Clear();
            UpdateMaxTxRepeat();
            callDict.Clear();
            decodeNum = 0;
            // A full clear (band/session reset) is a genuine fresh start -- unlike an ordinary
            // Tx cycle or QSO start/end, which must leave ShowAdvancedQueue's per-side "stay
            // suppressed" latch alone, this should not carry a hold left over from whatever the
            // queue was doing before the reset.
            _evenSideHeld = false;
            _oddSideHeld  = false;
            ShowQueue();
            if (ctrl.advancedCallLayout) ShowAdvancedQueue(null);
            DebugOutput($"{Time()} ClearCalls, decodeNum:{decodeNum}");
            StopDecodeTimers();
        }

        // ── Band-session lifecycle ───────────────────────────────────────────────────────────
        // A "band session" is everything Jimmy learns and records while parked on one band+mode:
        // per-station decode history (allCallDict / timeoutCallDict), who we've already
        // transmitted to / reported (sentCallList / sentReportList), which CQs we've decided are
        // unwanted (unwantedCqList), the per-band grid/location cache (_bandSessionLocationCache),
        // and the session's logged-calls list (logList, drives ShowLogged and the already-logged
        // gate). It ends -- the SAME three occasions a contact ends via ContextReset/SessionReset
        // -- on a confirmed band change, a tier switch, or a full ResetOpMode. NOT on Halt / a
        // completed QSO / an operator abort: those keep the band's history intact.
        private void ResetBandSession()
        {
            // Station Watch / Smart QSO Start (2.0.63): a band change, a mode (tier) switch, and a
            // full ResetOpMode session reset are the three occasions this runs -- all three make a
            // watch's captured context (band/mode/session token) stale, so stop rather than leave
            // a hidden dormant watch (explicit user decision for band/mode; a full session reset
            // is at least as invalidating).
            StopTargetMonitorsForContextChange();
            // Shared target-activity ledger (2026-09-11): same staleness reasoning as the watches
            // above -- a band/mode/session change makes any captured "last announced fact" for
            // every tracked target stale, so it must not silently carry into the new session.
            _targetActivityTrackers.Clear();

            timeoutCallDict.Clear();
            allCallDict.Clear();
            sentCallList.Clear();
            sentReportList.Clear();
            sentReportDb.Clear();
            unwantedCqList.Clear();
            _bandSessionLocationCache.Clear();
            logList.Clear();
            _calledAgainSinceLogged.Clear();
            _cqPeriodOf.Clear();
            _otherPeriodOf.Clear();
            _multiSignalPeriodOf.Clear();
            _loggedReports.Clear();
            ShowLogged();
        }

        internal string Time()
        {
            var dt = DateTime.UtcNow;
            return dt.ToString("HHmmss.fff");
        }

        public void Closing()
        {
            DebugOutput($"{nl}{nl}{DateTime.UtcNow.ToString("yyyy-MM-dd HHmmss")} UTC ###################### Program closing...");
            // Codex Audit 04 finding 1, 2026-08-21: Controller.cs's CloseComm() now calls this
            // method BEFORE disposing nativeEngineClient (previously reversed -- the engine
            // process was already dead by the time HaltTx()'s own HALT_TX reached the dispatcher,
            // so a graceful halt/tune-off/TX-release could never actually land). T6/T7 fix,
            // 2026-08-23: the halt-and-confirm sequence itself is now shared with
            // Controller.ApplyEngineMode()'s own engine-restart path via HaltAndConfirmTxStopped
            // -- see that method's own comment for the bound and for why an Options-triggered
            // restart needed the exact same protection a normal exit already had.
            // Independent audit finding, 2026-08-23: NOT surfaced as an accessible notification
            // here the way ApplyEngineMode's own restart path does on a false result -- the
            // window is already closing at this point, so there is no operator left to hear a
            // screen-reader announcement land. The DebugOutput inside HaltAndConfirmTxStopped
            // itself still records whether this confirmed, for diagnostic-log review after the
            // fact; forced fallback (NativeEngineClient.Dispose() -> Process.Kill(), Controller.
            // CloseComm(), right after this call) remains the safety net either way.
            HaltAndConfirmTxStopped();
            // Codex Audit 03 finding 3, 2026-08-21: stops the SNAPSHOT poll timer (the main
            // source of new Direct-command enqueues, e.g. SetupCq's post-QSO CALL_CQ auto-resume)
            // and permanently closes the write queue -- the shutdown halt just above already
            // purges any pending TX-arm command via its own HALT_TX enqueue (see
            // PurgePendingTxArmCommands_NoLock, WsjtxClient.Direct.cs); this closes the window for
            // every OTHER queued write, and any new one attempted after this point, reaching an
            // engine process that CloseComm() (Controller.cs) is about to kill outright.
            ShutdownDirectCommandQueue();
            ResetOpMode();
            // No ShowStatus() here: the window is closing, there is no operator left to inform,
            // and ResetOpMode() has just parked opMode at IDLE while NegoState is still RECD --
            // rendering that combination repainted the status line back to "Connecting, wait
            // until ready.", which a screen reader would speak as a stray parting announcement
            // on every exit (reported 2026-08-31).
            // UDP transport cleanup, 2026-08-18: heartbeatRecdTimer.Stop() and the udpClient2/
            // CloseAllUdp teardown that used to run here are removed -- both were dead (nothing
            // left ever starts heartbeatRecdTimer or opens udpClient2) even before this pass, and
            // WsjtxProtocolAdapter (CloseAllUdp's own implementation) is deleted entirely now.

            _potaLog.Close();

            // Stage A6: close the persistent classification LogbookDb connection.
            _logbookDb?.Dispose();

            SetLogFileState(false);         //close log file
        }

        public void Dispose()
        {
        }

        //during decoding, check for late signoff (73 or RR73)
        //from a call sign that isn't (or won't be) the call in progress;
        //if reports have been exchanged, log the QSO;
        //logging is done directly via log file, not via WSJT-X
        private void CheckLateLog(string call, EnqueueDecodeMessage msg)
        {
            // Finding 1, 2026-08-28 (read-only audit): "Log early, after RRR" (Options,
            // logEarlyCheckBox / IsLogEarly) went dead when the UDP ProcessTxEnd() was removed
            // 2026-08-18 -- IsLogEarly() has had no callers since. A bare RRR from the worked
            // station means the QSO already meets the minimum definition (both calls + both
            // signal reports + their roger); if the trailing 73 is never exchanged (operator
            // Halt, band change, engine restart, Repeat-limit stop) the contact is otherwise
            // lost -- which matters for contests/awards. So accept a decoded RRR here too, but
            // ONLY when the operator opted in AND IsLogEarly(call) is true -- IsLogEarly's own
            // "new DXCC or higher priority still waits for a real 73/RR73" exception is thereby
            // preserved. 73/RR73 keeps logging unconditionally exactly as before.
            // Stage 10: message-type facts via EffectiveSemantic (Stage-5-proven-equal).
            var clSem = msg.EffectiveSemantic(myCall);
            bool isSignoff = clSem.IsRr73 || clSem.Is73;
            bool isEarlyRoger = !isSignoff && clSem.IsRrr && IsLogEarly(call);
            DebugOutput($"{spacer}CheckLateLog: call:'{call}' callInProg:'{CallPriorityString(callInProg)}' txTimeout:{txTimeout} msg:{msg.Message} Is73orRR73:{isSignoff} isEarlyRoger:{isEarlyRoger} logEarly:{ctrl.logEarlyCheckBox.Checked} logList:{logList.Contains(call)} allCallDict:{allCallDict.ContainsKey(call)} sentReport:{sentReportList.Contains(call)}");
            if (call == null || (!isSignoff && !isEarlyRoger))
            {
                DebugOutput($"{spacer}no late log: msg is null, or not 73/RR73 and not an early-log RRR");
                return;
            }

            if (ContactOnRecord(call))         //this contact already logged (this mode and band, this session)
            {
                DebugOutput($"{spacer}no late log: call is already logged");
                return;
            }

            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList))
            {
                DebugOutput($"{spacer}no late log: no previous call(s) rec'd");
                return;          //no previous call(s) from DX station
            }

            EnqueueDecodeMessage rMsg;
            if ((rMsg = msgList.FindLast(RogerReport)) == null && (rMsg = msgList.FindLast(Report)) == null)
            {
                DebugOutput($"{spacer}no late log: no report rec'd from '{call}'; allCallDict has {msgList.Count} msg(s): {string.Join(", ", msgList.Select(m => $"'{m.Message}'"))}");
                return;        //the DX station never reported a signal
            }

            if (!sentReportList.Contains(call))
            {
                DebugOutput($"{spacer}no late log: no previous report(s) sent");
                return;         //never reported SNR to the DX station
            }

            RequestLog(call, rMsg, msg);              //process a "late" QSO completion
        }

        // Stage 10: these msgList.FindLast(...) predicates over stored decodes (allCallDict)
        // now classify via EffectiveSemantic -- Nexus's parse when the cutover is on, the
        // same WsjtxMessage.* result otherwise. Stage 5 proved every one of these facts
        // identical across the shadow corpus.
        private bool Rogers(EnqueueDecodeMessage msg)
        {
            return msg.EffectiveSemantic(myCall).IsRrr;
        }

        private bool RogerReport(EnqueueDecodeMessage msg)
        {
            return msg.EffectiveSemantic(myCall).IsRReport;
        }

        private bool Report(EnqueueDecodeMessage msg)
        {
            return msg.EffectiveSemantic(myCall).IsReport;
        }

        private bool Reply(EnqueueDecodeMessage msg)
        {
            return string.Equals(msg.EffectiveSemantic(myCall).Kind, "reply", StringComparison.Ordinal);
        }

        private bool Signoff(EnqueueDecodeMessage msg)
        {
            var s = msg.EffectiveSemantic(myCall);
            return s.IsRr73 || s.Is73;
        }

        private bool CQ(EnqueueDecodeMessage msg)
        {
            return msg.EffectiveSemantic(myCall).IsCq;
        }

        // Record a completed QSO directly to Jimmy's own logbook (LogbookDb via
        // AdifRecordBuilder + ImportLiveLoggedQso), fire the configured real-time uploads, add it
        // to logList / the already-worked gate, and play the logged sound -- all with a dedup
        // claim (ClaimLiveLoggedQso) so repeated poll-tick triggers for the same exchange write
        // once. Jimmy owns logging and "worked-before" outright now; the stale note this comment
        // used to carry ("logging done only via WSJT-X ... WSJT-X keeps track of logged-before")
        // predates the Direct-engine cutover -- there is no WSJT-X in the loop.
        // recdMsg is null when logging off a transmitted RRR/73/RR73 rather than a received msg.
        private void RequestLog(string call, EnqueueDecodeMessage reptMsg, EnqueueDecodeMessage recdMsg)
        {
            string qsoDateOff, qsoTimeOff;

            //<call:4>W1AW  <gridsquare:4>EM77 <mode:3>FT8 <rst_sent:3>-10 <rst_rcvd:3>+01 <qso_date:8>20201226 
            //<time_on:6>042215 <qso_date_off:8>20201226 <time_off:6>042300 <band:3>40m <freq:8>7.076439 
            //<station_callsign:4>WM8Q <my_gridsquare:6>DN61OK <eor>

            // 2026-09-26: rst_sent is the report we actually TRANSMITTED (sentReportDb, from the
            // engine's own outgoing message). It used to be the SNR of the station's report
            // message -- right only by coincidence when we answered THEIR CQ; when they answered
            // OURS it logged a later measurement (live: W9MDM sent +19, logged +08). The old value
            // stays only as the fallback when no transmitted report was seen (legacy UDP/replay).
            string rstSent = sentReportDb.TryGetValue(call, out int sentDb)
                ? (sentDb < 0 ? "-" : "+") + Math.Abs(sentDb).ToString("D2")
                : reptMsg.Snr == 0 ? "+00" : (reptMsg.Snr > 0 ? "+" + reptMsg.Snr.ToString("D2") : reptMsg.Snr.ToString("D2"));
            // 2026-09-26 (parser migration): the received report is Nexus's ReportDb (was
            // WsjtxMessage.RstRecd re-parsing the text), formatted exactly as before ("+05", "-08").
            int? rptDb = reptMsg.EffectiveSemantic(myCall).ReportDb;
            string rstRecd = rptDb == null ? null : (rptDb.Value < 0 ? "-" : "+") + Math.Abs(rptDb.Value).ToString("D2");
            // TIME_ON is when the contact BEGAN (operator, 2026-09-30; ADIF and WSJT-X alike) -- it
            // used to be the time of the station's report message, up to a minute or more late.
            DateTime timeOn = QsoStartFor(call, reptMsg);
            string qsoDateOn = timeOn.ToString("yyyyMMdd");
            string qsoTimeOn = timeOn.ToString("HHmmss");
            EnqueueDecodeMessage cqMsg = CqMsg(call);
            bool isPota = cqMsg != null && cqMsg.IsPota();
            var dtNow = DateTime.UtcNow;

            if (recdMsg == null)            //logging because of xmitted RRR, 73, or RR73 (not because of a rec'd msg)
            {
                qsoDateOff = dtNow.ToString("yyyyMMdd");
                qsoTimeOff = dtNow.TimeOfDay.ToString("hhmmss");
            }
            else
            {
                qsoDateOff = recdMsg.RxDate.ToString("yyyyMMdd");
                qsoTimeOff = recdMsg.SinceMidnight.ToString("hhmmss");
            }
            string qsoMode = mode;
            string grid = "";
            EnqueueDecodeMessage gridMsg = ReplyMsg(call);
            if (gridMsg == null) gridMsg = cqMsg;
            if (gridMsg != null)
            {
                // Phase D (2026-09-14): the logbook record's own grid field -- reads the
                // canonical Semantic cached at ingress (Phase B) instead of re-parsing the
                // decode's text.
                string g = gridMsg.EffectiveSemantic(myCall).Grid;
                if (g != null) grid = g;                //CQ does have a grid
            }
            string freq = ((dialFrequency + txOffset) / 1e6).ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
            string band = FreqToBandStr(dialFrequency / 1e6);
            if (band == null) band = "Unknown";

            // Reuses the same shared builder as HandleLiveQsoLogged/HandleLiveAdifLogged (see
            // AdifRecordBuilder.cs) instead of maintaining a separate hand-rolled field list here.
            // name/comment/tx_pwr/exchange are passed empty -- WSJT-X's own QsoLoggedMessage
            // carries those (typed into WSJT-X's own logging dialog); Jimmy's self-initiated log
            // here has no equivalent source for them today. operatorCall now comes from the
            // Station & Operator profile (Nexus contesting foundation, phase 1) instead of always
            // being blank -- defaults to Station Callsign when the operator hasn't set a distinct
            // Operator Callsign, matching the single-operator common case.
            string operatorCall = string.IsNullOrWhiteSpace(ctrl.Station.OperatorCallsign)
                ? myCall
                : ctrl.Station.OperatorCallsign.Trim().ToUpperInvariant();
            // A POTA activator spotted on this band: the park, and the state its park is in --
            // where the station IS, not the licence's mailing address (StationLocation).
            // Their location (operator, 2026-10-04): only what establishes it. The park is the one the
            // operator CHOSE for this station in the Spots window -- never one inferred from spots --
            // and its state only when the park lies in one state and the grid heard does not point
            // elsewhere (then: blank, and a review note). No park chosen: POTA with the park blank,
            // logging never waits; the newest spot is kept only as a suggestion, apart from SIG_INFO.
            // 2026-10-05: no park chosen -- the one park this station was spotted at (same band, last
            // 30 minutes) is logged, marked unconfirmed, with no state from it; spotted at several:
            // none, the candidates kept as a note. The received grid stays the grid either way. The
            // state of a contact without a chosen park is decided with the others (AdifImporter).
            var chosen = ParkChoices.Take(call);
            string parkRef = chosen?.Reference;
            string theirState = null;
            var notes = new List<KeyValuePair<string, string>>();
            if (chosen?.State != null)
            {
                if (!StationLocation.ParkStateFits(chosen.State, grid))
                {
                    string why = $"STATE not set: park {parkRef} is in {chosen.State}, but grid {grid} lies in {string.Join(" or ", StationLocation.GridStateSet(grid).OrderBy(x => x))}";
                    notes.Add(new KeyValuePair<string, string>("APP_JIMMY_LOC_FROM", why));
                    notes.Add(new KeyValuePair<string, string>("APP_JIMMY_REVIEW", why));
                }
                else
                {
                    theirState = chosen.State;
                    notes.Add(new KeyValuePair<string, string>("APP_JIMMY_LOC_FROM", $"STATE {theirState} from park {parkRef}, chosen in the Spots window"));
                }
            }
            else if (chosen == null)
            {
                var spotted = StationLocation.SpotParks(call, band, DateTime.UtcNow);
                string When(OtaSpot s) => DateTimeOffset.FromUnixTimeSeconds(s.SpotTimeUnix.Value).UtcDateTime.ToString("yyyy-MM-dd HH:mm") + "Z";
                // A second contact the same UTC day on this band and mode counts only at another
                // park (POTA's rule): a spot still naming the park already logged today is the
                // activator's old spot, not proof of the new park -- park left blank, noted.
                string onlySpotted = spotted.Count == 1 ? spotted[0].Reference.Trim().ToUpperInvariant() : null;
                bool spotIsWorkedPark = onlySpotted != null && logList.Contains(call)
                    && _potaLog.TryGetValue(call, out var workedToday)
                    && PotaLogTracker.IsRepeat(workedToday, PotaLogTracker.Today, band, mode, onlySpotted);
                if (spotIsWorkedPark)
                {
                    notes.Add(new KeyValuePair<string, string>("APP_JIMMY_PARK_SUGGESTED",
                        $"spotted at {onlySpotted} ({When(spotted[0])}), the park already logged today on this band and mode; not logged"));
                    DebugOutput($"{spacer}[PARK] {call}: only spot is {onlySpotted}, already logged today -- park left blank");
                }
                else if (spotted.Count == 1)
                {
                    parkRef = onlySpotted;
                    notes.Add(new KeyValuePair<string, string>("APP_JIMMY_PARK_FROM", $"SIG_INFO {parkRef} from a POTA spot at {When(spotted[0])}, not confirmed"));
                }
                else if (spotted.Count > 1)
                    notes.Add(new KeyValuePair<string, string>("APP_JIMMY_PARK_SUGGESTED",
                        "spotted at " + string.Join(", ", spotted.Select(s => $"{s.Reference.Trim().ToUpperInvariant()} ({When(s)})")) + "; none logged"));
            }
            bool pota = parkRef != null || isPota;
            if (pota)
                DebugOutput($"{Time()} [PARK] {call} {band}: " + (chosen != null ? $"park {parkRef} (chosen), state {theirState ?? "(decided at logging)"}"
                    : parkRef != null ? $"park {parkRef} (from a spot, unconfirmed)"
                    : "POTA, no park chosen or spotted -- park blank"));
            string adifRecord = AdifRecordBuilder.Build(
                call, band, (long)(dialFrequency + txOffset), mode,
                qsoDateOn, qsoTimeOn, qsoTimeOff, rstSent, rstRecd, grid,
                name: "", comment: "", txPwr: "" /* Nexus stamps TX_PWR: the power measured on the over, or Station power */, operatorCall: operatorCall,
                stationCall: myCall, myGrid: myGrid, qsoDateOff: qsoDateOff,
                state: theirState ?? "", sig: pota ? "POTA" : "", sigInfo: parkRef ?? "", extra: notes);

            // Jimmy has every field needed to record this Jimmy-initiated QSO itself, so it does
            // so directly here rather than depending on any round trip back from the engine.
            // ClaimLiveLoggedQso still dedupes against a QsoLoggedMessage/LoggedAdifMessage
            // confirmation if one arrives too.
            string liveDedupKey = AdifImporter.BuildDedupKey(call, band, mode, qsoDateOn, qsoTimeOn);
            // Codex Audit 02/03: tracks whether THIS path actually owned (and failed) the local
            // logbook write -- stays false if ClaimLiveLoggedQso returned false because the key
            // is already durably COMMITTED (a different trigger, e.g. a confirmed
            // QsoLoggedMessage/LoggedAdifMessage, already logged this QSO; the UI-feedback below
            // still fires normally in that case). Only set true when THIS call was responsible
            // for the write and it failed -- and on failure, the claim is released immediately
            // (ReleaseFailedLiveLoggedQsoClaim) so the next repeated-poll-tick retry can actually
            // retry the write instead of finding it permanently claimed. See ClaimLiveLoggedQso's
            // own comment for the release-blocker regression this closes.
            bool localWriteFailed = false;
            if (ClaimLiveLoggedQso(liveDedupKey))
            {
                var liveFields = new Dictionary<string, string>
                {
                    ["CALL"]             = call,
                    ["BAND"]             = band,
                    ["FREQ"]             = freq,
                    ["MODE"]             = mode,
                    ["QSO_DATE"]         = qsoDateOn,
                    ["TIME_ON"]          = qsoTimeOn,
                    ["TIME_OFF"]         = qsoTimeOff,
                    ["RST_SENT"]         = rstSent,
                    ["RST_RCVD"]         = rstRecd,
                    ["GRIDSQUARE"]       = grid,
                    ["STATION_CALLSIGN"] = myCall,
                    ["MY_GRIDSQUARE"]    = myGrid,
                };
                EnrichWithClubLogGeoData(liveFields, call);
                localWriteFailed = !ImportLiveLoggedQso(call, liveFields, adifRecord, liveDedupKey);
                if (localWriteFailed) ReleaseFailedLiveLoggedQsoClaim(liveDedupKey);
                else MarkLiveLoggedQsoCommitted(liveDedupKey);
            }

            // Codex Audit 02 release blocker, 2026-08-21: a failed local logbook write must be
            // visible to the operator, not just DebugOutput (ImportLiveLoggedQso's own comment) --
            // and must not claim false "logged" success. The over-the-air QSO itself already
            // happened regardless of whether the LOCAL RECORD of it saved (73/RR73 was already
            // exchanged by the time this method runs), so the real-QSO-completion bookkeeping
            // below (call-in-progress tracking, the TX-hold safety counters) still runs either
            // way -- only the pieces that specifically claim "this is now in Jimmy's own logbook"
            // (the logged sound, today's logged-calls list, the status-line "call logged" text,
            // the Still Need cache refresh) are gated on localWriteFailed.
            if (localWriteFailed)
            {
                // Finding 2, 2026-08-28: remember which call needs a retry so DirectApplyStatus's
                // own completion branch keeps callInProg set and re-attempts on the next poll.
                // Audit finding, 2026-08-30: DirectApplyStatus retries via LogQso->this method
                // every ~1s poll, and the ErrorWarning policy has no throttle -- so warn only on
                // the FIRST failure for this call, not on every retry poll. The bounded retry
                // then runs quietly; if it's abandoned, DirectApplyStatus emits one final "still
                // not saved" notice (see _directWriteFailRetries).
                bool firstFailureForThisCall = _liveLogWriteFailedCall != call;
                _liveLogWriteFailedCall = call;
                if (firstFailureForThisCall)
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, $"QSO with {call} NOT saved",
                        "local logbook write failed -- this contact is not yet recorded; check Debug output and available disk space"));
            }
            else
            {
                if (_liveLogWriteFailedCall == call) _liveLogWriteFailedCall = null;   // this call's write landed (or was already committed)
                Sounds.PlaySoundEvent(ctrl.soundEnabled_Logged, ctrl.soundFile_Logged);
                SmartListEmptiedByLog(call);   // Smart Mode's last station worked: "list empty" sound
            }
            // Removed 2026-08-10: this used to also Notify.Publish(QsoCompletedEvent(...))
            // here ("Logged QSO with {call}"), as a standalone announcement independent of
            // ShowStatus()'s own status line. loggedCall (set just below) is read by
            // ShowStatus() (WsjtxClient.Display.cs) to weave "{call} logged" directly into
            // the SAME sentence as the rest of the QSO status -- confirmed live, 2026-08-10,
            // that having both meant this standalone announcement could land on top of /cut
            // off the status line's own real-time "received RR73" text for the same QSO.
            // Codex Audit 03 finding, 2026-08-21: gated on !localWriteFailed alongside the other
            // "this QSO is now on record" pieces below -- a POTA/SOTA hunter log entry existing
            // for a contact SQLite never actually stored would itself be a false-success signal
            // (the same class of problem this whole block exists to prevent), not a separate
            // over-the-air-event exception like the TX-hold counters below.
            if (pota && !localWriteFailed) _potaLog.Add(call, DateTime.UtcNow, band, mode, parkRef);      // UTC: the POTA day; the park when known
            consecCqCount = 0;
            consecTimeoutCount = 0;
            consecTxCount = 0;
            DebugOutput($"{spacer}QSO logged: call'{call}' consecCqCount:0 consecTimeoutCount:0 consecTxCount:0");
            UpdateCallInProg();
            if (!localWriteFailed)
            {
                if (!logList.Contains(call)) logList.Add(call);
                _calledAgainSinceLogged.Remove(call);   // this contact is the one on record now
                // rstRecd can be null (RstRecd() found no report/roger-report to parse) -- never
                // invented, stored/offered as "" per the field's own contract.
                _loggedReports[call] = (rstSent ?? "", rstRecd ?? "");   // presentation only -- see field comment
                PreparedSpotLogged(call);   // a station prepared from a spot is done with once it is logged
                _bandSessionLocationCache.TryGetValue(call, out ClassifiedCall loggedLoc);
                _sessionLogged.Add(new LoggedEntry
                {
                    Call = call, Band = CurrentBandStr ?? "", Mode = mode ?? "", Sent = rstSent ?? "", Received = rstRecd ?? "",
                    Country = Country(call) ?? "", Park = parkRef ?? "", TimeUtc = DateTime.UtcNow, Grid = grid ?? "",
                    FreqMhz = (dialFrequency + txOffset) / 1e6,
                    DistKm = loggedLoc?.Distance ?? -1, Azimuth = loggedLoc?.Azimuth ?? -1,
                    Name = LoggedNameOf(call),
                });
                ShowLogged();
                loggedCall = call;
                loggedSentReport = rstSent ?? "";
                loggedReceivedReport = rstRecd ?? "";
            }
            lCall = call;
            CancelDiscardCall();
            // Without this, an award's "still needed" tag (e.g. a state for WAS) stays stale
            // for the rest of the session on this band -- nothing else refreshes it after a
            // logged QSO, only a band change or restart. A stale "still needed" tag also lets
            // the already-worked exception (meant for repeatable special events like 13
            // Colonies) keep re-admitting this same, already-logged call into the queue.
            // Skipped on a failed write -- nothing actually changed for this call to refresh.
            if (!localWriteFailed) ctrl.RefreshStillNeedCache();
            UpdateDebug();
        }

        internal void RemoveAllCall(string call)
        {
            if (call == null) return;
            if (allCallDict.Remove(call)) DebugOutput($"{spacer}removed '{call}' from allCallDict");
            if (sentReportList.Remove(call)) DebugOutput($"{spacer}removed '{call}' from sentReportList");
            sentReportDb.Remove(call);
            if (sentCallList.Remove(call)) DebugOutput($"{spacer}removed '{call}' from sentCallList");
        }

        public bool AnalysisNeeded => ctrl.freqCheckBox.Checked && !analysisCompleted;

        public void StartSlotAnalysis(bool pendingCq = false)
        {
            DebugOutput($"{Time()} [BAND-AUDIT] StartSlotAnalysis: bandIdx:{bandIdx} pendingCq:{pendingCq}");
            ClearAudioOffsets();
            pendingCqAfterAnalysis = pendingCq;
            _manualAnalysisRequested = true;
            _slotAnalysisOrigin = ctrl.ActiveHotkeyOrigin;
            StatusView.ShowMessage(Wording.Get("Msg.AnalyzingSlot"), false);

            // 2.0.58: the watchdog now runs for a STANDALONE Alt+Z analysis too, not only a
            // pending-CQ one. Without it, an explicit Alt+Z on a quiet band (one period with no
            // decodes, stalled slot progression, or simply too little data) waited forever with
            // no further feedback -- "Analyzing transmit slot..." and nothing more. It now always
            // reaches a terminal result: complete, partial, or "not enough decodes". A standalone
            // timeout NEVER starts CQ; only the pending-CQ path continues into CQ (preserved
            // below in SlotAnalysisWatchdog_Tick).
            _slotAnalysisElapsedSeconds = 0;
            if (_slotAnalysisWatchdog == null)
            {
                _slotAnalysisWatchdog = new System.Windows.Forms.Timer { Interval = SlotAnalysisStatusIntervalSeconds * 1000 };
                _slotAnalysisWatchdog.Tick += SlotAnalysisWatchdog_Tick;
            }
            _slotAnalysisWatchdog.Start();
        }

        // Fires every SlotAnalysisStatusIntervalSeconds while an analysis is in progress. Gives
        // periodic "still working" feedback instead of silence, and forces a terminal outcome
        // once SlotAnalysisTimeoutSeconds have passed with no completion -- e.g. a quiet band
        // that never produces a decode in one of the two periods. A pending-CQ analysis then
        // continues into CQ (unchanged behavior); a standalone Alt+Z analysis just reports the
        // incomplete result and stops -- it must never start CQ.
        private void SlotAnalysisWatchdog_Tick(object sender, EventArgs e)
        {
            // Already resolved: CalcBestOffset flips analysisCompleted + clears both request
            // flags and stops this timer on real completion, and ClearAudioOffsets (band change,
            // new analysis request) clears them too. This guard covers any other stale path.
            bool analysisInProgress = _manualAnalysisRequested || pendingCqAfterAnalysis;
            if (!analysisInProgress || analysisCompleted)
            {
                _slotAnalysisWatchdog.Stop();
                return;
            }

            _slotAnalysisElapsedSeconds += SlotAnalysisStatusIntervalSeconds;
            if (_slotAnalysisElapsedSeconds >= SlotAnalysisTimeoutSeconds)
            {
                _slotAnalysisWatchdog.Stop();
                bool wasPendingCq = pendingCqAfterAnalysis;
                var result = RecordSlotAnalysisFromCurrentOffsets(
                    evenOffset > 0 && oddOffset > 0 ? SlotAnalysisState.Complete
                    : (evenOffset > 0 || oddOffset > 0 ? SlotAnalysisState.Partial : SlotAnalysisState.Unavailable));
                pendingCqAfterAnalysis = false;
                _manualAnalysisRequested = false;
                if (wasPendingCq)
                {
                    ctrl.WithHotkeyOrigin(_slotAnalysisOrigin, () => StatusView.ShowMessage(Wording.Fill("Msg.SlotStartingAnyway", ("Result", result.Describe())), false));
                    ctrl.cqModeButton_Click(null, null);
                }
                else
                {
                    // Standalone Alt+Z: terminal result, no CQ.
                    ctrl.WithHotkeyOrigin(_slotAnalysisOrigin, () => StatusView.ShowMessage(result.Describe(), false));
                }
            }
            else
            {
                StatusView.ShowMessage(Wording.Fill("Msg.StillAnalyzingSlot", ("Seconds", _slotAnalysisElapsedSeconds.ToString())), false);
            }
        }

        // Snapshots the current even/odd offsets into _lastSlotAnalysis with the given state,
        // stamped with the band/mode/time it was taken for. Returned so the caller can also
        // speak result.Describe().
        private SlotAnalysisResult RecordSlotAnalysisFromCurrentOffsets(SlotAnalysisState state)
        {
            _lastSlotAnalysis = new SlotAnalysisResult
            {
                State = state,
                EvenOffsetHz = evenOffset > 0 ? evenOffset : 0,
                OddOffsetHz = oddOffset > 0 ? oddOffset : 0,
                TimeUtc = DateTime.UtcNow,
                Band = CurrentBandStr,
                Mode = mode,
            };
            DebugOutput($"{Time()} [BAND-AUDIT] slot analysis result: {state} even:{evenOffset} odd:{oddOffset} band:{CurrentBandStr} mode:{mode}");
            return _lastSlotAnalysis;
        }

        // "Report latest transmit-slot analysis" command (2.0.58) -- reads back the most recent
        // result WITHOUT re-running analysis. Says so plainly if nothing usable has been done.
        public void ReportLatestSlotAnalysis()
        {
            StatusView.ShowMessage(
                _lastSlotAnalysis == null
                    ? Wording.Get("Msg.SlotAnalysisNone")
                    : _lastSlotAnalysis.Describe(),
                false);
        }

        internal SlotAnalysisResult TestLastSlotAnalysis => _lastSlotAnalysis;
        internal void TestSetSlotAnalysisElapsedSeconds(int s) => _slotAnalysisElapsedSeconds = s;
        internal void TestSlotAnalysisWatchdogTick() => SlotAnalysisWatchdog_Tick(null, null);
        internal bool TestManualAnalysisRequested => _manualAnalysisRequested;

        public bool ToggleTxFirst()
        {
            HaltTuning();
            HaltTx();           // stop current TX before switching period so the engine honors the new setting
            bool willBeTxFirst = !txFirst;
            DebugOutput($"{Time()} ToggleTxFirst, newFreq:{0} newTxFirst:{willBeTxFirst}");
            SetBandTxFirst(0, willBeTxFirst, "ToggleTxFirst");
            // TX First/RX First fix, 2026-08-24: arms the SAME one-shot announcement flag
            // ShowStatus() (WsjtxClient.Display.cs) already reads for the Advanced-UI-only
            // "TX1 selected,"/"TX2 selected," prefix -- never set anywhere before this fix, so
            // that announcement could never fire even once `txFirst` itself is correctly toggled.
            // UpdateCallListAccessibleName(force: true) mirrors that same "operator-triggered,
            // don't wait for the next poll tick" immediacy for the RX1/RX2 call-list labels
            // (Controller.cs's own Alt+P handler already forces this the same way for its own
            // hotkey-driven change).
            newTxFirst = true;
            UpdateCallListAccessibleName(force: true);
            // TX First/RX First fix, 2026-08-24: SetBandTxFirst (WsjtxClient.Protocol.cs) now
            // writes `txFirst` synchronously right above -- there is no WSJT-X confirmation round
            // trip to wait for under Direct-engine mode (see that method's own comment on why the
            // old "immediate status before WSJT-X confirms" design no longer applies). Describe
            // the state actually just applied (willBeTxFirst) rather than re-deriving it from
            // `txFirst`, which by this point already holds the new value.
            string newSide = willBeTxFirst ? "first" : "second";
            ctrl.statusText.ForeColor = Color.Black;
            ctrl.statusText.BackColor = Color.Yellow;
            // 2026-09-11 (notification-joining fix, inventory finding): this used to carry its
            // OWN third independent copy of the foreground-check-and-SendKeys logic, with no
            // [ANNOUNCE] diagnostic logging and no Notification History recording. Routed through
            // StatusView.CoordinatedSpeak, the one shared nudge primitive every other spoken
            // status update funnels through -- see Controller.ShowMsg's own comment.
            StatusView.CoordinatedSpeak($"Tx {newSide} selected, halted");
            return true;
        }


        // Alt+N: Walk Call Filter order (outer), then rank order within each category (inner).
        // The first category in callingEnabled that has a queued call wins; within that category,
        // the highest-ranked call (lowest callQueue index) is selected.
        // POTA/SOTA/MANUAL_SEL are treated as WANTED_CQ for filter matching.
        // Ordinary CQ (DEFAULT) is selectable when it is checked in Call Filters.
        public void NextBestPriorityCall()
        {
            NextBestPriorityCallFiltered(_ => true);
        }

        // Alt+N when TX1 list is focused: same category-first ordering, limited to calls
        // visible in the TX1 snapshot.
        public void NextBestPriorityCallFromTx1()
        {
            var snap = new HashSet<string>(_tx1SnapshotCalls, StringComparer.OrdinalIgnoreCase);
            NextBestPriorityCallFiltered(call => snap.Contains(call));
        }

        // Alt+N when TX2 list is focused: same category-first ordering, limited to calls
        // visible in the TX2 snapshot.
        public void NextBestPriorityCallFromTx2()
        {
            var snap = new HashSet<string>(_tx2SnapshotCalls, StringComparer.OrdinalIgnoreCase);
            NextBestPriorityCallFiltered(call => snap.Contains(call));
        }

        // Alt+N when Raw Decodes list is focused: same category-first ordering, limited to calls
        // that pass the current raw-decode filter.
        public void NextBestPriorityCallFromRaw()
        {
            var rawCallSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in _rawDecodeHistory)
            {
                if (!PassesRawDecodeFilter(d)) continue;
                // Stage 12 audit (2026-09-14): operational -- must match the SAME identity
                // convention callQueue/callDict's keys use (the semantic-derived one), or a
                // raw decode's rank entry silently never matches here.
                string deCall = d.EffectiveSemantic(myCall).From;
                if (!string.IsNullOrEmpty(deCall)) rawCallSet.Add(deCall);
            }
            NextBestPriorityCallFiltered(call => rawCallSet.Contains(call));
        }

        // Shared implementation for all Alt+N variants.
        // Outer loop: Call Filter order (callingEnabled list).
        // Inner loop: callQueue rank order — highest-ranked call in the winning category is selected.
        // inView: returns true if the call should be considered (used to restrict to a visible list).
        private void NextBestPriorityCallFiltered(Func<string, bool> inView)
        {
            var arr = callQueue.ToArray();
            foreach (CallCategory filterCat in Ranker.callingEnabled)
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    if (!inView(arr[i])) continue;
                    EnqueueDecodeMessage dmsg;
                    if (!callDict.TryGetValue(arr[i], out dmsg)) continue;
                    // Map POTA/SOTA/MANUAL_SEL to WANTED_CQ for filter-category matching.
                    CallCategory effCat = Ranker.FilterCategory(dmsg.Category);
                    // A POTA-marked station the operator's order puts POTA-first is picked as POTA.
                    if (dmsg.PotaMark && Ranker.PotaOutranks(dmsg.Category)) effCat = CallCategory.WANTED_CQ;
                    if (effCat == CallCategory.POTA || effCat == CallCategory.SOTA || effCat == CallCategory.MANUAL_SEL)
                        effCat = CallCategory.WANTED_CQ;
                    if (effCat != filterCat) continue;
                    NextCall(false, i);
                    return;
                }
            }
            ctrl.statusText.Text = "No priority calls available";
        }

        // Resolves the queue index to actually dispatch to. When expectedCall was
        // captured at selection time, re-locates that call's *current* position via
        // lookupCurrentIndex rather than trusting rawIdx -- the queue reorders on
        // essentially every decode cycle, so by the time dialogTimer2_Tick fires
        // ~20ms later, the operator's selected call has very likely moved, not
        // vanished. Only a lookup failure (-1) means the call actually left the
        // queue and dispatch must be aborted; a mere reorder must still work it.
        // Without an identity (legacy callers), rawIdx is used as-is.
        public static int ResolveDispatchIndex(string expectedCall, int rawIdx, Func<string, int> lookupCurrentIndex)
        {
            return expectedCall == null ? rawIdx : lookupCurrentIndex(expectedCall);
        }

        // Advanced (TX1/TX2) layout only: point txFirst at the period this decode's reply
        // belongs in (IsCorrectTimePeriodForMode's own res = evenCall != txFirst), so the
        // panel that just became the real TX side is labelled "TX", not "RX". Guarded and
        // idempotent -- safe to call from every point a reply is committed (plain-Enter
        // NextCall, a Smart QSO Start capture, the eventual Smart Start / Work-Now dispatch
        // in ReplyTo). No-op in the simple one-list layout.
        private void SyncAdvancedLayoutTxFirst(EnqueueDecodeMessage dmsg, string reason)
        {
            if (!ctrl.advancedCallLayout || dmsg == null) return;
            bool desiredTxFirst = !IsEvenCall(dmsg);
            if (desiredTxFirst == txFirst) return;
            SetBandTxFirst(0, desiredTxFirst, reason);
            UpdateCallListAccessibleName(force: true);
        }

        public void NextCall(bool confirm, int idx, bool operatorSelected = false, string expectedCall = null)
        {
            HaltTuning();
            DebugOutput($"{Time()} NextCall {idx} operatorSelected:{operatorSelected} expectedCall:{expectedCall ?? "(none)"}");
            dialogTimer2.Tag = $"{confirm} {idx} {operatorSelected} {expectedCall ?? ""}";
            dialogTimer2.Start();
        }

        private void dialogTimer2_Tick(object sender, EventArgs e)
        {
            dialogTimer2.Stop();
            //if (cqPaused) return;
            var a = ((string)dialogTimer2.Tag).Split(' ');
            bool confirm = a[0] == "True";
            int idx = Convert.ToInt32(a[1]);
            bool operatorSelected = a.Length > 2 && a[2] == "True";
            string expectedCall = a.Length > 3 && a[3].Length > 0 ? a[3] : null;

            idx = ResolveDispatchIndex(expectedCall, idx, FindCallIndexInQueue);

            DebugOutput($"{Time()} dialogTimer2_Tick, idx:{idx} expectedCall:{expectedCall ?? "(none)"}");

            // Never substitute another call for the one the operator selected: bail out
            // rather than guessing (see ResolveDispatchIndex above). A quiet status-text
            // update (no sound, no forced screen-reader announcement) tells the operator
            // why nothing happened instead of leaving Enter/Space looking like a no-op.
            if (idx < 0)
            {
                DebugOutput($"{spacer}NextCall aborted: selected call no longer in queue");
                StatusView.ShowMessage(expectedCall != null ? Wording.Fill("Msg.NoLongerAvailable", ("Call", SC(expectedCall))) : Wording.Get("Msg.NoCallSelected"), false);
                return;
            }

            if (callQueue.Count > 0)
            {
                if (idx >= callQueue.Count) return;
                DebugOutput($"{_callQueueStore.CallQueueString()}");
                EnqueueDecodeMessage dmsg = new EnqueueDecodeMessage();
                string call = _callQueueStore.PeekCall(idx, out dmsg);

                if (!confirm || Confirm($"Reply to {call}?") == DialogResult.Yes)
                {
                    if (!callQueue.Contains(call)) return;          //call has already been removed or processed

                    // Smart QSO Start (2.0.63): an operator's own Enter press ("operatorSelected"
                    // -- never an internal auto-dispatch) is captured instead of replied to
                    // immediately when the setting is on. Nothing below this (TX-period halting,
                    // discard timers, ShowStatus) applies to a pure capture. The call leaves the
                    // list (2026-10-02) -- Smart Mode replies later from its own saved decode
                    // (RequestTargetMonitorStart -> ReplyTo), never from the list.
                    // Calling CQ (operator, 2026-12-12): a pick during a QSO waits in Smart Mode
                    // instead of replacing that QSO, when that option is ticked.
                    if (operatorSelected && TryQueueCqPick(call, dmsg))
                        return;
                    if (operatorSelected && ctrl.smartQsoStartEnabled && TryCaptureSmartStart(call, dmsg))
                        return;

                    DateTime dtNow = DateTime.Now;
                    bool evenCall = IsEvenCall(dmsg);
                    bool evenPeriod = IsEvenPeriod((dtNow.Minute * 60) + dtNow.Second);       //listen mode can xmit on either period depending on current time

                    // Advanced UI shows both TX1/TX2 (RX1/RX2) panels at once and lets the
                    // operator reply to a call from either one regardless of the current
                    // txFirst setting (see IsCorrectTimePeriodForMode's own comment: advanced
                    // mode accepts both periods into the queue). Without this, committing to
                    // reply to a call never updated txFirst, so the panel that had just become
                    // the real TX side kept displaying "RX" (and vice versa) for the rest of
                    // the QSO -- txFirst only ever moved via the manual Toggle Transmit Period
                    // hotkey. Sync it here, to whichever period this specific reply actually
                    // needs (IsCorrectTimePeriodForMode's own res = evenCall != txFirst), right
                    // before the reply is dispatched below, so the labels reflect reality. A
                    // Smart QSO Start capture does the same flip itself, from TryCaptureSmartStart
                    // above, since it returns before ever reaching this point (2.0.71).
                    SyncAdvancedLayoutTxFirst(dmsg, "NextCall (advanced UI reply)");

                    if (txMode == TxModes.LISTEN)
                    {
                        if (transmitting && evenCall == evenPeriod)     //reply is in same time period from msg
                        {
                            HaltTx();
                        }

                        DebugOutput($"{spacer}value:{ctrl.timeoutNumUpDown.Value}");
                        if (ctrl.timeoutNumUpDown.Value <= maxCheckTxRepeat)
                        {
                            DebugOutput($"{spacer}call:{call} evenCall:{evenCall}");
                            if (!ctrl.advancedCallLayout)
                                CheckCallQueuePeriod(!evenCall);        //remove queued calls from wrong time period
                            // Re-find call: period removal may have removed lower-indexed entries,
                            // shifting this call's position — the pre-removal idx is now stale.
                            idx = FindCallIndexInQueue(call);
                            if (idx < 0) return;                            //call was also removed
                        }
                    }

                    if (txMode == TxModes.CALL_CQ && !cqPaused && transmitting)
                    {
                        HaltTx();
                    }

                    xmitCycleCount = 0;
                    timedOutCall = null;
                    txTimeout = false;
                    newSelection = true;
                    EnqueueDecodeMessage prevReplyDecode = replyDecode;

                    if (operatorSelected) _manualCallInProg = true;
                    DebugOutput($"{spacer}reply to {call}, txTimeout:{txTimeout} operatorSelected:{operatorSelected} _manualCallInProg:{_manualCallInProg}");
                    ReplyTo(idx);
                    StartDiscardCall(call);
                    if (!transmitting)                  //if transmtting,
                    {
                        if (evenCall == evenPeriod)
                        {
                            //txEnableChanged = true;
                            ShowStatus();
                        }
                        else
                        {
                            StartStatusTimer();            //will actually be transmitting
                        }
                    }
                    // else branch (lastStatusTxMsg reset) removed 2026-08-18: lastStatusTxMsg
                    // was only ever read by the now-deleted classic UDP dispatcher's own
                    // "txMsg changed" detection -- nothing reads it anymore.

                    DisableAutoFreqPause();
                    ClearCallTimeout(call);

                    UpdateDebug();
                    if (!confirm) StatusView.ShowMessage(Wording.Fill(cqPaused ? "Msg.ReplyingNext" : "Msg.Replying", ("Call", SC(call))), ctrl.soundEnabled_CallAdded);
                    return;
                }
                return;
            }
        }

        public void EditCallQueue(int idx)
        {
            if (idx < 0) return;
            DebugOutput($"{Time()} EditCallQueue {idx}");
            dialogTimer3.Tag = idx;
            dialogTimer3.Start();
        }

        private void dialogTimer3_Tick(object sender, EventArgs e)
        {
            dialogTimer3.Stop();
            int idx = (int)dialogTimer3.Tag;
            if (idx > callQueue.Count - 1) return;
            var callArray = callQueue.ToArray();
            string call = callArray[idx];

            if (callQueue.Contains(call))
            {
                DebugOutput($"{Time()} dialogTimer3_Tick");
                _callQueueStore.RemoveCall(call);
                ShowStatus();
                DebugOutputStatus();
                UpdateDebug();
            }
        }

        //must be actual DX (relative to current continent) to match "DX"
        private bool IsDirectedAlert(string dirTo, bool isDx)
        {
            if (dirTo == null) return false;

            string[] a = ctrl.ReplyDirCqEntries();
            foreach (string elem in a)
            {
                if (elem == dirTo && (elem != "DX" || isDx)) return true;
            }
            return false;
        }

        //return true if received a R-XX or R+XX from the specified call
        private bool RecdRogerReport(string call)
        {
            if (call == null) return false;
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return false;          //no previous call(s) from DX station
            //DebugOutput($"{spacer}recd previous call(s)");
            return msgList.FindLast(RogerReport) != null;        //the DX station never sent R-XX or R+XX
        }

        //return true if received a -XX or +XX from the specified call
        private bool RecdReport(string call)
        {
            if (call == null) return false;
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return false;          //no previous call(s) from DX station
            //DebugOutput($"{spacer}recd previous call(s)");
            return msgList.FindLast(Report) != null;        //the DX station never sent -XX or +XX
        }

        //return true if received a grid from specified call
        private bool RecdReply(string call)
        {
            if (call == null) return false;
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return false;          //no previous call(s) from DX station
            //DebugOutput($"{spacer}recd previous call(s)");
            return msgList.FindLast(Reply) != null;        //the DX station never sent grid
        }

        private bool RecdSignoff(string call)
        {
            if (call == null) return false;
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return false;          //no previous call(s) from DX station
            //DebugOutput($"{spacer}recd previous call(s)");
            return msgList.FindLast(Signoff) != null;        //the DX station never sent 73 or RR73
        }

        private EnqueueDecodeMessage ReplyMsg(string call)
        {
            if (call == null) return null;
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return null;          //no previous call(s) from DX station
            //DebugOutput($"{spacer}recd previous call(s)");
            return msgList.FindLast(Reply);
        }

        internal EnqueueDecodeMessage CqMsg(string call)
        {
            if (call == null) return null;
            List<EnqueueDecodeMessage> msgList;
            if (!allCallDict.TryGetValue(call, out msgList)) return null;          //no previous call(s) from DX station
            //DebugOutput($"{spacer}recd previous call(s)");
            return msgList.FindLast(CQ);
        }

        private bool RecdAnyMsg(string call)
        {
            if (call == null) return false;
            return RecdReply(call) || RecdReport(call) || RecdRogerReport(call);
        }

        private bool SentAnyMsg(string call)
        {
            if (call == null) return false;
            return sentCallList.Contains(call);
        }

        //add CQ (for grid info), 
        //or report (only those to myCall), or rogerReport (only those to myCall)
        //keep only one CQ and reply for a call, but update grid/dist/az info if necessary
        private void AddAllCallDict(string call, EnqueueDecodeMessage emsg)
        {
            // Stage 12 audit (2026-09-14): operational -- gates whether this decode is recorded
            // at all, and whether a CQ is deduped against an existing one. Sourced from
            // EffectiveSemantic (was emsg.IsCallTo(myCall) / emsg.IsCQ()).
            var addAllSem = emsg.EffectiveSemantic(myCall);
            if ((!addAllSem.AddressedToMe && !addAllSem.IsCq)) return;
            //  is CQ          already added a CQ from call
            if (addAllSem.IsCq && CqMsg(call) != null) return;         //don't duplicate CQs

            List<EnqueueDecodeMessage> vlist;
            //create new List for call if nothing entered yet into the Dictionary
            if (!allCallDict.TryGetValue(call, out vlist)) allCallDict.Add(call, vlist = new List<EnqueueDecodeMessage>());
            vlist.Add(emsg);        //messages from call are in order rec'd, will be duplicate msg types
            DebugOutput($"{Time()} AddAllCallDict, call:{call} msg.Message:{emsg.Message}");
        }

        // When the station was handed to the contact -- Jimmy began working it (SetCallInProg):
        // the contact's start (operator, 2026-09-30), as WSJT-X logs it.
        private DateTime? _qsoStartUtc;
        private string _qsoStartCall;

        private static DateTime DecodeUtc(EnqueueDecodeMessage m) =>
            DateTime.SpecifyKind(m.RxDate.Date + m.SinceMidnight, DateTimeKind.Utc);

        // The contact's start: when it was handed to the contact, never later than the station's
        // report; the report's own time when no start belongs to this contact (a late log after
        // the contact moved on), as before.
        internal DateTime QsoStartFor(string call, EnqueueDecodeMessage reptMsg)
        {
            DateTime report = DecodeUtc(reptMsg);
            if (_qsoStartUtc.HasValue && string.Equals(_qsoStartCall, call, StringComparison.OrdinalIgnoreCase)
                && _qsoStartUtc.Value < report)
                return _qsoStartUtc.Value;
            return report;
        }

        internal void TestSetQsoStart(string call, DateTime utc) { _qsoStartCall = call; _qsoStartUtc = utc; }

        // A decode's own capture time when it carries one (Direct decodes do), else now.
        private static DateTime DecodeUtcOf(EnqueueDecodeMessage d) =>
            d != null && d.RxDate > new DateTime(2000, 1, 1) ? d.RxDate.Add(d.SinceMidnight) : DateTime.UtcNow;

        private void SetCallInProg(string call)
        {
            if (call != callInProg)
            {
                _qsoStartCall = call;
                _qsoStartUtc = call != null ? DateTime.UtcNow : (DateTime?)null;
            }
            DebugOutput($"{spacer}SetCallInProg: callInProg:'{CallPriorityString(call)}' (was '{CallPriorityString(callInProg)}')");

            if (call != null) lCall = null;     //last logged call is not relevant now

            // A new contact begins -> the previous QSO's "Finishing" RR73 tail is over, whatever
            // the engine still thinks (Nexus starts a fresh Station on the new call).
            if (call != null) { _finishingCall = null; _finishingTailExemptedOvers = 0; }

            // Smart Start hand-off origin marker (see WsjtxClient.StationWatch.cs): valid only
            // while callInProg IS that exact call. Any move off it -- contact ended (call == null),
            // operator picked another call, band change -- means a later YieldActiveContactToOtherQso
            // must NOT resume Smart Start. A successful completion and a manual Escape/Alt+H both
            // route through here, so this is the single clear point (point 5 / point 6). The
            // yield-resume path itself captures its decision BEFORE calling CancelQso, so clearing
            // here does not defeat it.
            if (!string.Equals(call, _smartStartHandoffCall, StringComparison.OrdinalIgnoreCase))
            {
                _smartStartHandoffCall = null;
                _smartStartHandoffCallCount = 0;
            }

            if (call == null) { CancelDiscardCall(); _manualCallInProg = false; }

            // Finding 2, 2026-08-28: a pending failed-write retry only makes sense while that
            // same call is still in progress -- once we move on (operator picked another call,
            // Halt cleared it, band change), drop it so it can't wedge a later completion.
            if (_liveLogWriteFailedCall != null && _liveLogWriteFailedCall != call) _liveLogWriteFailedCall = null;

            // KF4CCG race, 2026-08-29 / write-fail bound, 2026-08-30: the two Is73orRR73
            // "hold callInProg until it's on record" retry counters (WsjtxClient.Direct.cs) are
            // scoped to one contact -- any callInProg transition starts the next one fresh.
            if (call != callInProg) { _directRr73LogRetries = 0; _directWriteFailRetries = 0; }

            // Rx/Tx frequency control: a manual Tx-frequency override is scoped to one
            // CQ/QSO. Any callInProg transition -- new contact, contact ended, band change
            // (all route through here) -- ends that scope so the next CQ/reply gets the
            // automatic "Best free frequency" treatment again.
            if (call != callInProg) _manualFreqThisQso = false;

            // "Working X" (QsoStarted) one-shot scope -- same transition rule as
            // _manualFreqThisQso above, so a genuinely new contact gets its own single
            // announcement again.
            if (call != callInProg) _qsoStartedAnnouncedForCall = false;

            callInProg = call;
            otherPartyForCallInProg = null;
            otherPartyStage = null;
            otherPartyForCallInProgUtc = default;
            _callInProgHeardUtc = default;
            otherPartyActivitySpeakable = false;
            otherPartyActivityRepeat = false;
            // A call started by answering the station's CQ: that CQ is the current fact.
            callInProgCqUtc = default;
            if (call != null && replyDecode != null)
            {
                var rs = replyDecode.EffectiveSemantic(myCall);
                if (rs.IsCq && string.Equals(rs.From, call, StringComparison.OrdinalIgnoreCase))
                    callInProgCqUtc = DecodeUtcOf(replyDecode);
            }
            _otherPartyOverStrikes = 0;
            _otherPartyOverStrikeLastSlot = null;
            // Item 1: the coordinator's AfterQso timing hook -- callInProg is the active-QSO
            // signal. Idempotent: the coordinator only acts on a genuine active -> inactive edge.
            // endedByLog: the QSO just logged (loggedCall is set before callInProg clears) -- the
            // logged line that follows replaces any held "received ..." line (2026-10-05).
            Notify?.OnQsoActiveChanged(call != null, endedByLog: call == null && loggedCall != null);
            UpdateDblClkTip();
            UpdateCallInProg();
        }

        public void EnableTx()
        {
            try
            {
                // UDP transport cleanup, 2026-08-18: the classic UDP path's own EnableTxMessage
                // send (gated on udpClient2 being open) is removed -- Direct is the only transport
                // left, in production and in test mode alike, so _directConnected is always true
                // by the time this is reachable. The "not connected yet" guard stays (a hotkey or
                // queue-reply action could still fire in the brief window before the first
                // ConnectDirectEngine call completes, or after a disconnect) -- same shape as
                // HaltTx's own guard below.
                if (_directConnected)
                {
                    DirectSetTxEnabled(true);
                    DebugOutput($"{Time()} EnableTx (direct)");
                }
                else
                {
                    DebugOutput($"{Time()} EnableTx skipped, not connected");
                    return;
                }

                txEnabled = true;
                wsjtxTxEnableButton = true;
                UpdateDblClkTip();
                DebugOutput($"{spacer}txEnabled:{txEnabled}");
            }
            catch
            {
                DebugOutput($"{Time()} 'EnableTx' failed, txEnabled:{txEnabled}");        //only happens during closing
            }

            UpdateDebug();
        }

        private void DisableTx(bool buttonState)
        {
            DebugOutput($"{Time()} DisableTx, txEnabled:{txEnabled}");
            StopDecodeTimers();

            try
            {
                // Same UDP transport cleanup as EnableTx() above.
                if (_directConnected)
                {
                    DirectSetTxEnabled(false);
                    DebugOutput($"{Time()} DisableTx (direct)");
                }
                else
                {
                    DebugOutput($"{Time()} DisableTx skipped, not connected");
                    return;
                }

                txEnabled = false;
                wsjtxTxEnableButton = buttonState;
                UpdateDblClkTip();
                DebugOutput($"{spacer}txEnabled:{txEnabled}");
                // Smart QSO Start (2.0.63): must not transmit later from stale readiness once TX
                // is disabled.
                NotifyTargetMonitorsNonActionable();
            }
            catch
            {
                DebugOutput($"{Time()} 'DisableTx' failed, txEnabled:{txEnabled}");        //only happens during closing
            }

            UpdateDebug();
        }

        public void HaltTuning()
        {
            if (tuning) HaltTx();
        }

        public void HaltTx()
        {
            StopAntennaTunerForHalt();
            StopDecodeTimers();
            tuning = false;
            // Direct-mode runaway-Tx backstop interaction, 2026-08-28 (tester report): an
            // explicit operator Halt (Escape / Alt+H both route through here) is itself the
            // intervention, so the transmitting-ended edge it produces one poll later must not
            // be counted as an orphaned "runaway" over. Reset the counter on every deliberate
            // halt -- the genuine unattended two-over runaway never involves a Halt in between
            // its two edges, so its protection (DirectApplyStatus) is unaffected. Harmless when
            // not connected / not in Direct mode.
            _directOrphanTxOvers = 0;
            // An explicit Halt during a "Finishing" RR73 tail ends it -- the operator (or a
            // safety halt) has stopped the closing exchange deliberately.
            _finishingCall = null;
            _finishingTailExemptedOvers = 0;
            _closingOverDueUntilUtc = null;
            CancelCqResume();   // a Halt stays halted: no Call CQ after the closing over
            // UDP transport cleanup, 2026-08-18: the classic UDP path's own standard HaltTx
            // message (msg type 8, gated on udpClient2 being open) is removed -- route through
            // the control port's own HALT_TX command instead. AutoOnly is explicitly false
            // either way: an emergency stop must halt regardless of whether the pending Tx was
            // auto-generated.
            if (_directConnected)
            {
                DirectSendHaltTx();
                DebugOutput($"{Time()} >>>>>Sent HALT_TX (direct)");
                txEnabled = false;
                wsjtxTxEnableButton = false;
                UpdateDblClkTip();
            }
            else
            {
                DebugOutput($"{Time()} HaltTx skipped, not connected");
                return;
            }
        }

        // Stop current TX (cmd:12) and uncheck WSJT-X TX Enable button (cmd:8).
        // Use for Escape so TX halts regardless of which mode Jimmy is in.
        public void HaltAndDisableTx()
        {
            HaltTx();
            DisableTx(true);
        }

        // Live critical bug, 2026-08-21: this used to call SetupCq(false), which -- regardless of
        // the enableTx argument -- still sends a real CALL_CQ command to the engine
        // (DirectSendCq), and Engine::call_cq itself arms TX on the engine side. Both Escape and
        // Alt+H (Controller.cs) call HaltAndDisableTx() (HALT_TX + SET_TX_ENABLED 0) and then
        // immediately called this method, which re-armed TX moments later -- pressing Escape/
        // Alt+H visibly halted transmission and Jimmy then started transmitting again on its own.
        // The original cmd:10/cmd:6 comment described the classic WSJT-X/UDP protocol, where
        // "reset the pending TX message to CQ" was a purely local, passive UI operation with no
        // engine-side arming at all -- WSJT-X wouldn't transmit until separately told to. That
        // concept does not exist in Direct mode: the engine only ever transmits when explicitly
        // commanded via CALL_CQ/REPLY, so there is no "stale pending message" that can fire on
        // its own, and nothing here needs to pre-arm anything for a future action to build on.
        // Now a genuine no-op under Direct mode -- required behavior: after an explicit halt, TX
        // must stay disabled until the operator starts a real new transmit action (Alt+C, a
        // Reply, etc.), each of which already sends its own real CALL_CQ/REPLY when the operator
        // asks for it.
        public void ResetTxToCq()
        {
        }

        public void UpdateModeSelection()
        {
            ctrl.cqModeButton.Checked = txMode == TxModes.CALL_CQ;
            ctrl.listenModeButton.Checked = txMode == TxModes.LISTEN;
        }

        private void UpdateListenModeTxPeriod()
        {
            ctrl.periodLabel.Visible = ctrl.periodComboBox.Visible = ctrl.PeriodHelpLabel.Visible = true;
            ctrl.PeriodRowNowShown();   // the advanced lists start below this row
            ctrl.periodLabel.Enabled = ctrl.periodComboBox.Enabled = txMode == TxModes.LISTEN;
        }

        private void UpdateRR73()
        {
            if (IsFt4MessageSet(mode))
            {
                ctrl.useRR73CheckBox.Checked = true;
                ctrl.useRR73CheckBox.Enabled = false;
            }
            else
            {
                ctrl.useRR73CheckBox.Checked = useRR73;
                ctrl.useRR73CheckBox.Enabled = true;

                if (mode == "") ctrl.WsjtxSettingConfirmed();
            }
        }

        private void StatusTimerTick(object sender, EventArgs e)
        {
            statusTimer.Stop();
            if (decodeCount == 0)
            {
                consecNoDecodes++;
            }
            else
            {
                consecNoDecodes = 0;
            }
            ShowStatus();
        }

        private void StatusTimer2Tick(object sender, EventArgs e)
        {
            statusTimer2.Stop();
            ShowStatus();
        }

        private void ProcessDecodeTimer2Tick(object sender, EventArgs e)
        {
            processDecodeTimer2.Stop();
            // Phase C (2026-09-14): reads _curTxMsgSemantic (cached the poll curTxMsg was set)
            // instead of re-parsing curTxMsg's text -- closes the gap the Stage 12 audit
            // flagged as intentionally retained.
            string toCall = _curTxMsgSemantic?.To;
            DebugOutput($"{nl}{Time()} ProcessDecodeTimer2Tick, processDecodeTimer2 stop, toCall:{toCall} lastTxMsg:'{curTxMsg}' cqPaused:{cqPaused} transmitting:{transmitting} restartQueue:{restartQueue}");
            if (toCall == callInProg) _callQueueStore.RemoveCall(toCall);       //late decode caused WSJT-X to transmit a new response after the original transmit started

            DebugOutput($"{spacer}txTimeout:{txTimeout} txMode:{txMode}");
        }

        // DecodesCompleted() (postDecodeTimer's own Tick target) was removed 2026-08-18 along
        // with the rest of the dead UDP decode-cycle-timing machinery -- postDecodeTimer.Start()
        // was only ever called from the now-deleted classic UDP dispatcher, so this could never
        // fire (confirmed true even before this cleanup pass: production has been Direct-only
        // since 2026-08-12, and nothing in WsjtxClient.Direct.cs ever started this timer either).
        // Direct mode's own equivalent per-period-boundary work (queue-age expiry via
        // TrimCallQueue, CalcAvgTimeOffset(true), and -- restored 2026-08-18 -- CalcBestOffset's
        // "Use best Tx frequency" analysis and CallQueueStore.TrimAllCallDict's allCallDict aging,
        // both previously flagged here as unreferenced-since-the-cutover gaps) lives in
        // DirectApplyDecodes' own new-slot detection instead (WsjtxClient.Direct.cs).

        private void CheckCallQueuePeriod(bool tmpTxFirst)
        {
            bool removed = false;
            var calls = new List<string>();

            foreach (var entry in callDict)
            {
                var decode = entry.Value;
                if (IsEvenCall(decode) == tmpTxFirst)  //entry is wrong time period for new txFirst
                {
                    calls.Add(entry.Key);        //collect keys to delete
                }
            }

            //delete from callQueue
            foreach (string call in calls)
            {
                _callQueueStore.RemoveCall(call);
                removed = true;
            }

            if (removed) DebugOutput($"{spacer}CheckCallQueuePeriod: calls removed{nl}{_callQueueStore.CallQueueString()}");
        }

        // The operator's Repeat limit as last read here (on the UI thread), for {RepeatLimit} --
        // a template may be formatted off the UI thread, where the control must not be read.
        private volatile int _configuredRepeatLimit = 4;

        internal void UpdateMaxTxRepeat()
        {
            int limit = (int)ctrl.timeoutNumUpDown.Value;
            _configuredRepeatLimit = limit;

            // "Optimize throughput" trims the per-call retry budget by how many calls are
            // waiting, but that trim is only appropriate while Jimmy is still trying to get a
            // Call-Next (Alt+N) pick's attention. An operator-selected call (Space/Enter/
            // double-click -> _manualCallInProg) always gets the full Repeat limit -- and so
            // does ANY call the DX has already answered with a signal report or roger-report:
            // once the exchange is under way it is a real QSO worth finishing at full
            // patience, however it started. Only ever raises maxTxRepeat back toward the
            // operator's own configured limit, never lowers it, so it cannot shorten a QSO or
            // cause a missed contact.
            bool reportExchanged = callInProg != null
                && (RecdReport(callInProg) || RecdRogerReport(callInProg));

            if (!ctrl.optimizeCheckBox.Checked || _manualCallInProg || reportExchanged)
            {
                maxTxRepeat = limit;
            }
            else
            {
                // Proportional reduction based on waiting-call depth.
                // Factor:  0–1 waiting → 100%,  2 → 75%,  3 → 50%,  4+ → 33%.
                // Integer truncation (floor) is used so the result is always ≤ limit
                // and never overshoots the target percentage.
                double factor;
                if      (callQueue.Count <= 1) factor = 1.0;
                else if (callQueue.Count == 2) factor = 0.75;
                else if (callQueue.Count == 3) factor = 0.5;
                else                           factor = 1.0 / 3.0;

                int reduced = Math.Max(1, (int)(limit * factor));
                maxTxRepeat = reduced;

                if (debug && reduced < limit)
                    DebugOutput($"{spacer}Optimize: maxTxRepeat {limit}→{reduced} ({callQueue.Count} calls waiting)");
            }

            UpdateMaxPrevTo();
            UpdateMaxAutoGenEnqueue();
        }

        //if low number of repeated msgs before timeout
        //allow calls to be re-queued more often     
        private void UpdateMaxPrevTo()
        {
            maxPrevTo = 2;
            if (maxTxRepeat == 3) maxPrevTo = 3;
            if (maxTxRepeat == 2) maxPrevTo = 4;
            if (maxTxRepeat == 1) maxPrevTo = 5;
            maxPrevPotaTo = Math.Min((int)(maxPrevTo * 1.5), 8);
        }

        public void UpdateMaxAutoGenEnqueue()
        {
            int baseVal = ctrl.maxQueuedCallsBase;
            maxAutoGenEnqueue = baseVal;
            if (maxTxRepeat == 3) maxAutoGenEnqueue = baseVal + 1;
            if (maxTxRepeat == 2) maxAutoGenEnqueue = baseVal + 2;
            if (maxTxRepeat == 1) maxAutoGenEnqueue = baseVal + 3;

            if (IsPrimarySort(RankMethods.CALL_ORDER) || IsPrimarySort(RankMethods.MOST_RECENT)) return;

            float cqFactor = ctrl.cqOnlyRadioButton.Enabled && ctrl.cqOnlyRadioButton.Checked ? 1.25f : 1.0f;
            float gridFactor = ctrl.cqGridRadioButton.Enabled && ctrl.cqGridRadioButton.Checked ? 1.35f : 1.0f;
            float anyFactor = ctrl.anyMsgRadioButton.Enabled && ctrl.anyMsgRadioButton.Checked ? 1.5f : 1.0f;
            float obFactor = ctrl.bandComboBox.Enabled && ctrl.bandComboBox.SelectedIndex == (int)WsjtxClient.NewCallBands.CURRENT ? 1.75f : 1.0f;
            float factor = cqFactor * gridFactor * anyFactor * obFactor;
            maxAutoGenEnqueue = (int)(maxAutoGenEnqueue * factor);
            maxAutoGenEnqueue = Math.Min(maxAutoGenEnqueue, ctrl.maxQueuedCallsBase);
        }

        private void DisableAutoFreqPause()
        {
            DebugOutput($"{Time()} DisableAutoFreqPause autoFreqPauseMode:{autoFreqPauseMode} consecCqCount:{consecCqCount} consecTimeoutCount:{consecTimeoutCount}");
            autoFreqPauseMode = autoFreqPauseModes.DISABLED;
            consecCqCount = 0;
            consecTimeoutCount = 0;
            consecTxCount = 0;
            UpdateCallInProg();
            UpdateDebug();
            DebugOutput($"{spacer}autoFreqPauseMode:{autoFreqPauseMode} consecCqCount:0 consecTimeoutCount:0 consecTxCount:0");
        }

        private string CallPriorityString(string call)
        {
            if (call == null) return "";

            return $"{call}:{Priority(call)}";
        }

        //for the specified call, return the priority, or default if not found
        //check allCallDict and replyDecode
        private int Priority(string call)
        {
            int priority = (int)CallPriority.DEFAULT;
            if (call == null || call == "CQ") return priority;

            EnqueueDecodeMessage msg = null;
            List<EnqueueDecodeMessage> msgList;
            if (allCallDict.TryGetValue(call, out msgList))
            {
                if (msgList.Count > 0)
                {
                    msg = msgList.Last();       //list is in chronological order, latest at end
                    priority = msg.Priority;
                }
            }
            else
            {
                // Stage 12 audit (2026-09-14): operational -- Priority() feeds real admission/
                // reply decisions elsewhere (e.g. the RR73 auto-reply gate). Sourced from
                // EffectiveSemantic (was replyDecode.DeCall() == call).
                if (replyDecode != null && callInProg != null && replyDecode.EffectiveSemantic(myCall).From == call) priority = replyDecode.Priority;
            }
            return priority;
        }

        //for the specified call, return the country, or empty string if not found
        //check allCallDict and replyDecode
        private string Country(string call)
        {
            string country = "";
            if (call == null || call == "CQ") return country;

            EnqueueDecodeMessage msg = null;
            List<EnqueueDecodeMessage> msgList;
            if (allCallDict.TryGetValue(call, out msgList))
            {
                if (msgList.Count > 0)
                {
                    msg = msgList.Last();       //list is in chronological order, latest at end
                    country = msg.EffectiveClassification().Country;
                }
            }
            else
            {
                if (replyDecode != null && callInProg != null && replyDecode.EffectiveSemantic(myCall).From == call)
                {
                    msg = replyDecode;
                    country = replyDecode.EffectiveClassification().Country;
                }
            }

            if (ctrl.showUsStateCheckBox.Checked && country == "USA" && msg != null)
            {
                // QRZ's cached state doesn't depend on this particular message carrying a
                // grid -- by the time a QSO is logged, msg is often the final 73/RR73 (no
                // grid in that message type), which previously skipped state resolution
                // entirely instead of falling back to QRZ. Same QRZ-first/grid.dat-fallback
                // priority as ResolveUsState's other call sites (BuildCallWaitingRow, Raw
                // Decodes row, IsHrcWasNeeded, MatchedAwardRuleId).
                // Phase D (2026-09-14): canonical Semantic cached at ingress (Phase B) instead
                // of re-parsing msg's text.
                string g = msg.EffectiveSemantic(myCall).Grid;
                string qrzState = null;
                if (lookupManager != null && lookupManager.Enabled)
                {
                    var rec = lookupManager.Build(call);
                    qrzState = rec.State;
                }
                string state = ResolveUsState(qrzState, g == null ? null : GridToUsState(g));
                if (state != null) country = state;
            }

            return country;
        }

        private void StartProcessDecodeTimer2()
        {
            if (processDecodeTimer2.Enabled || !supportedModes.Contains(mode)) return;
            // Fix, 2026-09-14 (Stage 7c timing audit): derived from the canonical
            // DefaultTrPeriodMs(mode) chokepoint (period/10) instead of an independent literal
            // table -- identical values for both modes already gated above (1500/750ms).
            processDecodeTimer2.Interval = DefaultTrPeriodMs(mode) / 10;
            processDecodeTimer2.Start();
            DebugOutput($"{Time()} processDecodeTimer2 start");
        }

        private void StopDecodeTimers()
        {
            if (processDecodeTimer2.Enabled)
            {
                processDecodeTimer2.Stop();
                DebugOutput($"{Time()} processDecodeTimer2 stop");
            }
        }

        //high priority call should log late (needs definite confirmation, not presumed/implied)
        private bool IsLogEarly(string deCall)
        {
            if (!ctrl.logEarlyCheckBox.Checked) return false;
            return Priority(deCall) > (int)CallPriority.NEW_COUNTRY_ON_BAND;
        }

        private DialogResult Confirm(string s)
        {
            var confDlg = new ConfirmDlg();
            confDlg.text = s;
            confDlg.Owner = ctrl;
            confDlg.ShowDialog();
            return confDlg.DialogResult;
        }

        private void SetupCq(bool enableTx)
        {
            //set/show frequency offset for period after decodes started
            // Restored 2026-08-18 -- see DirectSetTxOffset's own comment (WsjtxClient.Direct.cs).
            // AudioOffsetFromTxPeriod already returns 0 when the "Transmit frequency" mode is
            // not "Best free frequency" (freqCheckBox.Checked) or the period isn't known yet --
            // so Hold and Transmit-on-station both keep the operator's current CQ frequency,
            // which is the right thing for a CQ (there is no station to transmit "on"). A
            // manual Tx-frequency override for this CQ also wins over the automatic pick.
            if (_directConnected && !_manualFreqThisQso)
            {
                uint cqOffset = AudioOffsetFromTxPeriod();
                if (cqOffset > 0) DirectSetTxOffset(cqOffset);
            }
            if (settingChanged)
            {
                ctrl.WsjtxSettingConfirmed();
                settingChanged = false;
            }

            if (!_directConnected)
            {
                // Nothing to accept the command -- nothing to commit locally either, same as
                // every other "_directConnected" guard's own behavior (EnableTx/DisableTx/HaltTx).
                newDirCq = false;
                return;
            }

            // Captured once (was previously called a second time inside the string
            // interpolation below) so the SAME randomly-picked directed-CQ token both appears in
            // the locally-tracked curCmd text AND is the one actually transmitted by
            // DirectSendCq below -- calling NextDirCq() twice could hand each purpose a
            // different random pick.
            string dirCq = NextDirCq();
            string cqMsg = $"CQ{dirCq} {myCall} {myGrid}";
            newDirCq = false;           //if set, was processed here

            // Codex Audit 04 finding 2, 2026-08-21: qsoState/replyCmd/curCmd used to commit here,
            // synchronously, before CALL_CQ was even sent -- an EngineHost refusal, timeout, or
            // lost response could leave Jimmy displaying/ranking a QSO that never actually
            // started. Now committed only from DirectSendCq's own completion callback, once the
            // engine has genuinely accepted the command (and, per finding 3, only if a Halt
            // hasn't superseded it while in flight -- see DirectSendCq's own comment,
            // WsjtxClient.Direct.cs). EnableTx() moves here too, for the same reason.
            long capturedContactEpoch = System.Threading.Interlocked.Read(ref _contactEpoch);
            DirectSendCq(dirCq.Trim(), ok =>
            {
                if (!ok) return;
                // Active QSO survives band change fix, 2026-08-23: see ReplyTo's own identical
                // check/comment -- curCmd is band-owned (WsjtxClient.cs's ClearCalls own comment),
                // so a CALL_CQ confirmed after the contact/band/mode moved on must not stomp it
                // back with a CQ message that named the OLD context. _contactEpoch also covers an
                // operator abort or a tier switch while this was in flight.
                if (capturedContactEpoch != System.Threading.Interlocked.Read(ref _contactEpoch))
                {
                    DebugOutput($"{Time()} SetupCq: CALL_CQ confirmed but superseded (contact epoch moved) while in flight -- not committing");
                    return;
                }
                replyCmd = null;        //invalidate last reply cmd since not replying
                replyDecode = null;
                curCmd = cqMsg;
                _curCmdSemantic = BuildOwnCqSemantic(dirCq);
                DebugOutput($"{spacer}replyCmd:'{replyCmd}' newDirCq:{newDirCq}");
                if (enableTx) EnableTx();             //sets WSJT-X "Enable Tx" button state
            });
        }

        private void LogBeep()
        {
            if (!debug) return;
            Console.Beep();
            DebugOutput($"{spacer}BEEP");
        }

        // T8 fix, 2026-08-23 (CONFIRMED bug, HIGH): used to be GetCall(idx), which REMOVED the
        // call from the queue immediately, before REPLY was even attempted -- if EngineHost
        // rejected/timed out the reply, the station was permanently gone with no rollback (the
        // operator had to wait for another decode). Codex Audit 04 finding 2 (2026-08-21) had
        // already deferred committing callInProg/curCmd/EnableTx to DirectSendReply's own
        // success callback; this finishes that same principle by deferring the DEQUEUE to that
        // same success callback too (see ReplyTo(EnqueueDecodeMessage) below) -- peek here,
        // never remove. queue not assumed to have any entries; returns null on failure.
        private string PeekCallForReply(int idx, out EnqueueDecodeMessage dmsg)
        {
            dmsg = null;
            if (callQueue.Count == 0)
            {
                DebugOutput($"{spacer}not exists idx:{idx}");
                return null;
            }

            var callArray = callQueue.ToArray();
            string call = callArray[idx];

            if (!callDict.TryGetValue(call, out dmsg))
            {
                DebugOutput("ERROR: '{call}' not found");
                UpdateDebug();
                return null;
            }

            DebugOutput($"{spacer}call:{call}: msg:'{dmsg.Message}'");
            return call;
        }

        private void ReplyTo(int queueIdx)
        {
            var dmsg = new EnqueueDecodeMessage();
            string nCall = PeekCallForReply(queueIdx, out dmsg);
            DebugOutput($"{Time()} ReplyTo, queueIdx:{queueIdx} nCall:'{nCall}'");
            ReplyTo(dmsg);
        }

        private void ReplyTo(EnqueueDecodeMessage dmsg)
        {
            if (dmsg == null)
            {
                DebugOutput($"{Time()} ReplyTo, error: msg not is null");
                return;
            }

            // Nexus modernization Stage 9/11: this is the ONE shared reply/start dispatch. Plain
            // Enter (NextCall), Work-Watched-Station-Now, and the Smart Start dispatch all reach
            // here; each differs only in the policy gate BEFORE the call. Jimmy resolves the
            // station and RX/TX side, prepares the log row, and sends exactly one Direct REPLY --
            // Nexus (Engine::call_station_ctx) owns TX parity, message construction, advancement,
            // retry and termination. Jimmy does NOT sequence.
            // The decode-derived facts read below come from EffectiveSemantic; Stage 5 proved
            // To / IsCq / AddressedToMe / CqTarget identical, so which station this works and
            // which side it presents are unchanged. Stage 11 (2026-09-14) migrates the sender
            // identity itself too -- nCall used to stay on the dmsg.DeCall() DTO method
            // unconditionally; by the time a decode reaches ReplyTo it has already passed the
            // queue-admission gate above (which now rejects a null Nexus identity outright), so
            // this is defense-in-depth for any dmsg constructed outside that gate, not an active
            // bug fix here.
            var replySem = dmsg.EffectiveSemantic(myCall);
            string nCall = replySem.From;
            string toCall = replySem.To;
            DebugOutput($"{Time()} ReplyTo, nCall:'{nCall}' toCall:{toCall}");

            // Advanced (TX1/TX2) layout: sync txFirst to this reply's period so the panel holding
            // the call becomes the TX side. NextCall already does this for a plain Enter, and a
            // Smart Start capture does it from TryCaptureSmartStart -- Work-Watched-Station-Now
            // never ran it, and drift is possible during a long Smart Start wait, so re-assert it
            // here at dispatch. No-op when already synced (the guard inside makes it harmless).
            SyncAdvancedLayoutTxFirst(dmsg, "ReplyTo (advanced UI, Smart Start / Work Now)");

            if (replySem.IsCq)                  //save the grid for logging   (Stage 9)
            {
                AddAllCallDict(nCall, dmsg);
            }

            //set call options
            if (settingChanged)
            {
                ctrl.WsjtxSettingConfirmed();
                settingChanged = false;
            }

            //send Reply message
            // UDP transport cleanup, 2026-08-18: the classic UDP path's own standard
            // ReplyMessage send (msg type 4, gated on udpClient2 being open) is removed --
            // route through the control port's own REPLY command (Engine::call_station_ctx
            // directly) instead. replyMsg is the exact decoded text, same as the standard-
            // protocol Message field the removed branch used; call_station_ctx resolves
            // SNR/slot context from its own decode_history by matching that text (see
            // EngineHost/src/main.rs's ReplyArgs), so passing it through verbatim is the
            // correct, minimal mapping rather than trying to duplicate that lookup here.
            // Not-connected guard added here for the first time (the removed branch used to
            // unconditionally call udpClient2.Send, a real NullReferenceException risk if this
            // was ever reached before _directConnected went true) -- same shape as EnableTx/
            // DisableTx/HaltTx's own guards.
            if (!_directConnected)
            {
                DebugOutput($"{Time()} ReplyTo skipped, not connected");
                return;
            }

            // Rx/Tx frequency placement for this reply (2026-08-27). Jimmy is the sole
            // authority on both audio offsets: REPLY's dxFreqHz stays null (below) and every
            // move goes through DirectSetTxOffset / DirectSetRxOffset here.
            //
            //   theirHz          = the worked station's own decoded audio frequency.
            //   answeringOurCq   = we were calling CQ and this decode is addressed to us
            //                      (a caller answering our CQ) -- runner semantics: hold our
            //                      established CQ transmit frequency, only follow them on RX.
            //   otherwise (S&P)  = we're answering their CQ or tail-ending; the "Transmit
            //                      frequency" mode decides where we transmit.
            //
            // A manual Tx-frequency override for the current QSO (any of the frequency
            // hotkeys) suppresses the automatic best-free pick -- but never the RX-follow,
            // which is always what the operator wants when working a specific station.
            if (nCall != callInProg) _manualFreqThisQso = false;
            uint theirHz = dmsg.DeltaFrequency > 0 ? (uint)dmsg.DeltaFrequency : 0;
            // Phase C (2026-09-14): curCmd's own cached identity (_curCmdSemantic, captured
            // when curCmd was built) instead of a re-parse of its text; the decode facts still
            // come from EffectiveSemantic, same as before.
            bool answeringOurCq = curCmd != null && (_curCmdSemantic?.IsCq ?? false)
                && !replySem.IsCq
                && replySem.AddressedToMe;

            if (theirHz > 0) DirectSetRxOffset(theirHz);

            // A station answering a call of ours gets the reply where it heard us, as Nexus and
            // WSJT-X do once a contact is under way -- never a fresh Best Free pick (KF4CCG
            // 2026-11-23, see _calledOnHz). Hold and a manual move this contact still win.
            uint heardUsHz = !answeringOurCq && replySem.AddressedToMe && !_manualFreqThisQso
                && ctrl.txFreqMode != TxFreqMode.Hold ? CalledOnHz(nCall) : 0;
            if (heardUsHz > 0)
            {
                DebugOutput($"{Time()} ReplyTo: '{nCall}' answered our call -- Tx stays at {heardUsHz} Hz, where they heard us");
                DirectSetTxOffset(heardUsHz);
            }
            else if (!answeringOurCq)
            {
                switch (ctrl.txFreqMode)
                {
                    case TxFreqMode.BestFree:
                        // AudioOffsetFromMsg returns the widest-quiet-gap offset for the
                        // period Jimmy will transmit on (0 if analysis isn't ready).
                        if (!_manualFreqThisQso)
                        {
                            uint best = AudioOffsetFromMsg(dmsg);
                            if (best > 0) DirectSetTxOffset(best);
                        }
                        break;
                    case TxFreqMode.OnStation:
                        if (theirHz > 0 && !_manualFreqThisQso) DirectSetTxOffset(theirHz);
                        break;
                    case TxFreqMode.Hold:
                        // Keep the current Tx offset -- nothing to send.
                        break;
                }
            }

            // Codex Audit 04 finding 2, 2026-08-21: replyCmd/curCmd/callInProg/EnableTx used to
            // commit here, synchronously, before REPLY was even sent -- an EngineHost refusal,
            // timeout, or lost response could leave Jimmy displaying/ranking a QSO that never
            // actually started. Now committed only from DirectSendReply's own completion
            // callback, once the engine has genuinely accepted the reply (and, per finding 3,
            // only if a Halt hasn't superseded it while in flight -- see DirectSendReply's own
            // comment, WsjtxClient.Direct.cs).
            // T8 fix, 2026-08-23 (CONFIRMED bug, HIGH): the DEQUEUE itself is now part of this
            // same success-only commit -- PeekCallForReply (above) no longer removes the call
            // up front, so a rejected/timed-out REPLY simply leaves the station exactly where it
            // was (still visible, still ranked, still selectable) instead of permanently
            // dropping it with no recovery but a fresh decode. Only removed here, once REPLY is
            // confirmed accepted.
            long capturedContactEpoch = System.Threading.Interlocked.Read(ref _contactEpoch);
            DirectSendReply(nCall, null, dmsg.Message, dmsg.Snr, null, ok =>
            {
                if (!ok) return;
                // Active QSO survives band change fix, 2026-08-23: a confirmed band change while
                // this REPLY was still in flight already terminally cleared callInProg/queue/
                // TX-message state for the band nCall was heard on -- committing it now would
                // resurrect exactly that stale state under the NEW band's session. _contactEpoch
                // now also covers an operator abort (Escape/Alt+H/Ctrl+W), a tier switch, or a
                // give-up while this REPLY was in flight. See its own comment.
                if (capturedContactEpoch != System.Threading.Interlocked.Read(ref _contactEpoch))
                {
                    DebugOutput($"{Time()} ReplyTo: REPLY to '{nCall}' confirmed but superseded (contact epoch moved) while in flight -- not committing");
                    return;
                }
                // Station Watch / Smart QSO Start: a successful REPLY commit for the watched/
                // captured target is the "normal QSO handoff actually succeeded" moment.
                //  * Station Watch fully ends here (not merely its suppression).
                //  * Smart Start does NOT end here (2.0.65 fix). Dispatching our FIRST call is
                //    not the same as the target answering us -- until the target actually
                //    addresses our callsign, Smart Start stays armed and keeps monitoring: if
                //    fresh decodes show the target working someone else before it answers us,
                //    WsjtxClient.StationWatch.cs's awaiting-engagement handling yields our call
                //    (Escape-style halt/requeue) and keeps Smart Start armed for the same target
                //    until a genuine availability signal. It fully stops only once the target
                //    engages our callsign (EngagedUs) -- then the normal QSO sequencer owns it.
                // A REPLY for some OTHER station (an ordinary manual selection while a watch/
                // capture happens to also be active) leaves both completely alone.
                bool smartStartOwnsThisReply = _smartStart.IsActive
                    && string.Equals(nCall, _smartStart.TargetCall, StringComparison.OrdinalIgnoreCase);
                // A plain manual selection or Work-Watched-Station-Now on the watched call still
                // ends Station Watch here -- the operator chose to work it. A Smart Start call
                // does NOT: Smart Start stays armed and keeps monitoring through the calling
                // phase, and a Station Watch the operator set for observation keeps running until
                // Smart Start actually hands off (target engages us --
                // ServiceSmartStartAwaitingEngagement) or the watch's own toggle/context rules
                // stop it (2026-09-07).
                if (!smartStartOwnsThisReply
                    && _stationWatch.IsActive
                    && string.Equals(nCall, _stationWatch.TargetCall, StringComparison.OrdinalIgnoreCase))
                    StopStationWatch();
                if (smartStartOwnsThisReply)
                    _smartStart.EnterAwaitingEngagement();

                _callQueueStore.RemoveCall(nCall);
                replyCmd = dmsg.Message;            //save the last reply cmd to determine which call is in progress
                replyDecode = dmsg.DeepCopy();      //save the decode the reply cmd derived from
                curCmd = dmsg.Message;
                // Phase C (2026-09-14): borrow the identity straight from the decode being
                // replied to -- it already carries its own canonical .Semantic from ingress
                // (Phase B) -- rather than ever re-deriving curCmd's identity from its text.
                _curCmdSemantic = dmsg.Semantic ?? dmsg.EffectiveSemantic(myCall);
                SetCallInProg(nCall);
                //toCallTxStart = null to flag intentional interruption
                if (transmitting) SetTxStartInfo(DateTime.UtcNow, null);  //because tx-start event already happened

                EnableTx();             //also sets WSJT-X "Tx Enable" button state

                cqPaused = false;
                restartQueue = false;           //get ready for next decode phase
                txTimeout = false;              //ready for next timeout
                tCall = null;
                xmitCycleCount = 0;
                timedOutCall = null;
                UpdateDebug();
                // The status line is the truth the moment a call starts (operator, 2026-10-02): a
                // Smart Mode start did not refresh it, so a receive summary held for the end of the
                // period still counted the station just called ("1 new DXCC on band" for SV9QWC).
                ShowStatus();
            });
            DebugOutput($"{Time()} >>>>>Sent Reply (direct) nCall:'{nCall}' msg:'{dmsg.Message}'");
        }

        private void SetRank(EnqueueDecodeMessage d) =>
            Ranker.SetRank(d, debug ? (Action<string>)(s => DebugOutput($"{spacer}{s}")) : null);

        private string Reason(EnqueueDecodeMessage d)
        {
            switch (d.Priority)
            {
                case (int)CallPriority.NEW_COUNTRY:
                    return "New country";

                case (int)CallPriority.NEW_COUNTRY_ON_BAND:
                    return "New country on band";

                case (int)CallPriority.TO_MYCALL:
                    return $"Call to {myCall}";

                case (int)CallPriority.MANUAL_SEL:
                    return "Manually selected";

                case (int)CallPriority.WANTED_CQ:
                    return "Directed CQ";

                default:
                    return "Auto-selected";
            }

        }
        private bool IsCorrectTimePeriod(EnqueueDecodeMessage dmsg, DateTime dtNow)
        {
            bool res = true;
            bool evenCall = IsEvenCall(dmsg);
            bool evenPeriod = txFirst;          //CQ mode can only xmit on txFirst setting
                                                //"dtNow" will be shortly before the tx period following the decode period, at least once per cycle;
                                                //add 2 seconds to dtNow to assure that decision to reply is based on the tx period's time
            if (txMode == TxModes.LISTEN) evenPeriod = IsEvenPeriod((dtNow.Minute * 60) + dtNow.Second + 2);       //listen mode can xmit on either period depending on current time
            if (!dmsg.UseStdReply) res = evenCall != evenPeriod;      //reply is in opposite time period from msg
            DebugOutput($"{spacer}IsCorrectTimePeriod:{res} evenCall:{evenCall} evenPeriod:{evenPeriod} UseStdReply:{dmsg.UseStdReply}");
            return res;
        }

        private void UpdateDblClkTip()
        {
            if (callQueue.Count == 0) ShowQueue();      //update dbl-click tip
        }

        internal bool IsCorrectTimePeriodForMode(EnqueueDecodeMessage emsg)
        {
            // Advanced layout shows TX1 and TX2 lists simultaneously, so both periods
            // must be allowed into the queue regardless of current txFirst setting.
            if (ctrl.advancedCallLayout)
            {
                DebugOutput($"{Time()} IsCorrectTimePeriodForMode, advanced mode: accepting all periods");
                return true;
            }

            bool evenCall = IsEvenCall(emsg);
            bool res = false;
            DebugOutput($"{Time()} IsCorrectTimePeriodForMode, txMode:{txMode} txFirst:{txFirst} evenCall:{evenCall}");

            if (txMode == TxModes.CALL_CQ || ctrl.periodComboBox.SelectedIndex == (int)ListenModeTxPeriods.ANY)
            {
                res = (evenCall != txFirst);
            }
            else        //listen mode
            {
                res = (evenCall != (ctrl.periodComboBox.SelectedIndex == (int)ListenModeTxPeriods.EVEN));
            }
            DebugOutput($"{spacer}IsCorrectTimePeriodForMode:{res}");
            return res;
        }

        //return non-unique random message sequence number for ranking
        //numbers for previous decode always increase for next decode
        //int range -2,147,483,648 to 2,147,483,647, allows for 8388608 decode cycles before underflow
        private int NextMsgSeqNum()
        {
            int m = decodeNum * 256;            //assume max of 256 decodes per period
            return m + rnd.Next(0, 256);
        }

        private void SetTxStartInfo(DateTime dtNow, string toCall)
        {
            txBeginTime = dtNow;
            toCallTxStart = toCall;
            DebugOutput($"{spacer}txBeginTime:{txBeginTime.ToString("HHmmss.fff")} toCallTxStart:'{toCallTxStart}'");
        }

        private string CurrentDecodeCycleString()
        {
            if (!decoding) return "";
            return $"{decodeCycle}";
        }

        private int MaxTimeoutsForMsg(bool isPota)
        {
            DebugOutput($"{spacer}isPota:{isPota} maxPrevTo:{maxPrevTo} maxPrevPotaTo:{maxPrevPotaTo}");
            return (isPota || IsPrimarySort(RankMethods.MOST_RECENT)) ? maxPrevPotaTo : maxPrevTo;
        }

        // A POTA activator spotted on the band we are on within the last 30 minutes (the same spot
        // and window the Park row item and the logged park use). Nexus's way (KC1QXL, 2026-12-21):
        // the spot, not only a heard "CQ POTA", makes an activator -- one working a pile-up may
        // never call CQ while you listen.
        internal bool IsSpottedActivator(string call)
        {
            if (string.IsNullOrEmpty(call)) return false;
            string band = FreqToBandStr(dialFrequency / 1e6);
            return band != null && StationLocation.NewestSpotPark(call, band, DateTime.UtcNow) != null;
        }

        // A POTA station for the POTA sound, the spoken POTA fact and the POTA count: listed as POTA,
        // marked POTA (PotaMark), or heard calling CQ POTA.
        internal bool IsPotaStation(EnqueueDecodeMessage d) =>
            d != null && (d.Category == CallCategory.POTA || d.PotaMark || IsPotaCall(d));

        // The row's label with "POTA" added for a POTA-marked station: first when the operator's
        // Priorities order puts POTA (Directed CQ) above the station's own kind, else after it.
        internal string WithPotaMark(EnqueueDecodeMessage d, string tag)
        {
            if (d == null || !d.PotaMark) return tag ?? "";
            string pota = Wording.Get("Tag.Pota");
            if (string.IsNullOrEmpty(tag)) return pota;
            return Ranker.PotaOutranks(d.Category) ? $"{pota}, {tag}" : $"{tag}, {pota}";
        }

        //return true if call is (or associated with a previous) "CQ POTA"
        internal bool IsPotaCall(EnqueueDecodeMessage emsg)
        {
            // Stage 12 audit (2026-09-14): operational -- feeds POTA classification (admission
            // category, award tagging). Sourced from EffectiveSemantic (was emsg.IsCQ() /
            // emsg.DeCall()); IsPota() itself stays a DTO/WsjtxMessage text check (POTA has no
            // Nexus Kind of its own -- it is Jimmy's own directed-CQ-token convention).
            var sem = emsg.EffectiveSemantic(myCall);
            if (sem.IsCq) return emsg.IsPota();

            EnqueueDecodeMessage dmsg = CqMsg(sem.From);
            if (dmsg == null) return false;         //never a CQ POTA from deCall
            return dmsg.IsPota();
        }

        // ORIGINAL behavior, restored -- this global helper is deliberately NOT aware of the
        // "Space callsigns and grids" preference (Options > General). It is used in places that
        // must always space characters regardless of the checkbox (e.g. the Auto-logged calls
        // list). Preference-aware spacing lives only in DisplayCallsign / DisplayGrid below,
        // applied at exactly five opt-in display surfaces. internal (not private) only so
        // SpaceCallsignsAndGridsTests can assert this helper stays preference-independent.
        internal string Spacify(string s)
        {
            if (s == null) return "";

            var a = s.ToArray();
            var sb = new StringBuilder();

            foreach (char c in a)
            {
                if (c != ' ')
                {
                    sb.Append(c);
                    sb.Append(' ');
                }

            }
            return sb.ToString().Trim();
        }

        private string SpacifyMsg(string msg)
        {
            var sa = msg.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (sa.Length < 2) return "";

            string pl = sa.Length >= 3 ? $", {Spacify(sa[2])}" : "";
            return $"{Spacify(sa[0])}, {Spacify(sa[1])}{pl}";
        }

        // ORIGINAL behavior, restored -- also NOT preference-aware. 73 / RR73 / RRR, roger
        // reports, and every payload token render exactly as they did before c5fc9d5, whatever
        // the checkbox. internal only for the regression test that proves that.
        internal string SpacifyPayload(string s)
        {
            if (s == null) return "";
            if (s == "" || s == "CQ" || s == "RRR") return s;
            if (s.Contains("-"))        //neg roger report
            {
                return s.Replace("-", " -");
            }
            if (s.Contains("+"))        //pos roger report
            {
                return s.Replace("+", " +");
            }
            if (s.Contains("73"))
            {
                return Spacify(s);
            }
            //grid
            if (s.Length == 4)
            {
                return s.Substring(0, 1) + " " + s.Substring(1, 1) + " " + s.Substring(2, 2);
            }
            else
            {
                return Spacify(s);
            }
        }

        // Options > General "Space callsigns and grids" -- a presentation choice applied at five
        // opt-in display surfaces (Normal Stations Available, Advanced TX1/TX2 station lists, Raw
        // Decodes, Spot Watch, and Main status) plus, since 2026-09-12, the WHOLE Notification
        // system (Station Watch/Smart Start narration and on-demand status hotkeys, and any other
        // notification carrying a bare callsign token -- see WsjtxClient.StationWatch.cs's SC()
        // wrapper for where that's applied). `spaced` is Controller.spaceCallsignsAndGrids. When
        // false, the value is returned unchanged. When true it uses the same character spacing
        // Jimmy has always used. Static + self-contained (no dependency on Spacify/SpacifyPayload)
        // so the global helpers can stay preference-free; WsjtxClient (display + notification
        // code) and Controller (Spot Watch rows) call this directly or via SC().
        internal static string DisplayCallsign(string call, bool spaced)
        {
            if (string.IsNullOrEmpty(call) || !spaced) return call ?? "";
            return SpaceEveryChar(call);
        }

        internal static string DisplayGrid(string grid, bool spaced)
        {
            if (string.IsNullOrEmpty(grid) || !spaced) return grid ?? "";
            // 4-char Maidenhead: "EN34" -> "E N 34" (the long-standing grid rendering).
            if (grid.Length == 4)
                return grid.Substring(0, 1) + " " + grid.Substring(1, 1) + " " + grid.Substring(2, 2);
            // 6-char or other: space every character, matching the old SpacifyPayload fallback.
            return SpaceEveryChar(grid);
        }

        // The chat and WSPR windows' lines and speech (Jim, 2026-12-24): every call-shaped and
        // grid-shaped word in a line follows "Space callsigns and grids", as the main window does.
        // Display and speech only: what is typed, sent or picked with Enter stays compact.
        internal static string SpaceCallsAndGrids(string text, bool spaced)
        {
            if (!spaced || string.IsNullOrEmpty(text)) return text ?? "";
            return WordRe.Replace(text, m =>
            {
                string w = m.Value;
                if (w != "RR73" && GridWordRe.IsMatch(w)) return DisplayGrid(w, true);
                if (ChatModes.IsCallToken(w)) return DisplayCallsign(w, true);
                return w;
            });
        }

        private static readonly System.Text.RegularExpressions.Regex WordRe =
            new System.Text.RegularExpressions.Regex(@"(?<![A-Za-z0-9/])[A-Z0-9/]+(?![A-Za-z0-9/])", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex GridWordRe =
            new System.Text.RegularExpressions.Regex(@"^[A-R]{2}[0-9]{2}([A-X]{2})?$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string SpaceEveryChar(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s)
                if (c != ' ') { sb.Append(c); sb.Append(' '); }
            return sb.ToString().Trim();
        }

        // Public so other USA-state display sites (e.g. Controller.FormatSpotWatchRow)
        // can apply the exact same grid.dat fallback as the per-decode hot path.
        public static string GridToUsState(string grid)
        {
            string state;
            return UsGridStateMap.TryGetState(grid, out state) ? state : null;
        }

        // Shared priority rule for every US-state lookup site: prefer QRZ's cached
        // real state (precise, single state) over grid.dat's guess (a 4-char grid
        // square can straddle a state border, which grid.dat represents as a
        // compound string like "MN-WI" rather than a single state). gridState is
        // only used when QRZ has no cached answer for this call. Extracted so all
        // call sites share one implementation and it's directly unit-testable.
        public static string ResolveUsState(string qrzState, string gridState) =>
            !string.IsNullOrEmpty(qrzState) ? qrzState : gridState;

        private int CallQueuePriorityCount(CallPriority p)
        {
            int count = 0;
            foreach (var entry in callDict)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(entry.Key, callInProg)) continue;
                if (entry.Value.Priority == (int)p) count++;
            }
            return count;
        }

        private int SnapshotPriorityCount(CallPriority p, HashSet<string> visibleCalls)
        {
            if (visibleCalls == null) return CallQueuePriorityCount(p);
            int count = 0;
            foreach (var call in visibleCalls)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(call, callInProg)) continue;
                EnqueueDecodeMessage d;
                if (callDict.TryGetValue(call, out d) && d.Priority == (int)p) count++;
            }
            return count;
        }

        // Counts visible (or, with no list, queued) stations matching `pred`, never the one in
        // progress -- SnapshotPriorityCount's rule for any fact (POTA, new grid, wanted list).
        private int SnapshotCount(Func<EnqueueDecodeMessage, bool> pred, HashSet<string> visibleCalls)
        {
            int count = 0;
            foreach (var call in visibleCalls ?? (IEnumerable<string>)callDict.Keys)   // same fallback as CallQueuePriorityCount
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(call, callInProg)) continue;
                if (callDict.TryGetValue(call, out EnqueueDecodeMessage d) && pred(d)) count++;
            }
            return count;
        }

        // Counts visible decodes by their "Needed"/"Unconf" tag text (WAS Needed, DXCC Unconf,
        // Zone Needed, or a specific checked Rule Definition's own name + " Needed"/" Unconf"),
        // grouped by exact tag text since several different awards can be checked/matched at
        // once. Feeds the periodic status summary so it names which award(s) have a station
        // waiting, not just a bare count -- mirrors SnapshotPriorityCount's visible-vs-all
        // fallback, but keys on Category + CategoryTag() instead of Priority, since
        // STILL_NEEDED/STILL_UNCONFIRMED are only ever assigned in DeriveCategory()'s default
        // case (Priority itself doesn't distinguish them -- see DeriveCategory()'s comment on
        // Category being separate from Priority). Reuses CategoryTag() rather than a separate
        // naming scheme so the status bar never disagrees with what the row itself displays.
        // Grouped by award and state, not by the words (2026-10-08): two awards given the same
        // short name keep their own counts. Each entry: the tag text and its count, in first-seen order.
        private List<KeyValuePair<string, int>> SnapshotNeededAwardCounts(HashSet<string> visibleCalls)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            IEnumerable<string> calls = visibleCalls;
            if (calls == null) calls = callDict.Keys;

            foreach (var call in calls)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(call, callInProg)) continue;
                EnqueueDecodeMessage d;
                if (!callDict.TryGetValue(call, out d)) continue;
                if (d.Category != CallCategory.STILL_NEEDED && d.Category != CallCategory.STILL_UNCONFIRMED) continue;

                string tag = _awardTagger.CategoryTag(d);
                if (string.IsNullOrEmpty(tag)) continue;
                string key = d.Category + "|" + (d.MatchedAwardRuleId ?? tag);
                if (!counts.TryGetValue(key, out int n)) { order.Add(key); texts[key] = tag; }
                counts[key] = n + 1;
            }
            return order.Select(k => new KeyValuePair<string, int>(texts[k], counts[k])).ToList();
        }

        private string PeekVisibleCall(out EnqueueDecodeMessage dmsg, HashSet<string> visibleCalls)
        {
            dmsg = null;
            foreach (string call in callQueue)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(call, callInProg)) continue;
                if (visibleCalls != null && !visibleCalls.Contains(call)) continue;
                callDict.TryGetValue(call, out dmsg);
                return call;
            }
            return null;
        }

        private void StartStatusTimer()
        {
            statusTimer.Stop();
            statusTimer.Interval = 250;
            statusTimer.Start();
        }

        private void DiscardCall()
        {
            // T14 fix, 2026-08-23 (CONFIRMED bug, HIGH -- 9V1SH, 2026-08-23): if discardCall is no
            // longer even the active call, this tracker is stale/superseded by some other path
            // already -- always safe to disarm regardless of txEnabled.
            if (callInProg != discardCall)
            {
                DebugOutput($"{Time()} DiscardCall: not in effect, discardCall:'{discardCall}' no longer callInProg:'{callInProg}' -- disarming (discardCallCycleCount was {discardCallCycleCount})");
                discardCall = null;
                discardCallCycleCount = 0;
                return;
            }

            // Repeat limit authoritative-stop fix, 2026-08-24 (independent audit finding,
            // CONFIRMED live -- Repeat Limit set to 3, engine kept transmitting past it, 5 real
            // overs observed before manual operator intervention): this used to only be terminal
            // once txEnabled ALREADY read false (T14's own "wait for EngineHost's own authoritative
            // retry limit" design) -- but EngineHost's own retry/call-cap mechanism never actually
            // disabled txEnabled at all (only a separate, unrelated wall-clock watchdog did, on
            // its own uncorrelated schedule), so LISTEN mode could sit "armed, not yet terminal"
            // for periods on end while the engine kept calling. EngineHost's own call-cap
            // (directed_max_calls) is now disabled outright (main.rs's own Settings construction),
            // making Jimmy's own count the ONLY attempt-based stop -- so this is unconditionally
            // terminal the moment it's called (matching CALL_CQ mode's own pre-existing immediate-
            // terminal behavior), and ACTIVELY stops TX itself instead of waiting to observe that
            // it already stopped.
            DebugOutput($"{Time()} DiscardCall: in effect, discardCall:'{discardCall}' discardCallCycleCount:{discardCallCycleCount}");
            // Captured BEFORE Pause() below -- LISTEN mode's own Pause(true, false) calls HaltTx()
            // internally, which sets the local txEnabled field false as a side effect (a real
            // HALT_TX command, same one Escape/Alt+H sends). Reading the field AFTER that call
            // would always see it already false and skip the explicit send below entirely for
            // LISTEN mode -- found writing this test's own regression coverage, confirmed the
            // fix needs the ORIGINAL value, not whatever Pause() already changed it to.
            bool wasTxEnabled = txEnabled;
            if (txMode == TxModes.LISTEN) Pause(true, false);
            if (!transmitting) expiredCall = discardCall;
            // Independent audit finding, 2026-08-24: the terminal cleanup below only ever updated
            // Jimmy's OWN local state (callInProg, discardCall, etc.) -- it never told the engine
            // to actually stop. If the engine were still independently mid-retry (which, per the
            // finding above, it always was), Jimmy would locally consider this call "done" while
            // the radio kept transmitting to it. Sent unconditionally off wasTxEnabled (not
            // Pause's possibly-already-mutated txEnabled) so CALL_CQ mode (which never calls
            // Pause -- nothing else stops it) and LISTEN mode (already halted via Pause's own
            // HaltTx() above, but this makes the stop explicit and uniform rather than relying on
            // that as an implicit side effect) both always get it. Fire-and-forget, same shape as
            // every other DirectSetXxx cleanup call: the completion callback only logs a failure,
            // nothing else downstream depends on it -- matching this method's own "give up
            // locally" semantics rather than a bounded halt-and-confirm sequence
            // (HaltAndConfirmTxStopped exists separately for full teardown/restart, not this
            // routine per-call give-up).
            if (wasTxEnabled)
                DirectSetTxEnabled(false);
            // GaveUp: SetCallInProg(null) inside EndContact also disarms the discard tracker
            // (CancelDiscardCall), so the explicit discardCall/discardCallCycleCount reset that
            // used to follow here is no longer needed. Also bumps _contactEpoch -- a give-up is a
            // deliberate contact end, so a REPLY still confirming for this station must not
            // resurrect it (this path sends SET_TX_ENABLED 0, not HALT_TX, so nothing else bumped
            // the epoch here before).
            EndContact(ContactEndReason.GaveUp);
            DebugOutput($"{spacer}callInProg:'{callInProg}' expiredCall:'{expiredCall}' txTimeout:{txTimeout} xmitCycleCount:{xmitCycleCount} timedOutCall:'{timedOutCall}' discardCall:'{discardCall}'");
        }

        private void CancelDiscardCall()
        {
            DebugOutput($"{Time()} CancelDiscardCall: (was '{discardCall}' discardCallCycleCount:{discardCallCycleCount})");
            discardCall = null;
            discardCallCycleCount = 0;
            DebugOutput($"{spacer} now discardCall:'{discardCall}' discardCallCycleCount:{discardCallCycleCount}");
        }

        private void StartDiscardCall(string call)      //or reset discard call
        {
            if (txMode == TxModes.CALL_CQ) return;

            discardCall = call;
            discardCallCycleCount = 0;
            DebugOutput($"{Time()} StartDiscardCall: discardCall:'{discardCall}' discardCallCycleCount:{discardCallCycleCount}");
        }

        private void StartStatusTimer2(bool uncond)
        {
            if (uncond)
            {
                statusTimer2.Stop();
                statusTimer2.Start();       //long tx/rx period, restore previous status
            }
        }

        // ── Stations running more than one signal (operator, 2026-12-21, KC1QXL/KZ2N) ───────────
        // Some activators (MSHV and the like) send a CQ and answers to others in the same period,
        // each on its own audio frequency. Heard doing both in one period, a station is known to
        // run several signals until that is older than the list's age limit; its answers to
        // others then don't mean it stopped calling CQ. One-signal stations: unchanged.
        private readonly Dictionary<string, long> _cqPeriodOf = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _otherPeriodOf = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _multiSignalPeriodOf = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        private long DecodePeriodOf(EnqueueDecodeMessage dmsg)
        {
            int periodMs = trPeriod > 0 ? trPeriod.Value : 15000;
            return (long)Math.Floor((dmsg.RxDate.Date + dmsg.SinceMidnight).Ticks / (double)TimeSpan.TicksPerMillisecond / periodMs);
        }

        // Records this decode; true when the station is known to run several signals and is
        // still calling CQ (its last CQ within the list's age limit).
        private bool NoteMultiSignal(string call, EnqueueDecodeMessage dmsg, bool isCq, bool addressedToMe)
        {
            if (string.IsNullOrEmpty(call) || addressedToMe) return false;
            long period = DecodePeriodOf(dmsg);
            if (isCq)
            {
                _cqPeriodOf[call] = period;
                if (_otherPeriodOf.TryGetValue(call, out long other) && other == period) MarkMultiSignal(call, period);
            }
            else
            {
                _otherPeriodOf[call] = period;
                if (_cqPeriodOf.TryGetValue(call, out long cq) && cq == period) MarkMultiSignal(call, period);
            }
            int maxAge = Math.Max(1, ctrl.maxCallQueueAgePeriods);
            return _multiSignalPeriodOf.TryGetValue(call, out long seen) && period - seen <= maxAge
                && _cqPeriodOf.TryGetValue(call, out long lastCq) && period - lastCq <= maxAge;
        }

        private void MarkMultiSignal(string call, long period)
        {
            bool known = _multiSignalPeriodOf.ContainsKey(call);
            _multiSignalPeriodOf[call] = period;
            if (!known) DebugOutput($"{Time()} '{call}' calls CQ and answers others in the same period: several signals, kept listed while it calls CQ");
        }

        private void UpdateCallQueue(string call, EnqueueDecodeMessage dmsg)
        {
            // Case-insensitive: see DecodeMessage.IsCallTo's own comment -- myCall keeps
            // whatever case the operator typed, decoded wire text is always uppercase, and a
            // plain == here always missed a genuine match under Jimmy Native, which could
            // incorrectly remove a call actually directed at us on a low-quality decode.
            // Stage 12 audit (2026-09-14): operational -- sourced from EffectiveSemantic (was
            // dmsg.ToCall().Equals(myCall, ...), the exact fact AddressedToMe already carries;
            // also removes a latent NRE if ToCall() ever returned null here).
            var sem = dmsg.EffectiveSemantic(myCall);
            bool addressedToMe = sem.AddressedToMe;
            bool multiSignal = NoteMultiSignal(call, dmsg, sem.IsCq, addressedToMe);
            if (!ctrl.cqOnlyRadioButton.Checked || addressedToMe) return;
            // A station the list takes whatever it sends stays on it (see ListedWhateverItSends).
            if (ListedWhateverItSends(Ranker.FilterCategory(dmsg.Category))) return;
            // Still calling CQ on another signal (see NoteMultiSignal): kept, and it leaves the
            // list the normal way once its CQ is older than the list's age limit.
            if (multiSignal) return;

            if (!addressedToMe && dmsg.Quality < (int)EnqueueDecodeMessage.Qualities.MEDIUM)
            {
                _callQueueStore.RemoveCall(call);
                if (debugDetail) DebugOutput($"{Time()} UpdateCallQueue: removed call:'{call}' msg:{dmsg.Message} quality:{dmsg.Quality}");
            }
        }

    }
}

