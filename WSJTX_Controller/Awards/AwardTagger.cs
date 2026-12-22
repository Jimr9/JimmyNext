using System;
using System.Collections.Generic;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // Derives a decode's CallCategory and independently checks it against every
    // actively-checked award, extracted from WsjtxClient (2026-07-09, technique A of
    // the WsjtxClient.cs modularization). Reads back through the owning WsjtxClient
    // (_wc) for cross-cutting state (activeAwardTags, the HRC needed-sets, lookupManager,
    // sound settings, etc.) rather than owning any of it -- that state is shared with
    // plenty of WsjtxClient code that isn't moving, so only the derivation/matching
    // logic itself moves here.
    public class AwardTagger
    {
        private readonly WsjtxClient _wc;

        public AwardTagger(WsjtxClient wc)
        {
            _wc = wc;
        }

        // Derive the ranking category from classification fields.
        // Category is separate from Priority so behavioral checks remain tied to Priority.
        // Called after Priority is set; must be called before SetRank().
        public WsjtxClient.CallCategory DeriveCategory(EnqueueDecodeMessage d)
        {
            WsjtxClient.CallCategory cat;
            switch (d.Priority)
            {
                case (int)WsjtxClient.CallPriority.NEW_COUNTRY:         cat = WsjtxClient.CallCategory.NEW_COUNTRY; break;
                case (int)WsjtxClient.CallPriority.NEW_COUNTRY_ON_BAND: cat = WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND; break;
                case (int)WsjtxClient.CallPriority.TO_MYCALL:           cat = WsjtxClient.CallCategory.TO_MYCALL; break;
                case (int)WsjtxClient.CallPriority.MANUAL_SEL:          cat = WsjtxClient.CallCategory.MANUAL_SEL; break;
                case (int)WsjtxClient.CallPriority.WANTED_CQ:           cat = WsjtxClient.CallCategory.WANTED_CQ; break;
                default:
                    // Nexus semantic cutover, Stage 11 (2026-09-14): identity comes from
                    // EffectiveSemantic rather than the DeCall() DTO method -- defense-in-depth
                    // alongside the queue-admission gate (ProcessDecodeMsg/AddSelectedCall),
                    // since this method is also called from other sites (WsjtxClient.CallQueue.cs,
                    // WsjtxClient.cs) that don't all funnel through that same gate first.
                    string deCall = d.EffectiveSemantic(_wc.myCall).From;
                    if (_wc.wantedCalls.Count > 0 && !string.IsNullOrEmpty(deCall) && _wc.wantedCalls.Contains(deCall))
                        cat = WsjtxClient.CallCategory.ALWAYS_WANTED;
                    // A station heard calling CQ POTA that an award also needs keeps the award as its
                    // kind and is marked POTA (PotaMark, below) -- both shown, Nexus's way (KC1QXL,
                    // 2026-12-21); with no award it is POTA, as before.
                    else if (_wc.IsPotaCall(d))
                        cat = AwardCategory(d) ?? WsjtxClient.CallCategory.POTA;
                    else if (IsSotaCall(d)) cat = WsjtxClient.CallCategory.SOTA;
                    else
                        cat = AwardCategory(d) ?? WsjtxClient.CallCategory.DEFAULT;
                    break;
            }
            // POTA heard (CQ POTA) or spotted on this band in the last 30 minutes, listed as something
            // else: marked, so the row says POTA too and the operator's Priorities order places it.
            // A directed-CQ listing of the CQ POTA itself already shows "POTA" as its target.
            {
                string from = d.EffectiveSemantic(_wc.myCall).From;
                bool heardPota = _wc.IsPotaCall(d);
                d.PotaMark = cat != WsjtxClient.CallCategory.POTA
                    && !(cat == WsjtxClient.CallCategory.WANTED_CQ && heardPota)
                    && (heardPota || _wc.IsSpottedActivator(from));
            }
            if (_wc.debug) _wc.DebugOutput($"{WsjtxClient.spacer}DeriveCategory: '{d.EffectiveSemantic(_wc.myCall).From}' pri:{d.Priority} → {cat}{(d.PotaMark ? " +POTA" : "")}");
            return cat;
        }

        // The award an actively-checked Rule Definition says this station is needed for (Needed
        // first, then Unconfirmed when that is tracked), with MatchedAwardRuleId set; null for none.
        private WsjtxClient.CallCategory? AwardCategory(EnqueueDecodeMessage d)
        {
            WsjtxClient.CallCategory cat;
                    {
                        // Any actively-checked award (WAS/DXCC/WAZ included -- they're auto-
                        // checked for every install, see Controller's activeAwardRuleIds
                        // migration, so this covers what the old hardcoded HRC-database checks
                        // used to) is tried Needed-first, then Unconfirmed -- a station that's
                        // still genuinely needed is reported as needed, never as merely
                        // unconfirmed, even if it happens to also be worked-unconfirmed for a
                        // different checked award.
                        string neededRuleId = MatchedAwardRuleId(d);
                        if (neededRuleId != null) { cat = WsjtxClient.CallCategory.STILL_NEEDED; d.MatchedAwardRuleId = neededRuleId; }
                        // Unconf only when "Still Need (worked, unconfirmed)" is on (AD9CA, Jim,
                        // 2026-12-15): with it off, confirmed or not is not tracked at all -- no
                        // tag, no summary count, no speech; the station is an ordinary one.
                        else if (_wc.Ranker.callingEnabled.Contains(WsjtxClient.CallCategory.STILL_UNCONFIRMED))
                        {
                            string unconfirmedRuleId = MatchedUnconfirmedAwardRuleId(d);
                            if (unconfirmedRuleId != null) { cat = WsjtxClient.CallCategory.STILL_UNCONFIRMED; d.MatchedAwardRuleId = unconfirmedRuleId; }
                            else cat = WsjtxClient.CallCategory.DEFAULT;
                        }
                        else cat = WsjtxClient.CallCategory.DEFAULT;
                    }
            return cat == WsjtxClient.CallCategory.DEFAULT ? (WsjtxClient.CallCategory?)null : cat;
        }

        // Independent of Category/Call Filters admission by design: a station can be
        // classified NEW_COUNTRY (or anything else) for ranking/queueing purposes and
        // still separately match one of the actively-checked awards -- e.g. turning off
        // "New DXCC" during a DXCC contest must not also silence award alerts for the
        // same stations. This runs for every decode, admitted or not, and plays the
        // "Award Needed" sound (with its own cooldown) when a match is found. It does
        // not affect ranking, Priority, Category, or Call Filters admission in any way --
        // except the weak-signal SNR floor below, which the user wants honored as an
        // absolute gate on every alert type, award or not (2026-07-13: it was previously
        // exempt here, matching ProcessDecodeMsg's own weak-signal check/exception).
        public void CheckAwardAlert(EnqueueDecodeMessage d)
        {
            if (_wc.activeAwardTags.Count == 0) return;
            string call = d.EffectiveSemantic(_wc.myCall).From;   // Stage 11 (was d.DeCall())
            if (string.IsNullOrEmpty(call)) return;

            // Added 2026-08-10: never interrupt an active exchange with an award-needed alert
            // for band activity in general -- root-caused live from a real QSO where "KR7H, 1
            // award needed"/"AA5QJ, 1 award needed"/etc. kept firing mid-contact, competing with
            // the actual QSO status announcements ("Transmitting, W1XI, received +02.") for the
            // screen reader's attention. The station itself is still tagged/queued normally
            // (this only suppresses the spoken/beeped interruption); nothing is lost, it's just
            // not spoken RIGHT NOW while the operator is busy with someone else.
            if (_wc.callInProg != null) return;

            if (_wc.AtOrBelowSnrFloor(d.Snr, call))
                return;

            string matchedRuleId = MatchedAwardRuleId(d);
            if (matchedRuleId == null) return;
            if (d.MatchedAwardRuleId == null) d.MatchedAwardRuleId = matchedRuleId;

            if (!_wc.IsAlertCooledDown(_wc._awardAlertTimes, call, WsjtxClient.AwardAlertCooldownSecs)) return;
            _wc._awardAlertTimes[call] = DateTime.UtcNow;
            // "One sound of each kind per receive period" covers the award sound too.
            if (_wc.ctrl.soundEnabled_AwardNeeded && !string.IsNullOrEmpty(_wc.ctrl.soundFile_AwardNeeded)
                && _wc.SoundedThisPeriod("AWARD_NEEDED", d)) return;
            _wc.Sounds.PlaySoundEvent(_wc.ctrl.soundEnabled_AwardNeeded, _wc.ctrl.soundFile_AwardNeeded, call, matchedRuleId);

            // Removed 2026-08-10: this used to also Notify.Publish(AwardsNeededEvent(...)) here,
            // a standalone spoken "{call}, 1 award needed" announcement independent of the
            // routine status line. WsjtxClient.Display.cs's ShowStatus() already reports this,
            // grouped by award type (SnapshotNeededAwardCounts -> the "needed" clause folded
            // into callsWaiting), every routine Receiving-only summary -- that mechanism already
            // covers everything this standalone announcement did, without ever competing with
            // real-time QSO status the way this one did (root-caused live, 2026-08-10, from a
            // real QSO with W1XI: "KR7H, 1 award needed" kept firing mid-contact). The sound
            // cue above is unaffected -- still a real-time "something matched" cue, independent
            // of when the routine status line next gets around to saying so.
        }

        // Returns true if dmsg is associated with a "CQ SOTA" transmission.
        public bool IsSotaCall(EnqueueDecodeMessage emsg)
        {
            if (emsg.IsSota()) return true;
            EnqueueDecodeMessage dmsg = _wc.CqMsg(emsg.EffectiveSemantic(_wc.myCall).From);   // Stage 11 (was emsg.DeCall())
            if (dmsg == null) return false;
            return dmsg.IsSota();
        }

        // Matches a decode against every actively-checked award (activeAwardTags), built by
        // Controller.RefreshStillNeedCache() from whichever Rule Definitions are checked in
        // the Still Need tab. Only a fast in-memory lookup happens here -- the RuleEngine
        // evaluation itself already ran once per rule, at selection/refresh time, not per
        // decode. Returns the matched rule's Id, or null if none matched. The field used to
        // derive the match key depends on each rule's GroupBy; kinds not listed here are
        // never included in activeAwardTags (see RuleEngine.SupportsLiveTag).
        //
        // Thin wrapper around AwardMatcher.Match (Awards/AwardMatcher.cs) -- the actual
        // matching logic lives there, pure and unit-tested, decoupled from live app state.
        // State/Continent are resolved here (cheap); CqZone/Dxcc are handed over as lazy
        // delegates so a LookupManager.Build() call only happens if some active award's
        // GroupBy actually needs it.
        // US_50_STATES eligibility gate for live GroupBy=State matching (MatchedAwardRuleId /
        // MatchedUnconfirmedAwardRuleId below). CONFIRMED live 2026-09-14: VE1JS (Canada, grid
        // FN64) was tagged "Worked All States - 15m Unconf" because GridToUsState is purely
        // geometric -- several Maidenhead squares straddling the border (FN64 included) resolve
        // to a US state regardless of which side of it the station actually is, and the old code
        // ran QRZ/grid state resolution unconditionally, with nothing checking the station's
        // actual DXCC entity first. Same "USA" gate already used everywhere else a US state gets
        // shown/matched (WsjtxClient.Display.cs's raw-decode row, WsjtxClient.cs:~3953's ShowStatus
        // country line) -- classification.Country is Jimmy's own ClassificationEngine result,
        // already normalized (EnqueueDecodeMessage.WsjtxCountry) to the literal "USA" regardless of
        // which provider (QRZ/Club Log) resolved it. Deliberately NOT IsDx/Continent: Canada and
        // the US share a continent (North America), so a continent-based gate would let every VE
        // station through too -- this needs actual DXCC-entity eligibility (291), not proximity.
        private string ResolveAwardState(EnqueueDecodeMessage d, string call)
        {
            if (d.EffectiveClassification().Country != "USA") return null;

            string qrzState = null;
            if (_wc.lookupManager != null && _wc.lookupManager.Enabled)
            {
                var stateRec = _wc.lookupManager.Build(call);
                qrzState = stateRec.State;
            }
            // Phase D (2026-09-14): canonical Semantic (was WsjtxMessage.Grid(d.Message)).
            string grid = d.EffectiveSemantic(_wc.myCall).Grid;
            return WsjtxClient.ResolveUsState(qrzState, string.IsNullOrEmpty(grid) ? null : WsjtxClient.GridToUsState(grid));
        }

        public string MatchedAwardRuleId(EnqueueDecodeMessage d)
        {
            string call = d.EffectiveSemantic(_wc.myCall).From;   // Stage 11 (was d.DeCall())
            if (string.IsNullOrEmpty(call)) return null;

            string state = ResolveAwardState(d, call);

            // Stage A6: Continent now comes from d.EffectiveClassification() (Jimmy's own
            // ClassificationEngine, resolved via LookupManager -- same source CqZone/Dxcc
            // below already use) instead of directly off the wire.
            var sem = d.EffectiveSemantic(_wc.myCall);
            return AwardMatcher.Match(
                _wc.activeAwardTags, call, state, d.EffectiveClassification().Continent,
                cqZoneLookup: () => { var rec = _wc.lookupManager.Enabled ? _wc.lookupManager.Build(call) : null; return rec?.CqZone ?? 0; },
                dxccLookup:   () => { var rec = _wc.lookupManager.Enabled ? _wc.lookupManager.Build(call) : null; return rec?.Dxcc   ?? 0; },
                wpxPrefix: sem.WpxPrefix, waeCountry: sem.WaeCountry, iota: sem.Iota);
        }

        // Same as MatchedAwardRuleId, against each active award's UnconfirmedSet instead of its
        // Set -- see AwardMatcher.MatchUnconfirmed's own comment.
        public string MatchedUnconfirmedAwardRuleId(EnqueueDecodeMessage d)
        {
            string call = d.EffectiveSemantic(_wc.myCall).From;   // Stage 11 (was d.DeCall())
            if (string.IsNullOrEmpty(call)) return null;

            string state = ResolveAwardState(d, call);

            var sem = d.EffectiveSemantic(_wc.myCall);
            return AwardMatcher.MatchUnconfirmed(
                _wc.activeAwardTags, call, state, d.EffectiveClassification().Continent,
                cqZoneLookup: () => { var rec = _wc.lookupManager.Enabled ? _wc.lookupManager.Build(call) : null; return rec?.CqZone ?? 0; },
                dxccLookup:   () => { var rec = _wc.lookupManager.Enabled ? _wc.lookupManager.Build(call) : null; return rec?.Dxcc   ?? 0; },
                wpxPrefix: sem.WpxPrefix, waeCountry: sem.WaeCountry, iota: sem.Iota);
        }

        // Category tag shown in the call-waiting row (e.g. "New DXCC", "WAS Needed"). WAS_NEEDED/
        // WAS_UNCONFIRMED/DXCC_UNCONFIRMED/ZONE_NEEDED are never assigned by DeriveCategory any
        // more (see its own comment) -- their cases stay only as a harmless fallback, matching
        // the enum's own "never remove" comment. STILL_NEEDED/STILL_UNCONFIRMED are the real
        // path for every checked award now, WAS/DXCC/WAZ included; the three keep their original
        // short wording (WAS Needed/WAS Unconf/DXCC Unconf/Zone Needed) since operators already
        // know those, while any other award (including new ones like 5-Band DXCC) gets its own
        // Rule Definition name.
        public string CategoryTag(EnqueueDecodeMessage d)
        {
            // Words from the wording file (Wording, 2026-09-30) -- display only; the award counts
            // that group by this text group the same whatever the words are.
            switch (d.Category)
            {
                case WsjtxClient.CallCategory.NEW_COUNTRY:         return Wording.Get("Tag.NewDxcc");
                case WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND: return Wording.Get("Tag.NewDxccOnBand");
                case WsjtxClient.CallCategory.ALWAYS_WANTED:       return Wording.Get("Tag.Wanted");
                case WsjtxClient.CallCategory.WANTED_CQ:
                    return "";  // pri field already shows the directed-to target
                case WsjtxClient.CallCategory.POTA:                return Wording.Get("Tag.Pota");
                case WsjtxClient.CallCategory.SOTA:                return Wording.Get("Tag.Sota");
                case WsjtxClient.CallCategory.WAS_NEEDED:          return Wording.Get("Tag.WasNeeded");
                case WsjtxClient.CallCategory.WAS_UNCONFIRMED:     return Wording.Get("Tag.WasUnconf");
                case WsjtxClient.CallCategory.DXCC_UNCONFIRMED:    return Wording.Get("Tag.DxccUnconf");
                case WsjtxClient.CallCategory.ZONE_NEEDED:         return Wording.Get("Tag.ZoneNeeded");
                case WsjtxClient.CallCategory.STILL_NEEDED:
                case WsjtxClient.CallCategory.STILL_UNCONFIRMED:
                    return AwardTag(d, Tag(d)?.ShortName);
                default:                               return "";
            }
        }

        // The award's tag for the calling/working status (2026-10-08): its Status name, else its
        // Short name, else as in the list -- or nothing when the award is set not to show in the
        // status. Only the status wording; matching, ranking and every other label are unchanged.
        public string StatusTag(EnqueueDecodeMessage d)
        {
            if (d.Category != WsjtxClient.CallCategory.STILL_NEEDED && d.Category != WsjtxClient.CallCategory.STILL_UNCONFIRMED)
                return CategoryTag(d);
            var tag = Tag(d);
            if (tag != null && !tag.ShowInStatus) return "";
            string name = !string.IsNullOrWhiteSpace(tag?.StatusName) ? tag.StatusName : tag?.ShortName;
            return AwardTag(d, name);
        }

        // "<name> Needed" / "<name> Unconf". WAS, WAZ and DXCC keep their own short wording
        // (WAS Needed, Zone Needed, DXCC Unconf) unless the award was given a name of its own.
        private string AwardTag(EnqueueDecodeMessage d, string ownName)
        {
            bool needed = d.Category == WsjtxClient.CallCategory.STILL_NEEDED;
            return AwardLabel(d.MatchedAwardRuleId, ownName, AwardDisplayName(d), needed);
        }

        // The label itself, from what names the award (2026-10-12): the same words for a decode
        // in the station lists and for a spot (SpotRows.AwardLabels), from the same wording
        // file. ownName: the award's own short name, when it has one. fallbackName: its full
        // name, used when it has no short name and is not WAS, WAZ or DXCC.
        internal static string AwardLabel(string ruleId, string ownName, string fallbackName, bool needed)
        {
            if (string.IsNullOrWhiteSpace(ownName))
            {
                if (needed && ruleId == "WAS") return Wording.Get("Tag.WasNeeded");
                if (needed && ruleId == "WAZ") return Wording.Get("Tag.ZoneNeeded");
                if (!needed && ruleId == "WAS") return Wording.Get("Tag.WasUnconf");
                if (!needed && ruleId == "DXCC") return Wording.Get("Tag.DxccUnconf");
            }
            string award = string.IsNullOrWhiteSpace(ownName) ? (fallbackName ?? "").Trim() : ownName.Trim();
            return Wording.Fill(needed ? "Tag.AwardNeeded" : "Tag.AwardUnconf", ("Award", award));
        }

        private WsjtxClient.ActiveAwardTag Tag(EnqueueDecodeMessage d) =>
            !string.IsNullOrEmpty(d.MatchedAwardRuleId) && _wc.activeAwardTags.TryGetValue(d.MatchedAwardRuleId, out var tag) ? tag : null;

        // Looks up the display name of whichever active award this message matched
        // (stashed on the message by DeriveCategory/CheckAwardAlert), falling back to a
        // generic label if the rule can't be found (e.g. unchecked between match and display).
        public string AwardDisplayName(EnqueueDecodeMessage d)
        {
            var tag = Tag(d);
            if (tag != null) return string.IsNullOrWhiteSpace(tag.ShortName) ? tag.RuleName : tag.ShortName.Trim();
            return "Still";
        }
    }
}
