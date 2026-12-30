using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WsjtxUdpLib.Messages;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    public partial class WsjtxClient
    {
        public bool ClearCallQueue()
        {
            HaltTuning();
            bool hadCallInProg = callInProg != null;
            CancelQso();                        //Ctrl+W abandons any active contact
            if (hadCallInProg) ResetTxToCq();   //prevent stale mid-QSO TX message on next enable
            if (callQueue.Count == 0) return hadCallInProg;

            callQueue.Clear();
            callDict.Clear();
            // See ClearCalls()'s own comment (WsjtxClient.cs) -- an explicit, deliberate clear
            // should not leave ShowAdvancedQueue's per-side "stay suppressed" latch holding a
            // Tx side empty for a queue that no longer has anything to do with it.
            _evenSideHeld = false;
            _oddSideHeld  = false;
            ShowQueue();
            if (ctrl.advancedCallLayout) ShowAdvancedQueue(null);
            UpdateMaxTxRepeat();
            deletedAllCalls = true;
            ShowStatus();
            return true;
        }

        //process an automatically-generated request to add a decode to call reply queue
        public void AddSelectedCall(EnqueueDecodeMessage emsg)
        {
            string msg = emsg.Message;
            // Stage A6: classification-derived fields below all read from
            // EffectiveClassification() instead of directly off the wire.
            ClassifiedCall classification = emsg.EffectiveClassification();

            // Nexus modernization Stage 6/11: the message-type AND identity facts below come
            // from EffectiveSemantic (Nexus's own FT8/FT4 grammar parse when the cutover is on).
            // Stage 5 proved CqTarget / Kind=="reply" / IsRr73|Is73 / Grid byte-identical to
            // WsjtxMessage's DirectedTo / IsReply / Is73orRR73 / Grid across the corpus. Stage 11
            // (2026-09-14, live N6S/N7WRO/JF3RRP finding) migrates deCall/toCall too -- this is
            // the OVERHEARD-CQ admission path (ProcessDecodeMsg routes every non-toMyCall decode
            // here), and it is where a malformed decode with a missing/garbled middle field (a
            // 2-token "KP4PW RR73" instead of the real 3-token "<to> <de> RR73") used to get
            // WsjtxMessage.DeCall()'s positional-split guess ("RR73", read as a real callsign,
            // then DXCC-classified via its "RR" prefix as a phantom Russian station) admitted as
            // a new-country CQ. Nexus's real protocol grammar has no rule that shape matches
            // (RR73 requires exactly 3 tokens; the only 2-token form is an i3=4 hashed/compound
            // reply, which "KP4PW RR73" isn't), so From/To are correctly null and the existing
            // `deCall == null` reject below now catches it directly. SemanticDecode.To is
            // deliberately null for a CQ (see its own NullIfCq comment) -- materialized back to
            // the literal "CQ" here so every downstream comparison in this method (toCall !=
            // myCall, debug logging) keeps its existing convention unchanged.
            var sem = emsg.EffectiveSemantic(myCall);
            string deCall = sem.From;
            string toCall = sem.IsCq ? "CQ" : sem.To;
            string directedTo = sem.CqTarget;
            bool isCq = sem.IsCq;                   //CQ format check   (Stage 11, was emsg.IsCQ())
            // A spotted activator is POTA for the POTA rules too (once per park per band per mode
            // per UTC day; can be worked again) -- KC1QXL, 2026-12-21.
            bool isPota = emsg.IsPota() || IsSpottedActivator(deCall);
            bool isSota = emsg.IsSota();
            bool isDirectedAlert = isCq && IsDirectedAlert(directedTo, classification.IsDx);
            bool isGridReply = string.Equals(sem.Kind, "reply", System.StringComparison.Ordinal);
            bool isAcceptableCq = isCq && (directedTo == null /*|| directedTo == "QRP"*/ || (directedTo == "DX" && classification.IsDx) || directedTo == myContinent);
            // W0CAS (2.0.80): while the logbook is not ready (still loading, or its move to Nexus
            // failed) worked-before is UNKNOWN. The classification then says "not new" so no
            // false new-station alert sounds -- but for ADMISSION, unknown must never mean
            // "already worked": that emptied the call lists completely (every station rejected)
            // for an operator whose logbook move had failed. Admission treats unknown as
            // possibly new; alerts stay paused.
            bool logKnown = NexusLogbook.LogReady;
            bool admitNewAnyBand = !logKnown || classification.IsNewCallAnyBand;
            bool admitNewOnBand = !logKnown || classification.IsNewCallOnBand;
            bool isWantedNewCallOnBand = ctrl.bandComboBox.SelectedIndex == (int)WsjtxClient.NewCallBands.CURRENT && admitNewOnBand;
            bool isWantedAzimuth = Ranker.rankMethod < RankMethods.AZ_NQUAD || Ranker.rankMethod > RankMethods.AZ_NWQUAD || emsg.Rank != CallQueueRanker.OffBeamRank;         //within desired azimuth
            bool isWantedMsgType =
                (ctrl.cqOnlyRadioButton.Checked && (isAcceptableCq || sem.IsRr73 || sem.Is73))                              //CQ, with or without grid info, or (RR)73   (Stage 6)
                || (ctrl.cqGridRadioButton.Checked && ((isAcceptableCq && sem.Grid != null) || isGridReply))             //CQ or reply, with grid info   (Stage 6)
                || ctrl.anyMsgRadioButton.Checked;                                                 //don't care about grid info
            bool isWantedOrigin = ((ctrl.replyDxCheckBox.Checked && classification.IsDx) || (ctrl.replyLocalCheckBox.Checked && !classification.IsDx)) && (!isCq || isAcceptableCq);
            bool isWantedCall = isWantedMsgType && isWantedOrigin && isWantedAzimuth && (admitNewAnyBand || isWantedNewCallOnBand);
            // isWantedDirected: pure classification — whether this decode IS a directed CQ that
            // matches the alert list.  Admission is gated by IsCallingEnabled(WANTED_CQ) in the
            // category switch below; the replyDirCqCheckBox no longer controls admission.
            bool isWantedDirected = isDirectedAlert;

            //refine the call priority
            if (isDirectedAlert && ctrl.replyDirCqCheckBox.Checked && emsg.Priority == (int)CallPriority.DEFAULT)
                emsg.Priority = (int)CallPriority.WANTED_CQ;
            if (!emsg.AutoGen) emsg.Priority = (int)CallPriority.MANUAL_SEL;     //generated by click
            emsg.Category = _awardTagger.DeriveCategory(emsg);   //after Priority set; before SetRank
            SetRank(emsg);           //only after set priority, need this before _callQueueStore.AddCall()

            if (classification.Country == "")
            {
                DebugOutput($"{spacer}Country unknown for '{deCall}', queuing without country");
            }

            int replyDecodePriority = (int)CallPriority.NEW_COUNTRY;      //simulate highest priority
            if (replyDecode != null)
            {
                //DebugOutput($"{spacer}replyDecode.Message: {replyDecode.Message} replyDecode.Priority:{replyDecode.Priority}");
                // Stage 12 audit (2026-09-14): operational -- feeds replyDecodePriority below.
                if (!RecdAnyMsg(replyDecode.EffectiveSemantic(myCall).From)) replyDecodePriority = replyDecode.Priority;
            }

            UpdateMaxTxRepeat();

            //*******************
            //Auto-generated call
            //*******************
            //auto-generated notification of a call rec'd by WSJT-X;
            if (emsg.AutoGen)       //automatically-generated queue request, not clicked
            {
                if (debugDetail) DebugOutput($"{Time()}");
                if (debugDetail) DebugOutput($"{emsg}{nl}{spacer}msg:'{emsg.Message}' decodeCycle:{CurrentDecodeCycleString()} decodesProcessed:{decodesProcessed} cqPaused:{cqPaused}");

                if (myCall == null || opMode != OpModes.ACTIVE)
                {
                    if (debugDetail) DebugOutput($"{spacer}AddSelectedCall rejected, myCall or opMode");
                    return;
                }

                if (deCall == null)
                {
                    if (debugDetail) DebugOutput($"{spacer}AddSelectedCall rejected, deCall null");
                    return;
                }

                // Root-caused live, 2026-08-11: nothing below this point ever checks deCall
                // against myCall -- a self-decode (Jimmy's own transmission getting redecoded,
                // a real occurrence confirmed live in Direct mode) only ever got filtered out
                // incidentally by the same msgType/origin/azimuth filters every other call goes
                // through. When a stray self-decode happened to match those filters (e.g. "any
                // message" reply mode), the operator's own callsign was admitted to the queue
                // and shown as a workable station in the RX1/TX1 lists.
                if (string.Equals(deCall, myCall, StringComparison.OrdinalIgnoreCase))
                {
                    if (debugDetail) DebugOutput($"{spacer}AddSelectedCall rejected, deCall is myCall");
                    return;
                }

                if (isCq && emsg.IsPota())
                    _potaOnAir.HeardCqPota(deCall, FreqToBandStr(dialFrequency / 1e6), DateTime.UtcNow);

                if (deCall == callInProg)
                {
                    // Heard while we call it: kept as the CQ we answered would be (its grid, and
                    // that it is POTA), for the log (KC1QXL/WA9TT, 2026-12-30).
                    if (isCq) AddAllCallDict(deCall, emsg);
                    if (isCq || sem.Is73 || sem.IsRr73 || sem.IsRrr)
                    {
                        toCallStatus = "ready";
                        callInProgLastActivity = isCq ? "calling CQ" : "sent 73";
                    }
                    else
                    {
                        toCallStatus = "busy";
                        callInProgLastActivity = $"working {toCall}";
                    }

                    // Diagnostic (2026-08-07 QSO-not-logging investigation): this early-return
                    // path only ever updates the lightweight status hint above -- it never
                    // reaches AddAllCallDict (WsjtxClient.cs's ProcessDecodeMsg does that,
                    // earlier in the SAME call, before AddSelectedCall runs). Logging the raw
                    // message + its timestamp here, next to the msg SinceMidnight, is so a live
                    // test can show definitively whether this is firing for a genuine fresh
                    // decode from the QSO partner or for stale/replayed decode data -- the
                    // existing log alone couldn't distinguish the two.
                    // The decode line itself too (2026-10-05, HK3TY): the general one is only
                    // written further down, past this return, so the station being called left
                    // no SNR/DT/frequency in the log and looked unheard.
                    if (!debugDetail) DebugOutput($"{emsg}");
                    DebugOutput($"{spacer}AddSelectedCall toCallStatus:{toCallStatus} activity:{callInProgLastActivity} msg:'{msg}' msgTime:{emsg.SinceMidnight} autoGen:{emsg.AutoGen}");
                    return;
                }

                // Feature 1: wanted-anywhere alert — fires for any decode of a wanted callsign,
                // regardless of whether the call will be admitted to the transmit queue. Not below
                // the weak-signal floor (AD9CA, 2026-12-18: "the noise plays but ... the station is
                // not shown in the list"), the same rule as every other station sound.
                bool belowFloor = AtOrBelowSnrFloor(emsg.Snr, deCall);
                if (ctrl.wantedCallAnywhereEnabled && wantedCalls.Count > 0
                    && wantedCalls.Contains(deCall) && !belowFloor
                    && IsAlertCooledDown(_wantedAnywhereAlertTimes, deCall, WantedAnywhereAlertCooldownSecs)
                    && !(ctrl.soundEnabled_WantedAnywhere && !string.IsNullOrEmpty(ctrl.soundFile_WantedAnywhere)
                         && SoundedThisPeriod("WANTED_ANYWHERE", emsg)))
                {
                    Sounds.PlaySoundEvent(ctrl.soundEnabled_WantedAnywhere, ctrl.soundFile_WantedAnywhere);
                    _wantedAnywhereAlertTimes[deCall] = DateTime.UtcNow;
                    DebugOutput($"{spacer}WantedAnywhere alert: '{deCall}'");
                }

                // Weak-signal floor: this is the path ordinary CQ traffic takes (as opposed to
                // ProcessDecodeMsg's TO_MYCALL branch, which has its own identical check and never
                // reaches this method) -- without it here, the floor only ever protected direct
                // replies to the operator, not the general calling queue it's mainly meant to filter.
                // Manual selections (e.g. clicking a Raw decode) are a deliberate operator choice
                // and already bypass every other automatic filter below (see isAdmitted override),
                // so this bypasses the same way. Never suppress the station we're actively working --
                // SNR can dip on a final RR73/73 and we must not drop a QSO in progress.
                // A station prepared from a spot with Smart Mode off (WsjtxClient.Spots.cs), heard
                // with transmit off: listed whatever the filters below say -- it was asked for by name. Only the
                // weak-signal, unwanted-CQ, already-worked and category filters are passed over;
                // a blocked call, the wrong time period and a call just logged still apply.
                bool preparedSpot = IsPreparedSpot(deCall);
                if (preparedSpot) DebugOutput($"{spacer}AddSelectedCall: '{deCall}' is the prepared station; list filters passed over (transmit is off)");
                if (!preparedSpot && emsg.AutoGen && AtOrBelowSnrFloor(emsg.Snr, deCall))
                {
                    KeepOutForSnrFloor(deCall, emsg.Snr);
                    return;
                }

                if (isCq)    //check for unwanted directed CQ
                {
                    // POTA/SOTA are never "unwanted" here, regardless of the operator's alert
                    // list (Options > Directed CQ Alert / "Hunter" role) -- they already have
                    // dedicated, always-on detection (IsPotaCall/IsSotaCall -> CallCategory.POTA/
                    // SOTA in AwardTagger.DeriveCategory) that runs independently of that list.
                    // Root-caused live, 2026-08-10: with "POTA" not in the alert list (the
                    // default), a station already validly queued from a plain CQ (e.g. "CQ K4YT
                    // EM63") got evicted the instant a later decode from the same station was a
                    // directed "CQ POTA K4YT" -- an already-wanted station losing its queue slot
                    // just because it also sends the POTA-tagged variant of its own CQ. Every
                    // other directed-CQ keyword without a dedicated category (contest prefixes,
                    // niche/future award types) still needs the alert list as its only
                    // wanted/unwanted signal, so this exemption is scoped to POTA/SOTA only.
                    if (isDirectedAlert || isAcceptableCq || isPota || isSota || preparedSpot)      //acceptable CQ
                    {
                        if (unwantedCqList.Contains(deCall))
                        {
                            DebugOutput($"{spacer}AddSelectedCall unwanted directed CQ now wanted");
                            unwantedCqList.Remove(deCall);
                        }
                    }
                    else                                        //unwanted CQ
                    {
                        if (!unwantedCqList.Contains(deCall))
                        {
                            DebugOutput($"{spacer}AddSelectedCall rejected, unwanted directed CQ");
                            unwantedCqList.Add(deCall);
                            if (callQueue.Contains(deCall)) _callQueueStore.RemoveCall(deCall);
                        }
                        return;
                    }
                }
                else        //other than a CQ
                {
                    if (unwantedCqList.Contains(deCall) && !preparedSpot)
                    {
                        if (debugDetail) DebugOutput($"{spacer}AddSelectedCall rejected, call following unwanted directed CQ");
                        return;
                    }
                }

                if (callQueue.Contains(deCall))
                {
                    _callQueueStore.UpdateCall(deCall, emsg);
                    if (debugDetail) DebugOutput($"{spacer}AddSelectedCall rejected, already in callQueue");
                    return;
                }

                // Already-worked check: reject calls logged on this band, except POTA (can repeat),
                // new-DXCC categories (the entity being new on band is the relevant criterion), or
                // a station still needed by an actively-checked Rule Definition (e.g. an annual
                // special event award scoped to this year's DateFrom/DateTo). WSJT-X's own
                // "already worked" flag has no concept of an award's date range -- it just checks
                // its own ADIF log for this callsign+band, ever -- so without this exception, a
                // station worked in a past year on this band would be silently hidden from the
                // queue even though this year's award still needs a fresh contact with it.
                // Exact boolean combination lives in AwardMatcher.ShouldRejectAlreadyWorked
                // (Awards/AwardMatcher.cs) so it has direct, exhaustive test coverage.
                // Logged on this band and mode this session: worked, whatever the logbook says yet
                // (operator, 2026-10-02: C91RU's "-18" to KW9U, a second after our QSO was logged,
                // still read as a new DXCC -- the logbook's read copy had not caught up -- and was
                // listed again with the eagle). POTA can be worked again from another park.
                if (logList.Contains(deCall) && !isPota)
                {
                    DebugOutput($"{spacer}AddSelectedCall: just logged '{deCall}'");
                    return;
                }

                bool isNewDxccCategory = emsg.Category == CallCategory.NEW_COUNTRY
                                        || emsg.Category == CallCategory.NEW_COUNTRY_ON_BAND;
                // 2026-10-08: also an area an active award has worked but not confirmed (Maine
                // worked via W1AAA, never confirmed): any station there can confirm it, including
                // one worked on this band before -- when "Unconf" calling is on. A callsign award
                // still matches only its own callsigns (AwardMatcher); just-logged stays out above.
                bool isStillNeededByActiveAward = _awardTagger.MatchedAwardRuleId(emsg) != null
                    || (Ranker.callingEnabled.Contains(CallCategory.STILL_UNCONFIRMED)
                        && _awardTagger.MatchedUnconfirmedAwardRuleId(emsg) != null);
                if (!preparedSpot && AwardMatcher.ShouldRejectAlreadyWorked(
                        admitNewOnBand, isPota, isNewDxccCategory, isStillNeededByActiveAward))
                {
                    DebugOutput($"{spacer}AddSelectedCall: already worked '{deCall}'");
                    return;
                }

                if (IsBlocked(deCall))
                {
                    if (debugDetail) DebugOutput($"{spacer}AddSelectedCall rejected, call blocked");
                    return;
                }

                // ── Call Filters admission gate (Phase 1) ────────────────────────────
                // Classification is already complete (DeriveCategory + SetRank ran above).
                // Each category is admitted iff its Call Filter is enabled in callingEnabled.
                // Manual clicks (!AutoGen) bypass all filters.
                // Note: TO_MYCALL decodes normally take the toMyCall branch (line 2348) and
                // never reach this method.  The case below is defensive insurance only — Jimmy
                // should never hide a station that is calling us.
                // An award label whose own filter is off is listed as an ordinary station
                // (CallQueueRanker.FilterCategory, KG4QWH 2026-12-10).
                CallCategory listCat = Ranker.FilterCategory(emsg.Category);
                bool isAdmitted;
                switch (listCat)
                {
                    case CallCategory.TO_MYCALL:
                    case CallCategory.NEW_COUNTRY:
                    case CallCategory.NEW_COUNTRY_ON_BAND:
                    case CallCategory.ALWAYS_WANTED:
                    case CallCategory.WAS_NEEDED:
                    case CallCategory.WAS_UNCONFIRMED:
                    case CallCategory.DXCC_UNCONFIRMED:
                    case CallCategory.ZONE_NEEDED:
                    case CallCategory.STILL_NEEDED:
                    case CallCategory.STILL_UNCONFIRMED:
                        isAdmitted = ListedWhateverItSends(listCat);
                        break;
                    case CallCategory.WANTED_CQ:
                    case CallCategory.POTA:
                    case CallCategory.SOTA:
                        // Directed CQ: filter must be enabled AND the CQ must match the alert list.
                        isAdmitted = IsCallingEnabled(CallCategory.WANTED_CQ) && isWantedDirected;
                        break;
                    case CallCategory.DEFAULT:
                        // Ordinary CQ: filter must be enabled AND Receive-tab sub-filters must pass.
                        isAdmitted = IsCallingEnabled(CallCategory.DEFAULT) && isWantedCall;
                        break;
                    default:
                        isAdmitted = false;
                        break;
                }
                if (!emsg.AutoGen || preparedSpot) isAdmitted = true;
                if (preparedSpot && isAdmitted) PreparedSpotHeard(deCall);   // said once

                if (isAdmitted)
                {
                    if (!debugDetail) DebugOutput($"{Time()}");
                    if (!debugDetail) DebugOutput($"{emsg}{nl}{spacer}msg:'{emsg.Message}' decodeCycle:{CurrentDecodeCycleString()} decodesProcessed:{decodesProcessed} cqPaused:{cqPaused}");
                    DebugOutput($"{spacer}AddSelectedCall, isCq:{isCq} deCall:'{deCall}' Priority:{emsg.Priority} Category:{emsg.Category} Rank:{emsg.Rank} IsDx:{classification.IsDx} isWantedCall:{isWantedCall} isWantedDir:{isWantedDirected}");
                    DebugOutput($"{spacer}filterAdmit:{IsCallingEnabled(emsg.Category)} isWantedOrigin:{isWantedOrigin} isWantedMsgType:{isWantedMsgType} isWantedAz:{isWantedAzimuth}");
                    DebugOutput($"{spacer}maxAutoGenEnqueue:{maxAutoGenEnqueue} maxPrevTo:{maxPrevTo} isNewCallAnyBand:{classification.IsNewCallAnyBand} isNewCallOnBand:{classification.IsNewCallOnBand} isWantedNewCallOnBand:{isWantedNewCallOnBand}");
                    DebugOutput($"{spacer}isNewCountry:{classification.IsNewCountry} isNewCountryOnBand:{classification.IsNewCountryOnBand} isPota:{isPota} directedTo:'{directedTo}'");
                    DebugOutput($"{spacer}opMode:{opMode} toCall: '{toCall}' callInProg:'{CallPriorityString(callInProg)}' callQueue.Count:{callQueue.Count} callQueue.Contains:{callQueue.Contains(deCall)} logList.Contains:{logList.Contains(deCall)}");

                    if (!IsCorrectTimePeriodForMode(emsg))
                    {
                        DebugOutput($"{spacer}rejected, wrong time period");
                        return;
                    }

                    if (isPota) DebugOutput($"{_potaLog.DictString()}");
                    if (isPota)
                    {
                        string band = FreqToBandStr(dialFrequency / 1e6);
                        if (band == null) band = "???";
                        // The park the station is spotted at now: an activator who moved to a
                        // second park the same UTC day is a new contact (POTA's rule).
                        string parkNow = StationLocation.NewestSpotPark(deCall, band, DateTime.UtcNow)?.Reference;
                        DebugOutput($"{spacer}potaInfo:{PotaLogTracker.Today},{band},{mode},{parkNow ?? "(park unknown)"}");
                        if (_potaLog.AlreadyLogged(deCall, band, mode, parkNow))
                        {
                            DebugOutput($"{spacer}rejected, already logged POTA");
                            return;
                        }
                    }

                    bool addedWantedCall = false;
                    bool emsgIsEven = IsEvenCall(emsg);
                    int periodCount = _callQueueStore.PeriodCallCount(emsgIsEven);
                    // Priority calls and admitted HRC-filter calls bypass the per-period queue limit.
                    if (periodCount < maxAutoGenEnqueue || isWantedDirected ||
                        emsg.Category == CallCategory.NEW_COUNTRY ||
                        emsg.Category == CallCategory.NEW_COUNTRY_ON_BAND ||
                        emsg.Category == CallCategory.WAS_NEEDED ||
                        emsg.Category == CallCategory.WAS_UNCONFIRMED ||
                        emsg.Category == CallCategory.DXCC_UNCONFIRMED ||
                        emsg.Category == CallCategory.ZONE_NEEDED ||
                        listCat == CallCategory.STILL_NEEDED ||
                        listCat == CallCategory.STILL_UNCONFIRMED ||
                        (addedWantedCall = CanAddWantedCall(deCall, emsg, isWantedCall, emsgIsEven)))
                    {
                        int prevTo = 0;
                        int maxTo = MaxTimeoutsForMsg(isPota);
                        DebugOutput($"{spacer}replyDecodePriority:{replyDecodePriority} prevTo:{prevTo} maxPrevPotaTo:{maxPrevPotaTo} maxTo:{maxTo}");
                        if (!timeoutCallDict.TryGetValue(deCall, out prevTo) || prevTo < maxTo)
                        {
                            bool addedCall = _callQueueStore.AddCall(deCall, emsg);
                            if (addedCall && _callQueueStore.PeriodCallCount(emsgIsEven) > ctrl.maxQueuedCallsBase)
                            {
                                if (_callQueueStore.RemoveCallLastForPeriod(emsgIsEven) == deCall) addedCall = false;
                            }

                            DebugOutput($"{spacer}addedCall:{addedCall} decodesProcessed:{decodesProcessed}");
                            // Self-sufficiency plan: the status line's steady-state refresh normally
                            // rides DecodesCompleted()/postDecodeTimer, itself triggered by WSJT-X's
                            // own Status "decoding" field flipping true->false at the end of each
                            // cycle. Nexus's engine reports "decoding" as a near-static receiving
                            // indicator instead of that per-cycle pulse (confirmed live, 2026-08-06/07:
                            // zero decoding:false transitions across a 20+ minute session), so that
                            // path never fires under Jimmy Native -- the status line froze at whatever
                            // it last showed (band change, or "no available stations") while the call
                            // queue itself kept growing correctly underneath it. A newly admitted call
                            // is exactly the kind of change the status line exists to reflect, so
                            // refresh it here too -- StartStatusTimer() is a 250ms debounce (Stop then
                            // Start), so a burst of admissions still collapses to one refresh.
                            if (addedCall) StartStatusTimer();
                            if (addedCall && decodesProcessed && !cqPaused)
                            {
                                DebugOutput($"{spacer}late decode(4), restartQueue:{restartQueue}");
                                StartProcessDecodeTimer2();
                            }

                            if (addedCall && toCall != myCall && !_lastAddCallCategoryPlayed)
                                Sounds.PlaySoundEvent(ctrl.soundEnabled_CallAdded, ctrl.soundFile_CallAdded);
                        }
                        else
                        {
                            DebugOutput($"{spacer}rejected, prevTo:{prevTo}");
                        }
                    }
                    else
                    {
                        DebugOutput($"{spacer}AddSelectedCall: queue full '{deCall}' period:{(emsgIsEven ? "even" : "odd")} periodCount:{periodCount}/{maxAutoGenEnqueue}");
                    }
                    UpdateDebug();
                }
                else
                {
                    // Determine why this call was not admitted for diagnostic logging.
                    string notWantedReason;
                    var filterCat = (listCat == CallCategory.POTA || listCat == CallCategory.SOTA)
                                    ? CallCategory.WANTED_CQ : listCat;
                    if (!IsCallingEnabled(filterCat))
                        notWantedReason = $"filter:{emsg.Category}";
                    else
                        notWantedReason = !isWantedMsgType ? "msgType" : !isWantedOrigin ? "origin" : !isWantedAzimuth ? "azimuth" : "newBand";
                    DebugOutput($"{spacer}AddSelectedCall: not wanted '{deCall}' cat:{emsg.Category} reason:{notWantedReason} msgType:{isWantedMsgType} origin:{isWantedOrigin} az:{isWantedAzimuth} newBand:{classification.IsNewCallAnyBand || isWantedNewCallOnBand}");
                }
                return;
            }
        }

        // Alert types listed whatever the station is sending -- only their own Call Filter decides.
        // Shared with UpdateCallQueue (operator, 2026-10-02: with "CQ only" on, HB9EFK heard working
        // someone was taken off the list and put straight back here, crow and all, 20 times).
        internal bool ListedWhateverItSends(CallCategory cat)
        {
            switch (cat)
            {
                case CallCategory.TO_MYCALL:
                    // Always admit — queue admission is never gated by the "Calling Me"
                    // checkbox.  That checkbox controls only Alt+N (next-call) selection.
                    return true;
                case CallCategory.NEW_COUNTRY:
                case CallCategory.NEW_COUNTRY_ON_BAND:
                case CallCategory.ALWAYS_WANTED:
                case CallCategory.WAS_NEEDED:
                case CallCategory.WAS_UNCONFIRMED:
                case CallCategory.DXCC_UNCONFIRMED:
                case CallCategory.ZONE_NEEDED:
                case CallCategory.STILL_NEEDED:
                case CallCategory.STILL_UNCONFIRMED:
                    return IsCallingEnabled(cat);
                default:
                    return false;
            }
        }

        public void BlockCall(int idx)
        {
            DebugOutput($"{Time()} BlockCall {idx}");
            if (idx < 0) idx = 0;
            if (idx >= callQueue.Count) return;

            EnqueueDecodeMessage dmsg = new EnqueueDecodeMessage();
            string call = _callQueueStore.PeekCall(idx, out dmsg);

            if (call == null) return;

            if (!IsBlocked(call))
            {
                ctrl.ExceptTextBoxAdd(call);       //callqueue updated by BlockedTextChanged()
                DebugOutput($"{spacer}added  {call} to blocked call list");
                StatusView.ShowMessage(Wording.Fill("Msg.Blocked", ("Call", SC(call))), ctrl.soundEnabled_CallAdded);
            }
            else
            {
                StatusView.ShowMessage(Wording.Fill("Msg.AlreadyBlocked", ("Call", SC(call))), ctrl.soundEnabled_CallAdded);
            }
        }

        public string GetCallAtIndex(int idx)
        {
            if (idx < 0 || idx >= callQueue.Count) return null;
            return callQueue.ToArray()[idx];
        }

        // Whole operating periods since a queued station was last heard in a qualifying decode
        // -- computed from the ONE authoritative value (EnqueueDecodeMessage.LastHeardUtc,
        // stamped by CallQueueStore.AddCall and refreshed by CallQueueStore.UpdateCall). This
        // is the single definition of "Age" used by the Age row field, the "Most recent first"
        // / "Oldest first" sort, call-queue expiration, and Smart Start stale-station wording.
        // 0 = heard this period, or last-heard unknown (a decode not yet through the queue).
        // The two-argument overload takes an explicit "now" for deterministic testing.
        public int PeriodsSinceLastHeard(EnqueueDecodeMessage d) =>
            PeriodsSinceLastHeard(d, DateTime.UtcNow);

        public int PeriodsSinceLastHeard(EnqueueDecodeMessage d, DateTime nowUtc)
        {
            if (d == null) return 0;
            DateTime lastHeard = d.LastHeardUtc;
            if (lastHeard <= new DateTime(2000, 1, 1)) return 0;
            // Fix, 2026-09-14 (Stage 7c timing audit): fallback now reads the canonical
            // DefaultTrPeriodMs(mode) chokepoint instead of an independently duplicated 15000
            // literal -- identical value for FT8, correct (7500) for FT4 instead of always 15000.
            int periodMs = trPeriod ?? DefaultTrPeriodMs(mode);
            if (periodMs <= 0) periodMs = DefaultTrPeriodMs(mode);
            double periods = (nowUtc - lastHeard).TotalMilliseconds / periodMs;
            return periods <= 0 ? 0 : (int)periods;
        }

        // Concise operator-facing wording for the "Age" row field: "Now" when heard this period
        // (or last-heard unknown), "1 period", then "N periods". Kept as one place so the row
        // field reads consistently; Smart Start's stale-station wording is phrased separately.
        public static string AgeFieldText(int periods) =>
            periods <= 0 ? "Now" : periods == 1 ? "1 period" : $"{periods} periods";

        // Translates a display row index from the normal callListBox (which filters
        // callInProg) to the corresponding true callQueue position.
        // Returns displayIdx unchanged when no mapping exists (e.g., no active QSO).
        public int MapNormalListIndex(int displayIdx)
        {
            if (displayIdx >= 0 && displayIdx < _callListBoxQueueIndices.Count)
                return _callListBoxQueueIndices[displayIdx];
            return displayIdx;
        }

        public bool IsBlockedCall(string call)
        {
            return IsBlocked(call);
        }

        // Called from Controller after lookup or settings change to re-rank and refresh.
        public void SortCallsPublic()  { SortCalls(); ShowQueue(); if (ctrl.advancedCallLayout) ShowAdvancedQueue(null); }
        public void RefreshQueueDisplay() { ShowQueue(); if (ctrl.advancedCallLayout) ShowAdvancedQueue(null); }

        // Called every time Controller.RefreshStillNeedCache() rebuilds activeAwardTags (e.g.
        // right after a QSO is logged) so a call already sitting in the queue tagged "Needed"
        // or "Unconf" drops/updates that tag immediately instead of keeping a stale one for
        // the rest of the session (e.g. a fresh QRZ/LoTW import confirms a station that was
        // showing "Unconf").
        // AddSelectedCall only re-derives Category for *new* decodes; a decode of a call
        // already in the queue short-circuits at "if (callQueue.Contains(deCall))" and is
        // handed to CallQueueStore.UpdateCall, which only replaces the stored entry (and its
        // Category) on a progress/priority/grid change -- never just because the award status
        // changed. Without this, working the very station an award tag needed leaves it
        // mislabeled "Needed" in the queue indefinitely.
        public void RefreshQueuedAwardTags()
        {
            bool changed = false;
            foreach (string call in callQueue.ToArray())
            {
                if (!callDict.TryGetValue(call, out EnqueueDecodeMessage d)) continue;
                // DEFAULT too (2026-12-15): an ordinary station becomes Unconf again when "Still Need
                // (worked, unconfirmed)" is turned back on (see AwardTagger.DeriveCategory).
                if (d.Category != CallCategory.STILL_NEEDED && d.Category != CallCategory.STILL_UNCONFIRMED
                    && d.Category != CallCategory.DEFAULT) continue;

                CallCategory newCategory = _awardTagger.DeriveCategory(d);
                if (newCategory != d.Category)
                {
                    d.Category = newCategory;
                    changed = true;
                }
            }
            if (changed) RefreshQueueDisplay();
        }

        public bool ManualEnqueueCall(string callsign)
        {
            if (string.IsNullOrEmpty(callsign)) return false;
            // Found live, 2026-08-10, auditing against production: this whole method used to
            // be an unconditional "if (udpClient2 == null) return false" -- a complete, SILENT
            // no-op under Direct mode (jimmy-engine-host.exe never gets a udpClient2 at all),
            // with the caller (Controller.OpenManualCallDialog) showing no error either, since
            // it only announces on success. Mirrors HaltTx()'s own existing _directConnected
            // branch below -- same mode-detection, same pattern, not a new mechanism.
            if (_directConnected)
            {
                // Engine::call_station_ctx (the real WSJT-X double-click-to-reply entry point,
                // same one DirectSendReply already uses for queue replies) accepts a bare
                // callsign with everything else null/absent -- exactly a manual call, where
                // Jimmy has no decoded grid/SNR/frequency for this station at all.
                DirectSendReply(callsign, null, null, null, null);
                DebugOutput($"{Time()} >>>>>Sent REPLY (direct) for manual call to '{callsign}'");
                DirectSetTxEnabled(true);
            }
            else
            {
                // UDP transport cleanup, 2026-08-18: the classic UDP path's own standard
                // ConfigureMessage send (gated on udpClient2 being open) is removed -- Direct is
                // the only transport left, in production and in test mode alike.
                return false;
            }

            // Set active-call state so status shows the target callsign, matching normal queue-reply behavior
            SetCallInProg(callsign);
            // Mirrors the queue-reply path (NextCall) -- keeps callInProg alive through a
            // Listen-mode timeout so Alt+E (EnableMode) can resume this same manual call
            // after it hits the retry limit, instead of callInProg being nulled immediately.
            StartDiscardCall(callsign);
            _manualCallInProg = true;
            cqPaused = false;
            restartQueue = false;
            txTimeout = false;
            tCall = null;
            xmitCycleCount = 0;
            timedOutCall = null;

            // WSJT-X reacts to the Configure command above by updating its own DX Call
            // field, which brings its window to the foreground -- stealing focus away
            // from Jimmy right after the Manual Call dialog closes, so JAWS stops
            // announcing anything in Jimmy. Activate() (not just BringToFront) is used
            // here since real keyboard focus needs reclaiming, not just Z-order --
            // matches the same choice already made for other windows that need actual
            // focus back (e.g. Controller.OpenLogbookWindow, HelpDlg).
            ctrl.Activate();

            return true;
        }

        // ── Weak-signal floor (operator, 2026-12-21, KF4CCG) ─────────────────────────────────────
        // One number, always in force (Options > Receive / Auto Reply > Block List); -30, the
        // lowest, keeps out almost nothing. Never the station being worked: SNR can dip on a final
        // RR73/73 and a QSO in progress must not be dropped.
        internal bool AtOrBelowSnrFloor(int snr, string call)
            => snr <= (int)ctrl.minSnrNumUpDown.Value && call != callInProg;

        // When each call was last written to the log as kept out, so a weak station heard every
        // period writes one line every few minutes, not one a decode.
        private readonly Dictionary<string, DateTime> _snrFloorLogged = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        // A decode at or below the floor: a listed station leaves the list at once (no lingering
        // with its last good SNR), one not listed stays out. Both are written to the log
        // ("Log diagnostic info"), so a report shows what the floor did.
        private void KeepOutForSnrFloor(string call, int snr)
        {
            int floor = (int)ctrl.minSnrNumUpDown.Value;
            if (callQueue.Contains(call))
            {
                _callQueueStore.RemoveCall(call);
                DebugOutput($"{spacer}SNR floor: '{call}' removed from the list, snr:{snr} floor:{floor}");
                return;
            }
            DateTime now = DateTime.UtcNow;
            if (_snrFloorLogged.TryGetValue(call, out DateTime last) && (now - last).TotalMinutes < 5) return;
            _snrFloorLogged[call] = now;
            DebugOutput($"{spacer}SNR floor: '{call}' kept off the list, snr:{snr} floor:{floor}");
        }

        // The floor number was changed: listed stations whose last decode is at or below it leave
        // at once. A station the operator picked by hand (a clicked raw decode) or a station
        // prepared from a spot stays, as on arrival.
        internal void ApplySnrFloorNow()
        {
            if (ctrl?.minSnrNumUpDown == null) return;
            var weak = callDict
                .Where(kv => kv.Value != null && kv.Value.AutoGen && AtOrBelowSnrFloor(kv.Value.Snr, kv.Key) && !IsPreparedSpot(kv.Key))
                .Select(kv => (kv.Key, kv.Value.Snr))
                .ToList();
            foreach (var (call, snr) in weak)
            {
                _callQueueStore.RemoveCall(call);
                DebugOutput($"{Time()} SNR floor changed to {(int)ctrl.minSnrNumUpDown.Value}: '{call}' removed from the list, snr:{snr}");
            }
        }

        public void BlockedTextChanged(string text)
        {
            UpdateBlockList(text);

            //remove blocked call(s) from call queue
            foreach (string call in blockList)
            {
                _callQueueStore.RemoveCall(call);
            }
        }

        private void SortCalls()
        {
            var list = new List<KeyValuePair<string, EnqueueDecodeMessage>>();
            foreach (var kvp in callDict)
            {
                SetRank(kvp.Value);
                list.Add(kvp);
            }

            Func<string, bool> isLoTWUser = lookupManager != null ? (Func<string, bool>)lookupManager.IsLoTWUser : null;
            list.Sort((p, q) => Ranker.Compare(p.Value, q.Value, isLoTWUser, lotwBoostEnabled));

            callQueue.Clear();
            foreach (var kvp in list)
            {
                // Fix, 2026-09-14 (live crash: ArgumentNullException, Parameter 'key', inside the
                // next ShowQueue()'s callDict.TryGetValue): the prior "Stage 12" version enqueued
                // d.EffectiveSemantic(myCall).From, recomputed fresh here in the HOPE it reproduced
                // the exact string callDict is keyed by -- its own comment already flagged that
                // risk. It doesn't always: EffectiveSemantic can resolve differently (or null) here
                // than whatever the admission gate originally keyed callDict by, silently pushing a
                // bad/null entry into callQueue that crashes the very next ShowQueue() call.
                // kvp.Key IS that exact string, by construction -- nothing to recompute or diverge.
                callQueue.Enqueue(kvp.Key);
            }

            ShowQueue();
            if (ctrl.advancedCallLayout) ShowAdvancedQueue(null);
            DebugOutput($"{spacer}callQueue re-sorted{nl}{_callQueueStore.CallQueueString()}");
        }

        //decode rank already set
        private bool CanAddWantedCall(string call, EnqueueDecodeMessage decode, bool isWantedCall, bool isEvenPeriod)
        {
            int periodCount = _callQueueStore.PeriodCallCount(isEvenPeriod);
            // Stage A6: IsNewCallOnBand/IsNewCallAnyBand now read via EffectiveClassification().
            ClassifiedCall decodeClassification = decode.EffectiveClassification();
            bool logUnknown = !NexusLogbook.LogReady;   // see AddSelectedCall: unknown is never "already worked"
            if (periodCount < maxAutoGenEnqueue || logUnknown || decodeClassification.IsNewCallOnBand || decodeClassification.IsNewCallAnyBand || IsPrimarySort(RankMethods.MOST_RECENT)) return true;
            if (IsPrimarySort(RankMethods.CALL_ORDER) || !isWantedCall) return false;

            var callArray = callQueue.ToArray();
            EnqueueDecodeMessage d;

            for (int i = 0; i < callQueue.Count; i++)
            {
                if (!callDict.TryGetValue(callArray[i], out d)) continue;
                if (IsEvenCall(d) != isEvenPeriod) continue;
                if (d.Rank < decode.Rank)
                {
                    DebugOutput($"{spacer}CanAddWantedCall, add call:{call}");
                    return true;
                }
            }
            return false;
        }

        private void AddTimeoutCall(string call)
        {
            int callTimeouts;
            if (timeoutCallDict.TryGetValue(call, out callTimeouts))
            {
                timeoutCallDict.Remove(call);
            }
            timeoutCallDict.Add(call, ++callTimeouts);
            DebugOutput($"{Time()} AddTimeoutCall, call:{call} callTimeouts:{callTimeouts}");
        }

        private void ClearCallTimeout(string call)
        {
            if (call == null) return;

            int prevTo;
            if (timeoutCallDict.TryGetValue(call, out prevTo))
            {
                timeoutCallDict.Remove(call);
            }
            timeoutCallDict.Add(call, 0);
        }

        private bool IsBlocked(string call)
        {
            return blockList.Contains(call);
        }

        private void UpdateBlockList(string text)
        {
            blockList = text.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList<string>();
        }
    }
}
