using System.Collections.Generic;

namespace WSJTX_Controller
{
    // The single, code-only source of truth for every notification type's default policy --
    // authoritative regardless of INI state. NotificationSettings.LoadFromIni starts from a
    // Clone() of each entry here and only overlays what the INI actually contains, so a type
    // with no INI keys at all (every type, on a fresh install; any NEW type added in a future
    // Jimmy version, forever, until an operator chooses to override it) behaves exactly as
    // defined here with zero required migration.
    //
    // Wave 1 templates/priorities are copied verbatim from the exact wording/sound bool at each
    // existing call site being migrated (see the plan's "Migration slice" section) -- this wave
    // is meant to be inaudibly different from today's behavior. Wave 2 templates are new speech
    // (see WsjtxClient.cs's SetCallInProg/ProcessTxStart and Awards/AwardTagger.cs's
    // CheckAwardAlert) and are not wired to any call site yet.
    public static class NotificationDefaults
    {
        public static readonly Dictionary<NotificationEventType, NotificationPolicy> Policies =
            new Dictionary<NotificationEventType, NotificationPolicy>
        {
            // Routine-status wording rows (2026-09-04). NOT published -- WsjtxClient.ShowStatus
            // formats each of these as a CLAUSE of the one routine RX/TX/QSO status line from
            // its Template. The default templates below reproduce today's exact woven wording;
            // SpeakWhen / Condition on these rows are ignored (the line's timing follows the
            // global "Routine status speech" controls). Enabled=false drops the clause.

            // The idle "N available stations" summary line. The default template composes to
            // byte-identically what ShowStatus builds today. See ReceiveCycleSummaryEvent /
            // NotificationVariableRegistry for what each token expands to.
            [NotificationEventType.ReceiveCycleSummary] = new NotificationPolicy
            {
                Enabled = true,
                // 2026-09-05: just the counts now. The state verb and the operating-mode
                // descriptor became their own rows (ReceiveStateSummary / OperatingModeSummary)
                // so each can be turned off or retimed on its own -- ShowStatus composes all
                // three (plus any beginner prompt hint) back into ONE utterance, so the default
                // spoken line is unchanged: "Receiving, no available stations, Listen mode."
                Template = "{AvailableCount} {Stations}{ToYou}{NewDxcc}{NewGrid}{AlwaysWanted}{Wanted}{Pota}{Sota}{Awards}",
                // Batched to the end of the receive-decode pass, coalesced to the latest count --
                // the same cadence ShowStatus has always used for this summary so it doesn't
                // announce "3 available" then "19 available" seconds apart.
                SpeakWhen = SpeakWhen.AfterRx,
                Condition = SpeakCondition.Always,
            },

            // The same summary while Jimmy is calling CQ (2026-10-02, operator): by default only
            // who is calling you -- the listening counts are not a CQ caller's news. Any summary
            // field can be added; the timing follows ReceiveCycleSummary's.
            [NotificationEventType.ReceiveCycleSummaryCq] = new NotificationPolicy
            {
                Enabled = true,
                Template = "{ToYou}",
                SpeakWhen = SpeakWhen.AfterRx,
                Condition = SpeakCondition.Always,
            },

            // The state verb of the idle receive line. Default template = the bare word, so it
            // composes to byte-identically today's line; Enabled=false removes "Receiving" /
            // "Transmitting" from BOTH the spoken utterance and the visible status line.
            [NotificationEventType.ReceiveStateSummary] = new NotificationPolicy
            {
                Enabled = true,
                Template = "{State}",
                SpeakWhen = SpeakWhen.AfterRx,
                Condition = SpeakCondition.Always,
            },

            // The operating-mode descriptor of the idle receive line ("Listen mode" / "CQ mode",
            // plus ", FT4" on FT4). Default template composes to today's exact phrase;
            // Enabled=false removes it from the utterance and the visible line.
            [NotificationEventType.OperatingModeSummary] = new NotificationPolicy
            {
                Enabled = true,
                Template = "{Mode} mode{SubMode}",
                SpeakWhen = SpeakWhen.AfterRx,
                Condition = SpeakCondition.Always,
            },

            // The advanced-call-layout side name ("RX1" / "TX2") of the idle receive line. Split
            // out of the counts clause 2026-09-05 so the operator can word it, and role-scope it
            // (Options > Notifications > Global speech behaviour: "Receive side name"), on its
            // own. Same AfterRx cadence as the count so the two coalesce into one utterance;
            // default "{Side}" + Both scope reproduces today's "RX1, N available stations" line.
            [NotificationEventType.ReceiveSideId] = new NotificationPolicy
            {
                Enabled = true,
                Template = "{Side}",
                SpeakWhen = SpeakWhen.AfterRx,
                Condition = SpeakCondition.Always,
            },

            // Clean semantic phrases -- NO leading/trailing structural punctuation. ShowStatus
            // adds the ", " separators when it weaves them into the visible line; the composer
            // (SpeechCoordinator.Compose) re-joins them naturally for speech, so each also reads
            // correctly when the operator retimes it to speak on its own boundary
            // ("K4YT logged.", "sending 73.").

            // Shown when Jimmy starts answering a station.
            [NotificationEventType.QsoStarted] = new NotificationPolicy
            {
                Enabled = true,
                Template = "Working {Callsign}, replying.",
            },

            // The moment a QSO is logged.
            [NotificationEventType.QsoCompleted] = new NotificationPolicy
            {
                Enabled = true,
                Template = "{Callsign} logged",
            },

            // What is going out on this transmission.
            [NotificationEventType.TxMessageChanged] = new NotificationPolicy
            {
                Enabled = true,
                Template = "sending {Message}",
            },

            // The "received R minus 12, previous R R 7 3" QSO-progress detail. {Received} is a
            // pre-built clean phrase (formatter code, like AwardsNeeded's AwardSummary) covering
            // received + previous together; the default template just speaks it. Enabled=false
            // drops it.
            [NotificationEventType.ReceivedReply] = new NotificationPolicy
            {
                Enabled = true,
                Template = "{Received}",
            },

            // Appended when several receive periods pass with nothing decoded.
            [NotificationEventType.NoDecodeWarning] = new NotificationPolicy
            {
                Enabled = true,
                Template = "no decodes, check time, frequency, audio in",
            },

            // Wave 2 (not yet wired to a call site). RepeatSeconds/ThrottleMilliseconds
            // deliberately independent of AwardTagger's own 30s sound cooldown
            // (WsjtxClient.AwardAlertCooldownSecs) -- see Awards/AwardTagger.cs's
            // CheckAwardAlert call site comment once wired. Timing=NextPeriodBoundary +
            // DeferWhileTransmitting=true: this is exactly the "batch, don't interrupt" case --
            // ShowStatus()'s own existing routine "needed" summary already proves this is the
            // right cadence for award info (see the notification-consolidation history in
            // WsjtxClient.Display.cs), so a future wiring of this event should behave the same
            // way, not compete with it.
            [NotificationEventType.AwardsNeeded] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 60,
                ThrottleMilliseconds = 3000,
                Template = "{Callsign}, {AwardSummary}",
                // "Batch, don't interrupt" -- SpeakWhen.AfterRx, spoken once the receive cycle's
                // decodes are in, coalescing to the latest during a pileup. (Equivalent to the
                // old NextPeriodBoundary + DeferWhileTransmitting=true.)
                SpeakWhen = SpeakWhen.AfterRx,
                Timing = NotificationTiming.NextPeriodBoundary,
                DeferWhileTransmitting = true,
            },

            // Wave 1. Originally matched WsjtxClient.Protocol.cs's classic-UDP-path
            // HeartbeatNotRecd wording (ShowMessage("WSJT-X disconnected", false)) -- that
            // handler was removed in the 2026-08-18 Direct-only cutover. The live publisher today
            // is WsjtxClient.Direct.cs's DirectHandlePollFailure (three consecutive failed
            // SNAPSHOT polls to the native engine's own control port) -- Codex Audit 02 finding,
            // 2026-08-21: "WSJT-X disconnected" was actively misleading (nothing named WSJT-X is
            // involved in a Direct-mode disconnect), corrected to match what actually happens.
            // The accompanying Sounds.PlaySoundEvent(soundEnabled_Disconnected, ...) stays
            // untouched, called independently at the same site.
            [NotificationEventType.ConnectionLost] = new NotificationPolicy
            {
                Enabled = true,
                // Item 1: three consecutive failed SNAPSHOT polls -- the engine is unreachable.
                // Critical so it is never held behind routine RX/TX speech.
                Priority = NotificationPriority.Critical,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                Template = "Native engine disconnected",
            },

            // Wave 1. Matches the shape already shared by every existing error ShowMessage call
            // site (Controller.cs: "Radio: {LastError}" sound:false, "Radio CAT link lost:
            // {LastError}" sound:true, etc.) -- kept as one type with {Source}/{Detail} tokens
            // rather than one enum member per error source, since sources are open-ended
            // (today: radio CAT, native engine, audio level, logbook sync -- more later) and
            // splitting them would fight the "new types need no INI migration" goal. Priority
            // here is the policy DEFAULT for ErrorSeverity.Warning; NotificationCenter.Publish
            // additionally forces Important (a beep) for ErrorSeverity.Error regardless of this
            // policy value -- see its own comment -- which is what lets both existing call
            // sites (one sound:false, one sound:true) migrate with their exact existing
            // behavior preserved under a single shared policy.
            [NotificationEventType.ErrorWarning] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                Template = "{Source}: {Detail}",
            },

            // Added 2026-08-12: reuses WsjtxClient.BandAudio.cs's existing timeOffset/
            // maxTimeOffset (already governed the pre-existing ShowStatus() "check clock time"
            // text) -- see CalcAvgTimeOffset's own comment for the transition-gate that keeps
            // this from firing every period while the clock stays bad. Immediate/Important:
            // operationally significant (a bad clock silently costs missed decodes/QSOs on
            // BOTH FT8 and FT4), matching every other Important type's own precedent of not
            // deferring for something worth interrupting for. RepeatSeconds=60 is a flap-guard
            // backstop, not the primary anti-chatter mechanism (that's the transition gate
            // itself) -- see ClockOutOfSyncEvent's own comment.
            [NotificationEventType.ClockOutOfSync] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Important,
                RepeatSeconds = 60,
                ThrottleMilliseconds = 0,
                Template = "Computer clock is out of sync, offset {ClockOffset} seconds.",
                Timing = NotificationTiming.Immediate,
                DeferWhileTransmitting = false,
                // A lasting state: stays at the front of the status line until ClockSynced.
                StayOnStatusLine = true,
            },

            // Companion recovery notice -- independently enable/disable-able (the operator
            // requirement: "optionally publish"), off the SAME transition gate.
            [NotificationEventType.ClockSynced] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 60,
                ThrottleMilliseconds = 0,
                Template = "Computer clock timing is back within range.",
                Timing = NotificationTiming.Immediate,
                DeferWhileTransmitting = false,
            },

            // Added 2026-08-19 (notification-system-consistency pass): recovery companion to
            // the "Radio CAT link lost" ErrorWarningEvent (WsjtxClient.Direct.cs's
            // DirectApplyStatus, since 2026-08-20 -- originally Controller.cs's
            // radioPollTimer_Tick), which was already wired. Normal priority (not Important) -- a recovery is
            // reassuring news, not something that needs to interrupt/beep the way the loss
            // itself does, matching ClockSynced's own Normal-priority precedent for its
            // recovery counterpart.
            [NotificationEventType.RadioCatRecovered] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                // Reworded 2026-09-02 (2.0.58 CAT-notification pass): "restored" reads as the
                // clean counterpart to "lost" below. {TransmitNote} (Nexus 1.24, 2026-11-12):
                // " Transmit is off. Press ... to transmit again." while Nexus still holds
                // transmit off for the outage; empty otherwise.
                Template = "Radio CAT link restored.{TransmitNote}",
            },

            // Nexus 1.24 (2026-11-12): Nexus turned transmit off once, after the over in progress,
            // because the radio stopped answering CAT. Important: the operator must know transmit
            // will not come back on its own.
            [NotificationEventType.TransmitOffCat] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Important,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                Template = "Transmit off, the radio stopped answering CAT. {HowToResume}",
            },

            // Nexus 1.25 (2026-11-20): the computer could not finish a JTDX decode in time, so
            // Nexus lowered the preset for this session. Said once per step.
            [NotificationEventType.DecoderSteppedDown] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                Template = "Decoding running late.{Change}",
            },

            // 2026-12-09 (KC1QXL / KO3B): the station signed off before any signal report was
            // exchanged. Nexus sends its 73 and does not log such a contact; Jimmy says so once.
            [NotificationEventType.QsoNotLoggedNoReport] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                Template = "{Callsign} signed off with no report; not logged.",
            },

            // Added 2026-09-02 (2.0.58): the rig's CAT link going down, as its own typed event
            // instead of a generic ErrorWarningEvent carrying Nexus/Hamlib's raw cat_detail
            // ("RPRT -20", escaped newlines, rigctld backend wording) straight into speech.
            // Important (the audible cue + off-focus UIA alert), matching the ErrorSeverity.Error
            // this replaces at the WsjtxClient.Direct.cs DirectApplyStatus call site. The default
            // wording is concise and rig-brand-neutral, built from the CONFIGURED connection
            // (COM port / baud) via the {Connection} phrase -- the full cat_detail stays in the
            // diagnostic log and is still available as {Detail} for a hand-edited template.
            [NotificationEventType.RadioCatLost] = new NotificationPolicy
            {
                Enabled = true,
                // Item 1: the operator's radio has effectively gone dark -- Critical, spoken at
                // once regardless of any configured SpeakWhen on other notification types.
                Priority = NotificationPriority.Critical,
                RepeatSeconds = 0,
                ThrottleMilliseconds = 0,
                Template = "Radio CAT link lost. The radio{Connection} is not responding. " +
                           "Check that the radio is on and the CAT connection is available.",
            },

            // Added 2026-09-04 for WSJT-X resuming a call by itself. Nexus never does, so nothing
            // raises it now (2026-12-27); kept so saved settings and Options stay. Important (audible cue /
            // off-focus alert) because a blind operator needs to know transmission restarted on
            // its own; spoken immediately, whether or not other routine speech is pending, but
            // NOT Critical -- it is not a safety fault. Only ever fires with a QSO in progress.
            // Space weather (2026-11-09): once per watch / flare / proton event (SpaceWeatherAlerts),
            // never over a decode -- after the receive period. On by default (operator decision).
            [NotificationEventType.SpaceWeatherStormWatch] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Geomagnetic storm watch, {Level}, {When}.",
                SpeakWhen = SpeakWhen.AfterRx,
            },
            [NotificationEventType.SpaceWeatherFlare] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Class} solar flare, {Effect}, until about {Until}.",
                SpeakWhen = SpeakWhen.AfterRx,
            },
            [NotificationEventType.SpaceWeatherProtons] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Solar proton event, {Level}, polar paths absorbed.",
                SpeakWhen = SpeakWhen.AfterRx,
            },
            // WSPR (2026-12-22): once per new station per band, in the WSPR window.
            [NotificationEventType.WsprHeard] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "WSPR heard {Call}, {Distance}, {Snr}.",
            },
            // The chat window (2026-12-23): received text as it is read out, never joined with
            // anything older or repeated.
            [NotificationEventType.ChatText] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Text}",
            },

            [NotificationEventType.AutoTxResume] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Important,
                RepeatSeconds = 5,
                ThrottleMilliseconds = 0,
                Template = "Resumed calling {Callsign} automatically.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },

            // ── Station Watch / Smart QSO Start (2.0.63) ────────────────────────────────────
            [NotificationEventType.StationWatchStarted] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Watching {Target}.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            [NotificationEventType.StationWatchStopped] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Stopped watching {Target}.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            // One generic activity type for the CQ/addressing/report/RRR/RR73/73/peer-observed
            // family -- {Phrase} is TargetMonitor's own already-worded natural phrase for the
            // observation ("K4YT working W1ABC, minus 8.", "K4YT RR73.", "W1ABC 73."); {Target}/
            // {Peer}/{Value}/{Kind} are also available for an operator who wants their own wording.
            [NotificationEventType.StationWatchActivity] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Phrase}",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
                // 2026-09-11 target-activity unification: this type can now carry "unchanged
                // repeat" traffic gated by the shared TargetActivityTracker (see
                // WsjtxClient.ShouldAnnounceTargetActivity). LatestOnly here is a correctness net
                // for an operator who reconfigures SpeakWhen away from Now (a boundary-held
                // occurrence then correctly replaces a stale still-pending one instead of queuing
                // behind it) -- at the SHIPPED Now default it has no effect: Now submissions never
                // reach the _pendingNotifications bucket LatestOnly's dedupKey affects. Unlike
                // SmartStartTargetBusy below, this type carries no SmartStartCorrelation, so it has
                // no StateSeq fallback either -- a genuine change arriving within the SAME still-open
                // Now-batch window as a stale unchanged repeat would compose alongside it rather
                // than superseding it. Not fixed: that race needs two DECODE EVENTS for the
                // identical target inside one batch's own quiet/ceiling window, hard-capped at
                // notificationJoinMaxMs<=5000ms (NotificationSettings.MaxJoinMaxMs) -- shorter than
                // any supported real T/R period, so real FT8/FT4 decode cadence cannot reach it.
                // See NotificationSettings.LoadFromIni's own migration note for the persisted-value
                // migration this default change needed.
                StatusDelivery = NotificationStatusDelivery.LatestOnly,
            },
            // Heard the watched target, but the payload didn't parse into a known form --
            // history/status only by default (Enabled so it still shows in Notification History
            // and the visible status line; Condition.Never so it is not spoken unless the
            // operator opts in).
            [NotificationEventType.StationWatchAmbiguous] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Target}, unclear.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Never,
            },
            // The repetitive "still waiting" progress nudge -- speech OFF by default (it fires
            // once per silent receive opportunity and would be chatty); still visible/recorded
            // so the operator can check progress without turning speech on for it. {Phrase} is a
            // full sentence built at the call site.
            [NotificationEventType.SmartStartWaiting] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Phrase}",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Never,
            },
            // Smart Start narration pass (2026-09-07): meaningful state changes speak by
            // default so the operator is never left wondering whether Jimmy is still working on
            // a captured target -- but only ONE concise line per real state change, and all
            // fully reconfigurable (including Condition = Never) in Options > Notifications.
            [NotificationEventType.SmartStartArmed] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Waiting to work {Target}.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            // The target is mid-exchange with (or being called by) someone else. Default wording
            // (N4BP live-radio audit, 2026-09-08) is the decoded FT8 fact -- "{Phrase}" renders
            // "X working Y, minus 8." / "X working Y, RR73." / "X working Y." / "X working
            // another station." depending on what was decoded. DedupKey folds in the peer, so a
            // move to a NEW station re-announces immediately; RepeatSeconds still collapses
            // several decodes for the SAME peer in one exchange down to one line.
            [NotificationEventType.SmartStartTargetBusy] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                // 2026-09-11 target-activity unification: the wall-clock RepeatSeconds fold is
                // superseded by the shared TargetActivityTracker's period-based repeat gate (see
                // WsjtxClient.ShouldAnnounceTargetActivity) -- a peer/report/kind change always
                // announces regardless of elapsed wall time, and an unchanged fact repeats at
                // most once per real decode period (or never), never once per 30 real seconds
                // (wrong on any T/R period shorter than 30s -- FT8's 15s included). See
                // NotificationSettings.LoadFromIni's own migration note for existing profiles.
                RepeatSeconds = 0,
                Template = "{Phrase}",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
                // LatestOnly is the correctness net if SpeakWhen is ever reconfigured away from
                // Now -- see StationWatchActivity's own comment above for exactly what it does and
                // does not do. At the SHIPPED Now default, THIS type's actual protection against a
                // stale repeat outliving a genuine change is the PRE-EXISTING
                // SmartStartCorrelation/StateSeq fold in SpeechCoordinator.ResolveBatch (unrelated
                // to this option -- built for the join-order feature, and already correctly wired
                // since HandleSmartStartObservation's own _smartStart.AdvanceStateSeq() calls were
                // left untouched): SmartStartTargetBusyEvent implements ISmartStartCorrelatedEvent,
                // so two occurrences for the same (Target, ArmGeneration, Group=Observation)
                // correctly keep only the higher-StateSeq one, even within the same still-open
                // Now-batch window.
                StatusDelivery = NotificationStatusDelivery.LatestOnly,
            },
            // RepeatSeconds folds the repeated "appears available" nudge (one per clean receive
            // opportunity once the silence threshold is met) down to one line per 30 s.
            [NotificationEventType.SmartStartTargetAvailable] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                RepeatSeconds = 30,
                Template = "{Target} appears available.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            // Jimmy was calling and has ceased our call because the target turned to another
            // station first -- Smart Start stays armed and waits for a real availability signal.
            // The busy line just before this one already names the target + the other station,
            // so this stays a bare "Standing by." (N4BP live-radio audit, 2026-09-08).
            [NotificationEventType.SmartStartYielded] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Standing by.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            [NotificationEventType.SmartStartCallStarting] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "Calling {Target}.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            // The target has addressed our callsign: Smart Start's job is done and the normal
            // QSO sequencer owns the contact from here (a Station Watch on this same call also
            // stops -- see WsjtxClient.StationWatch.cs).
            [NotificationEventType.SmartStartEngaged] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Target} answered you; normal QSO.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            // Which call Smart Mode is on for its station; only published when Smart Mode's
            // "Announce each call attempt" is ticked, so on here.
            [NotificationEventType.SmartStartCallAttempt] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Target}, call {Progress}.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
            // The same count with Smart Mode off; only published when its own Transmit-tab
            // switch is ticked, so on here.
            [NotificationEventType.ManualCallAttempt] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "{Target}, call {Progress}.",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },

            // Notification-joining support (2026-09-11): RoutineStatusLine is never published
            // (see NotificationEventType.cs's own comment) -- this row exists only so every enum
            // member has a Policies entry (NotificationSettingsTests enforces that), and so the
            // type has SOME policy object to satisfy code that walks Policies generically. None of
            // these fields are ever consulted for actual delivery -- the routine status line's own
            // real timing/eligibility is governed entirely by WsjtxClient.ShowStatus's existing
            // RoutineFragment mechanism, unchanged by this row.
            [NotificationEventType.RoutineStatusLine] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                // No {tokens} -- this type is never formatted through the template engine (it is
                // never published; see NotificationEventType.cs's own comment), so there is
                // nothing for NotificationVariableRegistry to validate against. An empty literal
                // keeps NotificationDefaultsAllTemplatesValidTests's generic "every default
                // template validates" sweep honest without inventing an unused token.
                Template = "",
                SpeakWhen = SpeakWhen.AfterRx,
                Condition = SpeakCondition.Always,
            },
            // Same pseudo-category role as RoutineStatusLine (see NotificationEventType.OtherMessage):
            // never published, never consulted for delivery -- a place in the join order only.
            [NotificationEventType.OtherMessage] = new NotificationPolicy
            {
                Enabled = true,
                Priority = NotificationPriority.Normal,
                Template = "",
                SpeakWhen = SpeakWhen.Now,
                Condition = SpeakCondition.Always,
            },
        };

        // Notification-joining support (2026-09-11): the default order in which the joinable
        // categories (the 11 StationWatch*/SmartStart* WatchEventTypes, plus AwardsNeeded and the
        // RoutineStatusLine pseudo-category -- see NotificationCenter.WatchEventTypes and
        // SpeechCoordinator's reconciliation) are composed into one utterance when more than one
        // lands in the same reconciled set. Fully operator-reorderable via Options > Notifications
        // > "Notification order..." (NotificationJoinOrderDlg) -- this is only the fresh-install /
        // missing-INI-key / Restore Defaults value. RoutineStatusLine is placed last: an operator
        // who has never touched this screen hears Smart Start/Station Watch narration first and
        // the routine counts/idle summary trailing, matching how "Waiting to work EA6Y. EA6Y to
        // KX4I, R minus 14. 1 new DXCC." naturally reads.
        public static readonly NotificationEventType[] DefaultJoinOrder =
        {
            NotificationEventType.StationWatchStarted,
            NotificationEventType.SmartStartArmed,
            NotificationEventType.SmartStartCallStarting,
            NotificationEventType.StationWatchActivity,
            NotificationEventType.SmartStartTargetBusy,
            NotificationEventType.SmartStartTargetAvailable,
            NotificationEventType.SmartStartYielded,
            NotificationEventType.SmartStartEngaged,
            NotificationEventType.SmartStartCallAttempt,
            NotificationEventType.StationWatchAmbiguous,
            NotificationEventType.SmartStartWaiting,
            NotificationEventType.StationWatchStopped,
            NotificationEventType.AwardsNeeded,
            NotificationEventType.RoutineStatusLine,
            NotificationEventType.OtherMessage,
        };

        // Human-readable name shown in the configurable-notifications UI's first list --
        // mirrors HotkeyConfig.DisplayNames' exact role/shape for the Hotkeys panel.
        public static readonly Dictionary<NotificationEventType, string> DisplayNames =
            new Dictionary<NotificationEventType, string>
        {
            [NotificationEventType.ReceiveCycleSummary] = "Receive cycle summary",
            [NotificationEventType.ReceiveStateSummary] = "Receive or transmit state",
            [NotificationEventType.OperatingModeSummary] = "Operating mode announcement",
            [NotificationEventType.ReceiveSideId] = "Receive side name",
            [NotificationEventType.QsoStarted] = "QSO started",
            [NotificationEventType.QsoCompleted] = "QSO logged",
            [NotificationEventType.TxMessageChanged] = "Transmit message",
            [NotificationEventType.ReceivedReply] = "Received reply detail",
            [NotificationEventType.NoDecodeWarning] = "No decodes warning",
            [NotificationEventType.AwardsNeeded] = "Award needed on a spotted station",
            [NotificationEventType.ConnectionLost] = "Native engine disconnected",
            [NotificationEventType.ErrorWarning] = "Operating error or warning",
            [NotificationEventType.ClockOutOfSync] = "Computer clock out of sync",
            [NotificationEventType.ClockSynced] = "Computer clock back in sync",
            [NotificationEventType.RadioCatRecovered] = "Radio CAT link recovered",
            [NotificationEventType.RadioCatLost] = "Radio CAT link lost",
            [NotificationEventType.TransmitOffCat] = "Transmit off after CAT loss",
            [NotificationEventType.DecoderSteppedDown] = "JTDX decoder slowed down",
            [NotificationEventType.QsoNotLoggedNoReport] = "QSO ended with no report, not logged",
            [NotificationEventType.AutoTxResume] = "Automatic transmit resume",
            [NotificationEventType.SpaceWeatherStormWatch] = "Geomagnetic storm watch",
            [NotificationEventType.SpaceWeatherFlare] = "Solar flare",
            [NotificationEventType.SpaceWeatherProtons] = "Solar proton event",
            [NotificationEventType.WsprHeard] = "WSPR station heard",
            [NotificationEventType.ChatText] = "Chat text received",
            [NotificationEventType.StationWatchStarted] = "Station Watch started",
            [NotificationEventType.StationWatchStopped] = "Station Watch stopped",
            [NotificationEventType.StationWatchActivity] = "Station Watch target activity",
            [NotificationEventType.StationWatchAmbiguous] = "Station Watch target, unclear decode",
            [NotificationEventType.SmartStartWaiting] = "Smart Mode waiting progress",
            [NotificationEventType.SmartStartTargetAvailable] = "Smart Mode target appears available",
            [NotificationEventType.SmartStartCallStarting] = "Smart Mode calling target",
            [NotificationEventType.SmartStartArmed] = "Smart Mode armed (request taken)",
            [NotificationEventType.SmartStartTargetBusy] = "Smart Mode target working another station",
            [NotificationEventType.SmartStartYielded] = "Smart Mode standing by (target busy)",
            [NotificationEventType.SmartStartEngaged] = "Smart Mode target engaged (QSO takeover)",
            [NotificationEventType.SmartStartCallAttempt] = "Smart Mode call attempt",
            [NotificationEventType.ManualCallAttempt] = "Call attempt (Smart Mode off)",
            [NotificationEventType.RoutineStatusLine] = "Routine receive/transmit status",
            [NotificationEventType.OtherMessage] = "Other messages",
            [NotificationEventType.ReceiveCycleSummaryCq] = "Calling CQ summary",
        };
    }
}
