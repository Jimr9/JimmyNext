using System;
using System.Collections.Generic;
using System.Linq;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // Pure call-queue ranking/ordering logic, extracted from WsjtxClient so it can be
    // unit-tested directly (JimmyTests references Jimmy.exe as a compiled binary with no
    // InternalsVisibleTo, so only public members of plain classes are ever reachable from
    // tests -- this is the only way to get automated coverage on ranking/tie-break logic).
    //
    // Deliberately scoped to ranking/ordering only. Category *derivation* (matching a decode
    // against HRC caches, Club Log lookups, active award tags, POTA/SOTA state) stays in
    // WsjtxClient -- it depends on live app state (Controller.activeAwardRuleIds, lookupManager
    // entity data, activeAwardTags) that doesn't belong in a decoupled ranking module. This
    // class assumes Category/Priority/Distance/Azimuth/Snr/SequenceNumber are already set on
    // the EnqueueDecodeMessage before Rank(...)/Compare(...) are called.
    //
    // CallCategory/RankMethods remain nested inside WsjtxClient (not moved here) because ~160
    // call sites across Controller.cs, OptionsDlg.cs, RankOrderDlg.cs, and
    // Messages/Out/DecodeMessage.cs already reference them as WsjtxClient.CallCategory /
    // WsjtxClient.RankMethods -- moving the enums would force a large, purely mechanical rename
    // with no decoupling benefit. Only the algorithms/weight tables move.
    //
    // Phase B (2026-09-14): this class's own identity reads (SetRank's debug trace,
    // CompareRank/Compare's LoTW tiebreak) read `d.Semantic?.From` -- the canonical identity
    // DirectApplyDecodes now stores AT INGRESS on every decode (Nexus's own parse when an
    // envelope exists, the same Phase-A-hardened fallback otherwise) -- rather than calling
    // EffectiveSemantic(myCall) or the raw DeCall() DTO method. This is what let this class
    // drop its "no myCall" exception without actually taking a myCall parameter: the identity
    // now travels WITH the message, so there is nothing left to re-derive here. The `?? d.
    // DeCall()` fallback stays only for an EnqueueDecodeMessage built by a test helper that
    // bypasses DirectApplyDecodes entirely (Phase E migrates those); it is never exercised for
    // anything that went through real ingress, live or test.
    public class CallQueueRanker
    {
        public const int NonDefaultTierBase = 100_000_000;
        public const int CategoryTierRange = 1_000_000;
        public const int OffBeamRank = -91;
        public static int BeamWidth = 90;
        private const int EarthDiameter = 40000;

        // "Most recent first" / "Oldest first" order by the authoritative last-heard value
        // (EnqueueDecodeMessage.LastHeardUtc) through this ONE pure helper, so the sort POLICY
        // stays decoupled from the Age/last-heard implementation and can be changed later.
        // Returns a nominal-15-second "period bucket" since a fixed 2025 epoch: monotonic in
        // real time, roughly period-granular, and always far below NonDefaultTierBase (~3.5M
        // in 2026, +~2M/year) so DEFAULT-tier rank arithmetic is unaffected. Unstamped
        // (default) last-heard -> 0, i.e. treated as unknown, never "infinitely old".
        private static readonly long LastHeardEpochTicks = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        public static int LastHeardBucket(DateTime lastHeardUtc)
        {
            if (lastHeardUtc.Ticks <= LastHeardEpochTicks) return 0;
            long bucket = (lastHeardUtc.Ticks - LastHeardEpochTicks) / TimeSpan.TicksPerSecond / 15;
            if (bucket < 0) return 0;
            if (bucket > int.MaxValue) return int.MaxValue;
            return (int)bucket;
        }

        // Category tier levels (higher = ranked earlier in queue).
        // DEFAULT is always tier 0 (uses sort scores, not this table).
        public Dictionary<WsjtxClient.CallCategory, int> categoryWeight = new Dictionary<WsjtxClient.CallCategory, int>
        {
            { WsjtxClient.CallCategory.DEFAULT,             0 },
            { WsjtxClient.CallCategory.NEW_COUNTRY,         3 },
            { WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND, 4 },
            { WsjtxClient.CallCategory.TO_MYCALL,           5 },
            { WsjtxClient.CallCategory.MANUAL_SEL,          4 },
            { WsjtxClient.CallCategory.WANTED_CQ,           2 },
            { WsjtxClient.CallCategory.POTA,                0 },
            { WsjtxClient.CallCategory.SOTA,                0 },
            { WsjtxClient.CallCategory.ALWAYS_WANTED,       1 },
            { WsjtxClient.CallCategory.WAS_NEEDED,          0 },
            { WsjtxClient.CallCategory.WAS_UNCONFIRMED,     0 },
            { WsjtxClient.CallCategory.DXCC_UNCONFIRMED,    0 },
            { WsjtxClient.CallCategory.ZONE_NEEDED,         0 },
            { WsjtxClient.CallCategory.STILL_NEEDED,        0 },
            { WsjtxClient.CallCategory.STILL_UNCONFIRMED,   0 },
        };

        // Categories that Alt+N is allowed to call. DEFAULT is never callable by Alt+N.
        public List<WsjtxClient.CallCategory> callingEnabled = new List<WsjtxClient.CallCategory>
        {
            WsjtxClient.CallCategory.TO_MYCALL,
            WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND,
            WsjtxClient.CallCategory.NEW_COUNTRY,
            WsjtxClient.CallCategory.WANTED_CQ,
            WsjtxClient.CallCategory.ALWAYS_WANTED,
            WsjtxClient.CallCategory.DEFAULT,
        };

        public List<WsjtxClient.RankMethods> rankOrderList = new List<WsjtxClient.RankMethods> { WsjtxClient.RankMethods.MOST_RECENT };
        public WsjtxClient.RankMethods? rankBeamMethod = null;
        public WsjtxClient.RankMethods rankMethod = WsjtxClient.RankMethods.DIST_DECR;
        public int rankMethodIdx = 0;

        // Replace the entire categoryWeight table (loaded from INI or set by Phase 4 UI).
        // Validates that all entries are present and DEFAULT is 0. Returns false (no change
        // applied) if the table is null or DEFAULT isn't 0, matching prior behavior.
        public bool ApplyCategoryWeights(Dictionary<WsjtxClient.CallCategory, int> weights)
        {
            if (weights == null) return false;
            // Merge defaults for any keys absent in the loaded table (handles old INI with extra
            // entries and new UI that hides POTA/SOTA). Missing hidden categories default to 0.
            foreach (WsjtxClient.CallCategory cat in Enum.GetValues(typeof(WsjtxClient.CallCategory)))
            {
                if (!weights.ContainsKey(cat))
                {
                    int defaultTier;
                    categoryWeight.TryGetValue(cat, out defaultTier);
                    weights[cat] = defaultTier;
                }
            }
            if (weights[WsjtxClient.CallCategory.DEFAULT] != 0) return false;  // DEFAULT must always be 0
            categoryWeight = weights;
            return true;
        }

        // Whether POTA (which ranks with Directed CQ) stands above `cat` in the operator's Priorities
        // order -- then a POTA-marked station shows POTA first and takes POTA's place in the list
        // (Jim, 2026-12-21: the operator's order wins, new countries included). A tie keeps the
        // station's own kind first, as Nexus does.
        public bool PotaOutranks(WsjtxClient.CallCategory cat)
        {
            if (cat == WsjtxClient.CallCategory.POTA) return false;
            if (!callingEnabled.Contains(WsjtxClient.CallCategory.WANTED_CQ)) return false;   // POTA calls turned off
            WsjtxClient.CallCategory key = (cat == WsjtxClient.CallCategory.SOTA || cat == WsjtxClient.CallCategory.MANUAL_SEL)
                ? WsjtxClient.CallCategory.WANTED_CQ : cat;
            categoryWeight.TryGetValue(WsjtxClient.CallCategory.WANTED_CQ, out int pota);
            int own = 0;
            if (key != WsjtxClient.CallCategory.DEFAULT) categoryWeight.TryGetValue(key, out own);
            return key == WsjtxClient.CallCategory.DEFAULT ? true : pota > own;
        }

        // Apply calling priorities (loaded from INI or set by dialog).
        public void ApplyCallingPriorities(List<WsjtxClient.CallCategory> enabled)
        {
            callingEnabled = enabled ?? new List<WsjtxClient.CallCategory>
            {
                WsjtxClient.CallCategory.TO_MYCALL, WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND,
                WsjtxClient.CallCategory.NEW_COUNTRY, WsjtxClient.CallCategory.WANTED_CQ,
                WsjtxClient.CallCategory.ALWAYS_WANTED, WsjtxClient.CallCategory.DEFAULT,
            };
        }

        // Awards only label a station, never remove one (KG4QWH, 2026-12-10): with DXCC checked
        // and the USA worked but unconfirmed, every US station was labelled "worked, unconfirmed"
        // and, that filter being off, dropped -- although "Ordinary CQ" was on. An award
        // label whose own filter is off is filtered as an ordinary station (Ordinary CQ),
        // for listing and Alt+N alike; the label itself stays for tags and speech.
        public WsjtxClient.CallCategory FilterCategory(WsjtxClient.CallCategory cat)
        {
            if ((cat == WsjtxClient.CallCategory.STILL_NEEDED || cat == WsjtxClient.CallCategory.STILL_UNCONFIRMED)
                && !callingEnabled.Contains(cat))
                return WsjtxClient.CallCategory.DEFAULT;
            return cat;
        }

        // POTA, SOTA, and MANUAL_SEL are hidden from the Call Filters UI; they follow the Directed CQ entry.
        public bool IsCallingEnabled(WsjtxClient.CallCategory cat)
        {
            if (cat == WsjtxClient.CallCategory.POTA || cat == WsjtxClient.CallCategory.SOTA || cat == WsjtxClient.CallCategory.MANUAL_SEL)
                cat = WsjtxClient.CallCategory.WANTED_CQ;
            return callingEnabled.Contains(cat);
        }

        public void RankMethodIdxChanged(int idx)
        {
            WsjtxClient.RankMethods method = (WsjtxClient.RankMethods)idx;
            // Only the contiguous AZ_* block (6..13) is a beam heading -- a value past it
            // (OLDEST_FIRST) is an ordinary sort method, not a beam direction.
            if (idx >= (int)WsjtxClient.RankMethods.AZ_NQUAD && idx <= (int)WsjtxClient.RankMethods.AZ_NWQUAD)
                ApplySortOrder(new List<WsjtxClient.RankMethods>(rankOrderList), method);
            else
                ApplySortOrder(new List<WsjtxClient.RankMethods> { method }, null);
        }

        public void ApplySortOrder(List<WsjtxClient.RankMethods> orderList, WsjtxClient.RankMethods? beamMethod)
        {
            rankOrderList = (orderList != null && orderList.Count > 0)
                ? new List<WsjtxClient.RankMethods>(orderList)
                : new List<WsjtxClient.RankMethods> { WsjtxClient.RankMethods.MOST_RECENT };
            rankBeamMethod = beamMethod;

            // Keep legacy rankMethod in sync for backward compatibility
            if (beamMethod.HasValue)
                rankMethod = beamMethod.Value;
            else if (rankOrderList.Count > 0)
                rankMethod = rankOrderList[0];
            else
                rankMethod = WsjtxClient.RankMethods.MOST_RECENT;

            rankMethodIdx = (int)rankMethod;
        }

        public bool IsPrimarySort(WsjtxClient.RankMethods method)
        {
            return rankOrderList.Count > 0 && rankOrderList[0] == method;
        }

        // True when the current sort order depends on the authoritative last-heard value
        // (MOST_RECENT / OLDEST_FIRST) as primary sort OR as a tie-breaker -- so a queued
        // station's last-heard refresh should trigger a re-sort. Beam mode ranks purely by
        // heading, so last-heard never affects order there.
        public bool SortDependsOnLastHeard() =>
            !rankBeamMethod.HasValue
            && (rankOrderList.Contains(WsjtxClient.RankMethods.MOST_RECENT)
                || rankOrderList.Contains(WsjtxClient.RankMethods.OLDEST_FIRST));

        public int RegularSortScore(WsjtxClient.RankMethods method, EnqueueDecodeMessage d)
        {
            switch (method)
            {
                case WsjtxClient.RankMethods.CALL_ORDER:  return -1 * d.SequenceNumber;
                // 2026-09-09: freshest station first (higher bucket -> higher rank -> earlier
                // in the descending sort). SequenceNumber remains the deterministic final
                // tie-breaker in Compare/CompareRank when two stations' last-heard are equal.
                case WsjtxClient.RankMethods.MOST_RECENT:  return LastHeardBucket(d.LastHeardUtc);
                case WsjtxClient.RankMethods.OLDEST_FIRST: return -LastHeardBucket(d.LastHeardUtc);
                // Stage A6: Distance now comes from d.EffectiveClassification() (GeoMath,
                // via ClassificationEngine) instead of directly off the wire.
                case WsjtxClient.RankMethods.DIST_DECR:   return d.EffectiveClassification().Distance;
                case WsjtxClient.RankMethods.DIST_INCR:   { int dist = d.EffectiveClassification().Distance; return dist < 0 ? dist : EarthDiameter - dist; }
                case WsjtxClient.RankMethods.SNR_DECR:    return d.Snr;
                case WsjtxClient.RankMethods.SNR_INCR:    return d.Snr * -1;
                // Open Spotting Network chance, best first; no score after every scored station.
                case WsjtxClient.RankMethods.SCORE_DECR:  return OpenSpotting.SortScore(d.EffectiveSemantic(null).From);
                default:                                  return 0;
            }
        }

        // Category and Priority assumed already set (DeriveCategory called before this, in WsjtxClient).
        //
        // For non-DEFAULT categories: place the call in a tier band far above any DEFAULT
        // sort score. NonDefaultTierBase (100M) is well above the max practical DEFAULT sort
        // score (~8M for MOST_RECENT). CategoryTierRange (1M) separates adjacent tiers. Within
        // a tier, user sort methods (then CALL_ORDER) break ties via Compare/CompareRank --
        // SequenceNumber is NOT embedded here.
        //
        // For DEFAULT calls: use the existing sort-score logic unchanged.
        //
        // debugLog, if supplied, receives the same trace text WsjtxClient.DebugOutput used to
        // log directly -- kept as an optional callback so this class has no dependency on
        // WsjtxClient's debug/DebugOutput plumbing.
        public void SetRank(EnqueueDecodeMessage d, Action<string> debugLog = null)
        {
            // A POTA-marked station takes POTA's place when the operator ranks POTA higher (PotaOutranks).
            bool potaFirst = d.PotaMark && PotaOutranks(d.Category);
            if (d.Category != WsjtxClient.CallCategory.DEFAULT || potaFirst)
            {
                // POTA, SOTA, and MANUAL_SEL are hidden from List Priorities UI; they rank with Directed CQ.
                WsjtxClient.CallCategory tierKey = (potaFirst || d.Category == WsjtxClient.CallCategory.POTA || d.Category == WsjtxClient.CallCategory.SOTA
                                        || d.Category == WsjtxClient.CallCategory.MANUAL_SEL)
                    ? WsjtxClient.CallCategory.WANTED_CQ : d.Category;
                int tier;
                if (!categoryWeight.TryGetValue(tierKey, out tier)) tier = 0;
                d.Rank = NonDefaultTierBase + (CategoryTierRange * tier);
                debugLog?.Invoke($"SetRank: '{d.EffectiveSemantic(null).From}' cat:{d.Category} tierKey:{tierKey} tier:{tier} rank:{d.Rank}");
                return;
            }

            if (rankBeamMethod.HasValue)
            {
                // CalcAzRank uses rankMethod field for heading; rankMethod is kept in sync with rankBeamMethod
                // Stage A6: Azimuth now comes from d.EffectiveClassification() instead of directly off the wire.
                d.Rank = CalcAzRank(d.EffectiveClassification().Azimuth);
                debugLog?.Invoke($"SetRank: '{d.EffectiveSemantic(null).From}' cat:DEFAULT beam rank:{d.Rank}");
                return;
            }

            d.Rank = RegularSortScore(rankOrderList.Count > 0 ? rankOrderList[0] : WsjtxClient.RankMethods.MOST_RECENT, d);
            debugLog?.Invoke($"SetRank: '{d.EffectiveSemantic(null).From}' cat:DEFAULT sort rank:{d.Rank}");
        }

        public int CalcAzRank(int az)
        {
            if (az < 0) return OffBeamRank;

            int heading = ((int)rankMethod - (int)WsjtxClient.RankMethods.AZ_NQUAD) * 45;
            int minAz = heading - (BeamWidth / 2);
            int maxAz = heading + (BeamWidth / 2);

            if (minAz < 0)
            {
                minAz = (minAz + BeamWidth) % 360;
                maxAz += BeamWidth;
                heading = (heading + BeamWidth) % 360;
                az = (az + BeamWidth) % 360;
            }

            if (az < minAz || az > maxAz) return OffBeamRank;

            int res = -1 * Math.Abs(az - heading);
            return res;
        }

        // Returns positive if 'existing' should remain before 'incoming' (higher priority).
        // Used by AddCall to find the correct insertion point, and mirrors Compare's order.
        // isLoTWUser/lotwBoostEnabled are passed in rather than referencing LookupManager
        // directly, keeping this class free of any dependency beyond plain data.
        public int CompareRank(EnqueueDecodeMessage existing, EnqueueDecodeMessage incoming, Func<string, bool> isLoTWUser, bool lotwBoostEnabled)
        {
            int cmp = existing.Rank.CompareTo(incoming.Rank);
            if (cmp != 0) return cmp;

            // Same rank. For beam or non-DEFAULT same-tier, primary sort is NOT embedded in
            // .Rank, so apply all rankOrderList methods. For DEFAULT same primary score,
            // skip the first (already in .Rank) and apply secondary/tertiary methods.
            IEnumerable<WsjtxClient.RankMethods> tiebreakers;
            if (rankBeamMethod.HasValue || existing.Rank >= NonDefaultTierBase)
                tiebreakers = rankOrderList;
            else
                tiebreakers = rankOrderList.Skip(1);

            foreach (var method in tiebreakers)
            {
                cmp = RegularSortScore(method, existing).CompareTo(RegularSortScore(method, incoming));
                if (cmp != 0) return cmp;
            }
            // LoTW boost tiebreaker: prefer LoTW users when all other criteria are equal.
            // Only fires for DEFAULT-category calls (non-DEFAULT ranks differ by >= CategoryTierRange).
            if (lotwBoostEnabled && isLoTWUser != null && existing.Rank < NonDefaultTierBase)
            {
                bool exLoTW = isLoTWUser(existing.EffectiveSemantic(null).From);
                bool inLoTW = isLoTWUser(incoming.EffectiveSemantic(null).From);
                if (exLoTW != inLoTW) return exLoTW ? 1 : -1;
            }
            // Final tiebreaker: CALL_ORDER (oldest first = lower SequenceNumber first).
            return incoming.SequenceNumber.CompareTo(existing.SequenceNumber);
        }

        // Used by WsjtxClient.SortCalls() for the full-list descending sort (q before p when
        // Compare(p, q, ...) > 0, matching List<T>.Sort's comparator contract). Mirrors
        // CompareRank exactly but with the opposite (descending) argument convention that
        // list.Sort expects -- kept as a separate method rather than a re-derivation of
        // CompareRank to avoid changing either's behavior in this pass.
        public int Compare(EnqueueDecodeMessage p, EnqueueDecodeMessage q, Func<string, bool> isLoTWUser, bool lotwBoostEnabled)
        {
            int cmp = q.Rank.CompareTo(p.Rank);
            if (cmp != 0) return cmp;

            IEnumerable<WsjtxClient.RankMethods> tiebreakers;
            if (rankBeamMethod.HasValue || q.Rank >= NonDefaultTierBase)
                tiebreakers = rankOrderList;
            else
                tiebreakers = rankOrderList.Skip(1);

            foreach (var method in tiebreakers)
            {
                cmp = RegularSortScore(method, q).CompareTo(RegularSortScore(method, p));
                if (cmp != 0) return cmp;
            }
            if (lotwBoostEnabled && isLoTWUser != null && q.Rank < NonDefaultTierBase)
            {
                bool qLoTW = isLoTWUser(q.EffectiveSemantic(null).From);
                bool pLoTW = isLoTWUser(p.EffectiveSemantic(null).From);
                if (qLoTW != pLoTW) return qLoTW ? 1 : -1;
            }
            return p.SequenceNumber.CompareTo(q.SequenceNumber);
        }
    }
}
