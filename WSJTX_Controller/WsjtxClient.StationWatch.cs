using System;
using System.Collections.Generic;
using System.Linq;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // Station Watch / Smart QSO Start (2.0.63) -- the glue between TargetMonitor
    // (StationWatch/TargetMonitor.cs, which owns zero UI/notification/transport dependency) and
    // the rest of WsjtxClient: feeding it decodes and receive-period boundaries, turning its
    // Observed facts into real NotificationCenter publishes, and turning a Smart Start "ready"
    // decision or an explicit Work Watched Station Now into the EXISTING ReplyTo hand-off. See
    // TargetMonitor's own class comment for the ownership split this file is careful not to blur.
    public partial class WsjtxClient
    {
        private readonly TargetMonitor _stationWatch = new TargetMonitor(TargetPurpose.StationWatch);
        private TargetMonitor _smartStart = new TargetMonitor(TargetPurpose.SmartStart);

        // Smart Mode's waiting list (operator, 2026-10-02): up to SmartModeMaxStations stations --
        // the profile's "smartModeStations" (Options > Smart Mode since 2026-10-06), 3 unless changed (1 to 10). At 1, a new pick
        // replaces the station Smart Mode was waiting for (the old Smart Mode); above 1, a new pick
        // is added, and refused once the list is full until one is done or Escaped.
        // _smartStart is the one worked first -- everything below about "the target" is about
        // it; _smartMore are the others, in the order picked, each watched by its own monitor.
        // Whichever is free first is called (MakeCurrent swaps it in), never during a QSO and
        // never while another is being called. The others are not narrated: only "also waiting"
        // when added, the call when one is free, and the reason when one is dropped.
        private readonly List<TargetMonitor> _smartMore = new List<TargetMonitor>();
        internal const string SmartModeStationsKey = "smartModeStations";
        internal const int DefaultSmartModeStations = 3;
        private int SmartModeMaxStations => Math.Max(1, Math.Min(10, ctrl.smartModeStations));
        // Escape took one station off; the next Escape stops Smart Mode altogether.
        private bool _smartEscapeTookOne;
        // The last station refused because the list was full -- said once, not on every re-issue.
        private string _smartFullRefused;

        // True while Smart Mode is armed on `call` (waiting or calling) -- CallQueueStore keeps
        // that station out of the list meanwhile.
        internal bool IsSmartModeWaitingOn(string call) =>
            (_smartStart.IsActive && string.Equals(_smartStart.TargetCall, call, StringComparison.OrdinalIgnoreCase))
            || _smartMore.Any(m => string.Equals(m.TargetCall, call, StringComparison.OrdinalIgnoreCase));

        private int SmartStationCount => (_smartStart.IsActive ? 1 : 0) + _smartMore.Count;

        private string SmartMoreCalls() => string.Join(", ", _smartMore.Select(m => SC(m.TargetCall)));

        // Every station still on Smart Mode's list, worked-first first; "" when none.
        private string SmartStillWaitingCalls() =>
            string.Join(", ", new[] { _smartStart }.Concat(_smartMore).Where(m => m.IsActive).Select(m => SC(m.TargetCall)));

        // A station leaving Smart Mode on a limit (operator, 2026-10-02): "dropped; still waiting
        // for ..." while others remain -- Smart Mode carries on -- else the "Smart Mode stopped"
        // wording. Both are wording entries; {StillWaiting} lists the stations left.
        private void SayStationLeftSmartMode(string droppedKey, string lastKey, params (string Name, string Value)[] fields)
        {
            string still = SmartStillWaitingCalls();
            var all = fields.Concat(new[] { ("StillWaiting", still) }).ToArray();
            StatusView.ShowMessage(Wording.Fill(still.Length > 0 ? droppedKey : lastKey, all), true);
            PlaySmartListSound(listEmpty: still.Length == 0);
        }

        // Operator, 2026-12-03 (Options > Sounds): "Smart Mode station dropped" when Smart Mode
        // gives up on a station by itself (not heard, time limit, Repeat Limit) and others still
        // wait; "Smart Mode list empty" instead when that leaves nobody, and when the last station
        // on it is worked and logged. Never for stations the operator takes off (Escape, the
        // Smart Mode window, Alt+D). TestLastSmartListSound: which one was chosen ("dropped" /
        // "empty"), for tests -- set whether or not the sound itself is on.
        internal string TestLastSmartListSound;

        // The station Smart Mode last handed to the QSO sequencer -- unlike _smartStartHandoffCall,
        // kept when callInProg moves on, so a contact logged late still counts as Smart Mode's.
        private string _smartLastHandedOffCall;

        // At logging: Smart Mode's last station worked leaves its list empty.
        private void SmartListEmptiedByLog(string call)
        {
            if (!string.Equals(call, _smartLastHandedOffCall, StringComparison.OrdinalIgnoreCase)) return;
            _smartLastHandedOffCall = null;
            if (SmartStationCount == 0) PlaySmartListSound(listEmpty: true);
        }

        private void PlaySmartListSound(bool listEmpty)
        {
            TestLastSmartListSound = listEmpty ? "empty" : "dropped";
            if (listEmpty) Sounds?.PlaySoundEvent(ctrl.soundEnabled_SmartListEmpty, ctrl.soundFile_SmartListEmpty);
            else Sounds?.PlaySoundEvent(ctrl.soundEnabled_SmartDropped, ctrl.soundFile_SmartDropped);
        }

        // Smart Start ownership survives a temporary hand-off to the normal QSO sequencer.
        // Operator policy (2026-09-08): once Smart Start owns a target, it keeps owning it until
        // the QSO completes, the operator stops it, the Repeat Limit is reached, the operator
        // picks a different target, or another terminal condition ends it. When the target
        // ANSWERS us the monitor is Stopped and the normal sequencer runs the exchange -- but if
        // that exchange is then ceased because the target moved into a substantive exchange with
        // a third station (WsjtxClient.YieldActiveContactToOtherQso), Smart Start RESUMES
        // ownership of the SAME target. These two fields carry just what a resume needs across
        // the Stop(): which call originated under Smart Start, and its cumulative Repeat-Limit
        // calling-over count. _smartStartHandoffCall is null whenever the current/just-ended
        // contact did NOT originate under Smart Start (an ordinary manual QSO with Smart Start
        // merely enabled must NOT arm Smart Start on a yield). Cleared in SetCallInProg the
        // moment callInProg moves to any other value (contact ended, operator picked another
        // call, band change) -- see SetCallInProg.
        private string _smartStartHandoffCall;
        private int _smartStartHandoffCallCount;

        // Race-safety gate ("Work Now versus Smart Start becoming ready at the same time: one
        // atomic start-request gate; only one wins"). WinForms' single UI thread means the only
        // real hazard is two observations landing in the SAME synchronous pass (e.g. a target's
        // CQ and a silence threshold both resolving out of the same final decode batch) each
        // trying to fire a start; this flag, held for the duration of one synchronous dispatch,
        // is exactly what that needs. ReplyTo's own success-only commit + _contactEpoch
        // (Codex Audit 04) independently guards the actual async REPLY commit, so this is a
        // belt-and-suspenders pairing, not the only safety net.
        private bool _targetMonitorStartDispatching;

        // True for exactly the duration of the synchronous SeedSelectedDecode call in
        // TryCaptureSmartStart -- i.e. while Smart QSO Start is being ARMED from the cached
        // decode the operator just selected. That decode is what the operator is already
        // looking at; it must not narrate "<call> calling CQ" as though the target had just
        // called on the air. The seed still records the decode for the reply, parity, and
        // live-evidence/readiness -- only its CQ-opening narration is held. A genuinely new CQ
        // decoded AFTER activation arrives via ObserveDecode (the live feed), not this
        // synchronous seed, so it still sets and announces "calling CQ". A bool scoped to the
        // one synchronous call is used rather than a decode-timestamp comparison because the
        // seed and the live feed both run on the single UI thread and cannot interleave --
        // there is no race and no clock-skew edge to reason about.
        private bool _smartStartSeeding;

        // Snapshot-finality guard (2.0.64 transmit-safety fix). When a monitor decides it is
        // ready, the automatic REPLY is NOT sent from inside that decode pass -- the monitor is
        // parked here and the dispatch is deferred for a few 1 s SNAPSHOT polls. Nexus's decoder
        // can spread one receive slot's decodes across the first ~3 snapshots after the slot
        // boundary; holding the REPLY for that window lets any late "target working another
        // station" decode for the just-completed period be ingested (and set BusyWithOther /
        // change context) so RevalidateForAutoStart can abort BEFORE anything transmits.
        private TargetMonitor _pendingAutoStart;
        private int _pendingAutoStartPollsRemaining;
        // ~3 s, the three 1 s polls it always was (see PollsFor).
        private static readonly int PendingAutoStartFinalityPolls = PollsFor(3000);

        // Operator policy (2026-09-08): a fresh CQ / RR73 / 73 from the target is a positive call
        // opportunity -- call at our next legitimate transmit opportunity, do NOT wait extra FT8
        // periods "to see which caller the DX picked". The old 2-period slot-advance hold that
        // did exactly that (post-ship 2.0.69 pileup-churn mitigation) is removed: the 3-poll
        // finality window above still catches a same-period straggler decode (Nexus spreads one
        // slot's decodes across ~3 snapshots) so RevalidateForAutoStart can still decline a
        // target that is genuinely mid-report to a peer, and rule 7 (yield the moment the target
        // sends someone else a report) is the recovery when the DX does choose another station.

        // Consecutive target-not-heard limit (reworked 2026-09-22 from the old "busy dead-end"
        // round counter -- same operator-adjustable setting/storage key, ctrl.smartStartMax
        // StandbyRounds, Options > Transmit, new meaning). After this many COMPLETED calling-over
        // transmissions IN A ROW to one armed target with NO live decode from the target at all --
        // not even one showing it busy with another station -- Smart Start disarms and tells the
        // operator: the target may be gone, or propagation may have changed. Hearing the target at
        // all, including working someone else, resets the streak to zero (TargetMonitor.
        // NoteCallOverCompletedAndCheckNotHeardLimit) -- a target that is busy but still audible is
        // not what this guards against; the Repeat Limit is what bounds a hot pileup that keeps
        // answering someone else. See TargetMonitor.TargetNotHeardStreak's own comment.

        public bool StationWatchActive => _stationWatch.IsActive;
        public string StationWatchTarget => _stationWatch.TargetCall;

        // On-demand status readout (operator request, 2026-09-12): both Smart Start and Station
        // Watch run silently -- there is no ongoing UI for either -- so the operator has no way
        // to ask "is one of these actually doing anything right now?" without waiting for the
        // next narration (which may be minutes away, or may never come if the target stays
        // quiet). Two SEPARATE hotkeys/methods (operator feedback, same day: one combined line
        // reading "Not watching" right after a Smart Start fact read like Station Watch itself
        // was off/broken, when it simply wasn't the thing being asked about). Wording is pulled
        // from the SAME Notification event classes + the operator's own configured Template in
        // Options > Notifications (via NotificationTemplateEngine.Format) rather than a second,
        // separately-invented copy of the phrase -- if the operator customizes e.g. "Watching
        // {Target}.", this on-demand report reflects that customization too, and can never drift
        // from what the live narration actually says for the same fact.
        // The live limits and counters templates can use (NotificationVariableRegistry.LiveVariables).
        internal IReadOnlyDictionary<string, string> LiveCounterValues()
        {
            bool smart = _smartStart.IsActive;
            int configuredRepeat = _configuredRepeatLimit;
            bool ordinaryCall = !smart && callInProg != null && discardCall == callInProg;
            return new Dictionary<string, string>
            {
                ["RepeatLimit"]    = (ordinaryCall ? maxTxRepeat : configuredRepeat).ToString(),
                ["RepeatCount"]    = (smart ? _smartStart.TransmittedCallCount : ordinaryCall ? discardCallCycleCount : 0).ToString(),
                ["SilencePeriods"] = ctrl.smartStartSilencePeriods.ToString(),
                ["SilenceCount"]   = (smart ? _smartStart.SilenceCount : 0).ToString(),
                ["NotHeardLimit"]  = ctrl.smartStartMaxStandbyRounds.ToString(),
                ["NotHeardCount"]  = (smart ? _smartStart.TargetNotHeardStreak : 0).ToString(),
                ["TimeLimit"]      = ctrl.smartStartTimeLimitMinutes.ToString(),
                ["TimeElapsed"]    = (smart ? (int)(DateTime.UtcNow - _smartStart.ArmedAtUtc).TotalMinutes : 0).ToString(),
                ["RepliesLimit"]   = Math.Max(1, Math.Min(6, ctrl.otherStationRepliesBeforeYielding)).ToString(),
                ["RepliesCount"]   = (callInProg != null ? _otherPartyOverStrikes : 0).ToString(),
            };
        }

        private string RenderNotificationPhrase(NotificationEventType type, IReadOnlyDictionary<string, string> tokens)
        {
            if (!ctrl.Notifications.Policies.TryGetValue(type, out NotificationPolicy policy)) return "";
            var all = new Dictionary<string, string>();
            foreach (var kv in tokens) all[kv.Key] = kv.Value;
            NotificationVariableRegistry.AddUniversal(all);
            return NotificationTemplateEngine.Format(policy.Template, all);
        }

        // Options > General "Space callsigns and grids" (2026-09-12): extended, at Jim's request,
        // to the WHOLE Notification system -- previously scoped to exactly five display surfaces
        // (station lists, Raw Decodes, Spot Watch, main status) "and nowhere else". Every
        // user-facing callsign that reaches a Station Watch/Smart Start notification token or
        // narration phrase is wrapped with this at the point it becomes PRESENTATION text --
        // never at the point it's used for internal comparisons/dedup/state (TargetCall equality,
        // _smartStartHandoffCall, ShouldAnnounceTargetActivity's tracking key, DebugOutput), which
        // must stay on the raw callsign. Reuses the EXISTING DisplayCallsign helper (WsjtxClient.
        // cs) -- no new spacing logic. SpaceEveryChar skips characters that are already spaces, so
        // this is idempotent -- applying it more than once to the same value is harmless.
        private string SC(string call) => DisplayCallsign(call, ctrl.spaceCallsignsAndGrids);

        public bool ReportSmartStartStatus()
        {
            string msg;
            if (!ctrl.smartQsoStartEnabled)
                // No Notification event models "the feature is off" -- that's a Jimmy setting,
                // not an on-air fact -- so there is nothing to source this one from.
                msg = Wording.Get("Msg.SmartModeOff");
            else if (_smartStart.AwaitingEngagement)
                msg = RenderNotificationPhrase(NotificationEventType.SmartStartCallStarting,
                    new SmartStartCallStartingEvent(SC(_smartStart.TargetCall)).ToTokens());
            else if (_smartStart.IsActive)
            {
                if (_smartStart.BusyWithOther)
                {
                    var busy = new SmartStartTargetBusyEvent(SC(_smartStart.TargetCall), SC(_smartStart.ApparentPeer ?? ""));
                    msg = RenderNotificationPhrase(NotificationEventType.SmartStartTargetBusy, busy.ToTokens());
                }
                else if (_smartStart.SilenceCount > 0)
                {
                    string progress = $"{_smartStart.SilenceCount} of {_smartStart.SilenceThreshold}";
                    string spacedTarget = SC(_smartStart.TargetCall);
                    // Plain words, not "3 of 1" (operator, 2026-10-02): how long it has been quiet.
                    var waiting = new SmartStartWaitingEvent(spacedTarget,
                        Wording.Fill(_smartStart.SilenceCount == 1 ? "Msg.SmartNotHeardForOne" : "Msg.SmartNotHeardFor",
                            ("Call", spacedTarget), ("Count", _smartStart.SilenceCount.ToString())), progress);
                    msg = RenderNotificationPhrase(NotificationEventType.SmartStartWaiting, waiting.ToTokens());
                }
                else
                    msg = RenderNotificationPhrase(NotificationEventType.SmartStartArmed,
                        new SmartStartArmedEvent(SC(_smartStart.TargetCall)).ToTokens());
            }
            else if (_smartMore.Count > 0)
                msg = Wording.Fill("Msg.SmartWaitingList", ("Calls", SmartMoreCalls()));
            else
                // Armed-but-idle (enabled, nothing captured yet) is also not an on-air fact --
                // no Notification event exists for it either.
                msg = Wording.Get("Msg.SmartModeNoTarget");

            if (string.IsNullOrEmpty(msg)) msg = Wording.Get("Msg.SmartModeStatusUnavailable");
            else if (ctrl.smartQsoStartEnabled && _smartStart.IsActive && _smartMore.Count > 0)
                msg = msg.TrimEnd() + " " + Wording.Fill("Msg.SmartAlsoWaitingList", ("Calls", SmartMoreCalls()));
            StatusView.ShowMessage(msg, false);
            return true;
        }

        public bool ReportStationWatchStatus()
        {
            string msg = _stationWatch.IsActive
                ? RenderNotificationPhrase(NotificationEventType.StationWatchStarted,
                    new StationWatchLifecycleEvent(NotificationEventType.StationWatchStarted, SC(_stationWatch.TargetCall)).ToTokens())
                : "Not watching any station.";
            if (string.IsNullOrEmpty(msg)) msg = "Station Watch status unavailable.";
            StatusView.ShowMessage(msg, false);
            return true;
        }

        // Called once from the constructor.
        private void InitTargetMonitors()
        {
            _stationWatch.Observed += HandleTargetObservation;
            _smartStart.Observed += HandleTargetObservation;
        }

        // ── Station Watch: start / stop / replace ───────────────────────────────────────────────

        public void StartOrReplaceStationWatch(string call)
        {
            if (string.IsNullOrEmpty(call)) return;
            _stationWatch.Start(call, CurrentBandStr, mode, _directExpectedSessionToken);
            Notify?.SetStationWatchActive(true);
        }

        public void ToggleStationWatch(string focusedOrSelectedCall)
        {
            if (_stationWatch.IsActive)
            {
                StopStationWatch();
                return;
            }
            if (string.IsNullOrEmpty(focusedOrSelectedCall))
            {
                StatusView.ShowMessage(Wording.Get("Msg.WatchNoStation"), false);
                return;
            }
            StartOrReplaceStationWatch(focusedOrSelectedCall);
        }

        public void StopStationWatch()
        {
            if (!_stationWatch.IsActive) return;
            _stationWatch.Stop();
            Notify?.SetStationWatchActive(false);
        }

        // Work Watched Station Now (default Ctrl+Shift+Enter). Uses the STORED watched target and
        // its most recent usable decode -- never current list focus, never a synthesized message.
        public void WorkWatchedStationNow()
        {
            if (!_stationWatch.IsActive)
            {
                StatusView.ShowMessage(Wording.Get("Msg.WatchNotActive"), false);
                return;
            }
            if (_stationWatch.LastUsableDecode == null)
            {
                string spacedWatched = SC(_stationWatch.TargetCall);
                Notify?.Publish(new SmartStartWaitingEvent(spacedWatched,
                    $"Waiting for another decode from {spacedWatched}.",
                    armGeneration: _stationWatch.ArmGeneration, stateSeq: _stationWatch.AdvanceStateSeq()));
                StatusView.ShowMessage(Wording.Fill("Msg.WatchWaiting", ("Call", spacedWatched)), false);
                return;
            }
            // Explicit operator "now" -- but still revalidated (fresh, in-context, not busy)
            // inside RequestTargetMonitorStart; it will decline with a status rather than
            // transmit from a stale or wrong-context stored decode.
            RequestTargetMonitorStart(_stationWatch, operatorOverride: true);
        }

        // ── Smart QSO Start: capture from Enter ─────────────────────────────────────────────────

        // Called from the existing Enter-on-a-station dispatch (dialogTimer2_Tick) when Smart QSO
        // Start is enabled and the press was a real operator selection -- captures the call and
        // its source decode instead of replying immediately. Returns true if the press was
        // captured this way (caller must not also call ReplyTo for it).
        private bool TryCaptureSmartStart(string call, EnqueueDecodeMessage dmsg)
        {
            if (!ctrl.smartQsoStartEnabled) return false;
            if (string.IsNullOrEmpty(call) || dmsg == null) return false;

            // An Enter on a decode that is already addressed to OUR callsign normally means
            // "answer them now", not "wait for a good moment to start" -- fall through to the
            // normal ReplyTo path (how Enter behaved before Smart Start existed). BUT only when
            // that decode is still FRESH. A stale queued/list "to us" selection (KA1BMF live
            // radio, 2026-09-08 -- ~50 s old; the target had since started working another
            // station on a different frequency) is no longer proof the target is calling us.
            // Hand a stale "to us" selection to Smart Start management like any other stale
            // selection: SeedSelectedDecode records it as context only, Smart Start waits for
            // live evidence, and it still hands straight off to the normal QSO sequencer the
            // instant the target really does address us again (HandOffSmartStartWhileWaiting) --
            // or waits / yields while the target is demonstrably busy.
            // Nexus modernization Stage 8: "addressed to us" comes from EffectiveSemantic
            // (Nexus's parse when the cutover is on). Stage 5 proved AddressedToMe identical to
            // WsjtxMessage.ToCall(..)==myCall for every valid decode. RevalidateForAutoStart /
            // AutoStartCheck and the 3-poll finality deferral all run on TargetMonitor STATE.
            // The state machine, thresholds, yield/retry, Repeat Limit, and the 2.0.65
            // premature-TX guards are unchanged.
            if (dmsg.EffectiveSemantic(myCall).AddressedToMe
                && TargetMonitor.IsSelectionDecodeFresh(dmsg, mode, DateTime.UtcNow))
                return false;

            return CaptureIntoSmartMode(call, dmsg);
        }

        // Puts a picked station on Smart Mode (the one worked, or its waiting list). Always true:
        // the pick is Smart Mode's now, even when a full list refuses it (that says so).
        private bool CaptureIntoSmartMode(string call, EnqueueDecodeMessage dmsg)
        {
            _smartStart.SilenceThreshold = ctrl.smartStartSilencePeriods;
            _smartStart.BusySilenceThreshold = ctrl.smartStartBusyQuietPeriods;

            // Re-selecting the call Smart Start is ALREADY armed on -- a second Enter/Space, or
            // dialogTimer2_Tick re-issuing the operator's still-queued selection (Smart Start
            // deliberately leaves a waiting target in the RX list) -- must NOT restart the
            // monitor. Start() wipes the parity, live-evidence and silence progression it has
            // accumulated, and the re-seed decode is by then usually older than the seed
            // fresh-window, so SeedSelectedDecode would leave TargetEvenParity null and
            // OnReceivePeriodComplete could not count a single opportunity until an unrelated
            // fresh live decode happened to arrive -- Smart Start silently sits with no progress
            // for minutes (TJ1GD live-radio finding, 2026-09-08). The live feed (ObserveDecode
            // via FeedTargetMonitors) already keeps the active monitor current, so the restart +
            // re-seed is simply skipped. The purely presentational re-sync of the advanced TX/RX
            // panels (2.0.71) still runs below -- the operator may have re-picked the call from
            // the other panel -- and the method still returns true so the caller does not fall
            // through to an immediate ReplyTo. A genuine change of target still replaces.
            // A different station while Smart Mode already has one is ADDED to its list
            // (operator, 2026-10-02) -- it no longer replaces the first.
            bool alreadyArmedOnThisCall = IsSmartModeWaitingOn(call);

            if (!alreadyArmedOnThisCall && SmartStationCount > 0 && SmartModeMaxStations > 1)
                AddSmartStation(call, dmsg);
            else if (!alreadyArmedOnThisCall)
            {
                _smartEscapeTookOne = false;
                _smartStart.Start(call, CurrentBandStr, mode, _directExpectedSessionToken);
                // Seed the freshly-started monitor with the exact decode the operator selected.
                // SeedSelectedDecode records it as the decode to eventually reply from, but only
                // treats it as genuine current evidence (parity, live-evidence, CQ/73/RR73
                // readiness) when it is still fresh -- a stale queued/list selection identifies
                // WHICH station to work and nothing more, and Smart Start then waits for a real
                // live decode before it can authorize any transmission (2.0.64: the V51WW failure
                // was a ~54 s-old RR73 being manufactured into live "target available" evidence).
                // Seeding is bracketed so a CQ classification derived from THIS cached decode
                // does not narrate "<call> calling CQ" at activation (see _smartStartSeeding).
                _smartStartSeeding = true;
                try { _smartStart.SeedSelectedDecode(dmsg, DateTime.UtcNow, myCall); }
                finally { _smartStartSeeding = false; }
                TakeOffListForSmartMode(call);
                // "Waiting to work {call}." is announced by SmartStartArmedEvent, raised from
                // _smartStart.Start above via HandleTargetObservation -- no separate ShowMessage
                // (that would be a near-duplicate on both the visible line and in speech).
                if (_smartStart.ConsumeReadyToStart())
                    ArmPendingAutoStart(_smartStart);
            }

            // 2.0.71: the operator just picked this call from one of the two TX/RX panels.
            // Flip that panel to the TX side now, not (only) when Smart Start eventually
            // dispatches -- the real ReplyTo can be many receive periods away, or never come
            // if the target stays busy, and the panels sitting labelled backwards the whole
            // time is the reported bug. NextCall's own plain-Enter sync is unreachable on this
            // path (it returns true here, above that block); ReplyTo re-asserts it at dispatch.
            SyncAdvancedLayoutTxFirst(dmsg, "Smart QSO Start capture (advanced UI)");
            return true;
        }

        // A station prepared from a spot (WsjtxClient.Spots.cs) goes onto Smart Mode the way a
        // station picked from the list does (TryCaptureSmartStart above) -- but it may not have
        // been heard yet. Its monitor then starts with nothing and waits for a live decode
        // before anything can be sent, as it does for a stale selection. If it IS in the list,
        // its decode is the seed, as for Enter. Null when taken; else why not.
        private string SmartWaitForSpot(string call)
        {
            if (string.IsNullOrEmpty(call)) return "No station is prepared.";
            if (IsSmartModeWaitingOn(call)) return $"Smart Mode is already waiting for {SC(call)}.";
            callDict.TryGetValue(call, out EnqueueDecodeMessage seed);
            _smartStart.SilenceThreshold = ctrl.smartStartSilencePeriods;
            _smartStart.BusySilenceThreshold = ctrl.smartStartBusyQuietPeriods;
            if (SmartStationCount > 0 && SmartModeMaxStations > 1)
            {
                if (SmartStationCount >= SmartModeMaxStations)
                {
                    Sounds?.PlaySoundEvent(ctrl.soundEnabled_SmartListFull, ctrl.soundFile_SmartListFull);
                    return Wording.Fill("Msg.SmartListFull", ("Call", SC(call)), ("Count", SmartStationCount.ToString()));
                }
                AddSmartStation(call, seed);
                return null;
            }
            _smartEscapeTookOne = false;
            _smartStart.Start(call, CurrentBandStr, mode, _directExpectedSessionToken);   // "Waiting to work ..."
            if (seed != null)
            {
                _smartStartSeeding = true;
                try { _smartStart.SeedSelectedDecode(seed, DateTime.UtcNow, myCall); }
                finally { _smartStartSeeding = false; }
            }
            TakeOffListForSmartMode(call);
            if (_smartStart.ConsumeReadyToStart())
                ArmPendingAutoStart(_smartStart);
            return null;
        }

        // ── Picks during a QSO wait in Smart Mode (operator, 2026-12-12, KF4CCG + KC1QXL) ───────
        // Options > Transmit > Smart Mode "Stations I pick during a QSO wait in Smart Mode". With
        // it ticked, a station picked during a QSO goes on Smart Mode's list instead of replacing
        // that QSO (a second pick used to drop the first: KG9UZM left after one report). A listed
        // station that calls us meanwhile is kept, not dropped, and its newest call to us is
        // answered when the QSO ends. A pick with no QSO going is answered at once, as before;
        // unticked, nothing changes. Calling CQ or not (operator, 2026-12-21: it was CQ only, and
        // a second clicked reply still replaced the QSO in progress).
        private bool HoldPicksForCq => ctrl.smartModeForCqPicks;

        // Listed stations that called us during another QSO, with their newest call to us.
        private readonly Dictionary<TargetMonitor, EnqueueDecodeMessage> _cqCallersHeld = new Dictionary<TargetMonitor, EnqueueDecodeMessage>();

        private TargetMonitor SmartMonitorFor(string call)
        {
            if (_smartStart.IsActive && string.Equals(_smartStart.TargetCall, call, StringComparison.OrdinalIgnoreCase)) return _smartStart;
            return _smartMore.FirstOrDefault(m => m.IsActive && string.Equals(m.TargetCall, call, StringComparison.OrdinalIgnoreCase));
        }

        // The operator's pick (Enter, Space, double-click -- never Alt+N's own choice) while
        // calling CQ during a QSO with another station: Smart Mode takes it. False: handled as before.
        private bool TryQueueCqPick(string call, EnqueueDecodeMessage dmsg)
        {
            if (!HoldPicksForCq || string.IsNullOrEmpty(call) || dmsg == null) return false;
            if (callInProg == null || string.Equals(callInProg, call, StringComparison.OrdinalIgnoreCase)) return false;
            DebugOutput($"{Time()} [SMART] {call} picked during the QSO with {callInProg} -- waits in Smart Mode");
            CaptureIntoSmartMode(call, dmsg);
            var m = SmartMonitorFor(call);
            if (m != null && dmsg.EffectiveSemantic(myCall).AddressedToMe
                && TargetMonitor.IsSelectionDecodeFresh(dmsg, mode, DateTime.UtcNow))
            {
                m.ConsumeEngagedWhileWaiting();   // the seed's own "addressed us": held below instead
                HoldCqCaller(m, dmsg);
            }
            return true;
        }

        private void HoldCqCaller(TargetMonitor m, EnqueueDecodeMessage enq)
        {
            if (enq != null && string.Equals(enq.EffectiveSemantic(myCall).From, m.TargetCall, StringComparison.OrdinalIgnoreCase))
            {
                if (!_cqCallersHeld.ContainsKey(m))
                    DebugOutput($"{Time()} [SMART] {m.TargetCall} called us during the QSO with {callInProg} -- answered when it ends");
                _cqCallersHeld[m] = enq;
            }
        }

        // At the end of every decode pass, before a parked Smart Mode start: once the QSO is over
        // and our closing 73 has gone, the earliest picked station that called us is answered,
        // if its call is still current and it has not turned to someone else. Returns its call.
        private string ServiceHeldCqCallers()
        {
            if (_cqCallersHeld.Count == 0) return null;
            foreach (var gone in _cqCallersHeld.Keys.Where(x => !x.IsActive).ToList()) _cqCallersHeld.Remove(gone);
            if (!HoldPicksForCq) { _cqCallersHeld.Clear(); return null; }   // Smart Mode's usual rules again
            if (callInProg != null || ClosingOverPending || _targetMonitorStartDispatching || _smartStart.AwaitingEngagement) return null;
            foreach (var m in _cqCallersHeld.Keys.OrderBy(x => x.ArmedAtUtc).ToList())
            {
                var d = _cqCallersHeld[m];
                _cqCallersHeld.Remove(m);
                if (m.BusyWithOther || !TargetMonitor.IsSelectionDecodeFresh(d, mode, DateTime.UtcNow))
                {
                    DebugOutput($"{Time()} [SMART] {m.TargetCall} is no longer calling us -- Smart Mode carries on with it");
                    continue;
                }
                ClearPendingAutoStart();   // a station answering us beats a call not yet gone out
                if (!MakeCurrent(m)) { _cqCallersHeld[m] = d; return null; }
                string answered = m.TargetCall;   // before the hand-off stops the monitor
                HandOffSmartStartWhileWaiting(d);
                return answered;
            }
            return null;
        }

        // ── Shared feed points, called from the Direct decode loop ──────────────────────────────

        // Called for every processed decode (WsjtxClient.Direct.cs), regardless of whether it
        // ends up in the reply queue -- Station Watch and Smart Start both need the full raw feed,
        // not just queued candidates.
        private void FeedTargetMonitors(EnqueueDecodeMessage enq, bool evenSlot)
        {
            if (_stationWatch.IsActive) _stationWatch.ObserveDecode(enq, evenSlot, myCall);
            if (_smartStart.IsActive)
            {
                _smartStart.ObserveDecode(enq, evenSlot, myCall);
                if (_smartStart.AwaitingEngagement)
                    ServiceSmartStartAwaitingEngagement(enq);
                else if (_smartStart.ConsumeEngagedWhileWaiting())
                {
                    if (HoldPicksForCq && callInProg != null
                        && !string.Equals(callInProg, _smartStart.TargetCall, StringComparison.OrdinalIgnoreCase))
                        HoldCqCaller(_smartStart, enq);   // calling CQ: kept until this QSO ends
                    else
                        HandOffSmartStartWhileWaiting(enq);
                }
                // A station whose turn is used up waits for the end of the pass, so one free in
                // the same period that is not goes first (FeedTargetMonitorsPeriodComplete).
                else if (!TurnUsedUp(_smartStart) && _smartStart.ConsumeReadyToStart())
                    ArmPendingAutoStart(_smartStart);
            }
            // The others on the list: watched the same way, after the current one (picked first,
            // called first when both are free).
            foreach (var m in _smartMore.ToArray())
            {
                if (!m.IsActive) { _smartMore.Remove(m); continue; }
                m.ObserveDecode(enq, evenSlot, myCall);
                if (m.ConsumeEngagedWhileWaiting())
                {
                    // A station answering us beats a call to another that has not gone out yet
                    // (2026-10-05: the one just left by SmartTurnSwitchAtPeriodEnd answering late).
                    if (callInProg == null && !_smartStart.AwaitingEngagement && !_targetMonitorStartDispatching)
                        ClearPendingAutoStart();
                    if (MakeCurrent(m)) HandOffSmartStartWhileWaiting(enq);
                    else if (HoldPicksForCq) HoldCqCaller(m, enq);   // calling CQ: kept until this QSO ends
                    else DropSmartStation(m, "called us during another QSO -- listed normally from now on");
                }
                else if (CanMakeCurrent && !TurnUsedUp(m) && m.ConsumeReadyToStart() && CallableNow(m) && MakeCurrent(m))
                    ArmPendingAutoStart(_smartStart);
            }
        }

        // Which call Smart Mode is on (operator, 2026-12-10): after each call to its station,
        // when Options > Transmit > Smart Mode "Announce each call attempt" is ticked -- every
        // Nth call, counted per station (TargetMonitor.TransmittedCallCount, the Repeat limit's
        // own count), so one station can be on 1 of 10 and another on 8 of 10.
        private void AnnounceSmartCallAttempt(int repeatLimit)
        {
            if (!ctrl.smartStartAnnounceAttempts) return;
            int attempt = _smartStart.TransmittedCallCount;
            int every = Math.Max(1, ctrl.smartStartAnnounceEvery);
            if (attempt <= 0 || attempt % every != 0) return;
            Notify?.Publish(new SmartStartCallAttemptEvent(SC(_smartStart.TargetCall), attempt, Math.Max(0, repeatLimit)));
        }

        // The same count for a station called with Smart Mode off (KF4CCG, 2026-12-15), when
        // Options > Transmit "Announce each call, Smart Mode off" is ticked: the count Jimmy gives
        // up by (discardCallCycleCount, calls in a row with no answer) out of the limit in use
        // (maxTxRepeat), so "call 10 of 10" is the last call. Smart Mode's own count is
        // AnnounceSmartCallAttempt; "Smart Mode off" is the same test LiveCounterValues uses.
        private void AnnounceManualCallAttempt()
        {
            if (!ctrl.manualCallAnnounceAttempts || _smartStart.IsActive) return;
            if (discardCallCycleCount <= 0 || string.IsNullOrEmpty(callInProg)) return;
            Notify?.Publish(new ManualCallAttemptEvent(SC(callInProg), discardCallCycleCount, Math.Max(0, maxTxRepeat)));
        }

        // ── Smart Mode's waiting list (operator, 2026-10-02) ───────────────────────────────────

        // Another station picked while Smart Mode already has one: watched alongside it.
        private void AddSmartStation(string call, EnqueueDecodeMessage dmsg)
        {
            int max = SmartModeMaxStations;
            if (SmartStationCount >= max)
            {
                if (!string.Equals(_smartFullRefused, call, StringComparison.OrdinalIgnoreCase))
                {
                    StatusView.ShowMessage(Wording.Fill("Msg.SmartListFull",
                        ("Call", SC(call)), ("Count", SmartStationCount.ToString())), false);
                    Sounds?.PlaySoundEvent(ctrl.soundEnabled_SmartListFull, ctrl.soundFile_SmartListFull);
                }
                _smartFullRefused = call;
                return;
            }
            _smartFullRefused = null;
            _smartEscapeTookOne = false;
            var m = new TargetMonitor(TargetPurpose.SmartStart)
            {
                SilenceThreshold = ctrl.smartStartSilencePeriods,
                BusySilenceThreshold = ctrl.smartStartBusyQuietPeriods,
            };
            m.Observed += HandleTargetObservation;
            _smartMore.Add(m);
            m.Start(call, CurrentBandStr, mode, _directExpectedSessionToken);   // "Also waiting for ..."
            DebugOutput($"{Time()} [SMART] {call} added to the waiting list ({SmartStationCount} waiting)");
            if (dmsg != null)   // null: taken from a spot, not heard yet (SmartWaitForSpot)
            {
                _smartStartSeeding = true;
                try { m.SeedSelectedDecode(dmsg, DateTime.UtcNow, myCall); }
                finally { _smartStartSeeding = false; }
            }
            TakeOffListForSmartMode(call);
            if (CanMakeCurrent && m.ConsumeReadyToStart() && CallableNow(m) && MakeCurrent(m))
                ArmPendingAutoStart(_smartStart);
        }

        // A station Smart Mode takes leaves the list at once (operator, 2026-10-02): kept there it
        // was counted again in the summary ("1 new DXCC" for 9H5TB, already waited for) and could
        // be picked twice. CallQueueStore keeps it out while Smart Mode has it; it is listed
        // normally again once Smart Mode lets it go. The status line is refreshed so the summary
        // is the truth now.
        private void TakeOffListForSmartMode(string call)
        {
            if (!callQueue.Contains(call)) return;
            _callQueueStore.RemoveCall(call);
            ShowStatus();
        }

        // Nothing is being worked or called, and no start is about to go out.
        private bool CanMakeCurrent => callInProg == null && !_smartStart.AwaitingEngagement && _pendingAutoStart == null;

        // Makes `m` the station worked first; the one it replaces goes back on the list in
        // picked order. False when a QSO or a call is under way.
        private bool MakeCurrent(TargetMonitor m)
        {
            if (ReferenceEquals(m, _smartStart)) return true;
            if (!CanMakeCurrent) return false;
            int i = _smartMore.IndexOf(m);
            if (i < 0) return false;
            _smartMore.RemoveAt(i);
            if (_smartStart.IsActive)
            {
                _smartMore.Add(_smartStart);
                _smartMore.Sort((a, b) => a.ArmedAtUtc.CompareTo(b.ArmedAtUtc));
            }
            _smartStart = m;
            m.BeginTurn();
            DebugOutput($"{Time()} [SMART] {m.TargetCall} is free first -- working it now{(_smartMore.Count > 0 ? "; still waiting for " + string.Join(", ", _smartMore.Select(x => x.TargetCall)) : "")}");
            return true;
        }

        // The current station is done (worked, given up, taken off): the next one on the list
        // becomes current once no QSO is running. Its own monitor already has all it has seen.
        private void PromoteNextIfIdle()
        {
            if (_smartStart.IsActive || _smartMore.Count == 0 || callInProg != null) return;
            _smartStart = _smartMore[0];
            _smartMore.RemoveAt(0);
            _smartStart.BeginTurn();
            DebugOutput($"{Time()} [SMART] now working toward {_smartStart.TargetCall}{(_smartMore.Count > 0 ? "; also waiting for " + string.Join(", ", _smartMore.Select(x => x.TargetCall)) : "")}");
            if (CanMakeCurrent && _smartStart.ConsumeReadyToStart()) ArmPendingAutoStart(_smartStart);
        }

        private void DropSmartStation(TargetMonitor m, string why)
        {
            DebugOutput($"{Time()} [SMART] {m.TargetCall} off the waiting list: {why}");
            m.Stop(announce: false);
            _smartMore.Remove(m);
        }

        private void StopSmartMore()
        {
            foreach (var m in _smartMore) m.Stop(announce: false);
            _smartMore.Clear();
            _smartFullRefused = null;
        }

        // Smart Mode's list (operator, 2026-10-05, HK3TY): a station whose turn is used up --
        // "Calls before trying another station" calls this turn, no answer.
        private bool TurnUsedUp(TargetMonitor m)
        {
            int turn = ctrl.smartStartCallsBeforeSwitch;
            return turn > 0 && m.CallsThisTurn >= turn;
        }

        // A listed station Smart Mode could call right now -- the same check the call itself
        // makes before it goes out. Only such a station is made the one worked first (operator,
        // 2026-10-05: ER1BF, unheard for minutes, was "free" after one quiet period, taken from
        // S79VU every minute, refused at the call and announced "still not heard" each time).
        private bool CallableNow(TargetMonitor m) =>
            m.RevalidateForAutoStart(DateTime.UtcNow, CurrentBandStr, mode, _directExpectedSessionToken, operatorOverride: false) == AutoStartCheck.Ok;

        // Smart Mode's list: the station being called has used up its turn, and another station
        // on the list is free right now -- stop calling it, the way a busy yield does (it stays
        // on the list; its Repeat Limit and time limit carry on), and call the free one. Decided
        // at the end of the receive period after our call (KJ5DQB, 2026-10-05: deciding when our
        // call ended and waiting a period missed a pileup station free for one slot only): an
        // answer to that call has had its period, and the other station's state is current.
        // Nobody else free: the calling goes on.
        private void SmartTurnSwitchAtPeriodEnd(bool weTransmittedThisSlot)
        {
            if (weTransmittedThisSlot || !_smartStart.IsActive || !_smartStart.AwaitingEngagement
                || _smartStart.EngagedUs || !TurnUsedUp(_smartStart)) return;
            var next = _smartMore.FirstOrDefault(m => m.IsActive && m.ReadyToStart && CallableNow(m));
            if (next == null) return;
            string target = _smartStart.TargetCall;
            DebugOutput($"{Time()} [SMART] {target} no answer after {_smartStart.CallsThisTurn} calls this turn -- trying {next.TargetCall}");
            if (string.Equals(callInProg, target, StringComparison.OrdinalIgnoreCase))
            {
                RequeueAbortedCall();   // while callInProg / replyDecode are still valid
                CancelQso();
                HaltAndDisableTx();
            }
            ClearPendingAutoStart();
            _smartStart.ReturnToWaiting();
            if (MakeCurrent(next)) ArmPendingAutoStart(_smartStart);
            ShowStatus();
            StatusView.ShowMessage(Wording.Fill("Msg.SmartTryingNext", ("Call", SC(target)), ("Next", SC(next.TargetCall))), false);
        }

        // Escape with more than one station going (operator, 2026-10-02): the first Escape stops
        // only the station being worked -- a QSO with someone else, or Smart Mode's current
        // station -- and the rest of Smart Mode's list keeps waiting; the next Escape stops it
        // all (the caller then does the ordinary full Escape). False = do the full Escape now.
        public bool EscapeOneStation(out string stopped, out string stillWaiting)
        {
            stopped = null;
            stillWaiting = null;
            bool otherQso = callInProg != null && !IsSmartModeWaitingOn(callInProg);
            int smart = SmartStationCount;
            if (_smartEscapeTookOne || smart == 0 || (smart == 1 && !otherQso)) return false;
            if (otherQso)
            {
                stopped = callInProg;
                RequeueAbortedCall();
                CancelQso();
                HaltAndDisableTx();
            }
            else
            {
                if (!_smartStart.IsActive) PromoteNextIfIdle();
                stopped = _smartStart.TargetCall;
                ClearPendingAutoStart();
                _smartStart.Stop(announce: false);   // off the list first, so a requeue lists it normally
                if (string.Equals(callInProg, stopped, StringComparison.OrdinalIgnoreCase))
                {
                    RequeueAbortedCall();
                    CancelQso();
                    HaltAndDisableTx();
                }
                PromoteNextIfIdle();
            }
            _smartEscapeTookOne = true;
            stillWaiting = string.Join(", ", new[] { _smartStart }.Concat(_smartMore)
                .Where(m => m.IsActive).Select(m => SC(m.TargetCall)));
            DebugOutput($"{Time()} [SMART] Escape: {stopped} stopped; still waiting for {stillWaiting}");
            stopped = SC(stopped);
            return true;
        }

        // -- Smart Mode stations window (operator, 2026-10-04) --------------------------------
        // One row per station Smart Mode is managing, current first, and what is going on with it.
        internal sealed class SmartStationRow
        {
            public string Call;       // as logged: the row's identity
            public string Shown;      // as the operator has callsigns shown and spoken
            public bool Current;
            public string Status;
            public string NotHeard;   // "" when it has been heard
            public string LastHeard;
            public string Calls;
            public string OnList;
        }

        internal List<SmartStationRow> SmartStationRows()
        {
            var rows = new List<SmartStationRow>();
            var now = DateTime.UtcNow;
            string Age(TimeSpan t) => t.TotalSeconds < 90 ? $"{Math.Max(0, (int)t.TotalSeconds)} seconds ago" : $"{(int)t.TotalMinutes} minutes ago";
            foreach (var m in new[] { _smartStart }.Concat(_smartMore))
            {
                if (m == null || !m.IsActive) continue;
                bool current = ReferenceEquals(m, _smartStart);
                bool calling = current && (m.AwaitingEngagement || string.Equals(callInProg, m.TargetCall, StringComparison.OrdinalIgnoreCase));
                string what = calling ? "calling"
                    : m.BusyWithOther && !string.IsNullOrEmpty(m.ApparentPeer) ? $"waiting, working {SC(m.ApparentPeer)}"
                    : "waiting";
                // While calling: unanswered calls against the not-heard limit. While waiting: quiet
                // periods (no limit applies then).
                string notHeard = calling
                    ? (m.TargetNotHeardStreak > 0 ? $"not heard {m.TargetNotHeardStreak} of {ctrl.smartStartMaxStandbyRounds} calls" : "")
                    : (m.SilenceCount > 0 ? $"not heard for {m.SilenceCount} {(m.SilenceCount == 1 ? "period" : "periods")}" : "");
                var d = m.LastUsableDecode;
                int limitMin = ctrl.smartStartTimeLimitMinutes;
                int onMin = (int)(now - m.ArmedAtUtc).TotalMinutes;
                rows.Add(new SmartStationRow
                {
                    Call = m.TargetCall,
                    Shown = SC(m.TargetCall),
                    Current = current,
                    Status = (current ? "current, " : "") + what,
                    NotHeard = notHeard,
                    LastHeard = d == null || m.LastUsableDecodeUtc == default ? "not heard yet"
                        : $"{Age(now - m.LastUsableDecodeUtc)}, {d.Message}",
                    Calls = $"{m.TransmittedCallCount} of {_configuredRepeatLimit}",
                    OnList = limitMin > 0 ? $"{onMin} of {limitMin} minutes" : $"{onMin} minutes",
                });
            }
            return rows;
        }

        // Being called right now: cancelling it stops the transmission.
        internal bool SmartStationBeingCalled(string call) =>
            _smartStart.IsActive && string.Equals(_smartStart.TargetCall, call, StringComparison.OrdinalIgnoreCase)
            && (_smartStart.AwaitingEngagement || string.Equals(callInProg, call, StringComparison.OrdinalIgnoreCase));

        // Cancel one station from the window. The current one: as the first Escape -- the call
        // stops at once and goes back to the ordinary list, and the next station is worked once
        // nothing is running. A waiting one: off the list; nothing on the air changes.
        internal bool CancelSmartStation(string call, out bool stoppedTx, out string stillWaiting)
        {
            stoppedTx = false;
            stillWaiting = null;
            if (string.IsNullOrEmpty(call)) return false;
            if (_smartStart.IsActive && string.Equals(_smartStart.TargetCall, call, StringComparison.OrdinalIgnoreCase))
            {
                ClearPendingAutoStart();
                _smartStart.Stop(announce: false);   // off the list first, so a requeue lists it normally
                if (string.Equals(callInProg, call, StringComparison.OrdinalIgnoreCase))
                {
                    RequeueAbortedCall();
                    CancelQso();
                    HaltAndDisableTx();
                    stoppedTx = true;
                }
                PromoteNextIfIdle();
            }
            else
            {
                var m = _smartMore.FirstOrDefault(x => string.Equals(x.TargetCall, call, StringComparison.OrdinalIgnoreCase));
                if (m == null) return false;
                DropSmartStation(m, "cancelled in the Smart Mode window");
            }
            DebugOutput($"{Time()} [SMART] {call} cancelled in the Smart Mode window{(stoppedTx ? "; transmission stopped" : "")}");
            stillWaiting = string.Join(", ", new[] { _smartStart }.Concat(_smartMore).Where(x => x.IsActive).Select(x => SC(x.TargetCall)));
            ShowStatus();
            return true;
        }

        // N4BP live-radio audit -- fix 4. The target addressed OUR callsign with a mid-exchange
        // report/reply while Smart Start was still WAITING (not yet in its own calling phase).
        // That IS engagement -- answer THIS exact decode now (identical to Enter on a to-us
        // decode), hand the contact to the normal QSO sequencer, and end Smart Start. This
        // bypasses the snapshot-finality deferral on purpose: the deferral exists to catch a
        // "target working someone else" straggler, and here the target is literally sending US a
        // report. Without this, the parked deferred auto-start could dispatch off a NEWER decode
        // (a fresh CQ from the target), replying with Tx1 grid instead of the roger -- exactly
        // what happened with N4BP's -06 on 2026-09-08.
        private void HandOffSmartStartWhileWaiting(EnqueueDecodeMessage enq)
        {
            string target = _smartStart.TargetCall;
            DebugOutput($"{Time()} [SMART] {target} addressed us while Smart Start was waiting -- answering now; normal QSO sequencing owns it");
            ClearPendingAutoStart();
            Notify?.Publish(new SmartStartEngagedEvent(SC(target), _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq()));
            if (_stationWatch.IsActive && string.Equals(_stationWatch.TargetCall, target, StringComparison.OrdinalIgnoreCase))
                StopStationWatch();
            RecordSmartStartHandoffOrigin(target);
            AdoptHandoffAsOperatorPick(target);
            if (callInProg == null && enq != null) RememberTargetCq(_smartStart);   // before Stop clears it
            _smartStart.Stop(announce: false);
            // Answer the target's actual to-us decode. If a contact is somehow already running
            // (an in-flight dispatch beat us here), leave it alone -- the sequencer owns it.
            if (callInProg == null && enq != null)
                ReplyTo(enq);
        }

        // Smart Start has dispatched its first call and is now CALLING the target (see
        // TargetMonitor.EnterAwaitingEngagement / WsjtxClient.ReplyTo). This runs after every
        // fresh decode while that phase is active:
        //   * the target addressed our callsign -> Smart Start is finished; the normal QSO
        //     sequencer already owns callInProg, so Smart Start just gets out of the way, OR
        //   * fresh activity shows the target working (or being worked by) another station
        //     before it answered us -> yield our call and stay armed for the same target.
        private void ServiceSmartStartAwaitingEngagement(EnqueueDecodeMessage enq)
        {
            if (_smartStart.EngagedUs)
            {
                string target = _smartStart.TargetCall;
                DebugOutput($"{Time()} [SMART] {target} answered our call -- Smart Start done; normal QSO sequencing owns it");
                // 2026-12-09 (KC1QXL / KO3B): an answer that is already a sign-off (RR73/RRR/73)
                // with no report sent to them is not the start of a QSO but its end, unlogged --
                // "answered you; normal QSO" was wrong. QsoNotLoggedNoReport says what happened.
                if (IsReportlessSignoffToUs(enq, target))
                    DebugOutput($"{spacer}[SMART] {target}'s answer is a sign-off with no report exchanged -- no takeover announcement");
                else
                    Notify?.Publish(new SmartStartEngagedEvent(SC(target), _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq()));
                // Decision (2026-09-07): the target has actually engaged us, so the normal QSO
                // sequencer now owns the contact. A Station Watch the operator set on this SAME
                // call stops here too, so routine QSO speech takes over cleanly -- matching the
                // manual-selection / Work-Watched-Station-Now handoff. (A watch on a DIFFERENT
                // call is untouched.)
                if (_stationWatch.IsActive && string.Equals(_stationWatch.TargetCall, target, StringComparison.OrdinalIgnoreCase))
                    StopStationWatch();
                RecordSmartStartHandoffOrigin(target);
                AdoptHandoffAsOperatorPick(target);
                _smartStart.Stop(announce: false);
                return;
            }
            if (_smartStart.BusyWithOther)
                YieldSmartStartToOtherQso();
        }

        // The target's decode to us is a sign-off (RR73/RRR/73) and no report has gone either
        // way: Nexus finishes such a contact with one 73 and does not log it (2026-12-09).
        private bool IsReportlessSignoffToUs(EnqueueDecodeMessage enq, string target)
        {
            if (enq == null || string.IsNullOrEmpty(target)) return false;
            var sem = enq.EffectiveSemantic(myCall);
            return sem != null
                && string.Equals(sem.From, target, StringComparison.OrdinalIgnoreCase)
                && string.Equals(sem.To, myCall, StringComparison.OrdinalIgnoreCase)
                && (sem.IsRr73 || sem.IsRrr || sem.Is73)
                && !sentReportList.Contains(target)
                && !RecdReport(target) && !RecdRogerReport(target);
        }

        // Operator, 2026-12-12: once a Smart Mode station answers, the contact is treated the
        // way a station the operator chose and replied to directly is (NextCall's own setup):
        // full Repeat limit ("Optimize throughput" never trims an operator's pick), Jimmy's
        // own give-up counter armed for this call (reset by every decode from them, as for a
        // click), its earlier timeouts forgotten, and the CQ auto-pause counters reset. Every
        // Smart Mode station is an operator pick (TryCaptureSmartStart / TryQueueCqPick run
        // only for operatorSelected). The calling phase never arms the counter, and Smart
        // Start stops right after this, so the two never count the same over.
        private void AdoptHandoffAsOperatorPick(string target)
        {
            _manualCallInProg = true;
            StartDiscardCall(target);
            ClearCallTimeout(target);
            DisableAutoFreqPause();
            UpdateMaxTxRepeat();
            DebugOutput($"{spacer}[SMART] {target}: handed off as an operator pick (full Repeat limit, give-up counter armed)");
        }

        // Remember that THIS contact originated under Smart Start, just before the monitor is
        // Stopped for the hand-off to the normal QSO sequencer. Carries the cumulative
        // Repeat-Limit calling-over count so a later resume (YieldActiveContactToOtherQso) does
        // not restart the operator's limit. callInProg is normally already this target here; the
        // marker is cleared in SetCallInProg the moment callInProg moves to anything else.
        private void RecordSmartStartHandoffOrigin(string target)
        {
            _smartStartHandoffCall = target;
            _smartStartHandoffCallCount = _smartStart.TransmittedCallCount;
            _smartLastHandedOffCall = target;
        }

        // Did the contact now being ceased by YieldActiveContactToOtherQso originate under Smart
        // Start (so Smart Start should RESUME ownership of the target rather than abandon it)?
        // Read BY THE CALLER before its teardown trio, because CancelQso -> SetCallInProg(null)
        // clears the _smartStartHandoffCall marker.
        private bool ShouldResumeSmartStartOnYield(string partner) =>
            ctrl.smartQsoStartEnabled
            && !string.IsNullOrEmpty(_smartStartHandoffCall)
            && string.Equals(_smartStartHandoffCall, partner, StringComparison.OrdinalIgnoreCase)
            && string.Equals(callInProg, partner, StringComparison.OrdinalIgnoreCase)
            // The operator armed Smart Start on a DIFFERENT target in the meantime -- never
            // clobber that.
            && (!_smartStart.IsActive
                || string.Equals(_smartStart.TargetCall, partner, StringComparison.OrdinalIgnoreCase));

        // Bring Smart Start back to armed/waiting on the SAME target after its hand-off QSO was
        // ceased (the target moved into a substantive report/R-report/RRR exchange with a third
        // station before completing with us). Carries the cumulative Repeat-Limit count so the
        // operator's limit is not restarted, and narrates it exactly as the calling-phase busy
        // yield does ("Standing by."). The next real decode re-establishes parity / busy state
        // through the normal feed; the existing Smart Start policy (CQ / RR73 / 73 opening,
        // report/RRR busy, silence fallback, target-answers-us hand-off, cumulative Repeat Limit)
        // then applies unchanged.
        private void ResumeSmartStartAfterHandoffYield(string target, int carriedCallCount)
        {
            ClearPendingAutoStart();
            _smartStart.ResumeAfterHandoff(target, CurrentBandStr, mode, _directExpectedSessionToken,
                carriedCallCount, ctrl.smartStartSilencePeriods);
            _smartStart.BusySilenceThreshold = ctrl.smartStartBusyQuietPeriods;
            Notify?.Publish(new SmartStartYieldedEvent(SC(target), _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq()));
            DebugOutput($"{Time()} [SMART] {target} moved to another station mid-QSO -- Smart Start resumes ownership (cumulative calls: {carriedCallCount})");
        }

        // The Smart Start target started/continued a QSO with someone else before answering us.
        // Cease our current call exactly the way Escape/Alt+H does (AbortContact's ordered
        // teardown, MINUS stopping any Station Watch), then drop Smart Start back to armed/
        // waiting for the SAME target. It resumes only on a genuine availability signal --
        // TargetMonitor keeps BusyWithOther set across a mere peer change, and only a target
        // CQ / 73 / RR73 / addressing-us decode clears it and re-signals readiness.
        private void YieldSmartStartToOtherQso()
        {
            string target = _smartStart.TargetCall;
            // Only unwind OUR OWN call to this exact target -- never touch an unrelated contact.
            if (!string.Equals(callInProg, target, StringComparison.OrdinalIgnoreCase))
            {
                _smartStart.ReturnToWaiting();
                return;
            }
            DebugOutput($"{Time()} [SMART] {target} is working another station before answering us -- ceasing our call, staying armed");
            RequeueAbortedCall();   // while callInProg / replyDecode are still valid
            CancelQso();            // clears QSO state + bumps _contactEpoch (in-flight REPLY can't re-commit)
            HaltAndDisableTx();     // HALT_TX + SET_TX_ENABLED 0
            ClearPendingAutoStart();
            _smartStart.ReturnToWaiting();
            ShowStatus();   // the line held to be spoken ("Sending ...") is replaced by the truth now
            // Hearing the target working another station is presence, not silence -- it does NOT
            // count against the consecutive target-not-heard limit (TargetMonitor already reset
            // that streak the moment this busy decode was ingested). Jimmy just yields and stays
            // armed, exactly as before.
            Notify?.Publish(new SmartStartYieldedEvent(SC(target), _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq()));
        }

        // Consecutive target-not-heard limit reached (reworked 2026-09-22 from the old "busy
        // dead-end" stand-down -- see TargetMonitor.NoteCallOverCompletedAndCheckNotHeardLimit for
        // exactly what counts). ctrl.smartStartMaxStandbyRounds completed calling-over
        // transmissions to this target went out in a row with NO live decode from the target at
        // all -- the target may be gone, or propagation may have changed. A SEPARATE terminal
        // policy from the Repeat Limit (which counts total calls regardless of whether the target
        // was ever heard) and the time limit below (purely wall-clock): a target that stays
        // audible but busy with someone else never trips this -- the Repeat Limit is the tool for
        // a hot pileup. Mirrors SmartStartRepeatLimitReached's own teardown; distinct wording so
        // the operator can tell the two apart.
        private void SmartStartNotHeardLimitReached()
        {
            string target = _smartStart.TargetCall;
            int limit = ctrl.smartStartMaxStandbyRounds;
            DebugOutput($"{Time()} [SMART] {target} not heard across {limit} consecutive calls -- disarming Smart Start");
            ClearPendingAutoStart();
            if (string.Equals(callInProg, target, StringComparison.OrdinalIgnoreCase))
            {
                RequeueAbortedCall();                       // while callInProg / replyDecode are still valid
                if (!transmitting) expiredCall = target;    // existing "<call> expired" operator status/announcement
                CancelQso();                                // clears QSO state + bumps _contactEpoch
                HaltAndDisableTx();                         // HALT_TX + SET_TX_ENABLED 0
            }
            _smartStart.Stop(announce: false);
            PromoteNextIfIdle();
            SayStationLeftSmartMode("Msg.SmartDroppedNotHeard", "Msg.SmartModeNotHeard", ("Call", SC(target)), ("Count", limit.ToString()));
        }

        // Operator request (2026-09-13): an absolute wall-clock backstop, independent of both the
        // Repeat Limit and the busy-churn cap above -- "so they know an hour later their radio
        // will not start trying to call the station," regardless of how many calls or busy-
        // declines happened along the way. ctrl.smartStartTimeLimitMinutes <= 0 means no limit
        // (default, and today's unchanged behavior). Mirrors SmartStartRepeatLimitReached's own
        // teardown exactly -- same halt/disarm sequence, different reason and wording so the
        // operator can tell the two apart.
        private void SmartStartTimeLimitReached()
        {
            string target = _smartStart.TargetCall;
            int limitMinutes = ctrl.smartStartTimeLimitMinutes;
            DebugOutput($"{Time()} [SMART] Time limit ({limitMinutes} min) reached for {target} -- no further calls, disarming Smart Start");
            ClearPendingAutoStart();
            if (string.Equals(callInProg, target, StringComparison.OrdinalIgnoreCase))
            {
                RequeueAbortedCall();                       // while callInProg / replyDecode are still valid
                if (!transmitting) expiredCall = target;    // existing "<call> expired" operator status/announcement
                CancelQso();                                // clears QSO state + bumps _contactEpoch
                HaltAndDisableTx();                         // HALT_TX + SET_TX_ENABLED 0
            }
            _smartStart.Stop(announce: false);
            PromoteNextIfIdle();
            string minuteWord = Wording.Get(limitMinutes == 1 ? "Msg.MinuteOne" : "Msg.MinuteMany");
            SayStationLeftSmartMode("Msg.SmartDroppedTimeLimit", "Msg.SmartModeTimeLimit",
                ("Minutes", limitMinutes.ToString()), ("MinuteWord", minuteWord), ("Call", SC(target)));
        }

        // The Smart Start Repeat Limit -- (int)ctrl.timeoutNumUpDown.Value, the operator's own
        // ordinary per-call limit -- has now been reached for the armed target across the whole
        // calling effort (initial call + repeated overs + calls after any busy yields), without
        // the target ever answering our callsign. Treat it exactly like an ordinary give-up:
        // unwind our own call to that target with the same Escape-style ordered teardown, surface
        // it through the EXISTING "<call> expired" status the ordinary Repeat Limit give-up
        // already uses (WsjtxClient.Display.cs), and disarm Smart Start completely so nothing can
        // transmit for it later. Called from DirectApplyStatus's transmitting-just-ended edge,
        // the same place DiscardCall() fires for an ordinary call.
        private void SmartStartRepeatLimitReached()
        {
            string target = _smartStart.TargetCall;
            int limit = (int)ctrl.timeoutNumUpDown.Value;
            DebugOutput($"{Time()} [SMART] Repeat limit ({limit}) reached for {target} -- no further calls, disarming Smart Start");
            ClearPendingAutoStart();
            if (string.Equals(callInProg, target, StringComparison.OrdinalIgnoreCase))
            {
                RequeueAbortedCall();                       // while callInProg / replyDecode are still valid
                if (!transmitting) expiredCall = target;    // existing "<call> expired" operator status/announcement
                CancelQso();                                // clears QSO state + bumps _contactEpoch
                HaltAndDisableTx();                         // HALT_TX + SET_TX_ENABLED 0
            }
            _smartStart.Stop(announce: false);
            PromoteNextIfIdle();
            // Concise terminal message so the operator knows the effort ended on the Repeat
            // Limit (counted calling overs only), distinct from the busy-churn stop above.
            SayStationLeftSmartMode("Msg.SmartDroppedRepeatLimit", "Msg.RepeatLimit", ("Count", limit.ToString()), ("Call", SC(target)));
        }

        // Called once per real, completed receive-period boundary (the exact same signal
        // Notify.OnPeriodBoundary() already uses -- WsjtxClient.Direct.cs's own slot-advance
        // detection). `weTransmittedThisSlot` is Jimmy's own `transmitting` flag at that moment.
        private void FeedTargetMonitorsPeriodComplete(ulong slot, bool evenSlot, bool weTransmittedThisSlot)
        {
            // Station Watch counts opportunities too (its own Work-Now freshness check reads
            // OpportunitiesSinceLiveEvidence) -- it just never signals an automatic start.
            if (_stationWatch.IsActive)
                _stationWatch.OnReceivePeriodComplete(slot, evenSlot, CurrentBandStr, mode, _directExpectedSessionToken, weTransmittedThisSlot);
            PromoteNextIfIdle();
            SmartTurnSwitchAtPeriodEnd(weTransmittedThisSlot);
            if (_smartStart.IsActive)
            {
                // Operator-configurable wall-clock backstop (2026-09-13) -- checked BEFORE the
                // ordinary readiness machinery below, and regardless of AwaitingEngagement, so it is
                // an absolute limit on the whole effort, not just the waiting phase. 0 = no limit.
                if (_smartStart.ExceedsTimeLimit(DateTime.UtcNow, ctrl.smartStartTimeLimitMinutes))
                    SmartStartTimeLimitReached();
                else
                {
                    _smartStart.OnReceivePeriodComplete(slot, evenSlot, CurrentBandStr, mode, _directExpectedSessionToken, weTransmittedThisSlot);
                    // While awaiting engagement (already calling) the readiness machinery is dormant --
                    // OnReceivePeriodComplete won't SignalReady, but gate the consume too for clarity.
                    // End of the pass: a used-up turn gives way to a listed station free now that
                    // is not (KJ5DQB, 2026-10-05: W4DXR, ignoring us, won every tie by being first).
                    if (!_smartStart.AwaitingEngagement
                        && (!TurnUsedUp(_smartStart) || !_smartMore.Any(x => x.IsActive && !TurnUsedUp(x) && x.ReadyToStart))
                        && _smartStart.ConsumeReadyToStart())
                        ArmPendingAutoStart(_smartStart);
                }
            }
            // The others on the list: same time limit and readiness, after the current one.
            // Stations whose turn is not used up are offered the free slot first.
            foreach (var m in _smartMore.OrderBy(x => TurnUsedUp(x)).ToArray())
            {
                if (m.ExceedsTimeLimit(DateTime.UtcNow, ctrl.smartStartTimeLimitMinutes))
                {
                    int limitMinutes = ctrl.smartStartTimeLimitMinutes;
                    string target = m.TargetCall;
                    DropSmartStation(m, $"time limit ({limitMinutes} min)");
                    SayStationLeftSmartMode("Msg.SmartDroppedTimeLimit", "Msg.SmartModeTimeLimit", ("Minutes", limitMinutes.ToString()),
                        ("MinuteWord", Wording.Get(limitMinutes == 1 ? "Msg.MinuteOne" : "Msg.MinuteMany")), ("Call", SC(target)));
                    continue;
                }
                m.OnReceivePeriodComplete(slot, evenSlot, CurrentBandStr, mode, _directExpectedSessionToken, weTransmittedThisSlot);
                if (CanMakeCurrent && m.ConsumeReadyToStart() && CallableNow(m) && MakeCurrent(m))
                    ArmPendingAutoStart(_smartStart);
            }
        }

        // Band or mode change, or a full session reset (ResetBandSession -- see its own comment):
        // stop Station Watch rather than leave a hidden dormant watch, and clear Smart Start's
        // monitoring/silence state. Both TargetMonitor instances independently no-op if not active.
        private void StopTargetMonitorsForContextChange()
        {
            ClearPendingAutoStart();
            if (_stationWatch.IsActive)
            {
                _stationWatch.Stop();
                Notify?.SetStationWatchActive(false);
            }
            _smartStart.Stop(announce: false);
            StopSmartMore();
        }

        // Escape / Alt+H: cancel any pending automatic start, but do NOT stop a receive-only
        // Station Watch (operator decision) -- only the explicit toggle hotkey stops that. Smart
        // Start has no persistent UI of its own, so its whole capture is dropped rather than risk
        // a later surprise transmission from stale readiness ("be careful not to allow Halt to
        // leave an actionable pending automatic start behind").
        public void CancelStationWatchPendingStart()
        {
            ClearPendingAutoStart();
            _stationWatch.CancelPendingStart();
            _smartStart.Stop(announce: false);
            StopSmartMore();
            _smartEscapeTookOne = false;
        }

        // N4BP live-radio audit -- fix 6. Escape / Alt+H (Controller.cs) capture this BEFORE
        // AbortContact() so, when nothing was transmitting (the Smart-Start-only-waiting case),
        // it can still give a short "Smart Mode stopped" confirmation -- the "Tx halted"
        // announcement is gated on HasActiveTxOrCycle, which is false while merely waiting.
        public bool SmartStartActive => _smartStart.IsActive || _pendingAutoStart != null || _smartMore.Count > 0;
        public string SmartStartTarget => _smartStart.TargetCall;

        // CAT loss / TX disabled: Smart Start becomes non-actionable and its silence count resets;
        // a receive-only Station Watch is untouched (it may continue decoding regardless).
        private void NotifyTargetMonitorsNonActionable()
        {
            ClearPendingAutoStart();
            _smartStart.OnSmartStartNonActionable();
            foreach (var m in _smartMore) m.OnSmartStartNonActionable();
        }

        // A call Smart Mode or Work Watched Station Now starts from the target's sign-off or report
        // (tail-ending) replies to THAT decode, so ReplyTo records no CQ for it -- only a reply to
        // the CQ itself does. The CQ the monitor heard is recorded here instead, the same way, so
        // the contact is known for what the station called: a "CQ POTA" contact is logged as POTA
        // and its park counted as worked today (KF4CCG, 2026-11-15: N4NJJ worked by tail-ending,
        // logged without POTA, then announced and called again at its next CQ POTA).
        private void RememberTargetCq(TargetMonitor monitor)
        {
            var cq = monitor?.LastCqDecode;
            if (cq == null || string.IsNullOrEmpty(monitor.TargetCall)) return;
            AddAllCallDict(monitor.TargetCall, cq);
        }

        // ── Deferred auto-start (snapshot-finality guard) ───────────────────────────────────────

        private void ArmPendingAutoStart(TargetMonitor monitor)
        {
            if (monitor?.LastUsableDecode == null) return;
            // A repeated "ready" for the monitor already parked here is a no-op -- the finality
            // countdown keeps running rather than restarting every silent opportunity (which
            // would defer the dispatch forever). The revalidation in RequestTargetMonitorStart
            // still runs against the very latest state when the countdown finally elapses.
            if (ReferenceEquals(_pendingAutoStart, monitor)) return;
            _pendingAutoStart = monitor;
            _pendingAutoStartPollsRemaining = PendingAutoStartFinalityPolls;
        }

        private bool _pendingAutoStartWaitLogged;

        private void ClearPendingAutoStart()
        {
            _pendingAutoStartWaitLogged = false;
            _pendingAutoStart = null;
            _pendingAutoStartPollsRemaining = 0;
        }

        // Called at the END of every DirectApplyDecodes pass (after that pass has ingested its
        // decodes and run the period-complete tick). Holds a parked auto-start for a few polls
        // so any late decode for the just-completed receive period is seen first, then dispatches
        // it through the one revalidating start gate -- which may still decline it.
        private void ServicePendingAutoStart()
        {
            if (_pendingAutoStart == null) return;
            if (!_pendingAutoStart.IsActive) { ClearPendingAutoStart(); return; }
            if (_pendingAutoStartPollsRemaining > 0) { _pendingAutoStartPollsRemaining--; return; }
            // Our closing 73 for the QSO just logged comes first (see _closingOverDueUntilUtc);
            // the start stays parked and goes once that over is done.
            if (ClosingOverPending)
            {
                if (!_pendingAutoStartWaitLogged)
                    DebugOutput($"{Time()} [SMART] {_pendingAutoStart.TargetCall}: waiting for our closing over to go out first");
                _pendingAutoStartWaitLogged = true;
                return;
            }
            _pendingAutoStartWaitLogged = false;
            TargetMonitor monitor = _pendingAutoStart;
            ClearPendingAutoStart();
            RequestTargetMonitorStart(monitor, operatorOverride: false);
        }

        // ── The one atomic, revalidating start-request gate ─────────────────────────────────────

        private void RequestTargetMonitorStart(TargetMonitor monitor, bool operatorOverride)
        {
            if (monitor?.LastUsableDecode == null) return;
            if (callInProg != null) return;                 // already mid-QSO -- never step on it
            if (_targetMonitorStartDispatching) return;      // one atomic gate; only one wins

            // 2.0.64 transmit-safety: revalidate against CURRENT band/mode/session right now.
            // Stale historical evidence, a context change, a target now working someone else, or
            // a receive-finality straggler that landed during the deferral window all decline
            // here rather than transmit.
            AutoStartCheck check = monitor.RevalidateForAutoStart(
                DateTime.UtcNow, CurrentBandStr, mode, _directExpectedSessionToken, operatorOverride);
            if (check != AutoStartCheck.Ok)
            {
                string why = AutoStartDeclineText(SC(monitor.TargetCall), check);
                if (operatorOverride)
                    StatusView.ShowMessage(why, false);
                else if (check == AutoStartCheck.TargetBusy)
                {
                    // A pre-transmit decline -- no calling-over went out this round, so it is not
                    // evidence one way or the other for the consecutive target-not-heard limit
                    // (that only counts COMPLETED calling-over transmissions, WsjtxClient.Direct.cs)
                    // -- and the decode that revealed the target busy already reset that streak via
                    // IngestTargetDecode, exactly as it would for a decode heard any other way.
                    Notify?.Publish(new SmartStartYieldedEvent(SC(monitor.TargetCall), monitor.ArmGeneration, monitor.AdvanceStateSeq()));
                }
                else
                {
                    // Stale or missing live evidence IS "not heard" to the operator -- the same one
                    // fact, through the same once-per-period / changes-only gate.
                    string phrase = (check == AutoStartCheck.StaleEvidence || check == AutoStartCheck.NoLiveEvidence)
                        ? NextQuietPhrase(monitor) : why;
                    if (phrase != null)
                        Notify?.Publish(new SmartStartWaitingEvent(SC(monitor.TargetCall), phrase,
                            armGeneration: monitor.ArmGeneration, stateSeq: monitor.AdvanceStateSeq()));
                }
                // Leave the monitor armed and watching -- a later fresh decode / cleared-busy
                // state can still start it; it simply did not fire this time.
                return;
            }

            _targetMonitorStartDispatching = true;
            try
            {
                Notify?.Publish(new SmartStartCallStartingEvent(SC(monitor.TargetCall), monitor.ArmGeneration, monitor.AdvanceStateSeq()));
                RememberTargetCq(monitor);
                ReplyTo(monitor.LastUsableDecode);
            }
            finally
            {
                _targetMonitorStartDispatching = false;
            }
        }

        private static string AutoStartDeclineText(string target, AutoStartCheck check)
        {
            switch (check)
            {
                case AutoStartCheck.TargetBusy:      return $"{target} is working another station";
                case AutoStartCheck.ContextChanged:  return $"Band or mode changed; not starting {target}";
                case AutoStartCheck.NoLiveEvidence:  return $"Waiting for a current decode from {target}";
                case AutoStartCheck.StaleEvidence:   return $"No recent decode from {target}; still watching";
                default:                             return $"No usable decode from {target} yet";
            }
        }

        // ── TargetObservation -> NotificationCenter ─────────────────────────────────────────────

        private void HandleTargetObservation(TargetObservation obs)
        {
            // ── Lifecycle: purpose-aware presentation ──────────────────────────────────────────
            // Only a real Station Watch publishes the "Watching X" / "Stopped watching X"
            // lifecycle line. Arming or dropping the Smart Start monitor must never leak through
            // it -- Smart Start has its own "Waiting to work X" line (SmartStartArmed), and its
            // teardown is covered by the engagement / yield / cancel paths.
            if (obs.Kind == TargetObservationKind.WatchStarted)
            {
                if (obs.Purpose == TargetPurpose.StationWatch)
                    Notify?.Publish(new StationWatchLifecycleEvent(NotificationEventType.StationWatchStarted, SC(obs.Target)));
                else if (IsOtherSmartStation(obs.Target))
                    StatusView.ShowMessage(Wording.Fill("Msg.SmartAlsoWaiting",
                        ("Call", SC(obs.Target)), ("Count", SmartStationCount.ToString())), false);
                else
                    Notify?.Publish(new SmartStartArmedEvent(SC(obs.Target), _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq()));
                return;
            }
            if (obs.Kind == TargetObservationKind.WatchStopped)
            {
                if (obs.Purpose == TargetPurpose.StationWatch)
                    Notify?.Publish(new StationWatchLifecycleEvent(NotificationEventType.StationWatchStopped, SC(obs.Target)));
                return;
            }

            // ── Smart Start: the small decision-support narration subset ───────────────────────
            if (obs.Purpose == TargetPurpose.SmartStart)
            {
                // The others on Smart Mode's list are watched quietly (operator, 2026-10-02).
                if (!IsOtherSmartStation(obs.Target)) HandleSmartStartObservation(obs);
                return;
            }

            // ── Station Watch: the fuller CQ/addressing/report/RRR/RR73/73/peer-observed family ─
            if (obs.Purpose != TargetPurpose.StationWatch) return;

            if (obs.Kind == TargetObservationKind.TargetAmbiguous)
            {
                Notify?.Publish(new StationWatchAmbiguousEvent(SC(obs.Target)));
                return;
            }

            // Shared target-activity unification (2026-09-11): every "target working ANOTHER
            // station" fact (including a bare CQ, which counts as "available") routes through
            // the SAME per-target gate Smart Start and the ordinary callInProg path use, so at
            // most one of the three ever narrates a given decode period's fact -- see
            // TargetActivityTracker.cs's own header. TargetAddressingUs is a different fact
            // entirely (the peer is US) and stays fully independent, ungated.
            bool isRepeat = false;
            if (obs.Kind != TargetObservationKind.TargetAddressingUs
                && !ShouldAnnounceTargetActivity(obs.Target, obs.Peer ?? "", obs.Kind, obs.Value ?? "", out isRepeat))
                return;

            string phrase = BuildActivityPhrase(obs);
            if (string.IsNullOrEmpty(phrase)) return;
            if (isRepeat) phrase = RepeatPhrase.Mark(phrase, SC(obs.Target), Wording.Get("Msg.Still"));
            Notify?.Publish(new StationWatchActivityEvent(phrase, SC(obs.Target), SC(obs.Peer), obs.Value, obs.Kind.ToString()));
        }

        // On Smart Mode's list but not the station being worked first.
        private bool IsOtherSmartStation(string target) =>
            !(_smartStart.IsActive && string.Equals(_smartStart.TargetCall, target, StringComparison.OrdinalIgnoreCase));

        // The ONE gate Smart Start, Station Watch, and the ordinary callInProg path (WsjtxClient.
        // cs's ProcessDecodeMsg) all submit the identical structured fact through, keyed on target
        // callsign + decode-period identity -- never on which context observed it. Returns true
        // exactly when the caller should still publish its OWN (context-selected) wording this
        // period; false means an identical fact already spoke this period (from any of the three
        // contexts), or "Repeat unchanged QSO activity each period" is off and nothing changed.
        private bool ShouldAnnounceTargetActivity(string target, string peer, TargetObservationKind kind, string rawValue) =>
            ShouldAnnounceTargetActivity(target, peer, kind, rawValue, out _);

        private bool ShouldAnnounceTargetActivity(string target, string peer, TargetObservationKind kind, string rawValue, out bool isRepeat)
        {
            isRepeat = false;
            if (string.IsNullOrEmpty(target)) return false;
            var fact = new TargetActivityFact(target, peer ?? "", kind, rawValue ?? "");
            var tracker = GetActivityTracker(target);
            bool announce = tracker.Evaluate(fact, _directLastSlotSeen,
                ctrl.Notifications.RepeatUnchangedTargetActivityEachPeriod) == TargetActivityDecision.Announce;
            isRepeat = announce && tracker.LastWasRepeat;
            return announce;
        }

        // ── "Not heard" narration (operator, 2026-10-02) ───────────────────────────────────────
        // One fact, said once per period at most: the target is not being heard. It used to be two
        // messages every period ("K2NKP not heard, 3 of 1." AND "No recent decode from K2NKP; still
        // watching"), with a confusing count. Now: "K2NKP not heard." when the quiet starts; then,
        // with "Repeat unchanged ... each period" on, "K2NKP still not heard." each period -- or,
        // with it off, nothing more until something changes (heard again, called, given up). The
        // count stays available as a field ({Progress}, {SilenceCount}) for those who want it.
        private string _quietRunTarget;
        private int _quietRunArm = -1;
        private ulong _quietRunSlot = ulong.MaxValue;
        private bool _quietRunSaid;

        // The phrase to say now for "target not heard", or null when nothing should be said.
        private string NextQuietPhrase(TargetMonitor monitor)
        {
            if (monitor?.TargetCall == null) return null;
            bool sameRun = _quietRunSaid && _quietRunArm == monitor.ArmGeneration
                && string.Equals(_quietRunTarget, monitor.TargetCall, StringComparison.OrdinalIgnoreCase);
            // Once per the station's own cycle -- two periods, as it sends in every other one
            // (operator, 2026-10-02: K7GPS "still not heard." then "not heard." 3 s later, each
            // cycle: the period ending and the start check just after it, one period apart).
            if (sameRun && _directLastSlotSeen >= _quietRunSlot && _directLastSlotSeen - _quietRunSlot < 2) return null;
            if (sameRun && !ctrl.Notifications.RepeatUnchangedTargetActivityEachPeriod) return null;  // changes only
            _quietRunTarget = monitor.TargetCall;
            _quietRunArm = monitor.ArmGeneration;
            _quietRunSlot = _directLastSlotSeen;
            _quietRunSaid = true;
            return Wording.Fill(sameRun ? "Msg.SmartStillNotHeard" : "Msg.SmartNotHeard", ("Call", SC(monitor.TargetCall)));
        }

        // What Smart Mode / Station Watch is doing, for the status line while no QSO is running
        // (operator, 2026-10-02: the line went blank while Smart Mode waited on LA6RJA). "" when
        // neither is working, or a QSO has the line (callInProg / the call is starting).
        internal string WatchStateClause()
        {
            if (callInProg != null) return "";
            // The just-logged QSO's closing 73 still going out (operator, 2026-10-05): "Waiting to
            // work W4DXR, not heard, Sending 73" read as a 73 to W4DXR. The line is that QSO's
            // until the over ends.
            if (_finishingCall != null && transmitting) return "";
            if (_smartStart.IsActive && !_smartStart.AwaitingEngagement)
            {
                string call = SC(_smartStart.TargetCall);
                string more = _smartMore.Count > 0 ? ", " + Wording.Fill("Status.SmartMore", ("Count", _smartMore.Count.ToString())) : "";
                if (_smartStart.BusyWithOther && !string.IsNullOrEmpty(_smartStart.ApparentPeer))
                    return Wording.Fill("Status.SmartBusy", ("Call", call), ("Peer", SC(_smartStart.ApparentPeer))) + more;
                if (_smartStart.SilenceCount > 0)
                    return Wording.Fill("Status.SmartQuiet", ("Call", call)) + more;
                return Wording.Fill("Status.SmartWaiting", ("Call", call)) + more;
            }
            if (_stationWatch.IsActive)
                return Wording.Fill("Status.Watching", ("Call", SC(_stationWatch.TargetCall)));
            return "";
        }

        // The target was heard: the next quiet is news again.
        private void EndQuietRun(string target)
        {
            if (string.Equals(_quietRunTarget, target, StringComparison.OrdinalIgnoreCase)) _quietRunSaid = false;
        }

        // Smart Start's own narration -- deliberately a SUBSET of what Station Watch reports:
        // just enough for the operator to follow Jimmy's decision while it waits on / calls a
        // captured target. The CQ/73/RR73 "target is now available" facts are conveyed by the
        // SmartStartTargetAvailable + SmartStartCallStarting decision events (raised elsewhere),
        // not a bare per-message line here; engagement is handled in
        // ServiceSmartStartAwaitingEngagement. What is left for this method is the "target is
        // busy with someone else" fact -- and even that is suppressed when a Station Watch is
        // ALSO running on the same call, so the richer Station Watch line is never doubled.
        private void HandleSmartStartObservation(TargetObservation obs)
        {
            // Only the station itself being heard ends a quiet run -- another station calling it
            // (OtherPartyObserved) is not hearing it (operator, 2026-10-02: AA4SS, busy with
            // callers, was "not heard." every period instead of "still not heard."). Nor is becoming
            // ready to call after the quiet periods -- a station actually heard raises its own
            // observation first (2026-10-02, K7GPS).
            if (obs.Kind != TargetObservationKind.SmartStartWaiting && obs.Kind != TargetObservationKind.OtherPartyObserved
                && obs.Kind != TargetObservationKind.SmartStartTargetAvailable)
                EndQuietRun(obs.Target);
            switch (obs.Kind)
            {
                case TargetObservationKind.SmartStartWaiting:
                    // N4BP live audit -- fix 3: concise, and only ever raised for a period the
                    // target was genuinely NOT heard (TargetMonitor's _targetHeardThisPeriod
                    // guard). `obs.Value` is "1 of 2" ... "2 of 2" (the operator's own silence
                    // setting -- the final period is now narrated too, operator policy rule 6).
                    {
                        string phrase = NextQuietPhrase(_smartStart);
                        if (phrase == null) return;
                        Notify?.Publish(new SmartStartWaitingEvent(
                            SC(obs.Target), phrase, obs.Value,
                            armGeneration: _smartStart.ArmGeneration, stateSeq: _smartStart.AdvanceStateSeq()));
                    }
                    return;
                case TargetObservationKind.SmartStartTargetAvailable:
                    // Operator policy (2026-09-08): no dispatch-sounding "appears available" from
                    // preliminary readiness. The factual opening narration (the target's CQ /
                    // RR73 / 73, or "not heard, N of M") plus "Calling {Target}." at the real
                    // dispatch is the truthful presentation; a separate "appears available" was
                    // premature (published before final revalidation) and could repeat while the
                    // same pending start was parked. Deliberately not published.
                    return;
            }

            bool stationWatchCoversSameTarget = _stationWatch.IsActive
                && string.Equals(_stationWatch.TargetCall, obs.Target, StringComparison.OrdinalIgnoreCase);
            if (stationWatchCoversSameTarget) return;   // the richer Station Watch line owns it -- never doubled

            // A report / reply whose peer is OUR OWN callsign is the target working US, not
            // another station. When Smart Start is WAITING, IngestTargetDecode routes that
            // straight to the engagement hand-off (HandOffSmartStartWhileWaiting) -- the
            // "answered you; normal QSO" line covers it and the normal QSO status shows the
            // report, so nothing is narrated here. During AwaitingEngagement,
            // ServiceSmartStartAwaitingEngagement owns it -- also nothing here.
            bool reportIsToUs = !string.IsNullOrEmpty(obs.Peer)
                && string.Equals(obs.Peer, myCall, StringComparison.OrdinalIgnoreCase);
            if (reportIsToUs) return;

            switch (obs.Kind)
            {
                case TargetObservationKind.TargetCq:
                    // Do NOT narrate "calling CQ" while this came from the Smart QSO Start SEED
                    // (the cached decode the operator just selected) -- it is not a fresh
                    // on-air CQ. A CQ decoded AFTER activation arrives via the live feed
                    // (ObserveDecode), where _smartStartSeeding is false, and still announces.
                    if (_smartStartSeeding) return;
                    // Already calling this station: the QSO line says "X calling CQ" now, and a
                    // separate narration would come AFTER "Calling X." -- the wrong order.
                    if (string.Equals(callInProg, obs.Target, StringComparison.OrdinalIgnoreCase)
                        || _smartStart.AwaitingEngagement) return;
                    // Operator policy rule 1: a CQ from the target is the opening. Narrate the
                    // fact ("N4BP calling CQ.") -- "Calling {Target}." follows at dispatch. Gated
                    // through the shared target-activity tracker (2026-09-11) -- see
                    // ShouldAnnounceTargetActivity's own comment -- so a target that keeps CQing
                    // without hearing us, or that Station Watch/the ordinary path already
                    // narrated this period, is not re-announced.
                    if (!ShouldAnnounceTargetActivity(obs.Target, "", TargetObservationKind.TargetCq, "", out bool cqRepeat)) return;
                    var cqEvt = SmartStartTargetBusyEvent.Cq(SC(obs.Target), _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq());
                    Notify?.Publish(cqRepeat ? cqEvt.AsRepeat(Wording.Get("Msg.Still")) : cqEvt);
                    return;
                case TargetObservationKind.TargetAddressingOther:
                case TargetObservationKind.TargetReport:
                case TargetObservationKind.TargetRReport:
                case TargetObservationKind.TargetRrr:
                case TargetObservationKind.TargetRr73:
                case TargetObservationKind.Target73:
                case TargetObservationKind.OtherPartyObserved:
                    // The decoded FT8 fact about what the target is doing -- "N4BP working KZ4MW,
                    // -15." / "N4BP working KZ4MW, RR73." etc. (no translated state like
                    // "finishing"). Gated
                    // through the shared target-activity tracker so a peer/report/kind change
                    // always re-announces, an unchanged fact repeats at most once per applicable
                    // period (or never, per the operator's setting), and Station Watch / the
                    // ordinary otherStr path never double up on the identical fact.
                    if (!ShouldAnnounceTargetActivity(obs.Target, obs.Peer ?? "", obs.Kind, obs.Value ?? "", out bool busyRepeat)) return;
                    var busyEvt = new SmartStartTargetBusyEvent(
                        SC(obs.Target), SC(obs.Peer ?? ""), SpokenReport(obs.Value),
                        _smartStart.ArmGeneration, _smartStart.AdvanceStateSeq());
                    Notify?.Publish(busyRepeat ? busyEvt.AsRepeat(Wording.Get("Msg.Still")) : busyEvt);
                    return;
            }
        }

        // Natural spoken phrasing -- no S/R shorthand, no "report" filler word (spec). Only what
        // TargetMonitor actually classified; nothing here invents content beyond what Observed
        // already carries. Instance method (not static) so it can apply the "Space callsigns and
        // grids" preference via SC() -- obs.Target/obs.Peer come from TargetMonitor, which is
        // deliberately presentation-agnostic and always raw/unspaced.
        private string BuildActivityPhrase(TargetObservation obs)
        {
            string target = SC(obs.Target);
            string peer = SC(obs.Peer);
            switch (obs.Kind)
            {
                case TargetObservationKind.TargetCq:
                    return $"{target} CQ.";
                case TargetObservationKind.TargetAddressingUs:
                    return $"{target} calling you.";
                case TargetObservationKind.TargetAddressingOther:
                    return $"{target} working {peer}.";
                case TargetObservationKind.TargetReport:
                case TargetObservationKind.TargetRReport:
                    return $"{target} working {peer}, {SpokenReport(obs.Value)}.";
                case TargetObservationKind.TargetRrr:
                    return $"{target} RRR.";
                case TargetObservationKind.TargetRr73:
                    return $"{target} RR73.";
                case TargetObservationKind.Target73:
                    return $"{target} 73.";
                case TargetObservationKind.OtherPartyObserved:
                    return $"{peer} {SpokenReport(obs.Value)}.";
                default:
                    return null;
            }
        }

        // "-08" -> "minus 8", "+12" -> "plus 12", "R-05" -> "R minus 5". Anything that isn't a
        // report/R-report shape (RRR/RR73/73/a grid/free text) is returned unchanged -- it already
        // reads naturally as-is.
        private static string SpokenReport(string payload)
        {
            if (string.IsNullOrEmpty(payload)) return payload ?? "";
            bool rogered = payload.Length > 2 && payload[0] == 'R' && (payload[1] == '+' || payload[1] == '-');
            string core = rogered ? payload.Substring(1) : payload;
            if (core.Length < 2 || (core[0] != '+' && core[0] != '-')) return payload;
            string digits = core.Substring(1).TrimStart('0');
            if (digits.Length == 0) digits = "0";
            if (!digits.All(char.IsDigit)) return payload;
            string word = core[0] == '-' ? "minus" : "plus";
            return rogered ? $"R {word} {digits}" : $"{word} {digits}";
        }
    }
}
