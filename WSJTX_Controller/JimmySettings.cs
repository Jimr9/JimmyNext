using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;

namespace WSJTX_Controller
{
    // First slice of settings/INI extraction (Phase 2 of the modernization plan):
    // the Advanced Call Layout display flags, modeled on HotkeyConfig.cs's
    // LoadFromIni/SaveToIni pattern. Deliberately scoped small -- Controller.Form_Load
    // has ~270 more interleaved settings reads (plus a legacy Properties.Settings.Default
    // migration path) that stay inline for now rather than risk a single large,
    // hard-to-review diff. See the modernization plan doc for the full rationale.
    //
    // LoadFromIni intentionally preserves an existing quirk rather than "fixing" it:
    // AdvancedCallLayout reads as `== "True"` (missing/empty key -> false) while the
    // other three read as `!= "False"` (missing/empty key -> true) -- this mismatch
    // already existed in Controller.Form_Load and is preserved here byte-for-byte
    // rather than silently changed as part of a refactor.
    public class JimmySettings
    {
        public bool AdvancedCallLayout { get; set; } = true;
        public bool AdvShowTx1 { get; set; } = true;
        public bool AdvShowTx2 { get; set; } = true;
        public bool AdvShowRaw { get; set; } = true;

        // Independent of AdvancedCallLayout/AdvShowTx1/2/Raw -- this is a separate feature
        // (DX Spot Watch), not part of the Advanced Call Layout display. Opt-in, default off.
        public bool ShowSpotWatch { get; set; } = false;

        // Smart QSO Start (2.0.63): OFF preserves today's Enter behaviour exactly (reply
        // immediately). ON means "work this station when it is appropriate" instead -- see
        // TargetMonitor/WsjtxClient.StationWatch.cs. Opt-in, default off so nothing changes for
        // an operator who never visits Options for it.
        public bool SmartQsoStartEnabled { get; set; } = false;

        // "Start after target not heard for: N receive periods" -- 1-10, default 2. Counts
        // completed, appropriate-parity receive opportunities, not wall-clock seconds (see
        // TargetMonitor.OnReceivePeriodComplete's own comment for exactly what counts).
        public int SmartStartSilencePeriods { get; set; } = 2;
        // Smart Mode: quiet periods to wait after the target was last heard working ANOTHER
        // station (operator, 2026-10-01, TG9ADQ) -- a busy pile-up station is often missed by one
        // decode pass mid-QSO. The larger of this and SmartStartSilencePeriods applies then.
        public int SmartStartBusyQuietPeriods { get; set; } = 2;

        // Operator request (2026-09-13), reworked 2026-09-22 from "busy dead-end" round counting
        // into a consecutive target-not-heard limit -- same setting/storage key kept for profile
        // compatibility, new meaning: how many COMPLETED Smart Start calling-over transmissions in
        // a row may go out to one target with NO live decode from it at all (a decode showing the
        // target busy with someone else still resets this -- see TargetMonitor.TargetNotHeardStreak
        // and NoteCallOverCompletedAndCheckNotHeardLimit for exactly what counts) before Smart
        // Start disarms itself: the target may be gone, or propagation may have changed.
        // Adjustable, 1-20, default 4 so nothing changes for an operator who never visits Options
        // for it.
        public int SmartStartMaxStandbyRounds { get; set; } = 4;

        // Operator request (2026-09-13): an absolute wall-clock backstop on the WHOLE Smart Start
        // effort, independent of the Repeat Limit (which only counts actual transmitted calls) and
        // the consecutive target-not-heard limit above -- "so they know an hour later their radio
        // will not start trying to call the station," regardless of how many calls/silent rounds
        // happened. Minutes; 0 = no limit (today's behavior, and the default).
        // Counts from the ORIGINAL arm time and is NOT reset by a busy-yield/resume cycle -- only
        // a fresh Start() (arming on a target) resets it. See TargetMonitor.ArmedAtUtc.
        public int SmartStartTimeLimitMinutes { get; set; } = 0;

        // Operator request (2026-10-05, HK3TY calling CQ through 20 of our calls while others on
        // the list came free): after this many calls with no answer, Smart Mode tries another
        // station on its list that is free right now; the one it leaves stays on the list and gets
        // a full turn again when it comes back. 0-20; 0 = never (the default, unchanged behavior).
        public int SmartStartCallsBeforeSwitch { get; set; } = 0;

        // Say which call Smart Mode is on (operator, 2026-12-10): "K1ABC, call 3 of 10" after each
        // call, counted per station; every N calls (1 = every call). Off by default. The wording
        // and timing are the "Smart Mode call attempt" notification's.
        public bool SmartStartAnnounceAttempts { get; set; } = false;
        public int SmartStartAnnounceEvery { get; set; } = 1;

        // The same count for a station called with Smart Mode off (KF4CCG, 2026-12-15): "K1ABC,
        // call 2 of 10" after each call, out of the Repeat limit. Its own switch, off by default;
        // wording and timing are the "Call attempt (Smart Mode off)" notification's.
        public bool ManualCallAnnounceAttempts { get; set; } = false;

        // Calling CQ, a station picked during a QSO waits on Smart Mode's list and is worked when
        // that QSO ends, instead of replacing it (operator, 2026-12-12). Off by default.
        public bool SmartModeForCqPicks { get; set; } = false;

        // How many stations Smart Mode's list holds, 1-10 (operator, 2026-10-02; per profile and in
        // Options since 2026-10-06, so a contest profile can keep 1 and a DX profile 5). A profile
        // without its own value takes the one set by hand in Shared.ini before then, else 3.
        public int SmartModeStations { get; set; } = WsjtxClient.DefaultSmartModeStations;

        // VP5/K5UR live incident (2026-09-14): the KA1BMF active-partner-working-another guard
        // (WsjtxClient.cs) used to yield the contact the very first time it saw the partner send
        // a substantive over to someone else -- too eager for a big pileup-running DX station
        // genuinely juggling several simultaneous QSOs by hand. 1-6, default 2 (tolerate one
        // interleaved reply before concluding abandonment); 1 restores the original immediate-
        // yield behavior. Counts distinct other-station transmit periods, not decodes -- see
        // WsjtxClient's own _otherPartyOverStrikes comment. Applies to manual/Enter-started QSOs
        // and Smart-Start-originated ones alike (one shared guard) -- it lives in this settings
        // group for lack of a better home, not because it is Smart-Start-only. The existing
        // Repeat Limit and Smart Start time limit remain authoritative regardless of this value.
        public int OtherStationRepliesBeforeYielding { get; set; } = 2;

        // Appearance (list font size + colors) -- defaults match the app's original
        // hardcoded look exactly, so nothing changes for anyone who never opens the
        // new Appearance tab. Colors are stored as ARGB ints (unambiguous, no named-
        // color parsing needed) rather than as strings.
        public int ListFontSize { get; set; } = 10;
        public Color ListBackColor { get; set; } = SystemColors.Window;
        public Color ListForeColor { get; set; } = SystemColors.WindowText;
        public Color ListAltRowColor { get; set; } = Color.FromArgb(233, 233, 233);

        // The look of every window (AppLook.cs, 2026-10-12). AppTheme is a LookTheme: Default,
        // Dark, High Contrast or Follow Windows. AppTextPercent (100, 125 or 150) makes the text
        // of every window larger; it is separate from the list font size above, which stays the
        // lists' own size, and from row spacing. All three default to how it always looked.
        public int AppTheme { get; set; } = 0;
        public int AppTextPercent { get; set; } = 100;
        public bool RowSpacingComfortable { get; set; } = false;
        // The main window's Logged list, as a share of the width the two lists have between
        // them, in percent. 0 = the usual fixed width.
        public int LoggedListPercent { get; set; } = 0;

        // Per-alert-category row colors (Options > Appearance). A category with no
        // entry here falls back to the normal list colors above -- so nothing changes
        // for anyone who never opens the alert color picker. DEFAULT is excluded; it's
        // not an alert, it's every ordinary row.
        public static readonly WsjtxClient.CallCategory[] AlertCategories =
        {
            WsjtxClient.CallCategory.NEW_COUNTRY,
            WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND,
            WsjtxClient.CallCategory.TO_MYCALL,
            WsjtxClient.CallCategory.MANUAL_SEL,
            WsjtxClient.CallCategory.WANTED_CQ,
            WsjtxClient.CallCategory.POTA,
            WsjtxClient.CallCategory.SOTA,
            WsjtxClient.CallCategory.ALWAYS_WANTED,
            WsjtxClient.CallCategory.WAS_NEEDED,
            WsjtxClient.CallCategory.WAS_UNCONFIRMED,
            WsjtxClient.CallCategory.DXCC_UNCONFIRMED,
            WsjtxClient.CallCategory.ZONE_NEEDED,
            WsjtxClient.CallCategory.STILL_NEEDED,
        };

        public static readonly Dictionary<WsjtxClient.CallCategory, string> AlertCategoryLabels =
            new Dictionary<WsjtxClient.CallCategory, string>
        {
            { WsjtxClient.CallCategory.NEW_COUNTRY,         "New DXCC" },
            { WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND, "New DXCC on band" },
            { WsjtxClient.CallCategory.TO_MYCALL,           "Calling me" },
            { WsjtxClient.CallCategory.MANUAL_SEL,          "Manual selection" },
            { WsjtxClient.CallCategory.WANTED_CQ,           "Directed CQ" },
            { WsjtxClient.CallCategory.POTA,                "POTA" },
            { WsjtxClient.CallCategory.SOTA,                "SOTA" },
            { WsjtxClient.CallCategory.ALWAYS_WANTED,       "Always wanted" },
            { WsjtxClient.CallCategory.WAS_NEEDED,          "WAS needed" },
            { WsjtxClient.CallCategory.WAS_UNCONFIRMED,     "WAS unconfirmed" },
            { WsjtxClient.CallCategory.DXCC_UNCONFIRMED,    "DXCC unconfirmed" },
            { WsjtxClient.CallCategory.ZONE_NEEDED,         "Zone needed" },
            { WsjtxClient.CallCategory.STILL_NEEDED,        "Award needed" },
        };

        public Dictionary<WsjtxClient.CallCategory, Color?> AlertForeColors { get; } =
            new Dictionary<WsjtxClient.CallCategory, Color?>();
        public Dictionary<WsjtxClient.CallCategory, Color?> AlertBackColors { get; } =
            new Dictionary<WsjtxClient.CallCategory, Color?>();

        public void LoadFromIni(IniFile ini)
        {
            AdvancedCallLayout = ini.Read("advCallLayout") == "True";
            AdvShowTx1 = ini.Read("advShowTx1") != "False";
            AdvShowTx2 = ini.Read("advShowTx2") != "False";
            AdvShowRaw = ini.Read("advShowRaw") != "False";
            ShowSpotWatch = ini.Read("showSpotWatch") == "True";
            SmartQsoStartEnabled = ini.Read("smartQsoStartEnabled") == "True";
            if (int.TryParse(ini.Read("smartStartSilencePeriods"), out int silencePeriods) && silencePeriods >= 1 && silencePeriods <= 10)
                SmartStartSilencePeriods = silencePeriods;
            if (int.TryParse(ini.Read("smartStartBusyQuietPeriods"), out int busyQuiet) && busyQuiet >= 1 && busyQuiet <= 10)
                SmartStartBusyQuietPeriods = busyQuiet;
            if (int.TryParse(ini.Read("smartStartMaxStandbyRounds"), out int maxStandbyRounds) && maxStandbyRounds >= 1 && maxStandbyRounds <= 20)
                SmartStartMaxStandbyRounds = maxStandbyRounds;
            if (int.TryParse(ini.Read("smartStartTimeLimitMinutes"), out int timeLimitMinutes) && timeLimitMinutes >= 0 && timeLimitMinutes <= 999)
                SmartStartTimeLimitMinutes = timeLimitMinutes;
            if (int.TryParse(ini.Read("smartStartCallsBeforeSwitch"), out int callsBeforeSwitch) && callsBeforeSwitch >= 0 && callsBeforeSwitch <= 20)
                SmartStartCallsBeforeSwitch = callsBeforeSwitch;
            SmartStartAnnounceAttempts = ini.Read("smartStartAnnounceAttempts") == "True";
            if (int.TryParse(ini.Read("smartStartAnnounceEvery"), out int announceEvery) && announceEvery >= 1 && announceEvery <= 20)
                SmartStartAnnounceEvery = announceEvery;
            ManualCallAnnounceAttempts = ini.Read("manualCallAnnounceAttempts") == "True";
            SmartModeForCqPicks = ini.Read("smartModeForCqPicks") == "True";
            SmartModeStations = int.TryParse(ini.Read(WsjtxClient.SmartModeStationsKey), out int stations) && stations >= 1 && stations <= 10
                ? stations
                : SharedIniNumbers.Read(WsjtxClient.SmartModeStationsKey, WsjtxClient.DefaultSmartModeStations, 1, 10);
            if (int.TryParse(ini.Read("otherStationRepliesBeforeYielding"), out int repliesBeforeYielding) && repliesBeforeYielding >= 1 && repliesBeforeYielding <= 6)
                OtherStationRepliesBeforeYielding = repliesBeforeYielding;

            if (int.TryParse(ini.Read("listFontSize"), out int fontSize) && fontSize >= 8 && fontSize <= 18)
                ListFontSize = fontSize;
            ListBackColor = ReadColor(ini, "listBackColor", ListBackColor);
            ListForeColor = ReadColor(ini, "listForeColor", ListForeColor);
            ListAltRowColor = ReadColor(ini, "listAltRowColor", ListAltRowColor);

            // A settings file from before there was a theme for every window: the theme is the
            // one whose list colours were chosen then (so someone who picked Dark for the lists
            // gets Dark), and Default for colours picked by hand.
            string theme = ini.Read("appTheme");
            if (Enum.TryParse(theme, true, out LookTheme lookTheme) && Enum.IsDefined(typeof(LookTheme), lookTheme)) AppTheme = (int)lookTheme;
            else AppTheme = AppLook.IsPresetListColors(ListBackColor, ListForeColor, ListAltRowColor, out LookTheme was) ? (int)was : (int)LookTheme.Default;
            if (int.TryParse(ini.Read("appTextPercent"), out int textPercent) && AppLook.TextPercents.Contains(textPercent)) AppTextPercent = textPercent;
            RowSpacingComfortable = string.Equals(ini.Read("rowSpacing"), "Comfortable", StringComparison.OrdinalIgnoreCase);
            if (int.TryParse(ini.Read("loggedListPercent"), out int loggedPercent) && (loggedPercent == 0 || (loggedPercent >= 15 && loggedPercent <= 70))) LoggedListPercent = loggedPercent;

            foreach (var cat in AlertCategories)
            {
                AlertForeColors[cat] = ReadOptionalColor(ini, $"alertFore_{cat}");
                AlertBackColors[cat] = ReadOptionalColor(ini, $"alertBack_{cat}");
            }
        }

        public void SaveToIni(IniFile ini)
        {
            ini.Write("advCallLayout", AdvancedCallLayout.ToString());
            ini.Write("advShowTx1", AdvShowTx1.ToString());
            ini.Write("advShowTx2", AdvShowTx2.ToString());
            ini.Write("advShowRaw", AdvShowRaw.ToString());
            ini.Write("showSpotWatch", ShowSpotWatch.ToString());
            ini.Write("smartQsoStartEnabled", SmartQsoStartEnabled.ToString());
            ini.Write("smartStartSilencePeriods", SmartStartSilencePeriods.ToString());
            ini.Write("smartStartBusyQuietPeriods", SmartStartBusyQuietPeriods.ToString());
            ini.Write("smartStartMaxStandbyRounds", SmartStartMaxStandbyRounds.ToString());
            ini.Write("smartStartTimeLimitMinutes", SmartStartTimeLimitMinutes.ToString());
            ini.Write("smartStartCallsBeforeSwitch", SmartStartCallsBeforeSwitch.ToString());
            ini.Write("smartStartAnnounceAttempts", SmartStartAnnounceAttempts.ToString());
            ini.Write("smartStartAnnounceEvery", SmartStartAnnounceEvery.ToString());
            ini.Write("manualCallAnnounceAttempts", ManualCallAnnounceAttempts.ToString());
            ini.Write("smartModeForCqPicks", SmartModeForCqPicks.ToString());
            ini.Write(WsjtxClient.SmartModeStationsKey, SmartModeStations.ToString());
            ini.Write("otherStationRepliesBeforeYielding", OtherStationRepliesBeforeYielding.ToString());

            ini.Write("listFontSize", ListFontSize.ToString());
            ini.Write("listBackColor", ListBackColor.ToArgb().ToString());
            ini.Write("listForeColor", ListForeColor.ToArgb().ToString());
            ini.Write("listAltRowColor", ListAltRowColor.ToArgb().ToString());
            ini.Write("appTheme", ((LookTheme)AppTheme).ToString());
            ini.Write("appTextPercent", AppTextPercent.ToString());
            ini.Write("rowSpacing", RowSpacingComfortable ? "Comfortable" : "Compact");
            ini.Write("loggedListPercent", LoggedListPercent.ToString());

            foreach (var cat in AlertCategories)
            {
                WriteOptionalColor(ini, $"alertFore_{cat}", AlertForeColors.TryGetValue(cat, out var fc) ? fc : null);
                WriteOptionalColor(ini, $"alertBack_{cat}", AlertBackColors.TryGetValue(cat, out var bc) ? bc : null);
            }
        }

        private static Color ReadColor(IniFile ini, string key, Color fallback)
        {
            string raw = ini.Read(key);
            return int.TryParse(raw, out int argb) ? Color.FromArgb(argb) : fallback;
        }

        private static Color? ReadOptionalColor(IniFile ini, string key)
        {
            string raw = ini.Read(key);
            return int.TryParse(raw, out int argb) ? (Color?)Color.FromArgb(argb) : null;
        }

        private static void WriteOptionalColor(IniFile ini, string key, Color? color)
        {
            if (color.HasValue) ini.Write(key, color.Value.ToArgb().ToString());
            else ini.DeleteKey(key);
        }
    }
}
