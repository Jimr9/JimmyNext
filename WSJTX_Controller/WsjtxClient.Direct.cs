using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // Self-sufficiency plan Phase 6: talks to the native engine host directly over its local TCP
    // control port (NativeEngineClient.ControlPort) instead of the standard WSJT-X UDP protocol.
    // Root-caused live, 2026-08-08: every native-engine crash/freeze chased that whole day traced
    // back to the UDP path's stateful heartbeat/negotiation handshake specifically -- not to raw
    // UDP packet delivery, which is effectively lossless on loopback anyway. That handshake is
    // also the exact thing that's timing-sensitive on a slower machine (a slow CAT/audio open
    // racing the engine's one-shot opening Heartbeat -- see WsjtxClient.Protocol.cs's own comment
    // on the 2026-08-06/07 "stuck at WSJT-X detected" bug this caused). This class removes the
    // handshake from the picture entirely: connect, ask for a snapshot, get one back. No
    // Heartbeat, no NegoState machine, nothing to race.
    //
    // UDP-to-Direct parity pass, 2026-08-12: this is now the sole production transport --
    // Controller.ApplyEngineMode() uses it unconditionally, in production AND in test mode
    // alike (as of the 2026-08-18 UDP-to-Direct test-harness migration -- see that method's
    // own comment). WsjtxClient's classic UDP path (ConnectNativeEngine / WsjtxClient.
    // Protocol.cs) was removed entirely in that same pass once JimmyDirectReplay.py replaced
    // JimmyReplay.py as the replay-test harness and nothing called it anymore, in production
    // or in test mode -- this class is now the ONLY way Jimmy ever talks to the engine host
    // (real or, under TestModeGuard.IsTestMode, JimmyDirectReplay.py's fake control-port
    // server standing in for it).
    //
    // Maximum reuse by design: every decode/status arriving here gets turned into the exact same
    // DecodeMessage/StatusMessage objects the UDP path already builds from wire bytes, then fed
    // through the exact same downstream methods (ProcessDecodeMsg, etc.) -- classification,
    // awards, call-queue ranking, and notifications all keep working unchanged, because they
    // never see a difference between "arrived over UDP" and "arrived over this".
    public partial class WsjtxClient
    {
        private System.Windows.Forms.Timer _directPollTimer;
        private bool _directConnected;
        private ulong _directLastSlotSeen;

        // The loopback TCP port every Direct command (DirectSendCommand) and the SNAPSHOT poll
        // connect to. Defaults to the real production control port (NativeEngineClient.ControlPort,
        // 58239) -- production NEVER changes it, so live behaviour is byte-identical to a plain
        // hard-coded constant. Item 5 (test-infra stabilisation, 2026-09-02): JimmyTests points
        // each Direct network test at its OWN OS-assigned ephemeral port via
        // TestSetDirectControlPort, so a delayed worker/poll from one test can only ever reconnect
        // to its own (by then closed) StubEngineHost -- never another test's fixture on a shared
        // fixed port. IPAddress.Loopback is unchanged; only the port is injectable.
        private int _directControlPort = TestDirectControlPortOverride ?? NativeEngineClient.ControlPort;

        // Process-wide default for _directControlPort, captured by each WsjtxClient AT
        // CONSTRUCTION. Null in production, always -- only JimmyTests' StubEngineHost sets it (to
        // its own ephemeral port) for the lifetime of one Direct network test, then clears it.
        // Because the value is captured per instance at construction, a client built during test
        // A keeps A's port even if its worker fires late during test B -- it reconnects to A's
        // (closed) listener and fails fast, never B's fixture. Sequential test execution
        // (JimmyTests runs methods one at a time) makes a single shared slot sufficient; the
        // instance setter TestSetDirectControlPort covers a client built before its fixture.
        internal static int? TestDirectControlPortOverride;

        // Test-only registry of every WsjtxClient whose Direct SNAPSHOT poll loop is currently
        // live under a StubEngineHost. A JimmyTests method rarely has its `wc` in `finally` scope,
        // and a leaked-but-still-Started _directPollTimer fires on EVERY later Application.DoEvents
        // on this thread -- dozens of them across a full suite each spawn a Task.Run that burns a
        // thread-pool thread connecting to a now-dead port, starving the CURRENT test's own poll.
        // StubEngineHost.Dispose() calls TestQuiesceAllDirectClients() so each test's Direct
        // transport is actually shut down when that test's fixture goes away. Empty/untouched in
        // production (TestDirectControlPortOverride is null, so nothing ever registers).
        internal static readonly System.Collections.Generic.List<WsjtxClient> TestLiveDirectClients
            = new System.Collections.Generic.List<WsjtxClient>();

        // True only when the JimmyTests harness is the entry assembly -- gates the live-client
        // registry above so production never touches it at all (there, GetEntryAssembly() is
        // "Jimmy Next").
        private static readonly bool _isJimmyTestsHost =
            string.Equals(System.Reflection.Assembly.GetEntryAssembly()?.GetName()?.Name,
                          "JimmyTests", System.StringComparison.Ordinal);

        internal static void TestQuiesceAllDirectClients()
        {
            WsjtxClient[] live;
            lock (TestLiveDirectClients)
            {
                live = TestLiveDirectClients.ToArray();
                TestLiveDirectClients.Clear();
            }
            foreach (var c in live)
            {
                try { c.TestQuiesceDirectTransportAsync().GetAwaiter().GetResult(); } catch { }
            }
        }

        // The single ordered Direct command worker's Task (RunDirectCommandWorkerAsync), captured
        // when it is first started so a bounded test teardown can actually AWAIT its exit rather
        // than leave it parked on the semaphore for the rest of the process. Null until the first
        // EnqueueDirectCommand. Production never needs this (one WsjtxClient for the app lifetime).
        private System.Threading.Tasks.Task _directCommandWorkerTask;

        // The most recent SNAPSHOT poll's background Task (DirectPollTick's Task.Run), captured so
        // the same bounded test teardown can await outstanding network I/O settling. Its
        // BeginInvoke continuation self-cancels once _directConnected is cleared / the epoch moves.
        private volatile System.Threading.Tasks.Task _directLastPollTask;

        // Test-only hard stop. Set ONLY by TestQuiesceDirectTransportAsync -- distinct from
        // _directQueueShutdown (production's Closing() path, which deliberately leaves the worker
        // loop alive because the process is exiting anyway). When set, the worker returns from its
        // loop instead of awaiting the next signal, so a test can prove the transport is fully
        // quiescent before it disposes its StubEngineHost.
        private volatile bool _directTransportQuiesced;

        // Engine's last CONFIRMED TX drive level (0.0-1.0), or null when unknown -- no snapshot
        // yet this session, or the engine is currently treated as disconnected. Refreshed from
        // radio.TxLevel on every poll (DirectApplyStatus) and set the instant a SET_TX_LEVEL is
        // confirmed (DirectSetEngineTxLevel). F11/F12 (WsjtxClient.BandAudio.cs's AudioLevel())
        // and the Options > Radio "FT8/FT4 transmit tone level" spinner both read this; neither
        // ever displays a guessed number while it is null.
        private double? _engineTxLevel;
        public double? EngineTxLevel => _engineTxLevel;

        // The one shared guard that serializes every SET_TX_LEVEL originator -- F11/F12 and the
        // (modeless) Options spinner can be driven at the same time, so this keeps exactly one
        // level change outstanding at a time and guarantees each relative F11/F12 step is computed
        // from _engineTxLevel as the engine last CONFIRMED it, never from a value a still-unconfirmed
        // change has already superseded. See DirectSetEngineTxLevel.
        private bool _txLevelChangeInFlight;
        private readonly HashSet<string> _directSeenDecodeSignatures = new HashSet<string>();

        // Codex Audit 02 release blockers, 2026-08-21 ("create ordered/serialized Direct command
        // dispatch" + "make Direct transport exception-safe"): every DirectSendXxx/DirectSetXxx
        // helper below used to open its OWN independent Task.Run, racing every other one for a
        // TCP connection to the same EngineHost control port with no ordering guarantee at all --
        // SetupCq's own "SET_TX_OFFSET, then CALL_CQ, then SET_TX_ENABLED" sequence (and ReplyTo's
        // "SET_TX_OFFSET, then REPLY") could arrive at the engine in a different order than issued,
        // and an unrelated later action's command could race an earlier one still in flight. Worse,
        // none of those independent Task.Run bodies were exception-guarded -- DirectSendCommand's
        // own ConnectAsync(...).Wait(1000) rethrows as AggregateException on a fast connection
        // refusal (Task.Wait() rethrows a faulted task's exception, it does not just return false),
        // and the Write/Shutdown calls around it are unguarded too -- so a refused/reset connection
        // could throw INSIDE a Task.Run lambda nothing ever awaits, silently killing that
        // continuation before any cleanup (clearing an in-flight flag, telling the operator it
        // failed) ran. That is exactly the failure shape that could leave _pendingBandIdx/
        // _tuningRequestInFlight/_tierChangeRequestInFlight/OTA in-flight guards stuck forever.
        //
        // Fixed with one ordered worker: every Direct WRITE command (not the separate SNAPSHOT
        // poll timer, which already has its own correct epoch-guarded loop -- DirectPollTick's own
        // comment) is enqueued here and sent strictly one at a time, in enqueue order, by a single
        // dedicated background worker -- the same forward-progress and exception-safety guarantee
        // a lock held across the whole network round-trip would give, without actually blocking
        // any caller while holding one. Two queues, not a true priority queue: _directPriorityQueue
        // (HALT_TX only) is always fully drained before _directNormalQueue, so a HALT_TX enqueued
        // while other commands are still WAITING (not yet sent) jumps ahead of them -- it cannot
        // interrupt a command already in flight (DirectSendCommand's own bounded ~4s worst case
        // still applies to whatever is currently sending), but that bound was already the accepted
        // worst case for any single Direct command, and jumping the queue is strictly better than
        // no priority at all for a safety action.
        private class DirectCommandRequest
        {
            public string Command;
            public Action<string> OnComplete;
            public bool IsTxArm;
            // Codex Audit 04 finding 1, 2026-08-21: true for every ordinary caller (marshal the
            // completion onto the UI thread via ctrl.BeginInvoke, as always) except
            // HaltTxAndWaitForShutdown's own blocking shutdown-only HALT_TX -- see that method's
            // own comment for why marshaling would deadlock there.
            public bool MarshalToUiThread = true;
        }
        private readonly object _directQueueLock = new object();
        private readonly Queue<DirectCommandRequest> _directPriorityQueue = new Queue<DirectCommandRequest>();
        private readonly Queue<DirectCommandRequest> _directNormalQueue = new Queue<DirectCommandRequest>();
        private readonly System.Threading.SemaphoreSlim _directQueueSignal = new System.Threading.SemaphoreSlim(0, int.MaxValue);
        private bool _directCommandWorkerStarted;

        // Codex Audit 03 finding 3, 2026-08-21: the write queues carried no connection awareness
        // at all -- neither a reconnect (ConnectDirectEngine, e.g. after the engine host crashes
        // and restarts) nor application shutdown ever cleared them, and enqueue stayed possible
        // throughout. A command queued for an old/crashed session could sit there and execute
        // against a brand-new EngineHost process once it came back up, and a command enqueued
        // during the brief window between the operator closing Jimmy and CloseComm() actually
        // killing the engine process would still reach it. Set true only from
        // ShutdownDirectCommandQueue below (called once, from Closing()) -- a reconnect is NOT
        // shutdown (ConnectDirectEngine below purges the queues for the same reason but must
        // keep accepting new commands for the session it is starting), so this flag is
        // deliberately narrower than "just purge on every connection-state change."
        private bool _directQueueShutdown;

        // Drains both queues unconditionally, delivering a null response to every pending
        // caller the same way a purge/failure already does (see PurgePendingTxArmCommands_NoLock
        // and DirectSendCommandSafe's own comments) -- used on reconnect (nothing queued for the
        // old session belongs to the new one) and on shutdown (nothing queued should reach an
        // engine process that is about to be killed).
        private void PurgeAllDirectQueues_NoLock()
        {
            void Drain(Queue<DirectCommandRequest> q)
            {
                while (q.Count > 0) DeliverDirectCompletion(q.Dequeue(), null);
            }
            Drain(_directPriorityQueue);
            Drain(_directNormalQueue);
        }

        // Shared completion-delivery point for every path that can finish a DirectCommandRequest
        // (the worker's own normal completion, a halt purge, a shutdown purge/reject) -- see
        // DirectCommandRequest.MarshalToUiThread's own comment for why this branches.
        private void DeliverDirectCompletion(DirectCommandRequest req, string response)
        {
            if (req.OnComplete == null) return;
            if (req.MarshalToUiThread)
            {
                try { ctrl.BeginInvoke(new Action(() => req.OnComplete(response))); }
                catch { /* ctrl disposed/closing -- best-effort */ }
            }
            else
            {
                try { req.OnComplete(response); }
                catch { /* best-effort, matches every other completion path's own tolerance */ }
            }
        }

        // Called once, from WsjtxClient.cs's Closing() (via CloseComm() -> wsjtxClient.Closing()),
        // right after that method's own HaltTx() -- see finding 3's own comment above. Stops the
        // SNAPSHOT poll timer (the main source of new enqueues, e.g. SetupCq's post-QSO CALL_CQ
        // auto-resume) and permanently closes the write queue: every EnqueueDirectCommand call
        // after this point is a no-op that still calls onComplete(null), so no caller can hang
        // waiting on a completion that will never come.
        internal void ShutdownDirectCommandQueue()
        {
            _directPollTimer?.Stop();
            lock (_directQueueLock)
            {
                _directQueueShutdown = true;
                PurgeAllDirectQueues_NoLock();
            }
        }

        // Codex Audit 03 release blocker #1, 2026-08-21: HALT_TX jumping the queue via priority
        // only reorders it relative to normal-queue commands that have not been DEQUEUED yet --
        // it never removed them. A CALL_CQ/REPLY/SET_TX_ENABLED "1"/SET_TUNING "1" already sitting
        // in _directNormalQueue when the operator hits Halt was still sent right after HALT_TX
        // finished, re-arming TX moments after an emergency stop. Confirmed real: nothing in
        // EnqueueDirectCommand or the worker ever purged or invalidated a normal-queue entry.
        // Fixed here, not with a generation counter Codex's own writeup suggested: every
        // enqueue (both normal and priority) runs under the SAME _directQueueLock end to end, so
        // there is no window between "purge what's queued right now" and "HALT_TX itself becomes
        // the front of the line" for a stale TX-arm command to slip through -- nothing else can
        // be mid-enqueue while this lock is held. isTxArm marks the handful of commands that can
        // actually key the transmitter (CALL_CQ, REPLY, SET_TX_ENABLED "1", SET_TUNING "1" --
        // never SET_TX_ENABLED "0"/SET_TUNING "0", which are themselves disable/stop commands and
        // must never be purged). This does NOT reach a command already dequeued and mid-flight in
        // DirectSendCommandSafe when Halt is pressed -- that remains bounded by
        // DirectSendCommand's own connect/read timeouts (~4s worst case), the same accepted limit
        // already documented on the dispatcher's own class comment, and the separate concern
        // Codex's finding 5 raises about EngineHost's own serial control-socket accept loop.
        private void PurgePendingTxArmCommands_NoLock()
        {
            if (_directNormalQueue.Count == 0) return;
            int kept = _directNormalQueue.Count;
            var survivors = new Queue<DirectCommandRequest>(kept);
            while (_directNormalQueue.Count > 0)
            {
                var item = _directNormalQueue.Dequeue();
                if (item.IsTxArm)
                {
                    // Null response matches the existing "did not reach the engine" contract
                    // every current caller's onComplete already tolerates (see
                    // DirectSendCommandSafe's own comment).
                    DeliverDirectCompletion(item, null);
                }
                else
                {
                    survivors.Enqueue(item);
                }
            }
            while (survivors.Count > 0) _directNormalQueue.Enqueue(survivors.Dequeue());
        }

        // Enqueues one Direct WRITE command for the ordered worker to send, strictly after every
        // earlier-enqueued command has already been sent and answered (or failed) -- see the class
        // comment above. onComplete is invoked EXACTLY ONCE, always marshaled onto the UI thread
        // via ctrl.BeginInvoke, with the raw response string on success or null on ANY failure
        // (refused connection, write error, read timeout, or any other exception -- see
        // DirectSendCommandSafe's own comment) or on being purged by a halt (see
        // PurgePendingTxArmCommands_NoLock above). isPriority is for HALT_TX only. isTxArm marks a
        // command that can key the transmitter -- see PurgePendingTxArmCommands_NoLock's own
        // comment for exactly which ones and why it matters.
        private void EnqueueDirectCommand(string command, Action<string> onComplete, bool isPriority = false, bool isTxArm = false, bool marshalToUiThread = true)
        {
            var req = new DirectCommandRequest { Command = command, OnComplete = onComplete, IsTxArm = isTxArm, MarshalToUiThread = marshalToUiThread };
            lock (_directQueueLock)
            {
                // Codex Audit 03 finding 3: once ShutdownDirectCommandQueue has run, nothing new
                // gets queued at all -- the engine process is about to be (or already is) killed,
                // so there is no connection left for this command to reach. Still delivers a null
                // completion so a caller that awaits one is never left hanging.
                if (_directQueueShutdown)
                {
                    DeliverDirectCompletion(req, null);
                    return;
                }
                if (isPriority)
                {
                    // Codex Audit 03 release blocker #1: purge stale TX-arm commands under the
                    // same lock, before HALT_TX itself is enqueued -- see this class's own comment.
                    PurgePendingTxArmCommands_NoLock();
                    _directPriorityQueue.Enqueue(req);
                    // T7 fix, 2026-08-23: purging the QUEUE above only reaches commands still
                    // waiting -- a command already dequeued and blocked inside DirectSendCommand
                    // is untouched by it. Abort that in-flight command now too (see
                    // AbortInFlightDirectCommand's own comment) so the worker is free to dequeue
                    // and send THIS priority command immediately instead of waiting behind the
                    // in-flight one's own ~4s worst-case budget. isPriority is HALT_TX-only, so
                    // this only ever fires for an emergency stop, never an ordinary command.
                    AbortInFlightDirectCommand();
                }
                else
                {
                    _directNormalQueue.Enqueue(req);
                }
                if (!_directCommandWorkerStarted)
                {
                    _directCommandWorkerStarted = true;
                    // Under JimmyTests: register so a StubEngineHost teardown quiesces this
                    // worker too -- a test that drives DirectApplyStatus directly (via
                    // TestApplyDirectSnapshot) never calls ConnectDirectEngine, so this is the
                    // only place its command worker gets tracked for cleanup.
                    if (_isJimmyTestsHost)
                        lock (TestLiveDirectClients) { if (!TestLiveDirectClients.Contains(this)) TestLiveDirectClients.Add(this); }
                    _directCommandWorkerTask = System.Threading.Tasks.Task.Run(RunDirectCommandWorkerAsync);
                }
            }
            _directQueueSignal.Release();
        }

        // Found running the automated test suite, 2026-08-21: WaitAsync(), not the blocking
        // Wait() a first pass of this used -- a synchronous SemaphoreSlim.Wait() inside an
        // infinite loop permanently PINS one real thread-pool thread for as long as this
        // WsjtxClient instance lives, even while idle waiting for the next command. Harmless in
        // production (exactly one WsjtxClient instance exists for the app's whole lifetime, so
        // at most one extra parked thread), but the test suite constructs a great many
        // WsjtxClient instances across ~1000 tests, and every one that ever sends a single Direct
        // command leaves its own worker permanently blocked here -- confirmed live: enough
        // accumulate late in a full suite run to transiently starve the thread pool, delaying an
        // unrelated LATER test's own first EnqueueDirectCommand past its 3s PumpUntil timeout
        // (intermittent, not every run -- exactly the symptom of thread-pool growth lagging
        // behind a burst of demand, not a logic bug). await WaitAsync() releases the thread-pool
        // thread back to the pool while genuinely idle and resumes on whatever thread is free
        // once signaled -- strictly better with no behavior change to the ordering/exception-
        // safety guarantees this worker exists for.
        private async System.Threading.Tasks.Task RunDirectCommandWorkerAsync()
        {
            while (true)
            {
                await _directQueueSignal.WaitAsync().ConfigureAwait(false);
                // Test-only bounded teardown (Item 5): exit the loop instead of parking here
                // forever, so TestQuiesceDirectTransportAsync can await this Task's real
                // completion. Never set in production (see _directTransportQuiesced's comment).
                if (_directTransportQuiesced) return;
                DirectCommandRequest req = null;
                lock (_directQueueLock)
                {
                    if (_directPriorityQueue.Count > 0) req = _directPriorityQueue.Dequeue();
                    else if (_directNormalQueue.Count > 0) req = _directNormalQueue.Dequeue();
                }
                if (req == null) continue; // defensive only -- the semaphore count always matches enqueued items exactly
                string response = DirectSendCommandSafe(req.Command, trackForAbort: true);
                DeliverDirectCompletion(req, response);
            }
        }

        // Codex Audit 02 release blocker, 2026-08-21: wraps DirectSendCommand so a thrown
        // exception (see the class comment above -- AggregateException from ConnectAsync(...).
        // Wait(1000) on a fast refusal, or any exception from the unguarded Write/Shutdown calls)
        // can never escape as an unobserved fault on the worker's background Task, which would
        // otherwise silently kill the worker loop itself and wedge EVERY future Direct command,
        // not just the one that failed. A thrown exception becomes an ordinary null response here
        // -- exactly like every other already-expected failure mode (refused connection, read
        // timeout) already was, so no caller needs to special-case it.
        private string DirectSendCommandSafe(string command, bool trackForAbort = false)
        {
            try
            {
                return DirectSendCommand(command, trackForAbort);
            }
            catch (Exception ex)
            {
                DebugOutput($"{Time()} [DIRECT] '{command}' threw: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        // Release-blocker follow-up, 2026-08-19: guards against two overlapping SNAPSHOT polls
        // running at once now that DirectPollTick's network I/O moved off the UI thread (see its
        // own comment) -- the old fully-synchronous version got this for free (a Timer.Tick
        // handler can't be re-entered while still running), so making it async needs to
        // re-establish that same "never more than one poll in flight" invariant explicitly.
        private bool _directPollInFlight;

        // Set when a fresh snapshot was requested while a poll was already out: that poll's
        // result may predate the request, so exactly one more poll follows it. Any number of
        // requests during one poll collapse into this single flag.
        private bool _directPollAgain;

        // After a successful SET_FREQUENCY the engine already holds the new band, so ask for a
        // snapshot now instead of waiting up to a second for the poll timer -- the band-change
        // status and announcement then follow the key press immediately. Same DirectPollTick,
        // same in-flight guard: polls never overlap and results apply in order, so an older
        // snapshot cannot overwrite a newer one. The timer keeps running as the fallback.
        // UI thread only (both fields are UI-thread state).
        private void RequestDirectPollNow()
        {
            if (!_directConnected) return;
            if (_directPollInFlight) { _directPollAgain = true; return; }
            DirectPollTick();
        }

        // Incremented on every ConnectDirectEngine() call. A background poll captures this value
        // when it starts; if a NEW connection (reconnect, or the engine auto-restarting) happens
        // while that poll's network I/O is still in flight, its eventual continuation compares
        // its captured value against the current one and discards a stale result instead of
        // acting on behalf of a connection that no longer exists -- see DirectPollTick's own
        // comment for the full reasoning.
        private int _directConnectionEpoch;

        // EngineHost ownership / session identity, 2026-08-23: the per-launch token Jimmy
        // expects THIS connection's engine-host child to echo back on every SNAPSHOT (see
        // main.rs's own sessionToken JSON field). Set by ConnectDirectEngine; null/empty means
        // no authentication was requested for this connection (test-mode default -- see that
        // method's own comment) and DirectPollTick's check is skipped entirely, matching prior
        // (pre-authentication) behavior exactly for those callers. _directAuthenticated is the
        // gate TX-arming commands (DirectSendCq/DirectSendReply/DirectSetTxEnabled(true)/
        // DirectSetTuning(true)) check before sending -- see each method's own comment.
        private string _directExpectedSessionToken;
        private bool _directAuthenticated;
        private bool _directSessionAuthFailureAnnounced;

        // ── Post-Stage-12 cleanup S2 (2026-09-08): the FT8/FT4 semantic envelope
        //    (decodeSemantics / qsoTxSemantics, injected by main.rs from Nexus's own parser --
        //    see decode_semantics.rs) is a CONTRACT between this Jimmy build and its bundled,
        //    matched jimmy-engine-host.exe, not an optional extra. A released Jimmy Next ships
        //    its own engine host (Jimmy.csproj stages it into the MSI), so an authenticated
        //    snapshot that omits the envelope means the host is outdated, mismatched, or
        //    damaged. The migrated consumers still fall back to the WsjtxMessage parser
        //    (EffectiveSemantic) so the operator is not dead in the water, but that fallback
        //    must NOT be silent. This fires ONE accessible notification per EngineHost session
        //    (keyed on the session token, so a Direct reconnect to the SAME host does not
        //    re-warn but a NEW host re-checks), plus a debug line, plus running per-session
        //    counters the support ZIP picks up from the diag log. HARD failure / disabling
        //    decode is deliberately NOT done here -- deferred to after the migration is
        //    field-proven and useNexusSemantics is removed. A listening snapshot with zero
        //    recent decodes is NOT a violation (an empty decodeSemantics array is correct then).
        private string _directSemanticContractCheckedToken;
        private long _directDecodeRowsSeen;
        private long _directDecodeRowsWithSemantics;
        private long _directSemanticEnvelopeMisses;

        // Has DirectApplyStatus ever actually rendered a status once this connection came up?
        // Forces the very first poll's status through regardless of the transmitting/newBand
        // gate below (see that gate's own comment).
        private bool _directFirstStatusShown;

        // Has DirectApplyStatus resolved a real band at least once this connection? Gates the
        // one-time "pick a known band and go there" startup fallback below -- must fire at most
        // once per connect, never repeatedly if the band transiently reads as unknown again
        // later (e.g. a momentary CAT hiccup).
        private bool _directStartupBandResolved;

        // Fix, 2026-09-14: has the last-confirmed TX tone level been restored at least once this
        // connection? Gates the unconditional startup restore below -- must fire at most once per
        // connect, same "one-shot" shape as _directStartupBandResolved. Reset per connection in
        // ConnectDirectEngine.
        private bool _startupTxLevelRestored;
        // Open Spotting Network switches handed to this engine connection yet (OSN_SET).
        private bool _osnSentThisConnection;

        // 2026-09-23: has the hidden per-application Engine Host OUTPUT (render) session level
        // (ctrl.NativeEngine.EngineAudioOutputAppLevel) been applied at least once this
        // connection? ISimpleAudioVolume only has something to set once the engine host process
        // has actually opened its own render session on the device, which can lag a moment behind
        // the process starting, so ApplyEngineOutputAppLevelOnceAvailable retries each poll until
        // it succeeds once, then stops. Reset per connection in ConnectDirectEngine so a
        // restarted/relaunched engine gets this reapplied to its own fresh session. Output only:
        // see ApplyEngineOutputAppLevelOnceAvailable for why the input session is never touched.
        private bool _engineOutputAppLevelApplied;

        // Tier-confirmation redesign, 2026-09-15: the bounded-window/poll-based confirmation that
        // used to live here (ArmTierConfirmation/CheckPendingTierConfirmation/
        // _pendingTierConfirmation*/TierConfirmationWindowMs) has been retired. It existed to
        // guard against SET_TIER's "OK" meaning only "accepted", not "applied" -- traced directly
        // against the pinned Nexus source (tempo-app/src/engine.rs: Engine::set_tier is
        // synchronous and infallible; EngineHost/src/main.rs holds the engine lock across the
        // entire call before ever writing a response), that gap does not exist. DirectSetTier's
        // response now carries the resulting tier/period directly, read by EngineHost from the
        // same lock, so SetOperatingMode and DirectInitialConnect's own startup restore validate
        // it immediately instead of polling for something already known at ack time.

        // 2.0.58: the prior-session dial/band/tier to restore on startup, snapshotted on the
        // FIRST authenticated poll of this connection -- BEFORE DirectApplyStatus's own "persist
        // confirmed snapshot" block overwrites ctrl.Radio.LastDialFrequencyHz/LastBandIdx/
        // LastTier with the live current dial. The startup retune itself can be deferred for
        // several polls (it waits for a healthy CAT link -- see startupRetuneSafe), by which
        // time those settings fields no longer hold the prior session's values; the deferred
        // retune reads these captured fields instead. Reset per connection in ConnectDirectEngine.
        private bool _startupRestoreCaptured;
        private double _startupRestoreDialHz;
        private int _startupRestoreBandIdx = -1;
        private string _startupRestoreTier = "";

        // How often to ask the engine for a fresh snapshot. Cheap (one short-lived TCP
        // connection, one JSON round-trip) and independent of the FT8 slot period -- polling
        // faster than new data can arrive just re-reads the same slot's decodes, which
        // _directSeenDecodeSignatures below already dedupes for free.
        //
        // 300 ms, Nexus's own screen cadence (ui/src/api.ts subscribeSnapshot): decodes, transmit
        // state, CAT state and meters reach Jimmy within 0.3 s instead of up to 1 s (2026-11-15:
        // decodes were landing 12.25-13.75 s into the FT8 period, some after it ended). Single
        // flight like Nexus's: a tick skips while the last snapshot is still out (_directPollInFlight).
        private const int DirectPollIntervalMs = 300;

        // Every limit that used to count polls is set in time and turned into a number of polls
        // at the steady pace -- the way Nexus counts its own steady radio reads (FREQ_MISS_LIMIT)
        // and never how often its screen asks -- so changing the pace changes no behavior. A poll
        // that runs late makes a hold longer, never shorter.
        internal static int PollsFor(int milliseconds) =>
            (milliseconds + DirectPollIntervalMs - 1) / DirectPollIntervalMs;

        // The clock DirectHandlePollFailure measures with; tests move it forward.
        internal Func<DateTime> DirectClock = () => DateTime.UtcNow;

        // UDP-to-Direct parity pass, 2026-08-12: the UDP path announces "WSJT-X disconnected"
        // (Notify.Publish(ConnectionLostEvent) + a sound cue) via HeartbeatNotRecd once its own
        // heartbeat watchdog times out. DirectPollTick's failure branch below used to only log
        // to DebugOutput -- a hung-but-still-running control port produced no user-facing signal
        // at all under Direct mode. Needs 3 consecutive failed polls spanning at least 2 s (what
        // 3 failures took at the old 1 s pace) rather than announcing on the very first miss, so
        // one transient hiccup doesn't false-positive. Time, not a poll count: a hung engine makes
        // every failed poll wait out its own timeout, so a count alone would stretch with it.
        // _directLossAnnounced makes sure this fires once per loss episode.
        private const int DirectPollFailureThreshold = 3;
        private static readonly TimeSpan DirectPollFailureMinSpan = TimeSpan.FromSeconds(2);
        private DateTime _directFirstPollFailureUtc;
        private int _directConsecutivePollFailures;
        private bool _directLossAnnounced;

        // "Halt Tx when SWR > threshold" (Options > Radio, matching WSJT-X's own Radio-tab
        // safety feature), sourced from the engine's own SNAPSHOT (radio.txSwr) now that Jimmy
        // no longer runs a second, concurrent RigctldClient poll loop for this -- see
        // DirectApplyStatus's own check below. Edge-triggered (tracks the PREVIOUS poll's state)
        // so this fires HaltTx()/announces once per episode, not every tick while SWR stays high.
        private bool _swrOverThreshold;
        // Polls in a row over the limit (SwrHighCount). Halts at SwrHighReadingsToHalt, not on one.
        private int _swrHighCount;

        // Over the limit for ~1.2 s, never on one reading -- Nexus's own high-SWR cutoff
        // (Engine::observe_swr_for_cutoff) halts on two consecutive readings, and its SWR refreshes
        // about every 600 ms, so two readings are ~1.2 s. Counted in polls, not readings: at the
        // 300 ms poll each reading is seen about twice, and 4 polls always span a fresh reading.
        // A single reading caught while the radio is still powering up, or a tuner stepping, read
        // SWR 10 and 2.5 on a station whose every other over read 1.08-1.25, and each one halted a
        // QSO (KF4CCG's support reports, 2026-10-21 and 2026-11-12). A real fault stays high.
        internal static readonly int SwrHighReadingsToHalt = PollsFor(1200);

        // The next count. A normal reading resets it; so does being out of transmit and tune
        // (Nexus clears the transmit meters on unkey, so a run never spans two overs). A missing
        // reading while keyed leaves it as it was: no measurement, nothing to count either way.
        internal static int SwrHighCount(int count, bool haltEnabled, double? swr, double limit, bool keyed)
        {
            if (!haltEnabled) return 0;
            if (swr.HasValue) return swr.Value > limit ? count + 1 : 0;
            return keyed ? count : 0;
        }

        // Item 4 (2026-09-02) -- ALC lifecycle diagnostics. Jimmy holds NO ALC state of its own
        // (Alt+Q/ReportPowerSwr pulls a fresh SNAPSHOT every press and displays radio.TxAlc
        // verbatim; DirectApplyStatus never stores it), so a stuck 0.00 that a Jimmy RESTART
        // clears is not a Jimmy-side lifecycle bug -- restarting Jimmy also kills+respawns
        // jimmy-engine-host.exe, which kills its child rigctld.exe (KILL_ON_JOB_CLOSE) and starts
        // a fresh Hamlib CAT session + a fresh Nexus TX-meter round-robin. The fault lives in the
        // EngineHost->Nexus->rigctld->radio segment (consistent with the known TS-590SG shared
        // PWR/SWR/ALC CAT-meter behaviour). Until a hardware test with [ALC-DIAG] enabled pins
        // down WHERE the value goes to zero / stops refreshing, this logs the full TX-meter
        // picture Jimmy can see -- every Alt+Q, and a bounded trace across each transmit over so
        // a fresh 0.00 can be told from a value that fell and never recovered.
        private string _alcDiagLastKey;
        private int _alcDiagTxPollRun;
        private bool _alcDiagWasTransmitting;

        // Direct-mode runaway-Tx backstop, 2026-08-28 (CONFIRMED live -- HB9TIH then NE5L, same
        // session): count of completed transmit overs observed while Jimmy has NO call in
        // progress and is in LISTEN mode (not calling CQ). The engine's own QSO sequencer can
        // keep re-sending an RR73 every slot after Jimmy has cleared callInProg -- if the worked
        // station never cleanly hears it, or after an engine restart / a SET_TX_ENABLED 0 that
        // never landed on a flaky control link. The FIRST such over is tolerated (it can be the
        // legitimate final RR73 finishing in the poll after callInProg was cleared); the SECOND
        // means the engine re-keyed entirely on its own -> halt it the same way Escape does.
        // Reset whenever a real contact is in progress again (or the mode is no longer LISTEN).
        private int _directOrphanTxOvers;

        // "Finishing" state, 2026-08-31 (revised runaway design). When Jimmy logs a QSO on the
        // first RR73/73 and clears callInProg, the engine (Nexus) is still in its own
        // State::Confirming: it OWNS the legitimate closing exchange -- it re-sends RR73 to this
        // station while the station repeats its R-report ("DX repeated their report -> re-sending
        // our closing over", qso.rs), stops the moment that station sends its own 73/RR73/RRR,
        // and bounds a purely SILENT tail with its own wall-clock Tx watchdog (Jimmy passes
        // --tx-watchdog-min = ceil((RepeatLimit + 2) * 30s), 2-11 min; evaluated by Nexus on
        // every TX over and NOT reset during a Confirming tail, so it reliably fires). Jimmy's
        // only job here is to NOT sever that tail with its own 2-over orphan halt.
        //   _finishingCall -- the just-logged station whose RR73/73 closing overs must not be
        //                     counted as orphans; null = not finishing. Set on a real logged
        //                     completion; cleared by that station's own 73/RR73/RRR decode, a new
        //                     contact (SetCallInProg non-null), any EndContact reason other than
        //                     Completed, HaltTx, or a reconnect.
        private string _finishingCall;

        // The just-logged QSO's closing over (73 / RR73) is still due or going out (operator,
        // 2026-10-05, W0YRE: Smart Mode's call to AD9GE was sent 1 s into our 73 and replaced
        // it). Set at a logged completion; cleared when a transmission ends, by a Halt, or once
        // a period and a little more pass with none started (the engine had nothing more to
        // send). While set, a Smart Mode start waits (ServicePendingAutoStart) -- held, not dropped.
        private DateTime? _closingOverDueUntilUtc;
        private bool ClosingOverPending =>
            _closingOverDueUntilUtc != null && (transmitting || DateTime.UtcNow < _closingOverDueUntilUtc.Value);

        // Call CQ after a contact (2026-11-18, KF4CCG report): Call CQ is Nexus's CQ run
        // (EngineHost call_cq_outside_contest), and starting it replaces the engine's contact --
        // so CALL_CQ waits until our closing RR73/73 has gone out: the engine has nothing left
        // to send (Qso.TxNow empty; Nexus clears it once the closing over is keyed) and is not
        // transmitting. As WSJT-X, which returns to Tx 6 after the 73 is sent. Cancelled by a
        // Halt, by leaving Call CQ, or by a new contact. The give-up time only guards against a
        // closing over that never goes out (logged; CQ then starts anyway rather than never).
        private bool _cqResumePending;
        private DateTime _cqResumeGiveUpUtc;

        private void ScheduleCqResumeAfterClosingOver()
        {
            _cqResumePending = true;
            _cqResumeGiveUpUtc = DateTime.UtcNow.AddMilliseconds(3 * (trPeriod ?? DefaultTrPeriodMs(mode)) + 3000);
            DebugOutput($"{Time()} [DIRECT] Call CQ resumes once the closing over has gone out");
        }

        private void CheckCqResumeAfterClosingOver(string engineTxNow)
        {
            if (!_cqResumePending) return;
            if (txMode != TxModes.CALL_CQ || callInProg != null)
            {
                _cqResumePending = false;
                return;
            }
            if (transmitting) return;
            bool closingOverOut = string.IsNullOrEmpty(engineTxNow);
            if (!closingOverOut && DateTime.UtcNow < _cqResumeGiveUpUtc) return;
            _cqResumePending = false;
            DebugOutput(closingOverOut
                ? $"{Time()} [DIRECT] closing over sent -- Call CQ resumes"
                : $"{Time()} [DIRECT] closing over still queued ('{engineTxNow}') after the wait -- Call CQ resumes anyway");
            TestCqResumeStarts++;
            SetupCq(true);
        }
        internal int TestCqResumeStarts { get; private set; }

        internal void CancelCqResume() => _cqResumePending = false;

        // Test hooks: TestSetCqResume puts the resume in the state ScheduleCqResumeAfterClosingOver
        // leaves it; TestCheckCqResume runs one poll's check and says whether CQ was started.
        internal void TestSetCqResume(DateTime giveUpUtc, bool tx, TxModes mode)
        {
            _cqResumePending = true;
            _cqResumeGiveUpUtc = giveUpUtc;
            transmitting = tx;
            txMode = mode;
        }
        internal bool TestCqResumePending => _cqResumePending;
        internal void TestCheckCqResume(string engineTxNow, bool tx)
        {
            transmitting = tx;
            CheckCqResumeAfterClosingOver(engineTxNow);
        }

        // Operator finding, 2026-09-13 (CT2HEX/LX1TI live session): _finishingCall had NO
        // expiration -- it protected the engine's legitimate closing-tail repeats forever,
        // however long that took. That is right for the REAL closing tail (bounded by Nexus's
        // own wall-clock watchdog, per _finishingCall's own comment), but a station's radio can
        // also spontaneously re-transmit its own OLD closing message minutes after the contact
        // is long done and gone quiet -- a wholly separate, later event, not part of the
        // original tail. Because that decode still matches _finishingCall (never cleared, since
        // the station never sent anything more to clear it), it was exempted from the runaway
        // backstop just the same, letting Jimmy answer it with a fresh RR73 with NO safety net,
        // indefinitely, every time it happened.
        // Fix: cap how many orphaned overs the exemption can protect for ONE finishing episode
        // (MaxFinishingTailExemptedOvers, incremented only at the transmitting-just-ended edge,
        // mirroring how _directOrphanTxOvers itself only counts at that same edge -- never on
        // every poll a matching decode happens to be in view). Once the cap is spent, ANY further
        // repeat to that station -- whether five seconds or five minutes later -- is treated as a
        // genuine orphan by the ordinary counter above, which itself still tolerates one more
        // before halting and announcing on the second. Reset alongside _finishingCall itself
        // (both set and cleared) so a fresh finishing episode always gets its own full allowance.
        private int _finishingTailExemptedOvers;
        private const int MaxFinishingTailExemptedOvers = 1;

        // The just-logged station last heard repeating its report, and the slot it was heard in
        // (ProcessDecodeMsg's closingRepeat). One RR73 answering it is the closing exchange the
        // way Nexus and WSJT-X run it -- one answer per repeat heard -- never a runaway; the
        // answer uses the repeat up. Unanswered within MaxClosingRepeatSlots, it lapses.
        // Our new over opens a contact (grid or bare calls, no report, roger or sign-off) with a
        // station already logged this band and mode: noted, so its report back is the new
        // contact, not a repeat from the old one (WsjtxClient.cs, _calledAgainSinceLogged).
        private void NoteCallAgainAfterLogged(SemanticDecode tx, string engineDxcall)
        {
            if (tx == null || tx.IsCq || tx.IsReport || tx.IsRReport || tx.IsRrr || tx.IsRr73 || tx.Is73) return;
            string to = !string.IsNullOrEmpty(engineDxcall) ? engineDxcall : tx.To;
            if (string.IsNullOrEmpty(to) || !logList.Contains(to)) return;
            if (_calledAgainSinceLogged.Add(to))
                DebugOutput($"{Time()} '{to}' already logged; calling it again opens a new contact");
        }

        private string _closingRepeatCall;
        private ulong? _closingRepeatSlot;
        private const ulong MaxClosingRepeatSlots = 3;

        // KT7AZ, 2026-10-01: the just-worked station's late RR73/RRR (it missed our 73), and the
        // slot it was heard in. Nexus answers it with ONE more 73 (its RecentPartner memory --
        // WSJT-X mainwindow.cpp:6369, "a late RR73/RRR earns the 73"), after Finishing has
        // already ended on that very RR73. That one answering 73 is the contact, not an orphan;
        // the answer uses it up.
        private string _lateCloseCall;
        private ulong? _lateCloseSlot;

        // Live-radio audit fix, 2026-09-08 (Problem 1 / KB2SLO). Nexus can decode the DX's
        // closing RR73 at the LEADING EDGE of one of Jimmy's own TX slots: it advances qso.txNow
        // to the closing "73" and Jimmy's level-triggered completion block logs + clears
        // callInProg MID-transmission. The very RR73 that completed the QSO is ALSO the DX's own
        // signoff decode, and it used to clear _finishingCall in the SAME poll tick -- before any
        // engine closing over had gone out. That, plus the in-flight slot's own tail counting as
        // orphan #1, let Nexus's one legitimate closing 73 become orphan #2 and falsely halt.
        //   PART A -- _finishingCallSetThisPoll: the DX-signoff-decode clear in DirectApplyDecodes
        //     is skipped for the one poll tick in which DirectApplyStatus set _finishingCall
        //     (same snapshot: Status runs, then Decodes). A genuine post-completion signoff from
        //     the DX on a LATER poll still clears it normally. Reset at the top of every
        //     DirectApplyStatus so it is strictly per-poll.
        private bool _finishingCallSetThisPoll;
        //   PART B -- _directOrphanExemptSlot: when EndContact(Completed) runs while
        //     radio.Transmitting is true, the engine slot that is still on the air is recorded
        //     here. The FIRST transmitting->false edge after that (the end of that same in-flight
        //     slot -- FT8 always has an RX gap after a TX slot, so it is genuinely the next edge)
        //     is exempted from the orphan counter, honoured only when the ended slot matches
        //     (== or ==+1, the counter may tick at the period boundary). One-shot: consumed on
        //     that first edge whether or not it matched; also cleared on a new contact / reset /
        //     reconnect. The genuine runaway backstop (two orphan overs, no contact, no
        //     finishing) is unchanged.
        private ulong? _directOrphanExemptSlot;

        // KF4CCG race, 2026-08-29 (CONFIRMED live): bounds how many extra polls the Is73orRR73
        // completion branch (DirectApplyStatus) will HOLD callInProg while LogQso() keeps failing
        // because the DX's roger-report decode has not been ingested into allCallDict yet -- the
        // engine's Qso.TxNow flips to the final RR73 in the same ~1s poll the roger first decodes,
        // and status is applied before decodes. The roger normally lands later in that same tick,
        // so the very next poll succeeds; the cap only matters for a genuinely one-sided exchange
        // where the DX never actually reports. Reset on any callInProg transition (SetCallInProg)
        // and on a successful teardown.
        private int _directRr73LogRetries;
        private static readonly int MaxDirectRr73LogRetries = PollsFor(4000);   // ~4 s

        // Audit finding, 2026-08-30: the parallel Is73orRR73 hold for a FAILED local logbook
        // write (Finding 2, 2.0.45) had no bound at all. A locked / full / unavailable SQLite
        // file made LogQso() fail every ~1s poll, holding callInProg indefinitely -- which (a)
        // neutralizes BOTH fast Tx backstops (the _directOrphanTxOvers runaway catcher resets
        // while callInProg != null; DiscardCall() can't fire because RequestLog already
        // CancelDiscardCall()'d), leaving only the 2-11 min engine wall-clock watchdog to stop
        // a final RR73 the DX keeps triggering, and (b) re-published the "NOT saved" error
        // every poll (that policy has no throttle). Bounded here: ~10 polls (~10s) covers the
        // common transient lock (a VSS backup snapshot, an on-access AV scan) -- the 2.0.45
        // benefit -- then gives up, tears the QSO down (re-arming the orphan backstop and
        // ending the retry) with one final "still not saved" notice. Chosen short on purpose:
        // during the hold, if the DX keeps triggering the final RR73, that's unsolicited TX
        // with the fast backstops disabled, so the worst-case exposure is ~1 over rather than
        // the minutes the engine watchdog would otherwise allow. CheckLateLog still retries the
        // write if the DX later re-sends a 73/RR73; a longer outage or a permanent failure
        // (disk full) loses the contact regardless of how long we hold. Reset like
        // _directRr73LogRetries.
        private int _directWriteFailRetries;
        private static readonly int MaxDirectWriteFailRetries = PollsFor(10000);   // ~10 s

        // T17 fix, 2026-08-23: what Jimmy last actually commanded via SET_FREQUENCY's own
        // sideband argument (WsjtxClient.BandAudio.cs's RetuneBand, on CONFIRMED success only --
        // see that method's own DirectSetFrequency completion callback) -- compared every poll
        // against the rig's own CAT readback (radio.RigMode) below. Null until the first
        // confirmed retune this session; a null readback or null commanded value never fires a
        // mismatch (nothing to compare yet).
        internal string _lastCommandedSideband;
        private bool _sidebandMismatchAnnounced;
        // CAT mode command/readback correlation, 2026-08-23 (independent audit finding): WHEN
        // _lastCommandedSideband was last actually set, paired with it (RetuneBand's own
        // completion callback below sets both together, never one without the other). The
        // mismatch check gives the physical rig this long to catch up (relay switching/CAT
        // mode-set propagation) before comparing at all -- a freshly confirmed retune's very
        // next poll, arriving well inside normal transition latency, must not be compared
        // against a readback that simply hasn't caught up yet. Not an "epoch"/generation counter
        // -- RetuneBand's existing `_pendingBandIdx != targetIdx` supersession guard already
        // ensures an older, since-superseded retune's delayed completion callback returns before
        // ever reaching the `_lastCommandedSideband = sideband` assignment, so this field is
        // already always the newest confirmed request; this timestamp only rate-limits how soon
        // readback comparison starts trusting a genuine mismatch as real.
        private DateTime? _lastCommandedSidebandChangedUtc;
        private static readonly TimeSpan SidebandMismatchGraceWindow = TimeSpan.FromSeconds(3);
        // How many CONSECUTIVE polls (after the grace window above has already elapsed) must
        // keep agreeing on a real mismatch before DirectApplyStatus reconciles Jimmy's own
        // _lastCommandedSideband to match the rig's actual reported mode -- see that check's own
        // comment for why this exists (stop warning forever) and why it requires sustained
        // agreement, not a single reading (a stale/transient readback must not overwrite the
        // newest requested state on its own).
        private static readonly int SidebandReconcileAfterConsecutiveMismatches = PollsFor(5000);   // ~5 s
        private int _sidebandMismatchStreak;
        private string _lastCwRadioMode;   // the mode expected of the radio in CW; null in other modes

        // Normalizes both sides to a simple USB/LSB substring check rather than an exact string
        // match -- a real rig's own CAT-reported mode word varies by backend/model (e.g.
        // "PKTUSB"/"PKTLSB", "USB-D", "DATA-U"), so this tolerates that vocabulary instead of
        // false-positiving on every rig that doesn't echo back the bare literal "USB"/"LSB".
        // Returns true (a real mismatch) when the readback contains NEITHER substring too --
        // that means the rig reports being in some other mode entirely (FM/CW/etc.), not a
        // sideband naming variant, which is just as wrong for FT8/FT4 as the opposite sideband.
        internal static bool RigModeMismatchesCommandedSideband(string commandedSideband, string rigMode)
        {
            if (string.IsNullOrEmpty(commandedSideband) || string.IsNullOrEmpty(rigMode)) return false;
            // CW: the radio's own normal CW, CW-U by another name (Nexus's modeFamily).
            if (commandedSideband == "CW")
                return Array.IndexOf(new[] { "CW", "CW-U", "CWU" }, rigMode.Trim().ToUpperInvariant()) < 0;
            bool rigReportsLsb = rigMode.IndexOf("LSB", StringComparison.OrdinalIgnoreCase) >= 0;
            bool rigReportsUsb = rigMode.IndexOf("USB", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!rigReportsLsb && !rigReportsUsb) return true;
            bool commandedLsb = commandedSideband.Equals("LSB", StringComparison.OrdinalIgnoreCase);
            return commandedLsb ? !rigReportsLsb : !rigReportsUsb;
        }

        // "Radio CAT link lost"/recovered -- was RigctldClient.PollOnce's own connection-health
        // check (Controller.cs's old ApplyRadioPollResult, retired 2026-08-20); now sourced from
        // the engine's own SNAPSHOT (radio.catOk/catDetail -- tempo-app/src/dto.rs's RadioStatus.
        // cat_ok), which reports the SAME underlying CAT health more directly than a second,
        // concurrent rigctldClient ever could. null = engine start value / not applicable
        // (VOX, no CAT configured) -- distinguished from a real Some(true)/Some(false) reading
        // so this doesn't fire on startup or misreport a VOX-only station as a lost CAT link.
        private bool? _lastCatOk;

        // Session-scoped latch, hardened 2026-09-02 (2.0.58): true once a genuine CAT outage
        // (radio.CatOk == Some(false)) has been observed at any point this Jimmy session. A
        // Direct transport/engine reconnect resets _lastCatOk to null (ConnectDirectEngine), so
        // without this latch the first healthy reading AFTER a reconnect-that-followed-an-outage
        // looks identical to a clean startup and the "Radio CAT link restored" notification is
        // silently skipped -- exactly what 2.0.57 hardware testing hit. DELIBERATELY NOT reset
        // on a Direct reconnect (see ConnectDirectEngine): the outage was real and the operator
        // is still owed the recovery announcement once CAT actually comes back. Only a full
        // process restart clears it.
        private bool _catOutageObservedThisSession;

        // Diagnostics only (2.0.59): wall-clock of the last observed CAT-down edge, so the diag
        // log can report how long CAT stayed down as Jimmy actually saw it (down edge -> the
        // snapshot poll that first reports cat_ok true again -> the recovery announcement, which
        // is published on that same tick). Jimmy polls the EngineHost snapshot ~1 Hz; it has no
        // visibility into Nexus/Hamlib's own circuit-breaker retry schedule (2s/4s/8s/16s/30s...),
        // so the gap between the physical radio becoming CAT-ready and the next breaker retry is
        // NOT observable here without changing Nexus. This timestamp bounds the total only.
        private DateTime? _catLostAtUtc;

        // Fake It split (Nexus 1.18): when the radio does not go back to the operating frequency
        // after an over, the engine says so in the CAT status text ("Fake It split: the radio
        // did not go back to ..."), with the CAT link itself still up. That note is announced
        // ONCE while it stands. What was announced is remembered as the note's own text PAIRED
        // with the snapshot's per-launch SessionToken, and is DELIBERATELY NOT reset on a Direct
        // reconnect (see ConnectDirectEngine): the C# connection restarting is not a new
        // failure. The note going away (the engine got the dial back, or CAT status moved on)
        // clears it, so the same thing happening again later is announced again.
        internal const string FakeItNotePrefix = "Fake It split:";
        private string _lastAnnouncedFakeItNote;
        private string _lastAnnouncedFakeItEpisodeToken;

        // Starts polling the engine host's control port directly. Call once the engine host
        // process is known to be starting -- there is no socket to "open" here at all, every
        // request is its own short-lived TCP connection, matching the control server's own
        // one-connection-per-command shape.
        //
        // UDP transport cleanup, 2026-08-18: this used to open with a defensive CloseAllUdp()
        // call ("tear down any UDP socket left over from a PRIOR UDP-mode session before Direct
        // mode starts"), back when ConnectNativeEngine/UdpLoop (WsjtxClient.Protocol.cs) could
        // still open a real UDP socket under TestModeGuard.IsTestMode. Both are deleted now (the
        // Direct-based replay harness, JimmyDirectReplay.py, replaced the UDP one), along with
        // WsjtxProtocolAdapter and CloseAllUdp itself -- there is no longer any UDP socket this
        // method could ever need to tear down, in production or in test mode.
        // expectedSessionToken: the token this SAME session passed to NativeEngineClient.Launch()
        // as --session-token, so DirectPollTick can refuse to trust a SNAPSHOT that didn't come
        // from the child THIS call actually launched (stale/orphan process left bound to the
        // fixed control port -- see DirectPollTick's own comment for the full reasoning).
        // Defaults to null: the many existing JimmyTests.cs call sites that construct a
        // WsjtxClient and drive it directly (StartStubEngineHostWithResponses etc.) never
        // launched a real child and have no token to expect, so they get the pre-authentication
        // behavior unchanged -- only Controller.cs's real ApplyEngineMode call site supplies one.
        public void ConnectDirectEngine(string myCallIn, string myGridIn, string expectedSessionToken = null)
        {
            myCall = string.IsNullOrWhiteSpace(myCallIn) ? null : myCallIn.Trim().ToUpperInvariant();
            myGrid = myGridIn;
            _directConnectionEpoch++;
            _directExpectedSessionToken = expectedSessionToken;
            _directAuthenticated = string.IsNullOrEmpty(expectedSessionToken);
            _directSessionAuthFailureAnnounced = false;
            // Codex Audit 03 finding 3, 2026-08-21: a write queued for the PRIOR connection (the
            // engine host that just crashed/restarted, or the session being torn down for a
            // deliberate reconnect) does not belong to this new one -- purge it rather than
            // letting the worker send it to the freshly (re)started engine process. Does not set
            // _directQueueShutdown: this is a reconnect, not a close, so new commands must keep
            // being accepted for the session about to start below.
            lock (_directQueueLock) { PurgeAllDirectQueues_NoLock(); }
            _directPollInFlight = false;
            _directPollAgain = false;
            _directSeenDecodeSignatures.Clear();
            _directLastSlotSeen = 0;
            _directFirstStatusShown = false;
            _directStartupBandResolved = false;
            _startupTxLevelRestored = false;
            _osnSentThisConnection = false;
            _engineOutputAppLevelApplied = false;
            _houndSentThisConnection = false;   // a restarted engine comes up with Hound off
            _startupRestoreCaptured = false;
            _startupRestoreDialHz = 0;
            _startupRestoreBandIdx = -1;
            _startupRestoreTier = "";
            _directConsecutivePollFailures = 0;
            _directLossAnnounced = false;
            _swrOverThreshold = false;
            _swrHighCount = 0;
            _directOrphanTxOvers = 0;
            _directRr73LogRetries = 0;
            _directWriteFailRetries = 0;
            _finishingCall = null;
            _finishingTailExemptedOvers = 0;
            _finishingCallSetThisPoll = false;
            _directOrphanExemptSlot = null;
            if (_lastCatOk == false || _catLostAtUtc.HasValue)
                DebugOutput($"{Time()} [CAT-DIAG] Direct reconnect clearing the live CAT latch while CAT was down " +
                    $"(prevLatch={(_lastCatOk?.ToString() ?? "null")}); the next cat_ok=true will be reported as a post-reconnect recovery");
            _lastCatOk = null;
            // NOTE: _catOutageObservedThisSession is DELIBERATELY NOT reset here -- a Direct
            // transport reconnect does not un-happen an earlier real CAT outage, and the
            // operator is still owed the "Radio CAT link restored" announcement once CAT comes
            // back. See that field's own comment.
            // NOTE: _lastAnnouncedFakeItNote / _lastAnnouncedFakeItEpisodeToken are
            // DELIBERATELY NOT reset here -- a Direct transport reconnect is not a new Fake-It
            // restore episode, and the engine keeps the same unresolved episode (same id +
            // session token) alive across it. Resetting them would re-announce the SAME
            // still-unresolved episode on the first post-reconnect snapshot. A genuinely new
            // episode carries a different id (or a new EngineHost a different token), so
            // keeping the last-announced identity is safe.
            _lastCommandedSideband = null;
            _lastCommandedSidebandChangedUtc = null;
            _sidebandMismatchAnnounced = false;
            _sidebandMismatchStreak = 0;
            _directConnected = true;
            RefreshProtocolStatus();
            // Nexus's own FT dials for each band (2026-12-26), asked before anything picks a band.
            EnqueueDirectCommand("FT_BANDPLAN", ApplyNexusFtBandPlan);
            // UDP-to-Direct parity pass, 2026-08-12: a stale bandIdx/lastDialFrequency surviving
            // from a PRIOR connection could make _directStartupBandResolved's own "band still
            // unknown, pick a fallback and retune" check above see a non-null bandIdx and skip
            // itself, even though nothing in this new connection has actually confirmed a real
            // band yet. Same "fresh connection = clean slate" reasoning as timeOffsets below.
            bandIdx = null;
            lastDialFrequency = null;
            // Found in the Direct-engine-path review, 2026-08-12: a reconnect (operator
            // relaunch, or the engine auto-restarting after a crash -- see DirectPollTick's own
            // comment) left stale pre-disconnect DT samples sitting in timeOffsets, which the
            // next period boundary would then average together with fresh post-reconnect
            // decodes as if they were one continuous measurement. A fresh connection is a clean
            // slate for clock-offset tracking, same as _directLastSlotSeen/
            // _directSeenDecodeSignatures just above already are for decode tracking.
            // _clockWasAcceptable resets to null (not false or true): the clock's condition
            // under THIS connection genuinely hasn't been measured yet, so the very next real
            // evaluation is free to announce either way without being compared against a
            // possibly-stale assumption carried over from before the reconnect.
            timeOffsets.Clear();
            timeOffset = 0;
            _clockWasAcceptable = null;
            _directAudioStartUtc = DateTime.UtcNow;
            _timeOffsetsFromPartialPeriod = false;
            _recentDt.Clear();
            _nexusClock = null;
            opMode = OpModes.ACTIVE;
            // jimmy-engine-host itself always starts a fresh session hardcoded to Tier::Ft8
            // (main.rs's own startup set_tier call) -- match that here so this tracked value
            // (there is no server read-back; see DirectApplyStatus's own comment on why this is
            // tracked optimistically) starts in sync. SetOperatingMode/DirectSetTier update it
            // from here on whenever the operator actually switches modes.
            this.mode = "FT8";

            if (_directPollTimer == null)
            {
                _directPollTimer = new System.Windows.Forms.Timer { Interval = DirectPollIntervalMs };
                _directPollTimer.Tick += (s, e) => DirectPollTick();
            }
            _directTransportQuiesced = false;
            _directPollTimer.Start();
            if (_isJimmyTestsHost)
                lock (TestLiveDirectClients) { if (!TestLiveDirectClients.Contains(this)) TestLiveDirectClients.Add(this); }
            DebugOutput($"{Time()} [DIRECT] connected -- polling control port {_directControlPort} every {DirectPollIntervalMs}ms");
        }

        public void DisconnectDirectEngine()
        {
            _directPollTimer?.Stop();
            _directConnected = false;
            RefreshProtocolStatus();
            // S2 (2026-09-08): leave the semantic-envelope coverage tally in the diag log so a
            // support ZIP shows whether the Nexus semantic path was actually feeding Jimmy this
            // session (decodeRowsWithSemantics / decodeRowsSeen should be ~1.0 with a matched host).
            if (_directDecodeRowsSeen > 0 || _directSemanticEnvelopeMisses > 0)
                DebugOutput($"{Time()} [DIRECT] semantic-envelope session tally: decodeRowsSeen={_directDecodeRowsSeen}, " +
                            $"decodeRowsWithSemantics={_directDecodeRowsWithSemantics}, contractViolationsDetected={_directSemanticEnvelopeMisses}");
            // Codex Audit 03 finding 3, 2026-08-21: same reasoning as ConnectDirectEngine's own
            // purge (this is always called immediately before it, at the one real call site,
            // Controller.cs's reconnect sequence) -- belt and braces in case that ever changes.
            lock (_directQueueLock) { PurgeAllDirectQueues_NoLock(); }
        }

        // Release-blocker follow-up, 2026-08-19: root-caused live (temporary instrumentation,
        // since removed) a genuine, sustained keyboard/focus lockup reported on a real fresh
        // install -- NOT a hotkey-recognition bug (ProcessCmdKey correctly saw every posted key,
        // no exception anywhere in the key-handling path) and NOT a foreground/focus problem
        // (GetForegroundWindow()/GetGUIThreadInfo both showed real, stable foreground and focus
        // throughout the stuck window, measured independently of Jimmy's own state). The actual
        // cause: DirectSendCommand's `connectTask.Wait(1000)` (below) is a genuinely BLOCKING
        // wait, and this method used to call it synchronously, directly on the UI thread, from
        // a System.Windows.Forms.Timer.Tick handler (Timer.Tick always fires on the UI thread).
        // DirectSendCommand's own comment assumed "on loopback, 'nothing listening' refuses the
        // connection almost instantly" -- measured directly (a standalone TcpClient.ConnectAsync
        // against this exact closed port, same code path): that assumption is WRONG on at least
        // some real Windows machines -- the actual connection-refused resolution took ~2 seconds,
        // well past the 1000ms wait budget, so `Wait(1000)` never once saw the real result within
        // budget and always burned the FULL second. Since DirectPollIntervalMs is also 1000ms,
        // the timer fired again almost immediately after each blocking wait ended, leaving the UI
        // thread blocked nearly continuously -- for as long as the engine was never actually
        // running and listening on the control port, which is exactly the "not configured yet"
        // first-run state (and any other state where the engine isn't up). A UI thread that's
        // blocked ~100% of the time still paints its last frame and still answers an occasional
        // WM_NULL ping between blocks (so Process.Responding can still read true), but has almost
        // no time left to pump real keyboard/mouse/WM_CLOSE messages -- exactly the reported
        // symptom (arrow keys not advancing, Tab not moving focus, Alt+F4 not closing) with no
        // exception, no crash, and no foreground/focus anomaly to find, because there wasn't one.
        //
        // Fix: do the actual network I/O (DirectSendCommand + JSON parse) on a background Task,
        // never on the UI thread, however long it genuinely takes -- then marshal only the
        // (already-computed) result back via BeginInvoke to do the real state updates/UI work,
        // matching the exact pattern Controller.ApplyEngineMode already uses for Launch(). This
        // is now the ONLY place SNAPSHOT is polled automatically/unconditionally (every other
        // DirectSendCommand caller is a one-off, operator-triggered command, e.g. a button press
        // or hotkey, where a bounded synchronous wait is an accepted, already-documented
        // tradeoff, not a repeating every-second UI-thread stall) -- so this is the one call site
        // that actually needed to change.
        //
        // _directPollInFlight guards against a second poll starting while a slow one is still
        // out (the old synchronous version got this for free; Timer.Tick can't re-enter itself).
        // _directConnectionEpoch guards against a stale poll's result being applied after a
        // reconnect happened while it was still in flight.
        private void DirectPollTick()
        {
            if (!_directConnected || _directPollInFlight) return;
            _directPollInFlight = true;
            int epoch = _directConnectionEpoch;

            _directLastPollTask = System.Threading.Tasks.Task.Run(() =>
            {
                DirectSnapshot snap = null;
                string failMessage = null;
                string pollNote = null;
                try
                {
                    // The kept-open poll (measured against the one-connection-per-poll way on
                    // testers' computers, 2026-12-06/07: less work, nothing lost). Only with the
                    // engine this session launched (never a test stub). If it fails while a
                    // one-shot poll works, the one-shot way is used until the next engine
                    // connection.
                    if (_pollStreamOffEpoch != epoch) _pollStreamOffReason = null;
                    bool newWay = !string.IsNullOrEmpty(_directExpectedSessionToken) && _pollStreamOffReason == null;
                    if (newWay)
                    {
                        string streamFail = null;
                        for (int attempt = 0; attempt < 2 && snap == null; attempt++)
                        {
                            try { snap = DirectPollStream(epoch); }
                            catch (Exception ex) { streamFail = ex.Message; ClosePollStream(); }
                        }
                        if (snap == null)
                        {
                            snap = DirectPollOldWay(out failMessage);
                            if (snap != null)
                            {
                                _pollStreamOffReason = streamFail ?? "no answer";
                                _pollStreamOffEpoch = epoch;
                                pollNote = $"[DIRECT] SNAPSHOT poll: kept-open way failed ({_pollStreamOffReason}), one-shot way until the next engine connection";
                            }
                        }
                    }
                    else
                    {
                        ClosePollStream();
                        snap = DirectPollOldWay(out failMessage);
                    }
                }
                catch (Exception ex)
                {
                    // Best-effort, matches the UDP path's own tolerance for a transient miss --
                    // the engine host restarting (auto-restart on crash) just means the next
                    // poll's connection attempt fails until it's back up, not a fatal error here.
                    failMessage = ex.Message;
                }

                ctrl.BeginInvoke(new Action(() =>
                {
                    _directPollInFlight = false;
                    if (pollNote != null) DebugOutput($"{Time()} {pollNote}");
                    // A fresh snapshot was requested while this one was out: queue exactly one
                    // more poll, to run after this result has been applied.
                    if (_directPollAgain)
                    {
                        _directPollAgain = false;
                        ctrl.BeginInvoke(new Action(DirectPollTick));
                    }
                    // Superseded by a disconnect or a fresh reconnect while this poll was still
                    // running -- this result belongs to a connection that's no longer current;
                    // the new/absent connection's own state is authoritative now, not this.
                    if (!_directConnected || epoch != _directConnectionEpoch) return;

                    if (failMessage != null)
                    {
                        DebugOutput($"{Time()} [DIRECT] SNAPSHOT poll failed: {failMessage}");
                        DirectHandlePollFailure();
                        return;
                    }

                    DirectPollSucceeded();

                    // Independent audit finding, 2026-08-23 (EngineHost ownership / session
                    // identity, HIGH PRIORITY): a real, well-formed SNAPSHOT response alone used
                    // to be trusted unconditionally -- but a TCP connection to port 58239
                    // reaching a real process proves nothing about WHICH process. A stale/orphan
                    // jimmy-engine-host.exe left running from a prior session (crash without
                    // clean exit, or -- before the fail-closed bind fix -- a second instance that
                    // silently kept running hardware while a NEW child's own bind failed) can
                    // answer exactly like the real one. See ConnectDirectEngine's own comment for
                    // where _directExpectedSessionToken comes from. Treated exactly like a failed
                    // poll (DirectHandlePollFailure, no DirectApplyStatus/Decodes) when it
                    // doesn't match -- this snapshot's data is never trusted or acted on, and
                    // NegoState is never promoted to RECD, so nothing downstream can consider
                    // Direct connected on the strength of an unauthenticated response. Empty
                    // _directExpectedSessionToken (test mode / a caller that didn't request
                    // authentication -- see ConnectDirectEngine) skips this check entirely,
                    // matching prior behavior for those callers exactly.
                    if (!string.IsNullOrEmpty(_directExpectedSessionToken) &&
                        !string.Equals(snap.SessionToken, _directExpectedSessionToken, StringComparison.Ordinal))
                    {
                        if (!_directSessionAuthFailureAnnounced)
                        {
                            _directSessionAuthFailureAnnounced = true;
                            // Real-launch-failure root cause, 2026-08-24: a completely empty/
                            // absent sessionToken (and no pid, still its int default 0) is NOT
                            // the same evidence as a real, different, non-empty token -- the
                            // former is exactly what an EngineHost binary built BEFORE this
                            // feature existed reports (main.rs's own sessionToken/pid fields are
                            // injected into the SNAPSHOT JSON only by a build that has them at
                            // all; an older jimmy-engine-host.exe simply omits both, which
                            // deserializes to SessionToken=null/Pid=0, not to some OTHER real
                            // value). Confirmed live: a freshly-launched child (nothing else was
                            // running beforehand) hit this exact branch because the deployed
                            // jimmy-engine-host.exe on disk predated --session-token support --
                            // the ORIGINAL single message here ("close any stale jimmy-engine-
                            // host.exe process") is actively WRONG guidance in that situation
                            // (there is no stale process to close; the running one IS the one
                            // this session launched, it just doesn't speak this protocol yet).
                            // Only the genuinely-ambiguous case (a real, non-empty, merely
                            // DIFFERENT token -- meaning some other real process, with its own
                            // real launch/token, is answering) still gets that specific advice.
                            bool likelyOutdatedBinary = string.IsNullOrEmpty(snap.SessionToken) && snap.Pid == 0;
                            string detail = likelyOutdatedBinary
                                ? "the native engine (jimmy-engine-host.exe) did not report a session identity at all -- it is likely an outdated build from before this Jimmy version. Rebuild/redeploy jimmy-engine-host.exe."
                                : "the control port answered from an unexpected process, not the one this session launched -- not treated as connected. Close any stale jimmy-engine-host.exe process (Task Manager) and restart Jimmy.";
                            DebugOutput($"{Time()} [DIRECT] SNAPSHOT session token mismatch (expected a token from this session's own launch, got '{snap.SessionToken}', reported pid={snap.Pid}, likelyOutdatedBinary={likelyOutdatedBinary}) -- not treated as connected");
                            Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Native engine", detail));
                        }
                        _directAuthenticated = false;
                        DirectHandlePollFailure();
                        return;
                    }
                    _directSessionAuthFailureAnnounced = false;
                    if (!_directAuthenticated)
                    {
                        _directAuthenticated = true;
                        DebugOutput($"{Time()} [DIRECT] session authenticated (sessionToken matched, reported pid={snap.Pid})");
                    }

                    // First successful poll = "connected" as far as every OTHER piece of Jimmy's
                    // own status/UI code is concerned -- most of it gates on NegoState, not on
                    // anything specific to this class (found live, 2026-08-08, testing this for
                    // the first time: status kept announcing "Waiting for WSJT-X" on a one-second
                    // loop even while real decodes were actively populating the call queue,
                    // because nothing here had ever told NegoState we were done). Set once we've
                    // actually proven the engine host is reachable and answering -- not
                    // unconditionally in ConnectDirectEngine -- so a brief window before its
                    // control port comes up still shows as "not yet connected" rather than
                    // claiming success before it's true.
                    if (WsjtxMessage.NegoState != WsjtxMessage.NegoStates.RECD)
                    {
                        WsjtxMessage.NegoState = WsjtxMessage.NegoStates.RECD;
                        ctrl.initialConnFaultTimer?.Stop();
                        DebugOutput($"{Time()} [DIRECT] first snapshot received -- NegoState -> RECD");
                    }

                    // S2 (2026-09-08): assert the FT8/FT4 semantic-envelope contract on the
                    // first authenticated snapshot of each EngineHost session. Fallback still
                    // happens downstream, but a missing envelope is no longer silent. Runs
                    // before DirectApplyStatus/Decodes so its debug line precedes the first
                    // decode processing in the log.
                    DirectCheckSemanticEnvelopeContract(snap);

                    DirectApplyStatus(snap);
                    DirectApplyDecodes(snap);
                }));
            });
        }

        // ── The two poll ways. Both run only on the single-flight poll task, so these fields
        //    have one user at a time.
        private string _pollStreamOffReason;
        private int _pollStreamOffEpoch;
        private TcpClient _pollStreamClient;
        private System.IO.StreamReader _pollStreamReader;
        private System.Net.Sockets.NetworkStream _pollStream;
        private int _pollStreamEpoch;
        private string _pollStreamHash;
        private DirectSnapshot _pollStreamSnap;

        // The one-shot way: a new connection, the whole snapshot unpacked.
        private DirectSnapshot DirectPollOldWay(out string failMessage)
        {
            failMessage = null;
            string json = DirectSendCommand("SNAPSHOT");
            if (json == null || json.Length == 0 || json.StartsWith("ERR"))
            {
                failMessage = "empty or ERR response";
                return null;
            }
            var snap = JsonSerializer.Deserialize<DirectSnapshot>(json, DirectJsonOptions);
            if (snap == null)
            {
                failMessage = "null snapshot";
                return null;
            }
            return snap;
        }

        // The new way: one kept-open connection (EngineHost SNAPSHOT_STREAM). "SAME" means the
        // engine built exactly the snapshot Jimmy already holds, so that one is applied again --
        // what the old way does too, minus the sending and unpacking. Throws on anything else
        // unexpected; the caller then falls back to the old way.
        private DirectSnapshot DirectPollStream(int epoch)
        {
            if (_pollStreamClient != null && _pollStreamEpoch != epoch) ClosePollStream();
            if (_pollStreamClient == null)
            {
                var client = new TcpClient();
                var connectTask = client.ConnectAsync(System.Net.IPAddress.Loopback, _directControlPort).ObserveFault();
                if (!connectTask.Wait(1000) || !client.Connected)
                {
                    client.Close();
                    throw new System.IO.IOException("connect failed");
                }
                var stream = client.GetStream();
                stream.WriteTimeout = 1000;
                stream.ReadTimeout = 3000;
                _pollStreamClient = client;
                _pollStream = stream;
                _pollStreamReader = new System.IO.StreamReader(stream, new UTF8Encoding(false), false, 65536);
                _pollStreamEpoch = epoch;
                _pollStreamHash = "0";
                _pollStreamSnap = null;
                byte[] hello = Encoding.UTF8.GetBytes("SNAPSHOT_STREAM\n");
                stream.Write(hello, 0, hello.Length);
            }
            byte[] ask = Encoding.UTF8.GetBytes("SNAPSHOT " + _pollStreamHash + "\n");
            _pollStream.Write(ask, 0, ask.Length);
            string line = _pollStreamReader.ReadLine();
            var answer = ParseStreamAnswer(line);
            if (answer.Same)
            {
                if (_pollStreamSnap == null) throw new System.IO.InvalidDataException("SAME before any snapshot");
                return _pollStreamSnap;
            }
            var snap = JsonSerializer.Deserialize<DirectSnapshot>(line.AsSpan(answer.JsonStart), DirectJsonOptions);
            if (snap == null) throw new System.IO.InvalidDataException("null snapshot");
            _pollStreamHash = answer.Hash;
            _pollStreamSnap = snap;
            return snap;
        }

        // One kept-open answer line: "SAME", or "SNAP <hash> <json>". Anything else throws.
        internal static (bool Same, string Hash, int JsonStart) ParseStreamAnswer(string line)
        {
            if (line == null) throw new System.IO.IOException("connection closed");
            if (line == "SAME") return (true, null, 0);
            int space = line.StartsWith("SNAP ") ? line.IndexOf(' ', 5) : -1;
            if (space <= 5 || space + 1 >= line.Length)
                throw new System.IO.InvalidDataException("unexpected answer: " + (line.Length > 40 ? line.Substring(0, 40) : line));
            return (false, line.Substring(5, space - 5), space + 1);
        }

        private void ClosePollStream()
        {
            if (_pollStreamClient == null) return;
            try { _pollStreamClient.Close(); } catch { /* best-effort */ }
            _pollStreamClient = null;
            _pollStream = null;
            _pollStreamReader = null;
            _pollStreamSnap = null;
            _pollStreamHash = "0";
        }

        // ── Post-Stage-12 cleanup S2 (2026-09-08): one-shot semantic-envelope contract check.
        //    See the _directSemanticContractCheckedToken field's own comment for the rationale.
        //    A released Jimmy Next always runs against its own matched jimmy-engine-host.exe,
        //    which always emits `decodeSemantics` (a possibly-empty array) and, when a QSO is
        //    active, `qsoTxSemantics`. An authenticated snapshot that DOESN'T is a broken /
        //    outdated / mismatched host -- warn once, keep running on the WsjtxMessage fallback.
        private void DirectCheckSemanticEnvelopeContract(DirectSnapshot snap)
        {
            if (snap == null) return;
            // Once per EngineHost session: a Direct reconnect to the SAME host echoes the same
            // token and must not re-warn; a NEW host (new token) is re-checked. Empty token =
            // an unauthenticated test client -- skip (matches the auth check's own skip).
            if (string.IsNullOrEmpty(snap.SessionToken)) return;
            if (string.Equals(snap.SessionToken, _directSemanticContractCheckedToken, StringComparison.Ordinal))
                return;
            _directSemanticContractCheckedToken = snap.SessionToken;

            int decodeRows = snap.RecentDecodes?.Count ?? 0;
            int semRows = snap.DecodeSemantics?.Count ?? 0;

            // Count how many decode rows actually have a matching envelope entry (matched by
            // raw text, the same way DirectApplyDecodes attaches enq.Semantic).
            int matched = 0;
            if (decodeRows > 0 && snap.DecodeSemantics != null)
            {
                foreach (var row in snap.RecentDecodes)
                {
                    if (row == null || row.Mine || string.IsNullOrEmpty(row.Message)) { continue; }
                    foreach (var e in snap.DecodeSemantics)
                    {
                        if (e != null && string.Equals(e.RawMessage, row.Message, StringComparison.Ordinal))
                        { matched++; break; }
                    }
                }
            }
            int nonEmptyDecodeRows = 0;
            if (snap.RecentDecodes != null)
                foreach (var row in snap.RecentDecodes)
                    if (row != null && !row.Mine && !string.IsNullOrEmpty(row.Message)) nonEmptyDecodeRows++;

            // A listening snapshot with no decodes is fine -- an empty decodeSemantics array
            // (or none at all) is the correct state then, NOT a violation.
            bool decodeEnvelopeMissing = nonEmptyDecodeRows > 0 && snap.DecodeSemantics == null;
            bool decodeEnvelopePartial = nonEmptyDecodeRows > 0 && snap.DecodeSemantics != null
                                         && matched < nonEmptyDecodeRows;
            // An active QSO with real "now sending" text but no parsed TX envelope.
            bool txEnvelopeMissing = snap.Qso != null
                                     && !string.IsNullOrEmpty(snap.Qso.TxNow)
                                     && snap.QsoTxSemantics == null;

            if (!decodeEnvelopeMissing && !decodeEnvelopePartial && !txEnvelopeMissing)
            {
                DebugOutput($"{Time()} [DIRECT] semantic-envelope contract OK (decodeRows={nonEmptyDecodeRows}, semanticRows={semRows}, matched={matched}, qsoTxSemantics={(snap.QsoTxSemantics != null ? "present" : (snap.Qso != null && !string.IsNullOrEmpty(snap.Qso.TxNow) ? "n/a" : "none"))})");
                return;
            }

            string what =
                decodeEnvelopeMissing ? "no decodeSemantics array at all" :
                decodeEnvelopePartial ? $"decodeSemantics covered only {matched} of {nonEmptyDecodeRows} decode rows" :
                "an active QSO's qsoTxSemantics was missing";
            _directSemanticEnvelopeMisses++;
            DebugOutput($"{Time()} [DIRECT] semantic-envelope CONTRACT VIOLATION: {what} " +
                        $"(decodeRows={nonEmptyDecodeRows}, semanticRows={semRows}, matched={matched}, " +
                        $"qsoActive={(snap.Qso != null)}, txNow={(snap.Qso != null && !string.IsNullOrEmpty(snap.Qso.TxNow) ? "yes" : "no")}, " +
                        $"qsoTxSemantics={(snap.QsoTxSemantics != null ? "present" : "absent")}, pid={snap.Pid}) " +
                        $"-- falling back to the WsjtxMessage parser for affected facts");
            Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Native engine",
                "the native engine (jimmy-engine-host.exe) did not supply the FT8/FT4 semantic information this Jimmy Next build expects -- the bundled engine may be outdated, mismatched, or damaged. Rebuild/redeploy jimmy-engine-host.exe. Operation continues using the built-in message parser."));
        }

        // Companion to the failure-tracking fields declared above -- see their own comment.
        // Only actually announces once the failure streak crosses the threshold, and only once
        // per streak (guarded by _directLossAnnounced), matching the UDP path's own
        // HeartbeatNotRecd -- ResetNego()+CloseAllUdp() aren't called here since Direct mode has
        // no persistent socket of its own to reset; NegoState is set back to WAIT so
        // DirectPollTick's own "first snapshot received" promotion logic naturally re-fires
        // (and re-announces via existing status machinery) once polling recovers.
        // A real snapshot came back -- whatever failure streak was building is over.
        private void DirectPollSucceeded()
        {
            _directConsecutivePollFailures = 0;
            _directLossAnnounced = false;
        }

        private void DirectHandlePollFailure()
        {
            if (!_directConnected) return;
            _directConsecutivePollFailures++;
            DateTime now = DirectClock();
            if (_directConsecutivePollFailures == 1) _directFirstPollFailureUtc = now;
            if (_directLossAnnounced || _directConsecutivePollFailures < DirectPollFailureThreshold
                || now - _directFirstPollFailureUtc < DirectPollFailureMinSpan) return;

            _directLossAnnounced = true;
            DebugOutput($"{Time()} [DIRECT] {_directConsecutivePollFailures} consecutive SNAPSHOT poll failures -- treating as disconnected");
            if (WsjtxMessage.NegoState == WsjtxMessage.NegoStates.RECD)
            {
                Notify.Publish(new ConnectionLostEvent());
                Sounds.PlaySoundEvent(ctrl.soundEnabled_Disconnected, ctrl.soundFile_Disconnected);
            }
            WsjtxMessage.NegoState = WsjtxMessage.NegoStates.WAIT;
            // Engine is no longer trusted to be answering -- drop the cached TX level so F11/F12
            // and the Options spinner report "not available" rather than a stale number. The next
            // successful poll repopulates it from radio.TxLevel.
            _engineTxLevel = null;
        }

        // T16 fix, 2026-08-23 (CONFIRMED bug, CRITICAL -- W5PF, 2026-08-21): tracks which
        // call(s) CompleteQso (below) fully finished THIS poll tick, so ProcessDecodeMsg's own
        // "deCall is not call in progress" RR73 courtesy-reply branch (WsjtxClient.cs) does not
        // immediately re-admit the very call that just completed if that same station's RR73
        // decode is processed later in this identical tick (DirectApplyStatus always runs before
        // DirectApplyDecodes -- see DirectPollTick's own call order). Cleared at the top of every
        // DirectApplyStatus call -- deliberately scoped to ONE tick, not permanent: a station
        // that legitimately calls again in a LATER tick must still be admitted normally.
        private readonly HashSet<string> _completedThisPollTick = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // "Radio CAT link lost" / "Radio CAT link restored" -- edge-triggered off the engine's
        // own radio.catOk (Some(true)/Some(false)/None). None (no CAT configured, VOX-only, not
        // yet reported) fires nothing. The LOST edge publishes a concise, rig-brand-neutral
        // RadioCatLostEvent built from the configured connection and latches
        // _catOutageObservedThisSession; the raw Nexus/Hamlib catDetail goes only to the diag
        // log. The RESTORED edge publishes RadioCatRecoveredEvent, but only if a genuine outage
        // was actually seen this session -- _lastCatOk == false is the direct signal, and the
        // session latch additionally covers a Direct transport/engine reconnect having reset
        // _lastCatOk back to null in between (ConnectDirectEngine). A clean startup (no outage
        // ever observed) announces nothing.
        private ulong _lastSlotKeyRefusedAt, _lastSlotUnkeyFailedAt;
        // A refused KEY (not the unkey, not a transmit-audio failure) carries Nexus 1.25's PTT line
        // when there is one -- what to check first and what the radio answered -- in place of the
        // bare answer; that line is then not said again on its own (WsjtxClient.AudioWatch.cs).
        private void AnnounceSlotRefusal(DirectSlotRefusal refusal, ref ulong lastAt, string title, string what,
            bool keyRefusal = false, string audioErrorKind = null, string audioError = null)
        {
            if (refusal == null || refusal.At == 0 || refusal.At == lastAt) return;
            lastAt = refusal.At;
            string why = string.IsNullOrWhiteSpace(refusal.Why) ? "" : $" ({refusal.Why.Trim()})";
            DebugOutput($"{Time()} [RADIO] {what}{why}; transmit stopped by the engine");
            string pttLine = keyRefusal && !refusal.TxAudioFailed
                ? PttLineForKeyRefusal(audioErrorKind, audioError, DateTime.UtcNow) : null;
            string detail = pttLine != null ? $"{pttLine.TrimEnd('.', ' ')}. Transmit is stopped." : $"{what}{why}. Transmit is stopped.";
            Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, title, detail));
        }
        // Tests: the same call DirectApplyStatus makes for a refused key.
        internal void TestAnnounceKeyRefused(DirectSlotRefusal refusal)
        {
            var (title, what) = KeyRefusalWords(refusal);
            AnnounceSlotRefusal(refusal, ref _lastSlotKeyRefusedAt, title, what, keyRefusal: true);
        }

        // Nexus 1.19: a refused key is either the radio refusing it, or the sound card's transmit
        // output not opening (txAudioFailed) -- then the radio refused nothing and was never keyed.
        internal static (string Title, string What) KeyRefusalWords(DirectSlotRefusal refusal) =>
            refusal != null && refusal.TxAudioFailed
                ? ("No transmit audio", "Transmit audio would not open")
                : ("Radio did not transmit", "The radio did not go into transmit");

        // Nexus 1.19 (RadioStatus.slot_over_dropped): the radio keyed an FT8/FT4 over only after its
        // period had ended, so Nexus unkeyed at once and sent nothing. Transmit stays ON (as in
        // WSJT-X), so this is a warning, not "Transmit is stopped". Said for the first of a run and
        // then every fifth, so a slow radio does not repeat it every period. Null: nothing to say.
        private ulong _lastSlotOverDroppedAt;
        internal static string OverDroppedWords(DirectSlotOverDropped d)
        {
            if (d == null || d.At == 0) return null;
            string late = string.IsNullOrWhiteSpace(d.Late) ? "" : $" {d.Late.Trim()}";
            if (d.Count <= 1) return $"Over dropped: the radio keyed{late} late.";
            return d.Count % 5 == 0 ? $"{d.Count} overs dropped in a row: the radio keys late." : null;
        }

        private void AnnounceOverDropped(DirectSlotOverDropped d)
        {
            if (d == null || d.At == 0 || d.At == _lastSlotOverDroppedAt) return;
            _lastSlotOverDroppedAt = d.At;
            DebugOutput($"{Time()} [RADIO] over dropped: radio keyed {d.Late} after its period ({d.Count} in a row); TX stays on");
            string words = OverDroppedWords(d);
            if (words != null) Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Over dropped", words));
        }

        private void ApplyCatHealthNotification(bool? catOk, string catDetail)
        {
            if (!catOk.HasValue || _lastCatOk == catOk) return;

            if (catOk.Value)
            {
                // Diagnostics only: bound how long CAT was down as Jimmy saw it. _lastCatOk ==
                // false is a same-session recovery; _lastCatOk == null with the session latch
                // set is a recovery seen only after a Direct reconnect cleared the live latch.
                string downFor = _catLostAtUtc.HasValue
                    ? $"{(DateTime.UtcNow - _catLostAtUtc.Value).TotalSeconds:F1}s (Jimmy-observed, down edge -> this snapshot)"
                    : "(down edge not seen this transport session)";
                DebugOutput($"{Time()} [CAT-DIAG] cat_ok -> true; was down for {downFor}; " +
                    $"prevLatch={( _lastCatOk?.ToString() ?? "null")} outageSeenThisSession={_catOutageObservedThisSession}; " +
                    $"recovery announcement published on this tick");
                _catLostAtUtc = null;
                if (_lastCatOk == false || _catOutageObservedThisSession)
                    Notify?.Publish(new RadioCatRecoveredEvent(CatTxOffActive ? " Transmit is off. " + CatTxOffHowToResume() : ""));
            }
            else
            {
                _catOutageObservedThisSession = true;
                _catLostAtUtc = DateTime.UtcNow;
                DebugOutput($"{Time()} [CAT-DIAG] cat_ok -> false; cat_detail: {catDetail ?? "(none)"}; " +
                    $"CAT-lost notification published on this tick; Nexus/Hamlib breaker retry schedule is not visible to Jimmy");
                Notify?.Publish(new RadioCatLostEvent(
                    ctrl.Radio.RigModel, ctrl.Radio.ComPort, ctrl.Radio.BaudRate, catDetail));
                // Station Watch / Smart QSO Start (2.0.63): Smart Start must not transmit later
                // from stale readiness once CAT is confirmed lost -- a receive-only Station
                // Watch is untouched (see TargetMonitor.OnSmartStartNonActionable's own comment).
                NotifyTargetMonitorsNonActionable();
            }
            _lastCatOk = catOk;
            RefreshProtocolStatus();
        }

        // 2026-09-23: applies the hidden per-application Engine Host OUTPUT level (ctrl.
        // NativeEngine.EngineAudioOutputAppLevel, not exposed in Options -- see that setting's own
        // comment) to jimmy-engine-host.exe's own Windows render session, once that session
        // actually exists. ProcessAudioSessionVolume.SetVolume returns false until the engine
        // process has opened its render stream on the device -- which can lag a moment behind the
        // process starting -- so this simply retries, harmlessly, on every poll until it succeeds
        // once, then stops touching it.
        //
        // Input-volume startup fix, 2026-09-26: the INPUT (capture) session is deliberately never
        // set here. Per Microsoft's IAudioEndpointVolume documentation, a shared-mode CAPTURE
        // session's ISimpleAudioVolume is tied directly to the endpoint master volume -- setting
        // one sets the other -- whereas a RENDER session's volume is independent of its endpoint.
        // Writing the hidden input app level (default 100%) here, one poll after Controller.
        // ApplyRadioMasterAudioLevels restored the operator's saved input master level, silently
        // overwrote that level on every startup/engine restart (operator report: Alt+Q showed
        // ~90 dB input until the Options input control was moved and moved back, which reapplied
        // the endpoint level). The saved input master level is the only input control.
        private void ApplyEngineOutputAppLevelOnceAvailable()
            => ApplyEngineOutputAppLevelOnceAvailable(ctrl.nativeEngineClient?.ProcessId ?? 0, ProcessAudioSessionVolume.SetVolume);

        private void ApplyEngineOutputAppLevelOnceAvailable(int pid, Func<int, string, bool, float, bool> setSessionVolume)
        {
            if (_engineOutputAppLevelApplied || pid <= 0) return;
            if (setSessionVolume(pid, ctrl.NativeEngine.AudioOutputDevice, true,
                    ctrl.NativeEngine.EngineAudioOutputAppLevel / 100f))
                _engineOutputAppLevelApplied = true;
        }

        // Test-only: drives the per-poll apply with a fake engine pid and a recording session
        // setter (the real one needs a live engine process and Windows audio session).
        internal void TestApplyEngineOutputAppLevel(int pid, Func<int, string, bool, float, bool> setSessionVolume)
            => ApplyEngineOutputAppLevelOnceAvailable(pid, setSessionVolume);

        // Portable / compound calls, 2026-09-26 (live: a directed "CQ POTA VA3LG" -- WSJT-X cannot
        // fit "/W2" into a directed CQ -- answered as "VA3LG/W2"). The engine recognised one station
        // and completed the QSO under the full call; Jimmy kept waiting on "VA3LG", filed the
        // station's report under "VA3LG/W2", and never logged the contact. Nexus is the authority
        // on who we are working: when the engine's partner is the SAME station as callInProg under
        // another spelling -- decided by Nexus's own base_call (snap.QsoDxcallBase), never
        // re-derived here -- adopt the engine's spelling, carrying this contact's history and
        // sent-report state with it so reports, completion and the logbook line up.
        private void AdoptEnginePartnerSpelling(DirectSnapshot snap)
        {
            string engineCall = snap.Qso?.Dxcall;
            string old = callInProg;
            if (old == null || string.IsNullOrEmpty(engineCall) || string.IsNullOrEmpty(snap.QsoDxcallBase)) return;
            if (string.Equals(old, engineCall, StringComparison.OrdinalIgnoreCase)) return;
            if (!string.Equals(old, snap.QsoDxcallBase, StringComparison.OrdinalIgnoreCase)) return;   // a different station

            DebugOutput($"{Time()} [DIRECT] partner spelling: engine is working '{engineCall}', the same station as callInProg '{old}' -- adopting it");
            if (allCallDict.TryGetValue(old, out var oldMsgs))
            {
                if (allCallDict.TryGetValue(engineCall, out var newMsgs)) oldMsgs.AddRange(newMsgs);
                allCallDict[engineCall] = oldMsgs;
                allCallDict.Remove(old);
            }
            if (sentReportList.Contains(old) && !sentReportList.Contains(engineCall)) sentReportList.Add(engineCall);
            if (sentReportDb.TryGetValue(old, out int oldSentDb) && !sentReportDb.ContainsKey(engineCall)) sentReportDb[engineCall] = oldSentDb;
            _callQueueStore.RemoveCall(old);   // never offer the base spelling again for this same contact
            SetCallInProg(engineCall);
        }

        // The over on the air now, for the "Sending ..." words only (2026-10-22). curTxMsg is the
        // message the engine last showed QUEUED, and Nexus 1.20 can key one, or switch the over
        // mid-air, between two polls -- K4LLL, 2026-10-22: the 73 went out while "Sending R -05"
        // was said, because Jimmy never saw the 73 queued. Nexus adds each over it keys, and each
        // mid-over switch, to the snapshot as a Mine row stamped with the second it went out.
        // curTxMsg still drives every QSO decision; this only names what is being sent.
        private string _onAirTxMsg;
        // Nexus's reading of _onAirTxMsg (its row's envelope).
        private SemanticDecode _onAirTxSem;
        private long _txStartedUnix;
        // Counts DirectApplyStatus polls: renders of the same poll share one value (ShowStatus's
        // logged-line carry, WsjtxClient.Display.cs).
        private long _directPollSeq;

        private void TrackOnAirTxMsg(DirectSnapshot snap, bool txStarted)
        {
            if (!transmitting) { _onAirTxMsg = null; _onAirTxSem = null; return; }
            if (txStarted) _txStartedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            DirectDecodeRow newest = null;
            if (snap.RecentDecodes != null)
                foreach (var row in snap.RecentDecodes)
                    if (row != null && row.Mine && row.TxAt.HasValue && !string.IsNullOrEmpty(row.Message)
                        && (newest == null || row.TxAt.Value >= newest.TxAt.Value))
                        newest = row;
            // This transmission's own over only: keyed at most a poll before Jimmy saw it start.
            string before = _onAirTxMsg;
            bool thisOver = newest != null && newest.TxAt.Value >= _txStartedUnix - 2;
            _onAirTxMsg = thisOver ? WsjtxMessage.NormalizeDecodedMessage(newest.Message) : null;
            _onAirTxSem = thisOver ? SemanticDecode.FromNexus(newest, DirectEnvelopeFor(snap, newest), myCall) : null;
            if (!txStarted && before != null && _onAirTxMsg != null && _onAirTxMsg != before)
                AnnounceOverSwitched(_onAirTxMsg);
        }

        // Where each station last heard us: the audio frequency of our newest over to that call,
        // from Nexus's own record of what it keyed (its Mine rows). A station that answers a call
        // of ours gets the reply there (ReplyTo) -- KF4CCG 2026-11-23: 3B8/E70A answered a call
        // sent at 401 Hz and Best Free moved the R-07 to 1421 Hz; 3B8 never copied it. Cleared
        // with the band's audio offsets (ClearAudioOffsets).
        // The decodeSemantics envelope our EngineHost sent for this row (matched by its exact text),
        // or -- under JimmyTests, whose snapshots carry none -- the real engine's reading of it
        // (SemanticDecode.TestEnvelope). Null live only from a host that broke its contract.
        private static DirectDecodeSemantics DirectEnvelopeFor(DirectSnapshot snap, DirectDecodeRow row)
        {
            if (row == null || string.IsNullOrEmpty(row.Message)) return null;
            if (snap?.DecodeSemantics != null)
                foreach (var e in snap.DecodeSemantics)
                    if (e != null && string.Equals(e.RawMessage, row.Message, StringComparison.Ordinal))
                        return e;
            return SemanticDecode.TestEnvelope?.Invoke(row.Message, snap?.Mycall, snap?.Qso?.Dxcall);
        }

        private readonly Dictionary<string, (long At, uint Hz)> _calledOnHz =
            new Dictionary<string, (long At, uint Hz)>(StringComparer.OrdinalIgnoreCase);
        private const long CalledOnHzMaxAgeSec = 15 * 60;

        private void RememberCalledOnHz(DirectSnapshot snap)
        {
            if (snap?.RecentDecodes == null) return;
            foreach (var row in snap.RecentDecodes)
            {
                if (row == null || !row.Mine || !row.TxAt.HasValue || row.FreqHz <= 0 || string.IsNullOrEmpty(row.Message)) continue;
                // Whom our own over was to, by Nexus's reading of it (null for a CQ).
                string to = SemanticDecode.FromNexus(row, DirectEnvelopeFor(snap, row), myCall).To;
                if (string.IsNullOrEmpty(to)) continue;
                if (_calledOnHz.TryGetValue(to, out var had) && had.At > row.TxAt.Value) continue;
                _calledOnHz[to] = (row.TxAt.Value, (uint)Math.Round(row.FreqHz));
            }
        }

        // 0 when we have not called this station recently.
        private uint CalledOnHz(string call)
        {
            if (string.IsNullOrEmpty(call) || !_calledOnHz.TryGetValue(call, out var c)) return 0;
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds() - c.At <= CalledOnHzMaxAgeSec ? c.Hz : 0;
        }

        internal void TestRememberCalledOnHz(IEnumerable<DirectDecodeRow> rows) =>
            RememberCalledOnHz(new DirectSnapshot { Mycall = myCall, RecentDecodes = rows == null ? null : new List<DirectDecodeRow>(rows) });

        // A late decode switched the over already on the air (Nexus 1.20's mid-over switch): said
        // once, as the "Sending ..." notification, wherever focus is (operator, 2026-10-22). With
        // the status box focused its own render already says it, so it is not said twice.
        private void AnnounceOverSwitched(string onAir)
        {
            DebugOutput($"{Time()} [TX] the over on the air switched to '{onAir}'");
            if (_statusForegroundLast) return;
            var sem = _onAirTxSem;
            string words = SpacifyPayload(NarrationText.StructuredPayload(sem) ?? NarrationText.ResidualDisplayText(onAir));
            if (string.IsNullOrEmpty(words)) return;
            Notify?.Publish(new TxMessageChangedEvent(sem?.To ?? "", words,
                bandIdx != null ? $"{bands[(int)bandIdx]}m" : "", mode ?? ""));
        }

        // The after-receive speech moment (SpeakWhen.AfterRx), 2026-10-22. Nexus 1.20 moves the
        // snapshot's slot at a period's FIRST decode -- the early pass, ~12.9 s into an FT8
        // period -- and its full pass (14.40 s; FT4 6.048 s) often brings the reply that matters
        // later (K4LLL's +11 came 1.1 s after the line was said, and waited 28 s). Everything else
        // a new slot does stays where it was; only the speech moment waits for the full pass, and
        // a transmission that starts first takes it at its start. Other modes: as before.
        private DateTime? _afterRxDueUtc;
        internal int TestAfterRxFired { get; private set; }

        internal static double AfterRxWaitSecs(ulong nextSlotMs, double trPeriodSecs)
        {
            double done = Math.Abs(trPeriodSecs - 15.0) < 0.01 ? 14.65
                        : Math.Abs(trPeriodSecs - 7.5) < 0.01 ? 6.3 : -1;
            if (done < 0 || nextSlotMs == 0 || nextSlotMs > trPeriodSecs * 1000) return 0;
            double pos = trPeriodSecs - nextSlotMs / 1000.0;
            // A fold in the first half of a period is the PREVIOUS period's late decode: say it now.
            return pos < trPeriodSecs / 2 ? 0 : Math.Max(0, done - pos);
        }

        private void ScheduleAfterRx(DirectRadioStatus radio) =>
            _afterRxDueUtc = DateTime.UtcNow.AddSeconds(radio == null ? 0 : AfterRxWaitSecs(radio.NextSlotMs, radio.TrPeriodSecs));

        private void FireAfterRxIfDue(bool force)
        {
            if (_afterRxDueUtc == null || (!force && DateTime.UtcNow < _afterRxDueUtc.Value)) return;
            _afterRxDueUtc = null;
            TestAfterRxFired++;
            Notify?.OnPeriodBoundary();
        }

        private void DirectApplyStatus(DirectSnapshot snap)
        {
            StationLocation.RefreshIfDue();   // POTA spots and Nexus's grid table, once a minute, off this thread
            _completedThisPollTick.Clear();
            // Per-poll: true only for the tick DirectApplyStatus sets _finishingCall, so the
            // DX-signoff-decode clear in DirectApplyDecodes (same tick, runs right after) does
            // not release the finishing latch before any engine closing over has gone out
            // (Problem 1 / KB2SLO fix -- see _finishingCallSetThisPoll's own comment).
            _finishingCallSetThisPoll = false;
            var radio = snap.Radio;
            if (radio == null) return;
            NoteRadioStatus(radio);   // the Radio window (Ctrl+R)
            CheckRadioMode(snap.RigModeWanted, radio);

            // Mirror the engine's live TX drive level so F11/F12 and the Options spinner always
            // step from / show what the engine actually has. Held while a SET_TX_LEVEL round-trip
            // is still open (_txLevelChangeInFlight) so an in-flight poll that predates the change
            // can't momentarily stomp the just-sent value back; a later poll reconciles it within
            // ~1s regardless.
            if (!_txLevelChangeInFlight) _engineTxLevel = radio.TxLevel;

            // "Radio CAT link lost"/recovered -- extracted to its own method 2026-09-02 so the
            // false -> reconnect-reset -> true recovery path is unit-testable directly (see
            // TestApplyCatHealth / ApplyCatHealthNotification).
            ApplyCatTxOff(snap.CatTxOff);
            ApplyFt8StepDown(snap.Ft8StepDown);
            DecodingStatusText = DirectDecodeLoad.StatusText(snap.DecodeLoad);
            ApplyFt2DeepLate(snap.DecodeLoad?.DeepLate == true);
            // Open Spotting Network: the switches once per connection, then this band's scores.
            if (!_osnSentThisConnection)
            {
                _osnSentThisConnection = true;
                DirectSendStationAntenna();   // the profile's antenna, before the network may ask
                DirectSendOpenSpotting();
            }
            OpenSpotting.ApplyScores(snap.OsnScores);
            ApplyCatHealthNotification(radio.CatOk, radio.CatDetail);

            // Fake It split: the radio did not go back to the operating frequency after an over
            // (Nexus 1.18 reports it in the CAT status text, CAT itself still up -- so the CAT
            // health notification above says nothing). Announced once while the note stands;
            // see _lastAnnouncedFakeItNote. Its going away is silent -- a dial that is back is
            // not news. Goes through the normal accessible notification path; does not steal focus.
            string fakeItNote = radio.CatDetail != null && radio.CatDetail.StartsWith(FakeItNotePrefix, StringComparison.Ordinal)
                ? radio.CatDetail : null;
            if (fakeItNote == null)
                _lastAnnouncedFakeItNote = null;
            else if (!(string.Equals(fakeItNote, _lastAnnouncedFakeItNote, StringComparison.Ordinal)
                       && string.Equals(snap.SessionToken ?? "", _lastAnnouncedFakeItEpisodeToken ?? "", StringComparison.Ordinal)))
            {
                Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Fake It dial not restored",
                    fakeItNote + ". Check your VFO frequency."));
                _lastAnnouncedFakeItNote = fakeItNote;
                _lastAnnouncedFakeItEpisodeToken = snap.SessionToken;
            }
            // Nexus 1.17: the radio refused the key, or the unkey, of an over. The engine stopped
            // transmitting on its own (radio.TxEnabled, reconciled below, turns Jimmy's side
            // off); this says why, once per event -- the event's own time is its identity, so
            // the same one is not repeated on every poll or after a reconnect.
            var (keyTitle, keyWhat) = KeyRefusalWords(radio.SlotKeyRefused);
            AnnounceSlotRefusal(radio.SlotKeyRefused, ref _lastSlotKeyRefusedAt, keyTitle, keyWhat,
                keyRefusal: true, audioErrorKind: radio.AudioErrorKind, audioError: radio.AudioError);
            // Nexus 1.25: no receive audio, and a PTT key the radio did not accept said on its own
            // (a refused FT over above already carries it). See WsjtxClient.AudioWatch.cs.
            ApplyReceiveAudioLine(radio.AudioErrorKind, radio.AudioError);
            ApplyPttLine(radio.AudioErrorKind, radio.AudioError, DateTime.UtcNow);
            ApplyUnkeyLine(radio.AudioErrorKind, radio.AudioError);
            AnnounceOverDropped(radio.SlotOverDropped);
            AnnounceSlotRefusal(radio.SlotUnkeyFailed, ref _lastSlotUnkeyFailedAt,
                "Radio did not return to receive", "The radio did not return to receive");
            // No `else` that wipes the remembered identity: a resolved episode (warn == null)
            // is silent, and leaving the last-announced id in place is what stops the SAME
            // still-unresolved episode re-announcing after a transport reconnect. The next
            // genuine episode carries a different id (or, on a new EngineHost, a different
            // token) and announces normally.

            // "Halt Tx when SWR > threshold" -- matches WSJT-X's own Radio-tab safety feature.
            // Used to run off RigctldClient's own periodic "l SWR" poll (Controller.cs's
            // ApplyRadioPollResult); moved here now that Jimmy no longer runs that second,
            // concurrent CAT poll loop -- radio.TxSwr is null on a rig/backend that doesn't
            // report SWR, treated the same way as "no reading, nothing to act on". Runs on every
            // Direct poll tick regardless of RadioControlMode (the engine's own Rig -- and
            // therefore its SWR reading -- exists independently of it; Jimmy no longer runs any
            // separate CAT session), so this now also protects operators under
            // RadioControlMode.WsjtxCat, which the old RigctldClient-based polling never could.
            ApplyTxLock(radio.TxAllowed, radio.TxVfoBUnconfirmed ? "Msg.TxLockedVfoB"
                : radio.TxVfoAUnconfirmed ? "Msg.TxLockedVfoA"
                : radio.TxSplitUnconfirmed ? "Msg.TxLockedSplitUnconfirmed" : null);

            _swrHighCount = SwrHighCount(_swrHighCount, ctrl.Radio.HaltTxOnHighSwr, radio.TxSwr,
                ctrl.Radio.SwrHaltThreshold, radio.Transmitting || radio.Tuning);
            bool swrOver = _swrHighCount >= SwrHighReadingsToHalt && radio.TxSwr.HasValue;
            if (swrOver && !_swrOverThreshold)
            {
                HaltTx();
                Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Tx halted (high SWR)",
                    $"SWR {radio.TxSwr.Value:F1} exceeds threshold {ctrl.Radio.SwrHaltThreshold:F1}"));
            }
            _swrOverThreshold = swrOver;

            // Item 4 -- bounded ALC/TX-meter trace across each transmit over. Only while the
            // engine reports transmitting; logs on the rising edge, whenever the TX-meter picture
            // changes, and at least once every ~5 polls so a value stuck at 0.00 is still visibly
            // sampled. `tx_alc=null` (field absent) is reported distinctly from `tx_alc=0.00`
            // (present, genuine zero) -- never conflated. Diagnostic only; changes nothing.
            bool txNow = radio.Transmitting;
            if (txNow)
            {
                _alcDiagTxPollRun = _alcDiagWasTransmitting ? _alcDiagTxPollRun + 1 : 0;
                string key = $"alc={(radio.TxAlc.HasValue ? radio.TxAlc.Value.ToString("0.###") : "null")}"
                           + $" po={(radio.TxPoW.HasValue ? radio.TxPoW.Value.ToString("0.#") : "null")}"
                           + $" swr={(radio.TxSwr.HasValue ? radio.TxSwr.Value.ToString("0.##") : "null")}"
                           + $" lvl={radio.TxLevel:0.###}"
                           + $" cat={(radio.CatOk?.ToString() ?? "null")} tuning={radio.Tuning}";
                if (key != _alcDiagLastKey || (_alcDiagTxPollRun % PollsFor(5000)) == 0)
                {
                    _alcDiagLastKey = key;
                    DebugOutput($"{Time()} [ALC-DIAG] tx over poll#{_alcDiagTxPollRun} slot={radio.Slot} localTx={transmitting} {key}");
                }
            }
            else if (_alcDiagWasTransmitting)
            {
                DebugOutput($"{Time()} [ALC-DIAG] tx over ended after {_alcDiagTxPollRun + 1} polls; last {_alcDiagLastKey ?? "(none)"}");
                _alcDiagLastKey = null;
            }
            _alcDiagWasTransmitting = txNow;

            // T17 fix, 2026-08-23: reconcile the rig's own CAT-reported mode readback against
            // what Jimmy last commanded -- see radio.RigMode's own comment for the full defect
            // this closes (previously never read/compared at all). Edge-triggered like CatOk/
            // swrOver above: warns once per mismatch episode, not every poll tick while stuck,
            // and clears silently the instant a later readback agrees again (no separate
            // "recovered" announcement -- unlike a lost CAT link, a corrected sideband isn't
            // itself news worth a second interruption).
            //
            // CAT mode command/readback correlation fix, 2026-08-23 (independent audit finding):
            // two refinements on top of the check above, both bounded and neither retrying/
            // re-sending any CAT command:
            //  1. SidebandMismatchGraceWindow -- a freshly confirmed retune's very next poll(s),
            //     arriving well inside normal relay-switching/CAT-mode-set propagation latency,
            //     must not be compared against a readback that simply hasn't caught up to this
            //     SAME retune yet (see _lastCommandedSidebandChangedUtc's own comment). Skipped
            //     entirely during the grace window -- not warned, not counted toward the
            //     reconcile streak below.
            //  2. Reconciliation -- a mismatch that survives SidebandReconcileAfterConsecutive
            //     Mismatches consecutive polls AFTER the grace window has already elapsed is no
            //     longer "still settling"; it is Jimmy's own belief that's stale (an operator
            //     manually changed the rig's mode, a rig that silently declined the commanded
            //     mode, etc). Reconciling ADOPTS the rig's own reported mode as the new
            //     "commanded" baseline -- stops warning forever, per the required behavior --
            //     but ONLY when the rig unambiguously reports USB or LSB; a rig reporting neither
            //     (some other mode entirely) is left as an open, still-announced mismatch rather
            //     than guessed at, per "do not guess about rig-specific USB/Data/PKTUSB
            //     behavior." Requiring several CONSECUTIVE agreeing polls (not one reading) is
            //     what keeps a single stale/transient readback from overwriting the newest
            //     requested state on its own.
            // In CW the engine sets the radio's mode by the keyer and the band, not by what Jimmy
            // Next asked for with the dial, so that mode is the one expected (Nexus #593).
            string cwMode = CurrentChatMode == ChatModes.Cw ? ChatModes.CwRadioMode(_cwSoundCardKeyer, (long)dialFrequency) : null;
            if (cwMode != _lastCwRadioMode)
            {
                _lastCwRadioMode = cwMode;
                if (cwMode != null)
                {
                    _lastCommandedSidebandChangedUtc = DateTime.UtcNow;   // the radio gets the usual moment to follow
                    _sidebandMismatchStreak = 0;
                    _sidebandMismatchAnnounced = false;
                }
            }
            string expectedMode = cwMode ?? _lastCommandedSideband;
            bool sidebandMismatch = !_radioModeByHand && RigModeMismatchesCommandedSideband(expectedMode, radio.RigMode);
            bool withinTransitionGrace = _lastCommandedSidebandChangedUtc.HasValue &&
                (DateTime.UtcNow - _lastCommandedSidebandChangedUtc.Value) < SidebandMismatchGraceWindow
                || DateTime.UtcNow < _modeResentGraceUntilUtc;   // the mode was just sent again
            if (sidebandMismatch && withinTransitionGrace)
            {
                // Still within normal transition latency -- neither announce nor count yet.
            }
            else if (sidebandMismatch)
            {
                if (!_sidebandMismatchAnnounced)
                {
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Radio CAT mode mismatch",
                        cwMode != null ? $"commanded {expectedMode}, radio reports '{radio.RigMode}' -- check the radio's own mode"
                        : $"commanded {expectedMode}, radio reports '{radio.RigMode}' -- check Options > FT Frequencies and the rig's own mode/menu settings"));
                }
                _sidebandMismatchAnnounced = true;
                _sidebandMismatchStreak++;
                bool rigReportsLsb = radio.RigMode.IndexOf("LSB", StringComparison.OrdinalIgnoreCase) >= 0;
                bool rigReportsUsb = !rigReportsLsb && radio.RigMode.IndexOf("USB", StringComparison.OrdinalIgnoreCase) >= 0;
                if (cwMode == null && _sidebandMismatchStreak >= SidebandReconcileAfterConsecutiveMismatches && (rigReportsLsb || rigReportsUsb))
                {
                    string reconciledSideband = rigReportsLsb ? "LSB" : "USB";
                    DebugOutput($"{Time()} [DIRECT] CAT mode mismatch persisted {_sidebandMismatchStreak} polls past the transition grace window -- reconciling commanded sideband from '{_lastCommandedSideband}' to the rig's own reported '{reconciledSideband}'");
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Radio CAT mode reconciled",
                        $"the rig has been reporting {reconciledSideband} instead of the commanded {_lastCommandedSideband} -- Jimmy now treats {reconciledSideband} as current; use Options > FT Frequencies if this isn't what you intended"));
                    _lastCommandedSideband = reconciledSideband;
                    _lastCommandedSidebandChangedUtc = DateTime.UtcNow;
                    _sidebandMismatchStreak = 0;
                    _sidebandMismatchAnnounced = false;
                }
            }
            else
            {
                _sidebandMismatchAnnounced = false;
                _sidebandMismatchStreak = 0;
            }

            // FreqToBandStr (which CurrentBandStr and this method's own band-change detection
            // below both depend on) refuses to resolve any band at all unless the class-level
            // "mode" field -- not StatusMessage.Mode below, a separate field -- is a real key
            // in freqsDict (WsjtxClient.BandAudio.cs's own FreqToBandStr: "!freqsDict.Keys.Contains(mode)
            // ... return null"). The UDP path sets it during negotiation and on every status
            // update; direct mode never did, so it stayed at its "" default forever, and
            // FreqToBandStr kept returning null even after fixing dialFrequency below --
            // CurrentBandStr was still "unknown band" the whole time.
            //
            // No longer hardcoded to "FT8" here (2026-08-09): this.mode is tracked
            // optimistically, the same way rit_hz/xit_hz/active_vfo etc. are on the Rust side:
            // set once to "FT8" the first time this runs (matching the engine's own startup
            // default; ConnectDirectEngine also sets it eagerly for the normal live-poll path,
            // but TestApplyDirectSnapshot deliberately bypasses that, so this lazy fallback
            // covers both) and only ever changed after that by SetOperatingMode/DirectSetTier
            // when the operator actually commands a switch. Stomping it back to "FT8" every
            // single poll tick here would silently undo that the instant Alt+M picked FT4.
            //
            // Correction, 2026-09-14 (Stage 7c timing audit): the ORIGINAL version of this
            // comment claimed "AppSnapshot exposes no top-level current-tier field -- LinkState.
            // tier is the unrelated Tempo chat-link tier." That was mistaken (or true of an
            // older vendored snapshot; not true of the source this build links against today) --
            // traced directly to tempo-app/src/lib.rs: AppState::set_tier writes self.link.tier
            // = tier, and AppState::tier() reads it back, so LinkState.tier (this.mode's own
            // engine-side counterpart) genuinely IS the live active tier, kept in sync with
            // Engine::set_tier. DirectLinkState.Tier (below) now parses it. Reconciling
            // this.mode against it (detecting a tier command that silently failed, for instance)
            // is a real, cheap future improvement this correction enables -- deliberately NOT
            // done in this pass, which only consumes DirectLinkState.PeriodSecs; this.mode's own
            // tracking is unchanged.
            if (string.IsNullOrEmpty(this.mode)) this.mode = "FT8";
            var smsg = new StatusMessage
            {
                DialFrequency = (ulong)Math.Round(radio.DialMhz * 1_000_000.0),
                Mode = this.mode,
                TransmitMode = this.mode,
                Transmitting = radio.Transmitting,
                Decoding = false, // no direct equivalent in AppSnapshot; UpdateTrPeriod/ShowStatus don't depend on this being exact
                // Fix, 2026-09-14 (Stage 7c timing audit): now sourced from the engine's own
                // already-computed, tier-generic period (DirectLinkState.PeriodSecs, seconds ->
                // whole ms; UpdateTrPeriod's own "< 1000 means seconds, multiply by 1000" units
                // heuristic never fires for a real period expressed in ms, so this always lands
                // in the "already ms" branch) -- makes UpdateTrPeriod's own pre-existing "prefer
                // the reported value" branch engine-authoritative instead of permanently
                // unreachable. PeriodSecs <= 0 (older EngineHost, or no snapshot parsed yet)
                // passes null, same as before this change -- UpdateTrPeriod's own FT8/FT4
                // mode-based fallback (DefaultTrPeriodMs) resolves it exactly as it always did.
                TRPeriod = (snap.Link != null && snap.Link.PeriodSecs > 0)
                    ? (uint?)Math.Round(snap.Link.PeriodSecs * 1000.0)
                    : null,
                TxFirst = (radio.Slot % 2) == 0, // approximation -- see this method's own doc comment
                DxCall = "",
                DeGrid = "",
            };

            // Mirrors the classification/awards-relevant slice of the UDP path's own ongoing
            // StatusMessage handler (WsjtxClient.Protocol.cs, NegoState==RECD branch): dial
            // frequency tracking and what a confirmed band change resets. Found live,
            // 2026-08-09: without assigning dialFrequency here, it stayed 0 for the entire
            // session, so CurrentBandStr (which reads dialFrequency, not smsg.DialFrequency)
            // was permanently "unknown band" -- and Classify()'s own documented "can't
            // classify, don't guess" convention makes an unknown band always count as new, so
            // every decode, USA included, showed up tagged New DXCC / New DXCC on band
            // regardless of real log history.
            //
            // Deliberately not a full port of that handler: the rest of it (decode-cycle
            // timing via processDecodeTimer/postDecodeTimer, TX start/end state machine,
            // dxCall/txMsg tracking editable only from a real WSJT-X UI) is either meaningless
            // here -- direct mode gets decodes straight from snap.RecentDecodes every poll, it
            // never needs to infer decode timing from a toggling flag -- or TX/QSO-completion
            // tracking, which this method handles its own way below (see the curTxMsg/txMsg
            // block's own comment).
            ulong newDialFrequency = smsg.DialFrequency;
            if (lastDialFrequency != null &&
                Math.Abs((float)lastDialFrequency - (float)newDialFrequency) > freqChangeThreshold &&
                FreqToBandIdx(newDialFrequency / 1e6) != FreqToBandIdx(lastDialFrequency / 1e6))
            {
                DebugOutput($"{nl}{Time()} [DIRECT] band changed:'{FreqToBandStr(newDialFrequency / 1e6)}' (was:'{FreqToBandStr(lastDialFrequency / 1e6)}')");
                newBand = true;
                _rawDecodeHistory.Clear();
                if (ctrl.advShowRaw) ShowRawDecodes();
                // The canonical trio -- a confirmed band change makes the whole band context new:
                //   ClearCalls()      -- the call queue + decode-cycle scratch
                //   EndContact(ContextReset) -- callInProg AND last-command / last-Tx-text fields
                //     (T16/T19: old-band "73" text must not leak onto the new band); its
                //     _contactEpoch bump also invalidates a REPLY/CALL_CQ still in flight for the
                //     band just left, even if callInProg was still null when the change landed.
                //   ResetBandSession() -- decode history, sent/report lists, logList, grid cache
                ClearCalls();
                EndContact(ContactEndReason.ContextReset);
                ResetBandSession();
                Js8EndAllConversations("band changed");
                ChatClear(bandChanged: true);
                // dialFrequency must be updated to the new band BEFORE RefreshStillNeedCache()
                // runs: it rebuilds its per-band live-tag cache off wsjtxClient.CurrentBandStr,
                // which is derived from dialFrequency. Assigning it only after this block (as
                // the code below still does, harmlessly) left the cache rebuilt against the
                // band just LEFT -- so after e.g. 160m -> 40m, a WAS_160M-type per-band award
                // stayed live and every 40m decode from a still-needed state got tagged
                // "Worked All States - 160m Needed" until the next band change (which then
                // repeated the mistake one band later).
                dialFrequency = newDialFrequency;
                lastDialFrequency = dialFrequency;
                ctrl.RefreshStillNeedCache();
                // Rapid band changes: a band only passed through is not announced when a newer
                // band change is already on its way -- only the band landed on is.
                if (_pendingBandIdx == null || _pendingBandIdx == FreqToBandIdx(newDialFrequency / 1e6))
                {
                    // A change Jimmy asked for carries the key that asked (none for a knob turn).
                    string bandOrigin = _pendingBandIdx != null ? _bandChangeOrigin : null;
                    ctrl.WithHotkeyOrigin(bandOrigin, () =>
                        StatusView.ShowMessage(Wording.Fill("Msg.BandChanged", ("Band", FreqToBandStr(newDialFrequency / 1e6))), false));
                }
            }
            dialFrequency = newDialFrequency;
            lastDialFrequency = dialFrequency;

            // Added 2026-08-10: mirrors the UDP path's own bandIdx assignment (WsjtxClient.
            // Protocol.cs) -- without this, bandIdx (what ShowStatus()'s OpModes.START case
            // actually reads for the "X band selected" startup announcement, NOT dialFrequency/
            // FreqToBandStr) stayed permanently null in Direct mode regardless of the real dial
            // frequency, so startup always announced "Unknown band selected" no matter what.
            bandIdx = FreqToBandIdx(newDialFrequency / 1e6);
            // Found 2026-08-17 investigating a "radio clicks twice on a band-change hotkey"
            // report: the UDP path clears _pendingBandIdx the moment a real confirmed bandIdx
            // arrives (WsjtxClient.Protocol.cs, "real confirmation arrived -- drop any
            // optimistic guess"), but that mirroring was never carried over here when bandIdx's
            // own assignment was added above -- Direct mode (the ONLY production transport) has
            // been leaving _pendingBandIdx set forever after the first band change. BandUp/
            // BandDown prefer _pendingBandIdx over the real bandIdx (see its own field comment
            // in WsjtxClient.cs -- intentional, so repeated presses before a CAT round-trip
            // lands keep advancing), so a stale pending value that has drifted from the real
            // confirmed band computes the WRONG target on the next press. Does not by itself
            // explain two commands from one press (that would need a second call site actually
            // sending a second SetFrequency -- see RigctldClient's own new [RIG-CMD] logging for
            // that), but it is a real correctness bug on its own and worth fixing regardless.
            _pendingBandIdx = null;
            // After the dial above is this status's own: a station prepared from a spot is
            // judged against the band the radio is on now (WsjtxClient.Spots.cs).
            PreparedSpotTick();

            // Fix, 2026-09-14: restore the last CONFIRMED TX tone level once at startup,
            // unconditionally -- same "always force it, no setting" policy the dial/tier restore
            // below already uses. The engine's own fresh-process default is 0.8 (tempo-audio's own
            // Settings::default, upstream, not configurable from here) -- without this, an
            // operator who never turned on "Remember Tx Level Per Band" got silently reset to 80%
            // on every restart. Independent of CAT health (tx_level is a pure engine-side gain,
            // never a rig/CAT command) -- only waits for an idle moment, same as the retune below,
            // so this never nudges TX drive mid-transmission. LastTxLevel < 0 means never
            // confirmed yet (fresh install/profile) -- leaves the engine's own default alone
            // rather than guessing. Positioned before the per-band restore just below: that one
            // only fires on a genuine CONFIRMED band CHANGE (newBand requires lastDialFrequency to
            // already be non-null and differ from the new reading -- ConnectDirectEngine resets it
            // to null on every connect, so newBand can never be true on a connection's very first
            // poll). Ordering them this way means if a band change ever DOES land on the same poll
            // as this one-shot restore, the opt-in per-band value still wins by being the later
            // write, never overwritten by this general fallback.
            if (!_startupTxLevelRestored && !radio.Transmitting && !radio.Tuning)
            {
                _startupTxLevelRestored = true;
                if (ctrl.Radio.LastTxLevel >= 0.0)
                    DirectSetEngineTxLevel(ctrl.Radio.LastTxLevel);
                // Then the per-band memory (Nexus 1.23), queued after the level so it replaces
                // whatever that set remembered: the engine brings back this band's own level at
                // its next quiet moment, as at a band change.
                DirectSendFtDriveMemory();
            }
            else if (_startupTxLevelRestored && ctrl.Radio.RememberTxLevelPerBand && !_txLevelChangeInFlight
                     && Math.Abs(radio.TxLevel - ctrl.Radio.LastTxLevel) > 1e-6)
            {
                // The engine brought back a band's level by itself: keep LastTxLevel on what is
                // really in use, as a confirmed F11/F12 does (DirectSetEngineTxLevel).
                ctrl.Radio.LastTxLevel = radio.TxLevel;
                ctrl.NoteTxLevelPerBandConfirmed();
            }

            // 2026-09-23: apply the hidden per-application Engine Host output level once its
            // render session actually exists -- unrelated to radio/TX state, so unlike the restore
            // just above this runs on every poll regardless (cheap no-op once it succeeds).
            ApplyEngineOutputAppLevelOnceAvailable();

            // Hound: track the engine's ACTUAL state every poll (restart / leaving FT8).
            ApplyEngineSpecialOp(snap.SpecialOp);

            // Item 2 (2026-09-10): commit any pending debounced level write for the band we are
            // LEAVING, so a just-made adjustment is durable across the band change. The engine
            // itself brings back the new band's level (Nexus 1.23; see RadioSettings.FtDrive).
            if (newBand)
                ctrl.FlushPendingTxLevelPersist();

            // One-time-per-connection startup fallback, requested live 2026-08-10: if the very
            // first band resolution attempt this session still comes back unknown (no CAT data
            // has arrived yet, or WsjtxCat mode has no CAT to read at all), pick a known band and
            // actively move the radio there instead of leaving the operator stuck on "Unknown
            // band" -- mirrors the UDP path's own InitialConnect fallback (WsjtxClient.
            // Protocol.cs: defaults to 20m/index 5), plus the new "restore last band used" ask,
            // which the UDP path never had either. Gated on _directStartupBandResolved so this
            // never fires again later in the same connection if the band transiently reads as
            // unknown again (e.g. a momentary CAT hiccup) -- only the first attempt counts.
            //
            // 2.0.58 hardening (2.0.57 hardware miss -- rig left on the wrong frequency): this
            // block only ever runs ONCE per connection, so if it spends that one shot issuing a
            // SET_FREQUENCY while the rig's CAT link isn't up yet, the engine rejects it and the
            // exact-dial restore is lost for the whole session. Wait for the rig to be actually
            // reachable and idle first -- CAT healthy, not transmitting, not tuning. Under
            // Hamlib rigctld that means radio.CatOk == true; under WSJT-X CAT radio mode there
            // is no Jimmy-side CAT-health signal and RetuneBand can't drive the rig anyway, so
            // the CAT gate is skipped there and behavior is unchanged. This never tunes before
            // an authenticated Direct session either -- DirectPollTick only reaches
            // DirectApplyStatus after the session-token check passes. It is still bounded: the
            // instant CAT comes up (or immediately, in WSJT-X CAT mode) it fires exactly once;
            // if CAT never comes up it never tunes, which is correct -- there is no rig to move.
            // radio.CatOk == false means the engine has explicitly reported the CAT link down
            // (rig off, wrong port/baud, cable out) -- defer. null (health not yet reported by
            // this poll) or true both proceed: under Hamlib rigctld catOk goes non-null within a
            // poll or two of a healthy start, and the unknown-band fallback below still needs to
            // run when telemetry is merely sparse. WSJT-X CAT radio mode has no Jimmy-side CAT
            // health signal at all and RetuneBand can't drive the rig there anyway.
            bool startupRetuneSafe =
                (ctrl.Radio.Mode != RadioControlMode.HamlibRigctld || radio.CatOk != false)
                && !radio.Transmitting && !radio.Tuning;
            // Capture the prior-session restore targets on the first poll of this connection,
            // before the "persist confirmed snapshot" block lower in this method overwrites them
            // with the live current dial -- the retune below may not run for several more polls.
            if (!_startupRestoreCaptured)
            {
                _startupRestoreCaptured = true;
                _startupRestoreDialHz = ctrl.Radio.LastDialFrequencyHz;
                _startupRestoreBandIdx = ctrl.Radio.LastBandIdx;
                _startupRestoreTier = ctrl.Radio.LastTier;
            }
            if (!_directStartupBandResolved && startupRetuneSafe)
            {
                _directStartupBandResolved = true;

                // Release-audit finding, 2026-08-20 (startup dial/tier restore): restore the
                // last CONFIRMED tier before touching frequency at all -- jimmy-engine-host
                // always starts a fresh session hardcoded to Tier::Ft8 (main.rs's own startup
                // set_tier call; see this.mode's own comment above), so a prior FT4 session
                // silently reverted to FT8 on every restart with no correction. Only fires once
                // (guarded by _directStartupBandResolved same as the frequency fallback below)
                // and only when a real prior tier was actually confirmed and it differs from
                // the engine's own current default -- an unconfirmed LastTier (fresh install)
                // leaves the engine on its already-sane FT8 default rather than guessing.
                //
                // Release-audit finding, 2026-08-21: DirectSetTier used to be called
                // synchronously here, on the UI thread. Backgrounded now, same as every other
                // Direct command in this pass -- but unlike RetuneBand/ToggleTuningProcess/
                // SetOperatingMode, this one call site genuinely needs its own completion
                // SEQUENCED before the frequency-fallback decision below: RetuneBand's own
                // two-arg overload resolves a fallback band's frequency via bandToFreq(idx),
                // which reads freqsDict[mode] -- if the frequency fallback ran before the tier
                // restore's own network round-trip actually landed, it could compute the WRONG
                // tier's calling frequency (FT8's when FT4 was just requested, or vice versa).
                // ApplyStartupBandFallback is therefore called explicitly, once, either
                // immediately (no tier restore needed) or from the tier restore's own
                // BeginInvoke continuation (once it's actually landed) -- never both, never
                // neither. epoch mirrors DirectPollTick's own reconnect guard: if the engine
                // host crashes/restarts (ConnectDirectEngine bumps _directConnectionEpoch and
                // resets _directStartupBandResolved) while this tier restore is still in
                // flight, its now-stale completion must not touch `mode` or retune anything on
                // behalf of a connection that no longer exists.
                int epoch = _directConnectionEpoch;

                // Codex Audit 02 release blocker, 2026-08-21 (FT4/exact-frequency startup restore
                // race): this same DirectApplyStatus invocation's own "persist confirmed snapshot"
                // block further down (see its own comment) unconditionally overwrites
                // ctrl.Radio.LastDialFrequencyHz/LastBandIdx with THIS poll's live values -- the
                // actual current radio dial (wherever it happened to power up, not yet retuned) --
                // and it runs SYNCHRONOUSLY, later in this exact same method call, regardless of
                // whether the tier restore below is still in flight. Root-caused live:
                // ApplyStartupBandFallback used to read ctrl.Radio.LastDialFrequencyHz/LastBandIdx
                // directly, but by the time its continuation actually ran (after the persist block
                // below had already run, in this same synchronous call), those fields no longer
                // held the prior-session values they needed -- they held whatever this poll just
                // wrote. Capturing both here, before the persist block runs, is the fix:
                // ApplyStartupBandFallback below reads these captured values instead of the live
                // (by-then-overwritten) settings fields. 2.0.58: the capture now happens once at
                // the first poll of the connection (see _startupRestoreCaptured above), not here
                // -- the retune can be deferred several polls waiting on CAT, and the persist
                // block would have run on each of those, so reading the settings fields even here
                // is no longer soon enough.
                double capturedLastDialHz = _startupRestoreDialHz;
                int capturedLastBandIdx = _startupRestoreBandIdx;

                void ApplyStartupBandFallback()
                {
                    // Release-audit finding, 2026-08-21 (operator directive, unconditional --
                    // "always force it, no setting"): ALWAYS restore the operator's own last
                    // CONFIRMED exact FT8/FT4 dial on startup once one is known, even when the
                    // radio is already on a recognized ham band -- e.g. sitting on a CW/phone
                    // frequency for another purpose, or simply not exactly where the prior
                    // session left it. This is a deliberate broadening of the original,
                    // narrower 2026-08-20 fallback (which only ever corrected a totally
                    // UNRECOGNIZED band and otherwise left a recognized-but-different frequency
                    // alone) -- the operator explicitly chose exact-frequency session
                    // continuity over leaving the radio wherever it happened to power up.
                    // RetuneBand is idempotent (Nexus's own Engine::set_frequency re-confirming
                    // an already-correct dial is a harmless no-op), so this fires unconditionally
                    // whenever real prior-session data exists, without checking bandIdx first.
                    if (capturedLastDialHz > 0)
                    {
                        int? lastBandForDial = FreqToBandIdx(capturedLastDialHz / 1e6);
                        if (lastBandForDial != null)
                        {
                            // T18 fix, 2026-08-23: bandToSideband(...), not this overload's own
                            // "USB" default -- without this, startup's exact-dial restore alone
                            // (of every RetuneBand call site) ignored a configured non-default
                            // sideband for the restored band/mode.
                            RetuneBand(lastBandForDial.Value, (uint)capturedLastDialHz, "DirectInitialConnect", bandToSideband(lastBandForDial.Value));
                            return;
                        }
                        // A persisted dial that no longer resolves to any recognized band (e.g. a
                        // stale value left over from a since-changed band-plan/frequency-table
                        // configuration) falls through to the "no usable prior data" path below,
                        // same as if LastDialFrequencyHz had never been confirmed at all.
                    }

                    // No usable prior-session dial -- fresh install, or a stale/unresolvable one.
                    // Falls back to the original, narrower behavior: only correct a totally
                    // unrecognized band (leaves an already-recognized band/frequency alone, since
                    // there's no real prior-session data to prefer over it).
                    if (bandIdx == null)
                    {
                        int fallbackIdx = (capturedLastBandIdx >= 0 && capturedLastBandIdx < bands.Count)
                            ? capturedLastBandIdx
                            : 5; // 20m -- matches the UDP path's own InitialConnect default
                        if (bandToFreq(fallbackIdx) == null) fallbackIdx = 5; // no dial for this mode there
                        // RetuneBand is itself void/backgrounded (2026-08-21) -- it owns showing
                        // its own pending-status text or failure notification once the retune
                        // actually completes; see its own comment.
                        RetuneBand(fallbackIdx, "DirectInitialConnect");
                    }
                }

                if (!string.IsNullOrEmpty(_startupRestoreTier) && _startupRestoreTier != this.mode)
                {
                    string targetTier = _startupRestoreTier;
                    // Codex Audit 02 follow-up, 2026-08-21: DirectSetTier now routes through the
                    // ordered dispatcher (WsjtxClient.Direct.cs's own class comment, near the top of
                    // this file) instead of this call site opening its own independent Task.Run --
                    // the dispatcher already marshals onComplete onto the UI thread, same as
                    // ctrl.BeginInvoke did here before.
                    DirectSetTier(targetTier, (ok, resultingTier, periodSecs) =>
                    {
                        if (epoch != _directConnectionEpoch) return; // superseded by a reconnect

                        // Tier-confirmation redesign, 2026-09-15: same immediate
                        // requested-vs-resulting validation SetOperatingMode's own Alt+M switch
                        // uses -- see DirectSetTier's own comment for why the response is already
                        // authoritative, no waiting/polling required. A startup restore is just as
                        // capable of a genuine engine-side disagreement as a live switch, and the
                        // same safety response applies: never adopt the engine's unexpected tier,
                        // halt+disable TX, report clearly.
                        if (ok && !string.Equals(resultingTier, targetTier, StringComparison.OrdinalIgnoreCase))
                        {
                            HaltAndDisableTx();
                            Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error,
                                $"Tier mismatch: requested {targetTier}, engine reports {resultingTier}",
                                "Transmit disabled -- the engine did not apply the requested tier. Verify the tier and re-enable transmit manually."));
                            ApplyStartupBandFallback();
                            return;
                        }

                        if (ok)
                        {
                            this.mode = targetTier;
                            // Startup/restart mode-sync fix, 2026-08-24 (independent audit
                            // finding, CONFIRMED live): the engine and Jimmy's own tracked `mode`
                            // both correct to the restored tier here, genuinely fast (confirmed
                            // live: ~5ms after the first snapshot) -- but nothing here previously
                            // told the UI/announced status about it. The FIRST status render this
                            // session had already used `mode`'s earlier optimistic "FT8" default
                            // (DirectApplyStatus's own "if (string.IsNullOrEmpty(this.mode))
                            // this.mode = 'FT8'" lazy fallback, which always runs before this
                            // restore lands) and rendered plain text with no mode name in it at
                            // all -- so the operator was shown/told nothing about EITHER mode,
                            // and only found out the real (already-correct) mode later, whenever
                            // some unrelated status render happened to include it (this method's
                            // own header comment's "5ms" gap is misleadingly small: the STATUS
                            // TEXT itself doesn't refresh again until the next unrelated render,
                            // which can be much later). newMode=true is the exact same flag
                            // SetOperatingMode's own callback (Alt+M, an operator-driven switch)
                            // already sets, and WsjtxClient.Display.cs's own ShowStatus reads it
                            // to prefix the very next render with "{mode} mode, ..." -- making a
                            // startup RESTORE announce itself exactly the same way a live SWITCH
                            // already does, on the next poll tick rather than silently. UpdateRR73
                            // is the other piece of UI that reads `mode` directly (the "Use RR73"
                            // checkbox, FT4-only) -- ResetNego calls it once at connection start,
                            // before this restore has landed, so it also needs a fresh call here
                            // for the same reason.
                            newMode = true;
                            UpdateRR73();
                            // Independent audit finding, 2026-08-24 (the REAL root cause behind
                            // the visible symptom above -- confirmed by direct log/timing math,
                            // not just the display gap): trPeriod (WsjtxClient.cs) used to be
                            // computed exactly ONCE per connection and then left alone, guarded on
                            // "trPeriod == null" (UpdateTrPeriod, WsjtxClient.Protocol.cs) --
                            // DirectApplyStatus's own FIRST poll this session already computed it
                            // from the SAME stale optimistic "FT8" default (same lazy-fallback
                            // race as `mode` above, see that comment), and with trPeriod no longer
                            // null, nothing re-derived it again for the rest of the session.
                            // trPeriod is NOT cosmetic -- it directly drives even/odd period-parity
                            // math (WsjtxClient.cs's own IsEvenPeriod) and call-queue age expiry
                            // (CallQueueStore.cs), so a stale 15000ms (FT8) value under a real FT4
                            // session would silently mis-time period-boundary/parity decisions for
                            // the ENTIRE REST OF THE SESSION -- a genuine functional bug, not just
                            // a wrong label.
                            //
                            // Tier-confirmation redesign, 2026-09-15: the fix used to be resetting
                            // trPeriod to null here so UpdateTrPeriod's own fallback re-derived it
                            // on the NEXT poll. That is no longer necessary -- the resulting period
                            // is already known, authoritative, from this SAME DirectSetTier
                            // response (set_tier is synchronous; confirmed directly against the
                            // pinned Nexus source), so it is set directly, immediately, rather than
                            // nulled out and left for a later poll to re-derive.
                            trPeriod = periodSecs.HasValue ? (int?)Math.Round(periodSecs.Value * 1000.0) : null;
                            DebugOutput($"{Time()} [DIRECT] DirectInitialConnect: restored tier '{this.mode}'");
                            // Retest finding, 2026-08-24: newMode=true alone only primes the
                            // NEXT unrelated ShowStatus() render to include the corrected mode --
                            // it doesn't force one. Live retest showed that render can be many
                            // seconds away (or never come before the operator acts), so the
                            // operator heard/saw the stale pre-restore text, believed the restore
                            // hadn't happened, and pressed Alt+M themselves -- which actually
                            // TOGGLED the already-correct restored tier back to the wrong one.
                            // SetOperatingMode's own live-switch callback (WsjtxClient.Protocol.cs)
                            // already calls ShowStatus() directly instead of waiting; do the same
                            // here so the restore is announced immediately, not passively.
                            ShowStatus();
                        }
                        ApplyStartupBandFallback();
                    });
                }
                else
                {
                    ApplyStartupBandFallback();
                }
            }

            // Persist whenever a real band is confirmed, so the NEXT session can restore it --
            // cheap in-memory field write on every tick a real band is known; actual disk
            // persistence only happens once, on clean shutdown, via Controller_FormClosing's
            // existing Radio.SaveToIni call.
            if (bandIdx != null)
            {
                ctrl.Radio.LastBandIdx = (int)bandIdx;
                // Release-audit finding, 2026-08-20 (startup dial/tier restore): LastBandIdx
                // alone only remembers WHICH band, not the exact confirmed dial or which
                // FT8/FT4 tier was active -- see RadioSettings.LastDialFrequencyHz/LastTier's
                // own comment and this method's startup-restore block below for where these get
                // applied on the NEXT connection.
                // Never a WSPR dial or tier: the next start comes back on the FT mode, not beaconing.
                if (!InWspr && !InChat && _dialMovedFirstHz == 0 && FtDialMaySave(newDialFrequency, bandIdx))
                {
                    ctrl.Radio.LastDialFrequencyHz = newDialFrequency;
                    if (!string.IsNullOrEmpty(this.mode)) ctrl.Radio.LastTier = this.mode;
                }
            }
            if (InWspr) _wsprWindow?.RefreshStatus();
            if (InChat) _chatWindow?.RefreshStatus();
            UpdateMainTitle();

            // Root-caused live, 2026-08-09: this method built smsg.Transmitting from the radio
            // but never actually copied it into the class-level `transmitting` field ShowStatus()
            // reads (that field was only ever set by the UDP path's own status handler in
            // WsjtxClient.Protocol.cs) -- so direct-engine mode's status display never learned a
            // transmission was underway and always announced "Receiving", no matter what the
            // radio was actually doing.
            bool wasTransmitting = transmitting;
            transmitting = radio.Transmitting;
            bool transmittingChanged = wasTransmitting != transmitting;
            TrackOnAirTxMsg(snap, transmittingChanged && transmitting);
            RememberCalledOnHz(snap);
            _directPollSeq++;
            // Direct mode's own real transmitting-flag transition -- edge-triggered (only on an
            // actual change), matching the UDP path's ProcessTxStart/ProcessTxEnd exactly. See
            // NotificationCenter.OnTransmittingChanged's own comment.
            // Item 2: the physical radio.Transmitting edge is what SpeechCoordinator uses to
            // release AfterTx items and to DROP a still-pending AfterRx routine summary (stale RX
            // chatter must not be spoken once an over has begun) -- see OnPhysicalTxChanged.
            // An after-receive moment still waiting is said before the over starts (it would be
            // dropped as stale receive chatter once the over has begun).
            if (transmittingChanged && transmitting) FireAfterRxIfDue(force: true);
            if (transmittingChanged) Notify?.OnTransmittingChanged(transmitting);
            // Root-caused live, 2026-09-17 (advanced-list TX1/TX2 "not clearing" report): with
            // "Keep transmit list during transmit" unchecked, ShowAdvancedQueue's own
            // suppressTx1/suppressTx2 check is correct, but nothing was ever re-evaluating it at
            // the moment transmitting flips -- that used to be the classic UDP path's
            // ProcessTxStart()/ProcessTxEnd()'s job (see ShowAdvancedQueue's own "undoing
            // ProcessTxStart()'s clear" comment), but ProcessTxStart was deleted as dead code on
            // 2026-08-18 when this app moved to Direct engine mode, and nothing here ever grew an
            // equivalent hook. Until now, whichever side was actively transmitting only got
            // suppressed if a fresh decode happened to land on that exact side mid-transmission,
            // or a resize/layout pass incidentally called RefreshAdvancedLists() -- both
            // coincidental, which is why the operator saw it clear sometimes and not others.
            // RefreshAdvancedLists() itself already no-ops when Advanced UI isn't enabled.
            //
            // Follow-up fix, 2026-09-18 (W6H repro: stale TX list resurrected at the next receive
            // period): calling a full rebuild on EITHER edge of `transmitting` used to be unsafe,
            // because suppressTx1/suppressTx2 only guarded the snapshot while `transmitting` was
            // still literally true -- the instant it flipped back to false for the following
            // receive period, this same call re-evaluated them as "not suppressed" and rebuilt
            // straight from callQueue/callDict's own still-unremoved, merely-stale pre-transmit
            // entries (nothing here or in ShowAdvancedQueue ever actually removes them from the
            // queue -- that's TrimCallQueue's own separate, age-based job). The real fix is now in
            // ShowAdvancedQueue itself (a per-side latch that survives exactly this kind of full
            // rebuild, cleared only by a genuinely fresh same-side decode) -- this call site no
            // longer needs to special-case either direction of the edge.
            if (transmittingChanged) RefreshAdvancedLists();

            // Rx/Tx frequency control, 2026-08-27: the old mid-QSO "too many consecutive
            // transmits without being heard -> disable Tx and re-pick the best free frequency"
            // behavior is removed. It moved the operator's transmit slot out from under an
            // in-progress contact, which the frequency-control design explicitly rules out
            // ("Keep Tx stable during an active QSO"). Automatic best-frequency selection now
            // happens ONLY at the start of a CQ or a reply, never mid-QSO. consecTxCount is
            // still maintained (debug/status display) but drives no automatic action.
            if (wasTransmitting && !transmitting)
            {
                _closingOverDueUntilUtc = null;   // a closing over that was due has gone out
                if (ctrl.freqCheckBox.Checked)
                    consecTxCount++;
                else
                    consecTxCount = 0;
            }
            CheckCqResumeAfterClosingOver(snap.Qso?.TxNow);

            // Found live (release blocker follow-up, 2026-08-19): Jimmy's own `txEnabled` field
            // was NEVER reconciled from the engine's real state in Direct mode -- only ever
            // written locally by EnableTx()/DisableTx() at the moment JIMMY commands a change.
            // The engine can disable its own tx_enabled independently (its own QSO-sequencer/
            // retry logic, confirmed live: no HALT_TX was ever sent, yet a live SNAPSHOT query
            // showed the engine's real txEnabled already false while Jimmy's own field still
            // read true). That silent drift is what made DiscardCall()'s "give up" check log
            // "not in effect" and leave callInProg stuck forever -- see DirectRadioStatus.
            // TxEnabled's own comment for the full chain. Reconciled here, same level-triggered
            // pattern as transmitting/tuning above (DirectApplyDecodes' own discard check runs
            // immediately after this method in the same poll tick, so this is always fresh by
            // the time that check reads it).
            txEnabled = radio.TxEnabled;

            // Queue-age expiry (TrimCallQueue) used to live here too, alongside the retry-limit/
            // discard-give-up counter below -- both moved to DirectApplyDecodes' own new-slot
            // detection together, 2026-08-11. Root-caused live: "transmitting just started" can
            // never fire while just monitoring with nothing armed (by definition nothing is
            // transmitting then), so queue-age expiry silently never ran at all while listening
            // -- confirmed via a full session's debug log showing txMode:LISTEN throughout with
            // callQueue.Count only ever growing. TrimCallQueue itself is unrelated to any one
            // call's own attempt count, so it's still correctly driven by DirectApplyDecodes'
            // own new-slot trigger (a genuine per-period decode-cycle boundary, true whether or
            // not that period transmits -- see that method's own comment).
            //
            // Repeat-limit timing fix, 2026-08-24 (independent audit finding, CONFIRMED live --
            // KF4TST, Repeat Limit 3: attempts 1-3 transmitted normally, but on what would be
            // attempt 4 the radio ACTUALLY KEYED UP for about a second before Jimmy's own halt
            // landed). The discard-give-up counter got swept into that SAME 2026-08-11 move
            // alongside TrimCallQueue, but it needed the opposite fix: DirectApplyDecodes' own
            // new-slot trigger fires from a fresh decode becoming visible, which happens at
            // essentially the SAME moment the engine has already autonomously re-armed and
            // started transmitting the NEXT period (the engine's own QSO-continuation logic runs
            // on its own real-time clock, independent of Jimmy's poll) -- so by the time that
            // check ran, the disallowed attempt had already started keying the radio. Reactive,
            // not proactive. Triggering on "transmitting just ENDED" instead (the SAME
            // wasTransmitting/transmitting edge consecTxCount above already uses) checks the
            // count during the FOLLOWING receive period -- roughly one full period (7.5s FT4 /
            // 15s FT8) of lead time before the next period's TX would begin -- so
            // DirectSetTxEnabled(false) (inside DiscardCall(), via wasTxEnabled below) reaches
            // the engine well before it would otherwise re-key, not after. Placed after the
            // txEnabled reconciliation just above (not up with consecTxCount near the top of this
            // method) so DiscardCall()'s own "wasTxEnabled" capture reads this poll's fresh,
            // reconciled value, not a stale pre-poll one.
            if (wasTransmitting && !transmitting && discardCall != null && discardCall == callInProg)
            {
                ++discardCallCycleCount;
                AnnounceManualCallAttempt();   // "K1ABC, call 2 of 10", when asked for (Smart Mode off)
                if (discardCallCycleCount >= maxTxRepeat) DiscardCall();
            }

            // Smart QSO Start: ONE continuous calling effort per armed target/session. Every
            // actual transmitted calling over to the captured target -- the initial call,
            // ordinary repeated calling overs, calls after a busy yield, and calls after later
            // target-not-heard waiting -- counts toward the operator's Repeat Limit
            // (timeoutNumUpDown, read directly so "Optimize throughput" can never shorten an
            // operator-selected target's effort). Same transmitting-just-ended edge the per-call
            // discard counter above uses; the Smart Start calling phase never arms discardCall,
            // so the two never double-count. A busy yield keeps the running total (TargetMonitor.
            // ReturnToWaiting), so it is not restarted per ReplyTo. When the limit is reached the
            // whole effort is done: disarm Smart Start completely -- no further calling over.
            if (wasTransmitting && !transmitting
                && _smartStart.IsActive && _smartStart.AwaitingEngagement && !_smartStart.EngagedUs
                && string.Equals(callInProg, _smartStart.TargetCall, StringComparison.OrdinalIgnoreCase))
            {
                int repeatLimit = (int)ctrl.timeoutNumUpDown.Value;
                bool limitReached = _smartStart.NoteCallingOverTransmitted(repeatLimit);
                AnnounceSmartCallAttempt(repeatLimit);   // "K1ABC, call 3 of 10", when asked for
                if (limitReached) SmartStartRepeatLimitReached();
            }

            // Consecutive target-not-heard limit (2026-09-22 rework of the old "busy dead-end"
            // cap -- see TargetMonitor.NoteCallOverCompletedAndCheckNotHeardLimit for exactly what
            // counts as "heard"). Same transmitting-just-ended edge and guard as the Repeat Limit
            // check just above, but a SEPARATE if -- Repeat Limit's own && short-circuits before
            // reaching NoteCallingOverTransmitted once its condition is false, so this must not be
            // chained onto it; both need to run independently for every completed calling over.
            if (wasTransmitting && !transmitting
                && _smartStart.IsActive && _smartStart.AwaitingEngagement && !_smartStart.EngagedUs
                && string.Equals(callInProg, _smartStart.TargetCall, StringComparison.OrdinalIgnoreCase)
                && _smartStart.NoteCallOverCompletedAndCheckNotHeardLimit(ctrl.smartStartMaxStandbyRounds))
                SmartStartNotHeardLimitReached();

            // Premature "no response" fix (see _directNoResponseAwaitingCall). A real over to the
            // call in progress just ended: arm the "no response" timing gate and clear the
            // opportunity-complete flag. ShowStatus's "no response" clause now stays quiet until
            // the following receive opportunity (radio genuinely not transmitting) has completed
            // AND its decodes have been processed -- the period-boundary point in
            // DirectApplyDecodes. Not gated on curTxMsg here (its level-triggered refresh from
            // qso.txNow happens further down this method); the ShowStatus clause keeps its own
            // curTxMsg / ToCall == callInProg checks, this only adds the timing constraint.
            if (wasTransmitting && !transmitting && callInProg != null)
            {
                _directNoResponseAwaitingCall = callInProg;
                _directNoResponseOpportunityComplete = false;
                _directNoResponseFinalityPollsRemaining = 0;   // countdown starts at the next period boundary
            }

            // Mirrors the transmitting assignment above -- same root cause, same fix: without
            // this, the class-level `tuning` field (AudioLevel()'s own guard, Alt+T's status
            // text) never learned a real Tune (SET_TUNING) was underway in Direct mode.
            tuning = radio.Tuning;

            // Nexus's time-server clock report, for the clock check (CalcAvgTimeOffset) and the
            // clock-status hotkey (ReportClockStatus).
            _nexusClock = radio;

            // Meter feedback (Options > Radio): the whole Tune, or a few seconds after an F11/F12
            // press while transmitting (AudioLevel sets _meterFeedbackUntil).
            string meterSpeech = MeterFeedback.Update(ctrl.Radio.TxMeterFeedback,
                tuning || (transmitting && DateTime.UtcNow < _meterFeedbackUntil),
                radio.TxPoW, radio.AlcInZone, ctrl.NativeEngine.AudioOutputDevice, DateTime.UtcNow,
                m => DebugOutput($"{Time()} [METER-FEEDBACK] {m}"),
                startOfTune: tuning);
            if (meterSpeech != null)
                ctrl.WithHotkeyOrigin(_meterFeedbackOrigin, () => StatusView.ShowMessage(meterSpeech, false));

            // Direct-mode runaway-Tx backstop, 2026-08-28 (CONFIRMED live -- HB9TIH then NE5L),
            // revised 2026-08-31. After Jimmy logs a contact and clears callInProg on the engine's
            // RR73, the engine (Nexus State::Confirming) OWNS the legitimate closing exchange:
            // it re-sends RR73 while the just-worked station repeats its R-report, stops on that
            // station's own 73/RR73/RRR, and bounds a silent tail with its own wall-clock Tx
            // watchdog. Jimmy just does NOT count those closing overs against the orphan halt
            // (finishingTailOver). Anything else with no contact in LISTEN mode -- a different
            // call, not 73/RR73, an engine restart re-keying on its own -- is an ORPHAN: the
            // FIRST such over is tolerated, the SECOND trips HALT_TX + SET_TX_ENABLED 0 (exactly
            // as Escape does) and announces. Not gated on ctrl.freqCheckBox or any mode flag
            // beyond "LISTEN, no contact, not tuning".
            // S3 (2026-09-08) / Phase C (2026-09-14): the "is this over a closing 73/RR73?"
            // test now reads _curTxMsgSemantic -- the semantics cached the poll curTxMsg was
            // set, from that poll's own fresh qsoTxSemantics envelope -- rather than re-parsing
            // the RETAINED curTxMsg text on every poll (the engine may already report
            // qso.txNow == null during the tail, long after the envelope that matched the real
            // text was last on the wire). Partner identity also accepts Nexus's authoritative
            // Qso.Dxcall -- a strictly wider "this belongs to the finishing exchange, don't
            // count it as a runaway orphan", which only ever makes this transmit-safety
            // backstop less trigger-happy during a legitimate closing tail.
            bool finishingTailOverCandidate = _finishingCall != null
                && !string.IsNullOrEmpty(curTxMsg)
                && _curTxMsgSemantic != null && (_curTxMsgSemantic.IsRr73 || _curTxMsgSemantic.Is73)
                && (string.Equals(_curTxMsgSemantic.To, _finishingCall, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(snap.Qso?.Dxcall, _finishingCall, StringComparison.OrdinalIgnoreCase));
            // 2026-09-13 fix: only still exempt while under the per-episode cap (see
            // _finishingTailExemptedOvers's own comment) -- a repeat that arrives after the cap
            // is spent is no longer treated as the legitimate closing tail, however well it still
            // matches _finishingCall/curTxMsg, and falls through to ordinary orphan counting.
            // KF0MZU, 2026-10-01 -- Nexus's own semantics: while Nexus still reports the contact
            // Confirming with the station just logged, an over sent right after that station was
            // heard repeating its report is Nexus answering it (qso.rs: "DX repeated their
            // report -> re-sending our closing over", WSJT-X's behaviour). That is always part of
            // the contact, however many repeats it takes -- the cap below was halting a genuine
            // close on the second repeat. Only an over with NO fresh repeat behind it (the
            // CT2HEX case: the cap's own reason) still uses the cap and the orphan count.
            bool answeringRepeat = finishingTailOverCandidate
                && string.Equals(_closingRepeatCall, _finishingCall, StringComparison.OrdinalIgnoreCase)
                && _closingRepeatSlot.HasValue && radio.Slot >= _closingRepeatSlot.Value
                && radio.Slot - _closingRepeatSlot.Value <= MaxClosingRepeatSlots
                && string.Equals(snap.Qso?.State, "Confirming", StringComparison.OrdinalIgnoreCase)
                && string.Equals(snap.Qso?.Dxcall, _finishingCall, StringComparison.OrdinalIgnoreCase);
            bool finishingTailOver = finishingTailOverCandidate
                && (answeringRepeat || _finishingTailExemptedOvers < MaxFinishingTailExemptedOvers);
            // ...and the one 73 Nexus sends answering the worked station's late RR73/RRR.
            bool lateCloseAnswer = _lateCloseCall != null
                && !string.IsNullOrEmpty(curTxMsg) && _curTxMsgSemantic != null && _curTxMsgSemantic.Is73
                && string.Equals(_curTxMsgSemantic.To, _lateCloseCall, StringComparison.OrdinalIgnoreCase)
                && _lateCloseSlot.HasValue && radio.Slot >= _lateCloseSlot.Value
                && radio.Slot - _lateCloseSlot.Value <= MaxClosingRepeatSlots;

            // Chat modes and WSPR (KC1QXL 2026-12-23): a long JS8 message is several overs with no FT
            // contact, as are RTTY, PSK, JTTY and CW sends and WSPR beacons. They come from the
            // operator's own Enter or Transmit beacon, and Nexus's own transmit watchdog guards them,
            // as in Nexus. This backstop is for the FT modes only.
            if (callInProg != null || txMode != TxModes.LISTEN || tuning || finishingTailOver || lateCloseAnswer || InChat || InWspr)
            {
                if (lateCloseAnswer && wasTransmitting && !transmitting) { _lateCloseCall = null; _lateCloseSlot = null; }   // answered
                _directOrphanTxOvers = 0;
                _directOrphanExemptSlot = null;   // a real contact / finishing tail -- no stale exemption
                // Consume one unit of the exemption -- only at the actual transmitting-just-ended
                // edge (mirrors _directOrphanTxOvers's own increment site below), never on every
                // poll a matching decode merely stays in view.
                if (finishingTailOver && wasTransmitting && !transmitting)
                {
                    if (answeringRepeat) { _closingRepeatCall = null; _closingRepeatSlot = null; }   // this repeat is answered
                    else _finishingTailExemptedOvers++;
                }
            }
            else if (wasTransmitting && !transmitting)
            {
                // Problem 1 / KB2SLO fix (Part B): the end of the very slot Jimmy was still
                // physically transmitting when a mid-TX completion cleared callInProg is NOT an
                // orphan -- it is the tail of the report/exchange we were legitimately sending.
                // Exempt that ONE slot end (matched by the engine's own slot counter; the
                // exemption is consumed on this first edge regardless of whether it matched).
                bool exemptThisTxEnd = _directOrphanExemptSlot.HasValue
                    && (radio.Slot == _directOrphanExemptSlot.Value || radio.Slot == _directOrphanExemptSlot.Value + 1UL);
                _directOrphanExemptSlot = null;

                if (exemptThisTxEnd)
                {
                    DebugOutput($"{Time()} [DIRECT] runaway-Tx backstop: not counting the in-flight TX slot that ended right after a mid-transmission completion (slot {radio.Slot})");
                }
                else if (++_directOrphanTxOvers >= 2)
                {
                    DebugOutput($"{Time()} [DIRECT] runaway-Tx backstop: {_directOrphanTxOvers} orphaned overs with no callInProg in LISTEN mode -- halting");
                    HaltAndDisableTx();
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Transmit stopped",
                        "the radio was transmitting with no contact in progress"));
                    _directOrphanTxOvers = 0;
                }
            }

            // Rx/Tx audio offsets: read back the engine's live values every poll so the
            // accessible frequency controls (Announce Rx/Tx, Tx<->Rx exchange, Set Tx
            // frequency) always report and act on what the engine is actually doing, not on a
            // stale value Jimmy last commanded. Jimmy remains the only thing that MOVES them
            // (DirectSetTxOffset / DirectSetRxOffset). rxOffset/txOffset are 0 until the first
            // snapshot arrives -- callers treat 0 as "unknown", same as dialFrequency.
            if (radio.RxOffsetHz > 0) rxOffset = (uint)Math.Round(radio.RxOffsetHz);
            if (radio.TxOffsetHz > 0) txOffset = (uint)Math.Round(radio.TxOffsetHz);
            engineHoldTxFreq = radio.HoldTxFreq;

            UpdateTrPeriod(smsg);

            // Added 2026-08-10: Direct mode's own equivalent of the UDP path's ProcessTxStart/
            // ProcessTxEnd (WsjtxClient.Protocol.cs) -- neither of those ever runs here, so
            // without this, curTxMsg/txMsg (drives the "sending X" status text) and QSO
            // completion/logging (LogQso, gated on txMsg being 73/RR73) were both permanently
            // dead in Direct mode -- root-caused live, 2026-08-10, from a real QSO that never
            // logged. Uses the engine's own qso.txNow (the real, authoritative "what am I
            // actually sending") rather than trying to reconstruct it from anything Jimmy itself
            // commanded: Jimmy only ever tells the engine WHO to reply to (DirectSendReply), the
            // engine's own QSO sequencer decides the exact on-air text. Deliberately
            // level-triggered (checked every poll, not edge-triggered off transmittingChanged
            // above): tx_now can already have advanced to the next step's text by the time a
            // transmitting-just-ended transition is observed on a 1s poll, so re-checking every
            // tick this method runs is what reliably catches it.
            //
            // The LogQso() call below still needs its OWN explicit "already logged" guard even
            // though ClaimLiveLoggedQso already dedupes the actual database write -- confirmed
            // live, 2026-08-10: with no guard, a real QSO with K7F triggered "Logged QSO with
            // K7F" three times, one per poll tick, because tx_now keeps reporting the same sent
            // 73 text for several seconds (as long as the engine is still on that QSO step), not
            // just for the one tick the transmission ended on. RequestLog's sound/notify/
            // logList.Add side effects are unconditional -- only the ADIF/DB write itself is
            // gated by ClaimLiveLoggedQso -- so without this guard the database stayed correct
            // (one entry) but the operator heard three duplicate "Logged" dings for one QSO.
            // Root-caused live, 2026-08-11: the engine reports Qso.TxNow == null as soon as ITS
            // OWN sequencer considers the QSO done -- which happens before the final 73 has
            // actually finished transmitting over the air. Clearing curTxMsg to null right then
            // (the old unconditional assignment below) wiped out the "sending 73" text before
            // the ShowStatus() render for the real, physical transmitting=true tick ever got a
            // chance to show it -- the operator heard "Transmitting..." with no payload at all
            // for the QSO's actual final 73. Only ever overwrite curTxMsg with a REAL message;
            // once the engine goes quiet, just keep showing whatever it last said until a new
            // callInProg gives it something new to report.
            // Normalize the engine's TxNow the SAME way incoming decodes are normalized
            // (WsjtxMessage.NormalizeDecodedMessage) so transmitted and received Direct text
            // are consistent. In practice TxNow only ever needs the hashed-call unwrap here:
            // "<W1AW/2> KB0UZT 73" -> "W1AW/2 KB0UZT 73". Left bracketed, every WsjtxMessage
            // parser used just below -- ToCall, Is73orRR73, IsReport, IsRogerReport, IsRogers --
            // and Payload (Display) bail on IsInvalid() (true for any '<'/'>'), so ToCall(curTxMsg)
            // never equals callInProg (stored bracket-free) and the whole completion block below
            // is skipped: the compound-call QSO is never logged, callInProg wedges until a band
            // change / Halt / restart, and the operator hears "sending ." with no payload.
            // CONFIRMED live 2026-08-30 (W1AW/2 stalled ~3 min, unlogged).
            string newTxMsg = WsjtxMessage.NormalizeDecodedMessage(snap.Qso?.TxNow);
            if (!string.IsNullOrEmpty(newTxMsg) && newTxMsg != curTxMsg)
            {
                curTxMsg = newTxMsg;
                txMsg = newTxMsg;
                curTxPayload = null;
                // Phase C (2026-09-14): capture the TX semantics THIS poll, while
                // snap.QsoTxSemantics is still fresh for the exact text just adopted -- reused
                // on every later poll curTxMsg stays retained/unchanged (below), rather than
                // re-deriving it from the text on every read, even on a poll whose OWN envelope
                // happens to be transiently absent.
                _curTxMsgSemantic = SemanticExtensions.EffectiveTxSemantic(newTxMsg, snap.QsoTxSemantics, myCall);
                NoteCallAgainAfterLogged(_curTxMsgSemantic, snap.Qso?.Dxcall);
            }

            // ── Post-Stage-12 cleanup S3 (2026-09-08): the transmitted-message PROTOCOL FACTS
            //    below (did WE send a report? a roger-report? the final 73/RR73? a bare RRR?)
            //    now come from Nexus's OWN parse of qso.txNow via EffectiveTxSemantic -- the
            //    EngineHost `qsoTxSemantics` envelope when it is present AND the cutover is on,
            //    otherwise Jimmy's WsjtxMessage parse of the already-normalized curTxMsg, which
            //    is byte-identical to the direct WsjtxMessage.Is*/IsReport calls this replaced
            //    (SemanticDecode.FromWsjtxMessage calls exactly those). Jimmy is no longer
            //    independently interpreting its own FT8/FT4 transmission when Nexus can tell it.
            //
            //    PARTNER IDENTITY ("is this over to the call in progress?") comes from Nexus's
            //    Qso.Dxcall -- the bracket-free callsign the sequencer is actually working --
            //    NOT from the TX text's "to". A hashed compound call (`<W1AW/2>`) stays
            //    bracketed even after Nexus's own Msg::unhashed (issue #84: a compound call
            //    cannot ride an ordinary frame bare), so matching qsoTxSemantics.to against a
            //    bare callInProg would re-open the 2026-08-30 W1AW/2 completion wedge. Dxcall
            //    does not have that problem. When the envelope is absent (older host, listening
            //    edge, rollback) the bracket-free curTxMsg (NormalizeDecodedMessage) +
            //    WsjtxMessage.ToCall keeps the exact prior behaviour, W1AW/2 fix included.
            // Phase C: reuse the semantics cached when curTxMsg was set, above -- not a fresh
            // re-derivation from curTxMsg's text on every poll. Falls back to a direct compute
            // only if somehow nothing was ever cached (e.g. curTxMsg pre-dates this field).
            AdoptEnginePartnerSpelling(snap);
            var txSem = _curTxMsgSemantic ?? SemanticExtensions.EffectiveTxSemantic(curTxMsg, snap.QsoTxSemantics, myCall);
            bool txSemFromNexus = snap.QsoTxSemantics != null;
            string engineQsoPartner = snap.Qso?.Dxcall;
            // "The current TX over is addressed to <who>." Nexus's Dxcall is authoritative when
            // the TX envelope is on the wire; otherwise _curTxMsgSemantic.To -- the semantics
            // cached when curTxMsg was set (Phase C), NOT a fresh re-parse of curTxMsg's text.
            // Safe to compare directly against a bare callInProg (unlike before Stage 13):
            // SemanticDecode.FromNexus now canonicalizes a hashed compound call's brackets on
            // ingestion (the same fix that closed the VP5/K5UR incident), and EffectiveTxSemantic
            // -> FromNexus is the exact same code path this field is built from, so it can no
            // longer reopen the W1AW/2 wedge this comment used to warn about.
            bool TxOverAddressedTo(string who) =>
                !string.IsNullOrEmpty(who)
                && (txSemFromNexus && !string.IsNullOrEmpty(engineQsoPartner)
                    ? string.Equals(engineQsoPartner, who, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(_curTxMsgSemantic?.To, who, StringComparison.Ordinal));

            if (!string.IsNullOrEmpty(curTxMsg) && callInProg != null && TxOverAddressedTo(callInProg))
            {
                if (txSem.IsReport || txSem.IsRReport)
                {
                    if (!sentReportList.Contains(callInProg))
                        sentReportList.Add(callInProg);
                    // The value actually on the air -- what the log's rst_sent records.
                    if (txSem.ReportDb.HasValue)
                        sentReportDb[callInProg] = txSem.ReportDb.Value;
                }
                // 2026-09-26: a QUIET finish -- Nexus's Hound rule ends the QSO on the Fox's RR73
                // and sends NOTHING after it (a 73 would land in the Fox's own segment), so no
                // 73/RR73 ever becomes our "now sending" text. Nexus's own sequencer state is
                // the authority on completion: "done" for this partner with nothing left to send
                // completes the contact through exactly the same log-once path below.
                bool engineDoneQuietly = snap.Qso != null
                    && string.Equals(snap.Qso.State, "done", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrEmpty(snap.Qso.TxNow)
                    && string.Equals(snap.Qso.Dxcall, callInProg, StringComparison.OrdinalIgnoreCase);
                if (txSem.IsRr73 || txSem.Is73 || engineDoneQuietly)
                {
                    // Mirrors the UDP path's ProcessTxEnd (WsjtxClient.cs, Is73orRR73(txMsg)
                    // branch): once the final 73/RR73 to callInProg is on its way, the QSO is
                    // over and callInProg must be cleared. Without this, Direct mode never
                    // cleared it at all -- root-caused live, 2026-08-11, from a real session
                    // where ShowStatus() kept re-announcing one already-logged QSO's stale info
                    // ("previous RR73") for 19+ minutes afterward instead of returning to normal
                    // "N available stations" status, because callsWaiting is only computed when
                    // callInProg == null (WsjtxClient.Display.cs).
                    if (!ContactOnRecord(callInProg))
                        LogQso(callInProg);

                    // Finding 2, 2026-08-28 (read-only audit): only tear the QSO down if the
                    // local logbook write actually landed. RequestLog adds to logList only on a
                    // successful (or already-committed) write; a failed write leaves logList
                    // clean, releases the dedup claim, and sets _liveLogWriteFailedCall. Keep
                    // callInProg set in that case so this branch re-enters on the next poll
                    // (curTxMsg is still the 73/RR73) and the write is retried, instead of
                    // clearing callInProg and leaving the contact permanently unlogged with no
                    // path back. "Nothing to log at all" (no report on record -- a partial
                    // exchange) is NOT a failed write: fall through and tear down as before so a
                    // broken exchange can't wedge callInProg forever.
                    bool onRecord = ContactOnRecord(callInProg);
                    // Write-fail retry, now BOUNDED (audit finding 2026-08-30 -- see
                    // _directWriteFailRetries' own comment). ++ only reached once the earlier
                    // !onRecord / same-failed-call guards pass, so it doesn't tick on a healthy
                    // completion or for some other call.
                    bool writeFailedForThisCall = !onRecord && _liveLogWriteFailedCall == callInProg;
                    bool writeFailedRetry = writeFailedForThisCall
                        && ++_directWriteFailRetries <= MaxDirectWriteFailRetries;
                    // KF4CCG race, 2026-08-29 (CONFIRMED live -- see _directRr73LogRetries's own
                    // comment): the engine's Qso.TxNow flips to the final RR73 in the SAME ~1s poll
                    // that first decodes the DX's roger-report, and DirectApplyStatus runs BEFORE
                    // DirectApplyDecodes ingests that decode -- so LogQso() just above found no
                    // report from the DX on record yet and silently no-op'd. Before this the QSO
                    // was still torn down here: it then went unlogged until CheckLateLog rescued it
                    // ~60s later on the DX's literal 73, the engine kept re-sending an orphaned
                    // RR73 in between (the runaway backstop had to halt it), and the roger-report
                    // was never announced (no callInProg to attach it to). Hold callInProg one more
                    // poll whenever WE have sent a report (a real, completable QSO) and it still is
                    // not on record: the roger lands later in this same tick, so the next poll's
                    // LogQso() succeeds and the "logged" cue fires at the right moment. Bounded by
                    // MaxDirectRr73LogRetries so a genuinely one-sided exchange still tears down;
                    // CheckLateLog stays the final net for a real trailing 73/RR73.
                    // Gated on "no write failure recorded for this call" (not on !writeFailedRetry,
                    // which flips back to false once the write-fail budget is spent) so the two
                    // holds stay mutually exclusive by construction -- this one is only ever the
                    // decode-ingest race, never a disk problem.
                    bool awaitingRogerDecode = !onRecord && _liveLogWriteFailedCall != callInProg
                        && sentReportList.Contains(callInProg)
                        && ++_directRr73LogRetries <= MaxDirectRr73LogRetries;

                    if (writeFailedRetry || awaitingRogerDecode)
                    {
                        DebugOutput($"{Time()} [DIRECT] '{callInProg}' not on record yet ({(writeFailedRetry ? $"local write failed, poll {_directWriteFailRetries}/{MaxDirectWriteFailRetries}" : $"awaiting roger decode, poll {_directRr73LogRetries}/{MaxDirectRr73LogRetries}")}) -- keeping callInProg set, will retry next poll");
                    }
                    else
                    {
                    // Reached the else with an unrecovered failed write means the bounded retry
                    // above is spent -- tell the operator once it's being abandoned, then tear
                    // down normally (re-arms the orphan-Tx backstop, ends the per-poll retry).
                    if (writeFailedForThisCall)
                        Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, $"QSO with {callInProg} still not saved",
                            "the local logbook write kept failing -- this contact was not recorded"));
                    string justWorkedCall = callInProg;
                    // 2026-12-09 (KC1QXL / KO3B): the station signed off (RR73/RRR/73) to our
                    // grid call before any report was exchanged. Nexus's sequencer calls that
                    // done and sends its 73, and Nexus does not log it -- neither does Jimmy
                    // (operator, 2026-12-09). It used to end here in silence; say it once.
                    if (!onRecord && !writeFailedForThisCall
                        && snap.Qso != null
                        && string.Equals(snap.Qso.State, "done", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(snap.Qso.Dxcall, justWorkedCall, StringComparison.OrdinalIgnoreCase)
                        && !sentReportList.Contains(justWorkedCall)
                        && !RecdReport(justWorkedCall) && !RecdRogerReport(justWorkedCall))
                    {
                        DebugOutput($"{Time()} [DIRECT] '{justWorkedCall}' signed off with no report exchanged -- not logged (as Nexus)");
                        Notify?.Publish(new QsoNotLoggedNoReportEvent(SC(justWorkedCall)));
                    }
                    // Enter "Finishing" ONLY for a genuine, logged completion (onRecord) -- NOT
                    // for an abandoned-unsaved write-fail QSO or a partial exchange with nothing
                    // to log, which also reach this else. While set, the runaway backstop below
                    // does not count the engine's RR73/73 closing overs to this station as
                    // orphans (Nexus owns that exchange and its own wall-clock watchdog bounds a
                    // silent tail) -- up to MaxFinishingTailExemptedOvers of them (2026-09-13);
                    // it is also cleared by that station's own 73/RR73/RRR decode.
                    if (onRecord)
                    {
                        _finishingCall = justWorkedCall;
                        _finishingTailExemptedOvers = 0;   // a fresh episode gets its own full allowance
                        _closingOverDueUntilUtc = DateTime.UtcNow.AddMilliseconds((trPeriod ?? DefaultTrPeriodMs(mode)) + 3000);
                        // Problem 1 / KB2SLO fix (Part A): mark that the finishing latch was set
                        // THIS poll tick, so the DX's own signoff decode -- which, when its RR73
                        // lands on a Jimmy TX-slot edge, is the SAME decode that just completed
                        // the QSO -- does not clear it in DirectApplyDecodes later in this same
                        // tick, before any engine closing over has gone out.
                        _finishingCallSetThisPoll = true;
                    }
                    // Problem 1 / KB2SLO fix (Part B): if we are completing MID-transmission
                    // (Nexus advanced qso.txNow to the closing 73 while this slot was still on
                    // the air), the end of THIS slot is the tail of the report we were
                    // legitimately sending -- not an orphan. Record it so the next
                    // transmitting->false edge is not counted (see the orphan check above).
                    if (transmitting)
                        _directOrphanExemptSlot = radio.Slot;
                    // EndContact(Completed) = SetCallInProg(null) (which also zeroes the RR73/
                    // write-fail retry counters on the call transition) + the _contactEpoch bump.
                    // It deliberately leaves curTxMsg alone (the final 73 still announces as it
                    // finishes) and leaves curCmd/replyCmd/replyDecode to the conditional clear
                    // just below, which is completion-specific ("was this the reply that finished").
                    EndContact(ContactEndReason.Completed);

                    // T16 fix, 2026-08-23 (CONFIRMED bug, CRITICAL -- W5PF, 2026-08-21): dequeue
                    // the just-completed call regardless of txMode. Previously RemoveCall only
                    // ran "if (txMode == TxModes.CALL_CQ)" below -- Listen/Reply-mode completions
                    // (the W5PF reproduction: replyRR73CheckBox reply flow, not Call-CQ) had NO
                    // completion dequeue at all, leaving the finished call in CallQueueStore where
                    // ShowStatus's "first"/"to you" wording (WsjtxClient.Display.cs) kept treating
                    // it as still waiting to be worked. RemoveCall is still defensive here (the
                    // worked call is normally already dequeued by ReplyTo()'s own now-deferred-to-
                    // success removal -- see that method's own comment -- but a QSO started some
                    // other way, e.g. a typed/manual call, may not have been). _completedThisPollTick
                    // additionally blocks ProcessDecodeMsg's RR73 courtesy-reply branch from
                    // immediately re-admitting this exact call if its own RR73 decode is processed
                    // later in this SAME tick (see that field's own comment) -- confirmed exactly
                    // this shape in the W5PF log evidence ("1 to you, W5PF first" right after
                    // logging).
                    _callQueueStore.RemoveCall(justWorkedCall);
                    _completedThisPollTick.Add(justWorkedCall);
                    // curCmd/replyCmd/replyDecode only ever describe the reply that just finished
                    // -- clear them so nothing downstream can attribute stale finished-QSO text to
                    // whatever gets selected/replied-to next. (curTxMsg is deliberately left alone
                    // -- see the "only ever overwrite curTxMsg with a REAL message" comment above;
                    // it is flushed on a confirmed band change instead, T19, ClearTransientBandState.)
                    // Phase C (2026-09-14): reads the identity cached alongside curCmd at the
                    // moment it was built (_curCmdSemantic), not a re-parse of curCmd's text --
                    // closes the gap the Stage 12 audit flagged as intentionally retained.
                    if (justWorkedCall.Equals(_curCmdSemantic?.From, StringComparison.OrdinalIgnoreCase))
                    {
                        curCmd = null;
                        replyCmd = null;
                        replyDecode = null;
                        _curCmdSemantic = null;
                    }

                    // Release-audit finding, 2026-08-20 (Call-CQ auto-resume): the classic UDP
                    // path's own OnQsoLogged used to re-arm calling CQ here (CancelQso +
                    // SetupCq(true)) once a QSO finished -- removed along with the rest of the UDP
                    // dispatcher and never ported to Direct mode, leaving Call CQ mode idle (TX
                    // enabled, but no further CQ ever transmitted) after the very first completed
                    // contact. Only in Call-CQ mode: Listen mode must keep waiting on the queue,
                    // not start transmitting on its own.
                    if (txMode == TxModes.CALL_CQ)
                    {
                        // CALL_CQ completion also zeroes the per-attempt cycle fields before
                        // re-arming CQ (LISTEN completion deliberately does not -- preserved from
                        // the pre-EndContact behavior, where only this branch called CancelQso()).
                        xmitCycleCount = 0;
                        txTimeout = false;
                        timedOutCall = null;
                        // 2026-11-18: not SetupCq right here -- Call CQ is now Nexus's CQ run,
                        // and starting it replaces the contact, so our closing RR73/73 (still
                        // only queued when the roger has just been decoded) would never go out.
                        // See ScheduleCqResumeAfterClosingOver.
                        ScheduleCqResumeAfterClosingOver();
                    }
                    }   // end Finding-2 "write landed" else -- teardown only when the QSO is on record

                    // Note (runaway-RR73 investigation, 2026-08-28): in LISTEN mode the engine's
                    // own QSO sequencer can keep re-sending this RR73 every slot after callInProg
                    // is cleared here, if the worked station never cleanly hears it. An explicit
                    // DirectSetTxEnabled(false) here would stop that at the source, but it also
                    // drops the engine's tx_enabled between every contact -- which silently
                    // disables ProcessDecodeMsg's own txEnabled-gated "unsolicited 73 -> drop the
                    // stale queue entry" pruning for the whole gap until the operator's next
                    // reply. The _directOrphanTxOvers backstop in DirectApplyStatus catches the
                    // runaway instead (within ~2 overs) without touching the between-contacts
                    // state -- see its own comment.
                }
                else if (txSem.IsRrr && IsLogEarly(callInProg)
                         && (RecdReport(callInProg) || RecdRogerReport(callInProg)) && sentReportList.Contains(callInProg))
                {
                    // Finding 1, 2026-08-28 (read-only audit): mirrors the removed UDP
                    // ProcessTxEnd() early-log path. When WE send the roger as a bare RRR
                    // (engine Settings.prefer_rrr -- NOT wired through from Jimmy today, so this
                    // stays dormant until it is) with signal reports already exchanged both
                    // ways, "Log early, after RRR" (IsLogEarly: operator opted in AND not a new
                    // DXCC / higher priority) logs the QSO now rather than risk losing it if the
                    // trailing 73 never goes out. Does NOT clear callInProg -- the QSO continues;
                    // the Is73orRR73 branch above tears it down when the 73 is sent. logList /
                    // _liveLoggedQsoKeys dedupe so that later 73 cannot double-log. Also retries
                    // a failed early-RRR write on the next poll, same as Finding 2 above.
                    if (!ContactOnRecord(callInProg))
                        LogQso(callInProg);
                }
            }

            // Compounding the above: this poll runs every DirectPollIntervalMs (1s) regardless
            // of whether anything actually changed, and ShowStatus()'s own "defer while nothing
            // special is happening" batching is deliberately skipped whenever callInProg is set
            // (an active exchange's real-time info must never be delayed -- see that check's own
            // comment). The UDP path never has this problem because IT only calls ShowStatus()
            // when something in its own status handler actually changed (see e.g. its "if
            // (!transmitting) ShowStatus();" on a frequency change), not from an unconditional
            // fixed-interval timer. Match that discipline here: a poll where nothing in this
            // method's own domain changed already gets its ShowStatus() call for free from
            // whatever real event is happening (a new decode arriving drives ShowStatus() itself,
            // same shared pipeline as the UDP path) -- forcing another one here on every single
            // tick just re-announces identical, already-spoken status once a second, which is
            // exactly what read as "just says Receiving over and over" during an active QSO
            // (callInProg set -> deferral bypassed -> immediate re-announce every tick).
            if (!_directFirstStatusShown || newBand || transmittingChanged)
            {
                _directFirstStatusShown = true;
                ShowStatus();
            }
        }

        // Set in the new-slot block below; consumed once at the END of DirectApplyDecodes after
        // this tick's decodes have been ingested. That is the real "AfterRx" point -- the
        // receive period finished AND Jimmy has processed its decodes -- for SpeechCoordinator.
        private bool _directReceiveCycleCompletedThisTick;

        // Premature "no response" fix (KR4NO / K4JC live-radio audit, 2026-09-08). "No response"
        // must NOT be announced at the transmitting->false edge: that edge is the START of the
        // following receive opportunity, before its decodes exist, so a reply later in the same
        // slot arrives after Jimmy has already said "no response". DirectApplyStatus also runs
        // BEFORE DirectApplyDecodes every tick, so the status render on the transmit-ended tick
        // never sees that tick's decode batch either.
        //
        // _directNoResponseAwaitingCall is armed with callInProg on the actual transmitting->false
        // edge (a real over ended -- see the arm site in DirectApplyStatus). The ShowStatus
        // "no response" clause then stays suppressed (NoResponseOpportunityComplete) until a
        // subsequent receive opportunity in which the radio was genuinely NOT transmitting has
        // completed with its decodes processed -- the period-boundary point at the end of
        // DirectApplyDecodes, the same signal Notify.OnPeriodBoundary() uses. A nominal FT8
        // TX-side slot in which Jimmy yielded and never keyed still counts as receive evidence:
        // the test is the real radio.Transmitting flag at the boundary, not slot parity (mirrors
        // OnReceivePeriodComplete's own weTransmittedThisSlot gate). If the target answered us,
        // or was heard working someone / CQing, ShowStatus's own curRxPayload / "received ..."
        // path supersedes this clause as before. Re-armed on every real transmit-end so each
        // unanswered opportunity can surface "no response" exactly once, at the right time. This
        // does NOT touch Repeat Limit counting (discardCallCycleCount / NoteCallingOverTransmitted
        // both stay on the transmitting->false edge, unchanged).
        private string _directNoResponseAwaitingCall;
        private bool _directNoResponseOpportunityComplete;
        // 5N0YEN live-radio audit (2026-09-08): the slot number advancing is only the FIRST of
        // the ~3 snapshots Nexus can spread one receive period's decodes across (same reason the
        // deferred Smart Start auto-start holds for PendingAutoStartFinalityPolls). a7caf4a
        // finalized "no response" on that first snapshot, so a target reply / activity decode
        // landing a poll or two later still arrived after "no response" had been committed. When
        // the period boundary is reached this is armed instead of finalizing immediately, and
        // "no response" is only committed once the window has elapsed with the target still
        // unheard and the radio still not transmitting.
        private int _directNoResponseFinalityPollsRemaining;

        // "No response" is only truthful once BOTH facts hold: (a) at least one ACTUAL completed
        // calling over has gone to THIS exact target, and (b) a real listening opportunity has
        // then finished with its decodes processed.
        //
        // EA3HMM live-radio audit (2026-09-09): the old pass-through -- "return true when
        // _directNoResponseAwaitingCall doesn't match this call" -- let "no response" render
        // BEFORE the first over. In Direct mode both facts are already captured:
        //   * _directNoResponseAwaitingCall is armed ONLY on a real wasTransmitting->false edge,
        //     so it matching `call` proves an over to `call` completed;
        //   * _directNoResponseOpportunityComplete is set ONLY by the deferred finalize block,
        //     after a non-transmitting period's decodes were processed.
        // Before the first over the awaiting-call does not match -> block, so "no response" is
        // impossible for a target Jimmy has not yet transmitted to (live: "EA3HMM, no response"
        // rendered at 05:20:13, ~2 s before the first physical over began). A non-Direct render
        // path (legacy UDP / a status render with no Direct QSO) keeps the old pass-through --
        // there is no Direct timing state there and the caller's own conditions govern.
        internal bool NoResponseOpportunityComplete(string call)
        {
            if (string.IsNullOrEmpty(call)) return true;
            if (_directConnected)
                return string.Equals(_directNoResponseAwaitingCall, call, StringComparison.OrdinalIgnoreCase)
                       && _directNoResponseOpportunityComplete;
            return true;
        }

        // The lists are drawn once per snapshot, not once per new decode or call in it
        // (2026-12-06, KB0UZT's measuring reports: on a busy band the repeated redraws were the
        // largest single cost of applying a snapshot). While this is above zero, Raw Decodes and
        // the call list wait whole, and TX1/TX2 keep their snapshots current (the status line
        // and its speech count them) but wait to be drawn. The wrapper below draws each list
        // that changed once at the end.
        private int _listBatchDepth;
        private bool _rawDecodesDirty, _callQueueDirty, _tx1DrawDirty, _tx2DrawDirty;

        private void DirectApplyDecodes(DirectSnapshot snap) => InListBatch(() => DirectApplyDecodesBody(snap));

        private void InListBatch(Action work)
        {
            _listBatchDepth++;
            try { work(); }
            finally
            {
                _listBatchDepth--;
                if (_listBatchDepth == 0)
                {
                    if (_callQueueDirty) { _callQueueDirty = false; ShowQueue(); }
                    if (_tx1DrawDirty) { _tx1DrawDirty = false; DrawTx1List(); }
                    if (_tx2DrawDirty) { _tx2DrawDirty = false; DrawTx2List(); }
                    if (_rawDecodesDirty) { _rawDecodesDirty = false; ShowRawDecodes(); }
                }
            }
        }

        internal void TestInListBatch(Action work) => InListBatch(work);

        private void DirectApplyDecodesBody(DirectSnapshot snap)
        {
            _directReceiveCycleCompletedThisTick = false;
            // WSPR (2026-12-22): beacons go to the WSPR window's own list, never the FT
            // station list, Smart Mode or calling (Protocols\WSPR\WsjtxClient.Wspr.cs).
            if (InWspr) { WsprApplyDecodes(snap); return; }
            // The chat window reads its own text (CHAT_STATE): nothing here is for the FT lists.
            if (InChat) return;
            if (snap.RecentDecodes == null || myCall == null) { FireAfterRxIfDue(force: false); return; }

            // AppSnapshot.recentDecodes is "signals decoded in the most recent RX slot" -- a
            // full-slot list that gets REPLACED each slot, not appended to. When the slot
            // number moves on, everything in it is by definition new; clearing the seen-set
            // then keeps memory bounded and lets an identical message text in a genuinely new
            // slot count as a new decode again, exactly like the UDP path's own 'New' field.
            if (snap.Radio != null && snap.Radio.Slot != _directLastSlotSeen)
            {
                FireAfterRxIfDue(force: true);   // the previous period's, if it is somehow still waiting
                _directLastSlotSeen = snap.Radio.Slot;
                _directSeenDecodeSignatures.Clear();
                _directReceiveCycleCompletedThisTick = true;

                // "Receive period begins" (SpeakWhen.RxStart) -- the authoritative new-slot
                // edge, raised BEFORE this pass processes the just-ended period's decodes and
                // before the end-of-pass OnPeriodBoundary()/AfterRx signal below. The
                // coordinator holds it while physically transmitting and releases it on the
                // transmit falling edge instead.
                Notify?.OnReceivePeriodStarted();

                // Root-caused live, 2026-08-12: timeOffsets (WsjtxClient.cs) was already being
                // populated in Direct mode (ProcessDecodeMsg -- the exact same shared method the
                // UDP path uses -- adds dmsg.DeltaTime from every decode regardless of
                // transport), but CalcAvgTimeOffset(true) itself, the ONLY thing that turns that
                // raw list into the actual timeOffset average ShowStatus()'s "check clock time"
                // text and the new clock-sync notification below both read, was only ever called
                // from the UDP-only DecodesCompleted()/postDecodeTimer machinery
                // (WsjtxClient.cs). Direct mode collected real clock-offset data all session and
                // never once acted on it. This is the direct-mode equivalent of that same
                // finalization, at the same real per-period boundary as OnPeriodBoundary() just
                // above -- finalizes the period that just ended (using whatever accumulated in
                // timeOffsets before this snapshot's own fresh decodes are processed below) and
                // clears ready for the next one.
                CalcAvgTimeOffset(true);

                // "Use best Tx frequency" restoration, 2026-08-18 investigation + fix: CalcBestOffset
                // (WsjtxClient.BandAudio.cs) had zero live callers since the classic dispatcher died --
                // its only trigger was DecodesCompleted(), itself only ever reachable from the
                // UDP-only "WSJT-X event, Decode start" handler (WsjtxClient.Protocol.cs), which also
                // called SetPeriodState() to set the `period` field CalcBestOffset gates on. Both were
                // removed with the rest of the UDP dispatcher; nothing under Direct mode ever replaced
                // either. Restored here at the same real per-period boundary as CalcAvgTimeOffset(true)
                // just above, not by resurrecting postDecodeTimer/the dispatcher.
                //
                // lastDecodeEvenPeriod already tracks which period the slot that just ended belongs to
                // (set in ProcessDecodeMsg from that decode's own SinceMidnight, the same real event
                // that populates audioOffsets below it) -- same "trust the decode's own period over the
                // current wall clock" reasoning WsjtxClient.Display.cs's ShowAdvancedQueue already uses
                // for the identical problem, reused here rather than re-deriving from DateTime.UtcNow.
                // It also stands in for SetPeriodState()'s old job of keeping the `period` gate itself
                // non-UNK once periods are known.
                Periods justEndedPeriod = lastDecodeEvenPeriod == true ? Periods.EVEN
                    : lastDecodeEvenPeriod == false ? Periods.ODD
                    : Periods.UNK;
                if (justEndedPeriod != Periods.UNK) period = justEndedPeriod;

                // Mirrors DecodesCompleted's own skipFirstDecodeSeries branch exactly: the first
                // cycle after ClearAudioOffsets() (band change, StartSlotAnalysis restart, etc.) has
                // an incomplete/mixed audioOffsets list, so it falls back to any previously-cached
                // offsets instead of computing a bogus fresh result from partial data.
                if (skipFirstDecodeSeries)
                {
                    skipFirstDecodeSeries = false;
                    oddOffset = 0;
                    evenOffset = 0;
                    audioOffsets.Clear();
                    if (cachedOddOffset > 0) oddOffset = cachedOddOffset;
                    if (cachedEvenOffset > 0) evenOffset = cachedEvenOffset;
                }
                else if (justEndedPeriod != Periods.UNK)
                {
                    if (CalcBestOffset(audioOffsets, justEndedPeriod, true))
                    {
                        ctrl.freqCheckBox.Text = "Use best Tx frequency";
                        ctrl.freqCheckBox.ForeColor = Color.Black;
                    }
                }

                // 2026-08-18 investigation + fix: TrimAllCallDict()'s only caller was
                // DecodesCompleted(), itself only ever reachable from the UDP-only "WSJT-X event,
                // Decode start" handler (WsjtxClient.Protocol.cs) -- removed with the rest of the
                // UDP dispatcher, with nothing under Direct mode ever replacing it. Restored here
                // at the same real per-period boundary as CalcAvgTimeOffset(true) just above, not
                // by resurrecting postDecodeTimer/the dispatcher. See CallQueueStore.
                // TrimAllCallDict's own comment; this is deliberately separate from TrimCallQueue
                // just below (different data structure, different concern, different -- and never
                // shared -- age setting: see maxDecodeAgeMinutes's own comment).
                if (_callQueueStore.TrimAllCallDict())
                    DebugOutput(_callQueueStore.AllCallDictString());

                // Queue-age expiry -- moved here 2026-08-11 from DirectApplyStatus's own
                // "transmitting just started" gate, which could never fire while just monitoring
                // with nothing armed. A new slot is a genuine per-period boundary regardless of
                // transmit state, matching the classic UDP path's own "Decode start" trigger
                // (WsjtxClient.Protocol.cs). The retry-limit/discard-give-up counter that used to
                // also live here moved OUT again, 2026-08-24, to DirectApplyStatus's own
                // "transmitting just ended" edge -- see that check's own comment for why (this
                // new-slot trigger fires too late for that specific job, at/after the engine has
                // already autonomously re-armed and started the next period's TX, not before it).
                UpdateMaxTxRepeat();
                if (_callQueueStore.TrimCallQueue())
                    DebugOutput($"{spacer}[DIRECT] TrimCallQueue: expired calls removed{nl}{_callQueueStore.CallQueueString()}");

                // UDP-to-Direct parity pass, 2026-08-12: the recovery half of the Tx-hold safety
                // net ported into DirectApplyStatus above -- without this, autoFreqPauseMode
                // could be set to ENABLED (by that block, once consecTxCount trips) but would
                // then get stuck there forever under Direct mode, since the ENABLED->ACTIVE-
                // >DISABLED progression is normally driven by the UDP path's own CheckNextXmit()
                // (WsjtxClient.cs), which nothing in Direct mode ever calls. That would leave Tx
                // silently, permanently disabled with no automatic recovery -- worse than not
                // having the safety net at all. Mirrors CheckNextXmit's own two-state
                // progression exactly (same shared autoFreqPauseMode/consecTxCount/
                // consecCqCount/consecTimeoutCount fields, same DisableAutoFreqPause()/EnableTx()
                // shared methods -- EnableTx() is transport-aware as of this same pass), driven
                // from this method's own already-correct per-period boundary rather than
                // UDP-only decode-cycle timing.
                if (autoFreqPauseMode == autoFreqPauseModes.ENABLED)
                {
                    autoFreqPauseMode = autoFreqPauseModes.ACTIVE;
                    UpdateCallInProg();
                    DebugOutput($"{Time()} [DIRECT] auto freq update continue");
                }
                else if (autoFreqPauseMode == autoFreqPauseModes.ACTIVE)
                {
                    DisableAutoFreqPause();
                    if (txMode == TxModes.CALL_CQ || callInProg != null) EnableTx();
                    DebugOutput($"{Time()} [DIRECT] auto freq update end");
                }
            }

            // Station Watch / Smart QSO Start (2.0.63): the real per-period parity Jimmy heard
            // this whole batch of decodes on -- RadioStatus.Slot is the engine's own monotonic
            // slot counter, so this is a real fact, not a wall-clock guess. Shared by every
            // decode in this poll's RecentDecodes (they all belong to the slot that just ended).
            bool directTargetMonitorEvenSlot = snap.Radio != null && (snap.Radio.Slot % 2UL) == 0UL;

            // Clock check: RadioStatus.Slot is the Unix-time period index one past the audio
            // these decodes came from (Nexus alltxt: period start = (slot - 1) * period secs).
            // A period that began before the engine connection is only partly heard -- mark it
            // so CalcAvgTimeOffset gives it no clock verdict.
            if (snap.Radio != null && snap.Radio.Slot > 0 && snap.RecentDecodes.Exists(r => !r.Mine) && _directAudioStartUtc.HasValue)
            {
                double periodSecs = PeriodSecondsForMode(mode);
                DateTime periodStart = DateTimeOffset.FromUnixTimeMilliseconds(
                    (long)((snap.Radio.Slot - 1) * periodSecs * 1000.0)).UtcDateTime;
                if (periodStart < _directAudioStartUtc.Value && _directAudioStartUtc.Value < periodStart.AddSeconds(periodSecs))
                    _timeOffsetsFromPartialPeriod = true;
            }

            foreach (var row in snap.RecentDecodes)
            {
                if (row.Mine || string.IsNullOrEmpty(row.Message)) continue;   // our own over, not a decode
                // Per-slot "already processed this decode" guard -- deliberately keyed on the
                // RAW engine text (before normalization), so two engine decodes that only
                // differ by AP suffix / hash form are still treated as distinct arrivals here,
                // exactly as before.
                string sig = $"{row.From}|{row.Message}|{row.Snr}|{row.DtSec:F1}";
                if (!_directSeenDecodeSignatures.Add(sig)) continue;

                // Apply the same cleaning the UDP DecodeMessage/EnqueueDecodeMessage byte
                // parsers always did before shared QSO processing (WsjtxMessage.
                // NormalizeDecodedMessage): unwrap a hashed
                // "<W1AW/2>" compound/portable/special-event call to "W1AW/2". An unresolved
                // "<...>" normalizes to "..." and stays rejected downstream (IsInvalid's own
                // Contains("...") check). Without this, every bracketed decode from the engine
                // (~135 in one live session: incoming reports/RRR/RR73/73 from compound
                // stations) was dropped at ProcessDecodeMsg's deCall/toCall == null gate.
                string normMsg = WsjtxMessage.NormalizeDecodedMessage(row.Message);

                DateTime heard = DecodeHeardUtc(DateTime.UtcNow, PeriodSecondsForMode(mode));
                var dmsg = new DecodeMessage
                {
                    Id = WsjtxMessage.UniqueId,
                    New = true,
                    SinceMidnight = heard.TimeOfDay,
                    RxDate = heard.Date,
                    Snr = row.Snr,
                    DeltaTime = row.DtSec,
                    DeltaFrequency = (int)Math.Round(row.FreqHz),
                    Mode = "~",
                    Message = normMsg,
                    UseStdReply = false,
                    OffAir = false,
                };

                EnqueueDecodeMessage enq = EnqueueDecodeMessage.FromStandardDecode(dmsg);
                if (row.Worked.HasValue)
                    enq.NexusWorked = new NexusWorkedFlags
                    {
                        Worked = row.Worked.Value, WorkedBand = row.WorkedBand ?? false,
                        NewDxcc = row.NewDxcc ?? false, NewBand = row.NewBand ?? false, Country = row.Country,
                    };

                // Nexus's reading of this decode: the decodeSemantics envelope our EngineHost
                // sends with every row (DirectEnvelopeFor). A 0.1 multi-answer frame's parts come
                // from the same envelope.
                List<DirectDecodeSemantics> rowParts = null;
                {
                    DirectDecodeSemantics envForRow = DirectEnvelopeFor(snap, row);
                    rowParts = envForRow?.Parts;
                    // S2 (2026-09-08): running per-session coverage tally for the support ZIP.
                    _directDecodeRowsSeen++;
                    if (envForRow != null) _directDecodeRowsWithSemantics++;
                    enq.Semantic = SemanticDecode.FromNexus(row, envForRow, myCall);
                }

                var finSem = enq.EffectiveSemantic(myCall);
                if (_finishingCall != null
                    && !_finishingCallSetThisPoll   // Problem 1 / KB2SLO: not the SAME decode that just completed the QSO
                    && string.Equals(finSem.From, _finishingCall, StringComparison.OrdinalIgnoreCase)
                    && finSem.AddressedToMe
                    && (finSem.IsRr73 || finSem.Is73 || finSem.IsRrr))
                {
                    DebugOutput($"{Time()} [DIRECT] finishing: '{_finishingCall}' sent its own closing over -- QSO fully closed");
                    if (finSem.IsRr73 || finSem.IsRrr) { _lateCloseCall = _finishingCall; _lateCloseSlot = _directLastSlotSeen; }
                    _finishingCall = null;
                    _finishingTailExemptedOvers = 0;
                }

                // Mirrors the UDP path's own raw-decode-history population (WsjtxClient.Protocol.cs)
                // -- direct mode never did this, so the Raw Decodes panel (Advanced UI tab) has been
                // silently empty this whole session regardless of "Show raw decodes" being checked.
                if (enq.AutoGen && ctrl.advancedCallLayout)
                {
                    while (_rawDecodeHistory.Count >= ctrl.rawMaxRows)
                        _rawDecodeHistory.RemoveAt(0);
                    _rawDecodeHistory.Add(enq);
                    if (ctrl.advShowRaw) ShowRawDecodes();
                }

                if (!enq.Message.Contains(";"))
                {
                    // isSpecOp for a multi-answer decode (2026-09-26): the ENGINE splits every
                    // 0.1 multi-answer frame itself while a QSO is in progress, so its halves
                    // arrive here as ordinary rows -- EngineHost's MultiAnswer fact is what still
                    // marks them (e.g. the station answering several callers must not count as
                    // "busy working someone else").
                    ProcessDecodeMsg(enq, enq.Semantic?.MultiAnswer == true);
                    FeedTargetMonitors(enq, directTargetMonitorEvenSlot);
                }
                else if (rowParts != null && rowParts.Count > 0)
                {
                    // 2026-09-26: a 0.1 multi-answer frame the engine did NOT split (no QSO in
                    // progress). One decode PER PART, each with its OWN Nexus classification from
                    // EngineHost -- the RR73 part credited to the frame's own hashed sender. This
                    // replaces Jimmy's old text split, which copied the whole frame's "other"
                    // classification onto one half and left the other with none (both rejected:
                    // live 2026-09-25, K5MGY).
                    foreach (var part in rowParts)
                    {
                        EnqueueDecodeMessage penq = enq.DeepCopy();
                        penq.Message = WsjtxMessage.NormalizeDecodedMessage(part.RawMessage);
                        penq.Semantic = SemanticDecode.FromNexus(new DirectDecodeRow { Message = part.RawMessage }, part, myCall);
                        ProcessDecodeMsg(penq, true);
                        FeedTargetMonitors(penq, directTargetMonitorEvenSlot);
                    }
                }
                // else: ';' text that is not a multi-answer frame (free text), or an EngineHost too
                // old to send parts -- nothing to act on (the old split skipped these too).
            }

            // AfterRx: the receive period just ended AND its decodes are now processed. Fire the
            // coordinator's receive-cycle signal HERE (end of the pass), not at the new-slot
            // edge above -- an AfterRx-timed notification/status must wait for the decode/QSO
            // information that becomes available in this same pass, not pre-empt it. FT8 and FT4
            // alike: this is driven by the engine's own slot number advancing, no fixed timing.
            if (_directReceiveCycleCompletedThisTick)
            {
                _directReceiveCycleCompletedThisTick = false;
                ScheduleAfterRx(snap.Radio);   // said by FireAfterRxIfDue once the full pass is in
                FeedTargetMonitorsPeriodComplete(_directLastSlotSeen, directTargetMonitorEvenSlot, transmitting);

                // One re-sort per period if a last-heard-refresh changed the order and the
                // active sort depends on it (Most recent / Oldest first). SortCalls() also
                // refreshes the queue displays; ShowQueue preserves the operator's selection
                // by callsign across the reorder.
                if (lastHeardResortPending)
                {
                    lastHeardResortPending = false;
                    SortCalls();
                }

                // Premature "no response" fix (see _directNoResponseAwaitingCall). The receive
                // opportunity's slot has advanced -- but Nexus can still deliver that period's
                // decodes across the next ~few snapshots (5N0YEN live audit). Do NOT finalize
                // "no response" here; arm the finality countdown so a late target
                // reply / activity decode is processed FIRST. It is finalized below once the
                // window has elapsed. A yielded nominal TX-side slot (radio never keyed) still
                // counts as a listening opportunity -- the test is the real radio.Transmitting
                // flag, not slot parity.
                if (_directNoResponseAwaitingCall != null)
                {
                    if (!string.Equals(_directNoResponseAwaitingCall, callInProg, StringComparison.OrdinalIgnoreCase))
                    {
                        _directNoResponseAwaitingCall = null;   // contact ended or moved to another call
                        _directNoResponseFinalityPollsRemaining = 0;
                    }
                    else if (!transmitting
                             && !_directNoResponseOpportunityComplete
                             && _directNoResponseFinalityPollsRemaining == 0)
                    {
                        // +1: this same tick's decrement below consumes the arm poll, leaving
                        // PendingAutoStartFinalityPolls further passes -- the same net window the
                        // deferred Smart Start auto-start holds.
                        _directNoResponseFinalityPollsRemaining = PendingAutoStartFinalityPolls + 1;
                    }
                }
            }

            // Finalize a deferred "no response" once the post-boundary decode-spread window has
            // elapsed with the target still unheard this opportunity (5N0YEN live audit). Runs
            // every DirectApplyDecodes pass -- AFTER this pass's decodes were ingested above -- so
            // the last of Nexus's spread snapshots has been processed before "no response" is
            // committed and spoken. Cancels (without finalizing) if the contact moved on or the
            // radio keyed up again -- the next real transmit-end re-arms.
            if (_directNoResponseFinalityPollsRemaining > 0)
            {
                if (_directNoResponseAwaitingCall == null
                    || !string.Equals(_directNoResponseAwaitingCall, callInProg, StringComparison.OrdinalIgnoreCase)
                    || transmitting)
                {
                    _directNoResponseFinalityPollsRemaining = 0;
                }
                else if (--_directNoResponseFinalityPollsRemaining == 0)
                {
                    _directNoResponseOpportunityComplete = true;
                    ShowStatus();
                }
            }

            // Snapshot-finality guard: a parked automatic Smart Start / Work-Now dispatch is
            // held for a few polls AFTER this pass has ingested its decodes, so a late "target
            // working another station" decode for the just-completed receive period is seen and
            // can abort the start before it transmits (2.0.64 -- see ArmPendingAutoStart).
            // Calling CQ: a picked station that called us during the QSO just ended goes first.
            ServiceHeldCqCallers();
            ServicePendingAutoStart();

            // 2026-09-11 semantic-boundary correction (KF0VZS live-radio audit): THIS is the real
            // end of everything one DirectApplyDecodes pass can publish to the Now-batch --
            // confirmed by tracing the actual call order, not assumed from Notify.OnPeriodBoundary()'s
            // name. OnPeriodBoundary() above (called from inside the _directReceiveCycleCompletedThisTick
            // block, well before this point) fires BEFORE FeedTargetMonitorsPeriodComplete's own
            // "not heard" publish and BEFORE ServicePendingAutoStart's possible publish just above
            // -- so a real busy/yield/not-heard cluster spanning 232ms in one pass was landing as
            // three separate micro-batches instead of one joined utterance. Runs every tick
            // (ServicePendingAutoStart above does too); a no-op when the Now-batch has nothing
            // open or gap-waiting.
            FireAfterRxIfDue(force: false);   // the after-receive moment, once the full pass is in
            Notify?.OnDecodePassComplete();
        }

        // Double-click-to-reply equivalent -- calls Engine::call_station_ctx directly via the
        // REPLY control command. Fire-and-forget from the UI's perspective, matching the UDP
        // path's own ReplyMessage send (no synchronous confirmation there either) -- NOT changed
        // to retry or block here, same reasoning as DirectSendHaltTx/DirectSetTxEnabled below.
        //
        // What IS checked: call_station_ctx has exactly one real failure case (Engine's own
        // comment: "No recent decode from <call> -- wait for their next transmission, then click
        // again") -- it fires when Jimmy asks the engine to reply to a specific decoded line that
        // has since aged out of the engine's own decode history with no fallback slot either.
        // Nexus's own design guarantees a refusal here changes NOTHING engine-side (no QSO
        // starts, TX is not armed for this station) -- but before this fix, EngineHost's REPLY
        // handler discarded that Result and always answered "OK" regardless (found 2026-08-17
        // while investigating a real Rust compiler warning, not assumed) -- and even with that
        // fixed engine-side, this call still silently dropped the reply, matching-only on
        // "no response at all" cases the way the two DebugOutput-only helpers below do.
        //
        // Release-audit finding, 2026-08-20: this (and every other fire-and-forget DirectSendXxx/
        // DirectSetXxx below whose return value nothing consumes) used to call DirectSendCommand
        // directly, ON the calling thread -- almost always the UI thread, since these are all
        // hotkey/button handlers. DirectSendCommand's own bounded connect/read pair can genuinely
        // take on the order of a few seconds when the engine host is starting, hung, or restarting
        // (see that method's own comment on the 2026-08-19 root-caused keyboard-lockup bug fixed
        // for the SNAPSHOT poll the same way) -- so every one of these could freeze keyboard/
        // screen-reader/repaint responsiveness for that same window, on EVERY press, including
        // HALT_TX, a safety action. None of these callers ever used the return value for anything
        // beyond this method's own DebugOutput logging, so moving the network I/O onto a
        // background Task changes nothing observable except no longer blocking the UI thread --
        // matching DirectPollTick's own already-established fix for the identical root cause.
        // Codex Audit 04 finding 3, 2026-08-21: HALT_TX's own queue purge
        // (PurgePendingTxArmCommands_NoLock) only reaches a TX-start command still WAITING in the
        // queue -- it cannot cancel one already dequeued and waiting on the engine's response.
        // Every HALT_TX send (DirectSendHaltTx/HaltTxAndWaitForShutdown below) bumps the shared
        // _contactEpoch (WsjtxClient.cs); DirectSendCq/DirectSendReply/DirectSetTxEnabled(true)/
        // DirectSetTuning(true) capture it before enqueueing and compare it at completion -- if a
        // Halt (or any other contact-ending event) landed while their own command was still in
        // flight, its response (even a real "OK") must not be allowed to re-arm TX or commit local
        // QSO state. The engine itself stays safe regardless (the single ordered worker always
        // sends HALT_TX immediately after whatever was already in flight, and purges anything
        // still queued -- see the dispatcher's own class comment), so this is specifically about
        // JIMMY'S OWN bookkeeping not falsely committing "started"/"enabled" after the fact.

        // EngineHost ownership / session identity, 2026-08-23: shared guard for every TX-arming
        // Direct command (DirectSendCq, DirectSendReply, DirectSetTxEnabled(true),
        // DirectSetTuning(true)) -- refuses to arm TX until DirectPollTick has actually
        // confirmed (a real SNAPSHOT whose sessionToken matched _directExpectedSessionToken)
        // that this connection reaches the exact child process this session launched, not
        // merely that SOME process is listening on the fixed control port. False both before
        // the first snapshot has arrived yet and for as long as a mismatch persists; true
        // unconditionally when no token was requested at all for this connection (test-mode/
        // legacy callers -- see ConnectDirectEngine's own comment). Disabling TX/Tune is never
        // gated -- see each call site's own isTxArm comment for why turning OFF must always go
        // through.
        private bool DirectAuthorizedToArmTx(string what)
        {
            // string.IsNullOrEmpty(_directExpectedSessionToken) covers a WsjtxClient that never
            // called ConnectDirectEngine at all -- _directAuthenticated defaults to false (a
            // plain bool field), which on its own would wrongly block a caller that never
            // requested authentication in the first place, not just one still waiting to confirm
            // it. ConnectDirectEngine keeps both in sync going forward (it sets
            // _directAuthenticated = true immediately whenever expectedSessionToken is empty --
            // see its own comment), so this OR is redundant there; it only matters for this
            // no-Connect-yet edge case.
            if (!string.IsNullOrEmpty(_directExpectedSessionToken) && !_directAuthenticated)
            {
                DebugOutput($"{Time()} [DIRECT] refusing to send '{what}' -- session not yet authenticated");
                return false;
            }
            // Nexus 1.24 (2026-11-12): Nexus turned transmit off because the radio stopped answering
            // CAT. Nothing -- a CQ, a reply, Smart Mode, Alt+E, Tune -- turns it back on until the
            // operator does (Transmit On), as Nexus's own TX On. Said at most every 10 seconds.
            if (CatTxOffActive)
            {
                DebugOutput($"{Time()} [DIRECT] refusing to send '{what}' -- transmit is off after a CAT loss");
                AnnounceCatTxOff(force: false);
                return false;
            }
            // The engine's own transmit lock (2026-10-12, radio.TxAllowed in the last status):
            // outside the operator's licence class on this frequency, or a radio in split whose
            // transmit frequency is not known. The engine would refuse or stay silent; say why
            // here instead, for every way of starting a transmission (CQ, reply, enable, Tune,
            // tuner). Stopping transmit is never gated.
            if (_directTxLocked)
            {
                DebugOutput($"{Time()} [DIRECT] refusing to send '{what}' -- transmit is locked on this frequency");
                AnnounceTxLocked(force: true);
                return false;
            }
            return true;
        }

        // Nexus 1.24 (2026-11-12): transmit off after a CAT loss (DirectSnapshot.CatTxOff), and
        // whether the operator has since turned it back on (Transmit On). The acknowledgement ends
        // when Nexus's own flag does, so the next outage stops transmit again.
        private bool _catTxOff;
        private bool _catTxOffAcknowledged;
        private DateTime _catTxOffSaidUtc = DateTime.MinValue;
        internal bool CatTxOffActive => _catTxOff && !_catTxOffAcknowledged;

        internal void ApplyCatTxOff(bool catTxOff)
        {
            bool began = catTxOff && !_catTxOff;
            _catTxOff = catTxOff;
            if (!catTxOff) _catTxOffAcknowledged = false;
            if (began)
            {
                _catTxOffAcknowledged = false;
                DebugOutput($"{Time()} [CAT] Nexus turned transmit off after a CAT loss; held until Transmit On");
                Notify?.Publish(new TransmitOffCatEvent(CatTxOffHowToResume()));
                // Smart Mode must not count on transmitting later from stale readiness.
                NotifyTargetMonitorsNonActionable();
            }
            ctrl.UpdateTransmitOnButton(CatTxOffActive);
        }

        // Nexus 1.25 (2026-11-20): Nexus's own CPU guard stepped the JTDX preset down
        // (AppSnapshot.ft8_step_down). Its seq rises once per step; each is said once. A new
        // engine starts again from no step.
        private long _ft8StepDownSeq;

        // Nexus 1.26 (#583): the Decode tab's status line and the support report's "Decoding"
        // line (DirectDecodeLoad.StatusText), from the latest SNAPSHOT. Static so the support
        // report builder can read it; a string swap is atomic.
        internal static volatile string DecodingStatusText = "No decodes measured yet.";

        // Nexus 1.27.0-beta.3 (#740): FT2 on Deep keeps running past the end of its period on this
        // computer. Said when it begins, at most every 10 minutes; the depth stays the operator's.
        private bool _ft2DeepLate;
        private DateTime _ft2DeepLateSaidUtc = DateTime.MinValue;
        internal void ApplyFt2DeepLate(bool late)
        {
            bool began = late && !_ft2DeepLate;
            _ft2DeepLate = late;
            if (!began || (DateTime.UtcNow - _ft2DeepLateSaidUtc).TotalMinutes < 10) return;
            _ft2DeepLateSaidUtc = DateTime.UtcNow;
            Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "FT2 decoding",
                "Deep runs late on this computer. Normal decode depth is less work, but hears fewer very weak stations."));
        }

        // The {Change} phrase. Nexus 1.26 (#583): under Easy, Keen or Ludicrous the step lasts only
        // until decodes are on time again (stepping back up is silent, as in Nexus); under Custom
        // it is for the session. A step inside Easy (to its one-core setting) comes as Easy -> Easy.
        internal static string Ft8StepDownChange(DirectFt8StepDown stepDown)
        {
            bool untilKeepsUp = !string.Equals(stepDown.Chosen, "custom", StringComparison.OrdinalIgnoreCase);
            string until = untilKeepsUp ? " until it keeps up." : ".";
            if (string.IsNullOrEmpty(stepDown.To))
                return " Already at Easy.";
            if (string.Equals(stepDown.To, stepDown.From, StringComparison.OrdinalIgnoreCase))
                return " JTDX Easy made lighter" + until;
            return " JTDX preset now " + char.ToUpperInvariant(stepDown.To[0]) + stepDown.To.Substring(1) + until;
        }

        internal void ApplyFt8StepDown(DirectFt8StepDown stepDown)
        {
            long seq = stepDown?.Seq ?? 0;
            if (seq == _ft8StepDownSeq) return;
            _ft8StepDownSeq = seq;
            if (stepDown == null || seq == 0) return;
            // Nexus 1.27 (#583, patched in early): a late decode that changes nothing -- no lighter
            // preset (To empty) while not on Easy -- is only a warning. Silent (operator,
            // 2026-12-21): the Decoding status line and the support report carry the times.
            if (string.IsNullOrEmpty(stepDown.To) && !string.Equals(stepDown.From, "easy", StringComparison.OrdinalIgnoreCase))
            {
                DebugOutput($"{Time()} [DECODE] Nexus: decode ran late on {stepDown.From}, {stepDown.DecodeMs} ms > {stepDown.BudgetMs} ms; preset kept (not spoken)");
                return;
            }
            string change = Ft8StepDownChange(stepDown);
            DebugOutput($"{Time()} [DECODE] Nexus stepped JTDX down: from {stepDown.From} to {stepDown.To ?? "(floor)"}, {stepDown.DecodeMs} ms > {stepDown.BudgetMs} ms");
            Notify?.Publish(new DecoderSteppedDownEvent(change));
        }

        // "Press Ctrl+Shift+E to transmit again." -- or the button, with no key assigned.
        internal string CatTxOffHowToResume()
        {
            string key = SpokenKey(HotkeyAction.TransmitOn);
            string full = key == "" ? Wording.Get("Msg.TxOffCatNoKey") : Wording.Fill("Msg.TxOffCatKey", ("Key", key));
            // The part after the reason: the reason itself is said by the notification.
            int dot = full.IndexOf(". ", StringComparison.Ordinal);
            return dot >= 0 ? full.Substring(dot + 2) : full;
        }

        private void AnnounceCatTxOff(bool force)
        {
            if (!force && (DateTime.UtcNow - _catTxOffSaidUtc).TotalSeconds < 10) return;
            _catTxOffSaidUtc = DateTime.UtcNow;
            string key = SpokenKey(HotkeyAction.TransmitOn);
            ctrl.ShowMessage(key == "" ? Wording.Get("Msg.TxOffCatNoKey") : Wording.Fill("Msg.TxOffCatKey", ("Key", key)), false);
        }

        // Transmit On (hotkey or button): Nexus's own TX On after a CAT loss. Transmit goes back on
        // and the engine carries on with what it held -- the CQ or the contact in progress -- as
        // Nexus's TX On does. A contact Jimmy has already given up on is not resumed: transmit is
        // only made ready, and the operator picks the next station.
        internal void TransmitOnAfterCatLoss()
        {
            if (!_catTxOff || _catTxOffAcknowledged)
            {
                ctrl.ShowMessage(Wording.Get("Msg.TransmitOnNothing"), false);
                return;
            }
            _catTxOffAcknowledged = true;
            ctrl.UpdateTransmitOnButton(false);
            bool resume = txMode == TxModes.CALL_CQ || (callInProg != null && !txTimeout);
            DebugOutput($"{Time()} [CAT] Transmit On after a CAT loss: resume:{resume} txMode:{txMode} callInProg:{callInProg} txTimeout:{txTimeout}");
            if (resume)
            {
                EnableTx();
                Sounds.PlaySoundEvent(ctrl.soundEnabled_TxEnabled, ctrl.soundFile_TxEnabled);
            }
            ctrl.ShowMessage(Wording.Get("Msg.TransmitOn"), false);
        }

        private bool _directTxLocked;
        private DateTime _txLockedSaidUtc = DateTime.MinValue;
        internal bool TestTxLocked => _directTxLocked;

        // The engine's own reason when it gives one (Nexus 1.27: a VFO or split the radio has not
        // confirmed, 2026-12-30). Otherwise, with a licence class set the lock is its privileges;
        // with none it can only be a split the engine cannot see.
        private string _txLockReasonKey;
        internal string TxLockedMessage() =>
            _txLockReasonKey != null ? Wording.Get(_txLockReasonKey)
            : ctrl.Station.EngineLicenseClass.Length > 0
                ? Wording.Fill("Msg.TxLockedLicense", ("Class", ctrl.Station.LicenseClassName))
                : Wording.Get("Msg.TxLockedSplit");

        // Said when the operator tries to transmit (force), and once when a frequency change
        // locks a transmission that was under way -- never on every status.
        private void AnnounceTxLocked(bool force)
        {
            if (!force && (DateTime.UtcNow - _txLockedSaidUtc).TotalSeconds < 5) return;
            _txLockedSaidUtc = DateTime.UtcNow;
            Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, Wording.Get("Msg.TxLockedTitle"), TxLockedMessage()));
        }

        // Each status: remember the lock; if it begins while Jimmy has transmit on, stop (the
        // engine is already silent) and say why once.
        internal void ApplyTxLock(bool txAllowed, string reasonKey = null)
        {
            bool locked = !txAllowed;
            _txLockReasonKey = locked ? reasonKey : null;
            bool began = locked && !_directTxLocked;
            _directTxLocked = locked;
            if (began && (txEnabled || tuning))
            {
                HaltTx();
                AnnounceTxLocked(force: true);
            }
        }

        public void DirectSendReply(string dxcall, string dxgrid, string replyMsg, int? replySnr, double? dxFreqHz, Action<bool> onComplete = null)
        {
            if (!DirectAuthorizedToArmTx("REPLY")) { onComplete?.Invoke(false); return; }
            var args = new DirectReplyArgs
            {
                Dxcall = dxcall,
                Dxgrid = dxgrid,
                ReplyMsg = replyMsg,
                ReplySnr = replySnr,
                DxFreqHz = dxFreqHz.HasValue ? (float?)dxFreqHz.Value : null,
            };
            string json = JsonSerializer.Serialize(args, DirectJsonOptions);
            long capturedContactEpoch = System.Threading.Interlocked.Read(ref _contactEpoch);
            // isTxArm: true -- REPLY arms TX to answer a specific station. See
            // PurgePendingTxArmCommands_NoLock's own comment (Codex Audit 03 release blocker #1).
            EnqueueDirectCommand("REPLY " + json, resp =>
            {
                bool ok = resp != null && resp.Length > 0 && !resp.StartsWith("ERR");
                if (!ok)
                {
                    DebugOutput($"{Time()} [DIRECT] REPLY to '{dxcall}' did not return OK (response: {(resp ?? "<no response>")})");
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, $"Reply to {dxcall} failed",
                        "the engine host did not confirm the reply -- not treated as started"));
                }
                else if (capturedContactEpoch != System.Threading.Interlocked.Read(ref _contactEpoch))
                {
                    // Codex Audit 04 finding 3: superseded by a Halt sent while this REPLY was in
                    // flight -- see _contactEpoch's own comment.
                    DebugOutput($"{Time()} [DIRECT] REPLY to '{dxcall}' returned OK but was superseded by a Halt -- not re-arming");
                    ok = false;
                }
                onComplete?.Invoke(ok);
            }, isTxArm: true);
        }

        // Codex Audit 04 finding 1, 2026-08-21: also called (without a completion callback, as a
        // plain fire-and-forget) for the ordinary interactive Halt hotkey via HaltTx()
        // (WsjtxClient.cs) -- see HaltTxAndWaitForShutdown below for the separate, blocking
        // shutdown-only path CloseComm() now uses instead, while the engine host is still alive.
        public void DirectSendHaltTx()
        {
            System.Threading.Interlocked.Increment(ref _contactEpoch);
            // isPriority: true -- see the dispatcher's own class comment above. HALT_TX must jump
            // ahead of any other not-yet-sent queued command (a CALL_CQ or REPLY that hasn't gone
            // out yet, say), never wait behind it.
            EnqueueDirectCommand("HALT_TX", resp =>
            {
                if (resp == null || resp.Length == 0 || resp.StartsWith("ERR"))
                    DebugOutput($"{Time()} [DIRECT] HALT_TX did not return OK (response: {(resp ?? "<no response>")})");
            }, isPriority: true);
        }

        // END_CQ (2026-11-18): Listen ends the engine's CQ run. A Nexus CQ run outlives HALT_TX
        // and SET_TX_ENABLED 0, so without this, turning transmit on again later (Alt+E, a
        // reply's arm) could start it calling CQ in Listen mode. EngineHost end_cq_run: no run,
        // no change; it never drops a contact.
        public void DirectSendEndCq()
        {
            EnqueueDirectCommand("END_CQ", resp =>
            {
                if (resp == null || resp.Length == 0 || resp.StartsWith("ERR"))
                    DebugOutput($"{Time()} [DIRECT] END_CQ did not return OK (response: {(resp ?? "<no response>")})");
            });
        }

        // Codex Audit 04 finding 1, 2026-08-21: shutdown-only variant of DirectSendHaltTx --
        // called from WsjtxClient.Closing(), which Controller.cs's CloseComm() now runs BEFORE
        // disposing nativeEngineClient (previously reversed: HALT_TX had nothing left to reach by
        // the time it was sent). Blocks the calling thread (the UI thread, from
        // Controller_FormClosing) for up to `timeout`, waiting for a real response -- deliberately
        // does NOT marshal the completion through ctrl.BeginInvoke the way every other Direct
        // command does (marshalToUiThread: false): blocking here means the UI message loop isn't
        // pumping, so a BeginInvoke-marshaled callback would never actually run, deadlocking
        // shutdown forever. Returns false (last-resort backstop, per the required outcome) on
        // timeout or any failure -- CloseComm() proceeds to terminate the engine process either
        // way; this only gives a graceful halt a real chance to land first.
        internal bool HaltTxAndWaitForShutdown(TimeSpan timeout)
        {
            System.Threading.Interlocked.Increment(ref _contactEpoch);
            using (var done = new System.Threading.ManualResetEventSlim(false))
            {
                bool ok = false;
                EnqueueDirectCommand("HALT_TX", resp =>
                {
                    ok = resp != null && resp.Length > 0 && resp.StartsWith("OK");
                    done.Set();
                }, isPriority: true, marshalToUiThread: false);
                done.Wait(timeout);
                return ok;
            }
        }

        // T7 fix, 2026-08-23: DirectSendCommand's own real worst case is 1000ms connect +
        // 3000ms read (see that method's own comment) -- the previous 2s bound Closing() used
        // could expire before even a single HALT_TX round trip finished, let alone one that had
        // to wait behind an already-in-flight ordinary command first (now mitigated separately
        // by AbortInFlightDirectCommand, called automatically for every priority enqueue). Sized
        // to the real worst case plus margin, not an arbitrary round number.
        internal const int DirectHaltConfirmTimeoutMs = 4500;

        // T6/T7 shared halt-and-confirm sequence, 2026-08-23: extracted from Closing() so
        // Controller.ApplyEngineMode() (Options-triggered engine restart) can use the exact same
        // protection a normal application exit already had -- previously ApplyEngineMode
        // disconnected/disposed the OLD engine session immediately with no halt at all (Codex
        // finding 1/12, T6: confirmed bug -- a keyed/tuning radio was left to raw process
        // teardown). Blocking, bounded wait for a real response while the old engine session is
        // still alive to answer; times out and proceeds regardless if it doesn't -- process
        // termination (NativeEngineClient.Dispose(), called right after either caller) remains
        // the last-resort backstop either way, unchanged.
        // Independent audit finding, 2026-08-23 (HALT/restart stopped-state confirmation, HIGH
        // PRIORITY): a small, bounded follow-up budget for SnapshotConfirmsTxAndTuneStopped
        // below, ON TOP OF DirectHaltConfirmTimeoutMs's own wait for HALT_TX's "OK" -- both of
        // HaltAndConfirmTxStopped's callers (Controller.ApplyEngineMode, WsjtxClient.Closing)
        // already block their calling thread for up to DirectHaltConfirmTimeoutMs today, so this
        // adds a second, much smaller wait on an already-bounded, already-blocking sequence, not
        // a new open-ended one.
        internal const int DirectHaltStateConfirmBudgetMs = 1200;
        internal const int DirectHaltStateConfirmPollIntervalMs = 200;

        internal bool HaltAndConfirmTxStopped()
        {
            if (opMode <= OpModes.IDLE) return true;    // never connected this session -- nothing to halt
            StopDecodeTimers();
            tuning = false;
            if (!_directConnected) return true;         // already disconnected -- no engine left to reach
            bool halted = HaltTxAndWaitForShutdown(TimeSpan.FromMilliseconds(DirectHaltConfirmTimeoutMs));
            DebugOutput($"{Time()} [DIRECT] HALT_TX {(halted ? "acknowledged (OK received)" : $"did not confirm within {DirectHaltConfirmTimeoutMs}ms")}");
            txEnabled = false;
            wsjtxTxEnableButton = false;
            if (!halted) return false;   // no OK at all -- nothing left to confirm, straight to forced fallback

            // Independent audit finding, 2026-08-23: HALT_TX's own "OK" only proves main.rs's
            // control-port handler received the command and called Engine::halt_tx() (pinned
            // Nexus code) -- NOT that the engine's own transmit/tune state has actually stopped.
            // This does NOT prove physical PTT release either (that remains a real-radio
            // acceptance test, per the same finding) -- it is the strongest confirmation Jimmy
            // can obtain over this control protocol: the engine's own next reported SNAPSHOT
            // state agrees TX/Tune are off.
            bool stateConfirmed = SnapshotConfirmsTxAndTuneStopped(TimeSpan.FromMilliseconds(DirectHaltStateConfirmBudgetMs));
            DebugOutput($"{Time()} [DIRECT] post-halt state confirmation {(stateConfirmed ? "SNAPSHOT confirmed transmitting/tuning both false" : $"did NOT confirm within {DirectHaltStateConfirmBudgetMs}ms -- proceeding to forced fallback")}");
            return stateConfirmed;
        }

        // Polls a real SNAPSHOT (same request DirectPollTick's own automatic poll sends, called
        // directly here since HaltAndConfirmTxStopped is already fully synchronous/blocking on
        // its own caller's thread -- see that method's own comment) until radio.transmitting and
        // radio.tuning both read back false, or `budget` elapses, whichever comes first. Only
        // ever called after HALT_TX's own "OK" already confirmed above -- if the engine were
        // unreachable entirely, HaltAndConfirmTxStopped already returned before reaching here.
        private bool SnapshotConfirmsTxAndTuneStopped(TimeSpan budget)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < budget)
            {
                string json = DirectSendCommandSafe("SNAPSHOT");
                if (!string.IsNullOrEmpty(json) && !json.StartsWith("ERR"))
                {
                    try
                    {
                        var snap = JsonSerializer.Deserialize<DirectSnapshot>(json, DirectJsonOptions);
                        if (snap?.Radio != null && !snap.Radio.Transmitting && !snap.Radio.Tuning)
                            return true;
                    }
                    catch (JsonException)
                    {
                        // Malformed/partial response -- treat like any other miss and retry
                        // within budget, same tolerance DirectPollTick's own poll already has.
                    }
                }
                System.Threading.Thread.Sleep(DirectHaltStateConfirmPollIntervalMs);
            }
            return false;
        }

        // "Start/resume calling CQ" -- release-audit finding, 2026-08-20: SetupCq (WsjtxClient.cs)
        // has always computed curCmd/qsoState locally for both a fresh Call-CQ start AND the
        // post-QSO auto-resume, but Direct's control protocol had no outbound command that meant
        // "transmit CQ now" at all -- WsjtxClient.Uploads.cs's own comment documented this exact
        // gap since the UDP-transport cleanup. Calls EngineHost's CALL_CQ, which reaches
        // Engine::call_cq -- deliberately NOT the mode-switching Engine::start_cq (see main.rs's
        // own comment on this command): call_cq only queues one CQ frame and arms TX, it never
        // hands pileup-answering decisions to Nexus's own auto-sequencer, so Jimmy's
        // CallQueueRanker stays the only thing that ever decides who gets replied to.
        // dir is the exact directed-CQ token SetupCq's own NextDirCq() already resolved (e.g.
        // "DX"), or null/empty for a plain CQ. Codex Audit 04 finding 2, 2026-08-21: now takes an
        // onComplete callback -- SetupCq (WsjtxClient.cs) gates its own local qsoState/curCmd
        // commit and EnableTx() on this reporting success, instead of committing unconditionally
        // before the engine has accepted the command.
        public void DirectSendCq(string dir, Action<bool> onComplete = null)
        {
            if (!DirectAuthorizedToArmTx("CALL_CQ")) { onComplete?.Invoke(false); return; }
            long capturedContactEpoch = System.Threading.Interlocked.Read(ref _contactEpoch);
            // isTxArm: true -- CALL_CQ arms/starts a transmission. See
            // PurgePendingTxArmCommands_NoLock's own comment (Codex Audit 03 release blocker #1):
            // a HALT_TX enqueued while this is still sitting unsent in the normal queue purges it
            // instead of letting it re-arm TX right after the halt.
            EnqueueDirectCommand("CALL_CQ " + (dir ?? "").Trim(), resp =>
            {
                bool ok = resp != null && resp.Length > 0 && !resp.StartsWith("ERR");
                if (!ok)
                {
                    DebugOutput($"{Time()} [DIRECT] CALL_CQ '{dir}' did not return OK (response: {(resp ?? "<no response>")})");
                    // 2026-11-17: say the engine's own reason ("Set your 4-character grid in
                    // Settings before calling CQ") instead of a generic line -- a tester heard
                    // only that CQ failed, never what to fix.
                    Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Call CQ failed", CallCqFailureDetail(resp)));
                }
                else if (capturedContactEpoch != System.Threading.Interlocked.Read(ref _contactEpoch))
                {
                    // Codex Audit 04 finding 3: superseded by a Halt sent while this CALL_CQ was
                    // in flight -- see _contactEpoch's own comment.
                    DebugOutput($"{Time()} [DIRECT] CALL_CQ '{dir}' returned OK but was superseded by a Halt -- not re-arming");
                    ok = false;
                }
                onComplete?.Invoke(ok);
            }, isTxArm: true);
        }

        // What a refused CALL_CQ says: the engine's own words after "ERR ", without a closing
        // period (the "Call CQ failed" line adds the context).
        internal static string CallCqFailureDetail(string resp)
        {
            if (string.IsNullOrWhiteSpace(resp)) return "no answer from the engine";
            string reason = resp.StartsWith("ERR", StringComparison.Ordinal) ? resp.Substring(3).Trim() : resp.Trim();
            reason = reason.TrimEnd('.', ' ');
            return reason.Length > 0 ? reason : "the engine did not say why";
        }

        public void DirectSetTxEnabled(bool enabled)
        {
            if (enabled && !DirectAuthorizedToArmTx("SET_TX_ENABLED 1")) return;
            // isTxArm: only when enabling -- disabling TX must never be purged by a halt (see
            // PurgePendingTxArmCommands_NoLock's own comment, Codex Audit 03 release blocker #1).
            EnqueueDirectCommand("SET_TX_ENABLED " + (enabled ? "1" : "0"), resp =>
            {
                if (resp == null || resp.Length == 0 || resp.StartsWith("ERR"))
                    DebugOutput($"{Time()} [DIRECT] SET_TX_ENABLED {(enabled ? 1 : 0)} did not return OK (response: {(resp ?? "<no response>")})");
            }, isTxArm: enabled);
        }

        // PSK Reporter checkbox (Options), live path for direct-engine mode -- see
        // TogglePskReporter's own comment (WsjtxClient.Protocol.cs) for why this needed adding:
        // usePskReporter never actually sent anything anywhere before this, in either transport.
        public void DirectSetPskReporter(bool on)
        {
            EnqueueDirectCommand("SET_PSKREPORTER " + (on ? "1" : "0"), null);
        }

        // ── Hound (traditional FT8 DXpedition Hound), 2026-09-26 ──
        // Jimmy only ASKS; Nexus owns every Hound rule (the >1000 Hz first call, moving TX onto
        // the Fox, the quiet finish on the Fox's RR73, the in-QSO Fox-frame reattach) -- see
        // EngineHost set_special_op. Session only, never saved: Nexus drops Hound at every launch
        // because, left on by accident, it silently breaks every ordinary QSO (no parting 73).
        // FT8 only (EngineHost refuses it elsewhere and turns it off on leaving FT8). A contact
        // already in progress keeps the rules it started under (Nexus hound_split).
        private bool _houndRequested;                 // the operator's session choice
        private string _engineSpecialOp = "none";     // what the engine last reported
        private bool _houndSentThisConnection;        // re-sent once after an engine restart

        internal bool HoundActive => _engineSpecialOp == "hound";

        public bool ToggleHound()
        {
            if (!_directConnected)
            {
                StatusView.ShowMessage(Wording.Get("Msg.HoundNoEngine"), false);
                return true;
            }
            if (!_houndRequested && mode != "FT8")
            {
                StatusView.ShowMessage(Wording.Get("Msg.HoundFt8Only"), false);
                return true;
            }
            _houndRequested = !_houndRequested;
            DirectSetSpecialOp(_houndRequested);
            return true;
        }

        private void DirectSetSpecialOp(bool hound)
        {
            _houndSentThisConnection = true;
            string houndOrigin = ctrl.ActiveHotkeyOrigin;   // a refusal is Ctrl+Shift+D's answer too
            EnqueueDirectCommand("SET_SPECIAL_OP " + (hound ? "hound" : "none"), resp =>
            {
                if (resp != null && resp.StartsWith("OK "))
                {
                    ApplyEngineSpecialOp(resp.Substring(3).Trim());
                    return;
                }
                _houndRequested = HoundActive;
                ctrl.WithHotkeyOrigin(houndOrigin, () =>
                    StatusView.ShowMessage(Wording.Fill("Msg.HoundNotChanged", ("Reason", resp == null ? "engine not responding" : resp.StartsWith("ERR ") ? resp.Substring(4) : resp)), false));
            });
        }

        // Reconcile with the engine's ACTUAL state (a command response, or SNAPSHOT's specialOp).
        // Announces only a real change, shows HOUND in the window title while active, re-sends
        // the operator's choice once after an engine restart (Nexus launches with Hound off), and
        // drops the choice when the engine turned it off for leaving FT8.
        // Every window's title says the program and the mode (Jim, 2026-12-24): Alt+Tab and the
        // taskbar read "Jimmy Next - FT8", "Jimmy Next - JS8", "Jimmy Next - WSPR".
        internal static string WindowTitle(string program, string mode) =>
            string.IsNullOrEmpty(mode) ? program : $"{program} - {mode}";

        private void UpdateMainTitle()
        {
            if (ctrl == null || ctrl.IsDisposed) return;
            string t = WindowTitle(pgmName, InChat || InWspr ? null : mode) + (HoundActive ? " - HOUND" : "");
            if (ctrl.Text != t) ctrl.Text = t;
        }

        private void ApplyEngineSpecialOp(string engineState)
        {
            if (engineState == null) return;   // older EngineHost: no specialOp in its snapshot
            if (_houndRequested && engineState == "none")
            {
                if (mode != "FT8") _houndRequested = false;
                else if (!_houndSentThisConnection) { DirectSetSpecialOp(true); return; }
            }
            if (engineState == _engineSpecialOp) return;
            _engineSpecialOp = engineState;
            UpdateMainTitle();
            DebugOutput($"{Time()} [DIRECT] Hound {(HoundActive ? "ON" : "OFF")} (engine specialOp:'{engineState}', requested:{_houndRequested}, mode:{mode})");
            StatusView.ShowMessage(Wording.Get(HoundActive ? "Msg.HoundOn" : "Msg.HoundOff"), false);
        }

        // Alt+T (Toggle Tune Mode) for direct-engine mode -- see WsjtxClient.BandAudio.cs's
        // ToggleTuningProcess for why this exists (F11/F12 apply live during Tune, unlike a
        // normal FT8/FT4 slot). Engine::set_tune already existed (Nexus's own Tauri UI uses it);
        // this just exposes it, matching every other DirectSetXxx helper above.
        //
        // Returns success (unlike the fire-and-forget DirectSetXxx helpers above) -- found live,
        // 2026-08-10: ToggleTuningProcess used to flip its own `tuning` field unconditionally
        // right after calling this, which under classic WSJT-X/UDP mode (no engine host running
        // at all, DirectSendCommand can't even connect) claimed "Tune started" and let F11/F12
        // proceed as if a real tune carrier existed when nothing had actually happened.
        //
        // Release-audit finding, 2026-08-20 (partial fix, tracked as follow-up work, not done
        // here): this, DirectSetTier, and DirectSetFrequency below are the three DirectSetXxx
        // commands whose bool result a caller still consumes SYNCHRONOUSLY on the UI thread
        // (ToggleTuningProcess/SetOperatingMode/RetuneBand each branch on it immediately to
        // decide what to tell the operator) -- unlike every fire-and-forget DirectSendXxx/
        // DirectSetXxx above, these three still block the UI thread for DirectSendCommand's full
        // bounded connect/read wait. Converting them the same way needs each of those three
        // callers restructured to a background-dispatch + UI-thread-marshaled-callback shape
        // (matching DirectPollTick's own pattern) rather than a same-signature drop-in change --
        // real, still-open work, deliberately not attempted in the same pass that fixed the
        // fire-and-forget commands, to avoid rushing a change to core Tune/mode/frequency control
        // flow without live-radio verification.
        // Codex Audit 02 follow-up, 2026-08-21: now routes through the ordered dispatcher (see its
        // class comment above) instead of running synchronously or opening its own independent
        // Task.Run -- ToggleTuningProcess (WsjtxClient.BandAudio.cs) passes onComplete instead of
        // wrapping this call in its own Task.Run+BeginInvoke; the dispatcher already marshals
        // onComplete onto the UI thread.
        // Alt+Shift+T: the radio's own antenna tuner (EngineHost ATU_START / ATU_STATUS / ATU_RECEIVE,
        // main.rs kenwood_atu). onReply gets the engine's raw reply, or null when it could not be
        // sent. A start keys the radio, so it is a TX-arm command (purged by an emergency halt).
        internal void DirectAtuCommand(string command, Action<string> onReply)
        {
            bool arm = command.StartsWith("ATU_START", StringComparison.Ordinal);
            if (arm && !DirectAuthorizedToArmTx(command)) { onReply?.Invoke(null); return; }
            EnqueueDirectCommand(command, resp => onReply?.Invoke(resp), isTxArm: arm);
        }

        public void DirectSetTuning(bool on, Action<bool> onComplete)
        {
            if (on && !DirectAuthorizedToArmTx("SET_TUNING 1")) { onComplete?.Invoke(false); return; }
            long capturedContactEpoch = System.Threading.Interlocked.Read(ref _contactEpoch);
            // isTxArm: only when starting Tune -- a continuous test carrier is exactly the kind
            // of transmission an emergency halt must prevent restarting; turning tuning OFF must
            // never be purged (Codex Audit 03 release blocker #1, see
            // PurgePendingTxArmCommands_NoLock's own comment).
            EnqueueDirectCommand("SET_TUNING " + (on ? "1" : "0"),
                resp =>
                {
                    bool ok = resp != null && resp.StartsWith("OK");
                    // HALT/restart stopped-state confirmation, 2026-08-23 (independent audit
                    // finding: "an already-received/in-flight command cannot later re-arm TX
                    // after Halt/restart"): mirrors DirectSendReply/DirectSendCq's own identical
                    // check -- a SET_TUNING 1 that was still in flight when HALT_TX ran and only
                    // reports OK afterward must not let ToggleTuningProcess's own onComplete
                    // (WsjtxClient.BandAudio.cs) flip the local `tuning` flag back to true right
                    // after a halt just confirmed it stopped. See _contactEpoch's own comment.
                    if (ok && on && capturedContactEpoch != System.Threading.Interlocked.Read(ref _contactEpoch))
                    {
                        DebugOutput($"{Time()} [DIRECT] SET_TUNING 1 returned OK but was superseded by a Halt -- not re-arming");
                        ok = false;
                    }
                    onComplete(ok);
                }, isTxArm: on);
        }

        // Options > Decode tab's "Decode depth" (Fast/Normal/Deep) -- the one Decode-tab setting
        // with a live setter on the engine (Engine::set_decode_depth), so OptionsDlg's
        // SaveDecodeTab calls this instead of restarting the engine when depth is the only thing
        // that changed. depth must be 1, 2, or 3. Like DirectSendCommand itself, this reaches the
        // engine's control port regardless of whether Jimmy's own transport is UDP or Direct --
        // both talk to the same already-running engine process over this same port.
        public void DirectSetDecodeDepth(int depth)
        {
            EnqueueDirectCommand("SET_DECODE_DEPTH " + depth, null);
        }

        // Options > Decode tab's decoder choices (Nexus 1.25: FT8/FT4 decoder, JTDX preset,
        // Custom knobs) -- live through EngineHost's SET_DECODERS, no engine restart.
        public void DirectSetDecoders(string spec)
        {
            EnqueueDirectCommand("SET_DECODERS " + spec, null);
        }

        // Options > General's antenna (the profile's, 2026-12-10), at every connect and whenever it
        // changes: logged as MY_ANTENNA and sent with the Open Spotting Network's station details.
        public void DirectSendStationAntenna()
        {
            EnqueueDirectCommand(ctrl.NativeEngine.AntennaCommand(), null);
        }

        // Options > General's Open Spotting Network switches (OpenSpotting), at every connect and
        // whenever they change. The version names Jimmy Next to the network.
        public void DirectSendOpenSpotting()
        {
            string version = ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                System.Reflection.Assembly.GetExecutingAssembly(),
                typeof(System.Reflection.AssemblyInformationalVersionAttribute)))?.InformationalVersion;
            EnqueueDirectCommand(OpenSpotting.Command(OpenSpotting.TakePart, OpenSpotting.ShowScores, version), null);
        }

        // "Use best Tx frequency" apply step, restored 2026-08-18 -- see CalcBestOffset's own
        // comment (WsjtxClient.BandAudio.cs) for the full investigation/restoration history.
        // Called from SetupCq (before calling CQ) and ReplyTo (before replying), same two real
        // moments the old Andy-WM8Q-fork OptReq command used to fire from, before that whole
        // compatibility layer was removed (8b79743) for crashing the native engine. Reaches
        // Engine::set_tx_offset via the new SET_TX_OFFSET control command -- deliberately NOT
        // REPLY's dxFreqHz field, which has different semantics (follow a specific DX station's
        // own frequency, not pick a quiet gap for Jimmy's own transmission). Fire-and-forget, same
        // as DirectSetDecodeDepth/DirectSetPskReporter above -- a dropped SET_TX_OFFSET just means
        // this particular Tx uses whatever offset the engine already had, not a safety concern.
        //
        // onComplete (audit finding 1, 2026-08-27): the manual frequency hotkeys pass a callback
        // so they can announce the change only after the engine actually confirms it -- rather
        // than speaking the requested value while EngineHost is restarting/unreachable and the
        // marker never moved. true = the engine returned OK; false = ERR/timeout/no response.
        // The automatic pre-reply placement still passes null (best-effort, doesn't announce a
        // number). The dispatcher marshals onComplete onto the UI thread.
        // The tone the engine is really on after "OK <hz>": some modes limit it (WSPR 1400-1600 Hz).
        internal static int OffsetApplied(string resp, int asked) =>
            resp != null && resp.StartsWith("OK ") && int.TryParse(resp.Substring(3), out int hz) ? hz : asked;

        public void DirectSetTxOffset(double hz, Action<bool, int> onComplete = null)
        {
            if (hz <= 0) { onComplete?.Invoke(false, 0); return; }
            string arg = hz.ToString(System.Globalization.CultureInfo.InvariantCulture);
            EnqueueDirectCommand("SET_TX_OFFSET " + arg,
                onComplete == null ? (Action<string>)null
                    : resp => onComplete(resp != null && resp.Length > 0 && !resp.StartsWith("ERR"), OffsetApplied(resp, (int)hz)));
        }

        // Companion to DirectSetTxOffset for the receive marker (Engine::set_rx_offset via the
        // SET_RX_OFFSET control command, EngineHost/src/main.rs). Jimmy Next's accessible Rx/Tx
        // frequency controls make Jimmy the single authority on BOTH audio offsets -- ReplyTo
        // always passes REPLY's dxFreqHz as null and instead calls this to move RX onto the
        // worked station's decoded audio frequency ("follow the station on receive", every
        // Hold/Best-mode reply and every caller-answers-our-CQ), and DirectSetTxOffset for the
        // TX side. Same fire-and-forget contract: a dropped one just leaves the marker where it
        // was for one more cycle. Engine clamps 200-4000 Hz.
        public void DirectSetRxOffset(double hz, Action<bool, int> onComplete = null)
        {
            if (hz <= 0) { onComplete?.Invoke(false, 0); return; }
            string arg = hz.ToString(System.Globalization.CultureInfo.InvariantCulture);
            EnqueueDirectCommand("SET_RX_OFFSET " + arg,
                onComplete == null ? (Action<string>)null
                    : resp => onComplete(resp != null && resp.Length > 0 && !resp.StartsWith("ERR"), OffsetApplied(resp, (int)hz)));
        }

        // The single origin point for SET_TX_LEVEL. Both F11/F12 (WsjtxClient.BandAudio.cs's
        // AudioLevel(), a relative +/- step) and the Options > Radio "FT8/FT4 transmit tone level"
        // spinner (an absolute set) come through here. Options is modeless, so the two can be
        // driven at once; _txLevelChangeInFlight serializes them to one outstanding engine command.
        //
        // onDone(true, applied) fires only AFTER the engine returns OK, with `applied` = the
        // clamped value now in effect; the cached level (_engineTxLevel) is updated at that same
        // moment and never before -- and, when "Remember F11/F12 audio level per band" is on, the
        // engine's per-band memory is read back then (DirectReadFtDriveMemory). onDone(false, 0) means the change did NOT take: the engine
        // was unreachable / returned ERR / timed out, or another level change was already in flight
        // -- callers must not display, cache, or remember a value in that case.
        public void DirectSetEngineTxLevel(double level01, Action<bool, double> onDone = null)
        {
            if (_txLevelChangeInFlight) { onDone?.Invoke(false, 0); return; }
            double next = Math.Max(0.0, Math.Min(1.0, level01));
            _txLevelChangeInFlight = true;
            EnqueueDirectCommand("SET_TX_LEVEL " + next.ToString(System.Globalization.CultureInfo.InvariantCulture), resp =>
            {
                bool ok = resp != null && resp.Length > 0 && !resp.StartsWith("ERR");
                if (ok)
                {
                    // Set the cache before clearing the in-flight flag, so a poll that lands in
                    // this instant (its refresh is gated on !_txLevelChangeInFlight) can't briefly
                    // overwrite the just-confirmed value with a pre-change snapshot.
                    _engineTxLevel = next;
                    // Fix, 2026-09-14: unconditional last-used level, independent of the opt-in
                    // per-band memory below -- see RadioSettings.LastTxLevel's own comment for why
                    // (the engine's own fresh-process default is 80%, and per-band memory alone
                    // does nothing when it's off or the current band has no saved entry yet).
                    ctrl.Radio.LastTxLevel = next;
                    // The engine remembered this pick for the band and mode (Nexus 1.23): keep
                    // what it now holds.
                    if (ctrl.Radio.RememberTxLevelPerBand)
                        DirectReadFtDriveMemory();
                    // Item 2 (2026-09-10): also commit this confirmed level to the active profile
                    // on disk, debounced (~750 ms) so a burst of F11/F12 presses is one write -- it
                    // no longer waits for the next clean shutdown, so a forced close or an upgrade
                    // in between keeps the adjustment. Now unconditional (2026-09-14) so
                    // LastTxLevel above gets the same forced-exit resilience even when per-band
                    // memory is off.
                    ctrl.NoteTxLevelPerBandConfirmed();
                }
                _txLevelChangeInFlight = false;
                onDone?.Invoke(ok, next);
            });
        }

        // Alt+M (Toggle Mode) equivalent for direct-engine mode -- see SetOperatingMode's own
        // comment for why classic UDP/CAT mode never needed this (WSJT-X's UDP API has no
        // outbound mode-change command; Jimmy only ever observed WSJT-X's own self-reported
        // mode). newTier must be "FT8", "FT4" or "FT2".
        //
        // Returns success (unlike a fire-and-forget DirectSetXxx helper) -- found live (Codex
        // release audit, 2026-08-19): this used to be void, discarding whether the engine ever
        // confirmed the tier switch, while SetOperatingMode changed Jimmy's own `mode` field
        // unconditionally right after calling it. An unreachable engine, a dropped connection, a
        // timed-out read, or an explicit ERR reply all left Jimmy believing it was on the new
        // mode while the engine -- and the actual FT8/FT4 decode/TX cycle on the air -- silently
        // stayed on the old one. Same bug class DirectSetTuning was already fixed for (2026-08-10,
        // see its own comment); this is that fix applied to Alt+M.
        // Codex Audit 02 follow-up, 2026-08-21: now routes through the ordered dispatcher (see its
        // class comment above) instead of running synchronously or opening its own independent
        // Task.Run -- SetOperatingMode (WsjtxClient.Protocol.cs) and the startup tier restore
        // below pass onComplete instead of wrapping this call in their own Task.Run+BeginInvoke;
        // the dispatcher already marshals onComplete onto the UI thread.
        // Tier-confirmation redesign, 2026-09-15: EngineHost's SET_TIER response now carries the
        // resulting tier and period directly -- "OK <TIER> <PERIOD_SECS>", e.g. "OK FT4 7.5" --
        // read by EngineHost from the SAME engine lock Engine::set_tier itself runs under, so it
        // is already authoritative by construction (set_tier is synchronous and infallible;
        // confirmed directly against the pinned tempo-app/src/engine.rs -- by the time it
        // returns, the resulting tier/period are already real). Mirrors Nexus's own Tauri
        // `set_tier` command, which returns the fresh snapshot the same way instead of a bare
        // acknowledgement. Deliberately NO bare-"OK" compatibility fallback: an EngineHost that
        // doesn't speak this response shape is a build/version mismatch between Jimmy and its own
        // bundled engine host, not a case to silently paper over by trusting an unconfirmed
        // acknowledgement -- callers REQUIRE and VALIDATE this response, they do not merely trust
        // it. onComplete(ok, resultingTier, periodSecs): ok=false and both other args null for
        // anything that isn't exactly this shape (a real ERR, a malformed line, no response at
        // all, or the connection dropping).
        public void DirectSetTier(string newTier, Action<bool, string, double?> onComplete)
        {
            EnqueueDirectCommand("SET_TIER " + newTier, resp =>
            {
                if (resp != null)
                {
                    string[] parts = resp.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 3 && parts[0] == "OK" &&
                        double.TryParse(parts[2], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double periodSecs))
                    {
                        onComplete(true, parts[1], periodSecs);
                        return;
                    }
                }
                onComplete(false, null, null);
            });
        }

        // Band Up/Down and Options>Frequencies hotkeys' retune path, native/Direct-engine mode.
        // Replaces the old RigctldClient.SetFrequency write (a second, uncoordinated client on
        // the same rigctld session the engine host itself owns) with the engine's own
        // Engine::set_frequency via this command -- Nexus is then the only thing that ever
        // writes a frequency to the radio, and it owns halt/split-clear/dial-memory/retry itself.
        // mode is the logical sideband label Engine::set_frequency expects, not a raw CAT mode
        // word; callers should pass "USB" for FT8/FT4 (Nexus forces the DATA submode USB-side
        // unconditionally for Digital operation, regardless of band -- see settings.rs's own
        // rig_mode_on_sideband comment), matching every FT8/FT4 test call site in the engine.
        // Returns success, same as DirectSetTuning/DirectSetTier above -- callers need to know
        // whether the retune actually reached the engine before claiming a band change happened.
        // Codex Audit 02 follow-up, 2026-08-21: now routes through the ordered dispatcher (see its
        // class comment above) instead of running synchronously or opening its own independent
        // Task.Run -- RetuneBand (WsjtxClient.BandAudio.cs) passes onComplete instead of wrapping
        // this call in its own Task.Run+BeginInvoke; the dispatcher already marshals onComplete
        // onto the UI thread.
        public void DirectSetFrequency(double hz, string band, string mode, Action<bool> onComplete)
        {
            var args = new DirectSetFrequencyArgs { Hz = hz, Band = band, Mode = mode };
            string json = JsonSerializer.Serialize(args, DirectJsonOptions);
            EnqueueDirectCommand("SET_FREQUENCY " + json, resp =>
            {
                bool ok = resp != null && resp.Length > 0 && !resp.StartsWith("ERR");
                if (ok) WatchRadioMode();
                if (!ok)
                    DebugOutput($"{Time()} [DIRECT] SET_FREQUENCY {band}/{hz}Hz/{mode} did not return OK (response: {(resp ?? "<no response>")})");
                else
                    RequestDirectPollNow();
                onComplete?.Invoke(ok);
            });
        }

        // Frequency-override authority split, 2026-08-24 (independent audit finding): Nexus's
        // own Engine::set_tier has an internal auto-QSY that retunes to ITS OWN stock band-plan
        // dial on every tier switch (engine.rs, "switching the mode moves the rig to the NEW
        // mode's dial for the CURRENT band"), independent of whatever dial Jimmy just restored
        // or commanded -- harmless on a band the operator has never customized (Jimmy's own
        // built-in defaults, freqsDict above, already match Nexus's stock table exactly on every
        // band checked), but an unnecessary extra retune on any band the operator HAS
        // customized. Engine::band_plan already has a documented, intended extension point for
        // exactly this ("WSJT-X Settings > Frequencies" overrides, Settings.working_frequencies)
        // -- this builds Jimmy's side of that hand-off. Only the PRIMARY entry per band+mode
        // (FrequencySettings.cs's own "the FIRST entry matching the current mode is that band's
        // primary/canonical frequency" contract) is sent, not every direct-jump hotkey extra --
        // Engine::band_plan has exactly one dial per (band,mode) row, so only the canonical one
        // is meaningful to it. A band the operator has never customized is deliberately left out
        // entirely (not backfilled from Jimmy's own defaults) so Nexus's own stock table --
        // already correct there -- is used unmodified, matching Engine::band_plan's own "Empty
        // overrides = stock" semantics exactly. Shared by NativeEngineClient.Launch (the startup
        // --working-frequencies CLI arg) and OptionsDlg's Frequencies-tab save (the live
        // SET_WORKING_FREQUENCIES command below) so the two never compute this differently.
        internal static List<WorkingFreqArg> BuildWorkingFrequencyEntries(FrequencySettings freq)
        {
            // Index-aligned with this class's own private `bands` field (160/80/60/40/30/20/17/
            // 15/12/10/6) -- FrequencySettings.cs's own class comment documents the same
            // contract; there is no shared constant to import instead (bands is a private
            // instance field, not static).
            int[] bandNumbers = { 160, 80, 60, 40, 30, 20, 17, 15, 12, 10, 6 };
            var result = new List<WorkingFreqArg>();
            for (int i = 0; i < freq.Bands.Length && i < bandNumbers.Length; i++)
            {
                foreach (string mode in new[] { "FT8", "FT4", "FT2" })
                {
                    // The band's main row; a default one is left out, so Nexus's own dial (and its
                    // 60 m rule for this call) is used there (2026-12-26).
                    var entry = FrequencySettings.MainFor(freq.Bands[i], mode);
                    if (entry == null || entry.IsDefault) continue;
                    result.Add(new WorkingFreqArg { Band = $"{bandNumbers[i]}m", Mode = mode, Mhz = (double)(entry.FreqKHz / 1000m) });
                }
            }
            return result;
        }

        // Live counterpart of --working-frequencies (BuildWorkingFrequencyEntries's own
        // comment) -- OptionsDlg calls this when the operator saves an edited
        // Options>Frequencies entry mid-session, so Nexus's own auto-QSY picks up the new dial
        // immediately without an EngineHost restart.
        public void DirectSetWorkingFrequencies(List<WorkingFreqArg> entries, Action<bool> onComplete)
        {
            string json = JsonSerializer.Serialize(entries, DirectJsonOptions);
            EnqueueDirectCommand("SET_WORKING_FREQUENCIES " + json, resp =>
            {
                bool ok = resp != null && resp.Length > 0 && !resp.StartsWith("ERR");
                if (!ok)
                    DebugOutput($"{Time()} [DIRECT] SET_WORKING_FREQUENCIES did not return OK (response: {(resp ?? "<no response>")})");
                onComplete?.Invoke(ok);
            });
        }

        // T7 (release-critical, 2026-08-23): the dispatcher's own class comment above already
        // documented that a priority HALT_TX cannot preempt a command already dequeued and
        // blocked inside DirectSendCommand -- it can only jump ahead of commands still WAITING.
        // Confirmed real: DirectSendCommand's own worst case is ~4s (1000ms connect + 3000ms
        // read, immediately below), so an already-in-flight ordinary command could make an
        // emergency HALT_TX wait behind that FULL budget before the single ordered worker is
        // even free to send it. Tracks whichever DirectCommandRequest is currently blocked
        // inside DirectSendCommand (there is at most one -- the worker is strictly serial) so a
        // priority enqueue can force it to fail fast instead of running out its full timeout.
        // volatile: read from whatever thread calls EnqueueDirectCommand (usually the UI
        // thread), written only by the single worker thread.
        //
        // Ownership fix, 2026-09-26: ONLY the command worker publishes here (trackForAbort in
        // DirectSendCommand). The background SNAPSHOT poll (DirectPollTick) and the post-halt
        // SNAPSHOT confirmation loop also call DirectSendCommand, concurrently with the worker;
        // they used to publish and then CLEAR this field too, so a poll finishing while an
        // ordinary command was stuck left HALT_TX nothing to abort (the halt then waited out the
        // stuck command's own ~4s budget), and a HALT_TX landing mid-poll closed the POLL's
        // socket instead ("SNAPSHOT poll failed: Cannot access a disposed object", live log
        // 2026-09-25, six times -- each within a millisecond of a HALT_TX).
        private volatile TcpClient _directInFlightClient;

        // Closes whatever Direct command is currently blocked in DirectSendCommand, if any --
        // makes its blocked ConnectAsync/Read throw immediately (caught by
        // DirectSendCommandSafe, same as any other transport failure) instead of running out
        // its own ~4s worst-case budget, so the single ordered worker becomes free to dequeue
        // and send a just-enqueued priority HALT_TX right away. Safe to call whether or not
        // anything is actually in flight, and safe against the field changing/clearing
        // concurrently (Close() on an already-disposed TcpClient just throws
        // ObjectDisposedException, swallowed here -- best-effort, matching every other
        // best-effort teardown in this class).
        private void AbortInFlightDirectCommand()
        {
            try { _directInFlightClient?.Close(); } catch { /* best-effort */ }
        }

        // One command, one short-lived TCP connection, matching the control server's own
        // one-connection-per-request shape (EngineHost/src/main.rs's run_control_server) --
        // deliberately not a persistent stream, so a hung/slow engine host can never leave this
        // blocking on a socket that will never send anything, only ever on this bounded
        // connect/read pair. Instance method (not static, as originally written) specifically so
        // it can publish the in-flight client to _directInFlightClient above -- T7's abort path
        // needs a handle to whatever is currently blocked here. trackForAbort is true ONLY for the
        // command worker (see _directInFlightClient's ownership comment); every other caller
        // leaves the worker's published client alone.
        private string DirectSendCommand(string command, bool trackForAbort = false)
        {
            using (var client = new TcpClient())
            {
                if (trackForAbort) _directInFlightClient = client;
                try
                {
                    var connectTask = client.ConnectAsync(System.Net.IPAddress.Loopback, _directControlPort).ObserveFault();
                    if (!connectTask.Wait(1000) || !client.Connected) return null;

                    using (var stream = client.GetStream())
                    {
                        stream.WriteTimeout = 1000;
                        stream.ReadTimeout = 3000;
                        byte[] cmd = Encoding.UTF8.GetBytes(command + "\n");
                        stream.Write(cmd, 0, cmd.Length);
                        client.Client.Shutdown(SocketShutdown.Send);

                        using (var ms = new System.IO.MemoryStream())
                        {
                            byte[] buf = new byte[8192];
                            int n;
                            try
                            {
                                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                                    ms.Write(buf, 0, n);
                            }
                            catch (System.IO.IOException)
                            {
                                // Read timeout, connection reset, or AbortInFlightDirectCommand's
                                // own Close() above -- best-effort, return whatever arrived
                                // before that (usually nothing useful, but never throws).
                            }
                            return Encoding.UTF8.GetString(ms.ToArray()).TrimEnd('\r', '\n');
                        }
                    }
                }
                finally
                {
                    // Plain assignment, not compare-and-swap: only the single ordered worker
                    // (RunDirectCommandWorkerAsync, strictly one request at a time) ever passes
                    // trackForAbort, so there is never a second publisher whose "clear" could race
                    // this one's.
                    if (trackForAbort) _directInFlightClient = null;
                }
            }
        }

        // CamelCase naming policy matters for BOTH directions: deserializing SNAPSHOT's JSON
        // (AppSnapshot's own #[serde(rename_all = "camelCase")], tempo-app/src/dto.rs) and
        // serializing REPLY's own JSON (EngineHost/src/main.rs's ReplyArgs, same rename_all) --
        // PropertyNameCaseInsensitive alone only helps the deserialize direction; without the
        // naming policy too, REPLY would send PascalCase field names ("Dxcall") that Rust's
        // serde -- case-SENSITIVE by default -- would silently fail to match.
        //
        // internal (not private): JimmyTests' direct-vs-UDP plumbing parity test (added
        // 2026-08-09 after finding dialFrequency/mode field gaps this exact way, live) needs
        // to build a DirectSnapshot from a hand-written JSON string using these same options,
        // so the test also proves the JSON shape itself still matches, not just the C# side.
        internal static readonly JsonSerializerOptions DirectJsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        // Codex Audit 03 release blocker #1 regression test hook, 2026-08-21: a direct,
        // deterministic check of the purge fix (PurgePendingTxArmCommands_NoLock) that needs no
        // real network I/O or stub engine host -- avoids the timing/port-sharing flakiness a
        // real-connection test would inherit from running inside a ~1000-test single process
        // (SNAPSHOT poll timers and leftover dispatcher workers from other tests all sharing the
        // same control port).
        internal bool TestDirectNormalQueueHasTxArmCommand()
        {
            lock (_directQueueLock)
            {
                foreach (var item in _directNormalQueue)
                    if (item.IsTxArm) return true;
            }
            return false;
        }

        // Marks the ordered command worker as "already started" so EnqueueDirectCommand never
        // spawns it. Lets the purge-fix regression test inspect exactly what a HALT_TX enqueue
        // does to the queues, with no background worker racing the assertion by dequeuing the
        // command first (a real Task.Run scheduling race that varies with overall suite load --
        // see HaltPurgesQueuedTxArmCommandTests). Call before the first EnqueueDirectCommand.
        internal void TestSuppressDirectCommandWorker()
        {
            lock (_directQueueLock) _directCommandWorkerStarted = true;
        }

        // ── Test-only hooks (JimmyTests, see InternalsVisibleTo in AssemblyInfo.Testing.cs) ──
        // Exercise the exact same DirectApplyStatus/DirectApplyDecodes pipeline the live poll
        // loop calls, without starting _directPollTimer or touching the network/control port --
        // a synthetic DirectSnapshot goes in, the same downstream classification/call-queue/
        // raw-decode-history code runs, nothing here talks to a real or fake engine process.
        internal void TestApplyDirectSnapshot(string myCallIn, string myGridIn, DirectSnapshot snap)
        {
            myCall = string.IsNullOrWhiteSpace(myCallIn) ? null : myCallIn.Trim().ToUpperInvariant();
            myGrid = myGridIn;
            // ProcessDecodeMsg's own first real guard is "if (opMode != OpModes.ACTIVE) return;"
            // -- ConnectDirectEngine always sets this before the poll timer's first tick reaches
            // it; matched here since this bypasses ConnectDirectEngine entirely.
            opMode = OpModes.ACTIVE;
            // S2 (2026-09-08): run the same one-shot contract check the live poll does, so the
            // Direct test pipeline covers it. A no-op for the many test snapshots with no
            // sessionToken (returns immediately, exactly like an unauthenticated live client).
            DirectCheckSemanticEnvelopeContract(snap);
            DirectApplyStatus(snap);
            DirectApplyDecodes(snap);
        }

        // S2 test hooks: the per-session semantic-envelope coverage tally + how many first-
        // snapshot contract violations were detected this session.
        internal long TestDirectDecodeRowsSeen => _directDecodeRowsSeen;
        internal long TestDirectDecodeRowsWithSemantics => _directDecodeRowsWithSemantics;
        internal long TestDirectSemanticEnvelopeMisses => _directSemanticEnvelopeMisses;
        internal void TestResetSemanticContractCheck() => _directSemanticContractCheckedToken = null;

        internal string TestCallQueueString => _callQueueStore.CallQueueString();
        internal List<EnqueueDecodeMessage> TestRawDecodeHistory => _rawDecodeHistory;
        // Test-only (item 1, 2026-08-24): ShowRawDecodes is private, and its own real trigger
        // (a new decode arriving via TestApplyDirectSnapshot) always stamps SinceMidnight from
        // the real wall clock -- not controllable from a test, and the even/odd period boundary
        // it needs to land on to prove BOTH alternating sides render correctly would make a test
        // that waits for real time to cross it slow and flaky. This lets a test instead populate
        // TestRawDecodeHistory directly with entries carrying whatever exact SinceMidnight it
        // needs, then render deterministically.
        internal void TestShowRawDecodes() => ShowRawDecodes();
        // Test-only: the Normal Stations Available / Advanced TX1-TX2 row builder, so
        // SpaceCallsignsAndGridsTests can prove its callsign + grid follow the checkbox.
        internal string TestBuildCallWaitingRow(string call, EnqueueDecodeMessage d) => BuildCallWaitingRow(call, d);
        // Retired 2026-09-03: routine status is now ALWAYS rendered to the view immediately
        // (RenderStatusVisible) -- there is no pending/batched visible text any more, so this
        // always returns null. Kept as a harmless no-op so the few tests that still fall back to
        // `?? wc.TestPendingStatusText` compile unchanged.
        internal string TestPendingStatusText => null;

        // Test-only: force a routine status render right now, using the current field state
        // (DirectApplyStatus only calls ShowStatus itself on the first tick / a band or
        // transmitting change -- see its own comment). Lets a test check the composed routine
        // status after a plain state change like CAT dropping, exactly as a later decode tick
        // would produce it in the field.
        internal void TestShowStatus() => ShowStatus();
        internal void TestSetClosingOverDue(DateTime? untilUtc, bool tx) { _closingOverDueUntilUtc = untilUtc; transmitting = tx; }
        internal void TestServicePendingAutoStart() => ServicePendingAutoStart();
        internal bool TestClosingOverPending => ClosingOverPending;
        internal void TestSetLoggedCallTx(string call, bool tx) { loggedCall = call; transmitting = tx; }

        // When a decode was heard, for its period (operator, 2026-10-02). Nexus decodes each
        // period twice: an early pass ending ~12 s in, and a deeper pass -- the weaker stations --
        // ending 0-2 s after the period is over. A decode is stamped with when it arrives, so the
        // deeper pass's decodes (18.5% of a day's) were stamped into the NEXT period: listed on
        // the wrong side (SP1MGM sat in the transmit-side list, blanked while transmitting) and,
        // answered, set Jimmy's own transmit side the wrong way round. No decode can finish in
        // the first half of a period (its own audio is not over until ~12.6 s of 15, ~4.5 of 7.5),
        // so one arriving then belongs to the period before: stamped just before that period's
        // end. Otherwise the arrival time stands -- ages measured from it barely change.
        internal static DateTime DecodeHeardUtc(DateTime arrivedUtc, double periodSecs)
        {
            if (periodSecs <= 0) return arrivedUtc;
            double into = arrivedUtc.TimeOfDay.TotalSeconds % periodSecs;
            return into < periodSecs / 2 ? arrivedUtc.AddSeconds(-(into + 0.5)) : arrivedUtc;
        }

        // The routine line's speech fragments for a line made of these clauses.
        internal IReadOnlyList<RoutineFragment> TestBuildRoutineFragments(string status, SpeakWhen baseWhen,
            params (NotificationEventType Type, string Text)[] clauses)
        {
            _clauseTextsThisRender.Clear();
            foreach (var c in clauses) _clauseTextsThisRender[c.Type] = c.Text;
            return BuildRoutineFragments(status, baseWhen, SpeakCondition.Always);
        }

        // Test-only: the receive-side role-scope regression coverage
        // (RoutineReceiveSideRoleScopeTests, JimmyTests) needs to drive the exact slot state
        // ShowStatus reads -- which slot is Jimmy's transmit side (txFirst), which slot's receive
        // period just ended (lastDecodeEvenPeriod), and each side's snapshot count -- without a
        // full real decode round trip through DirectApplyDecodes/ShowAdvancedQueue.
        internal void TestSetTxFirst(bool v) => txFirst = v;
        internal void TestSetLastDecodeEvenPeriod(bool? v) => lastDecodeEvenPeriod = v;
        internal void TestSetAdvSnapshotCounts(int tx1, int tx2)
        {
            _tx1SnapshotRows  = new System.Collections.Generic.List<string>();
            _tx1SnapshotCalls = new System.Collections.Generic.List<string>();
            _tx2SnapshotRows  = new System.Collections.Generic.List<string>();
            _tx2SnapshotCalls = new System.Collections.Generic.List<string>();
            for (int i = 0; i < tx1; i++) _tx1SnapshotRows.Add($"row{i}");
            for (int i = 0; i < tx2; i++) _tx2SnapshotRows.Add($"row{i}");
        }

        // Test-only (2026-09-18, stale-TX-list-at-Tx-end fix): read-only views of the retained
        // TX1/TX2 (even/odd) advanced-list snapshots ShowAdvancedQueue maintains, so a test can
        // assert directly on which calls are actually retained on each side without needing a
        // real QueueView control.
        internal List<string> TestTx1SnapshotCalls => _tx1SnapshotCalls;
        internal List<string> TestTx2SnapshotCalls => _tx2SnapshotCalls;

        // Test-only: runaway-Tx backstop counter (private). DirectRunawayRr73HaltsEngineTests
        // asserts the first orphaned over is tolerated and the second one trips the halt.
        internal int TestOrphanTxOvers => _directOrphanTxOvers;
        internal string TestFinishingCall => _finishingCall;
        internal void TestSetFinishingTx(string call, bool tx) { _finishingCall = call; transmitting = tx; }
        // Problem 1 / KB2SLO fix hooks: the recorded in-flight-slot exemption (null once
        // consumed) and whether _finishingCall was set on the current poll tick.
        internal ulong? TestDirectOrphanExemptSlot => _directOrphanExemptSlot;
        internal bool TestFinishingCallSetThisPoll => _finishingCallSetThisPoll;

        // Test-only (2.0.64 Smart QSO Start transmit-safety): drive the exact operator-Enter
        // capture seam and observe the deferred-auto-start / Station-Watch state, without the
        // dialogTimer2 WinForms round trip.
        internal bool TestTryCaptureSmartStart(string call, EnqueueDecodeMessage dmsg) => TryCaptureSmartStart(call, dmsg);
        internal bool TestTryQueueCqPick(string call, EnqueueDecodeMessage dmsg) => TryQueueCqPick(call, dmsg);
        internal string TestServiceHeldCqCallers() => ServiceHeldCqCallers();
        internal bool TestCqCallerHeld(string call)
        {
            foreach (var m in _cqCallersHeld.Keys)
                if (string.Equals(m.TargetCall, call, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        internal void TestStartStationWatch(string call) => StartOrReplaceStationWatch(call);
        internal void TestWorkWatchedStationNow() => WorkWatchedStationNow();
        internal void TestCancelStationWatchPendingStart() => CancelStationWatchPendingStart();
        internal string TestSmartStartTarget => _smartStart.TargetCall;
        internal string TestStationWatchTargetCall => _stationWatch.TargetCall;
        internal bool TestSmartStartHasLiveEvidence => _smartStart.HasLiveTargetEvidence;
        internal bool TestSmartStartBusyWithOther => _smartStart.BusyWithOther;
        internal bool TestSmartStartAwaitingEngagement => _smartStart.AwaitingEngagement;
        internal int TestSmartStartTransmittedCallCount => _smartStart.TransmittedCallCount;
        // Consecutive target-not-heard limit test hook (2026-09-22).
        internal int TestSmartStartTargetNotHeardStreak => _smartStart.TargetNotHeardStreak;
        internal bool TestAutoStartPending => _pendingAutoStart != null;
        // Accumulated silence-progression state -- a redundant re-capture of an already-armed
        // target must not reset these (TJ1GD live-radio finding, 2026-09-08).
        internal int TestSmartStartSilenceCount => _smartStart.SilenceCount;
        internal bool? TestSmartStartTargetEvenParity => _smartStart.TargetEvenParity;
        // Test-only (2026-09-13, operator-adjustable time limit): exercises the exact same
        // check-and-teardown FeedTargetMonitorsPeriodComplete performs every real receive period,
        // but with an explicit `nowUtc` instead of DateTime.UtcNow -- the wall-clock backstop can
        // then be proven deterministically (a synthetic "10 minutes later") without a real sleep.
        // Returns true iff the limit had been reached and the teardown ran.
        internal bool TestCheckSmartStartTimeLimit(DateTime nowUtc)
        {
            if (!_smartStart.IsActive) return false;
            if (!_smartStart.ExceedsTimeLimit(nowUtc, ctrl.smartStartTimeLimitMinutes)) return false;
            SmartStartTimeLimitReached();
            return true;
        }
        // Post-ship 2.0.70: drive the reply-dispatch seam directly (advanced-layout txFirst sync
        // lives at the top of ReplyTo(EnqueueDecodeMessage) now, covering Smart Start / Work Now).
        internal void TestReplyTo(EnqueueDecodeMessage dmsg) => ReplyTo(dmsg);
        // Test-only: calls RequestLog directly, bypassing LogQso's own "must be a parseable
        // Report/RogerReport" gate -- both real callers (LogQso and the "late log" path) enforce
        // that gate BEFORE ever reaching RequestLog, so a missing/unparseable received report can
        // never actually reach it through production code. This is the one seam that can still
        // exercise RequestLog's own "never invent a value" contract directly.
        internal void TestRequestLog(string call, EnqueueDecodeMessage reptMsg, EnqueueDecodeMessage recdMsg)
            => RequestLog(call, reptMsg, recdMsg);
        // POTA (KC1QXL/WA9TT, 2026-12-30): picking a station, hearing its CQ POTA, the park logged
        // with its newest contact, and whether it would be left out of the list at `park` now.
        internal void TestPotaPicked(string call, DateTime utc) => _potaOnAir.Picked(call, CurrentBandStr, utc);
        internal void TestHeardCqPota(string call, DateTime utc) => _potaOnAir.HeardCqPota(call, CurrentBandStr, utc);
        internal string TestLoggedPark(string call) => _sessionLogged.FindLast(e => e.Call == call)?.Park;
        internal bool TestPotaAlreadyLogged(string call, string park) => _potaLog.AlreadyLogged(call, CurrentBandStr, mode, park);
        // Presentation-only "<sent>, <rcvd>" report pair the auto-logged list shows on the call's
        // row; null when nothing captured. Proves it is populated at log time and cleared with logList.
        internal string TestLoggedReport(string call) => _loggedReports.TryGetValue(call, out var r) ? $"{r.Sent}, {r.Received}" : null;
        // The same pair, as its own structured (Sent, Received) values -- so a test can assert
        // each side independently instead of parsing the combined display string above.
        internal string TestLoggedReportSent(string call) => _loggedReports.TryGetValue(call, out var r) ? r.Sent : null;
        internal string TestLoggedReportReceived(string call) => _loggedReports.TryGetValue(call, out var r) ? r.Received : null;
        // {SentReport}/{ReceivedReport} exactly as the QsoCompleted routine clause would see them
        // for the QSO most recently logged this render cycle (null once ShowStatus has consumed
        // and cleared loggedCall).
        internal string TestLoggedSentReportToken => loggedSentReport;
        internal string TestLoggedReceivedReportToken => loggedReceivedReport;
        // A routine clause's own formatted text from the MOST RECENT ShowStatus render --
        // exactly what RoutineClause(type, ...) returned, independent of how ShowStatus wove it
        // into the larger composed status line. null if that type's row didn't render this tick
        // (disabled, or never reached -- e.g. QsoCompleted with no logged call this render).
        internal string TestClauseText(NotificationEventType t) => _clauseTextsThisRender.TryGetValue(t, out var s) ? s : null;
        // Test-only: stand in for ReplyTo's success callback committing the handoff, so a test
        // can exercise the awaiting-engagement / yield / resume logic without the async REPLY
        // round trip (the real dispatch + REPLY is covered by SmartStartStaleEvidenceTransmitSafetyTests).
        internal void TestSmartStartEnterAwaitingEngagement() => _smartStart.EnterAwaitingEngagement();
        // Smart Mode's list turn (2026-10-05): one completed call over, then the two steps the
        // transmit-ended edge and the next receive period run.
        internal void TestSmartStartNoteCallOver() => _smartStart.NoteCallingOverTransmitted(0);
        internal void TestSmartTurnSwitchAtPeriodEnd(bool weTransmittedThisSlot) => SmartTurnSwitchAtPeriodEnd(weTransmittedThisSlot);
        internal void TestClearPendingAutoStart() => ClearPendingAutoStart();
        internal bool TestSmartListReady(string call) => _smartMore.Exists(m => m.TargetCall == call && m.ReadyToStart);
        // Test-only: feed one decode straight into the Station Watch / Smart Start monitors
        // (and the awaiting-engagement handling), without going through ProcessDecodeMsg's full
        // QSO classification -- lets a test drive a "target working someone else" decode while
        // callInProg is set for the yield check, which the ProcessDecodeMsg path is not built to
        // take from a synthetic half-initialised QSO state.
        internal void TestFeedTargetMonitorsDecode(EnqueueDecodeMessage d, bool evenSlot) => FeedTargetMonitors(d, evenSlot);

        // Test-only: `mode` is private and DirectApplyStatus only ever sets it to "FT8" (its
        // own lazy first-run fallback -- see that method's own comment on why Direct mode has
        // no server-side tier read-back to set it any other way). Real FT4 operation only ever
        // changes it via SetOperatingMode/DirectSetTier, both of which need a live engine
        // process this test harness deliberately never starts. This lets the clock-sync
        // notification's own FT4 test exercise a real "FT4" Mode token without one.
        internal void TestSetMode(string m) => mode = m;

        // Test-only: otherPartyForCallInProg / otherPartyStage are private and only ever set by
        // ProcessDecodeMsg ingesting a real "callInProg working someone else" decode. Status-
        // composition regression coverage (the duplicate-active-callsign fix, WsjtxClient.
        // Display.cs) needs to drive that captured state directly for a table of cases without
        // reconstructing the whole selection/reply pipeline for each row. forCall == null leaves
        // only the stage payload (a bare short reply / RRR); stage == null leaves only the name.
        internal void TestSetOtherParty(string forCall, string stage)
        {
            otherPartyForCallInProg = string.IsNullOrEmpty(forCall) ? null : forCall;
            otherPartyStage = string.IsNullOrEmpty(stage) ? null : stage;
            // Composition tests want the fragment rendered -- stamp it fresh so ShowStatus's
            // recency gate (5N0YEN live audit) does not hide it. TestSetOtherPartyStale() covers
            // the aged-out case.
            otherPartyForCallInProgUtc = (otherPartyForCallInProg != null || otherPartyStage != null)
                ? DateTime.UtcNow : default;
        }

        // Test-only: drive the aged-out "callInProg to <peer>" state -- set the fields but stamp
        // them older than ShowStatus's recency window so the fragment must NOT render.
        internal void TestSetOtherPartyStale(string forCall, string stage)
        {
            otherPartyForCallInProg = string.IsNullOrEmpty(forCall) ? null : forCall;
            otherPartyStage = string.IsNullOrEmpty(stage) ? null : stage;
            otherPartyForCallInProgUtc = DateTime.UtcNow.AddSeconds(-120);
        }

        // Test-only: newSelection is private, set true only by the real select-a-call paths
        // (double-click / Alt+N / queue Enter). The status-composition regression table needs
        // the " selected" marker present for one row to prove the duplicate-call fix folds it
        // into the other-party text rather than losing it. Consumed/reset by ShowStatus().
        internal void TestSetNewSelection(bool v) => newSelection = v;

        // Test-only: mirrors the timeOffsets/timeOffset/_rawDecodeHistory clearing
        // SetOperatingMode's own successful tier-switch branch performs, for the same reason
        // TestSetMode exists (no live engine host in this test harness, so DirectSetTier can
        // never actually confirm a switch -- see the failure-handling fix in
        // WsjtxClient.Protocol.cs's SetOperatingMode, 2026-08-19). Lets a mode-switch clock-sync
        // test drive the post-switch STATE directly (TestSetMode + this) without needing
        // SetOperatingMode's own wire round-trip to succeed.
        // Test-only: the moment the engine connection began (ConnectDirectEngine stamps now).
        internal void TestSetDirectAudioStartUtc(DateTime utc) => _directAudioStartUtc = utc;

        internal void TestClearTimeOffsetState()
        {
            timeOffsets.Clear();
            timeOffset = 0;
            _recentDt.Clear();
            _rawDecodeHistory.Clear();
        }

        // Test-only hooks for the UDP-to-Direct Tx-hold safety-net/connection-loss parity pass,
        // 2026-08-12 -- same InternalsVisibleTo pattern as the hooks above. autoFreqPauseMode/
        // consecTxCount/_directConnected/_directConsecutivePollFailures are all private; these
        // let JimmyTests observe/drive them without exposing them as production API surface.
        internal bool TestAutoFreqPauseDisabled => autoFreqPauseMode == autoFreqPauseModes.DISABLED;
        internal int TestConsecTxCount => consecTxCount;
        internal void TestSetDirectConnected(bool connected) => _directConnected = connected;
        internal void TestDirectHandlePollFailure() => DirectHandlePollFailure();
        internal void TestDirectPollSucceeded() => DirectPollSucceeded();
        internal int TestDirectConsecutivePollFailures => _directConsecutivePollFailures;
        // Finding 2, 2026-08-28: the call whose local logbook write failed and is awaiting a
        // retry (null = none). DirectLogRetryAndEarlyRrrTests asserts it is set after a failed
        // write, cleared after the retry succeeds, and that callInProg is held meanwhile.
        internal string TestLiveLogWriteFailedCall => _liveLogWriteFailedCall;
        // Audit finding, 2026-08-30: DirectFailedWriteRetryIsBoundedTests asserts the failed-
        // write callInProg hold gives up after this many polls instead of holding forever.
        internal int TestMaxDirectWriteFailRetries => MaxDirectWriteFailRetries;
        internal static int TestMaxDirectRr73LogRetries => MaxDirectRr73LogRetries;
        internal int TestDirectWriteFailRetries => _directWriteFailRetries;

        // "Remember F11/F12 audio level per band" regression coverage: bandIdx is private,
        // updated only inside DirectApplyStatus (the real production poll pipeline, exercised
        // here via TestApplyDirectSnapshot -- same hook every test above already uses).
        // RestoreTxLevelForBand's own DirectSendCommand call is a real, un-mockable TCP attempt
        // (fails fast, bounded 1s, in a test environment with no engine listening -- same
        // tolerance AudioTuningHotkeyTests already documents for DirectSetTuning/SNAPSHOT), so
        // it isn't directly observable here; this accessor instead lets a test prove the
        // DETECTION half that gates it -- does switching bands and returning correctly identify
        // the same band index again -- end to end through the real pipeline, not a hand-rolled
        // stand-in for it. (newBand itself is deliberately not exposed: DirectApplyStatus
        // consumes and resets it via ShowStatus() within the same call TestApplyDirectSnapshot
        // makes, so reading it afterward would race that reset rather than test anything real.)
        internal int? TestBandIdx => bandIdx;
        // internal (not private): JimmyTests proves the 2026-08-17 _pendingBandIdx fix directly
        // -- a real confirmed snapshot for a DIFFERENT band than the one just optimistically
        // requested must clear this back to null, not leave it stuck on the stale guess.
        internal int? TestPendingBandIdx => _pendingBandIdx;
        // internal (not private): JimmyTests proves the 2026-08-19 txEnabled-reconciliation fix
        // directly -- a real snapshot reporting the engine's own txEnabled must update Jimmy's
        // local belief, not leave it stuck on whatever EnableTx()/DisableTx() last wrote.
        internal bool TestTxEnabled => txEnabled;
        internal string TestCallInProg => callInProg;
        // internal (not private): T14 regression coverage sets txEnabled directly, isolating
        // DiscardCall()'s own two-clock-divergence logic without needing a full synthetic
        // snapshot round trip through DirectApplyStatus.
        internal void TestSetTxEnabled(bool v) => txEnabled = v;
        // internal (not private): T16 regression coverage (CompletedQsoRemovesStaleQueueStateTests)
        // proves curCmd/replyCmd/replyDecode are actually cleared once CompleteQso-equivalent
        // cleanup runs for the just-finished call, not merely that callInProg was cleared.
        internal string TestCurCmd => curCmd;
        // internal (not private): T19 regression coverage proves curTxMsg is actually flushed on
        // a confirmed band change, not merely left to be silently overwritten by the next status.
        internal string TestCurTxMsg => curTxMsg;
        internal string TestReplyCmd => replyCmd;
        internal EnqueueDecodeMessage TestReplyDecode => replyDecode;
        // internal (not private): T19 regression coverage (ConfirmedBandChangeFlushesStale
        // TxStateTests) needs to seed old-band curCmd/replyCmd/replyDecode directly to prove the
        // confirmed-band-change flush clears them, without needing a full real-Reply round trip.
        // Phase C (2026-09-14): also caches _curCmdSemantic, the same way every real curCmd
        // assignment site now does -- test mode is explicitly exempt from the no-fallback
        // contract (Phase A), so computing it here via ForText (the engine's reading) is the correct
        // simulation of "whatever real assignment site would have cached at this exact
        // moment," not a production reliance on the old parser.
        internal void TestSetCurCmd(string v) { curCmd = v; _curCmdSemantic = v == null ? null : SemanticDecode.ForText(v, myCall); }
        // internal (not private): Rx/Tx frequency-control tests seed the analyzed best-free
        // offsets directly (a real slot analysis needs a live decode stream) so ReplyTo's
        // BestFree branch has a non-zero offset to send.
        internal void TestSetBestOffsets(int odd, int even)
        {
            oddOffset = odd; evenOffset = even;
            cachedOddOffset = odd; cachedEvenOffset = even;
        }
        internal uint TestRxOffset => rxOffset;
        internal uint TestTxOffset => txOffset;
        internal bool TestManualFreqThisQso => _manualFreqThisQso;
        // internal (not private): audit finding 3, 2026-08-27 -- nudge-accumulation regression
        // coverage checks the last requested (not yet confirmed) offset a burst chained from, and
        // that it clears back to null once every request in the burst has settled.
        internal int? TestPendingTxOffsetHz => _pendingTxOffsetHz;
        internal int? TestPendingRxOffsetHz => _pendingRxOffsetHz;
        internal int TestTxOffsetRequestsInFlight => _txOffsetRequestsInFlight;
        internal int TestRxOffsetRequestsInFlight => _rxOffsetRequestsInFlight;
        internal void TestSetManualFreqThisQso(bool v) => _manualFreqThisQso = v;
        internal void TestSetReplyCmd(string v) => replyCmd = v;
        internal void TestSetReplyDecode(EnqueueDecodeMessage v) => replyDecode = v;
        // Puts ShowStatus into the "just decided to reply to callInProg" render (the QSO-start
        // clause branch) -- for the QsoStarted enabled/edited/disabled end-to-end test.
        internal void TestSetReplyingToCall(string call) { callInProg = call; replyFromInProg = true; }
        // Drives the REAL SetCallInProg transition (not a raw field assignment) -- for
        // QsoStartedAnnouncesOnceThenSuppressesTests, which needs the genuine
        // "_qsoStartedAnnouncedForCall resets only when callInProg actually changes" behavior,
        // not just the field's current value.
        internal void TestSetCallInProg(string call) => SetCallInProg(call);
        // internal (not private): T14 regression coverage (DiscardCallTwoClockDivergenceTests)
        // proves the discard tracker stays ARMED (not disarmed) while txEnabled is still true.
        internal string TestDiscardCall => discardCall;
        internal int TestDiscardCallCycleCount => discardCallCycleCount;
        internal void TestStartDiscardCall(string call) => StartDiscardCall(call);
        internal void TestTriggerDiscardCall() => DiscardCall();
        // internal (not private): "Optimize throughput" scope regression coverage
        // (OptimizeReducesOnlyUntilReportExchangedTests) reads the computed retry budget
        // after UpdateMaxTxRepeat() to prove the queue-depth trim stops applying once the
        // DX has answered with a report.
        internal int TestMaxTxRepeat => maxTxRepeat;
        internal void TestSetManualCallInProg(bool v) => _manualCallInProg = v;
        // internal (not private): lets a test call ConnectDirectEngine (for its myCall/myGrid/
        // opMode/_directConnected side effects) without the 1s SNAPSHOT poll timer it also
        // starts racing a short, timing-sensitive test's own stub-engine-host expectations.
        internal void TestStopPollTimer() => _directPollTimer?.Stop();

        // ── Item 5 (test-infra stabilisation, 2026-09-02) ──────────────────────────────────────
        // Point this client's Direct transport at a caller-chosen loopback port. Production never
        // calls this (see _directControlPort's own comment) -- a Direct network test uses it to
        // bind to its OWN StubEngineHost's OS-assigned ephemeral port, so no two tests ever share
        // a control port and delayed work from one can never reach another's fixture.
        internal void TestSetDirectControlPort(int port) => _directControlPort = port;
        internal int TestDirectControlPort => _directControlPort;

        // Bounded, test-only teardown of just the Direct transport -- NOT production Closing()
        // (which also HALTs, logs, closes the DB and tears down the app). Returns only once the
        // Direct transport is genuinely quiescent: the poll timer is stopped, the write queue is
        // permanently closed and drained, any in-flight command socket is aborted, the ordered
        // worker Task has actually exited its loop, and the most recent poll's background I/O has
        // settled (or a bounded wait elapsed). A test calls this in its finally BEFORE disposing
        // its StubEngineHost, so a late worker/poll can't connect into a half-torn-down fixture.
        internal async System.Threading.Tasks.Task TestQuiesceDirectTransportAsync(int timeoutMs = 4000)
        {
            lock (TestLiveDirectClients) TestLiveDirectClients.Remove(this);
            _directPollTimer?.Stop();
            _directConnected = false;                 // any late poll continuation self-cancels
            _directConnectionEpoch++;                 // ...belt-and-braces via the epoch guard too
            _directTransportQuiesced = true;
            lock (_directQueueLock)
            {
                _directQueueShutdown = true;
                PurgeAllDirectQueues_NoLock();
            }
            AbortInFlightDirectCommand();
            try { _directQueueSignal.Release(); } catch { /* worker may never have started */ }

            var worker = _directCommandWorkerTask;
            if (worker != null)
                await System.Threading.Tasks.Task.WhenAny(
                    worker, System.Threading.Tasks.Task.Delay(timeoutMs)).ConfigureAwait(false);

            var poll = _directLastPollTask;
            if (poll != null)
                await System.Threading.Tasks.Task.WhenAny(
                    poll, System.Threading.Tasks.Task.Delay(timeoutMs)).ConfigureAwait(false);
        }

        // Synchronous convenience for the sync JimmyTests methods -- blocks (bounded) on the
        // async teardown above. Safe on a WsjtxClient that never connected Direct at all.
        internal void TestQuiesceDirectTransport(int timeoutMs = 4000)
        {
            try { TestQuiesceDirectTransportAsync(timeoutMs).GetAwaiter().GetResult(); }
            catch { /* best-effort teardown -- never fail a test on cleanup */ }
        }
        // internal (not private): EngineHost ownership / session identity regression coverage
        // (SessionTokenAuthenticationTests) drives a real SNAPSHOT round trip against a stub
        // engine host -- TestStopPollTimer above is used to stop the automatic 1s timer racing
        // the test's own explicit calls, and this fires exactly one tick on demand instead, the
        // same production DirectPollTick() the real timer calls, so the test proves the actual
        // authentication/NegoState-promotion logic rather than a hand-rolled stand-in for it.
        internal void TestTriggerDirectPollTick() => DirectPollTick();
        internal System.Threading.Tasks.Task TestLastPollTask => _directLastPollTask;
        internal bool TestDirectAuthenticated => _directAuthenticated;
        // internal (not private): CAT mode command/readback correlation regression coverage
        // (RigModeMismatchGraceWindowAndReconciliationTests) seeds/backdates these directly so it
        // can exercise DirectApplyStatus's own real grace-window/reconcile logic against a chosen
        // elapsed time without an actual multi-second sleep -- _lastCommandedSideband itself is
        // already internal and needs no accessor.
        internal void TestSetLastCommandedSidebandChangedUtc(DateTime utc) => _lastCommandedSidebandChangedUtc = utc;
        internal int TestSidebandMismatchStreak => _sidebandMismatchStreak;
        internal static int TestSidebandReconcileAfter => SidebandReconcileAfterConsecutiveMismatches;

        // CAT-health notification coverage (2.0.58): drive the exact edge logic
        // DirectApplyStatus runs, without a full synthetic snapshot.
        internal void TestApplyCatHealth(bool? catOk, string catDetail) => ApplyCatHealthNotification(catOk, catDetail);
        internal bool TestAuthorizedToArmTx(string what) => DirectAuthorizedToArmTx(what);
        // Mirrors ConnectDirectEngine's own `_lastCatOk = null;` reset line -- and, like it,
        // deliberately leaves _catOutageObservedThisSession alone, which is the whole point of
        // the recovery-across-reconnect regression test.
        internal void TestResetCatHealthLikeDirectReconnect() => _lastCatOk = null;
        internal bool? TestLastCatOk => _lastCatOk;
        internal bool TestCatOutageObservedThisSession => _catOutageObservedThisSession;
    }

    // JSON shapes matching AppSnapshot/RadioStatus/DecodeRow's own camelCase serde output
    // (tempo-app/src/dto.rs) -- only the fields WsjtxClient.Direct.cs actually reads, not a full
    // mirror of AppSnapshot (which carries a great deal Jimmy doesn't use: QSO/Field Day/chat-CQ/
    // upload-toast state and more, all Nexus-UI-specific).
    internal class DirectSnapshot
    {
        public string Mycall { get; set; }
        public string Mygrid { get; set; }
        // EngineHost: the mode Nexus wants the radio in now ("" when it sets none), 2026-12-29.
        public string RigModeWanted { get; set; }
        public DirectRadioStatus Radio { get; set; }
        public List<DirectDecodeRow> RecentDecodes { get; set; }
        // Added 2026-08-10: without this, Direct mode had no way to know what it was actually
        // transmitting (the "sending -05"/"sending RR73" status text) or to detect a QSO
        // completing at all -- both are UDP-path-only today (WsjtxClient.Protocol.cs's
        // ProcessTxStart/ProcessTxEnd, driven by real WSJT-X status messages Direct mode never
        // receives). Null while the engine reports no active QSO (listening, or between QSOs).
        public DirectQsoStatus Qso { get; set; }
        // EngineHost ownership / session identity, 2026-08-23: injected at the JSON level by
        // main.rs's own SNAPSHOT handler AFTER AppSnapshot is serialized (never part of the
        // pinned Nexus struct itself -- see that handler's own comment). SessionToken is the
        // per-launch nonce DirectPollTick compares against _directExpectedSessionToken before
        // trusting this snapshot at all; Pid is informational/diagnostic only (logged on a
        // mismatch), never itself part of the match.
        public string SessionToken { get; set; }
        public int Pid { get; set; }

        // ── Nexus modernization Stage 4 (additive, 2026-09-08): EngineHost injects
        //    `decodeSemantics` next to sessionToken/pid -- one entry per RecentDecodes entry,
        //    SAME order -- carrying the typed FT8/FT4 facts DecodeRow does not expose, derived
        //    in EngineHost from Nexus's own public message parser (see
        //    EngineHost/src/decode_semantics.rs). Null / short in an older EngineHost's JSON.
        //    NOTHING reads this yet -- Stage 5 shadow-compares each entry against the
        //    WsjtxMessage parse of the same decode; consumers migrate only after proven equal.
        //    See C:\chat gpt\nexus plan.txt Section 7 (Stage 4). ──
        public List<DirectDecodeSemantics> DecodeSemantics { get; set; }

        // Nexus modernization Stage 10 (additive, 2026-09-08): EngineHost's decode_semantics
        // envelope for the QSO's own `qso.txNow` text -- so Jimmy's completion / TX-tracking
        // path reads a typed kind instead of re-parsing curTxMsg with WsjtxMessage. Same
        // Msg::parse; no Nexus patch. Null when listening / no active QSO / older EngineHost.
        public DirectDecodeSemantics QsoTxSemantics { get; set; }

        // 2026-09-26: the engine's ACTUAL special-operation state, "none" | "hound" (EngineHost
        // SNAPSHOT injection -- see its set_special_op). Null from an older EngineHost.
        public string SpecialOp { get; set; }

        // Nexus 1.24 (2026-11-12): Nexus turned transmit off because the radio stopped answering
        // CAT, and holds it off (CAT back or not) until transmit is turned on again. EngineHost
        // SNAPSHOT injection (main.rs cat_tx_off); false from an older EngineHost.
        public bool CatTxOff { get; set; }

        // Nexus 1.25: the JTDX preset stepped down for a slow computer; null when it has not.
        public DirectFt8StepDown Ft8StepDown { get; set; }

        // Nexus 1.26 (AppSnapshot.decode_load): what the current mode's full decode costs this
        // computer, for the Decode tab's status line. Null until a pass has been measured.
        public DirectDecodeLoad DecodeLoad { get; set; }

        // 2026-12-06: Open Spotting Network scores Jimmy may show, on the engine's band only
        // (EngineHost osn_host.rs). Empty unless Show scores is on; null from an older EngineHost.
        public List<DirectOsnScore> OsnScores { get; set; }

        // 2026-09-26: Nexus's own base call (message::base_call) of qso.dxcall -- "VA3LG/W2" ->
        // "VA3LG". EngineHost SNAPSHOT injection; null with no active QSO / older EngineHost.
        public string QsoDxcallBase { get; set; }

        // Nexus modernization Stage 7c (additive, 2026-09-14, timing audit): mirrors
        // tempo_app::dto::AppSnapshot.link (LinkState) -- the engine's own already-computed,
        // tier-generic T/R period length and active tier name. See DirectLinkState's own comment
        // for exactly how/whether this is consumed. Null in an older EngineHost's snapshot.
        public DirectLinkState Link { get; set; }
    }

    // Nexus modernization Stage 7c (additive, 2026-09-14): tempo_app::dto::LinkState's tier/
    // period_secs, both already generic across every tier Nexus supports (Engine::
    // active_slot_secs() -> ModeKind::slot_secs(), never a hardcoded 15.0/7.5 on the engine side --
    // see EngineHost timing-capability audit). PeriodSecs is the SAME value RadioStatus's own
    // tr_period_secs carries (both fields are populated from the identical engine call); either
    // would do, this one is used because it sits with Tier under one wire object.
    //
    // Consumption in THIS phase is intentionally narrow: PeriodSecs feeds DirectApplyStatus's
    // synthetic StatusMessage.TRPeriod, making UpdateTrPeriod's own pre-existing "prefer the
    // reported value over the FT8/FT4 mode-guess fallback" branch engine-authoritative for real,
    // for FT8 and FT4 alike, instead of that branch being permanently unreachable the way it was
    // when Direct mode always synthesized TRPeriod = null. Tier is parsed here but NOT yet acted
    // on anywhere -- Jimmy's own `mode` field tracking, the Alt+M toggle, and the SET_TIER wire
    // command are all unchanged in this phase; enabling anything beyond FT8/FT4 is explicitly out
    // of scope. PeriodSecs <= 0 (or a null Link) must be treated as "not yet known" and fall back
    // to DefaultTrPeriodMs(mode), the same FT8/FT4-only safe default UpdateTrPeriod already used
    // before this change existed.
    internal class DirectLinkState
    {
        public string Tier { get; set; }
        public double PeriodSecs { get; set; }
    }

    // Nexus modernization Stage 4: the C# shape of EngineHost's per-decode semantic envelope
    // (EngineHost/src/decode_semantics.rs::DecodeSemantics, #[serde(rename_all = "camelCase")]).
    // Enum-valued fields are carried as their camelCase string tokens for now -- Stage 5's
    // shadow comparison maps them; nothing depends on them being C# enums yet.
    internal class DirectDecodeSemantics
    {
        // Envelope schema version (EngineHost decode_semantics::SCHEMA_VERSION). A future
        // breaking change bumps this so a mismatched Jimmy can decline to shadow-compare.
        public int SchemaVersion { get; set; }
        // The engine text this entry was parsed from (DecodeRow.message as-carried).
        public string RawMessage { get; set; }
        // "cq" | "directedCq" | "reply" | "report" | "rReport" | "rrr" | "rr73" |
        // "sevenThree" | "fieldDay" | "other".
        public string Kind { get; set; }
        // Sender ("de"), per Nexus's parser. Null when not identifiable (free text).
        public string From { get; set; }
        // Recipient ("to"), per Nexus's parser. Null for a CQ / free text.
        public string To { get; set; }
        // Directed-CQ token ("DX" / "NA" / "POTA" / "TEST" / "040" ...). Non-null only for
        // Kind == "directedCq".
        public string CqDirection { get; set; }
        // The grid the decode carried (CQ / reply), else null.
        public string Grid { get; set; }
        // Numeric report for Kind report / rReport; null otherwise (Rust Option<i32>).
        public int? ReportDb { get; set; }
        // True if Nexus's parser read this as addressed to my callsign.
        public bool AddressedToMe { get; set; }
        // "rrr" | "rr73" | "sevenThree" for a signoff; null otherwise. (Mirrors Kind but is
        // the one field a signoff-subtype consumer reads.)
        public string Signoff { get; set; }
        // "standard" | "compound" | "nonstandard" | "unknown" -- the SENDER's call form.
        public string CallForm { get; set; }
        // "none" | "partner" | "partnerWorkingOther" | "addressedToUsBystander" -- this
        // decode's relationship to the active QSO (QsoStatus.dxcall).
        public string QsoRelation { get; set; }
        // 2026-09-26: (part of) a multi-answer transmission -- a 0.1 frame "K1ABC RR73; W9XYZ
        // <FOX> -08" (WSJT-X Fox / MSHV multi-answer) or a half of one the engine already
        // split. See EngineHost decode_semantics.rs `multi_answer`.
        public bool MultiAnswer { get; set; }
        // 2026-09-26: for a 0.1 frame only, one envelope per part (each parsed by Nexus, the
        // RR73 part credited to the frame's own hashed sender). Null/empty otherwise. Replaces
        // Jimmy's own text split of these frames.
        public List<DirectDecodeSemantics> Parts { get; set; }
        // 2026-11-02: the sender's CQ WPX prefix and DARC WAE country prefix ("IT" Sicily), by
        // Nexus's own rules (EngineHost logbook_host::call_award_keys). Null when none.
        public string WpxPrefix { get; set; }
        public string WaeCountry { get; set; }
        // 2026-11-09: the IOTA island group a recent DX cluster spot of the sender named (Nexus's
        // own reading of the comment). Null when none did.
        public string Iota { get; set; }
    }

    // Mirrors the QSO-relevant slice of tempo-app::dto::QsoStatus (Rust) -- only the fields
    // Direct-mode Tx tracking (DirectApplyStatus's own transmitting-transition check) needs.
    internal class DirectQsoStatus
    {
        // Sequencer state, e.g. "callingCq", "awaitReport", "done" -- informational only today;
        // Tx tracking below uses TxNow's own message content (matching the UDP path's own
        // txMsg-content-based logic) rather than this, so it stays in sync with exactly the same
        // WsjtxMessage.IsReport/IsRogerReport/Is73orRR73 parsing the UDP path already uses.
        public string State { get; set; }
        // On-air text of the message queued for/just sent in the current TX slot ("Now sending"),
        // null when listening or the QSO is complete. Same standard WSJT-X wire-format text
        // (e.g. "KB0UZT W1XI -05") the UDP path's own txMsg (StatusMessage.LastTxMsg) carries,
        // so it can be parsed with the exact same WsjtxMessage helpers.
        public string TxNow { get; set; }

        // ── Nexus modernization Stage 3 (additive, 2026-09-08): QSO-status facts Nexus already
        //    puts on every snapshot (tempo-app::dto::QsoStatus) that Jimmy has been discarding
        //    and re-deriving from raw text. Populated by the deserializer whenever present;
        //    absent in an older EngineHost's JSON -> these stay at their defaults (null / false
        //    / 0), which is why the Option<_> ones are nullable. NOTHING reads these yet -- the
        //    shadow-comparison stage (Stage 5) wires them in beside the existing WsjtxMessage
        //    parse, and only proven-equal facts migrate consumers later. See
        //    C:\chat gpt\nexus plan.txt Section 7 Stage 3. ──

        // The DX call the engine's sequencer is working (QsoStatus.dxcall). Null between QSOs.
        public string Dxcall { get; set; }
        // The DX's grid as the engine resolved it -- what the exchange carried, else what was
        // decoded from this station earlier this session (QsoStatus.dxgrid). Null if unknown.
        public string Dxgrid { get; set; }
        // Signal report RECEIVED about our own signal, if any (QsoStatus.rx_report). Nullable:
        // Rust Option<i32>, and "no report yet" must be distinguishable from a real 0.
        public int? RxReport { get; set; }
        // True if this station is calling CQ / running vs answering (QsoStatus.running). NOTE
        // its own doc caveat: it is also set for a directed S&P call and is not cleared after
        // the QSO -- CqRunning below is the real "a CQ run is in progress" flag.
        public bool Running { get; set; }
        // True while a CQ RUN is actually in progress (QsoStatus.cq_running) -- the engine's own
        // cq_running; what the CQ/S&P toggle shows.
        public bool CqRunning { get; set; }
        // True when the current step has been retransmitted to its limit without the partner
        // advancing -- the sequencer is withholding further TX (QsoStatus.stalled).
        public bool Stalled { get; set; }
        // How many times the current message has been transmitted this step, resetting when the
        // partner advances (QsoStatus.tx_count) -- the engine's own "I've called them N times".
        public int TxCount { get; set; }
    }

    // Nexus 1.25 AppSnapshot.ft8StepDown (dto::Ft8StepDown). Presets are lowercase names; To is
    // null when the preset was already Easy.
    internal class DirectFt8StepDown
    {
        public long Seq { get; set; }
        public string Chosen { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        public int DecodeMs { get; set; }
        public int BudgetMs { get; set; }
    }

    // Nexus 1.26 AppSnapshot.decodeLoad (dto::DecodeLoad): measured and shown, never acted on.
    // Tier is "Ft8"/"Ft4"/"Ft2"; Preset is a lowercase preset name, null for the Standard
    // decoder; Headroom is "roomToSpare"/"comfortable"/"tight"/"runningLate", FT8 JTDX only.
    // One EngineHost osnScores entry: a station's base call, the band and its chance (0..1).
    internal class DirectOsnScore
    {
        public string Call { get; set; }
        public string Band { get; set; }
        public double P { get; set; }
    }

    internal class DirectDecodeLoad
    {
        public string Tier { get; set; }
        public string Preset { get; set; }
        public bool SteppedDown { get; set; }
        public int Threads { get; set; }
        public int Cores { get; set; }
        public int MedianMs { get; set; }
        public string Headroom { get; set; }
        public int DroppedCount { get; set; }
        public bool DeepLate { get; set; }   // FT2 on Deep; absent from the snapshot while false

        // One line for the Decode tab and the support report, e.g.
        // "FT8, JTDX Keen, 6 of 16 cores, 0.9 seconds, room to spare."
        internal static string StatusText(DirectDecodeLoad d)
        {
            if (d == null) return "No decodes measured yet.";
            string mode = string.IsNullOrEmpty(d.Tier) ? "" : d.Tier.ToUpperInvariant() + ", ";
            string decoder = string.IsNullOrEmpty(d.Preset)
                ? "Standard decoder"
                : "JTDX " + char.ToUpperInvariant(d.Preset[0]) + d.Preset.Substring(1) + (d.SteppedDown ? " (stepped down)" : "");
            string cores = d.Threads + " of " + d.Cores + (d.Cores == 1 ? " core" : " cores");
            string secs = (d.MedianMs / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " seconds";
            string room;
            switch (d.Headroom)
            {
                case "roomToSpare": room = ", room to spare"; break;
                case "comfortable": room = ", comfortable"; break;
                case "tight": room = ", tight"; break;
                case "runningLate": room = ", running late"; break;
                default: room = ""; break;
            }
            string skipped = d.DroppedCount <= 0 ? ""
                : ", " + d.DroppedCount + (d.DroppedCount == 1 ? " period skipped" : " periods skipped");
            return mode + decoder + ", " + cores + ", " + secs + room + (d.DeepLate ? ", Deep runs late" : "") + skipped + ".";
        }
    }

    internal class DirectRadioStatus
    {
        public double DialMhz { get; set; }
        public bool Transmitting { get; set; }
        public ulong Slot { get; set; }
        // Milliseconds to the next T/R boundary, and the period length (RadioStatus.next_slot_ms,
        // tr_period_secs): where in its period the radio is, for the after-receive speech moment.
        public ulong NextSlotMs { get; set; }
        public double TrPeriodSecs { get; set; }
        // Receive / transmit audio offsets in Hz -- the green / red waterfall markers
        // (tempo-app/src/dto.rs: RadioStatus.rx_offset_hz / tx_offset_hz, both default 1500).
        // Already present in every SNAPSHOT; Jimmy Next reads them for the accessible Rx/Tx
        // frequency controls: the "Announce Rx/Tx frequencies" hotkey, the Rx<->Tx exchange
        // hotkeys, and to notice if the engine's offset has drifted from what Jimmy last
        // commanded. Jimmy itself is the sole authority that MOVES them, via DirectSetTxOffset /
        // DirectSetRxOffset; these fields are the read-back.
        public double RxOffsetHz { get; set; }
        public double TxOffsetHz { get; set; }
        // WSJT-X "Hold Tx Freq" (tempo-app/src/dto.rs: RadioStatus.hold_tx_freq). Jimmy drives
        // every RX/TX move explicitly and always passes REPLY's dxFreqHz as null, so the
        // engine's own value never changes Jimmy's behavior -- carried here only so the
        // announce/diagnostic surfaces can report the engine's actual state.
        public bool HoldTxFreq { get; set; }
        // Null when the engine has no CAT control of the radio at all (Radio.Mode == WsjtxCat) --
        // AppSnapshot's own radio.micGain is nullable for exactly that reason (tempo-app/src/dto.rs).
        // Radio-side (CAT) mic gain -- NOT what F11/F12 uses (see TxLevel below); kept here only
        // because it's still a real, separate engine field (Phone/manual-PTT mic gain).
        public double? MicGain { get; set; }
        // TX audio drive level (0.0-1.0) -- the sound-card/software side of the signal chain
        // (WSJT-X's own "Pwr" slider equivalent), always present with a default (tempo-app/
        // src/dto.rs: "#[serde(default = "default_txlevel")] pub tx_level: f32" -- not an
        // Option like MicGain, since it needs no CAT/radio connection at all to mean something).
        // Added 2026-08-10: F11/F12 (WsjtxClient.BandAudio.cs's AudioLevel()) now reads/writes
        // this instead of MicGain -- confirmed live that MicGain has no effect on FT8/FT4
        // transmit audio (Nexus applies it only for manual Phone/PTT operation).
        public double TxLevel { get; set; }
        // Whether the operator is holding a steady Tune carrier (tempo-app/src/dto.rs:
        // RadioStatus.tuning) -- Andy WM8Q's fork's F11/F12 worked "during tune or transmit"
        // (see AudioLevel's own comment); this lets Jimmy Native match that once ToggleTuningProcess
        // actually starts a tune (SET_TUNING, added 2026-08-10).
        public bool Tuning { get; set; }
        // Nexus's internet time check (tempo-app/src/dto.rs RadioStatus.clock_*), 2026-09-28.
        // ClockOffsetMs: PC clock minus UTC (positive = fast) that Nexus is ALREADY correcting
        // TX and decode timing by; null when the check is off or has no measurement.
        // ClockGrossMs: a measurement over 60 s Nexus refused to correct -- the operator must
        // fix the clock. ClockOwnerNote: who keeps this machine's clock, one line.
        public long? ClockOffsetMs { get; set; }
        public int? ClockAgeSecs { get; set; }
        public int? ClockServers { get; set; }
        public long? ClockGrossMs { get; set; }
        public string ClockOwnerNote { get; set; }
        // RX input audio level (0.0-1.0 RMS, tempo-app/src/dto.rs: RadioStatus.rx_level) -- the
        // real modern equivalent of Andy WM8Q's fork's "Audio in: X dB" (WSJT-X's own m_px),
        // which Alt+Q reported while receiving. Not an S-meter/CAT reading -- purely the
        // soundcard's own incoming signal level, same as the original.
        public float RxLevel { get; set; }
        // CAT S-meter (dB rel S9), tempo-app/src/dto.rs: RadioStatus.smeter_db -- kept here for
        // completeness (a real, separate engine field) but NOT what Alt+Q's receive-time report
        // uses; see RxLevel above for that.
        public int? SmeterDb { get; set; }
        // Hamlib's 0.0-1.0 relative RF-power reading (tempo-app/src/dto.rs: RadioStatus.
        // rf_power) -- the SNAPSHOT-sourced replacement for RigctldClient.PollOnce's own
        // "l RFPOWER" query. Null on a rig/backend that doesn't report it, same "no reading,
        // nothing to act on" contract RigctldClient.RadioStatus.PowerRaw always had.
        public double? RfPower { get; set; }
        // CAT SWR reading (tempo-app/src/dto.rs: RadioStatus.tx_swr) -- drives both Alt+Q's
        // quick report and the "Halt Tx when SWR > threshold" safety check below in
        // DirectApplyStatus, replacing RigctldClient.PollOnce's own "l SWR" query.
        public double? TxSwr { get; set; }
        // CAT ALC reading (tempo-app/src/dto.rs: RadioStatus.tx_alc) -- RigctldClient never
        // polled this (Hamlib's ALC level has no WSJT-X-parity feature depending on it today);
        // carried here only because the engine already reports it in the same SNAPSHOT.
        public double? TxAlc { get; set; }
        // Where the radio's own ALC zone ends on TxAlc's bar (RadioStatus.tx_alc_zone): 0.5 on the
        // FT-991A, FT-710 and FTDX10, which Nexus reads on the full meter; null = the whole bar.
        public double? TxAlcZone { get; set; }
        // ALC as a share of the radio's own zone (2026-12-18), so the tone and the spoken hint mean
        // the same on every radio; TxAlc itself unchanged where there is no zone.
        internal double? AlcInZone => AlcInZoneOf(TxAlc, TxAlcZone);
        internal static double? AlcInZoneOf(double? alc, double? zone) =>
            alc.HasValue && zone.HasValue && zone.Value > 0 && zone.Value < 1 ? alc.Value / zone.Value : alc;
        // Calibrated output watts, where the rig/backend can report them (tempo-app/src/dto.rs:
        // RadioStatus.tx_po_w) -- distinct from RfPower's raw 0.0-1.0 Hamlib fraction. Not polled
        // by RigctldClient at all before this (Hamlib's plain rigctld protocol has no calibrated-
        // watts query); available here only because Nexus's own radio loop computes it.
        public double? TxPoW { get; set; }
        // Rig/CAT connection health (tempo-app/src/dto.rs: RadioStatus.cat_ok) -- null = not
        // applicable (VOX, no CAT configured), true = CAT connected, false = CAT configured but
        // failing. Drives DirectApplyStatus's "Radio CAT link lost"/recovered notification.
        public bool? CatOk { get; set; }
        // Human-readable detail paired with CatOk above (tempo-app/src/dto.rs: RadioStatus.
        // cat_detail), e.g. "rigctld not reachable..." -- used as the failure reason text.
        public string CatDetail { get; set; }
        // The radio transmits by itself: its own tuner button, a microphone or a key (RadioStatus.
        // rig_keyed). Nexus asks about once a second, and reads the transmit meters meanwhile.
        public bool RigKeyed { get; set; }
        // T17 fix, 2026-08-23 (PARTIAL/CONFIRMED -- radio ended up in LSB on 30m FT4, reported
        // 2026-08-21): the rig's own CAT-reported mode readback (tempo-app/src/dto.rs:
        // RadioStatus.rig_mode -- "the rig's actual mode read back over CAT... Display-only --
        // the cockpit flags a mismatch with the commanded mode"). Confirmed by tracing every
        // C#->EngineHost->Nexus request that Jimmy's own SET_FREQUENCY always requested USB
        // (never LSB) for every band, including 30m FT4/FT8 -- the reproduced LSB outcome is
        // therefore downstream of what Jimmy commands (CAT-mode application/readback, rig
        // memory, or Hamlib behavior), not a Jimmy-side logic bug in frequency/sideband
        // selection. Jimmy previously never read this field at all, so a radio that silently
        // stayed in a different mode than requested was never detected or surfaced -- see
        // DirectApplyStatus's own new reconciliation/warning for the fix this enables. Null
        // until the rig has reported a real CAT mode at least once (VOX-only/no-CAT stations,
        // or the first snapshot before a readback has arrived, correctly report nothing here).
        public string RigMode { get; set; }
        // Added 2026-08-19 (release-blocker follow-up): the engine's own authoritative belief
        // about whether it will currently transmit -- tempo-app/src/dto.rs's RadioStatus.
        // tx_enabled. Confirmed live to be the real cause of a stuck-forever callInProg: the
        // engine can disable its own tx_enabled independently (its own retry/QSO-sequencer
        // logic, unrelated to anything Jimmy explicitly commanded -- no HALT_TX was ever sent),
        // but before this field existed, Jimmy's own `txEnabled` (WsjtxClient.cs) was ONLY ever
        // written locally by EnableTx()/DisableTx() at the moment JIMMY commands a change --
        // Direct mode had no way to learn the engine changed its mind on its own. That silent
        // drift (Jimmy still believing txEnabled=true while the engine's real state was already
        // false) is what made DiscardCall()'s own "give up" check -- gated on
        // `(txMode==LISTEN && !txEnabled) || txMode==CALL_CQ` -- log "not in effect" and leave
        // callInProg stuck, and separately made EnableMode() (Alt+E)'s own `!txEnabled` guard
        // refuse to do anything, since Jimmy's stale belief said Tx was already enabled. See
        // DirectApplyStatus's own reconciliation of this field for the fix.
        public bool TxEnabled { get; set; }
        // Nexus 1.17 (tempo-app/src/dto.rs RadioStatus.slot_key_refused / slot_unkey_failed):
        // the radio did not accept the key, or the unkey, of an FT8/FT4 over. The engine has
        // already halted transmit; absent until it happens, cleared when transmit is enabled
        // again. DirectApplyStatus announces each once.
        public DirectSlotRefusal SlotKeyRefused { get; set; }
        public DirectSlotRefusal SlotUnkeyFailed { get; set; }
        // Nexus 1.19 (RadioStatus.slot_over_dropped): an over the radio keyed after its period;
        // nothing was sent and transmit stays on. Absent until it happens.
        public DirectSlotOverDropped SlotOverDropped { get; set; }
        // Whether the operator's licence class permits transmitting on the current frequency
        // (RadioStatus.tx_allowed). True when no class is set, and when an older engine does not
        // send it.
        public bool TxAllowed { get; set; } = true;
        // Why TxAllowed is false when it is not the licence (Nexus 1.27, the same names): the radio
        // has not confirmed VFO B, VFO A, or the split asked for. Absent when false.
        public bool TxVfoBUnconfirmed { get; set; }
        public bool TxVfoAUnconfirmed { get; set; }
        public bool TxSplitUnconfirmed { get; set; }
        // Nexus 1.25 (RadioStatus.audio_error / audio_error_kind): the station's audio-error line,
        // one sentence in Nexus's words, and what it is about ("noReceiveAudio", "soundCard",
        // "ptt", "pttUnconfirmed", ...). Absent while there is none. Said by WsjtxClient.AudioWatch.
        public string AudioError { get; set; }
        public string AudioErrorKind { get; set; }
        // The radio's own settings (RadioStatus, the same names), for the Radio window
        // (2026-12-29). Null: the radio does not report it. RIT, XIT, VFO and split are what Nexus
        // last commanded, except where the radio answers for its VFO.
        public double? AfGain { get; set; }
        public double? RfGain { get; set; }
        public double? Squelch { get; set; }
        public double? NrLevel { get; set; }
        public double? CompLevel { get; set; }
        public double? MonitorGain { get; set; }
        public double? NotchFreqHz { get; set; }
        public bool? Nb { get; set; }
        public bool? Nr { get; set; }
        public bool? Notch { get; set; }          // the automatic notch
        public bool? ManualNotch { get; set; }
        public bool? Comp { get; set; }
        public bool? Vox { get; set; }
        public bool? Monitor { get; set; }
        public int? AttDb { get; set; }
        public int? PreampDb { get; set; }
        public List<int> AttStepsDb { get; set; }
        public List<int> PreampStepsDb { get; set; }
        public string Agc { get; set; }
        public bool? Atu { get; set; }
        public double? FilterWidthHz { get; set; }
        public double? IfShiftHz { get; set; }
        public DirectIfShiftRange IfShiftRange { get; set; }
        public DirectContour Contour { get; set; }
        public double RitHz { get; set; }
        public double XitHz { get; set; }
        public bool XitUnsupported { get; set; }
        public string ActiveVfo { get; set; }
        public double? SplitTxMhz { get; set; }
        public string TxBw { get; set; }
        public List<string> TxBwSteps { get; set; }
        // False: Nexus has no scale for this radio's SWR meter, so TxSwr may not match it.
        public bool SwrScaleVerified { get; set; }
    }

    internal class DirectIfShiftRange
    {
        public double MinHz { get; set; }
        public double MaxHz { get; set; }
        public double StepHz { get; set; }
    }

    internal class DirectContour
    {
        public bool? On { get; set; }
        public double? FreqHz { get; set; }
        public double? LevelDb { get; set; }
        public DirectRadioRange FreqRange { get; set; }
        public DirectRadioRange LevelRange { get; set; }
    }

    internal class DirectRadioRange
    {
        public double Min { get; set; }
        public double Max { get; set; }
        public double Step { get; set; }
    }

    // When (Unix seconds) and what the radio link answered, in its own words.
    internal class DirectSlotRefusal
    {
        public ulong At { get; set; }
        public string Why { get; set; }
        // Nexus 1.19: the sound card's transmit output would not open; Why is its own error.
        public bool TxAudioFailed { get; set; }
    }

    // Nexus 1.19 (tempo-app/src/dto.rs SlotOverDropped).
    internal class DirectSlotOverDropped
    {
        public ulong At { get; set; }
        public string Late { get; set; }   // "1.2 s", as Nexus writes it
        public uint Count { get; set; }    // in a row, this one included
    }

    internal class DirectDecodeRow
    {
        // True for OUR OWN transmitted message (DecodeRow.mine): Nexus adds each recent over to
        // its decode feed so its own UI can show it, WSJT-X style. It was never received --
        // Jimmy skips these rows (laptop report 2026-09-29: "VA7QI KB0UZT EN34" at SNR 0 kept
        // appearing as a heard station every period after the call was cancelled).
        public bool Mine { get; set; }
        // For a Mine row: the Unix second that over went out (DecodeRow.tx_at). A mid-over switch
        // (Nexus 1.20) adds a second row stamped when it switched. Null for received decodes.
        public long? TxAt { get; set; }
        public string From { get; set; }
        public int Snr { get; set; }
        public double DtSec { get; set; }
        public double FreqHz { get; set; }
        public string Message { get; set; }

        // ── Nexus modernization Stage 3 (additive, 2026-09-08): per-decode semantic facts Nexus
        //    already parses and puts on every DecodeRow (tempo-app::dto::DecodeRow) that Jimmy
        //    currently throws away and re-derives with WsjtxMessage. Populated by the
        //    deserializer when present; absent in an older EngineHost's JSON -> defaults
        //    (false / null / 0). NOTHING reads these yet -- Stage 5 runs them beside the
        //    WsjtxMessage parse for shadow comparison; consumers migrate only after proven
        //    equal. Priority set per the audit; more can be added if a later stage needs them
        //    (worked/workedBand/newDxcc/newBand/mine/txAt are also on the wire). See
        //    C:\chat gpt\nexus plan.txt Sections 7 (Stage 3) and 8. ──

        // True if Nexus parsed this decode as a CQ (DecodeRow.is_cq).
        public bool IsCq { get; set; }
        // True if Nexus read this decode as addressed to my callsign (DecodeRow.directed_to_me).
        public bool DirectedToMe { get; set; }
        // True if Nexus classified this as a QSO-ending signoff (RR73 / 73) by the parse's own
        // token-positional Msg::is_signoff -- so a "DM73" grid never counts (DecodeRow.signoff).
        public bool Signoff { get; set; }
        // The Maidenhead grid the decode carried (CQ/grid messages), else null (DecodeRow.grid).
        public string Grid { get; set; }
        // WSJT-X 'a' marker: the decode used a-priori (AP) assistance (DecodeRow.ap).
        public bool Ap { get; set; }
        // WSJT-X '?' marker: low-confidence decode, quality below the stock line (DecodeRow.low_conf).
        public bool LowConf { get; set; }
        // The RF/signal tier this decode is on, as Nexus's Tier enum serializes it ("FT8",
        // "FT4", "TempoFast", ...) (DecodeRow.tier). Null in an older EngineHost's JSON.
        public string Tier { get; set; }
        // IR-HARQ redundancy versions combined to recover this decode: 0 = initial transmission
        // alone; 1/2 = joint-combined that many retransmissions; -1 = not applicable
        // (DecodeRow.rv). Left 0 when absent.
        public int Rv { get; set; }

        // Nexus's worked-before facts (DecodeRow.worked / worked_band / new_dxcc / new_band /
        // country), which decide worked before and new country (NexusWorked). Null when absent.
        public bool? Worked { get; set; }
        public bool? WorkedBand { get; set; }
        public bool? NewDxcc { get; set; }
        public bool? NewBand { get; set; }
        public string Country { get; set; }
    }

    // Wire shape for the REPLY control command -- field names (once camelCase'd by
    // JsonSerializer's default naming, matched case-insensitively on the Rust side) must line
    // up with EngineHost/src/main.rs's own ReplyArgs struct.
    internal class DirectReplyArgs
    {
        public string Dxcall { get; set; }
        public string Dxgrid { get; set; }
        public string ReplyMsg { get; set; }
        public int? ReplySnr { get; set; }
        public float? DxFreqHz { get; set; }
    }

    // Field names (camelCase via DirectJsonOptions) must line up with EngineHost/src/main.rs's
    // own SetFrequencyArgs struct.
    internal class DirectSetFrequencyArgs
    {
        public double Hz { get; set; }
        public string Band { get; set; }
        public string Mode { get; set; }
    }

    // Field names (camelCase via DirectJsonOptions) must line up with pinned Nexus's own
    // WorkingFreq struct (tempo-app/src/settings.rs) -- see BuildWorkingFrequencyEntries' own
    // comment. Public (unlike DirectSetFrequencyArgs above): appears in DirectSetWorkingFrequencies
    // and NativeEngineClient.Launch's own public signatures, so it can't be more restrictive
    // than internal without an accessibility mismatch on those methods.
    public class WorkingFreqArg
    {
        public string Band { get; set; }
        public string Mode { get; set; }
        public double Mhz { get; set; }
    }
}
