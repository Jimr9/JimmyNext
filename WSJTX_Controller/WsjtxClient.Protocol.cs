using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using WsjtxUdpLib.Messages;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // ═══════════════════════════════════════════════════════════════════════════════════
    // UDP TRANSPORT REMOVED, 2026-08-18 (full cleanup pass, following the 2026-08-18
    // UDP-to-Direct test-harness migration that first made it provably unreachable). Jimmy
    // Next's sole transport is Jimmy Next -> Direct (control port) -> EngineHost -> Nexus
    // (WsjtxClient.Direct.cs); Controller.ApplyEngineMode() calls ConnectDirectEngine()
    // unconditionally, in production and in test mode alike. The classic WSJT-X UDP
    // dispatcher that used to live in this file (Update(), the Heartbeat/StatusMessage/
    // Decode/QsoLogged/LoggedAdif handling it drove, CheckMyCall, CheckModeSupported,
    // ProcessTxStart/ProcessTxEnd, the decode-cycle-timing machinery driven by WSJT-X's own
    // "Decoding" status flag, and HeartbeatNotRecd/heartbeatRecdTimer) is deleted outright --
    // every one of those was reachable only via ConnectNativeEngine/UdpLoop, which were
    // themselves deleted the moment JimmyDirectReplay.py replaced JimmyReplay.py as the
    // replay-test harness. `WsjtxProtocolAdapter` (Protocol/WsjtxProtocolAdapter.cs) and the
    // udpClient/udpClient2/ipAddress/multicast socket plumbing it backed are deleted too --
    // see WsjtxClient.cs's own comment at CloseAllUdp's call site and the constructor for the
    // full accounting. `WsjtxUdpLib`'s message DTOs are NOT touched: DecodeMessage/
    // StatusMessage/EnqueueDecodeMessage remain genuinely shared (WsjtxClient.Direct.cs
    // builds and consumes the exact same types from the Direct control port), and
    // WsjtxMessage's static parsing/classification helpers (ToCall/DeCall/IsCQ/Is73orRR73/
    // etc.) are used by every decode ProcessDecodeMsg handles, from either transport.
    // ═══════════════════════════════════════════════════════════════════════════════════
    public partial class WsjtxClient
    {
        // Root-caused live, 2026-08-11: usePskReporter never actually sent anything anywhere
        // before this, in either transport -- it only ever flipped a local bool for the status
        // announcement and the ini. Classic UDP mode has no outbound PSK Reporter command in
        // WSJT-X's own protocol at all, so there's nothing to add there; direct-engine mode DOES
        // have a real engine-side toggle (Engine::set_pskreporter, native spotting independent
        // of WSJT-X's own), which was simply never wired to this checkbox at all until now.
        public bool TogglePskReporter()
        {
            usePskReporter = !usePskReporter;
            newPskReporter = true;
            if (_directConnected) DirectSetPskReporter(usePskReporter);
            ShowStatus();
            return true;
        }

        // Release-audit finding, 2026-08-21 (completes the 2026-08-20 partial fix): guards
        // against a rapid double-press of Alt+M computing `newModeValue != mode` from stale
        // state while an earlier tier-change request is still out (mode only updates once that
        // request's own continuation lands) -- same shape as ToggleTuningProcess's own
        // _tuningRequestInFlight, and the same reasoning: a mode switch is a deliberate,
        // infrequent action, so a second press while one is already in flight is simply ignored
        // (handled, no-op) rather than queued or raced.
        private bool _tierChangeRequestInFlight;

        public bool SetOperatingMode(string newModeValue)
        {
            if (transmitting || txEnabled) HaltTx();
            if (transmitting) Thread.Sleep(250);        //radio must return to original rx freq first

            // Direct-engine mode only: classic UDP/CAT mode has no outbound "change mode"
            // command in WSJT-X's own UDP API at all -- mode has always been observed FROM
            // WSJT-X's own self-reported Status messages (see "mode = smsg.Mode;" above), never
            // commanded BY Jimmy. Halting Tx here has always been the entire point of this
            // method under UDP mode: clear the way for the operator to switch modes themselves
            // in WSJT-X's own UI, which Jimmy then picks up on the next Status message. Direct
            // mode has no separate UI to fall back to, so it needs a real command -- root-caused
            // live, 2026-08-09, from a report that Alt+M did nothing under direct-engine mode.
            if (_directConnected && newModeValue != mode && !_tierChangeRequestInFlight)
            {
                string tier = newModeValue == "FT4" || newModeValue == "FT2" || newModeValue == WsprMode ? newModeValue : "FT8";
                // Found live (Codex release audit, 2026-08-19): `mode` used to be set right after
                // calling DirectSetTier regardless of whether the engine ever confirmed the
                // switch. Only commit Jimmy's own local FT8/FT4 state once the engine has
                // actually accepted it -- otherwise a failed Alt+M (engine unreachable, connection
                // dropped, timed out, or an explicit ERR reply) would leave Jimmy believing it's
                // on the new mode while the engine -- and the real decode/TX cycle on the air --
                // silently stayed on the old one. See DirectSetTier's own comment for the full
                // reasoning; same bug class already fixed once for Tune (DirectSetTuning,
                // 2026-08-10).
                //
                // Release-audit finding, 2026-08-21: DirectSetTier used to be called
                // synchronously here, on the UI thread -- Alt+M could block keyboard/screen-
                // reader/repaint responsiveness for DirectSendCommand's full bounded connect/
                // read wait whenever the engine host is slow, starting, or hung. Now runs on a
                // background Task; only the (already-computed) state update/notification is
                // marshaled back via BeginInvoke, same pattern as RetuneBand/ToggleTuningProcess.
                // Leaving the chat window (Protocols\Chat): the engine leaves the chat section
                // first, then the tier follows, in order on the same command queue.
                MoveDialFirst(newModeValue);
                if (InChat && !ChatModes.IsChat(newModeValue)) ChatLeaveBeforeTierChange();
                _tierChangeRequestInFlight = true;
                // Codex Audit 02 follow-up, 2026-08-21: DirectSetTier now routes through the
                // ordered dispatcher (WsjtxClient.Direct.cs's own class comment) instead of this
                // method opening its own independent Task.Run -- the dispatcher already marshals
                // onComplete onto the UI thread, same as ctrl.BeginInvoke did here before.
                DirectSetTier(tier, (ok, resultingTier, periodSecs) =>
                {
                    _tierChangeRequestInFlight = false;
                    if (!ok)
                    {
                        _dialMovedFirstHz = 0;
                        // Routed through NotificationCenter (2026-08-19, notification-system-
                        // consistency pass) instead of a raw StatusView.ShowMessage -- same
                        // "headline: reason" ErrorWarningEvent shape as the band-change-failure
                        // conversion (WsjtxClient.BandAudio.cs). Error severity forces Important.
                        Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, $"Mode change to {tier} failed", "engine did not confirm"));
                        return;
                    }
                    // Tier-confirmation redesign, 2026-09-15: DirectSetTier's "ok" already means
                    // EngineHost returned a well-formed "OK <TIER> <PERIOD_SECS>" response -- see
                    // that method's own comment for why this is authoritative immediately, no
                    // waiting/polling required (set_tier is synchronous and infallible; confirmed
                    // directly against the pinned Nexus source). The remaining, immediate check is
                    // that the RESULTING tier is the one actually requested -- infallible set_tier
                    // means this should never disagree in practice, but "requires and validates"
                    // means checking it anyway rather than assuming. On a genuine disagreement:
                    // do NOT adopt the engine's unexpected tier, halt+disable TX (mismatched
                    // mode/timing must not keep transmitting), and report clearly.
                    if (!string.Equals(resultingTier, tier, StringComparison.OrdinalIgnoreCase))
                    {
                        HaltAndDisableTx();
                        Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error,
                            $"Tier mismatch: requested {tier}, engine reports {resultingTier}",
                            "Transmit disabled -- the engine did not apply the requested tier. Verify the tier and re-enable transmit manually."));
                        return;
                    }
                    string previousMode = mode;
                    mode = tier;
                    newMode = true;
                    // The resulting period is already known, authoritative, from this SAME
                    // response -- set it directly instead of nulling it out and waiting for the
                    // next SNAPSHOT poll's UpdateTrPeriod fallback to re-derive it.
                    trPeriod = periodSecs.HasValue ? (int?)Math.Round(periodSecs.Value * 1000.0) : null;
                    // Found in the Direct-engine-path review, 2026-08-12: DT samples measured
                    // under one mode's decode correlator aren't directly comparable to the
                    // other mode's -- averaging an FT8 sample together with a fresh FT4 one
                    // at the next boundary would measure something incoherent.
                    // _clockWasAcceptable deliberately NOT reset here (unlike
                    // ConnectDirectEngine's own reset): the operator's actual clock didn't
                    // change just because they switched modes, so the transition gate should
                    // keep its real, current answer rather than being forced to re-announce
                    // "still fine"/"still bad" on every mode toggle.
                    timeOffsets.Clear();
                    timeOffset = 0;
                    _timeOffsetsFromPartialPeriod = false;
                    _recentDt.Clear();
                    _rawDecodeHistory.Clear();
                    if (ctrl.advShowRaw) ShowRawDecodes();
                    // The canonical trio -- a tier switch is a context reset just like a band
                    // change (same teardown, same _contactEpoch bump; before 2026-08-31 this path
                    // bumped neither of the two guards now unified, so a REPLY/CALL_CQ confirmed
                    // after Alt+M could still commit under the new mode).
                    ClearCalls();
                    EndContact(ContactEndReason.ContextReset);
                    ResetBandSession();
                    ShowStatus();
                    OnOperatingModeApplied(previousMode, tier);   // WSPR window in or out (Protocols\WSPR)
                });
            }
            return true;
        }

        // T2 fix, 2026-08-23 (CONFIRMED bug -- KJ5OUL log evidence, 2026-08-21): this used to
        // refuse to toggle at all in Advanced Call Layout, announcing "Command prompts only
        // apply outside Advanced Call Layout" -- incorrect per the required behavior: Alt+P DOES
        // apply in Advanced UI, where it controls the button hotkey-label display only (see
        // Controller.RefreshHotkeyAccessibleNames, itself already layout-agnostic). The ORIGINAL
        // reasoning for blocking this outright was real (cmdPrompts' own canned status-text
        // prompts -- ", Control W for list or Alt N for next", etc., ShowStatus() in
        // WsjtxClient.Display.cs -- hardcode Beginner-mode-only concepts), but the fix for that
        // is gating those specific prompt clauses on !ctrl.advancedCallLayout directly (done,
        // see ShowStatus()'s own comment), not disabling cmdPrompts/Alt+P as a whole. cmdPrompts
        // now safely drives ONLY the hotkey-label toggle while in Advanced UI, since the
        // Beginner-only text is independently blocked regardless of this flag's value.
        public bool TogglePrompts()
        {
            cmdPrompts = !cmdPrompts;
            promptsChanged = true;
            ctrl.RefreshHotkeyAccessibleNames();
            ShowStatus();
            return true;
        }

        //log file mode requested to be (possibly) changed
        public void LogModeChanged(bool enable)
        {
            if (enable == diagLog) return;       //no change requested

            diagLog = SetLogFileState(enable);
        }

        public void TxModeChanged(TxModes tMode)          //tx mode selected
        {
            HaltTuning();
            pendingCqAfterAnalysis = false;
            TxModes prevTxMode = txMode;
            txMode = tMode;
            if (tMode == TxModes.LISTEN) _cqWhenReady = false;   // a CQ waiting for the slot check is cancelled
            CancelCqResume();   // a Call CQ waiting for a closing over: this choice replaces it
            DebugOutput($"{nl}{Time()} TxModeChanged, txMode:{txMode} cqPaused:{cqPaused} txEnabled:{txEnabled}");
            UpdateModeSelection();
            UpdateListenModeTxPeriod();

            cqPaused = txMode == TxModes.CALL_CQ;

            if (!cqPaused)
            {
                if (txMode == TxModes.CALL_CQ && prevTxMode == TxModes.LISTEN)        //WSJT-X "Enable Tx" button is checked
                {
                    EnableTx();       //set WSJT-X tx to enabled and set "Enable Tx" button state to checked
                    DebugOutput($"{spacer}value:{ctrl.timeoutNumUpDown.Value} callQueue.Count:{callQueue.Count}");
                    if (ctrl.timeoutNumUpDown.Value <= maxCheckTxRepeat && callQueue.Count > 0)
                    {
                        DebugOutput($"{_callQueueStore.CallQueueString()}");
                        EnqueueDecodeMessage dmsg;
                        _callQueueStore.PeekCall(0, out dmsg);
                        bool evenCall = IsEvenCall(dmsg);
                        DebugOutput($"{spacer}evenCall:{evenCall}");
                        if (!ctrl.advancedCallLayout)
                            CheckCallQueuePeriod(!evenCall);        //remove queued calls from wrong time period
                    }
                }

                if (txMode == TxModes.LISTEN && prevTxMode == TxModes.CALL_CQ)        //WSJT-X "Enable Tx" button is checked
                {

                    HaltTx();           //stop CQing immediately
                    DisableTx(true);    //set WSJT-X tx to disable
                    if (_directConnected) DirectSendEndCq();   // and end the engine's CQ run
                    txEnableChanged = true;
                    modePrompt = true;
                }

                CheckNextXmit();
            }

            if (txMode == TxModes.CALL_CQ && opMode == OpModes.ACTIVE && callInProg == null)
            {
                newDirCq = true;
                cqPaused = false;
                SetupCq(true);
            }

            StartStatusTimer();
            UpdateDebug();
        }

        public void TxRepeatChanged()
        {
            UpdateMaxTxRepeat();

            bool evenCall;
            DebugOutput($"{Time()} TxRepeatChanged optimize:{ctrl.optimizeCheckBox.Checked} selected:{(int)ctrl.timeoutNumUpDown.Value} maxTxRepeat:{maxTxRepeat} maxPrevTo:{maxPrevTo} maxAutoGenEnqueue:{maxAutoGenEnqueue}");
            if (ctrl.timeoutNumUpDown.Value <= maxCheckTxRepeat)
            {
                if (callQueue.Count > 0)
                {
                    DebugOutput($"{spacer}check next call");
                    DebugOutput($"{_callQueueStore.CallQueueString()}");
                    EnqueueDecodeMessage dmsg;
                    _callQueueStore.PeekCall(0, out dmsg);
                    evenCall = IsEvenCall(dmsg);
                    DebugOutput($"{spacer}evenCall:{evenCall}");
                    if (!ctrl.advancedCallLayout)
                        CheckCallQueuePeriod(!evenCall);        //remove queued calls from wrong time period
                }
                else
                {
                    DebugOutput($"{spacer}check replyDecode");
                    if (callInProg != null && replyDecode != null)
                    {
                        evenCall = IsEvenCall(replyDecode);
                        DebugOutput($"{spacer}evenCall:{evenCall}");
                        if (!ctrl.advancedCallLayout)
                            CheckCallQueuePeriod(!evenCall);        //remove queued calls from wrong time period
                    }
                }
            }
            UpdateDebug();
        }

        private void UpdateWsjtxOptions()
        {
            if (settingChanged)
            {
                ctrl.WsjtxSettingConfirmed();
                settingChanged = false;
            }
        }

        // Found via live field testing 2026-07-17: WSJT-X Improved 3.1's StatusMessage
        // never reports a real TRPeriod at all (confirmed: every single StatusMessage
        // from this build carried the N/A sentinel for the entire session). Without a
        // fallback, trPeriod (nullable) stayed permanently null for the whole
        // connection -- which silently breaks IsEvenPeriod's even/odd period-parity
        // math (WsjtxClient.cs:1976-1985): with trPeriod null, its final comparison
        // collapses to "null == 0" under C#'s lifted nullable-comparison semantics,
        // which is always false, so IsEvenCall() always returned false too. Observed
        // symptom: raw decodes only ever displayed in TX2, never TX1, no matter how
        // much real signal was present on both. FT8's and FT4's T/R periods are fixed
        // protocol constants, not something that varies station to station -- safe to
        // assume from mode alone the one time WSJT-X itself never tells us, without
        // overwriting a previously-learned real value (WSJT-X's own doc comment says
        // it only sends TRPeriod "when the T/R period is changed" -- omitting it on
        // later messages is expected, not itself a sign anything is wrong).
        private void UpdateTrPeriod(StatusMessage smsg)
        {
            if (smsg.TRPeriod != null)
            {
                //if seconds units, need msec
                trPeriod = (int)smsg.TRPeriod < 1000 ? 1000 * (int)smsg.TRPeriod : (int)smsg.TRPeriod;
            }
            else if (trPeriod == null)
            {
                trPeriod = DefaultTrPeriodMs(smsg.Mode);
                DebugOutput($"{Time()} [PERIOD-FALLBACK] WSJT-X never reported TRPeriod; defaulting trPeriod:{trPeriod} from mode:'{smsg.Mode}'");
            }
        }

        // Fix, 2026-09-14 (Stage 7c timing audit): the ONE canonical T/R-period-length
        // chokepoint -- previously duplicated independently here (as DefaultTrPeriodMs, ms,
        // case-sensitive "FT4" compare) and in TargetMonitor.PeriodSecondsForMode (seconds,
        // case-INsensitive compare); TargetMonitor now delegates to this method instead of
        // keeping its own copy. Case-insensitive (TargetMonitor's own prior behavior, the more
        // defensive of the two) -- harmless in practice since `mode` is only ever assigned the
        // exact literals "FT8"/"FT4" throughout the codebase today, but a real, deliberate
        // reconciliation of a genuine (if unobservable) divergence between the two prior
        // implementations, not an oversight. FT8 15s / FT4 7.5s; unknown/null/any other value
        // conservatively uses the longer FT8 period, matching both prior implementations' own
        // fallback choice.
        // FT2 (2026-12-22): 3.75 s, Nexus's fixed FT2 period (modes::ModeKind::Ft2).
        public static double PeriodSecondsForMode(string mode) =>
            string.Equals(mode, "FT4", StringComparison.OrdinalIgnoreCase) ? 7.5
            : string.Equals(mode, "FT2", StringComparison.OrdinalIgnoreCase) ? 3.75
            : string.Equals(mode, "WSPR", StringComparison.OrdinalIgnoreCase) ? 120.0 : 15.0;

        // Fix, 2026-09-14 (Stage 7c timing audit): FT4's period (7.5s) does not divide evenly
        // into a 60-second minute the way FT8's 15s does, so parity needs four explicit windows
        // instead of one division -- this exact table used to be duplicated verbatim in this
        // class's own instance IsEvenPeriod AND in DxSpotWatcher.IsEvenPeriod; both now call this
        // one shared implementation. Takes any raw seconds count (past the hour, past the minute,
        // whatever the caller has) and reduces mod 60 itself, matching the original callers' own
        // "% 60" step exactly -- byte-identical output to both prior independent copies.
        public static bool IsFt4EvenWindow(int secondsCount)
        {
            int sec = secondsCount % 60;
            return (sec >= 0 && sec < 7) || (sec >= 15 && sec < 22) || (sec >= 30 && sec < 37) || (sec >= 45 && sec < 52);
        }

        // FT2 (2026-12-22): 3.75 s periods, 16 to a minute starting at :00, so even periods start
        // at :00, :07.5, :15 ... A whole second counts as the period it starts in.
        public static bool IsFt2EvenWindow(int secondsCount)
        {
            int sec = secondsCount % 60;
            return (int)(sec / 3.75) % 2 == 0;
        }

        // FT4 and FT2 share FT4's message set (no RR73 choice: RR73 is always sent).
        public static bool IsFt4MessageSet(string mode) =>
            string.Equals(mode, "FT4", StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "FT2", StringComparison.OrdinalIgnoreCase);

        // FT8's and FT4's T/R periods are fixed protocol constants, not something
        // that varies station to station -- pulled out as its own pure function so
        // it's directly unit-testable (UpdateTrPeriod itself needs a live
        // StatusMessage/WsjtxClient instance state to exercise). Public: JimmyTests
        // references Jimmy.exe as a compiled binary with no InternalsVisibleTo, so
        // only public members are reachable from there (see CallQueueRanker.cs's/
        // RowFormatter.cs's own comments on this same constraint).
        public static int DefaultTrPeriodMs(string mode) => (int)(PeriodSecondsForMode(mode) * 1000.0);

        private void ResetNego()
        {
            WsjtxMessage.Reinit();                      //NegoState = WAIT;
            DebugOutput($"{nl}{Time()} ResetNego, NegoState:{WsjtxMessage.NegoState}");
            ResetOpMode();
            DebugOutput($"{Time()} Waiting for WSJT-X to run...");
            UpdateRR73();
            ShowStatus();
            UpdateDebug();
        }


        // initialConnFaultTimer's tick handler (Controller.cs, armed from OptionsDlgClosed/
        // HelpClosed) calls this to stop that one-shot timer. It used to also re-warn and
        // re-arm while NegoState==INITIAL, but the Direct engine transport never enters
        // INITIAL/SENT/FAIL (those were classic-UDP-handshake states) -- ConnectDirectEngine/
        // DirectPollTick only ever set RECD or WAIT -- so that branch was dead. A genuine
        // "still waiting to connect" warning for Direct mode is a separate feature decision,
        // not part of the UDP-vestige cleanup that removed the dead check.
        public void ConnectionDialog()
        {
            ctrl.initialConnFaultTimer.Stop();
        }

        // Retunes through the engine's own SET_FREQUENCY command when a real frequency is given
        // (band changes) -- see DirectSetFrequency's own comment (WsjtxClient.Direct.cs); a bare
        // txFirst toggle (freq==0, from ToggleTxFirst) is pure Jimmy-side TX-sequencing state
        // with nothing to send anywhere.
        private void SetBandTxFirst(uint freq, bool state, string caller = "")
        {
            string bandLabel = freq > 0 ? (FreqToBandStr(freq / 1000.0 / 1e6) ?? $"{freq / 1000}kHz") : "none";
            DebugOutput($"{Time()} [BAND-AUDIT] SetBandTxFirst: caller:{caller} freq:{freq} band:{bandLabel} txFirst:{state} bandIdx:{bandIdx}");

            // TX First/RX First fix, 2026-08-24 (independent audit finding, CONFIRMED live --
            // Ctrl+F always announced "Tx first selected, halted", never "second", and the
            // Advanced UI TX1/TX2 indication never changed either, no matter how many times the
            // hotkey was pressed): under the classic UDP transport this method never wrote
            // `txFirst` itself -- it sent a command to real WSJT-X and waited for ITS OWN
            // confirming StatusMessage to report the new state back (see ToggleTxFirst's own,
            // now-stale, "before WSJT-X confirms via StatusMessage" comment). That confirming
            // StatusMessage doesn't exist under Direct-engine mode (no real WSJT-X in the loop at
            // all), and nothing else ever took over writing `txFirst` when the classic UDP status
            // handler was removed -- so the field was permanently stuck at its construction-time
            // default (false) regardless of how many times ToggleTxFirst ran. `txFirst` is not
            // cosmetic -- it's the pure Jimmy-side (this method's own header comment) TX-period
            // decision every CALL_CQ xmit gate (IsCorrectTimePeriodForMode) and the call-queue's
            // own opposite-period filtering (CallQueueStore.cs) actually read, so this was a real
            // stuck-TX-period bug, not just a wrong announcement.
            txFirst = state;

            if (freq > 0 && ctrl.Radio.Mode == RadioControlMode.HamlibRigctld)
                DirectSetFrequency(freq, bandLabel, "USB", null);
        }

        // HeartbeatNotRecd (heartbeatRecdTimer's own Tick handler) and CloseAllUdp (its own
        // UDP-socket teardown) were removed 2026-08-18: heartbeatRecdTimer.Start() was only ever
        // called from inside the now-deleted classic UDP dispatcher, so the timer could never
        // actually fire, and CloseAllUdp's only job was closing sockets WsjtxProtocolAdapter
        // owned -- that class is deleted too (nothing left ever opens a UDP socket at all, so
        // there is never anything left to tear down). See WsjtxClient.Direct.cs's
        // ConnectDirectEngine for the one call site this had -- removed there in the same pass.
    }
}
