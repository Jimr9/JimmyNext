using System.Collections.Generic;

namespace WSJTX_Controller
{
    // WSPR (2026-12-22): the dial for each band, exactly Nexus's own table (tempo-app bandplan.rs
    // wspr_band_plan, itself WSJT-X's defaults), index-aligned with WsjtxClient.BandMeters
    // (160, 80, 60, 40, 30, 20, 17, 15, 12, 10, 6 m). Fixed worldwide, so not on the
    // FT Frequencies page. Nexus has no 60 m WSPR dial, so neither do we.
    internal static class WsprBandPlan
    {
        private static readonly long?[] Hz =
        {
            1836600, 3568600, null, 7038600, 10138700, 14095600, 18104600, 21094600, 24924600, 28124600, 50293000,
        };

        internal static long? DialHz(int bandIdx) =>
            bandIdx >= 0 && bandIdx < Hz.Length ? Hz[bandIdx] : null;

        internal static int? DialKHz(int bandIdx) =>
            DialHz(bandIdx) is long hz ? (int?)(hz / 1000) : null;

        // The bands WSPR can go to, as "20m" labels, low to high.
        internal static IEnumerable<int> BandIndexes()
        {
            for (int i = 0; i < Hz.Length; i++)
                if (Hz[i] != null) yield return i;
        }
    }
}
