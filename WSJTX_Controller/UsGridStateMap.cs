using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace WSJTX_Controller
{
    internal static class UsGridStateMap
    {
        internal static readonly Dictionary<string, string> Map;

        static UsGridStateMap()
        {
            Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string path = FindGridDat();
            if (path != null)
                LoadGridDat(path);
        }

        internal static bool TryGetState(string grid, out string state)
        {
            state = null;
            if (grid == null || grid.Length < 4) return false;
            return Map.TryGetValue(grid.Substring(0, 4), out state);
        }

        // Release-audit finding, 2026-08-20: a 4-char grid square straddling a state border is
        // stored here as a compound value like "MN-WI" (see LoadGridDat's own comment) --
        // exactly right for DISPLAY (BuildCallWaitingRow, the Raw Decodes row), but every
        // set-membership MATCHING call site (AwardTagger.IsHrcWasNeeded/IsHrcWasUnconfirmed,
        // AwardMatcher's RuleGroupBy.State branch) used to do a plain exact-string
        // HashSet.Contains(state) -- "MN-WI" never matches a set containing "MN" or "WI"
        // individually, so a station in a genuinely still-needed state, heard on a border grid
        // square with no QRZ-cached single-state answer available, silently never got tagged as
        // needed -- and via AwardMatcher, could even be treated as already-worked/not-needed and
        // hidden from the call queue entirely: a real lost QSO opportunity, not just a missing
        // notification. Shared here so every matching call site gets the fix once, matching
        // ResolveUsState's own "one shared implementation, directly unit-testable" reasoning.
        internal static bool StateSetContains(string state, ICollection<string> set)
        {
            if (string.IsNullOrEmpty(state) || set == null || set.Count == 0) return false;
            if (set.Contains(state)) return true; // exact match -- the common, non-compound case
            if (state.IndexOf('-') < 0) return false;
            foreach (string part in state.Split('-'))
                if (set.Contains(part)) return true;
            return false;
        }

        // Jimmy Next's own copy of WSJT-X's grid.dat, shipped in Resources (2026-12-17): Jimmy Next
        // never needs or reads a WSJT-X install. Nexus's own grid table keeps one state per
        // square, which would drop the second state of 165 border squares and never name Rhode
        // Island or Delaware; this file lists every state a square touches.
        private static string FindGridDat()
        {
            try
            {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string shipped = Path.Combine(exeDir, "Resources", "grid.dat");
                if (File.Exists(shipped)) return shipped;
            }
            catch { }
            return null;
        }

        private static void LoadGridDat(string path)
        {
            try
            {
                string prefix = null;
                foreach (string raw in File.ReadLines(path))
                {
                    string line = raw.TrimEnd();
                    if (line.Length == 0) continue;

                    // Group header: exactly 2 letters followed by <
                    // e.g. "EN<"
                    if (line.Length == 3 && line[2] == '<' &&
                        char.IsLetter(line[0]) && char.IsLetter(line[1]))
                    {
                        prefix = line.Substring(0, 2).ToUpperInvariant();
                        continue;
                    }

                    // Data line: indented, e.g. "\t34:MN-WI," or "\t34:MN-WI>". WSJT-X's own file
                    // indents FN51 (Rhode Island) with spaces, which a tab-only check skipped.
                    // "#" lines are the shipped copy's credit.
                    if (prefix == null || !char.IsWhiteSpace(line[0])) continue;

                    string content = line.TrimStart();
                    int colon = content.IndexOf(':');
                    if (colon < 0) continue;

                    string suffix = content.Substring(0, colon).Trim();
                    string stateRaw = content.Substring(colon + 1);

                    // Remove trailing comma or >
                    if (stateRaw.Length > 0)
                    {
                        char last = stateRaw[stateRaw.Length - 1];
                        if (last == ',' || last == '>')
                            stateRaw = stateRaw.Substring(0, stateRaw.Length - 1);
                    }
                    stateRaw = stateRaw.Trim();

                    if (suffix.Length == 0 || stateRaw.Length == 0) continue;

                    string key = prefix + suffix;
                    if (key.Length == 4)
                        Map[key] = stateRaw;
                }
            }
            catch { }
        }
    }
}
