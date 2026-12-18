namespace WSJTX_Controller
{
    // Nexus's worked-before facts for one decode, as the engine put them on its DecodeRow.
    internal sealed class NexusWorkedFlags
    {
        public bool Worked, WorkedBand, NewDxcc, NewBand;
        public string Country;
    }

    // Worked before, new country and new band are Nexus's (2026-12-17, operator): the engine puts
    // them on every decode from the log Nexus keeps, by the same country list Jimmy now uses. Six
    // weeks of the shadow comparison this replaces agreed on every decode since 2026-11-06
    // (28,910 of 28,910 on 2026-12-12). Jimmy's own answer stays only for a decode that arrives
    // without Nexus's facts (the replay tests' stand-in engine).
    //   NewCall        = !worked
    //   NewCallOnBand  = !worked_band            (true when the band is not known, as before)
    //   NewCountry     = new_dxcc                (when both sides placed the call in a country)
    //   NewCountryBand = new_dxcc || new_band    (true when the band is not known, as before)
    internal static class NexusWorked
    {
        public static void Apply(ClassifiedCall c, NexusWorkedFlags n, string band)
        {
            if (c == null || n == null) return;
            bool bandKnown = !string.IsNullOrEmpty(band);
            c.IsNewCallAnyBand = !n.Worked;
            c.IsNewCallOnBand = !bandKnown || !n.WorkedBand;
            if (!string.IsNullOrEmpty(c.Country) && !string.IsNullOrEmpty(n.Country))
            {
                c.IsNewCountry = n.NewDxcc;
                c.IsNewCountryOnBand = !bandKnown || n.NewDxcc || n.NewBand;
            }
        }
    }
}
