﻿﻿using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
        using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using WsjtxUdpLib;
using System.Net;
using System.Configuration;
using System.Threading;
using System.Media;
using System.IO;
using System.Reflection;
using Microsoft.Win32;
using System.Text.RegularExpressions;
using System.Net.Mail;


namespace WSJTX_Controller
{
    public partial class Controller : Form, IJimmyStatusView, IJimmyQueueView, IJimmyLogView
    {
        public WsjtxClient wsjtxClient;
        public OptionsDlg optionsDlg;
        public bool alwaysOnTop = false;
        public bool skipLevelPrompt = false;
        // Options > Transmit "Transmit frequency" mode. BestFree is kept in lock-step with
        // freqCheckBox.Checked (the long-standing "Use best Tx frequency" flag); Hold and
        // OnStation are the two ways freqCheckBox.Checked == false can behave (see
        // WsjtxClient.TxFreqMode). Persisted as ini "txFreqMode"; "bestOffset" still written
        // too so nothing downstream that keys off it changes.
        public WsjtxClient.TxFreqMode txFreqMode = WsjtxClient.TxFreqMode.BestFree;
        // Options > Transmit "Frequency step (Hz)" -- how far the Tx/Rx frequency nudge hotkeys
        // move per press. Persisted as ini "freqStepHz"; clamped MinFreqStepHz..MaxFreqStepHz.
        public int freqStepHz = WsjtxClient.DefaultFreqStepHz;
        // Advanced Call Layout display flags now live in Settings (JimmySettings.cs) so
        // they're unit-testable outside a live Form. These are thin pass-through
        // properties, kept under the original field names so the ~65 existing call
        // sites across Controller/WsjtxClient/OptionsDlg/SupportReportBuilder are unaffected.
        public JimmySettings Settings = new JimmySettings();
        // Radio settings (Hamlib/rigctld), handed to the engine host, whose Nexus radio loop does all CAT.
        public RadioSettings Radio = new RadioSettings();
        // Options > Decode tab: WSJT-X decode-related settings (Fast/Normal/Deep, F Low/F High,
        // Enable AP, AP-CQ-only, Single decode), ported over in Nexus but never previously
        // exposed to Jimmy. See DecodeSettings.cs.
        public DecodeSettings Decode = new DecodeSettings();
        // Options > Frequencies tab: per-band FT8/FT4 calling-frequency overrides. See
        // FrequencySettings.cs.
        public FrequencySettings Frequencies = new FrequencySettings();
        // Notification/accessibility architecture: INI-backed per-event-type policy (enable/
        // priority/dedup/throttle/wording). See WSJTX_Controller/Notify/ -- NotificationCenter
        // (constructed in WsjtxClient's constructor) is the only consumer of this.
        public NotificationSettings Notifications = new NotificationSettings();
        // 2.0.58: session-only, bounded record of what Jimmy actually announced -- fed from the
        // one final delivery seam (ShowMsg, which every delivered NotificationCenter notification
        // and every direct ShowMessage/ShowUploadStatus already funnels through) and, when
        // notificationHistoryIncludeRoutineStatus is set, the routine status render path too.
        // Viewed in the modeless NotificationHistoryWindow (Ctrl+Shift+H). Not persisted.
        public NotificationHistory NotificationHistory = new NotificationHistory();
        // "Include routine status messages" in the Notification History window. Default true for
        // the 2.0.58 testing phase (collect routine status so we can decide what belongs where).
        // Persisted as notificationHistoryIncludeRoutineStatus.
        public bool notificationHistoryIncludeRoutineStatus = true;
        // Item 1/2 (2026-09-03): the operator's global "when to speak the routine RX/TX/QSO
        // status line" choice, applied by WsjtxClient.ShowStatus() when it hands each render to
        // SpeechCoordinator.SubmitRoutineStatus. Default Now = today's behaviour (spoken as soon
        // as it renders, minus the near-duplicate suppression). A plain "N available stations"
        // summary is ALWAYS at least AfterRx (batched to the real end-of-decode-pass, coalesced)
        // regardless of this; this setting can defer it further -- whichever is more deferred
        // wins. Persisted as routineStatusSpeakWhen.
        public SpeakWhen routineStatusSpeakWhen = SpeakWhen.Now;
        // 2026-09-04: the operator's global speech-eligibility choice for the routine RX/TX/QSO
        // status line -- see the SpeakCondition enum. Always (default) = no change on upgrade;
        // OutsideQsoOnly = go silent on routine status during a contact (Notification History
        // still records it); DuringQsoOnly / Never are also available. Persisted as
        // routineStatusCondition. Migrated on load from the legacy routineStatusDuringQso key
        // (Suppress -> OutsideQsoOnly).
        public SpeakCondition routineStatusCondition = SpeakCondition.Always;
        // The configured hotkey label ("Alt+Z", "Ctrl+Shift+H", ...) of the command currently
        // being handled in ProcessCmdKey, or null. Read by ShowMsg so a message produced
        // synchronously inside a hotkey handler is tagged with its origin in Notification
        // History. Deliberately scoped to the ProcessCmdKey call (set on entry, restored on
        // exit) -- not a persistent "last key pressed", which would misattribute a later
        // asynchronous completion.
        private string _activeHotkeyOrigin;
        public bool advancedCallLayout { get => Settings.AdvancedCallLayout; set => Settings.AdvancedCallLayout = value; }
        public bool advShowTx1 { get => Settings.AdvShowTx1; set => Settings.AdvShowTx1 = value; }
        public bool advShowTx2 { get => Settings.AdvShowTx2; set => Settings.AdvShowTx2 = value; }
        public bool advShowRaw { get => Settings.AdvShowRaw; set => Settings.AdvShowRaw = value; }
        public bool showSpotWatch { get => Settings.ShowSpotWatch; set => Settings.ShowSpotWatch = value; }
        public bool smartQsoStartEnabled { get => Settings.SmartQsoStartEnabled; set => Settings.SmartQsoStartEnabled = value; }
        public int smartStartSilencePeriods { get => Settings.SmartStartSilencePeriods; set => Settings.SmartStartSilencePeriods = value; }
        public int smartStartBusyQuietPeriods { get => Settings.SmartStartBusyQuietPeriods; set => Settings.SmartStartBusyQuietPeriods = value; }
        public int smartStartMaxStandbyRounds { get => Settings.SmartStartMaxStandbyRounds; set => Settings.SmartStartMaxStandbyRounds = value; }
        public int smartStartTimeLimitMinutes { get => Settings.SmartStartTimeLimitMinutes; set => Settings.SmartStartTimeLimitMinutes = value; }
        public int smartStartCallsBeforeSwitch { get => Settings.SmartStartCallsBeforeSwitch; set => Settings.SmartStartCallsBeforeSwitch = value; }
        public int smartModeStations { get => Settings.SmartModeStations; set => Settings.SmartModeStations = value; }
        public bool smartStartAnnounceAttempts { get => Settings.SmartStartAnnounceAttempts; set => Settings.SmartStartAnnounceAttempts = value; }
        public int smartStartAnnounceEvery { get => Settings.SmartStartAnnounceEvery; set => Settings.SmartStartAnnounceEvery = value; }
        public bool manualCallAnnounceAttempts { get => Settings.ManualCallAnnounceAttempts; set => Settings.ManualCallAnnounceAttempts = value; }
        public bool smartModeForCqPicks { get => Settings.SmartModeForCqPicks; set => Settings.SmartModeForCqPicks = value; }
        public int otherStationRepliesBeforeYielding { get => Settings.OtherStationRepliesBeforeYielding; set => Settings.OtherStationRepliesBeforeYielding = value; }
        public bool rawShowCq = true;
        public bool rawShowDirected = true;
        public bool rawShowReports = true;
        public bool rawShowRR73 = false;
        public bool rawShow73 = false;
        public bool rawShowPota = true;
        public bool rawShowSota = true;
        public bool rawShowDx = true;
        public bool rawShowSnr = true;
        public bool rawShowGrid = true;
        public bool rawShowCountry = true;
        public bool rawShowDistAz = false;
        public bool rawOnlyCallsigns = false;
        public bool rawOnlyUnworked = false;
        public bool rawOnlyRanked = false;
        public bool rawPriorityTags = false;
        public bool rawNewestFirst = false;
        public int rawMaxRows = 100;
        public int maxQueuedCallsBase = 5;
        public int maxCallQueueAgePeriods = 16;
        // Extra grace period (ms) ShowStatus() waits AFTER a period's decode window is
        // confirmed done (WsjtxClient.cs's decodesProcessed, set from the real FT8/FT4
        // period clock) before actually announcing the "N available stations" summary --
        // gives one more moment for a last-instant straggler decode to be folded in. This
        // is not what makes the announcement wait for the period to finish -- that part
        // always happens and isn't optional (a mid-period partial count isn't useful to
        // anyone); this is just a small additional buffer on top of it. 0 = no buffer,
        // announce the moment the period is confirmed done.
        public int statusBatchDelayMs = 500;
        public bool keepTransmitListDuringTx = false;
        // Item 2, 2026-08-24 (operator request): "while transmitting, transmit-related speech
        // can take priority and receive-side notifications are suppressed until receiving
        // resumes" -- opt-in (default off), matching every other new-behavior toggle's own
        // "don't change existing behavior for anyone who hasn't touched Options" convention.
        // Read directly by ShowStatus() (WsjtxClient.Display.cs) to omit the routine "N
        // available stations" summary specifically while transmitting -- the one piece of
        // ShowStatus's own text that's genuinely receive-side chatter, not TX-critical info
        // (sending/logged/expired/timed-out text is never touched by this).
        public bool suppressReceiveNotificationsDuringTx = false;
        public bool moveFocusToStatusOnCallSelect = false;
        public bool checkForUpdatesOnStartup = false;

        // Options > General "Space callsigns and grids" -- presentation only. true (the default,
        // and the behavior when the ini key is absent): WsjtxClient.Spacify()/SpacifyPayload()
        // space callsign and grid characters for screen readers ("K B 0 U Z T", "E N 34").
        // false: those helpers return the compact form. Never touches transmitted text, stored
        // or decoded values, parsing, comparisons, the call queue, logging, or any notification
        // configuration -- only the rendered text at sites that already call those helpers.
        public bool spaceCallsignsAndGrids = true;
        // Options > General "Display dates and times in my selected time zone" (2026-10-05). Off:
        // displays stay UTC. See DisplayTime -- display only, nothing stored changes.
        public bool displayInSelectedTimeZone = false;
        // Added 2026-08-19: gates UiaAlertNotificationDelivery (WSJTX_Controller/Notify/
        // NotificationDelivery.cs) -- when true, an Important-priority notification may also
        // announce via UI Automation's Notification event (RaiseAccessibleAlert) even while
        // keyboard focus is elsewhere, without moving focus, self-voicing, or calling JAWS/NVDA
        // directly. Off by default: live JAWS and NVDA testing is required before this should
        // ever default to on -- see the General tab's own checkbox wiring in
        // ApplyGeneralSettings (accessibility cleanup, 2026-08-19: the explanatory
        // AccessibleDescription this comment used to point to was removed from the checkbox
        // itself per a third-party audit -- its own accessible name already says what it does).
        public bool announceImportantAlertsWhenFocusElsewhere = false;
        // Speech experiment (operator, 2026-10-01), all three parts together, off = unchanged:
        //   1. speak by handing the text to Windows (UI Automation notification, "process all"
        //      = the screen reader queues it after what it is saying) instead of re-reading the
        //      status line, which interrupts;
        //   2. every automatic utterance is joined (SpeechCoordinator.JoinEverything);
        //   3. the status line holds what was last SPOKEN -- routine renders no longer rewrite
        //      it silently, so reading it back matches what was heard.
        public bool queueSpeechExperiment = false;
        // The wording editor (operator, 2026-10-02): only when Jimmy Next was started with
        // --wording does Options > Notifications show its "Wording..." button. Not public.
        private void ApplyWordingToScreen()
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke((Action)ApplyWordingToScreen); return; }
            wsjtxClient?.UpdateCallListAccessibleName(force: true);
            _smartModeWindow?.ApplyWording();
        }
        // Wording.Changed is static: until it is removed it keeps this window alive after a
        // profile switch or an import reopens a new one (2026-10-12). Removed when the window
        // has closed (Controller_FormClosed) and, for a window that never got that far, when
        // it is disposed. A cancelled close leaves it in place.
        internal void SubscribeWording()
        {
            Wording.Changed -= ApplyWordingToScreen;
            Wording.Changed += ApplyWordingToScreen;
            Disposed -= UnsubscribeWording;
            Disposed += UnsubscribeWording;
        }
        private void UnsubscribeWording(object sender, EventArgs e) => Wording.Changed -= ApplyWordingToScreen;

        internal readonly bool wordingEditorUnlocked = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, "--wording", StringComparison.OrdinalIgnoreCase));

        // Sound settings: enabled flags and file paths for each sound event.
        // Fix, 2026-09-14: CallAdded/CallingMe/Logged used to have their enabled state carried by
        // three real (now Visible=false, vestigial) main-form CheckBox controls left over from
        // before Options had a Sounds tab at all -- checking one of those boxes WAS the "play a
        // confirmation chime" action, via its own CheckedChanged handler. Reusing them as inert
        // enabled-flag storage meant assigning .Checked from the Sounds tab's Save path (OK
        // button) could still trigger that old handler and play the sound as a pure side effect,
        // unrelated to the Sounds tab's own Test button. These three plain bools now match the
        // other ten events' own shape exactly -- no reused UI control, no side effect possible.
        public bool   soundsEnabled         = true;
        // Alert regions (AlertRegions.Format), "" = All regions.
        public string alertRegions          = "";
        public bool   soundEnabled_CallAdded = true;
        public string soundFile_CallAdded   = "blip.wav";
        public bool   soundEnabled_CallingMe = true;
        public string soundFile_CallingMe   = "trumpet.wav";
        public bool   soundEnabled_Logged    = true;
        public string soundFile_Logged      = "echo.wav";
        public bool   soundEnabled_TxEnabled     = true;
        public string soundFile_TxEnabled        = "beepbeep.wav";
        public bool   soundEnabled_Disconnected  = true;
        public string soundFile_Disconnected     = "dive.wav";
        public bool   soundEnabled_NewDxcc        = false;
        public string soundFile_NewDxcc           = "";
        public bool   soundEnabled_NewDxccOnBand  = false;
        public string soundFile_NewDxccOnBand     = "";
        public bool   soundEnabled_NewGrid        = false;
        public string soundFile_NewGrid           = "";
        public bool   soundEnabled_NewGridOnBand  = false;
        // One New DXCC / New grid sound per receive period (2026-10-01): off = every station.
        public bool   soundNewOncePerPeriod       = false;
        public string soundFile_NewGridOnBand     = "";
        public bool   soundEnabled_AlwaysWanted   = false;
        public string soundFile_AlwaysWanted      = "";
        public bool   soundEnabled_DirectedCq     = false;
        public string soundFile_DirectedCq        = "";
        public bool   soundEnabled_Pota           = false;
        public string soundFile_Pota              = "";
        public bool   soundEnabled_Sota           = false;
        public string soundFile_Sota              = "";
        public bool   soundEnabled_WantedAnywhere = false;
        public string soundFile_WantedAnywhere    = "";
        public bool   soundEnabled_OppositePeriod = false;
        public string soundFile_OppositePeriod    = "";
        public bool   soundEnabled_AwardNeeded    = false;
        public string soundFile_AwardNeeded       = "";
        // Smart Mode list sounds (operator, 2026-12-03): a station dropped by Smart Mode itself,
        // and its list going empty by itself. Off, no file, until the operator picks one.
        public bool   soundEnabled_SmartDropped   = false;
        public string soundFile_SmartDropped      = "";
        public bool   soundEnabled_SmartListEmpty = false;
        public string soundFile_SmartListEmpty    = "";
        public bool   soundEnabled_SmartListFull  = false;
        public string soundFile_SmartListFull     = "";

        // Feature flags
        public bool   wantedCallAnywhereEnabled   = true;

        // Weak-signal floor (Options > Receive / Auto Reply > Block List) — created and
        // reparented the same way as the other Receive / Auto Reply controls. One number, always
        // in force (operator, 2026-12-21, KF4CCG): -30, the lowest, keeps out almost nothing.
        public NumericUpDown minSnrNumUpDown;
        public Label         minSnrLabel;
        public Label         minSnrTextLabel;

        // Logbook credentials (loaded from ini; set from Options > Lookup / Data tab)
        public string qrzLogbookApiKey = "";
        public string lotwLogbookUser  = "";
        public string lotwLogbookPass  = "";

        // Logbook upload settings (loaded from ini; set from Options > Lookup / Data tab).
        // QRZ upload reuses qrzLogbookApiKey above -- same key QRZ uses for download.
        // Club Log upload needs its own per-user credentials (Application Password, not
        // the normal Club Log website login), separate from the app-wide Club Log key
        // used for read-only country data (see ClubLogAppKey.cs).
        public bool   qrzUploadEnabled       = false;
        public bool   qrzUploadRealtime      = false;
        // Default true -- unlike QRZ/Club Log (opt-in, need credentials), LoTW upload has
        // always fired unconditionally on the upload hotkey. Defaulting true here preserves
        // that existing behavior for everyone; only someone who doesn't use LoTW needs to
        // uncheck it (Options > Lookup) to stop WSJT-X reporting an error on that keypress.
        public bool   lotwUploadEnabled      = true;
        public string tqslStationLocation    = "";
        // Which entry in directedTextBox's space-separated list (e.g. "POTA SOTA") the Call
        // CQ dialog should use every time, instead of Jimmy's default random rotation. Empty
        // means "Random" -- NextDirCq() falls back to rotating through all entries whenever
        // this is blank or no longer matches one of them (e.g. the text box was edited since).
        public string directedCqLockedEntry  = "";
        public bool   clubLogUploadEnabled   = false;
        public bool   clubLogUploadRealtime  = false;
        public string clubLogUploadEmail     = "";
        public string clubLogUploadPassword  = "";
        public string clubLogUploadCallsign  = "";
        // HRDLog.net (self-sufficiency plan, Phase 2) -- same shape as the Club Log fields
        // above. hrdLogUploadCode is the account's HRDLog upload code (a secret, DPAPI-protected
        // like clubLogUploadPassword), not the account login password.
        public bool   hrdLogUploadEnabled    = false;
        public bool   hrdLogUploadRealtime   = false;
        public string hrdLogUploadCode       = "";
        public string hrdLogUploadCallsign   = "";
        // N3FJP's Amateur Contact Log, through its TCP API (Settings > Application Program
        // Interface in N3FJP; port 1100 by default). Each logged contact is added by Nexus's own
        // N3FJP sender (EngineHost LOG_UPLOAD "n3fjp"). Not a login, so not a shared setting.
        public bool   n3fjpUploadEnabled     = false;
        public string n3fjpHost              = "127.0.0.1";
        public int    n3fjpPort              = 1100;
        // eQSL / HamQTH (release-candidate pass: exposed through EngineHost, reusing Nexus's own
        // mature transports -- see EngineHost/src/external_data.rs). Same credential shape as
        // Club Log above (account username + DPAPI-protected password); the operator supplies
        // their own account, never a shared application credential.
        public bool   eqslUploadEnabled      = false;
        public bool   eqslUploadRealtime     = false;
        public string eqslUsername           = "";
        public string eqslPassword           = "";
        public bool   hamQthEnabled          = false;
        public string hamQthUsername         = "";
        public string hamQthPassword         = "";
        public int    hamQthCacheDays        = 7;
        // Which online service is the PRIMARY automatic callsign lookup provider -- see
        // LookupManager.CallsignLookupProvider's own comment. Default Qrz matches every
        // existing installation's behavior unchanged.
        public CallsignLookupProvider callsignLookupProvider = CallsignLookupProvider.Qrz;

        // DX Spots (Alt+G window, DX Cluster tab): "host:port" of an operator-chosen DX-
        // cluster/RBN telnet node. Empty (default) disables that tab's feed entirely -- unlike
        // PSK Reporter's single public broker, DX clusters are an independently-run federation
        // with no universal default. Startup-CLI-arg-only (NativeEngineClient.Launch), like the
        // Decode tab's non-live-settable options -- changing it needs the usual engine restart.
        public string dxClusterAddress = "";

        // Automatic logbook download/sync (opt-in, default off so existing users aren't
        // suddenly downloading full logbooks on their next update without asking). Runs
        // once per session via LogbookAutoSync, a fixed delay after reaching ACTIVE --
        // see logbookAutoSyncTimer / OnJimmyReachedActive.
        public bool qrzLogbookAutoSyncEnabled      = false;
        public int  qrzLogbookRefreshDays          = 7;
        public bool lotwLogbookAutoSyncEnabled     = false;
        public int  lotwLogbookRefreshDays         = 7;
        public bool clubLogLogbookAutoSyncEnabled  = false;
        public int  clubLogLogbookRefreshDays      = 7;
        private System.Windows.Forms.Timer logbookAutoSyncTimer;

        private NotificationHistoryWindow _notificationHistoryWindow;
        private Control _notificationHistoryReturnFocus;
        private LogbookWindow _logbookWindow;
        private System.Windows.Forms.Button logbookButton;
        private OtaSpotsWindow _otaSpotsWindow;
        private System.Windows.Forms.Button otaSpotsButton;
        public System.Windows.Forms.Button callCqOptionsButton;

        // Nexus contesting foundation, phase 6/7. ContestWorkflow's reconciliation runs on its
        // own persistent timer, independent of whether ContestingWindow is open -- same "keep
        // running regardless of the window" precedent as OtaSpotsWindow's own live feeds (see
        // ARCHITECTURE.md's Alt+G section) -- so a completed contact is never delayed just
        // because the operator closed the workspace window to focus on Operate.
        private ContestingWindow _contestingWindow;
        public ContestWorkflow contestWorkflow;
        private System.Windows.Forms.Timer contestPollTimer;

        // Ids of the Rule Definitions checked for live FT8 tagging in the Logbook window's
        // Still Need tab, persisted so tagging survives across sessions and works even before
        // the Logbook window has been opened. Empty = none actively tracked. Several awards
        // can be tracked at once (see RefreshStillNeedCache()).
        public HashSet<string> activeAwardRuleIds = new HashSet<string>();

        // DX Spot Watch: tracks last-seen band/time/spotter for a user-curated callsign list
        // via the PSKReporter MQTT feed. See spotWatchCalls (WsjtxClient) for the watch list.
        private DxSpotWatcher dxSpotWatcher;

        // Self-sufficiency plan, Phase 4g: Jimmy's own native FT8 engine host. Null in a
        // replay-test session (TestModeGuard.IsTestMode) -- ApplyEngineMode() never spawns the
        // real process there.
        public NativeEngineClient nativeEngineClient;
        public NativeEngineSettings NativeEngine = new NativeEngineSettings();
        // Nexus contesting foundation, phase 1: operator/station/location profile. See
        // StationSettings.cs -- pure Jimmy-side data, no EngineHost launch-arg dependency.
        public StationSettings Station = new StationSettings();
        public List<string> spotWatchRowOrderFields;
        // Options > Row Display Order > Auto-logged Row (2026-12-21); null = the default order.
        public List<string> loggedRowOrderFields;
        // "callsign" (alphabetical, default), "evenodd", or "snr".
        public string spotWatchSortKey = "callsign";

        // Lookup / Data settings
        public LookupManager    lookupManager;
        // On by default (operator, 2026-10-01): a new install works with the FCC license
        // database and the LoTW users list from the first start. QRZ stays off until a login
        // is entered, so nothing account-backed goes online on its own. A profile that has
        // saved these keeps its own choice.
        public bool             useLookupData           = true;
        public bool             qrzEnabled              = false;
        public string           qrzUsername             = "";
        public string           qrzPassword             = "";
        public int              qrzCacheDays            = 7;
        public QrzLookupPolicy  qrzLookupPolicy         = QrzLookupPolicy.Disabled;
        public int              qrzMinIntervalSeconds   = 10;
        public bool             lotwEnabled             = true;
        public bool             lotwBoostEnabled        = false;
        // No clubLogEnabled/clubLogApiKey fields: Club Log country data is
        // automatic Jimmy infrastructure, not a user-facing toggle or a
        // per-user credential -- the key is Jimmy's application key
        // (ClubLogAppKey.Resolve()) and downloads happen unconditionally. See RuleUniverse.cs.
        // No refresh intervals either (2026-10-17): every lookup data file follows its source's
        // own schedule (LookupManager.ClubLogDays etc.); the old lotwRefreshDays /
        // clubLogRefreshDays / fccUlsRefreshDays keys in an .ini are no longer read.
        // On by default since 2026-10-01 (was opt-in): ~170MB, downloaded in the background at
        // the first start and then weekly; until it lands, US state comes from the grid as before.
        public bool             fccUlsEnabled           = true;
        private System.Windows.Forms.Timer _lookupDataTimer;   // the 6-hourly lookup data check
        // Space-weather announcements (2026-11-09): EngineHost's SPACE_WX is a cache read, asked
        // every two minutes; SpaceWeatherAlerts says each flare / proton event / watch once.
        private System.Windows.Forms.Timer _spaceWeatherTimer;
        private readonly SpaceWeatherAlerts _spaceWeatherAlerts = new SpaceWeatherAlerts();
        private bool _spaceWeatherInFlight;

        private bool formLoaded = false;
        private HelpDlg helpDlg = null;
        private Control _helpReturnFocus = null;
        private IniFile iniFile = null;
        // Options' "This profile only" checkboxes (SharedSettings) read and set this profile's choices.
        internal IniFile SettingsIni => iniFile;
        public HotkeyConfig hotkeyConfig;
        private int minSkipCount = 1;
        private const int maxSkipCount = 20;
        private const string separateBySpaces = "(separate by spaces)";
        public string friendlyName = "";
        private bool ignoreDirectedChange = false;
        private string helpSuffix = " Help";
        private bool ignoreExceptChange = false;
        private bool _suppressIntentSync = false;

        private System.Windows.Forms.Timer mainLoopTimer;

        public System.Windows.Forms.Timer statusMsgTimer;
        public System.Windows.Forms.Timer initialConnFaultTimer;
        public System.Windows.Forms.Timer debugHighlightTimer;
        public System.Windows.Forms.Timer guideTimer;
        public System.Windows.Forms.Timer helpTimer;
        public System.Windows.Forms.Timer spotWatchAgeTimer;

        // Item 2 (2026-09-10): debounced durable persistence for confirmed F11/F12 per-band TX
        // audio levels. A confirmed SET_TX_LEVEL updates Radio.TxLevelByBand in memory right
        // away (WsjtxClient.Direct.cs) and (re)starts this timer; only the settled value is
        // written, so a burst of key presses is one profile write. Flushed before a band change,
        // a profile switch, and every complete settings save so a forced close or an upgrade in
        // between cannot lose the latest confirmed level. The complete save on clean shutdown
        // stays as the backup path.
        private System.Windows.Forms.Timer _txLevelPersistTimer;

        private string nl = Environment.NewLine;
        private static string alphaOnly = "[^A-Za-z]";         //match if any numeric
        private static string numericOnly = "[^0-9]";          //match if any alpha


        // Loading a profile closes this window and opens a fresh one with the new profile in the same
        // program (Program.Main), handing the running engine over (EngineHandoffOut) instead of
        // restarting everything. The new window keeps it only when its own launch would say exactly
        // the same (TryAdoptHandedOffEngine); radio and audio then change live, as in Options.
        internal sealed class EngineHandoff
        {
            public NativeEngineClient Client;
            public string SessionToken;
        }
        private EngineHandoff _engineHandoffIn;
        internal EngineHandoff EngineHandoffOut { get; private set; }
        internal bool ReopenForProfile { get; private set; }
        private string _engineSessionToken;
        private Action _logBecameReadyHandler;
        private Action _projectionChangedHandler;

        internal Controller(EngineHandoff handoff) : this()
        {
            _engineHandoffIn = handoff;
        }

        public Controller()
        {
            InitializeComponent();
            // Profiles feature, 2026-08-24: a real MenuStrip retrofit was tried and abandoned --
            // live JAWS testing showed tapping Alt/Alt+F10 stopped reaching the menu at all
            // (Windows' own window system menu responded instead), on top of every natural
            // mnemonic letter already colliding with an existing global hotkey. Save/Load/Delete
            // Profile now live as a new "Profiles" category in the existing Options dialog
            // instead (OptionsDlg.cs's BuildProfilesTab) -- reuses the SAME already-JAWS/NVDA-
            // verified category-list navigation every other Options category uses, needs no
            // change to this form's own layout, Alt-key handling, or MinimumSize/ResetWindowSize
            // math at all.
            KeyPreview = true;
            InitSupport();   // setup links reach this window (Controller.Support.cs)

            //timers
            mainLoopTimer = new System.Windows.Forms.Timer();
            mainLoopTimer.Tick += new System.EventHandler(mainLoopTimer_Tick);
            statusMsgTimer = new System.Windows.Forms.Timer();
            statusMsgTimer.Interval = 5000;
            statusMsgTimer.Tick += new System.EventHandler(statusMsgTimer_Tick);
            initialConnFaultTimer = new System.Windows.Forms.Timer();
            initialConnFaultTimer.Tick += new System.EventHandler(initialConnFaultTimer_Tick);
            debugHighlightTimer = new System.Windows.Forms.Timer();
            debugHighlightTimer.Tick += new System.EventHandler(debugHighlightTimer_Tick);
            guideTimer = new System.Windows.Forms.Timer();
            guideTimer.Interval = 20;
            guideTimer.Tick += new System.EventHandler(guideTimer_Tick);
            helpTimer = new System.Windows.Forms.Timer();
            helpTimer.Interval = 20;
            helpTimer.Tick += new System.EventHandler(helpTimer_Tick);
            spotWatchAgeTimer = new System.Windows.Forms.Timer();
            spotWatchAgeTimer.Interval = 60000;
            spotWatchAgeTimer.Tick += new System.EventHandler(spotWatchAgeTimer_Tick);
            // Item 2: ~750 ms sits in the requested 500-1,000 ms debounce window.
            _txLevelPersistTimer = new System.Windows.Forms.Timer();
            _txLevelPersistTimer.Interval = 750;
            _txLevelPersistTimer.Tick += new System.EventHandler(txLevelPersistTimer_Tick);

            // Nexus contesting foundation, phase 6/7: reconciliation runs on its own persistent
            // timer, independent of whether ContestingWindow is open (see contestWorkflow's own
            // comment). 2000ms -- fast enough that delivery reads as prompt to an operator, cheap
            // enough (an in-memory EngineHost read, same cost class as SNAPSHOT) to poll even
            // when idle. PollAndReconcile itself is a no-op whenever no session is active.
            contestWorkflow = new ContestWorkflow(
                new ContestClient(),
                () => NativeEngine.MyCall,
                () => NativeEngine.MyGrid,
                () => Station.OperatorCallsign);
            contestPollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            contestPollTimer.Tick += (s, e) => contestWorkflow.PollAndReconcile();
            contestPollTimer.Start();
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
        }

#if DEBUG
        //project type must be Console application for this to work

        [DllImport("Kernel32.dll")]
        static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
#endif

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessIdUnused);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        // internal (not private): WsjtxClient.ToggleTxFirst reuses this for the same
        // SendKeys-must-not-target-the-wrong-window guard other status-announce call sites use
        // (see ShowMsg/RenderStatus's own comments, 2026-08-19 release-blocker follow-up) --
        // one P/Invoke wrapper, not a duplicate.
        internal bool IsJimmyForegrounded() => GetForegroundWindow() == this.Handle;

        // In Debug builds, AllocConsole() (below, in Form_Load) creates -- and, when hidden,
        // briefly activates -- a console window before this form is ever shown. That spends
        // Windows' one automatic foreground-activation grant for this process launch, so by
        // the time Jimmy's own window appears, a plain SetForegroundWindow() often fails
        // silently (Windows just flashes the taskbar entry) and real keyboard input keeps
        // going to whatever had focus before Jimmy launched (e.g. the Explorer window it was
        // started from) until the user manually Alt+Tabs -- reported/confirmed 2026-07-10,
        // Debug-only (Release has no console/AllocConsole, so it doesn't hit this).
        // Attaching this thread's input queue to the current foreground thread's queue is the
        // standard Win32 workaround: Windows then treats the two threads as cooperating, which
        // allows SetForegroundWindow to actually succeed.
        private void ForceForeground()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == this.Handle) return;

            uint foregroundThreadId = GetWindowThreadProcessId(foreground, IntPtr.Zero);
            uint thisThreadId = GetCurrentThreadId();

            bool attached = foregroundThreadId != thisThreadId
                && foregroundThreadId != 0
                && AttachThreadInput(thisThreadId, foregroundThreadId, true);
            try
            {
                SetForegroundWindow(this.Handle);
            }
            finally
            {
                if (attached) AttachThreadInput(thisThreadId, foregroundThreadId, false);
            }
        }

        // ResolveUdpListenAddress (and the ipAddrStr/ipAddress/multicast settings it resolved --
        // Properties.Settings.Default.ipAddress/multicast, the "ipAddress"/"multicast" .ini
        // keys) were removed 2026-08-18: this was the classic WSJT-X/UDP transport's own listen
        // address, exclusively consumed by WsjtxClient.Protocol.cs's ConnectNativeEngine/UdpLoop
        // (removed in the prior UDP-to-Direct test-harness migration pass) and by
        // WsjtxProtocolAdapter (removed this same pass) -- nothing parses or reads an IP address
        // for Jimmy's own transport at all anymore, in production or in test mode, so the real
        // fresh-install crash this used to guard against (IPAddress.Parse(null) throwing
        // ArgumentNullException when nothing was configured yet) is now structurally impossible
        // rather than merely handled: there is no more IPAddress.Parse call anywhere on this
        // data path to crash. Its own regression test (JimmyTests.cs's
        // ResolveUdpListenAddressTests) was removed alongside it for the same reason.

        private void Form_Load(object sender, EventArgs e)
        {
            //use .ini file for settings (avoid .Net config file mess)
            string pgmName = Assembly.GetExecutingAssembly().GetName().Name.ToString();
            string realAppDataPath = $"{Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\\{pgmName}";
            string realPathFileNameExt = realAppDataPath + "\\" + pgmName + ".ini";
            // Replay-test settings isolation, 2026-08-23: this .ini path had no test-mode branch
            // at all before this fix -- unlike the diagnostic log (WsjtxClient.path) and the
            // logbook DB (JIMMY_TEST_DB_PATH), a replay-test run of "Jimmy Next.exe" always read
            // AND WROTE the operator's own real settings file. Under TestModeGuard.IsTestMode
            // (the exact same JIMMY_TEST_DB_PATH signal those two already key off), every
            // read/write this session instead targets an isolated copy in the same temp root
            // WsjtxClient.path already uses -- one shared isolated folder. The isolated copy is
            // seeded ONCE, the first time a test session finds none there yet, by copying the
            // real file -- read-only against the real file (File.Copy never opens the source for
            // write), never touched again afterward. Without a seed, a replay run would start
            // from a blank ini with no My Call/My Grid/Radio mode/Advanced Call Layout -- exactly
            // the operator-configured baseline JimmyDirectReplay.py's own test messages and
            // run_replay_tests.bat's documented prerequisites assume already exists.
            string path = realAppDataPath;
            string pathFileNameExt = realPathFileNameExt;
            if (TestModeGuard.IsTestMode)
            {
                path = $"{Path.GetTempPath()}JimmyReplayTest_AppData";
                pathFileNameExt = path + "\\" + pgmName + ".ini";
                try
                {
                    if (!File.Exists(pathFileNameExt))
                    {
                        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                        if (File.Exists(realPathFileNameExt)) File.Copy(realPathFileNameExt, pathFileNameExt);
                        // Shared settings: the seed copies the shared file with its profile.
                        string realShared = Path.Combine(realAppDataPath, SharedSettings.FileName);
                        if (File.Exists(realShared)) File.Copy(realShared, Path.Combine(path, SharedSettings.FileName));
                    }
                }
                catch
                {
                    // Best-effort seed only -- a session that couldn't seed still isolates writes
                    // correctly (they go to `path`/`pathFileNameExt` above either way), it just
                    // starts from code defaults instead of the operator's real prior settings.
                }
            }
            // Profiles feature, 2026-08-24: `{pgmName}.ini` directly under realAppDataPath (NOT
            // inside the Profiles subfolder) is the built-in/default profile -- it's the one
            // file every existing install already has and the one this whole bootstrap sequence
            // reads first no matter what, so it structurally can never be deleted by the
            // profile-delete UI (there's nothing named "the default" living in the Profiles
            // folder to delete) and never needs its own special-cased filename check (works
            // identically once pgmName becomes "Jimmy" in production, not just "Jimmy Next").
            // Its own "activeProfile" key names which OTHER profile (if any) actually governs
            // this session -- resolved here, before iniFile is ever opened, so an existing user
            // with no such key (every install before this feature) falls straight through to
            // today's exact behavior: the default/base file itself, unchanged, no migration, no
            // lost settings. Skipped in test mode -- replay tests stay on their own isolated
            // copy, unaffected by whatever profile the operator's real install has selected.
            if (!TestModeGuard.IsTestMode)
            {
                try { _iniRepairReport = IniFile.RepairDuplicateSections(ProfilesAppDataPath()); }
                catch (Exception ex)
                {
                    _iniRepairReport = "settings: a section that appeared twice could not be merged: " + ex.Message;
                    CrashLogger.Log("IniFile.RepairDuplicateSections", ex);
                }
                pathFileNameExt = ResolveActiveIniPath(realPathFileNameExt, ProfilesDirectory());
                MigrateToSharedSettings(pathFileNameExt);
            }
            // Production-safety isolation (urgent fix, 2026-08-13): Properties.Settings.Default
            // is the legacy .NET user.config-backed settings store, predating the .ini file
            // system below. Its on-disk path is derived from assembly Product/Company identity
            // and evidence, NOT from pgmName the way every other persistence path in this app
            // deliberately is -- so unlike the .ini file, the logbook/lookup DataRoot, and the
            // diagnostic log (all keyed off Assembly.GetExecutingAssembly().GetName().Name),
            // there is no guarantee this legacy store is isolated per build identity. A
            // side-by-side "Jimmy Next" build has no legitimate reason to read it at all -- it
            // should always start from clean defaults, never inherit another install's history --
            // so every read of Properties.Settings.Default below is now gated on this being the
            // real production identity specifically, not just "any .ini-less first run".
            bool isProductionIdentity = pgmName == "Jimmy";
            List<string> parsedCallWaitingRowOrder = null;
            List<string> parsedRawDecodeRowOrder = null;
            hotkeyConfig = new HotkeyConfig();
            try
            {
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                iniFile = new IniFile(pathFileNameExt);
                AttachSharedSettings(iniFile, path);
                // Handoff 33: the logbook this profile keeps its contacts in -- chosen before
                // anything opens the logbook or starts the engine (which is given its folder).
                if (!TestModeGuard.IsTestMode) LogbookBooks.Use(iniFile.Read(LogbookIdKey));
                LogbookBooks.StationCallNow = () => wsjtxClient?.myCall;
                LogbookBooks.MainStationCalls = () => NexusLogbook.Read(db => db.StationCallCounts(), null);
                if (!TestModeGuard.IsTestMode) LoadDownloadMatchMinutes();
                hotkeyConfig.LoadFromIni(iniFile);
                RefreshHotkeyAccessibleNames();
                // Parse optional row-order settings from INI (INI-only settings). Stored in
                // local variables and assigned to wsjtxClient after it's constructed.
                try
                {
                    parsedCallWaitingRowOrder = ParseRowOrder(iniFile.Read("callWaitingRowOrder"),
                        RowDisplayOrderDlg.CallWaitingDefaultFields);
                    parsedRawDecodeRowOrder = ParseRowOrder(iniFile.Read("rawDecodeRowOrder"),
                        RowDisplayOrderDlg.RawDecodeDefaultFields);
                    // Fix, 2026-09-14: missing-key fallback now matches the curated
                    // SpotWatchDefaultOrder (same fallback the Restore Default button uses), not
                    // the full field universe -- see RowDisplayOrderDlg.SpotWatchDefaultOrder's
                    // own comment. The whitelist passed to ParseRowOrder stays the full universe.
                    spotWatchRowOrderFields = ParseRowOrder(iniFile.Read("spotWatchRowOrder"),
                        RowDisplayOrderDlg.SpotWatchDefaultFields) ?? new List<string>(RowDisplayOrderDlg.SpotWatchDefaultOrder);
                    loggedRowOrderFields = ParseRowOrder(iniFile.Read("loggedRowOrder"),
                        RowDisplayOrderDlg.LoggedDefaultFields) ?? new List<string>(RowDisplayOrderDlg.LoggedDefaultOrder);
                    if (iniFile.KeyExists("spotWatchSortKey"))
                        spotWatchSortKey = iniFile.Read("spotWatchSortKey");
                }
                catch
                {
                    // swallow parse errors and leave both parsed*RowOrder null
                }
            }
            catch
            {
                MessageBox.Show("Unable to create settings file: " + pathFileNameExt + $"{nl}Continuing with default settings...", friendlyName, MessageBoxButtons.OK);
            }

            int port = 0;
            bool debug = false;
            bool diagLog = false;
            WsjtxClient.TxModes txMode = WsjtxClient.TxModes.CALL_CQ;
            int offsetHiLimit = -1;
            int offsetLoLimit = -1;
            bool useRR73 = false;
            bool mode = true;
            string myContinent = null;
            bool newOnBand = true;
            bool cmdPrompts = true;
            bool usePskReporter = true;
            friendlyName = pgmName;

            //control defaults
            periodComboBox.SelectedIndex = 2;
            int rankMethodIdx = (int)WsjtxClient.RankMethods.MOST_RECENT;
            freqCheckBox.Checked = false;
            string rankOrderStr = null;
            string rankBeamStr = null;
            string categoryWeightsStr = null;
            string callingPrioritiesStr = null;
            string categoryDisabledStr = null;  // legacy migration only
            string wantedCallsStr = null;
            string spotWatchCallsStr = null;

            if (iniFile == null || !iniFile.KeyExists("firstRun"))     //.ini file not written yet, read properties (possibly set defaults)
            {
                if (isProductionIdentity)
                {
                    debug = Properties.Settings.Default.debug;
                    if (Properties.Settings.Default.windowPos != new Point(0, 0))
                        this.Location = Properties.Settings.Default.windowPos;
                    if (Properties.Settings.Default.windowHt != 0)
                        this.Height = Properties.Settings.Default.windowHt;
                    port = Properties.Settings.Default.port;
                    // Independent audit finding, 2026-08-23 (persisted settings validation):
                    // same class of bug as minSnrNumUpDown's own fix below -- NumericUpDown.Value
                    // throws ArgumentOutOfRangeException for anything outside [Minimum, Maximum],
                    // crashing startup for a corrupted/edited legacy Properties.Settings value.
                    // Clamped to the SAME semantic range timeoutNumUpDown_ValueChanged already
                    // enforces live (minSkipCount..maxSkipCount, 1..20) rather than merely the
                    // control's own wider default [0,100] -- that handler can't run yet this
                    // early (gated on formLoaded, set true only near the end of Form_Load), so
                    // this is the one place that range must be enforced for a value loaded here.
                    timeoutNumUpDown.Value = Math.Max(minSkipCount, Math.Min(maxSkipCount, Properties.Settings.Default.timeout));
                    directedTextBox.Text = Properties.Settings.Default.directeds;
                    callDirCqCheckBox.Checked = Properties.Settings.Default.useDirected;
                    soundEnabled_CallingMe = Properties.Settings.Default.playMyCall;
                    soundEnabled_Logged = Properties.Settings.Default.playLogged;
                    alertTextBox.Text = Properties.Settings.Default.alertDirecteds;
                    replyDirCqCheckBox.Checked = Properties.Settings.Default.useAlertDirected;
                    logEarlyCheckBox.Checked = Properties.Settings.Default.logEarly;
                    alwaysOnTop = Properties.Settings.Default.alwaysOnTop;
                    useRR73 = Properties.Settings.Default.useRR73;
                    skipGridCheckBox.Checked = Properties.Settings.Default.skipGrid;
                    diagLog = Properties.Settings.Default.diagLog;
                    soundEnabled_CallAdded = Properties.Settings.Default.playCallAdded;
                    replyLocalCheckBox.Checked = Properties.Settings.Default.enableReplyLocal;
                    replyDxCheckBox.Checked = Properties.Settings.Default.enableReplyDx;
                    freqCheckBox.Checked = Properties.Settings.Default.bestOffset;
                    txFreqMode = freqCheckBox.Checked
                        ? WsjtxClient.TxFreqMode.BestFree : WsjtxClient.TxFreqMode.Hold;
                    replyRR73CheckBox.Checked = Properties.Settings.Default.replyRR73;
                    newOnBand = Properties.Settings.Default.newOnBand;
                    cmdPrompts = Properties.Settings.Default.cmdPrompts;
                    usePskReporter = Properties.Settings.Default.usePskReporter;
                }
                // Jimmy Next (or any other non-production identity) falls through with the
                // plain C# defaults already declared above (newOnBand=true, cmdPrompts=true,
                // usePskReporter=true, etc.) and whatever Designer.cs set each control's
                // Checked/Text to -- a genuinely clean first run, not production's history.
                bandComboBox.SelectedIndex = newOnBand ? 1 : 0;
                optimizeCheckBox.Checked = true;
                callNonDirCqCheckBox.Checked = true;
                showUsStateCheckBox.Checked = true;

            }
            else        //read settings from .ini file (avoid .Net config file mess)
            {
                debug = iniFile.Read("debug") == "True";

                // The look first (AppLook.cs): the window size saved below is in pixels at the
                // text size it was saved with, so the window has to be at that text size before
                // the size is put back -- otherwise it would be made larger again on every start.
                var lookSettings = new JimmySettings();
                lookSettings.LoadFromIni(iniFile);
                AppLook.Use(lookSettings);

                int x;
                int.TryParse(iniFile.Read("windowPosX"), out x);
                int y;
                int.TryParse(iniFile.Read("windowPosY"), out y);
                //check all screens, extended screen may not be present
                var screens = System.Windows.Forms.Screen.AllScreens;
                bool found = false;
                // WorkingArea (not Bounds) excludes the taskbar, so clamping against it can't
                // leave part of the window hidden behind/under it.
                Rectangle matchedScreenBounds = Screen.PrimaryScreen.WorkingArea;
                for (int scnIdx = 0; scnIdx < screens.Length; scnIdx++)
                {
                    var screenBounds = screens[scnIdx].Bounds;
                    var centerPt = new Point(x + (this.Width / 2), y + (this.Height / 2));
                    if (screenBounds.Contains(centerPt))
                    {
                        found = true;       //found screen for window posn
                        matchedScreenBounds = screens[scnIdx].WorkingArea;
                        break;
                    }
                }
                if (!found)     //default window posn
                {
                    x = 0;
                    y = 0;
                    matchedScreenBounds = Screen.PrimaryScreen.WorkingArea;
                }
                int i;
                int w;
                int.TryParse(iniFile.Read("windowWd"), out w);
                int.TryParse(iniFile.Read("windowHt"), out i);
                // Clamp to the matched screen and today's safe minimum, so a saved size
                // from a different/larger monitor can't leave the window unusable.
                if (w > 0) this.Width  = Math.Max(this.MinimumSize.Width,  Math.Min(w, matchedScreenBounds.Width));
                if (i > 0) this.Height = Math.Max(this.MinimumSize.Height, Math.Min(i, matchedScreenBounds.Height));
                // Clamp position last (after Width/Height are final) so the whole restored
                // rectangle -- not just its center point -- stays inside the usable work area.
                x = Math.Max(matchedScreenBounds.Left, Math.Min(x, matchedScreenBounds.Right - this.Width));
                y = Math.Max(matchedScreenBounds.Top, Math.Min(y, matchedScreenBounds.Bottom - this.Height));
                this.Location = new Point(x, y);

                if (iniFile.Read("windowState") == "Maximized")
                    this.WindowState = FormWindowState.Maximized;

                // ipAddrStr/ipAddress/multicast (the classic UDP transport's own listen address)
                // reads removed 2026-08-18 -- see ResolveUdpListenAddress's own removal comment
                // above. port's own parsing/fallback behavior is otherwise unchanged.
                try
                {
                    port = int.Parse(iniFile.Read("port"));
                }
                catch (Exception)
                {
                    // Same isolation rule as the first-run migration block above: production
                    // alone may fall back to the legacy Properties.Settings.Default store.
                    // Every other identity (Jimmy Next included) falls back to WSJT-X's own
                    // standard UDP defaults instead (matching App.config's own default values),
                    // never another install's possibly-different saved settings.
                    port = isProductionIdentity ? Properties.Settings.Default.port : 2237;
                }

                int.TryParse(iniFile.Read("timeout"), out i);
                // Independent audit finding, 2026-08-23 (persisted settings validation): same
                // fix as the legacy Properties.Settings.Default.timeout path just above -- a
                // malformed/edited/out-of-range "timeout" key (or int.TryParse's own failure
                // default of 0, itself out of the semantic 1..20 range) must not crash startup
                // via NumericUpDown.Value's ArgumentOutOfRangeException.
                timeoutNumUpDown.Value = Math.Max(minSkipCount, Math.Min(maxSkipCount, i));
                directedTextBox.Text = iniFile.Read("directeds");
                callDirCqCheckBox.Checked = iniFile.Read("useDirected") == "True";
                if (iniFile.KeyExists("directedCqLockedEntry")) directedCqLockedEntry = iniFile.Read("directedCqLockedEntry");
                soundEnabled_CallingMe = iniFile.Read("playMyCall") != "False";
                soundEnabled_Logged = iniFile.Read("playLogged") != "False";
                soundEnabled_CallAdded = iniFile.Read("playCallAdded") != "False";
                alertTextBox.Text = iniFile.Read("alertDirecteds");
                replyDirCqCheckBox.Checked = iniFile.Read("useAlertDirected") == "True";
                logEarlyCheckBox.Checked = iniFile.Read("logEarly") == "True";
                alwaysOnTop = iniFile.Read("alwaysOnTop") == "True";
                useRR73 = iniFile.Read("useRR73") == "True";
                skipGridCheckBox.Checked = iniFile.Read("skipGrid") == "True";
                replyDxCheckBox.Checked = iniFile.Read("enableReplyDx") != "False";     //default: true
                diagLog = iniFile.Read("diagLog") == "True";
                freqCheckBox.Checked = iniFile.Read("bestOffset") == "True";
                // "Transmit frequency" 3-way mode. Back-compat: an existing install with the
                // box unchecked (bestOffset=False) and no txFreqMode key = Hold, which is
                // exactly what the unchecked box always did (no SET_TX_OFFSET, Tx stays put).
                txFreqMode = ParseTxFreqMode(iniFile.Read("txFreqMode"), freqCheckBox.Checked);
                freqCheckBox.Checked = txFreqMode == WsjtxClient.TxFreqMode.BestFree;
                if (int.TryParse(iniFile.Read("freqStepHz"), out int fsh))
                    freqStepHz = Math.Max(WsjtxClient.MinFreqStepHz, Math.Min(WsjtxClient.MaxFreqStepHz, fsh));
                replyRR73CheckBox.Checked = iniFile.Read("replyRR73") == "True";
                cmdPrompts = iniFile.Read("cmdPrompts") != "False";     //default: true

                //start of .ini-file-only settings (not in .Net config)
                // mode (txMode startup) always defaults to LISTEN; not persisted across sessions
                if (iniFile.KeyExists("offsetHiLimit")) int.TryParse(iniFile.Read("offsetHiLimit"), out offsetHiLimit);
                if (iniFile.KeyExists("offsetLoLimit")) int.TryParse(iniFile.Read("offsetLoLimit"), out offsetLoLimit);
                replyLocalCheckBox.Checked = iniFile.Read("enableReplyLocal") != "False";     //default
                optimizeCheckBox.Checked = iniFile.Read("optimizeTx") == "True";
                exceptTextBox.Text = iniFile.Read("exceptCalls");
                callCqDxCheckBox.Checked = iniFile.Read("callCqDx") == "True";
                ignoreNonDxCheckBox.Checked = iniFile.Read("ignoreNonDx") == "True";
                callNonDirCqCheckBox.Checked = iniFile.Read("callNonDirCq") == "True";
                skipLevelPrompt = iniFile.Read("skipLevelPrompt") == "True";
                cqOnlyRadioButton.Checked = iniFile.Read("cqOnly") != "False";              //default: true
                newOnBand = iniFile.Read("newOnBand") != "False";      //default: true
                bandComboBox.SelectedIndex = newOnBand ? 1 : 0;
                // 2.0.58: validate a hand-edited value -- only a real 2-letter code survives,
                // anything else falls back to null ("not specified"), same as an absent key.
                if (iniFile.KeyExists("myContinent")) myContinent = WsjtxClient.NormalizeContinent(iniFile.Read("myContinent"));
                // Stage A6 emergency rollback valve (Classification/ClassificationCutover.cs) --
                // intentionally undocumented/not exposed in OptionsDlg; default true (new
                // ClassificationEngine-computed path). Set useClassificationEngine=False by
                // hand-editing the .ini file only if a real-world edge case surfaces.
                if (iniFile.KeyExists("useClassificationEngine")) ClassificationCutover.UseClassificationEngine = iniFile.Read("useClassificationEngine") != "False";
                NativeEngine.LoadFromIni(iniFile);
                Station.LoadFromIni(iniFile);
                Radio.LoadFromIni(iniFile);
                Decode.LoadFromIni(iniFile);
                Frequencies.LoadFromIni(iniFile);
                Notifications.LoadFromIni(iniFile);
                // T4 fix, 2026-08-23: reject an out-of-range/undefined ordinal (truncated or
                // future/older-version INI) rather than assigning it -- rankMethodIdx feeds
                // (WsjtxClient.RankMethods)rankMethodIdx casts downstream (CallQueueRanker), an
                // undefined value there is a real correctness bug (silently degrades to
                // whichever memory happens to be interpreted), not just a display glitch. Keeps
                // its own already-sane default (MOST_RECENT) when invalid.
                if (iniFile.KeyExists("rankMethod"))
                {
                    if (int.TryParse(iniFile.Read("rankMethod"), out int parsedRankMethod)
                        && Enum.IsDefined(typeof(WsjtxClient.RankMethods), parsedRankMethod))
                        rankMethodIdx = parsedRankMethod;
                }
                if (iniFile.KeyExists("rankOrder")) rankOrderStr = iniFile.Read("rankOrder");
                if (iniFile.KeyExists("rankBeam")) rankBeamStr = iniFile.Read("rankBeam");
                if (iniFile.KeyExists("categoryWeights"))   categoryWeightsStr   = iniFile.Read("categoryWeights");
                if (iniFile.KeyExists("callingPriorities")) callingPrioritiesStr = iniFile.Read("callingPriorities");
                else if (iniFile.KeyExists("categoryDisabled")) categoryDisabledStr = iniFile.Read("categoryDisabled"); // migrate from old setting
                if (iniFile.KeyExists("wantedCalls"))       wantedCallsStr       = iniFile.Read("wantedCalls");
                if (iniFile.KeyExists("spotWatchCalls"))    spotWatchCallsStr    = iniFile.Read("spotWatchCalls");
                if (iniFile.KeyExists("wantedCallAnywhereEnabled")) wantedCallAnywhereEnabled = iniFile.Read("wantedCallAnywhereEnabled") == "True";
                rawPriorityTags = iniFile.Read("rawPriorityTags") == "True";
                cqGridRadioButton.Checked = iniFile.Read("cqGrid") == "True";
                anyMsgRadioButton.Checked = iniFile.Read("anyMsg") == "True";
                if (iniFile.KeyExists("txPeriodIdx"))
                {
                    // Independent audit finding 4, 2026-08-23 (CONFIRMED bug, MEDIUM PRIORITY):
                    // used to assign unconditionally -- a truncated, manually edited, or
                    // future/older-version INI value outside periodComboBox's real item range
                    // threw ArgumentOutOfRangeException straight out of startup, making the
                    // whole application (including its accessible UI) unavailable. Falls back
                    // silently to the control's existing default when out of range, same
                    // "invalid values retain the declared default" contract T5's own required
                    // outcome describes.
                    if (int.TryParse(iniFile.Read("txPeriodIdx"), out i) && i >= 0 && i < periodComboBox.Items.Count)
                        periodComboBox.SelectedIndex = i;
                }
                usePskReporter = iniFile.Read("usePskReporter") != "False";              //default: true
                // Open Spotting Network (2026-12-06): both off unless the operator turned them on.
                OpenSpotting.Load(key => iniFile.Read(key));
                showUsStateCheckBox.Checked = iniFile.Read("showUsState") == "True";
                Settings.LoadFromIni(iniFile);
                AppLook.LoadBounds(key => iniFile.Read(key));   // where the other windows were last closed
                rawShowCq = iniFile.Read("rawShowCq") != "False";
                rawShowDirected = iniFile.Read("rawShowDirected") != "False";
                rawShowReports = iniFile.Read("rawShowReports") != "False";
                rawShowRR73 = iniFile.Read("rawShowRR73") == "True";
                rawShow73 = iniFile.Read("rawShow73") == "True";
                rawShowPota = iniFile.Read("rawShowPota") != "False";
                rawShowSota = iniFile.Read("rawShowSota") != "False";
                rawShowDx = iniFile.Read("rawShowDx") != "False";
                rawShowSnr = iniFile.Read("rawShowSnr") != "False";
                rawShowGrid = iniFile.Read("rawShowGrid") != "False";
                rawShowCountry = iniFile.Read("rawShowCountry") != "False";
                rawShowDistAz = iniFile.Read("rawShowDistAz") == "True";
                DistanceUnits.Setting = iniFile.Read("distanceUnits");   // missing = Automatic
                rawOnlyCallsigns = iniFile.Read("rawOnlyCallsigns") == "True";
                rawOnlyUnworked = iniFile.Read("rawOnlyUnworked") == "True";
                rawOnlyRanked = iniFile.Read("rawOnlyRanked") == "True";
                rawNewestFirst = iniFile.Read("rawNewestFirst") == "True";
                int rawMax;
                if (iniFile.KeyExists("rawMaxRows") && int.TryParse(iniFile.Read("rawMaxRows"), out rawMax) && rawMax >= 10 && rawMax <= 5000)
                    rawMaxRows = rawMax;
                int maxQueued;
                if (iniFile.KeyExists("maxQueuedCalls") && int.TryParse(iniFile.Read("maxQueuedCalls"), out maxQueued) && maxQueued >= 4 && maxQueued <= 100)
                    maxQueuedCallsBase = maxQueued;
                int maxAgePeriods;
                // Floor lowered 4 -> 1 (2026-09-09) to match the Options numeric control; "1
                // period" prunes a station one full receive period after its last qualifying
                // decode. Default (16) unchanged.
                if (iniFile.KeyExists("maxCallQueueAgePeriods") && int.TryParse(iniFile.Read("maxCallQueueAgePeriods"), out maxAgePeriods) && maxAgePeriods >= 1 && maxAgePeriods <= 200)
                    maxCallQueueAgePeriods = maxAgePeriods;
                int statusBatchMs;
                if (iniFile.KeyExists("statusBatchDelayMs") && int.TryParse(iniFile.Read("statusBatchDelayMs"), out statusBatchMs) && statusBatchMs >= 0 && statusBatchMs <= 5000)
                    statusBatchDelayMs = statusBatchMs;
                keepTransmitListDuringTx = iniFile.Read("keepTransmitListDuringTx") == "True";
                suppressReceiveNotificationsDuringTx = iniFile.Read("suppressReceiveNotificationsDuringTx") == "True";
                moveFocusToStatusOnCallSelect = iniFile.Read("moveFocusToStatusOnCallSelect") == "True";
                checkForUpdatesOnStartup = iniFile.Read("checkForUpdatesOnStartup") == "True";
                // Default checked when the key is absent (== "False" test) so an upgrade keeps
                // today's spaced-callsign presentation until the operator opts out.
                spaceCallsignsAndGrids = iniFile.Read("spaceCallsignsAndGrids") != "False";
                displayInSelectedTimeZone = iniFile.Read("displayInSelectedTimeZone") == "True";
                announceImportantAlertsWhenFocusElsewhere = iniFile.Read("announceImportantAlertsWhenFocusElsewhere") == "True";
                queueSpeechExperiment = iniFile.Read("queueSpeechExperiment") == "True";
                // 2.0.58: default true (== "False" test, so a missing/blank key stays true) --
                // the testing-phase default; the operator can turn it off in the Notification
                // History window and that choice is persisted.
                notificationHistoryIncludeRoutineStatus = iniFile.Read("notificationHistoryIncludeRoutineStatus") != "False";
                if (System.Enum.TryParse(iniFile.Read("routineStatusSpeakWhen"), out SpeakWhen rsw))
                {
                    // Never is no longer a timing -- it moved to routineStatusCondition. Keep the
                    // timing sane and let the condition carry the "never" intent.
                    if (rsw == SpeakWhen.Never) routineStatusCondition = SpeakCondition.Never;
                    else routineStatusSpeakWhen = rsw;
                }
                // routineStatusCondition (2026-09-04): explicit key wins; else migrate the
                // legacy routineStatusDuringQso (Suppress -> OutsideQsoOnly, SpeakNormally ->
                // Always).
                if (System.Enum.TryParse(iniFile.Read("routineStatusCondition"), out SpeakCondition rsc))
                    routineStatusCondition = rsc;
                else
                {
                    string legacyRsdq = iniFile.Read("routineStatusDuringQso");
                    if (legacyRsdq == "Suppress") routineStatusCondition = SpeakCondition.OutsideQsoOnly;
                    else if (legacyRsdq == "SpeakNormally") routineStatusCondition = SpeakCondition.Always;
                }

                // Sound settings: migrate old enabled keys for backward compat
                // Enabled state for CallAdded/CallingMe/Logged already read above from playCallAdded/playMyCall/playLogged
                if (iniFile.KeyExists("soundFile_CallAdded"))  soundFile_CallAdded  = iniFile.Read("soundFile_CallAdded");
                if (iniFile.KeyExists("soundFile_CallingMe"))  soundFile_CallingMe  = iniFile.Read("soundFile_CallingMe");
                if (iniFile.KeyExists("soundFile_Logged"))     soundFile_Logged     = iniFile.Read("soundFile_Logged");
                if (iniFile.KeyExists("soundEnabled_TxEnabled"))    soundEnabled_TxEnabled    = iniFile.Read("soundEnabled_TxEnabled") != "False";
                if (iniFile.KeyExists("soundFile_TxEnabled"))       soundFile_TxEnabled       = iniFile.Read("soundFile_TxEnabled");
                if (iniFile.KeyExists("soundEnabled_Disconnected")) soundEnabled_Disconnected = iniFile.Read("soundEnabled_Disconnected") != "False";
                if (iniFile.KeyExists("soundFile_Disconnected"))    soundFile_Disconnected    = iniFile.Read("soundFile_Disconnected");
                if (iniFile.KeyExists("soundEnabled_NewDxcc"))       soundEnabled_NewDxcc       = iniFile.Read("soundEnabled_NewDxcc") == "True";
                if (iniFile.KeyExists("soundFile_NewDxcc"))          soundFile_NewDxcc          = iniFile.Read("soundFile_NewDxcc");
                if (iniFile.KeyExists("soundEnabled_NewDxccOnBand")) soundEnabled_NewDxccOnBand = iniFile.Read("soundEnabled_NewDxccOnBand") == "True";
                if (iniFile.KeyExists("soundFile_NewDxccOnBand"))    soundFile_NewDxccOnBand    = iniFile.Read("soundFile_NewDxccOnBand");
                if (iniFile.KeyExists("soundEnabled_NewGrid"))       soundEnabled_NewGrid       = iniFile.Read("soundEnabled_NewGrid") == "True";
                if (iniFile.KeyExists("soundFile_NewGrid"))          soundFile_NewGrid          = iniFile.Read("soundFile_NewGrid");
                if (iniFile.KeyExists("soundEnabled_NewGridOnBand")) soundEnabled_NewGridOnBand = iniFile.Read("soundEnabled_NewGridOnBand") == "True";
                soundNewOncePerPeriod = iniFile.Read("soundNewOncePerPeriod") == "True";
                if (iniFile.KeyExists("soundFile_NewGridOnBand"))    soundFile_NewGridOnBand    = iniFile.Read("soundFile_NewGridOnBand");
                if (iniFile.KeyExists("soundEnabled_AlwaysWanted"))  soundEnabled_AlwaysWanted  = iniFile.Read("soundEnabled_AlwaysWanted") == "True";
                if (iniFile.KeyExists("soundFile_AlwaysWanted"))     soundFile_AlwaysWanted     = iniFile.Read("soundFile_AlwaysWanted");
                if (iniFile.KeyExists("soundEnabled_DirectedCq"))    soundEnabled_DirectedCq    = iniFile.Read("soundEnabled_DirectedCq") == "True";
                if (iniFile.KeyExists("soundFile_DirectedCq"))       soundFile_DirectedCq       = iniFile.Read("soundFile_DirectedCq");
                if (iniFile.KeyExists("soundEnabled_Pota"))          soundEnabled_Pota          = iniFile.Read("soundEnabled_Pota") == "True";
                if (iniFile.KeyExists("soundFile_Pota"))             soundFile_Pota             = iniFile.Read("soundFile_Pota");
                if (iniFile.KeyExists("soundEnabled_Sota"))           soundEnabled_Sota           = iniFile.Read("soundEnabled_Sota") == "True";
                if (iniFile.KeyExists("soundFile_Sota"))              soundFile_Sota              = iniFile.Read("soundFile_Sota");
                if (iniFile.KeyExists("soundEnabled_WantedAnywhere")) soundEnabled_WantedAnywhere = iniFile.Read("soundEnabled_WantedAnywhere") == "True";
                if (iniFile.KeyExists("soundFile_WantedAnywhere"))    soundFile_WantedAnywhere    = iniFile.Read("soundFile_WantedAnywhere");
                if (iniFile.KeyExists("soundEnabled_OppositePeriod")) soundEnabled_OppositePeriod = iniFile.Read("soundEnabled_OppositePeriod") == "True";
                if (iniFile.KeyExists("soundFile_OppositePeriod"))    soundFile_OppositePeriod    = iniFile.Read("soundFile_OppositePeriod");
                if (iniFile.KeyExists("soundEnabled_AwardNeeded"))    soundEnabled_AwardNeeded    = iniFile.Read("soundEnabled_AwardNeeded") == "True";
                if (iniFile.KeyExists("soundFile_AwardNeeded"))       soundFile_AwardNeeded       = iniFile.Read("soundFile_AwardNeeded");
                if (iniFile.KeyExists("soundEnabled_SmartDropped"))   soundEnabled_SmartDropped   = iniFile.Read("soundEnabled_SmartDropped") == "True";
                if (iniFile.KeyExists("soundFile_SmartDropped"))      soundFile_SmartDropped      = iniFile.Read("soundFile_SmartDropped");
                if (iniFile.KeyExists("soundEnabled_SmartListEmpty")) soundEnabled_SmartListEmpty = iniFile.Read("soundEnabled_SmartListEmpty") == "True";
                if (iniFile.KeyExists("soundFile_SmartListEmpty"))    soundFile_SmartListEmpty    = iniFile.Read("soundFile_SmartListEmpty");
                if (iniFile.KeyExists("soundEnabled_SmartListFull"))  soundEnabled_SmartListFull  = iniFile.Read("soundEnabled_SmartListFull") == "True";
                if (iniFile.KeyExists("soundFile_SmartListFull"))     soundFile_SmartListFull     = iniFile.Read("soundFile_SmartListFull");
                if (iniFile.KeyExists("soundsEnabled"))               soundsEnabled               = iniFile.Read("soundsEnabled") != "False";
                alertRegions = AlertRegions.Parse(iniFile.Read("alertRegions")).Format();

                // Lookup / Data settings
                if (iniFile.KeyExists("useLookupData"))      useLookupData      = iniFile.Read("useLookupData") == "True";
                if (iniFile.KeyExists("qrzEnabled"))         qrzEnabled         = iniFile.Read("qrzEnabled")    == "True";
                if (iniFile.KeyExists("qrzUsername"))        qrzUsername        = iniFile.Read("qrzUsername");
                if (iniFile.KeyExists("qrzPassword"))        qrzPassword        = CredentialProtector.Unprotect(iniFile.Read("qrzPassword"));
                int qrzcd; if (iniFile.KeyExists("qrzCacheDays")    && int.TryParse(iniFile.Read("qrzCacheDays"),    out qrzcd)   && qrzcd   >= 1) qrzCacheDays    = qrzcd;
                // Independent audit finding 4, 2026-08-23 (CONFIRMED bug, MEDIUM PRIORITY):
                // used to cast any parsed integer straight to the enum with no Enum.IsDefined
                // check -- an undefined ordinal (truncated/future-version INI) silently became
                // an undefined QrzLookupPolicy value rather than falling back to the field's own
                // already-sane default (Disabled).
                int qrzpol; if (iniFile.KeyExists("qrzLookupPolicy") && int.TryParse(iniFile.Read("qrzLookupPolicy"), out qrzpol) && Enum.IsDefined(typeof(QrzLookupPolicy), qrzpol)) qrzLookupPolicy = (QrzLookupPolicy)qrzpol;
                int qrzint; if (iniFile.KeyExists("qrzMinIntervalSeconds") && int.TryParse(iniFile.Read("qrzMinIntervalSeconds"), out qrzint) && qrzint >= 5) qrzMinIntervalSeconds = qrzint;
                if (iniFile.KeyExists("lotwEnabled"))        lotwEnabled        = iniFile.Read("lotwEnabled")    == "True";
                if (iniFile.KeyExists("lotwBoostEnabled"))   lotwBoostEnabled   = iniFile.Read("lotwBoostEnabled") == "True";
                if (iniFile.KeyExists("fccUlsEnabled"))       fccUlsEnabled      = iniFile.Read("fccUlsEnabled")     == "True";
                if (iniFile.KeyExists("qrzLogbookApiKey")) qrzLogbookApiKey = CredentialProtector.Unprotect(iniFile.Read("qrzLogbookApiKey"));
                if (iniFile.KeyExists("lotwLogbookUser"))  lotwLogbookUser  = iniFile.Read("lotwLogbookUser")  ?? "";
                if (iniFile.KeyExists("lotwLogbookPass"))  lotwLogbookPass  = CredentialProtector.Unprotect(iniFile.Read("lotwLogbookPass"));
                if (iniFile.KeyExists("qrzUploadEnabled"))      qrzUploadEnabled      = iniFile.Read("qrzUploadEnabled")      == "True";
                if (iniFile.KeyExists("qrzUploadRealtime"))     qrzUploadRealtime     = iniFile.Read("qrzUploadRealtime")     == "True";
                if (iniFile.KeyExists("lotwUploadEnabled"))     lotwUploadEnabled     = iniFile.Read("lotwUploadEnabled")     == "True";
                if (iniFile.KeyExists("clubLogUploadEnabled"))  clubLogUploadEnabled  = iniFile.Read("clubLogUploadEnabled")  == "True";
                if (iniFile.KeyExists("clubLogUploadRealtime")) clubLogUploadRealtime = iniFile.Read("clubLogUploadRealtime") == "True";
                if (iniFile.KeyExists("clubLogUploadEmail"))    clubLogUploadEmail    = iniFile.Read("clubLogUploadEmail")    ?? "";
                if (iniFile.KeyExists("clubLogUploadPassword")) clubLogUploadPassword = CredentialProtector.Unprotect(iniFile.Read("clubLogUploadPassword"));
                if (iniFile.KeyExists("clubLogUploadCallsign")) clubLogUploadCallsign = iniFile.Read("clubLogUploadCallsign") ?? "";
                if (iniFile.KeyExists("hrdLogUploadEnabled"))    hrdLogUploadEnabled   = iniFile.Read("hrdLogUploadEnabled")    == "True";
                if (iniFile.KeyExists("hrdLogUploadRealtime"))   hrdLogUploadRealtime  = iniFile.Read("hrdLogUploadRealtime")   == "True";
                if (iniFile.KeyExists("hrdLogUploadCode"))       hrdLogUploadCode      = CredentialProtector.Unprotect(iniFile.Read("hrdLogUploadCode"));
                if (iniFile.KeyExists("hrdLogUploadCallsign"))   hrdLogUploadCallsign  = iniFile.Read("hrdLogUploadCallsign")   ?? "";
                if (iniFile.KeyExists("n3fjpUploadEnabled"))     n3fjpUploadEnabled    = iniFile.Read("n3fjpUploadEnabled")     == "True";
                if (iniFile.KeyExists("n3fjpHost") && !string.IsNullOrWhiteSpace(iniFile.Read("n3fjpHost"))) n3fjpHost = iniFile.Read("n3fjpHost").Trim();
                if (int.TryParse(iniFile.Read("n3fjpPort"), out int n3Port) && n3Port > 0 && n3Port <= 65535) n3fjpPort = n3Port;
                if (iniFile.KeyExists("eqslUploadEnabled"))  eqslUploadEnabled  = iniFile.Read("eqslUploadEnabled")  == "True";
                if (iniFile.KeyExists("eqslUploadRealtime")) eqslUploadRealtime = iniFile.Read("eqslUploadRealtime") == "True";
                if (iniFile.KeyExists("eqslUsername"))       eqslUsername       = iniFile.Read("eqslUsername") ?? "";
                if (iniFile.KeyExists("eqslPassword"))       eqslPassword       = CredentialProtector.Unprotect(iniFile.Read("eqslPassword"));
                if (iniFile.KeyExists("hamQthEnabled"))      hamQthEnabled      = iniFile.Read("hamQthEnabled")  == "True";
                if (iniFile.KeyExists("hamQthUsername"))     hamQthUsername     = iniFile.Read("hamQthUsername") ?? "";
                if (iniFile.KeyExists("hamQthPassword"))     hamQthPassword     = CredentialProtector.Unprotect(iniFile.Read("hamQthPassword"));
                if (iniFile.KeyExists("hamQthCacheDays"))    int.TryParse(iniFile.Read("hamQthCacheDays"), out hamQthCacheDays);
                // Independent audit finding 4, 2026-08-23 (CONFIRMED bug, MEDIUM PRIORITY):
                // Enum.TryParse alone accepts ANY numeric string, defined or not (it does not
                // validate against Enum.IsDefined) -- e.g. "callsignLookupProvider=999" used to
                // "successfully" parse into an undefined enum value. Requires a real defined
                // member now; an invalid saved value keeps the field's own already-sane default
                // (Qrz) instead.
                if (iniFile.KeyExists("callsignLookupProvider"))
                {
                    if (Enum.TryParse(iniFile.Read("callsignLookupProvider"), out CallsignLookupProvider parsedProvider)
                        && Enum.IsDefined(typeof(CallsignLookupProvider), parsedProvider))
                        callsignLookupProvider = parsedProvider;
                }
                if (iniFile.KeyExists("dxClusterAddress")) dxClusterAddress = iniFile.Read("dxClusterAddress") ?? "";
                if (iniFile.KeyExists("tqslStationLocation"))    tqslStationLocation   = iniFile.Read("tqslStationLocation")    ?? "";
                if (iniFile.KeyExists("qrzLogbookAutoSyncEnabled"))     qrzLogbookAutoSyncEnabled     = iniFile.Read("qrzLogbookAutoSyncEnabled")     == "True";
                int qrzld; if (iniFile.KeyExists("qrzLogbookRefreshDays") && int.TryParse(iniFile.Read("qrzLogbookRefreshDays"), out qrzld) && qrzld >= 1) qrzLogbookRefreshDays = qrzld;
                if (iniFile.KeyExists("lotwLogbookAutoSyncEnabled"))    lotwLogbookAutoSyncEnabled    = iniFile.Read("lotwLogbookAutoSyncEnabled")    == "True";
                int lotwld; if (iniFile.KeyExists("lotwLogbookRefreshDays") && int.TryParse(iniFile.Read("lotwLogbookRefreshDays"), out lotwld) && lotwld >= 1) lotwLogbookRefreshDays = lotwld;
                if (iniFile.KeyExists("clubLogLogbookAutoSyncEnabled")) clubLogLogbookAutoSyncEnabled = iniFile.Read("clubLogLogbookAutoSyncEnabled") == "True";
                int clld; if (iniFile.KeyExists("clubLogLogbookRefreshDays") && int.TryParse(iniFile.Read("clubLogLogbookRefreshDays"), out clld) && clld >= 1) clubLogLogbookRefreshDays = clld;
                if (iniFile.KeyExists("activeAwardRuleIds")) activeAwardRuleIds = ParseActiveAwardRuleIds(iniFile.Read("activeAwardRuleIds"));
                else if (iniFile.KeyExists("stillNeedLiveTagRuleId"))
                {
                    // Migrate the old single-rule setting the first time this INI is loaded
                    // under the new multi-award system.
                    string oldId = iniFile.Read("stillNeedLiveTagRuleId");
                    if (!string.IsNullOrWhiteSpace(oldId)) activeAwardRuleIds = new HashSet<string> { oldId };
                }

                // One-time migration: WAS/DXCC/WAZ used to tag unconditionally via a separate
                // hardcoded HRC-database cache (LoadHrcCache/AwardTagger.IsHrc*), regardless of
                // what was checked here -- retired in favor of the one generic Rule Definition
                // engine driving ALL live award tagging (see AwardTagger.DeriveCategory). So
                // every install (existing and fresh) gets these three auto-checked here ONCE,
                // preserving the exact tagging behavior they already had. A dedicated flag (not
                // just "are they currently present") is what makes this genuinely one-time --
                // from this point on they're ordinary checkboxes the operator can turn off in
                // Still Need, same as any other award, which the old hardcoded tagging never
                // allowed; re-adding them on every startup just because they're absent would
                // silently undo that choice.
                if (!string.Equals(iniFile.Read("hrcAwardsMigratedToRuleEngine"), "True", StringComparison.OrdinalIgnoreCase))
                {
                    bool addedAny = false;
                    foreach (string id in new[] { "WAS", "DXCC", "WAZ" })
                        if (activeAwardRuleIds.Add(id)) addedAny = true;
                    if (addedAny) iniFile.Write("activeAwardRuleIds", FormatActiveAwardRuleIds(activeAwardRuleIds));
                    iniFile.Write("hrcAwardsMigratedToRuleEngine", "True");
                }
            }

            txMode = mode ? WsjtxClient.TxModes.LISTEN : WsjtxClient.TxModes.CALL_CQ;

            if (directedTextBox.Text == "") callDirCqCheckBox.Checked = false;
            directedTextBox.Enabled = callDirCqCheckBox.Checked;
            if (!directedTextBox.Enabled && directedTextBox.Text == "")
            {
                directedTextBox.Text = separateBySpaces;
            }

            if (alertTextBox.Text == "") replyDirCqCheckBox.Checked = false;
            alertTextBox.Enabled = replyDirCqCheckBox.Checked;
            if (!alertTextBox.Enabled && alertTextBox.Text == "")
            {
                alertTextBox.Text = separateBySpaces;
            }

            if (exceptTextBox.Text == "")
            {
                exceptTextBox.Text = separateBySpaces;
                exceptTextBox.ForeColor = Color.Gray;
            }

            UpdateTxLabel();

            callCqDxCheckBox_CheckedChanged(null, null);
            callNonDirCqCheckBox_CheckedChanged(null, null);
            directedTextBox_Leave(null, null);
            if (!cqOnlyRadioButton.Checked && !cqGridRadioButton.Checked && !anyMsgRadioButton.Checked) cqOnlyRadioButton.Checked = true;
            UpdateCqNewOnBand();

#if DEBUG
            AllocConsole();

            if (!debug)
            {
                ShowWindow(GetConsoleWindow(), 0);
            }
#endif

            // Call CQ options button — replaces the old modeGroupBox 4-radio group (Listen /
            // CQ only / CQ DX only / CQ and DX), which is kept in the Designer for its radio
            // buttons' internal wiring but is never shown anymore (see WsjtxClient.UpdateModeVisible).
            // Must exist before WsjtxClient's constructor below, which calls UpdateModeVisible()
            // and sets this button's Visible state. Same on-screen footprint modeGroupBox used
            // to occupy.
            callCqOptionsButton = new System.Windows.Forms.Button
            {
                Text           = "Call CQ options...",
                AccessibleName = "Call CQ options",
                Location       = new System.Drawing.Point(15, 141),
                Size           = new System.Drawing.Size(230, 26),
                Font           = AppLook.FontOf(optionsButton.Font.FontFamily.Name, 8.25F, FontStyle.Regular),   // readable, as the other buttons (was the window's 6.75 point)
                TabIndex       = 51,
                Visible        = false,
            };
            callCqOptionsButton.Click += (s2, e2) => OpenCallCqDialog();
            this.Controls.Add(callCqOptionsButton);
            callCqOptionsButton.BringToFront();

            // WsjtxClient's constructor used to also take the classic UDP transport's own
            // ipAddress/multicast settings (see ResolveUdpListenAddress's own removal comment
            // above for the fresh-install-crash history this area of code has) -- dropped
            // 2026-08-18 along with WsjtxProtocolAdapter and the rest of that transport.
            wsjtxClient = new WsjtxClient(this, port, debug, diagLog, txMode);
            // The wording file (Wording): read once per window, before anything is spoken.
            // List titles and side names follow the wording whenever it changes -- at load and on
            // every wording-editor edit (2026-10-02: they used to refresh only on a transmit-side
            // change or at connect, so a changed title could keep its old name).
            SubscribeWording();
            BackupRetention.EnsureSetting();
            SharedIniNumbers.Ensure(LogbookWindow.ListMaxKey, LogbookWindow.DefaultListMax);
            string wordingNote = Wording.Load(ActiveWordingPath());
            if (wordingNote != null) wsjtxClient.DebugOutput($"{DateTime.Now:HH:mm:ss} {wordingNote}");
            if (_iniRepairReport != null)
            {
                wsjtxClient.DebugOutput($"{DateTime.Now:HH:mm:ss} {_iniRepairReport}");
                _iniRepairReport = null;
            }
            if (_sharedSettingsReport != null)
            {
                wsjtxClient.DebugOutput($"{DateTime.Now:HH:mm:ss} {_sharedSettingsReport}");
                if (_sharedSettingsFailed)
                    BeginInvoke(new Action(() => wsjtxClient?.StatusView?.ShowMessage(Wording.Get("Msg.SharedSettingsNotSaved"), false)));
                _sharedSettingsReport = null;
                _sharedSettingsFailed = false;
            }
            if (parsedCallWaitingRowOrder != null)
            {
                wsjtxClient.callWaitingRowOrderFields = parsedCallWaitingRowOrder;
            }
            if (parsedRawDecodeRowOrder != null)
            {
                wsjtxClient.rawDecodeRowOrderFields = parsedRawDecodeRowOrder;
            }
            if (iniFile != null)
            {
                int.TryParse(iniFile.Read("txOddOffset"), out int cachedOdd);
                int.TryParse(iniFile.Read("txEvenOffset"), out int cachedEven);
                if (cachedOdd > 0) wsjtxClient.cachedOddOffset = cachedOdd;
                if (cachedEven > 0) wsjtxClient.cachedEvenOffset = cachedEven;
            }
            wsjtxClient.myContinent = myContinent;
            if (myContinent != null) replyLocalCheckBox.Text = myContinent;
            if (offsetLoLimit > 0) wsjtxClient.offsetLoLimit = offsetLoLimit;
            if (offsetHiLimit > 0) wsjtxClient.offsetHiLimit = offsetHiLimit;
            wsjtxClient.useRR73 = useRR73;
            wsjtxClient.ApplySortOrder(
                ParseRankOrder(rankOrderStr, rankMethodIdx),
                ParseRankBeam(rankBeamStr, rankMethodIdx));
            wsjtxClient.ApplyCategoryWeights(ParseCategoryWeights(categoryWeightsStr));
            wsjtxClient.ApplyCallingPriorities(ParseCallingPriorities(callingPrioritiesStr, categoryDisabledStr));
            // Migration (Phase 1): if this config pre-dates Call Filters and the operator had
            // replyDxCheckBox or replyLocalCheckBox enabled, ordinary CQ calls were being admitted.
            // Add DEFAULT to callingEnabled so that admission behaviour is preserved after upgrade.
            //
            // 2026-09-28: each of these three migrations used to run on EVERY load, so a filter
            // the operator unchecked came straight back at the next start (live: "Still Need
            // (worked, unconfirmed)" re-checked every time). Each now runs once per ini,
            // recorded by its own key (RunCallingMigrationOnce).
            if (RunCallingMigrationOnce("callingMigratedDefault")
                && !wsjtxClient.Ranker.callingEnabled.Contains(WsjtxClient.CallCategory.DEFAULT)
                && (replyDxCheckBox.Checked || replyLocalCheckBox.Checked))
            {
                wsjtxClient.Ranker.callingEnabled.Add(WsjtxClient.CallCategory.DEFAULT);
                iniFile.Write("callingPriorities",
                    FormatCallingPriorities(wsjtxClient.Ranker.callingEnabled));
            }
            // Migration: a config saved before STILL_NEEDED existed won't have it in its
            // callingPriorities list, so Still Need live tagging would be silently disabled
            // for existing installs (ParseCallingPriorities only fills in the new default for
            // configs with no saved list at all). Add it once, same tier as WAS/DXCC/ZONE.
            if (RunCallingMigrationOnce("callingMigratedStillNeeded")
                && !string.IsNullOrWhiteSpace(callingPrioritiesStr)
                && !wsjtxClient.Ranker.callingEnabled.Contains(WsjtxClient.CallCategory.STILL_NEEDED))
            {
                wsjtxClient.Ranker.callingEnabled.Add(WsjtxClient.CallCategory.STILL_NEEDED);
                iniFile.Write("callingPriorities",
                    FormatCallingPriorities(wsjtxClient.Ranker.callingEnabled));
            }
            // Same migration, for the same reason, for STILL_UNCONFIRMED (the generalized
            // WAS_UNCONFIRMED/DXCC_UNCONFIRMED replacement -- see AwardTagger.DeriveCategory).
            // A saved list from before the HRC/Still-Need unification has WAS_UNCONFIRMED/
            // DXCC_UNCONFIRMED baked in (those enum values are kept for exactly this reason --
            // never removed, see CallCategory's own comment), but DeriveCategory never assigns
            // them any more, so Alt+N would silently lose the ability to call a worked-but-
            // unconfirmed station unless STILL_UNCONFIRMED takes their place here once.
            // Only where the old list had one of the filters it replaces (operator, 2026-10-02): it
            // used to be added to any older list without it, switching on a filter the operator
            // never had.
            if (RunCallingMigrationOnce("callingMigratedStillUnconfirmed")
                && !string.IsNullOrWhiteSpace(callingPrioritiesStr)
                && (wsjtxClient.Ranker.callingEnabled.Contains(WsjtxClient.CallCategory.WAS_UNCONFIRMED)
                    || wsjtxClient.Ranker.callingEnabled.Contains(WsjtxClient.CallCategory.DXCC_UNCONFIRMED))
                && !wsjtxClient.Ranker.callingEnabled.Contains(WsjtxClient.CallCategory.STILL_UNCONFIRMED))
            {
                wsjtxClient.Ranker.callingEnabled.Add(WsjtxClient.CallCategory.STILL_UNCONFIRMED);
                iniFile.Write("callingPriorities",
                    FormatCallingPriorities(wsjtxClient.Ranker.callingEnabled));
            }
            // Cleanup, every load (not one-time): WAS_NEEDED/WAS_UNCONFIRMED/DXCC_UNCONFIRMED/
            // ZONE_NEEDED are permanently inert now (DeriveCategory never assigns them -- see
            // CallCategory's own comment; the two migrations just above already preserve their
            // real live behavior via STILL_NEEDED/STILL_UNCONFIRMED). Leaving them checked in
            // Row Order's Call Filters list is actively misleading -- confirmed live,
            // 2026-09-11: an operator unchecked "DXCC Worked, Unconfirmed" expecting it to stop
            // DXCC Unconf tags, and nothing changed, because that box has done nothing since
            // the unification landed; the real switch is "Still Need (worked, unconfirmed)" a
            // few rows below it in the same list. Stripped every load, not just once -- there
            // is no scenario where re-adding one of these would restore real function, so
            // there's nothing a one-time flag would need to protect against re-doing.
            var deadCallingCategories = new[]
            {
                WsjtxClient.CallCategory.WAS_NEEDED, WsjtxClient.CallCategory.WAS_UNCONFIRMED,
                WsjtxClient.CallCategory.DXCC_UNCONFIRMED, WsjtxClient.CallCategory.ZONE_NEEDED,
            };
            bool removedDeadCalling = false;
            foreach (var deadCat in deadCallingCategories)
                if (wsjtxClient.Ranker.callingEnabled.Remove(deadCat)) removedDeadCalling = true;
            if (removedDeadCalling)
                iniFile.Write("callingPriorities", FormatCallingPriorities(wsjtxClient.Ranker.callingEnabled));
            wsjtxClient.ApplyWantedCalls(ParseWantedCalls(wantedCallsStr));
            wsjtxClient.ApplySpotWatchCalls(ParseSpotWatchCalls(spotWatchCallsStr));

            dxSpotWatcher = new DxSpotWatcher();
            // Background shutdown / quiescence, 2026-08-23 (independent audit finding):
            // SafeBeginInvoke instead of a raw BeginInvoke -- DxSpotWatcher's own class comment
            // already documents that Updated fires on a background MQTT thread and subscribers
            // must marshal themselves; an MQTT message already being processed when this form
            // starts closing (DxSpotWatcher.Dispose() unsubscribes/disposes the client, but
            // can't reach into a callback already past that point) must not crash trying to
            // BeginInvoke against a torn-down handle.
            dxSpotWatcher.Updated += () => SafeBeginInvoke(RenderSpotWatchList);
            _ = dxSpotWatcher.UpdateWatchList(wsjtxClient.spotWatchCalls); // fire-and-observe -- see UpdateWatchList's own comment
            spotWatchAgeTimer.Start();
            wsjtxClient.usePskReporter = usePskReporter;   // before ApplyEngineMode: the launch reads it
            ApplyEngineMode();      // Phase 4g: always launches the native engine host
            // Logbook migration: while Nexus owns the logbook, keep its outbox sent and the read
            // projection current (no-op otherwise).
            NexusLogbook.StartWorker(msg => wsjtxClient?.DebugOutput(msg));
            if (NexusLogbook.Active)
            {
                _logBecameReadyHandler = () => SafeBeginInvoke(() =>
                {
                    RefreshStillNeedCache();
                    RefreshLogbookWindowIfOpen();
                    if (_announcedLogbookLoading) { _announcedLogbookLoading = false; ShowMsg(Wording.Get("Msg.LogbookReady"), false); }
                });
                NexusLogbook.LogBecameReady += _logBecameReadyHandler;
                // AD9CA 2026-12-03: whenever the read copy catches up with Nexus (the upkeep timer,
                // a download, a save that came back other than "saved"), "still needed" is judged
                // again -- a worked state must not keep saying WAS Needed until the next contact.
                _projectionChangedHandler = () => SafeBeginInvoke(RefreshStillNeedCache);
                NexusLogbook.ProjectionChanged += _projectionChangedHandler;
                if (!NexusLogbook.LogReady)
                {
                    _announcedLogbookLoading = true;
                    ShowMsg(Wording.Get("Msg.LogbookLoading"), false);
                }
            }
            wsjtxClient.rawPriorityTags = rawPriorityTags;
            wsjtxClient.cmdPrompts = cmdPrompts;
            wsjtxClient.usePskReporter = usePskReporter;
            // The earlier call (above, right after hotkeyConfig.LoadFromIni) ran before
            // wsjtxClient existed, so it couldn't yet know a persisted cmdPrompts=true --
            // re-run now that wsjtxClient.cmdPrompts is actually set, so a session that starts
            // with command prompts already on shows hotkey-suffixed names from the first paint,
            // not only after the next hotkey save or Alt+P press.
            RefreshHotkeyAccessibleNames();

            lookupManager = new LookupManager();
            lookupManager.RegisterProvider(dxSpotWatcher);
            lookupManager.Initialize(
                useLookupData,
                qrzEnabled, qrzUsername, qrzPassword, qrzCacheDays,
                lotwEnabled, LookupManager.LotwUsersDays,
                ClubLogAppKey.Resolve(), LookupManager.ClubLogDays,
                fccUlsEnabled,
                qrzLookupPolicy, qrzMinIntervalSeconds,
                callsignLookupProvider,
                hamQthEnabled, hamQthUsername, hamQthPassword, hamQthCacheDays);
            wsjtxClient.lookupManager     = lookupManager;
            CallbookUpdateDlg.Lookups     = lookupManager;   // the Logbook's Update from Callbook looks up with it
            CallbookUpdateDlg.OwnCall     = () => wsjtxClient?.myCall;
            wsjtxClient.lotwBoostEnabled  = lotwBoostEnabled;
            // Background shutdown / quiescence, 2026-08-23 (independent audit finding):
            // SafeBeginInvoke (see its own comment) instead of a raw BeginInvoke -- an in-flight
            // auto-lookup that completes after this form starts closing must not throw
            // ObjectDisposedException/InvalidOperationException trying to marshal back onto a
            // torn-down handle. LookupManager.Dispose() also now guards this same callback
            // on its own side (_disposed check before invoking it at all) -- this is defense in
            // depth for the same race, not a duplicate of it.
            lookupManager.OnLookupCompleted = () =>
                SafeBeginInvoke(() => wsjtxClient.RefreshQueueDisplay());
            // Lookup data downloads: each result to Jimmy's log; a file well out of date said once.
            lookupManager.Log = line => SafeBeginInvoke(() => wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} {line}"));
            lookupManager.OnStale = text => SafeBeginInvoke(() =>
                wsjtxClient?.Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Lookup data", text)));
            lookupManager.StartBackgroundRefreshIfNeeded();
            // ...and checked again every 6 hours while Jimmy runs (it downloads only what is due).
            _lookupDataTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
            _lookupDataTimer.Tick += (s, e) => lookupManager?.StartBackgroundRefreshIfNeeded();
            _lookupDataTimer.Start();

            _spaceWeatherTimer = new System.Windows.Forms.Timer { Interval = 2 * 60 * 1000 };
            _spaceWeatherTimer.Tick += (s, e) => CheckSpaceWeather();
            _spaceWeatherTimer.Start();

            // Loads every .ini file from the RuleDefinitions folder (awards engine).
            // A bad or missing folder must never block startup.
            RuleLibrary.ClubLog = lookupManager.ClubLog;
            try { RuleLibrary.Load(); } catch { }
            RefreshStillNeedCache();   // must run after RuleLibrary.Load() so the saved selection resolves
            // The startup DXCC/state backfill of existing contacts is retired (operator, 2026-10-04: no
            // historical location repair). Our own location is recorded on each NEW contact instead.
            NexusLogbookService.OurLocationFields = OurLocationNow;
            RepairOwnStatesQuietly();
            DisplayTime.Configure(() => Station?.DisplayTimeZone, () => displayInSelectedTimeZone);
            NexusLogbookService.OurPark = () => Station?.MyPark;
            // A profile with a logbook of its own says which, once, after the startup greeting
            // (handoff 33): "Profile K4B, K4B 2026, export only."
            if (LogbookBooks.ActiveId.Length > 0 && !TestModeGuard.IsTestMode)
            {
                var bookTimer = new System.Windows.Forms.Timer { Interval = 6000 };
                bookTimer.Tick += (s, e) =>
                {
                    bookTimer.Stop();
                    bookTimer.Dispose();
                    ShowMsg(LogbookBooks.Describe(ActiveProfileDisplayName()), false);
                };
                bookTimer.Start();
            }
            // The automatic logbook move at startup (Program.RunAutoMoveWithProgress) says what it
            // did, a few seconds in so it follows the startup greeting instead of cutting it off.
            if (NexusLogbookMigration.AutoMoveMessage != null)
            {
                var moveTimer = new System.Windows.Forms.Timer { Interval = 4000 };
                moveTimer.Tick += (s, e) =>
                {
                    moveTimer.Stop();
                    moveTimer.Dispose();
                    ShowMsg(NexusLogbookMigration.AutoMoveMessage, false);
                };
                moveTimer.Start();
            }


            mainLoopTimer.Interval = 10;           //actual is 11-12 msec (due to OS limitations)
            mainLoopTimer.Start();

            wsjtxClient.UpdateModeVisible();

            TopMost = alwaysOnTop;

            UpdateDebug();

            wsjtxClient.UpdateModeSelection();
            SyncCqIntentFromMode();     // force-sync after wsjtxClient is assigned

            // Logbook button — placed below sortOrderButton, derived from its actual Bottom
            // rather than a hardcoded Y so it can never drift back on top of a control above it.
            logbookButton = new System.Windows.Forms.Button
            {
                Text           = "Logbook",
                AccessibleName = "Logbook",
                Location       = new System.Drawing.Point(sortOrderButton.Left, sortOrderButton.Bottom + AppLook.Px(4)),
                Size           = sortOrderButton.Size,   // was a fixed 492 wide: ran off the right edge of a narrower window
                Font           = sortOrderButton.Font,   // the same text as the buttons above it (was the window's much smaller one)
                Anchor         = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right,
                TabIndex       = 50,
            };
            logbookButton.Click += (s2, e2) => OpenLogbookWindow();
            AppLook.Placed(logbookButton);   // placed from sortOrderButton, so already at the text size
            this.Controls.Add(logbookButton);
            logbookButton.BringToFront();

            // POTA/SOTA/DX Spots/Band Conditions/Space Weather window button — below
            // logbookButton, same footprint, same derived-position approach.
            otaSpotsButton = new System.Windows.Forms.Button
            {
                Text           = "POTA / SOTA / DX Spots",
                AccessibleName = "POTA, SOTA, and DX spots",
                Location       = new System.Drawing.Point(logbookButton.Left, logbookButton.Bottom + AppLook.Px(4)),
                Size           = logbookButton.Size,
                Font           = logbookButton.Font,
                Anchor         = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right,
                TabIndex       = 52,
            };
            otaSpotsButton.Click += (s2, e2) => OpenOtaSpotsWindow();
            AppLook.Placed(otaSpotsButton);
            this.Controls.Add(otaSpotsButton);
            otaSpotsButton.BringToFront();

            // Live JAWS-testing finding, 2026-08-21: logbookButton/otaSpotsButton set their own
            // plain, unsuffixed AccessibleName above at construction and then NEVER got it
            // refreshed with their assigned hotkey (F1/Alt+G by default) -- traced to both of
            // Form_Load's own startup-time RefreshHotkeyAccessibleNames() calls (right after
            // hotkeyConfig.LoadFromIni, and again after wsjtxClient is constructed) running
            // BEFORE this point, since these two buttons are created here, later in Form_Load.
            // callCqOptionsButton (constructed earlier, before the second of those two calls)
            // never had this problem for exactly that reason -- it happened to already exist by
            // the time a refresh ran. Every other main-screen button with a hotkey either comes
            // from InitializeComponent() (exists from before Form_Load even starts) or, like
            // callCqOptionsButton, is constructed early enough -- this is the one place in
            // Form_Load where a dynamically-created button's own construction is the LAST thing
            // that touches its AccessibleName before the form is shown, so it needs its own
            // explicit refresh call rather than relying on an earlier one it can't reach.
            RefreshHotkeyAccessibleNames();

            // Weak-signal floor controls — hidden here, reparented into
            // Options > Receive / Auto Reply > Block List while that dialog is open.
            // One number, always in force (operator, 2026-12-21, KF4CCG: the old "Ignore SNR at
            // or below" box seemed to do nothing). -30 is the lowest it goes, not "off": hardly
            // any decode is that weak. A station at or below it is kept off the list, and a
            // listed one leaves as soon as it is decoded at or below it (the old "Remove from
            // list immediately" box is gone too). A changed number applies at once.
            minSnrTextLabel = new Label
            {
                Text     = "Ignore stations at or below",
                AutoSize = true,
                Visible  = false,
            };
            minSnrNumUpDown = new NumericUpDown
            {
                Minimum        = -30,
                Maximum        = 20,
                Value          = -30,
                Width          = 50,
                AccessibleName = "Ignore stations at or below, dB",
                TabIndex       = 69,
                Visible        = false,
            };
            minSnrLabel = new Label
            {
                Text     = "dB",
                AutoSize = true,
                Visible  = false,
            };
            if (iniFile != null)
            {
                // Independent audit finding 4, 2026-08-23 (CONFIRMED bug, MEDIUM PRIORITY):
                // used to assign unconditionally -- NumericUpDown.Value throws
                // ArgumentOutOfRangeException for anything outside [Minimum, Maximum] (-30..20
                // here), so a corrupted/out-of-range saved value crashed startup. Clamped, not
                // silently ignored -- a value 5 dB too high/low is still meaningfully closer to
                // what the operator saved than falling back to the control's unrelated default.
                if (int.TryParse(iniFile.Read("minSnr"), out int savedMinSnr))
                    minSnrNumUpDown.Value = Math.Max(minSnrNumUpDown.Minimum, Math.Min(minSnrNumUpDown.Maximum, savedMinSnr));
                // Settings from before 2026-12-21 (also a profile or customization package): the
                // floor was in force only with its box ticked, so an unticked box becomes -30,
                // which changes nothing for that operator. The old keys are deleted on save.
                if (iniFile.KeyExists("ignoreWeakSnr") && iniFile.Read("ignoreWeakSnr") != "True")
                    minSnrNumUpDown.Value = minSnrNumUpDown.Minimum;
            }
            minSnrNumUpDown.ValueChanged += (s2, e2) => wsjtxClient?.ApplySnrFloorNow();
            this.Controls.Add(minSnrTextLabel);
            this.Controls.Add(minSnrNumUpDown);
            this.Controls.Add(minSnrLabel);

            formLoaded = true;
            ApplyAdvancedLayout();
            ApplyListAppearance();

            // Setup (2026-10-01): while the callsign, grid, radio or its audio devices are
            // missing, open Options as setup once the window is up.
            if (!TestModeGuard.IsTestMode && !SetupComplete)
            {
                _setupPending = true;
                BeginInvoke(new Action(OpenSetup));
            }

            // Deferred via BeginInvoke rather than run here directly: Form_Load fires before
            // Windows has necessarily finished activating/showing the window, so SendKeys.Send
            // (which targets whatever window currently has real OS-level keyboard focus) can
            // fire too early and leave keyboard input going nowhere until the user manually
            // changes focus (e.g. Alt+Tab away and back) -- reported 2026-07-10, reproduced on
            // the unmodified 1.80.0 release build, so this is pre-existing, not a regression.
            // Posting this to run after Form_Load returns gives Windows a chance to finish
            // activating the window first.
            this.BeginInvoke(new Action(() =>
            {
                // Root cause (see ForceForeground's comment): Windows' automatic
                // foreground-activation grant for this launch may already be spent, so
                // Focus() alone (managed-only, no OS-level effect if we're not already the
                // foreground process) isn't enough. Force real OS foreground first.
                ForceForeground();

                if (!this.Focused)
                {
                    this.Focus();
                }

                if (!statusText.Focused)
                {
                    statusText.Focus();
                }
                // Hardened 2026-08-19 (release-blocker follow-up): this SendKeys.Send used to be
                // unconditional here -- it ran every single launch regardless of whether
                // ForceForeground() actually succeeded. ForceForeground can fail to make this the
                // real OS foreground window (AttachThreadInput/SetForegroundWindow have no
                // universal guarantee -- security software, a different foreground owner, or
                // other machine-specific conditions can all defeat it) -- confirmed live that it
                // DOES normally succeed on at least one real launch, but "normally" is not "always
                // guaranteed", and this is the one SendKeys call that fires on every single
                // startup, config valid or not, which is exactly why this was already suspected
                // (see this method's own comment above) as the likely explanation for reports of
                // Jimmy becoming keyboard-unreachable from a genuinely fresh launch, predating
                // this whole investigation. Only send the forced re-announce keystroke once real
                // OS-level foreground is actually confirmed -- if it isn't, skip the forced nudge
                // rather than risk SendKeys's journal-hook mechanism targeting the wrong window;
                // the status text is still set correctly and a screen reader picks it up normally
                // the next time the operator focuses/tabs into the window or a later real status
                // update fires ShowMsg again (which now carries the identical real-foreground
                // guard -- see ShowMsg's own comment).
                if (GetForegroundWindow() == this.Handle)
                    SendKeys.Send("{UP}");
            }));

            if (checkForUpdatesOnStartup)
            {
                _ = CheckForUpdateOnStartupAsync();
            }

            // Rx/Tx frequency-control follow-up, 2026-08-27 (audit finding 3): when this
            // install's saved hotkeys already claimed a key that one of the newer frequency
            // shortcuts defaults to, HotkeyConfig.LoadFromIni left the new shortcut UNassigned
            // rather than silently double-binding. Tell the operator once, so they can set it
            // themselves in Options > Hotkeys.
            if (hotkeyConfig != null && hotkeyConfig.UnassignedDueToConflict.Count > 0)
            {
                var names = hotkeyConfig.UnassignedDueToConflict
                    .Select(a => HotkeyConfig.DisplayNames.TryGetValue(a, out var n) ? n : a.ToString());
                this.BeginInvoke(new Action(() => ShowMsg(
                    Wording.Fill("Msg.HotkeysUnassigned", ("Names", string.Join(", ", names))),
                    false)));
            }
        }

        // Independent audit finding 8, 2026-08-23 (LIKELY bug, MEDIUM/LOW PRIORITY): a
        // fire-and-forget update-check/download Task that later calls plain BeginInvoke with no
        // IsDisposed/Disposing/IsHandleCreated check can throw InvalidOperationException/
        // ObjectDisposedException if the operator closes Jimmy while it's still in flight (the
        // startup check waits up to UpdateChecker's own 15s HTTP timeout; the download/install
        // path can take much longer). Matches OtaSpotsWindow's own already-established
        // SafeBeginInvoke pattern for exactly this disposed-control case.
        // Our own state as LoTW takes it, on contacts logged before 2.0.87 (KF4CCG: "KENTUCKY"). The
        // one repair of logged contacts there is (operator, 2027-01-01), and it says nothing to the
        // operator: the diagnostic log and the support report tell what it did. At every start,
        // because a contact that could not be saved, or a restored backup, is then done next time.
        private void RepairOwnStatesQuietly()
        {
            if (TestModeGuard.IsTestMode || !NexusLogbook.Active) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < 60 && NexusLogbook.Client.StatusJson() == null; i++)
                        System.Threading.Thread.Sleep(1000);
                    var own = new NexusLogbookService().RepairOwnStates();
                    if (own.Fixed == 0) return;
                    string did = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC, {own.Fixed} contacts (was {string.Join(", ", own.Was)})";
                    NexusLogbook.SetMeta(NexusLogbookService.OwnStateRepairKey, did);
                    wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} own state repaired: {did}");
                }
                catch (Exception ex) { wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} own state repair: {ex.Message}"); }
            });
        }

        private void SafeBeginInvoke(Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        // Fire-and-forget from Form_Load: runs entirely on a background thread until it
        // has something to show, then hops back to the UI thread via BeginInvoke. Silent
        // on any failure (network down, GitHub rate limit, etc.) -- see UpdateChecker.
        private async Task CheckForUpdateOnStartupAsync()
        {
            string currentVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? string.Empty;

            UpdateInfo info = await UpdateChecker.CheckForNewerVersionAsync(currentVersion).ConfigureAwait(false);
            if (info == null) return;

            SafeBeginInvoke(() => OfferUpdate(info, currentVersion));
        }

        private void OfferUpdate(UpdateInfo info, string currentVersion)
        {
            // The release notes are shown with the offer (UpdateAvailableDlg), readable before choosing.
            DialogResult result;
            using (var dlg = new UpdateAvailableDlg(info.Version, UpdateAvailableDlg.Summary(friendlyName, info, currentVersion), info.Notes))
                result = dlg.ShowDialog(this);

            if (result != DialogResult.Yes) return;

            _ = DownloadAndInstallUpdateAsync(info);
        }

        private async Task DownloadAndInstallUpdateAsync(UpdateInfo info)
        {
            string msiPath;
            try
            {
                msiPath = await UpdateChecker.DownloadToTempAsync(info.MsiUrl, info.MsiName).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                SafeBeginInvoke(() =>
                    MessageBox.Show(this, $"Could not download the update:{nl}{ex.Message}", "Update Failed",
                        MessageBoxButtons.OK, MessageBoxIcon.Error));
                return;
            }

            SafeBeginInvoke(() =>
            {
                try
                {
                    // UseShellExecute=true, explicit -- see verLabel2_Click's own comment. An
                    // .msi isn't a directly-executable PE file either way; without shell
                    // execution Windows has no association handler to hand it to msiexec.
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(msiPath) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Could not launch the installer:{nl}{ex.Message}", "Update Failed",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                Application.Exit();
            });
        }

        // Found live (release blocker, 2026-08-19): this whole block reads wsjtxClient.*
        // extensively, but wsjtxClient is only ever assigned once Form_Load reaches its own
        // WsjtxClient construction -- a startup that failed before that point (e.g. the
        // IPAddress.Parse crash this same investigation found) left it null, and the
        // original `if (iniFile != null)` guard alone didn't cover that: iniFile is created
        // much earlier in Form_Load, so it was already non-null, and every wsjtxClient.*
        // read below threw NullReferenceException the moment the operator tried to close the
        // window after a failed startup. formLoaded is the existing, already-established
        // "did Form_Load actually finish" flag (set true only at its very end, well after
        // wsjtxClient's construction -- see its own declaration comment) that many other
        // handlers in this class already guard on; reusing it here is the correct fix, not
        // just a null-check bolted onto this one symptom -- a session that never finished
        // starting has nothing real to persist anyway.
        //
        // Profiles feature, 2026-08-24: extracted out of Controller_FormClosing (unchanged
        // body/behavior) so "Save Current Configuration As Profile" can flush every setting to
        // the live iniFile on demand, the same way a clean close always has, without actually
        // closing the app -- SaveProfileAs then copies that exact, now-current file to the new
        // named-profile path (see SaveProfileAs' own comment).
        private void SaveAllSettingsToIniFile()
        {
            if (iniFile != null && formLoaded)
            {
                // Perf, 2026-09-23: this method alone fires 150+ iniFile.Write calls (plus
                // whatever SaveOptionsRelatedSettings/hotkeyConfig.SaveToIni add on top) --
                // batched so a clean shutdown and Save Profile As (which just calls this same
                // method, see its own comment below) do ONE atomic file replace instead of one
                // WritePrivateProfileString per line. Nothing below this point changed; only the
                // wrapping batch scope and the Commit() call at the very end are new.
                using (var batch = iniFile.BeginBatchScope())
                {
                iniFile.Write("debug", wsjtxClient.debug.ToString());
                // Save the Normal-state bounds even if currently maximized/minimized, so
                // restoring later doesn't land on maximized dimensions.
                Rectangle normalBounds = this.WindowState == FormWindowState.Normal
                    ? new Rectangle(this.Location, this.Size)
                    : this.RestoreBounds;
                iniFile.Write("windowPosX", normalBounds.X.ToString());
                iniFile.Write("windowPosY", normalBounds.Y.ToString());
                iniFile.Write("windowWd", normalBounds.Width.ToString());
                iniFile.Write("windowHt", normalBounds.Height.ToString());
                iniFile.Write("windowState", this.WindowState.ToString());
                // ipAddress/multicast (the classic UDP receive-socket's own identity) are no
                // longer written 2026-08-18 -- WsjtxClient no longer has anything to read them
                // back into (WsjtxProtocolAdapter and the whole classic UDP transport are
                // removed). port is still written: it's still genuinely read at startup to
                // build the real engine host's own --jimmy-addr argument (Controller.
                // ApplyEngineMode's jimmyPort, NativeEngineClient.Launch) -- see that call
                // site's own comment for why that specific piece was NOT touched in this pass.
                if (wsjtxClient.port != 0) iniFile.Write("port", wsjtxClient.port.ToString());
                iniFile.Write("timeout", ((int)timeoutNumUpDown.Value).ToString());
                iniFile.Write("minSnr", ((int)minSnrNumUpDown.Value).ToString());
                iniFile.DeleteKey("ignoreWeakSnr");     // migrated at load (2026-12-21)
                iniFile.DeleteKey("removeOnWeakSnr");
                iniFile.Write("useDirected", callDirCqCheckBox.Checked.ToString());
                iniFile.Write("directedCqLockedEntry", directedCqLockedEntry ?? "");
                if (directedTextBox.Text == separateBySpaces) directedTextBox.Clear();
                iniFile.Write("directeds", directedTextBox.Text.Trim());
                iniFile.Write("playMyCall", soundEnabled_CallingMe.ToString());
                iniFile.Write("playLogged", soundEnabled_Logged.ToString());
                iniFile.Write("playCallAdded", soundEnabled_CallAdded.ToString());
                iniFile.Write("useAlertDirected", replyDirCqCheckBox.Checked.ToString());
                if (alertTextBox.Text == separateBySpaces) alertTextBox.Clear();
                iniFile.Write("alertDirecteds", alertTextBox.Text.Trim());
                iniFile.Write("logEarly", logEarlyCheckBox.Checked.ToString());
                iniFile.Write("alwaysOnTop", alwaysOnTop.ToString());
                iniFile.Write("useRR73", wsjtxClient.useRR73.ToString());
                iniFile.Write("skipGrid", skipGridCheckBox.Checked.ToString());
                iniFile.Write("firstRun", "False");
                iniFile.Write("enableReplyDx", replyDxCheckBox.Checked.ToString());
                iniFile.Write("enableReplyLocal", replyLocalCheckBox.Checked.ToString());
                iniFile.Write("diagLog", wsjtxClient.diagLog.ToString());
                // txMode startup is always LISTEN; not persisted across sessions
                iniFile.Write("bestOffset", freqCheckBox.Checked.ToString());
                iniFile.Write("txFreqMode", txFreqMode.ToString());
                iniFile.Write("freqStepHz", freqStepHz.ToString());
                iniFile.Write("optimizeTx", optimizeCheckBox.Checked.ToString());
                if (exceptTextBox.Text == separateBySpaces) exceptTextBox.Clear();
                iniFile.Write("exceptCalls", exceptTextBox.Text.Trim());
                iniFile.Write("callCqDx", callCqDxCheckBox.Checked.ToString());
                iniFile.Write("ignoreNonDx", ignoreNonDxCheckBox.Checked.ToString());
                iniFile.Write("callNonDirCq", callNonDirCqCheckBox.Checked.ToString());
                iniFile.Write("skipLevelPrompt", skipLevelPrompt.ToString());
                iniFile.Write("cqOnly", cqOnlyRadioButton.Checked.ToString());
                iniFile.Write("newOnBand", (bandComboBox.SelectedIndex == 1).ToString());
                iniFile.Write("myContinent", wsjtxClient.myContinent ?? "");   // blank = not specified; never a friendly name
                // T4 fix, 2026-08-23: rankMethod is legacy migration-compatibility data --
                // Controller only ever READS it as a fallback when modern rankOrder/rankBeam are
                // absent (see this method's own rankMethodIdx load above). Once the operator has
                // used Options > Rank Order at least once (RankOrderDlg's own save writes both
                // modern keys together, further below in this file), those keys are the real
                // source of truth and rankMethod stops being rewritten here on every ordinary
                // settings save -- it simply stays at whatever RankOrderDlg last wrote it as,
                // rather than this unrelated save path repeatedly re-deriving and rewriting a
                // now-redundant legacy value. An INI that has never used Rank Order still gets
                // rankMethod written/kept current here, exactly as before.
                if (!iniFile.KeyExists("rankOrder") || !iniFile.KeyExists("rankBeam"))
                    iniFile.Write("rankMethod", wsjtxClient.Ranker.rankMethodIdx.ToString());
                iniFile.Write("categoryWeights",   FormatCategoryWeights(wsjtxClient.Ranker.categoryWeight));
                iniFile.Write("callingPriorities", FormatCallingPriorities(wsjtxClient.Ranker.callingEnabled));
                iniFile.Write("wantedCalls",              FormatWantedCalls(wsjtxClient.wantedCalls));
                iniFile.Write("spotWatchCalls",            FormatSpotWatchCalls(wsjtxClient.spotWatchCalls));
                iniFile.Write("spotWatchSortKey",          spotWatchSortKey);
                iniFile.Write("wantedCallAnywhereEnabled", wantedCallAnywhereEnabled.ToString());
                iniFile.Write("rawPriorityTags",          rawPriorityTags.ToString());
                iniFile.Write("replyRR73", replyRR73CheckBox.Checked.ToString());
                iniFile.Write("cqGrid", cqGridRadioButton.Checked.ToString());
                iniFile.Write("anyMsg", anyMsgRadioButton.Checked.ToString());
                iniFile.Write("txPeriodIdx", periodComboBox.SelectedIndex.ToString());
                iniFile.Write("cmdPrompts", wsjtxClient.cmdPrompts.ToString());
                iniFile.Write("usePskReporter", wsjtxClient.usePskReporter.ToString());
                iniFile.Write("showUsState", showUsStateCheckBox.Checked.ToString());
                // Release-audit finding, 2026-08-20: extracted into SaveOptionsRelatedSettings()
                // (this method's own comment) so OptionsDlg's OK button can also call it right
                // after applying its Save*Tab() methods, instead of these settings only ever
                // reaching disk on a clean app shutdown. Still called here too, unconditionally,
                // for the same reason every other line in this block is (session-level UI state
                // that Options doesn't separately govern).
                SaveOptionsRelatedSettings();
                iniFile.Write("rawShowCq", rawShowCq.ToString());
                iniFile.Write("rawShowDirected", rawShowDirected.ToString());
                iniFile.Write("rawShowReports", rawShowReports.ToString());
                iniFile.Write("rawShowRR73", rawShowRR73.ToString());
                iniFile.Write("rawShow73", rawShow73.ToString());
                iniFile.Write("rawShowPota", rawShowPota.ToString());
                iniFile.Write("rawShowSota", rawShowSota.ToString());
                iniFile.Write("rawShowDx", rawShowDx.ToString());
                iniFile.Write("rawShowSnr", rawShowSnr.ToString());
                iniFile.Write("rawShowGrid", rawShowGrid.ToString());
                iniFile.Write("rawShowCountry", rawShowCountry.ToString());
                iniFile.Write("rawShowDistAz", rawShowDistAz.ToString());
                iniFile.Write("rawOnlyCallsigns", rawOnlyCallsigns.ToString());
                iniFile.Write("rawOnlyUnworked", rawOnlyUnworked.ToString());
                iniFile.Write("rawOnlyRanked", rawOnlyRanked.ToString());
                iniFile.Write("rawPriorityTags", rawPriorityTags.ToString());
                iniFile.Write("rawNewestFirst", rawNewestFirst.ToString());
                iniFile.Write("rawMaxRows", rawMaxRows.ToString());
                iniFile.Write("maxQueuedCalls", maxQueuedCallsBase.ToString());
                iniFile.Write("maxCallQueueAgePeriods", maxCallQueueAgePeriods.ToString());
                iniFile.Write("statusBatchDelayMs", statusBatchDelayMs.ToString());
                iniFile.Write("keepTransmitListDuringTx", keepTransmitListDuringTx.ToString());
                iniFile.Write("suppressReceiveNotificationsDuringTx", suppressReceiveNotificationsDuringTx.ToString());
                iniFile.Write("moveFocusToStatusOnCallSelect", moveFocusToStatusOnCallSelect.ToString());
                iniFile.Write("checkForUpdatesOnStartup", checkForUpdatesOnStartup.ToString());
                iniFile.Write("spaceCallsignsAndGrids", spaceCallsignsAndGrids.ToString());
                iniFile.Write("announceImportantAlertsWhenFocusElsewhere", announceImportantAlertsWhenFocusElsewhere.ToString());
                iniFile.Write("queueSpeechExperiment", queueSpeechExperiment.ToString());
                iniFile.Write("notificationHistoryIncludeRoutineStatus", notificationHistoryIncludeRoutineStatus.ToString());
                iniFile.Write("routineStatusSpeakWhen", routineStatusSpeakWhen.ToString());
                iniFile.Write("routineStatusCondition", routineStatusCondition.ToString());
                iniFile.Write("routineStatusDuringQso",
                    routineStatusCondition == SpeakCondition.OutsideQsoOnly ? "Suppress" : "SpeakNormally");
                // Sound settings
                iniFile.Write("soundFile_CallAdded",        soundFile_CallAdded   ?? "");
                iniFile.Write("soundFile_CallingMe",        soundFile_CallingMe   ?? "");
                iniFile.Write("soundFile_Logged",           soundFile_Logged      ?? "");
                iniFile.Write("soundEnabled_TxEnabled",     soundEnabled_TxEnabled.ToString());
                iniFile.Write("soundFile_TxEnabled",        soundFile_TxEnabled   ?? "");
                iniFile.Write("soundEnabled_Disconnected",  soundEnabled_Disconnected.ToString());
                iniFile.Write("soundFile_Disconnected",     soundFile_Disconnected ?? "");
                iniFile.Write("soundEnabled_NewDxcc",       soundEnabled_NewDxcc.ToString());
                iniFile.Write("soundFile_NewDxcc",          soundFile_NewDxcc      ?? "");
                iniFile.Write("soundEnabled_NewDxccOnBand", soundEnabled_NewDxccOnBand.ToString());
                iniFile.Write("soundFile_NewDxccOnBand",    soundFile_NewDxccOnBand ?? "");
                iniFile.Write("soundEnabled_NewGrid",       soundEnabled_NewGrid.ToString());
                iniFile.Write("soundFile_NewGrid",          soundFile_NewGrid ?? "");
                iniFile.Write("soundEnabled_NewGridOnBand", soundEnabled_NewGridOnBand.ToString());
                iniFile.Write("soundNewOncePerPeriod",      soundNewOncePerPeriod.ToString());
                iniFile.Write("soundFile_NewGridOnBand",    soundFile_NewGridOnBand ?? "");
                iniFile.Write("soundEnabled_AlwaysWanted",  soundEnabled_AlwaysWanted.ToString());
                iniFile.Write("soundFile_AlwaysWanted",     soundFile_AlwaysWanted  ?? "");
                iniFile.Write("soundEnabled_DirectedCq",    soundEnabled_DirectedCq.ToString());
                iniFile.Write("soundFile_DirectedCq",       soundFile_DirectedCq    ?? "");
                iniFile.Write("soundEnabled_Pota",          soundEnabled_Pota.ToString());
                iniFile.Write("soundFile_Pota",             soundFile_Pota          ?? "");
                iniFile.Write("soundEnabled_Sota",           soundEnabled_Sota.ToString());
                iniFile.Write("soundFile_Sota",              soundFile_Sota              ?? "");
                iniFile.Write("soundEnabled_WantedAnywhere", soundEnabled_WantedAnywhere.ToString());
                iniFile.Write("soundFile_WantedAnywhere",    soundFile_WantedAnywhere    ?? "");
                iniFile.Write("soundEnabled_OppositePeriod", soundEnabled_OppositePeriod.ToString());
                iniFile.Write("soundFile_OppositePeriod",    soundFile_OppositePeriod    ?? "");
                iniFile.Write("soundEnabled_AwardNeeded",    soundEnabled_AwardNeeded.ToString());
                iniFile.Write("soundFile_AwardNeeded",       soundFile_AwardNeeded       ?? "");
                iniFile.Write("soundEnabled_SmartDropped",   soundEnabled_SmartDropped.ToString());
                iniFile.Write("soundFile_SmartDropped",      soundFile_SmartDropped      ?? "");
                iniFile.Write("soundEnabled_SmartListEmpty", soundEnabled_SmartListEmpty.ToString());
                iniFile.Write("soundFile_SmartListEmpty",    soundFile_SmartListEmpty    ?? "");
                iniFile.Write("soundEnabled_SmartListFull",  soundEnabled_SmartListFull.ToString());
                iniFile.Write("soundFile_SmartListFull",     soundFile_SmartListFull     ?? "");
                iniFile.Write("soundsEnabled",               soundsEnabled.ToString());
                iniFile.Write("alertRegions",                alertRegions ?? "");
                iniFile.Write("txOddOffset",  wsjtxClient.cachedOddOffset.ToString());
                iniFile.Write("txEvenOffset", wsjtxClient.cachedEvenOffset.ToString());
                // Lookup / Data settings
                iniFile.Write("useLookupData",           useLookupData.ToString());
                iniFile.Write("qrzEnabled",              qrzEnabled.ToString());
                iniFile.Write("qrzUsername",             qrzUsername              ?? "");
                iniFile.Write("qrzPassword",             CredentialProtector.Protect(qrzPassword));
                iniFile.Write("qrzCacheDays",            qrzCacheDays.ToString());
                iniFile.Write("qrzLookupPolicy",         ((int)qrzLookupPolicy).ToString());
                iniFile.Write("qrzMinIntervalSeconds",   qrzMinIntervalSeconds.ToString());
                iniFile.Write("lotwEnabled",             lotwEnabled.ToString());
                iniFile.Write("lotwBoostEnabled",        lotwBoostEnabled.ToString());
                iniFile.Write("fccUlsEnabled",           fccUlsEnabled.ToString());
                iniFile.Write("qrzLogbookApiKey",        CredentialProtector.Protect(qrzLogbookApiKey));
                iniFile.Write("lotwLogbookUser",         lotwLogbookUser          ?? "");
                iniFile.Write("lotwLogbookPass",         CredentialProtector.Protect(lotwLogbookPass));
                iniFile.Write("qrzUploadEnabled",        qrzUploadEnabled.ToString());
                iniFile.Write("qrzUploadRealtime",       qrzUploadRealtime.ToString());
                iniFile.Write("lotwUploadEnabled",        lotwUploadEnabled.ToString());
                iniFile.Write("clubLogUploadEnabled",    clubLogUploadEnabled.ToString());
                iniFile.Write("clubLogUploadRealtime",   clubLogUploadRealtime.ToString());
                iniFile.Write("clubLogUploadEmail",      clubLogUploadEmail       ?? "");
                iniFile.Write("clubLogUploadPassword",   CredentialProtector.Protect(clubLogUploadPassword));
                iniFile.Write("clubLogUploadCallsign",   clubLogUploadCallsign    ?? "");
                iniFile.Write("hrdLogUploadEnabled",     hrdLogUploadEnabled.ToString());
                iniFile.Write("hrdLogUploadRealtime",    hrdLogUploadRealtime.ToString());
                iniFile.Write("hrdLogUploadCode",        CredentialProtector.Protect(hrdLogUploadCode));
                iniFile.Write("hrdLogUploadCallsign",    hrdLogUploadCallsign     ?? "");
                iniFile.Write("n3fjpUploadEnabled",      n3fjpUploadEnabled.ToString());
                iniFile.Write("n3fjpHost",               n3fjpHost                ?? "");
                iniFile.Write("n3fjpPort",               n3fjpPort.ToString());
                iniFile.Write("eqslUploadEnabled",       eqslUploadEnabled.ToString());
                iniFile.Write("eqslUploadRealtime",      eqslUploadRealtime.ToString());
                iniFile.Write("eqslUsername",            eqslUsername             ?? "");
                iniFile.Write("eqslPassword",            CredentialProtector.Protect(eqslPassword));
                iniFile.Write("hamQthEnabled",           hamQthEnabled.ToString());
                iniFile.Write("hamQthUsername",          hamQthUsername           ?? "");
                iniFile.Write("hamQthPassword",          CredentialProtector.Protect(hamQthPassword));
                iniFile.Write("hamQthCacheDays",         hamQthCacheDays.ToString());
                iniFile.Write("callsignLookupProvider",  callsignLookupProvider.ToString());
                iniFile.Write("dxClusterAddress",        dxClusterAddress        ?? "");
                iniFile.Write("tqslStationLocation",     tqslStationLocation      ?? "");
                iniFile.Write("qrzLogbookAutoSyncEnabled",     qrzLogbookAutoSyncEnabled.ToString());
                iniFile.Write("qrzLogbookRefreshDays",         qrzLogbookRefreshDays.ToString());
                iniFile.Write("lotwLogbookAutoSyncEnabled",    lotwLogbookAutoSyncEnabled.ToString());
                iniFile.Write("lotwLogbookRefreshDays",        lotwLogbookRefreshDays.ToString());
                iniFile.Write("clubLogLogbookAutoSyncEnabled", clubLogLogbookAutoSyncEnabled.ToString());
                iniFile.Write("clubLogLogbookRefreshDays",     clubLogLogbookRefreshDays.ToString());
                iniFile.Write("activeAwardRuleIds",  FormatActiveAwardRuleIds(activeAwardRuleIds));
                iniFile.DeleteKey("stillNeedLiveTagRuleId");
                // Phase 4: remove stale keys left by older versions.
                iniFile.DeleteKey("autoReplyNewCq");
                iniFile.DeleteKey("replyOnlyDxcc");
                iniFile.DeleteKey("categoryDisabled");
                // Club Log's key is an app key (ClubLogAppKey), never a per-user
                // setting -- remove any value a pre-cleanup version stored here.
                iniFile.DeleteKey("clubLogApiKey");
                // Club Log is now always-on infrastructure, not a user toggle --
                // remove the old per-user enabled flag left by earlier versions.
                iniFile.DeleteKey("clubLogEnabled");
                // T5A fix, 2026-08-23: six retired radio keys, confirmed via a full read-only
                // inventory of every literal key read/write, settings class, dynamic-key family,
                // migration fallback, EngineHost launch argument, and Nexus consumer -- none of
                // these has any reader, writer, model property, or consumer left anywhere in the
                // current tree. radioPollEnabled/radioPollIntervalMs/radioReadDisplayPwrSwr were
                // superseded by EngineHost's own SNAPSHOT-based radio status; radioStartupPower*
                // were superseded by the intentional retirement of automatic startup RF-power
                // control (Jimmy never polls/controls RF output power -- front-panel control is
                // authoritative). Explicit, versioned allowlist -- never a blanket "delete every
                // unrecognized key" sweep, which could destroy an active, dynamic (Hotkeys/
                // notify*), optional-blank, credential, or forward-version setting.
                iniFile.DeleteKey("radioPollEnabled");
                iniFile.DeleteKey("radioPollIntervalMs");
                iniFile.DeleteKey("radioReadDisplayPwrSwr");
                iniFile.DeleteKey("radioStartupPowerEnabled");
                iniFile.DeleteKey("radioStartupPowerWatts");
                iniFile.DeleteKey("radioStartupPowerMaxWatts");
                hotkeyConfig?.SaveToIni(iniFile);
                batch.Commit();
                }
            }
        }

        // ===== Profiles feature, 2026-08-24 (operator request) =====
        //
        // A profile is nothing more than a complete copy of the SAME .ini format/content
        // Jimmy already reads and writes today -- no new settings architecture, no per-field
        // migration, no duplicated save logic. Save = flush every setting to the live file via
        // SaveAllSettingsToIniFile() (unchanged, existing method), then File.Copy it to a new
        // named path. Load = point the "activeProfile" pointer key (in the built-in/default
        // file, read first thing at startup -- see Form_Load's own comment) at the chosen
        // profile and restart cleanly; Jimmy never merges a second profile's settings into a
        // live session. Delete = a plain file delete, refused for the built-in/default profile
        // (which isn't a file in the Profiles folder at all -- there's nothing there named
        // "default" to delete) and for whichever profile is currently active (would orphan the
        // pointer -- self-healing on the READ side too, see Form_Load, but refused here for a
        // clearer operator experience).
        // 2.0.64: set true by LoadProfile_Click when the operator UNticks "Save current
        // configuration first", so the restart that follows skips serialising the current
        // profile's settings back to its .ini -- discarding this session's temporary tweaks
        // rather than baking them into the profile being left. Everything else about a clean
        // exit (engine halt, pending-upload wait, CloseComm) still runs. One-shot: the process
        // is exiting immediately after, so it never needs resetting.
        private bool _suppressSettingsSaveOnExit;

        private static string ProgramName() => Assembly.GetExecutingAssembly().GetName().Name;
        private static string ProfilesAppDataPath() => $"{Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\\{ProgramName()}";
        private static string BaseIniFilePath() => ProfilesAppDataPath() + "\\" + ProgramName() + ".ini";

        // How far (minutes) a confirmation download row may be from its one logged contact and still
        // be paired with it (NexusReportPairing.MatchMinutes). INI only, in the main Jimmy Next.ini --
        // shared by every profile, not something to change lightly: 30 is what Nexus does, 0 the
        // exact minute only, never more than 30. Written with the default when missing, so it can be
        // found.
        internal const string DownloadMatchMinutesKey = "downloadMatchMinutes";
        private static void LoadDownloadMatchMinutes()
        {
            try
            {
                var ini = new IniFile(BaseIniFilePath());
                string v = (ini.Read(DownloadMatchMinutesKey) ?? "").Trim();
                if (v.Length == 0) { ini.Write(DownloadMatchMinutesKey, NexusReportPairing.DefaultMatchMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)); v = ""; }
                NexusReportPairing.MatchMinutes = int.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int m)
                    ? m : NexusReportPairing.DefaultMatchMinutes;
            }
            catch { NexusReportPairing.MatchMinutes = NexusReportPairing.DefaultMatchMinutes; }
        }
        private static string ProfilesDirectory() => ProfilesAppDataPath() + "\\Profiles";

        // The .ini file that actually governs the running session: the base file, or the named
        // profile its "activeProfile" key points at. Same resolution Form_Load does at startup
        // (see the ResolveActiveIniPath call there, incl. its test-mode skip). internal (not
        // private): SupportReportBuilder.GetIniPath uses this so a support ZIP redacts/attaches
        // the settings that were really in effect -- independent audit finding, 2026-08-30:
        // before this it always attached the base file even while a named profile was active.
        internal static string ActiveIniFilePath()
        {
            string baseIni = BaseIniFilePath();
            return TestModeGuard.IsTestMode ? baseIni : ResolveActiveIniPath(baseIni, ProfilesDirectory());
        }

        // Wording per profile (operator, 2026-10-02): a named profile may have its own wording
        // file, Profiles\Wording\<profile>.txt, used INSTEAD of the shared Wording.txt (the whole
        // file, not just differences). No such file = the shared one, as before. The (Default)
        // profile always uses the shared file.
        internal static string SharedWordingPath() => Path.Combine(ProfilesAppDataPath(), Wording.FileName);
        internal static string ProfileWordingPath(string profile) => Path.Combine(ProfilesDirectory(), "Wording", profile + ".txt");

        // The active named profile, or null for (Default).
        internal static string ActiveNamedProfile()
        {
            string active = SafeReadBaseIniKey("activeProfile");
            return string.IsNullOrWhiteSpace(active) || !File.Exists(Path.Combine(ProfilesDirectory(), active + ".ini")) ? null : active;
        }

        internal static string ActiveWordingPath()
        {
            string profile = ActiveNamedProfile();
            return profile != null && File.Exists(ProfileWordingPath(profile)) ? ProfileWordingPath(profile) : SharedWordingPath();
        }

        // A deleted profile's own wording, or one given up for the shared wording: kept in
        // Backups, never just deleted.
        internal static void BackUpAndRemoveProfileWording(string profile)
        {
            string file = ProfileWordingPath(profile);
            if (!File.Exists(file)) return;
            string dir = Path.Combine(ProfilesAppDataPath(), "Backups");
            Directory.CreateDirectory(dir);
            File.Move(file, Path.Combine(dir, $"wording-{profile}-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), true);
            BackupRetention.Prune(dir, "wording-*.txt");
        }

        // Shown in the Profiles menu's own list alongside real named profiles, and used as the
        // reserved name a new profile may not claim -- never a literal product name (the
        // operator's own explicit requirement: don't design this around "Jimmy Next", since the
        // production build is named differently -- ProgramName()/BaseIniFilePath() above are
        // already dynamic for exactly that reason; this label is deliberately NOT).
        private const string DefaultProfileDisplayName = "(Default)";

        // internal (not private): JimmyTests exercises this directly.
        internal static List<string> ListNamedProfiles()
        {
            var names = new List<string>();
            string dir = ProfilesDirectory();
            if (Directory.Exists(dir))
                foreach (string file in Directory.GetFiles(dir, "*.ini"))
                    names.Add(Path.GetFileNameWithoutExtension(file));
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        // Extracted out of Form_Load (2026-08-24) so its own resolution logic -- given the
        // built-in/default file's path and the Profiles folder, which .ini path should this
        // session actually load from -- is independently testable without needing a real
        // Form_Load/startup pass. internal (not private): JimmyTests exercises this directly.
        // No key at all, or a key naming a profile that no longer exists, both fall back to
        // realPathFileNameExt unchanged -- self-healing, never a startup failure.
        internal static string ResolveActiveIniPath(string realPathFileNameExt, string profilesDir)
        {
            if (!File.Exists(realPathFileNameExt)) return realPathFileNameExt;
            try
            {
                string activeProfile = new IniFile(realPathFileNameExt).Read("activeProfile");
                if (!string.IsNullOrWhiteSpace(activeProfile))
                {
                    string candidate = profilesDir + "\\" + activeProfile + ".ini";
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // Falls back to realPathFileNameExt below.
            }
            return realPathFileNameExt;
        }

        // Options > Profiles "Save current configuration first": kept as the operator last set it
        // (2026-09-29), in the base ini beside activeProfile -- not in a profile, since it decides
        // whether the profile gets saved. Checked until first changed.
        internal static bool ProfileSaveFirst
        {
            get => SafeReadBaseIniKey("profileSaveFirst") != "False";
            set
            {
                if (TestModeGuard.IsTestMode) return;
                try
                {
                    string dir = ProfilesAppDataPath();
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    new IniFile(BaseIniFilePath()).Write("profileSaveFirst", value ? "True" : "False");
                }
                catch { }
            }
        }

        // Shared settings (SharedSettings), 2026-09-29: moves over any group not yet shared. A
        // failure changes nothing a profile relies on (see MigrateOnce) and is tried again next
        // start; it goes to the crash log, the debug log and, once, the status line.
        private static string _sharedSettingsReport;
        private static string _iniRepairReport; // IniFile.RepairDuplicateSections, 2026-10-02
        private static bool _sharedSettingsFailed;

        private static void MigrateToSharedSettings(string activeIniPath)
        {
            try { _sharedSettingsReport = SharedSettings.MigrateOnce(ProfilesAppDataPath(), BaseIniFilePath(), ProfilesDirectory(), activeIniPath); }
            catch (Exception ex)
            {
                _sharedSettingsFailed = true;
                _sharedSettingsReport = "shared settings NOT moved over, will retry next start: " + ex.Message;
                CrashLogger.Log("SharedSettings.MigrateOnce", ex);
                try { File.Delete(Path.Combine(ProfilesAppDataPath(), SharedSettings.FileName + ".new")); } catch { }
            }
        }

        // Attaches Shared.ini from `dir` (the settings folder, or the test copy's) when it exists.
        internal static void AttachSharedSettings(IniFile ini, string dir)
        {
            string sharedPath = Path.Combine(dir, SharedSettings.FileName);
            if (ini != null && File.Exists(sharedPath)) ini.AttachShared(new IniFile(sharedPath));
        }

        internal static string SharedIniFilePath() => Path.Combine(ProfilesAppDataPath(), SharedSettings.FileName);

        // The active profile's settings as the running program sees them, shared ones included.
        internal static IniFile OpenActiveIni()
        {
            var ini = new IniFile(ActiveIniFilePath());
            if (!TestModeGuard.IsTestMode) AttachSharedSettings(ini, ProfilesAppDataPath());
            return ini;
        }

        private static string SafeReadBaseIniKey(string key)
        {
            try
            {
                string path = BaseIniFilePath();
                return File.Exists(path) ? new IniFile(path).Read(key) : "";
            }
            catch { return ""; }
        }

        // internal (not private): OptionsDlg's Profiles tab shows this so there's a way to see
        // which profile is actually loaded without going through Load Profile's own picker --
        // the operator hit this gap directly ("no way to tell what profile is loaded").
        internal static string ActiveProfileDisplayName()
        {
            string active = SafeReadBaseIniKey("activeProfile");
            return string.IsNullOrWhiteSpace(active) ? DefaultProfileDisplayName : active;
        }

        // internal (not private): OptionsDlg's new Profiles tab (2026-08-24, see its own
        // comment for why the MenuStrip approach was abandoned) drives this same dialog.
        internal string PromptForText(string title, string prompt, string initialValue)
        {
            using (var dlg = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new Size(360, 110),
            })
            {
                var label = new Label { Text = prompt, AutoSize = true, Location = new Point(10, 12) };
                var textBox = new TextBox { Text = initialValue, Location = new Point(10, 32), Width = 340, AccessibleName = prompt };
                var okButton = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(190, 70), Width = 75 };
                var cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(275, 70), Width = 75 };
                dlg.Controls.Add(label);
                dlg.Controls.Add(textBox);
                dlg.Controls.Add(okButton);
                dlg.Controls.Add(cancelButton);
                dlg.AcceptButton = okButton;
                dlg.CancelButton = cancelButton;
                dlg.ActiveControl = textBox;
                AppLook.Attach(dlg);   // the shared look
                return dlg.ShowDialog(this) == DialogResult.OK ? textBox.Text : null;
            }
        }

        // internal (not private): OptionsDlg's Profiles tab drives this same dialog.
        // preSelect: index to start the list on (e.g. the currently active profile), so the
        // operator lands on it instead of always index 0 -- falls back to 0 when out of range.
        internal string PromptForChoice(string title, string prompt, List<string> choices, int preSelect = 0)
        {
            using (var dlg = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new Size(360, 220),
            })
            {
                var label = new Label { Text = prompt, Location = new Point(10, 10), Size = new Size(340, 32) };
                var listBox = new ListBox { Location = new Point(10, 46), Size = new Size(340, 130), AccessibleName = title };
                listBox.Items.AddRange(choices.Cast<object>().ToArray());
                if (listBox.Items.Count > 0)
                    listBox.SelectedIndex = (preSelect >= 0 && preSelect < listBox.Items.Count) ? preSelect : 0;
                var okButton = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(190, 182), Width = 75 };
                var cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(275, 182), Width = 75 };
                dlg.Controls.Add(label);
                dlg.Controls.Add(listBox);
                dlg.Controls.Add(okButton);
                dlg.Controls.Add(cancelButton);
                dlg.AcceptButton = okButton;
                dlg.CancelButton = cancelButton;
                dlg.ActiveControl = listBox;
                MouseRows.DoubleClickDoes(listBox, okButton.PerformClick);
                AppLook.Attach(dlg);   // the shared look
                if (dlg.ShowDialog(this) != DialogResult.OK) return null;
                return listBox.SelectedItem as string;
            }
        }

        // A name a named profile may have: not the (Default) label, and usable as a file name.
        internal static bool IsUsableProfileName(string name) =>
            !string.IsNullOrWhiteSpace(name) && name == name.Trim()
            && !string.Equals(name, DefaultProfileDisplayName, StringComparison.OrdinalIgnoreCase)
            && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        // Copies the settings in effect now to the named profile (overwriting it): its ini, its
        // companion contest ini and, when the current profile has its own, its wording. Returns the
        // new profile's ini path, or null when there is no active settings file.
        private string CopyCurrentSettingsToProfile(string name)
        {
            string dir = ProfilesDirectory();
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string destPath = dir + "\\" + name + ".ini";

            // Flush every setting to the LIVE ini file first (the exact, unchanged save path
            // a clean close already uses) so the copy below reflects the true current
            // configuration, not whatever was last written on an earlier close/Options-save.
            SaveAllSettingsToIniFile();
            if (iniFile == null) return null;
            File.Copy(iniFile.FilePath, destPath, overwrite: true);

            // Nexus contesting foundation: the companion contest ini (per-contest saved
            // entry defaults) is named after and lives beside the profile ini it belongs
            // to -- copy it too so "Save Profile As" carries a profile's contest defaults
            // forward the same way it already carries every other setting. Not an error if
            // the source profile has never entered a contest (file simply doesn't exist yet).
            string srcContestIni = ContestConfigStore.CompanionPathFor(iniFile.FilePath);
            string destContestIni = ContestConfigStore.CompanionPathFor(destPath);
            if (!string.IsNullOrEmpty(srcContestIni) && File.Exists(srcContestIni))
                File.Copy(srcContestIni, destContestIni, overwrite: true);

            // The profile's own wording goes with it; shared wording stays shared.
            string ownWording = ActiveWordingPath();
            if (!string.Equals(ownWording, SharedWordingPath(), StringComparison.OrdinalIgnoreCase))
            {
                Wording.Save();
                Directory.CreateDirectory(Path.GetDirectoryName(ProfileWordingPath(name)));
                File.Copy(ownWording, ProfileWordingPath(name), overwrite: true);
            }
            return destPath;
        }

        // internal (not private): called from OptionsDlg's Profiles tab button.
        internal void SaveProfileAs_Click()
        {
            string name = PromptForText("Save Current Configuration As Profile", "Profile name:", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (!IsUsableProfileName(name))
            {
                MessageBox.Show(this, $"'{name}' is not a valid profile name.", "Invalid Name",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                string destPath = ProfilesDirectory() + "\\" + name + ".ini";
                if (File.Exists(destPath))
                {
                    var confirm = MessageBox.Show(this, $"A profile named '{name}' already exists. Overwrite it?",
                        "Overwrite Profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (confirm != DialogResult.Yes) return;
                }

                if (CopyCurrentSettingsToProfile(name) == null)
                {
                    MessageBox.Show(this, "No active settings file to save from.", "Save Profile Failed",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                ShowMsg(Wording.Fill("Msg.ProfileSaved", ("Profile", name)), false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not save profile: {ex.Message}", "Save Profile Failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // internal (not private): called from OptionsDlg's Profiles tab button.
        // saveCurrentFirst mirrors the tab's "Save current configuration first" checkbox
        // (default checked = today's behaviour). Unchecked = load the other profile WITHOUT
        // writing this session's changes back into the current profile first; safe shutdown
        // (engine halt, upload cleanup) is unaffected either way.
        internal void LoadProfile_Click(bool saveCurrentFirst = true)
        {
            var names = new List<string> { DefaultProfileDisplayName };
            names.AddRange(ListNamedProfiles());

            string activeDisplayName = ActiveProfileDisplayName();
            int preSelect = names.FindIndex(n => string.Equals(n, activeDisplayName, StringComparison.OrdinalIgnoreCase));
            var decorated = names.Select((n, i) => i == preSelect ? n + " (active)" : n).ToList();

            string chosenDecorated = PromptForChoice("Load Profile", "Choose a profile to load. The window reopens with it; the radio stays connected.", decorated, preSelect < 0 ? 0 : preSelect);
            if (chosenDecorated == null) return;
            int chosenIdx = decorated.IndexOf(chosenDecorated);
            string chosen = chosenIdx >= 0 ? names[chosenIdx] : chosenDecorated;

            string currentActive = SafeReadBaseIniKey("activeProfile");
            bool isDefaultChoice = string.Equals(chosen, DefaultProfileDisplayName, StringComparison.OrdinalIgnoreCase);
            // Handoff 33: a profile on another logbook is not loaded mid-contact or mid-contest.
            string chosenIni = isDefaultChoice ? BaseIniFilePath() : Path.Combine(ProfilesDirectory(), chosen + ".ini");
            if (!string.Equals(ProfileLogbookId(chosenIni), LogbookBooks.ActiveId, StringComparison.OrdinalIgnoreCase))
            {
                string blocked = LogbookChangeBlocked();
                if (blocked != null)
                {
                    MessageBox.Show(this, $"'{chosen}' uses another logbook. {blocked}", "Load Profile",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            bool alreadyActive = isDefaultChoice
                ? string.IsNullOrWhiteSpace(currentActive)
                : string.Equals(chosen, currentActive, StringComparison.OrdinalIgnoreCase);
            if (alreadyActive)
            {
                MessageBox.Show(this, $"'{chosen}' is already the active profile.", "Load Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string savePhrase = saveCurrentFirst
                ? "This session's changes to the current profile are saved first."
                : "This session's changes to the current profile will be discarded.";
            var confirm = MessageBox.Show(this,
                $"Loading '{chosen}' reopens the window with its settings; the radio stays connected. {savePhrase} Continue?",
                "Load Profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            try
            {
                string dir = ProfilesAppDataPath();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var baseIni = new IniFile(BaseIniFilePath());
                baseIni.Write("activeProfile", isDefaultChoice ? "" : chosen);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not switch profiles: {ex.Message}", "Load Profile Failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // Unchecked "Save current configuration first": the restart below must NOT flush this
            // session's settings back into the profile we're leaving. The activeProfile pointer
            // was already written above, so the switch itself still happens.
            if (!saveCurrentFirst)
            {
                _suppressSettingsSaveOnExit = true;
                wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} profile switch to '{chosen}': operator chose NOT to save current configuration first");
            }

            SwitchProfileInPlace();
        }

        // internal (not private): called from OptionsDlg's Profiles tab button.
        internal void DeleteProfile_Click()
        {
            var names = ListNamedProfiles();
            if (names.Count == 0)
            {
                MessageBox.Show(this, "There are no named profiles to delete.", "Delete Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string chosen = PromptForChoice("Delete Profile",
                "Choose a profile to permanently delete. The built-in default profile cannot be deleted.", names);
            if (chosen == null) return;

            string currentActive = SafeReadBaseIniKey("activeProfile");
            if (string.Equals(chosen, currentActive, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    $"'{chosen}' is the currently active profile and cannot be deleted. Load a different profile first.",
                    "Delete Profile", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var confirm = MessageBox.Show(this, $"Permanently delete profile '{chosen}'? This cannot be undone.",
                "Delete Profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes) return;

            try
            {
                File.Delete(ProfilesDirectory() + "\\" + chosen + ".ini");

                // Companion contest ini (see SaveProfileAs_Click's matching comment) -- delete it
                // alongside the profile it belongs to so no orphaned contest-defaults file is
                // left behind. Not an error if this profile never entered a contest.
                string chosenContestIni = ContestConfigStore.CompanionPathFor(ProfilesDirectory() + "\\" + chosen + ".ini");
                if (!string.IsNullOrEmpty(chosenContestIni) && File.Exists(chosenContestIni))
                    File.Delete(chosenContestIni);
                BackUpAndRemoveProfileWording(chosen);

                ShowMsg(Wording.Fill("Msg.ProfileDeleted", ("Profile", chosen)), false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not delete profile: {ex.Message}", "Delete Profile Failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Customization package (CustomizationPackage): Options > Profiles' Export button. Writes
        // the chosen parts of the active profile, plus the wording file, to one zip file.
        internal void ExportCustomizations_Click()
        {
            var all = CustomizationParts.Notifications | CustomizationParts.Sounds | CustomizationParts.Operating
                    | CustomizationParts.Hotkeys | CustomizationParts.ListDisplay | CustomizationParts.BandFrequencies
                    | CustomizationParts.ContestCategories;
            var parts = PromptForParts("Export Customizations",
                "Choose what to export. Radio, audio, station, logins and windows are never included.",
                all, CustomizationParts.Notifications | CustomizationParts.Sounds);
            if (parts == CustomizationParts.None) return;
            // The wording file travels with the notifications, with no checkbox of its own: it is
            // not public (operator, 2026-10-01).
            if (parts.HasFlag(CustomizationParts.Notifications)) parts |= CustomizationParts.Wording;

            using (var sfd = new SaveFileDialog
            {
                Title = "Export customizations",
                Filter = CustomizationPackage.FileFilter,
                FileName = CustomizationPackage.DefaultFileName,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                OverwritePrompt = true,
            })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SaveAllSettingsToIniFile();   // export what is in effect now, as Save Profile As does
                    if (iniFile == null) throw new InvalidOperationException("no active settings file");
                    var pkg = CustomizationPackage.FromProfile(iniFile.FilePath,
                        ActiveWordingPath(), parts, NotificationSounds.SoundsFolder,
                        NotificationSounds.UserSoundsFolder);
                    pkg.ProfileName = ActiveNamedProfile();   // offered as the destination on import
                    pkg.Save(sfd.FileName);
                    ShowMsg(Wording.Fill("Msg.CustomizationsExported", ("Parts", CustomizationPackage.Describe(parts))), false);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Could not export customizations: {ex.Message}", "Export Customizations",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        // Options > Profiles' Import button. Reads a package and lets the operator choose the profile
        // it goes into -- the current one, or the named profile it was exported from (2026-10-07;
        // a new one starts as a copy of the current settings) -- and which of its parts to take.
        // One question then says everything that will happen (skipped hotkeys, own sounds
        // replaced) before anything changes; the destination profile and its wording are backed up
        // if chosen, the parts applied, and the result reported. Into the current profile the
        // window then reopens; into another, the current profile stays loaded. The radio and audio
        // settings are never touched.
        internal void ImportCustomizations_Click()
        {
            string file;
            using (var ofd = new OpenFileDialog
            {
                Title = "Import customizations",
                Filter = CustomizationPackage.FileFilter,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                file = ofd.FileName;
            }

            CustomizationPackage pkg;
            try { pkg = CustomizationPackage.Load(file); }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not import that file: {ex.Message}.", "Import Customizations",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var offered = pkg.Parts & ~CustomizationParts.Wording;   // wording only travels with notifications
            if (offered == CustomizationParts.None)
            {
                MessageBox.Show(this, "Could not import that file: it holds nothing to import.", "Import Customizations",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Where it goes: the current profile, or the named profile the file came from. The name
            // is the one written in the file (never the file's own name), and only if it is usable.
            string current = ActiveProfileDisplayName();
            string target = current, note = "";
            string named = pkg.ProfileName?.Trim();
            if (named == null)
                note = " The file names no profile, so it goes into the current one.";
            else if (!IsUsableProfileName(named))
                note = " The profile name in the file can't be used, so it goes into the current one.";
            else if (!string.Equals(named, current, StringComparison.OrdinalIgnoreCase))
            {
                string existing = ListNamedProfiles().FirstOrDefault(n => string.Equals(n, named, StringComparison.OrdinalIgnoreCase));
                var choices = new List<string> { $"Current profile, {current}",
                    existing != null ? $"{existing}, named in the file" : $"{named}, a new profile named in the file" };
                string pick = PromptForChoice("Import Customizations", "Import into which profile?", choices);
                if (pick == null) return;
                if (pick == choices[1]) target = existing ?? named;
            }
            bool intoCurrent = target == current;
            string targetIni = intoCurrent ? null : Path.Combine(ProfilesDirectory(), target + ".ini");
            bool isNew = !intoCurrent && !File.Exists(targetIni);

            bool makeBackup = true;   // the operator's choice, checked by default (2026-10-01)
            var parts = PromptForParts("Import Customizations", $"Choose what to import into profile '{target}'." + note,
                offered, offered,   // everything the file really holds starts checked (2026-10-07)
                intoCurrent ? "Back up my current settings first" : $"Back up profile '{target}' first", ref makeBackup);
            if (parts == CustomizationParts.None) return;
            if (parts.HasFlag(CustomizationParts.Notifications)) parts |= pkg.Parts & CustomizationParts.Wording;

            // A file giving two actions one key: its hotkeys are not imported at all -- taking one
            // would leave the other on its default key, which may clash too -- and the rest is
            // (operator, 2026-10-02).
            var clashes = parts.HasFlag(CustomizationParts.Hotkeys) ? pkg.HotkeyClashes() : new List<string>();
            string clashText = "Hotkeys are not imported: the file gives more than one action the same key.\n" + string.Join("\n", clashes);
            if (clashes.Count > 0)
            {
                parts &= ~CustomizationParts.Hotkeys;
                if (parts == CustomizationParts.None)
                {
                    MessageBox.Show(this, clashText, "Import Customizations", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            // Everything that will happen, in one question, before anything changes.
            string dataFolder = ProfilesAppDataPath();
            var replaced = parts.HasFlag(CustomizationParts.Sounds)
                ? pkg.SoundsReplaced(dataFolder, NotificationSounds.SoundsFolder) : new List<string>();
            var question = new System.Text.StringBuilder($"Import {CustomizationPackage.Describe(parts)} into profile '{target}'?");
            if (isNew) question.Append(" It is a new profile, made from a copy of your current settings.");
            else if (!intoCurrent) question.Append(" It already exists; only those parts of it change.");
            if (clashes.Count > 0) question.Append("\n\n").Append(clashText);
            if (replaced.Count > 0)
                question.Append($"\n\nThis replaces {(replaced.Count == 1 ? "one of your own sounds" : $"{replaced.Count} of your own sounds")}, " +
                    $"which every profile uses: {string.Join(", ", replaced)}.");
            if (pkg.Ignored > 0)
                question.Append($"\n\n{pkg.Ignored} {(pkg.Ignored == 1 ? "entry" : "entries")} in the file can't be imported and {(pkg.Ignored == 1 ? "is" : "are")} left out.");
            question.Append("\n\n").Append(makeBackup ? "A backup is made first. " : "No backup is made. ")
                    .Append(intoCurrent ? "The window then reopens; the radio stays connected." : $"You stay on profile '{current}'.");
            if (MessageBox.Show(this, question.ToString(), "Import Customizations", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            bool created = false;
            string backup = null;
            try
            {
                SaveAllSettingsToIniFile();   // this session's changes are kept, and in the backup
                if (iniFile == null) throw new InvalidOperationException("no active settings file");
                if (isNew)
                {
                    created = true;   // set first: a copy that fails partway is cleaned up too
                    CopyCurrentSettingsToProfile(target);
                }
                var ini = intoCurrent ? iniFile : new IniFile(targetIni);
                // Imported wording replaces the destination's wording: into the current profile,
                // the wording in effect (its own, else the shared); into another, that profile's
                // own -- made now if it had none -- so the shared wording never changes for it.
                string wordingPath = intoCurrent ? ActiveWordingPath() : ProfileWordingPath(target);
                backup = makeBackup
                    ? CustomizationPackage.Backup(ini.FilePath, wordingPath, Path.Combine(dataFolder, "Backups"),
                        "import", CustomizationPackage.Describe(parts), target)
                    : null;
                if (!intoCurrent && parts.HasFlag(CustomizationParts.Wording)) Directory.CreateDirectory(Path.GetDirectoryName(wordingPath));
                pkg.ApplyTo(ini, parts, dataFolder, NotificationSounds.SoundsFolder, backup, wordingPath: wordingPath);
                wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} customizations imported ({CustomizationPackage.Describe(parts)}) from '{file}' into '{target}'{(isNew ? " (new profile)" : "")}; backup: {backup ?? "none (operator's choice)"}");
            }
            catch (Exception ex)
            {
                wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} customizations import into '{target}' failed: {ex.Message}");
                if (created)   // a half-made new profile is not kept
                    try
                    {
                        File.Delete(targetIni);
                        string contestIni = ContestConfigStore.CompanionPathFor(targetIni);
                        if (!string.IsNullOrEmpty(contestIni) && File.Exists(contestIni)) File.Delete(contestIni);
                        if (File.Exists(ProfileWordingPath(target))) File.Delete(ProfileWordingPath(target));
                    }
                    catch { }
                MessageBox.Show(this, $"Could not import customizations: {ex.Message}" +
                    (backup != null ? "\n\nUndo an Import puts back anything already changed." : ""),
                    "Import Customizations", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string done = $"Imported {CustomizationPackage.Describe(parts)} into profile '{target}'.";
            if (!intoCurrent)
            {
                MessageBox.Show(this, done + $" You are still on profile '{current}'.", "Import Customizations",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            MessageBox.Show(this, done + " The window now reopens.", "Import Customizations",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            // The imported settings are on disk; closing must not write this window's older copy
            // over them. Reloading picks them up (engine handed over, as a profile switch does).
            _suppressSettingsSaveOnExit = true;
            SwitchProfileInPlace();
        }

        // Options > Profiles' "Undo an import..." (operator, 2026-10-02): puts back the settings
        // from just before an import -- the profile, wording, contest file and the operator's own
        // sounds the import replaced -- from that import's backup. The settings in effect now are
        // backed up first ("before-undo"), and listed too, so an undo can itself be undone. A
        // backup only ever goes back to the profile it came from.
        internal void UndoImport_Click()
        {
            string root = Path.Combine(ProfilesAppDataPath(), "Backups");
            var backups = new List<CustomizationPackage.BackupInfo>();
            if (Directory.Exists(root))
                foreach (string d in Directory.GetDirectories(root, "before-*"))
                {
                    string n = Path.GetFileName(d);
                    if (!n.StartsWith("before-import-", StringComparison.OrdinalIgnoreCase)
                        && !n.StartsWith("before-undo-", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        var info = CustomizationPackage.ReadBackupInfo(d, BaseIniFilePath(), ProfilesDirectory(), SharedWordingPath());
                        if (!string.IsNullOrEmpty(info.IniPath)) backups.Add(info);
                    }
                    catch { }   // an unreadable backup is simply not offered
                }
            if (backups.Count == 0)
            {
                MessageBox.Show(this, "No imports to undo.", "Undo an Import", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            backups = backups.OrderByDescending(b => b.When).ToList();
            string ProfileName(CustomizationPackage.BackupInfo b) => string.IsNullOrEmpty(b.Profile) ? DefaultProfileDisplayName : b.Profile;
            var lines = backups.Select(b => b.Kind == "undo"
                ? $"Before an undo, {b.When:MMMM d, h:mm tt}, {ProfileName(b)}"
                : $"{b.When:MMMM d, h:mm tt}: {(string.IsNullOrEmpty(b.Parts) ? "settings" : b.Parts)}, into {ProfileName(b)}").ToList();
            for (int i = 1; i < lines.Count; i++)   // two in the same minute still read apart
                if (lines.IndexOf(lines[i]) < i) lines[i] += $" ({backups[i].When:h:mm:ss tt})";

            string pick = PromptForChoice("Undo an Import",
                "Choose the import to undo. Settings go back to how they were just before it.", lines);
            if (pick == null) return;
            var chosen = backups[lines.IndexOf(pick)];
            string profile = ProfileName(chosen);
            bool isActive = string.Equals(profile, ActiveProfileDisplayName(), StringComparison.OrdinalIgnoreCase);
            bool affectsActive = isActive || string.Equals(chosen.WordingPath, ActiveWordingPath(), StringComparison.OrdinalIgnoreCase);

            string question = (chosen.Kind == "undo" ? "Put back the settings from before that undo?" : "Put back the settings you had before this import?")
                + (isActive ? "" : $" It was for profile '{profile}', and only that profile is changed.")
                + (ReferenceEquals(chosen, backups[0]) ? "" : " Changes made since then are undone too.")
                + (affectsActive ? " The window then reopens; the radio stays connected." : "");
            if (MessageBox.Show(this, question, "Undo an Import", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            try
            {
                SaveAllSettingsToIniFile();   // this session's settings are what the undo backup keeps
                string undoDir = CustomizationPackage.Backup(chosen.IniPath, chosen.WordingPath, root,
                    "undo", null, chosen.Profile, prune: false);
                CustomizationPackage.RestoreBackup(chosen, NotificationSounds.UserSoundsFolder, undoDir);
                BackupRetention.Prune(root, "before-undo-*");
                wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} undo: put back '{chosen.Dir}' into '{profile}'; current settings kept in '{undoDir}'");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not undo the import: {ex.Message}", "Undo an Import",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (!affectsActive)
            {
                ShowMsg($"Profile '{profile}' has its settings from before that import.", false);
                return;
            }
            // The put-back files are on disk; closing must not write this window's copy over
            // them. Reopening reads them (engine kept, as a profile switch does).
            _suppressSettingsSaveOnExit = true;
            SwitchProfileInPlace();
        }

        // ── Moving to another computer (ComputerMove, operator 2026-10-02) ─────────────────────

        // Options > Profiles' "Export Everything (for another computer)...".
        internal void ExportEverything_Click()
        {
            var answer = PromptForMovePassword(export: true);
            if (answer == null) return;
            using (var sfd = new SaveFileDialog
            {
                Title = "Export everything for another computer",
                Filter = ComputerMove.FileFilter,
                FileName = ComputerMove.DefaultFileName,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                OverwritePrompt = true,
            })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SaveAllSettingsToIniFile();   // what is in effect now, as Save Profile As does
                    if (NexusLogbook.Active) NexusLogbook.Client.Flush();   // the logbook on disk first
                    ComputerMove.Export(ProfilesAppDataPath(), sfd.FileName, answer.Value.password, answer.Value.includeRadio);
                    wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} exported everything to '{sfd.FileName}' (radio settings {(answer.Value.includeRadio ? "included" : "left out")})");
                    ShowMsg("Everything exported for another computer.", false);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Could not export: {ex.Message}", "Export Everything", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        // Options > Profiles' "Import Everything...": checks the file and its password, prepares it,
        // and closes -- the next start puts it in place, before the engine runs.
        internal void ImportEverything_Click()
        {
            string file;
            using (var ofd = new OpenFileDialog
            {
                Title = "Import everything from another computer",
                Filter = ComputerMove.FileFilter,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                file = ofd.FileName;
            }
            var answer = PromptForMovePassword(export: false);
            if (answer == null) return;
            string problem = ComputerMove.Check(file, answer.Value.password);
            if (problem != null)
            {
                MessageBox.Show(this, problem, "Import Everything", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(this,
                    "Import everything from this file? It replaces all Jimmy Next settings, profiles, logins, sounds and the logbook " +
                    "on this computer. Everything here is backed up first. Jimmy Next then closes; start it again to finish the move.",
                    "Import Everything", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            try
            {
                ComputerMove.Prepare(ProfilesAppDataPath(), file, answer.Value.password);
                wsjtxClient?.DebugOutput($"{DateTime.Now:HH:mm:ss} import everything prepared from '{file}'; finishing at the next start");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not import: {ex.Message}", "Import Everything", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            MessageBox.Show(this, "Jimmy Next will now close. Start it again to finish the move.", "Import Everything",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _suppressSettingsSaveOnExit = true;   // what is here is about to be replaced
            Close();
        }

        // The move file's password (twice when exporting) and, when exporting, whether the radio and
        // decode-engine settings go too (off unless checked). null on Cancel.
        private (string password, bool includeRadio)? PromptForMovePassword(bool export)
        {
            using (var dlg = new Form
            {
                Text = export ? "Export Everything" : "Import Everything",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                ClientSize = new Size(380, export ? 196 : 110),
            })
            {
                string intro = export
                    ? "Choose a password for the file. Your logins are locked with it; you need it on the other computer."
                    : "The password chosen when the file was made:";
                var label = new Label { Text = intro, Location = new Point(10, 10), Size = new Size(360, 32) };
                var pw = new TextBox { Location = new Point(10, 46), Width = 250, UseSystemPasswordChar = true, AccessibleName = "Password" };
                dlg.Controls.Add(label);
                dlg.Controls.Add(pw);
                TextBox again = null;
                CheckBox radio = null;
                if (export)
                {
                    dlg.Controls.Add(new Label { Text = "Password again:", Location = new Point(10, 76), AutoSize = true });
                    again = new TextBox { Location = new Point(10, 94), Width = 250, UseSystemPasswordChar = true, AccessibleName = "Password again" };
                    radio = new CheckBox { Text = "Include radio and decode engine settings", Location = new Point(10, 124), AutoSize = true,
                        AccessibleName = "Include radio and decode engine settings" };
                    dlg.Controls.Add(again);
                    dlg.Controls.Add(radio);
                }
                if (again != null) PasswordReveal.Attach(pw, again);   // one check box shows both
                else PasswordReveal.Attach(pw);
                int by = export ? 160 : 76;
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(210, by), Width = 75 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(295, by), Width = 75 };
                dlg.Controls.Add(ok);
                dlg.Controls.Add(cancel);
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                dlg.ActiveControl = pw;
                while (true)
                {
                    AppLook.Attach(dlg);   // the shared look
                    if (dlg.ShowDialog(this) != DialogResult.OK) return null;
                    if (pw.Text.Length == 0) { MessageBox.Show(this, "Please type a password.", dlg.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); continue; }
                    if (export && pw.Text != again.Text)
                    {
                        MessageBox.Show(this, "The two passwords are not the same.", dlg.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        again.Text = "";
                        dlg.ActiveControl = pw;
                        continue;
                    }
                    return (pw.Text, radio?.Checked ?? false);
                }
            }
        }

        // One checkbox per available part, the defaults checked; returns the parts left checked
        // (None on Cancel or none checked).
        private CustomizationParts PromptForParts(string title, string prompt, CustomizationParts available, CustomizationParts defaults)
        {
            bool unused = false;
            return PromptForParts(title, prompt, available, defaults, null, ref unused);
        }

        // ...plus, when extraOption is given, one more checkbox after the parts (e.g. "Back up my
        // current settings first"), starting as extraChecked and returning its final state.
        private CustomizationParts PromptForParts(string title, string prompt, CustomizationParts available, CustomizationParts defaults,
            string extraOption, ref bool extraChecked)
        {
            var order = new[] { CustomizationParts.Notifications, CustomizationParts.Sounds, CustomizationParts.Operating,
                                CustomizationParts.Hotkeys, CustomizationParts.ListDisplay, CustomizationParts.BandFrequencies,
                                CustomizationParts.ContestCategories };
            var shown = order.Where(p => available.HasFlag(p)).ToList();
            using (var dlg = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
            })
            {
                // Tall enough for the whole prompt (an import's can run to three lines).
                int labelHeight = Math.Max(32, TextRenderer.MeasureText(prompt, dlg.Font, new Size(340, 0), TextFormatFlags.WordBreak).Height);
                dlg.ClientSize = new Size(360, 58 + labelHeight + (shown.Count + (extraOption != null ? 1 : 0)) * 26);
                var label = new Label { Text = prompt, Location = new Point(10, 10), Size = new Size(340, labelHeight) };
                dlg.Controls.Add(label);
                var boxes = new List<(CheckBox Box, CustomizationParts Part)>();
                int y = 14 + labelHeight;
                foreach (var p in shown)
                {
                    string name = CustomizationPackage.Describe(p);
                    name = char.ToUpper(name[0]) + name.Substring(1);
                    var cb = new CheckBox { Text = name, AccessibleName = name, Checked = defaults.HasFlag(p), Location = new Point(14, y), AutoSize = true };
                    dlg.Controls.Add(cb);
                    boxes.Add((cb, p));
                    y += 26;
                }
                CheckBox extraBox = null;
                if (extraOption != null)
                {
                    extraBox = new CheckBox { Text = extraOption, AccessibleName = extraOption, Checked = extraChecked, Location = new Point(14, y), AutoSize = true };
                    dlg.Controls.Add(extraBox);
                    y += 26;
                }
                var okButton = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(190, y + 6), Width = 75 };
                var cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(275, y + 6), Width = 75 };
                dlg.Controls.Add(okButton);
                dlg.Controls.Add(cancelButton);
                dlg.AcceptButton = okButton;
                dlg.CancelButton = cancelButton;
                if (boxes.Count > 0) dlg.ActiveControl = boxes[0].Box;
                AppLook.Attach(dlg);   // the shared look
                if (dlg.ShowDialog(this) != DialogResult.OK) return CustomizationParts.None;
                if (extraBox != null) extraChecked = extraBox.Checked;
                var chosen = CustomizationParts.None;
                foreach (var (box, part) in boxes) if (box.Checked) chosen |= part;
                return chosen;
            }
        }

        // Closes this window and lets Program.Main open a fresh one with the profile just chosen,
        // in the same program -- the running engine handed over rather than restarted. The normal
        // FormClosing path runs (settings saved or not, as chosen; transmit halted in Closing()).
        private void SwitchProfileInPlace()
        {
            // Not while a dialog of another window is open (ModalElsewhere): finish it first.
            if (ModalElsewhere.BringOpenDialogForward(this)) return;
            ReopenForProfile = true;
            // Handoff 33: a profile with another logbook gets a new engine on that logbook's
            // folder. The running one is NOT handed over: it is stopped with this window
            // (CloseComm), after waiting for uploads in flight, so nothing of this logbook's --
            // a write, an upload, a delayed answer -- can reach the other one. What is still
            // queued stays in this logbook's own outbox for the next time it is used.
            LogbookChangingOnReopen = !string.Equals(ProfileLogbookId(ResolveActiveIniPath(BaseIniFilePath(), ProfilesDirectory())),
                                                     LogbookBooks.ActiveId, StringComparison.OrdinalIgnoreCase);
            if (!LogbookChangingOnReopen && !TestModeGuard.IsTestMode && nativeEngineClient != null && nativeEngineClient.Running && _engineSessionToken != null)
                EngineHandoffOut = new EngineHandoff { Client = nativeEngineClient, SessionToken = _engineSessionToken };
            Close();
        }

        // ── Logbooks for profiles (handoff 33) ─────────────────────────────────
        internal const string LogbookIdKey = "logbookId";
        internal bool LogbookChangingOnReopen { get; private set; }

        // The logbook a profile's settings file names ("" = the main logbook).
        internal static string ProfileLogbookId(string iniPath)
        {
            try { return File.Exists(iniPath) ? (new IniFile(iniPath).Read(LogbookIdKey) ?? "").Trim() : ""; }
            catch { return ""; }
        }

        // Why the logbook cannot be changed right now (null = it can): not while a contact or a
        // contest is under way -- its writes and its contest log belong to this logbook.
        internal string LogbookChangeBlocked()
        {
            string inProg = wsjtxClient?.CallInProgress;
            if (!string.IsNullOrEmpty(inProg)) return $"A contact with {inProg} is in progress. Finish or stop it first.";
            if (contestWorkflow != null && contestWorkflow.IsSessionActive) return "A contest is running in this logbook. Leave the contest first (Contesting window).";
            return null;
        }

        // Options > Profiles: this profile now keeps its contacts in another logbook. Saved in the
        // profile, and Jimmy Next reopens with it (a new engine on that logbook).
        internal bool UseLogbookForThisProfile(string id, IWin32Window owner)
        {
            string blocked = LogbookChangeBlocked();
            if (blocked != null)
            {
                MessageBox.Show(owner, blocked, "Logbook", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            var book = LogbookBooks.Find(id);
            if (book == null) return false;
            if (string.Equals(book.Id, LogbookBooks.ActiveId, StringComparison.OrdinalIgnoreCase)) return false;
            if (MessageBox.Show(owner,
                    $"Use {book.Name} for profile {ActiveProfileDisplayName()}?{Environment.NewLine}{Environment.NewLine}" +
                    $"Jimmy Next reopens with it. Transmit stops, and the engine restarts on that logbook. " +
                    (book.ExportOnly ? "It is export only: nothing is uploaded or downloaded." : "Uploads follow your settings in Options.") +
                    $" The {LogbookBooks.Active.Name} keeps its contacts.",
                    "Logbook", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return false;
            wsjtxClient?.HaltTxForLogbookChange();
            iniFile?.Write(LogbookIdKey, book.Id);
            optionsDlg?.Close();
            BeginInvoke(new Action(SwitchProfileInPlace));
            return true;
        }

        // A dialog opened from another Jimmy window (Logbook Center, Help) leaves this window
        // usable (ModalElsewhere, operator 2026-10-17).
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (ModalElsewhere.IsDisable(ref m) && IsHandleCreated && !IsDisposed)
                BeginInvoke(new Action(() => ModalElsewhere.KeepUsable(this)));
        }

        private void Controller_FormClosing(object sender, FormClosingEventArgs e)
        {
            // Dialogs of other windows still open (a Logbook dialog): they are closed first, as Cancel
            // closes them, and then this close runs again -- closing the window under an open dialog
            // would leave its code running on a closed window (ModalElsewhere.CloseDialogsThen).
            if (e.CloseReason == CloseReason.UserClosing && !ReopenForProfile
                && ModalElsewhere.CloseDialogsThen(this, () => { if (!IsDisposed) Close(); }))
            {
                e.Cancel = true;
                return;
            }
            // A support report still being written (or made) would be lost with the program:
            // ask, and stay open on No. Not on a profile switch -- there the program goes on and
            // what was typed is kept for the next time the form is opened (CloseForOwner below).
            var report = _supportReportWindow;
            if (report != null && !report.IsDisposed && !ReopenForProfile && e.CloseReason == CloseReason.UserClosing
                && (report.HasDraft || report.Submitting))
            {
                if (MessageBox.Show(this, report.Submitting
                            ? "A support report is being made. Close Jimmy Next anyway?"
                            : "A support report is open and has not been sent. Close Jimmy Next and discard it?",
                        "Jimmy Next", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            // Normally the final flush of every setting to the active .ini. Skipped only when the
            // operator unticked "Save current configuration first" on a profile switch -- see
            // _suppressSettingsSaveOnExit. Everything below (upload wait, CloseComm/engine halt)
            // still runs regardless.
            // Item 2: stop the per-band level debounce timer now. When the save below runs it
            // rewrites the level map as part of the complete save; when it is suppressed the
            // operator deliberately discarded this session's changes, so a pending per-band
            // level must be dropped with them, not sneaked to disk here.
            _txLevelPersistTimer?.Stop();
            if (!_suppressSettingsSaveOnExit)
                SaveAllSettingsToIniFile();

            // Codex Audit 02 finding, 2026-08-21 ("improve shutdown handling for outstanding
            // optional remote-upload work"): a real-time QRZ/Club Log/HRDLog/eQSL upload from a
            // QSO logged moments ago could still be in flight right now (LiveQsoUploadOrchestrator
            // .ImportLiveLoggedQso's own Task.Run, tracked there for exactly this). Must run
            // BEFORE CloseComm() below, not after: CloseComm() disposes nativeEngineClient, which
            // kills the EngineHost process an in-flight eQSL upload is still routed through
            // (ExternalDataClient), so waiting after that point would be pointless for eQSL
            // specifically. Bounded to 3s -- long enough for a real upload that's genuinely almost
            // done, short enough that closing Jimmy never feels hung waiting on a dead network
            // call; either way CloseComm() below still runs unconditionally afterward.
            wsjtxClient?.LiveQsoUploader?.WaitForPendingUploads(TimeSpan.FromSeconds(3));

            CloseComm();
            optionsDlg?.Close();
            if (helpDlg != null) helpDlg.Close();
            _supportReportWindow?.CloseForOwner(keepDraft: ReopenForProfile);
            _logbookWindow?.Close();
            _smartModeWindow?.Close();
            _otaSpotsWindow?.Close();
            _notificationHistoryWindow?.Close();
            contestPollTimer?.Stop();
            _contestingWindow?.Close();
        }

        public void SaveHotkeyConfig()
        {
            if (iniFile != null) hotkeyConfig?.SaveToIni(iniFile);
            RefreshHotkeyAccessibleNames();
        }

        // Perf, 2026-09-23: lets OptionsDlg's okButton_Click (see its own comment) batch its whole
        // run of Save*Tab()/SaveOptionsRelatedSettings writes into one atomic save, the same way
        // SaveAllSettingsToIniFile batches its own. Returns null if there's no active ini file yet
        // (Options can't meaningfully open before one exists) -- callers use the null-conditional
        // Commit on it, and `using` already tolerates a null resource.
        public IniFile.BatchScope BeginSettingsBatch() => iniFile?.BeginBatchScope();

        // Release-audit finding, 2026-08-20 ("settings persistence should not rely only on
        // clean shutdown"): Radio/Decode/Frequencies/Notifications/NativeEngine/Settings all
        // apply live to memory the instant OptionsDlg's OK button runs their own Save*Tab()
        // methods -- the feature they control genuinely changes right then -- but the actual
        // INI DISK WRITE for every one of them used to only ever happen inside
        // Controller_FormClosing. A crash, forced kill, or Windows shutdown any time between an
        // Options change and the next CLEAN close silently reverted the operator's own change
        // for the next session, even though it had already been working correctly the whole
        // time in between. Same "commit a settings category to disk right when its own Save
        // flow completes, not only on clean shutdown" fix already established for hotkeys
        // (SaveHotkeyConfig above, called from OptionsDlg.cs's SaveHotkeysTab) -- this just
        // extends it to every other Options-governed settings object. Called from both
        // Controller_FormClosing (unconditionally, alongside the rest of that method's own
        // session-state save) and OptionsDlg's okButton_Click (right after its own Save*Tab()
        // calls) -- redundant on a normal clean-OK-then-later-clean-close session, which is
        // fine; an extra INI write of already-correct data is cheap and harmless.
        // 2.0.58: set + immediately persist the operator continent (Options > Receive / Auto
        // Reply). code is a 2-letter continent code or "" / null; anything invalid normalizes
        // to null ("not specified"), which keeps the existing conservative DX-classification
        // fallback. Written straight to the ini so it survives even an unclean shutdown.
        // Options > General "Space callsigns and grids": apply the choice live (the next status
        // render, ~1 s away, picks it up -- no restart) and write it to the active-profile ini
        // right now, so it survives an unclean shutdown. Mirrors SetAndPersistMyContinent.
        // Presentation only -- see the spaceCallsignsAndGrids field comment.
        public void SetAndPersistSpaceCallsignsAndGrids(bool on)
        {
            spaceCallsignsAndGrids = on;
            iniFile?.Write("spaceCallsignsAndGrids", on.ToString());
        }

        // Options: the display time zone and whether displays use it, written at once.
        public void SetAndPersistDisplayTimeZone(string zoneId, bool use)
        {
            Station.DisplayTimeZone = zoneId ?? "";
            displayInSelectedTimeZone = use;
            iniFile?.Write("stationDisplayTimeZone", Station.DisplayTimeZone);
            iniFile?.Write("displayInSelectedTimeZone", use.ToString());
        }

        public void SetAndPersistMyContinent(string code)
        {
            string norm = WsjtxClient.NormalizeContinent(code);
            if (wsjtxClient != null) wsjtxClient.myContinent = norm;
            if (iniFile != null) iniFile.Write("myContinent", norm ?? "");
            // Fix, 2026-09-14: keep the on-screen (and screen-reader-announced) checkbox label in
            // sync the instant the operator changes continent in Options -- previously only
            // Form_Load ever set this text (see its own "replyLocalCheckBox.Text = myContinent"
            // line), so changing continent here left the OLD code showing/announced until the
            // next restart. "loc" matches the control's own designer default (unset continent).
            replyLocalCheckBox.Text = norm ?? "loc";
        }

        // Item 1/2 (2026-09-03): persist the global routine-status speech-timing choice the
        // moment the operator changes it in Options (it also lands in SaveAllSettingsToIniFile
        // on clean shutdown; this makes it durable immediately, matching the History window's
        // own "Include routine status" live-write).
        public void PersistRoutineStatusSpeakWhen()
        {
            try
            {
                iniFile?.Write("routineStatusSpeakWhen", routineStatusSpeakWhen.ToString());
                iniFile?.Write("routineStatusCondition", routineStatusCondition.ToString());
                // Legacy key kept in sync for a clean rollback to a pre-2026-09-04 build.
                iniFile?.Write("routineStatusDuringQso",
                    routineStatusCondition == SpeakCondition.OutsideQsoOnly ? "Suppress" : "SpeakNormally");
                // 2026-09-05: the two receive-side role scopes are edited on the same Options
                // page as the routine timing/condition -- make them durable immediately too.
                iniFile?.Write("notifyReceiveSideIdScope", Notifications.ReceiveSideIdScope.ToString());
                iniFile?.Write("notifyReceiveCountScope", Notifications.ReceiveCountScope.ToString());
            }
            catch { }
        }

        // Item 2 (2026-09-10): called on the UI thread from DirectSetEngineTxLevel's confirmed
        // callback, after Radio.LastTxLevel (and, when per-band memory is on, Radio.TxLevelByBand)
        // has already been updated in memory. Debounces the disk write -- each confirmed
        // adjustment restarts the timer, so a run of rapid F11/F12 presses settles to a single
        // profile write of the final confirmed value. Despite the name, this now also covers the
        // unconditional LastTxLevel (2026-09-14) -- kept as one debounce/flush path rather than a
        // second timer for a value that's confirmed at the exact same moment.
        internal void NoteTxLevelPerBandConfirmed()
        {
            if (iniFile == null || _txLevelPersistTimer == null) return;
            _txLevelPersistTimer.Stop();
            _txLevelPersistTimer.Start();
        }

        private void txLevelPersistTimer_Tick(object sender, EventArgs e)
        {
            _txLevelPersistTimer.Stop();
            PersistTxLevelPerBandNow();
        }

        // Test-only hook (JimmyTests, see InternalsVisibleTo in AssemblyInfo.Testing.cs): point
        // the debounced per-band persistence at a scratch ini so NoteTxLevelPerBandConfirmed /
        // FlushPendingTxLevelPersist / PersistTxLevelPerBandNow can be exercised without a full
        // Form_Load. Not used in production -- Form_Load resolves iniFile to the active profile.
        internal void SetIniFileForTest(IniFile ini) => iniFile = ini;

        // Writes the per-band F11/F12 level map AND the unconditional LastTxLevel, to the ACTIVE
        // profile's ini -- iniFile is already resolved to that profile at startup
        // (ResolveActiveIniPath), so this never writes into the default profile while a named
        // profile is active. Both hold only engine-CONFIRMED values, so there is nothing
        // unconfirmed to persist here.
        internal void PersistTxLevelPerBandNow()
        {
            try
            {
                if (iniFile == null) return;
                Radio.SaveLastTxLevelToIni(iniFile);
                Radio.SaveFtDriveToIni(iniFile);
            }
            catch { }
        }

        // Item 2: commit any pending debounced per-band level write immediately. Called before a
        // confirmed band change and before every complete settings save / clean shutdown, so the
        // latest confirmed level is on disk at those points no matter where the timer was.
        internal void FlushPendingTxLevelPersist()
        {
            if (_txLevelPersistTimer == null) return;
            bool wasPending = _txLevelPersistTimer.Enabled;
            _txLevelPersistTimer.Stop();
            if (wasPending) PersistTxLevelPerBandNow();
        }

        public void SaveOptionsRelatedSettings()
        {
            if (iniFile == null) return;
            // Item 2: a complete settings save rewrites the whole per-band level map below, so
            // the pending debounced write is now redundant -- drop the timer rather than let it
            // fire a second, identical write shortly after.
            _txLevelPersistTimer?.Stop();
            Settings.SaveToIni(iniFile);
            AppLook.SaveBounds((key, value) => iniFile.Write(key, value));
            Radio.SaveToIni(iniFile);
            Decode.SaveToIni(iniFile);
            Frequencies.SaveToIni(iniFile);
            Notifications.SaveToIni(iniFile);
            iniFile.Write(OpenSpotting.TakePartKey, OpenSpotting.TakePart.ToString());
            iniFile.Write(OpenSpotting.ShowScoresKey, OpenSpotting.ShowScores.ToString());
            iniFile.Write(OpenSpotting.ConsentedKey, OpenSpotting.Consented.ToString());
            NativeEngine.SaveToIni(iniFile);
            Station.SaveToIni(iniFile);

            // Fix, 2026-09-14: this method's own header comment already claimed to extend
            // "commit to disk now" to "every other Options-governed settings object," but it only
            // ever covered the six SaveToIni calls above -- everything a Save*Tab() method in
            // OptionsDlg sets directly on Controller fields (Lookup/Logging, the Advanced/Raw
            // Decode display flags, Wanted Calls' "anywhere" toggle, Spot Watch's sort key, every
            // Sound tab setting, and General's queue-size/always-on-top) was applied live but only
            // ever reached DISK on a clean Controller_FormClosing or a Profile save -- a crash,
            // power loss, or forced kill in between silently reverted it. Mirrors the exact
            // iniFile.Write calls SaveAllSettingsToIniFile already makes for these same fields --
            // duplicated rather than extracted into a shared helper, so this fix touches nothing
            // in that existing, already-working clean-shutdown path.
            SaveAdvancedDisplaySettings();
            SaveWantedCallsAndSpotWatchOptionsSettings();
            SaveGeneralQueueSettings();
            SaveSoundSettings();
            SaveLookupSettings();
        }

        private void SaveAdvancedDisplaySettings()
        {
            iniFile.Write("rawShowCq", rawShowCq.ToString());
            iniFile.Write("rawShowDirected", rawShowDirected.ToString());
            iniFile.Write("rawShowReports", rawShowReports.ToString());
            iniFile.Write("rawShowRR73", rawShowRR73.ToString());
            iniFile.Write("rawShow73", rawShow73.ToString());
            iniFile.Write("rawShowPota", rawShowPota.ToString());
            iniFile.Write("rawShowSota", rawShowSota.ToString());
            iniFile.Write("rawShowDx", rawShowDx.ToString());
            iniFile.Write("rawShowSnr", rawShowSnr.ToString());
            iniFile.Write("rawShowGrid", rawShowGrid.ToString());
            iniFile.Write("rawShowCountry", rawShowCountry.ToString());
            iniFile.Write("rawShowDistAz", rawShowDistAz.ToString());
            iniFile.Write("rawOnlyCallsigns", rawOnlyCallsigns.ToString());
            iniFile.Write("rawOnlyUnworked", rawOnlyUnworked.ToString());
            iniFile.Write("rawOnlyRanked", rawOnlyRanked.ToString());
            iniFile.Write("rawPriorityTags", rawPriorityTags.ToString());
            iniFile.Write("rawNewestFirst", rawNewestFirst.ToString());
            iniFile.Write("rawMaxRows", rawMaxRows.ToString());
            iniFile.Write("keepTransmitListDuringTx", keepTransmitListDuringTx.ToString());
        }

        private void SaveWantedCallsAndSpotWatchOptionsSettings()
        {
            iniFile.Write("wantedCallAnywhereEnabled", wantedCallAnywhereEnabled.ToString());
            iniFile.Write("spotWatchSortKey", spotWatchSortKey);
        }

        private void SaveGeneralQueueSettings()
        {
            iniFile.Write("maxQueuedCalls", maxQueuedCallsBase.ToString());
            iniFile.Write("maxCallQueueAgePeriods", maxCallQueueAgePeriods.ToString());
            iniFile.Write("alwaysOnTop", alwaysOnTop.ToString());
        }

        private void SaveSoundSettings()
        {
            // playMyCall/playLogged/playCallAdded are the pre-existing ini key names for these
            // three events' enabled flags (predating the Sounds tab's soundEnabled_* naming
            // scheme) -- kept as-is for backward compatibility with every existing install's ini.
            iniFile.Write("playCallAdded",              soundEnabled_CallAdded.ToString());
            iniFile.Write("playMyCall",                 soundEnabled_CallingMe.ToString());
            iniFile.Write("playLogged",                 soundEnabled_Logged.ToString());
            iniFile.Write("soundFile_CallAdded",        soundFile_CallAdded   ?? "");
            iniFile.Write("soundFile_CallingMe",        soundFile_CallingMe   ?? "");
            iniFile.Write("soundFile_Logged",           soundFile_Logged      ?? "");
            iniFile.Write("soundEnabled_TxEnabled",     soundEnabled_TxEnabled.ToString());
            iniFile.Write("soundFile_TxEnabled",        soundFile_TxEnabled   ?? "");
            iniFile.Write("soundEnabled_Disconnected",  soundEnabled_Disconnected.ToString());
            iniFile.Write("soundFile_Disconnected",     soundFile_Disconnected ?? "");
            iniFile.Write("soundEnabled_NewDxcc",       soundEnabled_NewDxcc.ToString());
            iniFile.Write("soundFile_NewDxcc",          soundFile_NewDxcc      ?? "");
            iniFile.Write("soundEnabled_NewDxccOnBand", soundEnabled_NewDxccOnBand.ToString());
            iniFile.Write("soundFile_NewDxccOnBand",    soundFile_NewDxccOnBand ?? "");
            iniFile.Write("soundEnabled_NewGrid",       soundEnabled_NewGrid.ToString());
            iniFile.Write("soundFile_NewGrid",          soundFile_NewGrid ?? "");
            iniFile.Write("soundEnabled_NewGridOnBand", soundEnabled_NewGridOnBand.ToString());
            iniFile.Write("soundNewOncePerPeriod",      soundNewOncePerPeriod.ToString());
            iniFile.Write("soundFile_NewGridOnBand",    soundFile_NewGridOnBand ?? "");
            iniFile.Write("soundEnabled_AlwaysWanted",  soundEnabled_AlwaysWanted.ToString());
            iniFile.Write("soundFile_AlwaysWanted",     soundFile_AlwaysWanted  ?? "");
            iniFile.Write("soundEnabled_DirectedCq",    soundEnabled_DirectedCq.ToString());
            iniFile.Write("soundFile_DirectedCq",       soundFile_DirectedCq    ?? "");
            iniFile.Write("soundEnabled_Pota",          soundEnabled_Pota.ToString());
            iniFile.Write("soundFile_Pota",             soundFile_Pota          ?? "");
            iniFile.Write("soundEnabled_Sota",           soundEnabled_Sota.ToString());
            iniFile.Write("soundFile_Sota",              soundFile_Sota              ?? "");
            iniFile.Write("soundEnabled_WantedAnywhere", soundEnabled_WantedAnywhere.ToString());
            iniFile.Write("soundFile_WantedAnywhere",    soundFile_WantedAnywhere    ?? "");
            iniFile.Write("soundEnabled_OppositePeriod", soundEnabled_OppositePeriod.ToString());
            iniFile.Write("soundFile_OppositePeriod",    soundFile_OppositePeriod    ?? "");
            iniFile.Write("soundEnabled_AwardNeeded",    soundEnabled_AwardNeeded.ToString());
            iniFile.Write("soundFile_AwardNeeded",       soundFile_AwardNeeded       ?? "");
            iniFile.Write("soundEnabled_SmartDropped",   soundEnabled_SmartDropped.ToString());
            iniFile.Write("soundFile_SmartDropped",      soundFile_SmartDropped      ?? "");
            iniFile.Write("soundEnabled_SmartListEmpty", soundEnabled_SmartListEmpty.ToString());
            iniFile.Write("soundFile_SmartListEmpty",    soundFile_SmartListEmpty    ?? "");
            iniFile.Write("soundEnabled_SmartListFull",  soundEnabled_SmartListFull.ToString());
            iniFile.Write("soundFile_SmartListFull",     soundFile_SmartListFull     ?? "");
            iniFile.Write("soundsEnabled",               soundsEnabled.ToString());
            iniFile.Write("alertRegions",                alertRegions ?? "");
        }

        private void SaveLookupSettings()
        {
            iniFile.Write("useLookupData",           useLookupData.ToString());
            iniFile.Write("qrzEnabled",              qrzEnabled.ToString());
            iniFile.Write("qrzUsername",             qrzUsername              ?? "");
            iniFile.Write("qrzPassword",             CredentialProtector.Protect(qrzPassword));
            iniFile.Write("qrzCacheDays",            qrzCacheDays.ToString());
            iniFile.Write("qrzLookupPolicy",         ((int)qrzLookupPolicy).ToString());
            iniFile.Write("qrzMinIntervalSeconds",   qrzMinIntervalSeconds.ToString());
            iniFile.Write("lotwEnabled",             lotwEnabled.ToString());
            iniFile.Write("lotwBoostEnabled",        lotwBoostEnabled.ToString());
            iniFile.Write("fccUlsEnabled",           fccUlsEnabled.ToString());
            iniFile.Write("qrzLogbookApiKey",        CredentialProtector.Protect(qrzLogbookApiKey));
            iniFile.Write("lotwLogbookUser",         lotwLogbookUser          ?? "");
            iniFile.Write("lotwLogbookPass",         CredentialProtector.Protect(lotwLogbookPass));
            iniFile.Write("qrzUploadEnabled",        qrzUploadEnabled.ToString());
            iniFile.Write("qrzUploadRealtime",       qrzUploadRealtime.ToString());
            iniFile.Write("lotwUploadEnabled",        lotwUploadEnabled.ToString());
            iniFile.Write("clubLogUploadEnabled",    clubLogUploadEnabled.ToString());
            iniFile.Write("clubLogUploadRealtime",   clubLogUploadRealtime.ToString());
            iniFile.Write("clubLogUploadEmail",      clubLogUploadEmail       ?? "");
            iniFile.Write("clubLogUploadPassword",   CredentialProtector.Protect(clubLogUploadPassword));
            iniFile.Write("clubLogUploadCallsign",   clubLogUploadCallsign    ?? "");
            iniFile.Write("hrdLogUploadEnabled",     hrdLogUploadEnabled.ToString());
            iniFile.Write("hrdLogUploadRealtime",    hrdLogUploadRealtime.ToString());
            iniFile.Write("hrdLogUploadCode",        CredentialProtector.Protect(hrdLogUploadCode));
            iniFile.Write("hrdLogUploadCallsign",    hrdLogUploadCallsign     ?? "");
            iniFile.Write("n3fjpUploadEnabled",      n3fjpUploadEnabled.ToString());
            iniFile.Write("n3fjpHost",               n3fjpHost                ?? "");
            iniFile.Write("n3fjpPort",               n3fjpPort.ToString());
            iniFile.Write("eqslUploadEnabled",       eqslUploadEnabled.ToString());
            iniFile.Write("eqslUploadRealtime",      eqslUploadRealtime.ToString());
            iniFile.Write("eqslUsername",            eqslUsername             ?? "");
            iniFile.Write("eqslPassword",            CredentialProtector.Protect(eqslPassword));
            iniFile.Write("hamQthEnabled",           hamQthEnabled.ToString());
            iniFile.Write("hamQthUsername",          hamQthUsername           ?? "");
            iniFile.Write("hamQthPassword",          CredentialProtector.Protect(hamQthPassword));
            iniFile.Write("hamQthCacheDays",         hamQthCacheDays.ToString());
            iniFile.Write("callsignLookupProvider",  callsignLookupProvider.ToString());
            iniFile.Write("dxClusterAddress",        dxClusterAddress        ?? "");
            iniFile.Write("tqslStationLocation",     tqslStationLocation      ?? "");
            iniFile.Write("qrzLogbookAutoSyncEnabled",     qrzLogbookAutoSyncEnabled.ToString());
            iniFile.Write("qrzLogbookRefreshDays",         qrzLogbookRefreshDays.ToString());
            iniFile.Write("lotwLogbookAutoSyncEnabled",    lotwLogbookAutoSyncEnabled.ToString());
            iniFile.Write("lotwLogbookRefreshDays",        lotwLogbookRefreshDays.ToString());
            iniFile.Write("clubLogLogbookAutoSyncEnabled", clubLogLogbookAutoSyncEnabled.ToString());
            iniFile.Write("clubLogLogbookRefreshDays",     clubLogLogbookRefreshDays.ToString());
            iniFile.Write("activeAwardRuleIds",  FormatActiveAwardRuleIds(activeAwardRuleIds));
        }

        // Accessibility cleanup, 2026-08-19 (third-party audit): these used to always append the
        // assigned hotkey text to every name (e.g. "Options, Alt O") -- removed per the audit's
        // explicit examples (Options/Row Display Order/Stations Available Sort Order) and applied
        // consistently to the rest of this method's own buttons, since they're all generated by
        // this same pattern and these are custom global hotkeys, not standard WinForms mnemonics
        // JAWS/NVDA already announce on their own.
        //
        // Live-testing finding, 2026-08-21: that removal traded away real information -- a
        // keyboard/screen-reader user tabbing to these buttons had no way to learn their
        // shortcuts at all except by opening Help (Alt+K) separately. Reinstated, but tied to
        // "Show Command Prompts and Hotkeys" (HotkeyAction.Prompts, Alt+P by default) -- the
        // SAME setting that already controls whether Jimmy speaks extra command-key hints
        // elsewhere (WsjtxClient.Display.cs's ShowStatus), so this is one consistent "verbose
        // mode" rather than a second, unrelated toggle. Off (the audit's own concise default):
        // plain names, exactly as the audit intended. On: each name gains ", <hotkey>" -- but
        // ONLY for a button that actually has one assigned; an unassigned/Keys.None control
        // still shows nothing, matching the audit's own "don't say things that aren't true"
        // spirit. logbookButton/otaSpotsButton/callCqOptionsButton don't exist yet on Form_Load's
        // first two calls to this method (hotkeys load, and wsjtxClient's own construction, both
        // before any of the three are created) -- each sets its own initial, plain AccessibleName
        // at construction, matching the null-guards below. callCqOptionsButton happened to be
        // constructed before the SECOND of those two calls, so it was always picked up correctly;
        // logbookButton/otaSpotsButton are constructed later still and were NOT -- live JAWS-
        // testing finding, 2026-08-21: F1/Alt+G never appeared on those two buttons because
        // nothing ever called this method again after they were built. Fixed at the actual
        // construction site (right after otaSpotsButton.BringToFront(), Form_Load) with one more
        // explicit call, rather than here -- this method itself was never the bug, it was always
        // correct once actually called with the buttons in existence.
        public void RefreshHotkeyAccessibleNames()
        {
            if (hotkeyConfig == null) return;
            bool showHotkeys = wsjtxClient != null && wsjtxClient.cmdPrompts;
            optionsButton.AccessibleName   = WithHotkeySuffix("Options", HotkeyAction.Options, showHotkeys);
            rowOrderButton.AccessibleName  = WithHotkeySuffix("Row Display Order", HotkeyAction.RowOrder, showHotkeys);
            sortOrderButton.AccessibleName = WithHotkeySuffix("Stations Available Sort Order", HotkeyAction.SortOrder, showHotkeys);
            modeHelpLabel.AccessibleName   = WithHotkeySuffix("Help", HotkeyAction.Help, showHotkeys);
            if (logbookButton != null)
                logbookButton.AccessibleName = WithHotkeySuffix("Logbook", HotkeyAction.OpenLogbook, showHotkeys);
            if (otaSpotsButton != null)
                otaSpotsButton.AccessibleName = WithHotkeySuffix("POTA, SOTA, and DX spots", HotkeyAction.OpenOtaSpots, showHotkeys);
            if (callCqOptionsButton != null)
                callCqOptionsButton.AccessibleName = WithHotkeySuffix("Call CQ options", HotkeyAction.CallCqOptions, showHotkeys);
            // The lists too, each with its own key (Jim, 2026-12-24).
            logListBox.AccessibleName = WithHotkeySuffix("Auto-logged calls", HotkeyAction.NavLoggedList, showHotkeys);
            wsjtxClient?.UpdateCallListAccessibleName(true);
            wsjtxClient?.RefreshProtocolKeyNames();
        }

        // A protocol window control's name, with its key after it when Prompts is on -- the
        // same rule as the main window's buttons.
        internal string ProtocolKeyName(string baseName, HotkeyAction action) =>
            hotkeyConfig == null ? baseName : WithHotkeySuffix(baseName, action, wsjtxClient != null && wsjtxClient.cmdPrompts);

        // Screen-reader-friendly "Alt, K" format (HotkeyConfig.FormatKeysForHelp), matching the
        // Help dialog's own hotkey wording -- see RefreshHotkeyAccessibleNames's own comment.
        private string WithHotkeySuffix(string baseName, HotkeyAction action, bool showHotkeys)
        {
            if (!showHotkeys) return baseName;
            Keys k = hotkeyConfig[action];
            if (k == Keys.None) return baseName;
            return $"{baseName}, {HotkeyConfig.FormatKeysForHelp(k)}";
        }

        public void CloseComm()
        {
            if (mainLoopTimer != null) mainLoopTimer.Stop();
            mainLoopTimer = null;
            statusMsgTimer.Stop();
            initialConnFaultTimer.Stop();
            // Codex Audit 04 finding 1, 2026-08-21: MUST run before nativeEngineClient.Dispose()
            // below, not after (the order this used to be in) -- wsjtxClient.Closing() is what
            // sends the graceful shutdown HALT_TX and waits briefly for it to actually land
            // (WsjtxClient.cs), which has nothing left to reach once the engine process is
            // already dead. CloseComm() runs unconditionally from Controller_FormClosing (outside
            // its own `iniFile != null && formLoaded` guard) -- a startup that failed before
            // wsjtxClient was ever constructed left this null too, and this was the second,
            // still-unguarded NullReferenceException risk on the same failed-startup-then-close
            // path (found alongside Controller_FormClosing's own fix, 2026-08-19).
            wsjtxClient?.Closing();
            if (EngineHandoffOut != null)
                nativeEngineClient = null;   // handed to the next window (profile switch), still running -- see SwitchProfileInPlace
            else
                nativeEngineClient?.Dispose();   // also stops the native engine host this session launched (and force-releases PTT, if held -- run_radio's own SHUTDOWN handling / the process exit path); last-resort backstop if the graceful halt above didn't confirm
            nativeEngineClient = null;
            if (_logBecameReadyHandler != null) NexusLogbook.LogBecameReady -= _logBecameReadyHandler;
            if (_projectionChangedHandler != null) NexusLogbook.ProjectionChanged -= _projectionChangedHandler;
            NexusLogbook.StopWorker();   // its log output belongs to this window; a next window starts its own
            // Independent audit finding 9, 2026-08-23 (CONFIRMED bug, LOW/MEDIUM PRIORITY):
            // neither background service was ever disposed during shutdown -- both implement
            // IDisposable (a System.Timers.Timer inside LookupManager, a managed MQTT client
            // inside DxSpotWatcher), but nothing here ever called either Dispose(). The OS
            // ultimately reclaims both on process exit, but their callbacks could keep firing
            // during the shutdown window (a lookup completion or spot-watch Updated event
            // reaching BeginInvoke against a form that's now closing), keep network work alive
            // for no reason, and left the implemented IDisposable contracts misleading. Disposed
            // here (after wsjtxClient.Closing()/nativeEngineClient teardown above, before this
            // method returns) and nulled so a second CloseComm() call (Controller_FormClosing can
            // in principle run more than once on some close paths) is a safe no-op rather than a
            // double-dispose.
            dxSpotWatcher?.Dispose();
            dxSpotWatcher = null;
            lookupManager?.Dispose();
            lookupManager = null;
            if (wsjtxClient != null) wsjtxClient.lookupManager = null;   // same object -- clear the mirrored reference too
        }

        // Last, after FormClosing and everything it closed (Options can restart a timer as it
        // closes): stop and dispose every timer this window and its client own. A profile switch
        // keeps the program running for a new window, so one left ticking would reach this closed
        // window (2026-09-29, ObjectDisposedException from initialConnFaultTimer). Harmless on exit.
        private void Controller_FormClosed(object sender, FormClosedEventArgs e)
        {
            StopAllTimers(this);
            Wording.Changed -= ApplyWordingToScreen;
            wsjtxClient?.StopTimersForClose();
        }

        // Every System.Windows.Forms.Timer field of this object, found by type so a timer added
        // later is never missed.
        internal static void StopAllTimers(object owner)
        {
            if (owner == null) return;
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var field in owner.GetType().GetFields(flags))
            {
                if (!typeof(System.Windows.Forms.Timer).IsAssignableFrom(field.FieldType)) continue;
                if (field.GetValue(owner) is System.Windows.Forms.Timer timer)
                {
                    try { timer.Stop(); timer.Dispose(); } catch { }
                }
            }
        }

#if DEBUG
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AllocConsole();
#endif
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Tag any message a hotkey handler produces synchronously with that hotkey's
            // configured label, for Notification History -- scoped strictly to this call
            // (restored, not just cleared, so a nested ProcessCmdKey is handled too). An
            // asynchronous completion that fires later runs with _activeHotkeyOrigin back to
            // whatever it was, never a stale hotkey label.
            string prevOrigin = _activeHotkeyOrigin;
            _activeHotkeyOrigin = ResolveHotkeyOrigin(keyData);
            try { return ProcessCmdKeyCore(ref msg, keyData); }
            finally { _activeHotkeyOrigin = prevOrigin; }
        }

        // A message produced LATER on behalf of a hotkey (an engine confirmation, a meter reading)
        // is tagged with the origin captured at the key press, for Notification History -- the
        // same tag a synchronous message gets (operator report, 2026-09-29: F11/F12's level and
        // Alt+T's "Tune started" showed no hotkey). The caller supplies the captured origin, so a
        // stale "last key pressed" is never guessed.
        internal string ActiveHotkeyOrigin => _activeHotkeyOrigin;

        internal void WithHotkeyOrigin(string origin, Action action)
        {
            string prev = _activeHotkeyOrigin;
            if (origin != null) _activeHotkeyOrigin = origin;
            try { action(); }
            finally { _activeHotkeyOrigin = prev; }
        }

        // F11/F12 held down: Windows key repeat (~30 a second) raced the drive level from 10% to
        // 100% in about a second (live, 2026-09-29) -- a real overdrive risk. A REPEAT (lParam bit
        // 30 set) steps at most every AudioRepeatStepMs; a separate press always steps at once.
        internal const int AudioRepeatStepMs = 330;
        private DateTime _lastAudioLevelStep = DateTime.MinValue;

        private bool AudioLevelKey(ref Message msg, bool up)
        {
            bool repeat = ((long)msg.LParam & 0x40000000L) != 0;
            if (repeat && (DateTime.UtcNow - _lastAudioLevelStep).TotalMilliseconds < AudioRepeatStepMs) return true;
            _lastAudioLevelStep = DateTime.UtcNow;
            return wsjtxClient.AudioLevel(up);
        }

        // The configured hotkey label ("Alt+Z", "Ctrl+Shift+H") for keyData if it is bound to a
        // Jimmy command, else null. Only genuine configured hotkeys get an origin -- a plain
        // Delete/Escape/typing key does not fabricate one.
        private string ResolveHotkeyOrigin(Keys keyData)
        {
            if (keyData == Keys.None) return null;
            foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
                if (hotkeyConfig[action] != Keys.None && hotkeyConfig[action] == keyData)
                    return HotkeyConfig.FormatKeys(keyData);
            return null;
        }

        // WSPR window (2026-12-22): while another protocol runs, its window is the operating
        // window, and these main-window keys work there too. The FT-only keys do not: their
        // lists and calling are not in use.
        // Chat window (2026-12-24, Jim): the operator's own transmit keys work there too --
        // halt, tune, the radio's antenna tuner, power/SWR and F11/F12 -- as set in Options.
        internal bool HandleProtocolWindowKey(ref Message msg, Keys keyData, Form protocolWindow)
        {
            if (!formLoaded || keyData == Keys.None || wsjtxClient == null) return false;
            bool Is(HotkeyAction a) => hotkeyConfig[a] != Keys.None && keyData == hotkeyConfig[a];
            bool handled = true;
            string prev = _activeHotkeyOrigin;
            _activeHotkeyOrigin = HotkeyConfig.FormatKeys(keyData);
            try
            {
                if (Is(HotkeyAction.Help))
                    ShowHelp(protocolWindow is WsprWindow ? BuildProtocolHelpText(HotkeyWindow.Wspr)
                        : BuildProtocolHelpText(HotkeyWindow.Chat, wsjtxClient.CurrentChatMode?.Label));
                else if (Is(HotkeyAction.Options)) optionsButton_Click(null, null);
                else if (Is(HotkeyAction.OpenRadioWindow)) OpenRadioWindow();
                else if (Is(HotkeyAction.ProtocolMenu)) ProtocolMenu.Show(protocolWindow, wsjtxClient);
                else if (Is(HotkeyAction.ToggleMode)) wsjtxClient.ToggleOperatingMode();
                else if (Is(HotkeyAction.BandUp)) wsjtxClient.BandUp();
                else if (Is(HotkeyAction.BandDown)) wsjtxClient.BandDown();
                else if (Is(HotkeyAction.HaltTx)) wsjtxClient.ProtocolHalt();
                else if (Is(HotkeyAction.TuneMode)) wsjtxClient.ToggleTuningProcess();
                else if (Is(HotkeyAction.AntennaTuner)) wsjtxClient.ToggleAntennaTuner();
                else if (Is(HotkeyAction.PowerSwr)) wsjtxClient.ReportPowerSwr();
                else if (Is(HotkeyAction.AudioUp)) AudioLevelKey(ref msg, true);
                else if (Is(HotkeyAction.AudioDown)) AudioLevelKey(ref msg, false);
                else if (Is(HotkeyAction.NotificationHistory)) OpenNotificationHistoryWindow();
                else if (Is(HotkeyAction.ClockStatus)) wsjtxClient.ReportClockStatus();
                else if (Is(HotkeyAction.UploadLotw)) wsjtxClient.UploadLotw();
                else if (Is(HotkeyAction.LookupStation))
                    LookupCall(protocolWindow is ChatWindow cw ? cw.FocusedListCall() : protocolWindow is WsprWindow ww ? ww.FocusedListCall() : null, protocolWindow);
                else if (Is(HotkeyAction.Prompts))
                {
                    // The same on/off as the main window; said once, as the main window's status says it.
                    wsjtxClient.TogglePrompts();
                    wsjtxClient.StatusView?.ShowMessage(Wording.Get(wsjtxClient.cmdPrompts ? "Status.CommandPromptsOn" : "Status.CommandPromptsOff"), false);
                }
                else handled = false;
            }
            finally { _activeHotkeyOrigin = prev; }
            // Options and help open as their own windows; when they close, the main window
            // passes focus back to the protocol window (WsjtxClient.Wspr ShowWsprWindow).
            return handled;
        }

        // Halt Transmit (Alt+H), from the main window or the Radio window.
        private void HaltFromKey()
        {
            if (!wsjtxClient.ConnectedToWsjtx()) return;
            // Captured BEFORE the halt sequence (which clears these) and gated the same
            // way Escape is -- Alt+H used to announce "Tx halted" unconditionally, even
            // in idle Listen mode with nothing to halt. Actions stay unconditional.
            bool hadSomethingToHalt = wsjtxClient.HasActiveTxOrCycle;
            bool smartStartWasActive = wsjtxClient.SmartStartActive;
            string smartStartTarget = wsjtxClient.SmartStartTarget;
            wsjtxClient.AbortContact();
            wsjtxClient.ResetTxToCq();
            listenModeButton_Click(null, null);
            if (hadSomethingToHalt) ShowMsg(Wording.Get("Msg.TxHalted"), true);
            else if (smartStartWasActive)
                ShowMsg(string.IsNullOrEmpty(smartStartTarget) ? Wording.Get("Msg.SmartModeStopped") : Wording.Fill("Msg.SmartModeStoppedFor", ("Call", WsjtxClient.DisplayCallsign(smartStartTarget, spaceCallsignsAndGrids))), true);
        }

        // The Radio window (Ctrl+R, 2026-12-29).
        private RadioWindow _radioWindow;
        internal void RefreshRadioWindowKeyNames() => _radioWindow?.ApplyKeyNames();

        internal void OpenRadioWindow()
        {
            if (wsjtxClient == null) return;
            if (_radioWindow == null || _radioWindow.IsDisposed)
            {
                _radioWindow = new RadioWindow(wsjtxClient);
                _radioWindow.FormClosed += (s, e) => _radioWindow = null;
                _radioWindow.Show();
            }
            else
            {
                if (_radioWindow.WindowState == FormWindowState.Minimized) _radioWindow.WindowState = FormWindowState.Normal;
                _radioWindow.Activate();
            }
        }

        // The main-window keys that work in the Radio window (HotkeyConfig.WorksInRadioWindow). Every
        // other hotkey is taken here and only says where it works.
        internal bool HandleRadioWindowKey(ref Message msg, Keys keyData, bool repeat)
        {
            if (!formLoaded || keyData == Keys.None || wsjtxClient == null) return false;
            HotkeyAction? pressed = null;
            foreach (HotkeyAction a in Enum.GetValues(typeof(HotkeyAction)))
                if (hotkeyConfig[a] == keyData && !HotkeyConfig.WindowOf.ContainsKey(a)) { pressed = a; break; }
            if (pressed == null)
            {
                // The operator's own band keys (Options > Frequencies), as in the main window.
                for (int bi = 0; bi < Frequencies.Bands.Length; bi++)
                    foreach (var entry in Frequencies.Bands[bi])
                        if (entry.Hotkey == keyData)
                        {
                            if (!repeat && wsjtxClient.SelectFrequencyHotkey(bi, entry)) _radioWindow?.BandKeyPressed($"{wsjtxClient.BandsMeters[bi]} meters");
                            return true;
                        }
                return false;
            }
            if (!HotkeyConfig.WorksInRadioWindow.Contains(pressed.Value))
            {
                string key = HotkeyConfig.FormatKeys(keyData);
                if (!repeat && pressed != HotkeyAction.OpenRadioWindow)
                    WithHotkeyOrigin(key, () => ShowMsg(Wording.Fill("Msg.KeyMainWindowOnly", ("Key", key)), false));
                return true;
            }
            if (pressed == HotkeyAction.AudioUp || pressed == HotkeyAction.AudioDown)
            {
                string prev = _activeHotkeyOrigin;
                _activeHotkeyOrigin = HotkeyConfig.FormatKeys(keyData);
                try { AudioLevelKey(ref msg, pressed == HotkeyAction.AudioUp); }
                finally { _activeHotkeyOrigin = prev; }
            }
            else if (!repeat) RunFromRadioWindow(pressed.Value);
            return true;
        }

        internal void RunFromRadioWindow(HotkeyAction action)
        {
            if (wsjtxClient == null) return;
            string prev = _activeHotkeyOrigin;
            _activeHotkeyOrigin = hotkeyConfig[action] == Keys.None ? "Radio" : HotkeyConfig.FormatKeys(hotkeyConfig[action]);
            try
            {
                switch (action)
                {
                    case HotkeyAction.Help: ShowHelp(BuildProtocolHelpText(HotkeyWindow.Radio)); break;
                    case HotkeyAction.Options: optionsButton_Click(null, null); break;
                    // The main window's halt, or the chat and WSPR windows' own while one of those runs.
                    case HotkeyAction.HaltTx:
                        if (wsjtxClient.InChat || wsjtxClient.InWspr) wsjtxClient.ProtocolHalt(); else HaltFromKey();
                        break;
                    case HotkeyAction.TuneMode: wsjtxClient.ToggleTuningProcess(); break;
                    case HotkeyAction.AntennaTuner: wsjtxClient.ToggleAntennaTuner(); break;
                    case HotkeyAction.PowerSwr: wsjtxClient.ReportPowerSwr(); break;
                    case HotkeyAction.BandUp: _radioWindow?.BandKeyPressed(); wsjtxClient.BandUp(); break;
                    case HotkeyAction.BandDown: _radioWindow?.BandKeyPressed(); wsjtxClient.BandDown(); break;
                    case HotkeyAction.UploadLotw: wsjtxClient.UploadLotw(); break;
                    case HotkeyAction.TransmitOn: wsjtxClient.TransmitOnAfterCatLoss(); break;
                    case HotkeyAction.NotificationHistory: OpenNotificationHistoryWindow(); break;
                    case HotkeyAction.ClockStatus: wsjtxClient.ReportClockStatus(); break;
                    case HotkeyAction.AnnounceFreq: wsjtxClient.AnnounceRxTxFrequencies(); break;
                    case HotkeyAction.OpenLogbook: OpenLogbookWindow(); break;
                    case HotkeyAction.AddManualQso: OpenAddManualQso(); break;
                    case HotkeyAction.OpenOtaSpots: OpenOtaSpotsWindow(); break;
                    case HotkeyAction.OpenContesting: OpenContestingWindow(); break;
                    case HotkeyAction.SmartStartStatus: wsjtxClient.ReportSmartStartStatus(); break;
                    case HotkeyAction.StationWatchStatus: wsjtxClient.ReportStationWatchStatus(); break;
                    case HotkeyAction.ReportSlotAnalysis: wsjtxClient.ReportLatestSlotAnalysis(); break;
                    case HotkeyAction.WhoHearsMeStartFresh:
                        WhoHearsMeStartFresh();
                        ShowMsg(Wording.Get("Msg.HeardStartFresh"), false);
                        break;
                    // The main window says these two in its status line, which is not read here.
                    case HotkeyAction.PSKReporter:
                        wsjtxClient.TogglePskReporter();
                        ShowMsg(Wording.Get(wsjtxClient.usePskReporter ? "Status.PskReporterOn" : "Status.PskReporterOff"), false);
                        break;
                    case HotkeyAction.Prompts:
                        wsjtxClient.TogglePrompts();
                        ShowMsg(Wording.Get(wsjtxClient.cmdPrompts ? "Status.CommandPromptsOn" : "Status.CommandPromptsOff"), false);
                        break;
                    case HotkeyAction.UpdateCheck: verLabel2_Click(null, null); break;
                }
            }
            finally { _activeHotkeyOrigin = prev; }
        }

        private void OpenAddManualQso()
        {
            // A Logbook dialog already open is finished first (ModalElsewhere).
            if (ModalElsewhere.BringOpenDialogForward(this, _logbookWindow)) return;
            OpenLogbookWindow();
            _logbookWindow?.OpenAddQsoDialog();
        }

        private bool ProcessCmdKeyCore(ref Message msg, Keys keyData)
        {
            if (!formLoaded) return false;

            // The radio can be looked at, and its problem read, whether or not it is answering.
            if (keyData == hotkeyConfig[HotkeyAction.OpenRadioWindow] && hotkeyConfig[HotkeyAction.OpenRadioWindow] != Keys.None)
            {
                OpenRadioWindow();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.Help])
            {
                modeHelpLabel_Click(null, null);
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.Options])
            {
                optionsButton_Click(null, null);
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.UpdateCheck])
            {
                verLabel2_Click(null, null);
                return true;
            }

            // Logbook is a self-contained window/database with no WSJT-X dependency, so its
            // hotkey must not sit behind the WsjtxConnecting() gate below -- otherwise it's
            // silently ignored (no error, no announcement) whenever WSJT-X hasn't launched yet.
            if (keyData == hotkeyConfig[HotkeyAction.OpenLogbook] && hotkeyConfig[HotkeyAction.OpenLogbook] != Keys.None)
            {
                OpenLogbookWindow();
                return true;
            }

            // Same reasoning as OpenLogbook above -- manual QSO entry is for logging QSOs
            // made independent of WSJT-X too (e.g. SSB on a separate rig), so it must not
            // require WSJT-X to be connected.
            if (keyData == hotkeyConfig[HotkeyAction.AddManualQso] && hotkeyConfig[HotkeyAction.AddManualQso] != Keys.None)
            {
                OpenAddManualQso();
                return true;
            }

            // Same reasoning as OpenLogbook above -- POTA/SOTA spots come from EngineHost's
            // own background cache, independent of WSJT-X's connection state.
            if (keyData == hotkeyConfig[HotkeyAction.OpenOtaSpots] && hotkeyConfig[HotkeyAction.OpenOtaSpots] != Keys.None)
            {
                OpenOtaSpotsWindow();
                return true;
            }

            // Nexus contesting foundation, phase 6. Self-contained session window, same
            // independent-of-WSJT-X-connection reasoning as OpenLogbook/OpenOtaSpots above.
            if (keyData == hotkeyConfig[HotkeyAction.OpenContesting] && hotkeyConfig[HotkeyAction.OpenContesting] != Keys.None)
            {
                OpenContestingWindow();
                return true;
            }

            // 2.0.58: Open Notification History (default Ctrl+Shift+H). Self-contained session
            // window, no WSJT-X/engine dependency -- like OpenLogbook above, it must not sit
            // behind the connecting gate.
            if (keyData == hotkeyConfig[HotkeyAction.NotificationHistory] && hotkeyConfig[HotkeyAction.NotificationHistory] != Keys.None)
            {
                OpenNotificationHistoryWindow();
                return true;
            }

            // 2.0.58: Report the latest transmit-slot analysis (default Ctrl+Z). Ctrl+Z is
            // normal Undo inside an editable text control, so when one has focus this key is
            // deliberately NOT consumed here -- it falls through to WinForms' own Undo handling.
            if (keyData == hotkeyConfig[HotkeyAction.ReportSlotAnalysis]
                && hotkeyConfig[HotkeyAction.ReportSlotAnalysis] != Keys.None
                && !IsEditableTextControlFocused(msg.HWnd))
            {
                wsjtxClient.ReportLatestSlotAnalysis();
                return true;
            }

            if (!wsjtxClient.WsjtxConnecting()) return false;


            if (keyData == hotkeyConfig[HotkeyAction.ToggleMode])
            {
                return wsjtxClient.ToggleOperatingMode();
            }

            if (keyData == hotkeyConfig[HotkeyAction.ProtocolMenu] && hotkeyConfig[HotkeyAction.ProtocolMenu] != Keys.None)
            {
                ProtocolMenu.Show(this, wsjtxClient);
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.BandUp])
            {
                return wsjtxClient.BandUp();
            }

            if (keyData == hotkeyConfig[HotkeyAction.BandDown])
            {
                return wsjtxClient.BandDown();
            }

            // Options > Frequencies: each frequency row can carry its own direct-jump hotkey
            // (replaces the old fixed HotkeyAction.Band160m..Band6m, one per band only, removed
            // entirely). Data-driven, not enum-based, so this scans instead of a fixed if-chain.
            // SelectFrequencyHotkey (not the raw SelectFrequency call this used to be), so a
            // hotkey never silently switches the operator's mode -- see its own comment
            // (WsjtxClient.BandAudio.cs) for the live-reproduced bug this fixes.
            for (int bi = 0; bi < Frequencies.Bands.Length; bi++)
            {
                foreach (var entry in Frequencies.Bands[bi])
                {
                    if (entry.Hotkey != Keys.None && keyData == entry.Hotkey)
                        return wsjtxClient.SelectFrequencyHotkey(bi, entry);
                }
            }


            if (!wsjtxClient.ConnectedToWsjtx()) return false;


            if (keyData == hotkeyConfig[HotkeyAction.PSKReporter])
            {
                return wsjtxClient.TogglePskReporter();
            }

            if (keyData == hotkeyConfig[HotkeyAction.ToggleHound] && hotkeyConfig[HotkeyAction.ToggleHound] != Keys.None)
            {
                return wsjtxClient.ToggleHound();
            }

            if (keyData == hotkeyConfig[HotkeyAction.Prompts])
            {
                return wsjtxClient.TogglePrompts();
            }

            if (keyData == hotkeyConfig[HotkeyAction.UploadLotw])
            {
                return wsjtxClient.UploadLotw();
            }

            if (keyData == hotkeyConfig[HotkeyAction.EnableTx])
            {
                return wsjtxClient.EnableMode();
            }

            if (keyData == hotkeyConfig[HotkeyAction.DeleteAllCalls])
            {
                // 2026-12-07 (operator): in the Raw Decodes list it empties that list only.
                if (advRawListBox.Focused)
                {
                    wsjtxClient.ClearRawDecodes();
                    ShowMsg(Wording.Get("Msg.RawCleared"), true);
                    return true;
                }
                return wsjtxClient.ClearCallQueue();
            }

            if (keyData == hotkeyConfig[HotkeyAction.HaltTx])
            {
                var focused = this.ActiveControl;
                HaltFromKey();
                BeginInvoke((Action)(() => RestoreFocus(focused)));
                return true;
            }

            // Station Watch (2.0.63). Toggle captures whichever station currently has focus/
            // selection; Work Now uses the stored watched target, never current list focus.
            // 2.0.64: a SUCCESSFUL start (was inactive, now active) honours the same "Move focus
            // to status after selecting a call" preference an ordinary call selection does --
            // reusing MoveFocusToStatusIfEnabled, which no-ops when that option is off, so the
            // previous no-focus-change behaviour is preserved for anyone who hasn't enabled it.
            // Stopping the watch, or a no-op (no station selected), never moves focus.
            // sendReadNudge:false -- this is a Ctrl+Shift chorded hotkey; a synthetic "{UP}"
            // here would land as Ctrl+Shift+Up (see MoveFocusToStatusIfEnabled). The watch's
            // own "Watching X" announcement already tells the operator what happened.
            if (keyData == hotkeyConfig[HotkeyAction.ToggleStationWatch] && hotkeyConfig[HotkeyAction.ToggleStationWatch] != Keys.None)
            {
                bool watchWasActive = wsjtxClient.StationWatchActive;
                wsjtxClient.ToggleStationWatch(ResolveFocusedOrSelectedCall());
                if (!watchWasActive && wsjtxClient.StationWatchActive)
                    MoveFocusToStatusIfEnabled(sendReadNudge: false);
                return true;
            }
            if (keyData == hotkeyConfig[HotkeyAction.WorkWatchedStationNow] && hotkeyConfig[HotkeyAction.WorkWatchedStationNow] != Keys.None)
            {
                wsjtxClient.WorkWatchedStationNow();
                return true;
            }
            if (keyData == hotkeyConfig[HotkeyAction.PreparedStationReady] && hotkeyConfig[HotkeyAction.PreparedStationReady] != Keys.None)
            {
                wsjtxClient.PreparedStationReady();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.CallCqMode])
            {
                // modeGroupBox itself is never shown anymore (see WsjtxClient.UpdateModeVisible).
                // The previous "Listen mode selected; CQ not started" branch here (guarded by
                // cqIntentListenButton.Checked) is removed -- found 2026-07-11 to be dead-wrong,
                // not just stale: SyncCqIntentFromMode keeps that checkbox permanently mirroring
                // wsjtxClient.txMode == LISTEN (it's never set any other way once the radio group
                // is hidden), so the guard was really just "if currently in Listen mode, refuse to
                // switch to CQ mode" -- which made Alt+C, whose entire purpose is that exact
                // switch, permanently unable to start CQ from Listen mode.
                if (!wsjtxClient.ConnectedToWsjtx())
                {
                    // 2026-11-17: Alt+C before Jimmy Next was ready used to do nothing, silently --
                    // a tester could not get CQ started. Now it says why, or starts CQ by itself
                    // once the transmit slot check it is waiting for finishes.
                    wsjtxClient.CqRequestedBeforeReady();
                }
                else
                {
                    // The once-per-session "Call CQ options have not been reviewed" question
                    // (2026-08-21) is removed 2026-11-17: answering Yes opened the options and did
                    // NOT start CQ, so CQ seemed not to work. The options are saved, and Call CQ
                    // Options (Alt+B) opens them at any time.
                    if (wsjtxClient.txMode == WsjtxClient.TxModes.LISTEN && wsjtxClient.AnalysisNeeded)
                    {
                        var confDlg = new ConfirmDlg();
                        confDlg.text = "Transmit slot has not been analyzed.\nRun recommended analysis now?";
                        confDlg.Owner = this;
                        confDlg.ShowDialog();
                        if (confDlg.DialogResult == DialogResult.Yes)
                            wsjtxClient.StartSlotAnalysis(true);
                        else
                        {
                            ShowMsg(Wording.Get("Msg.SlotAnalysisSkipped"), true);
                            cqModeButton_Click(null, null);
                        }
                    }
                    else
                        cqModeButton_Click(null, null);
                }
                return true;
            }

            if (hotkeyConfig[HotkeyAction.CallCqOptions] != Keys.None && keyData == hotkeyConfig[HotkeyAction.CallCqOptions])
            {
                OpenCallCqDialog();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.AnalyzeSlot] && hotkeyConfig[HotkeyAction.AnalyzeSlot] != Keys.None)
            {
                wsjtxClient.StartSlotAnalysis(false);
                return true;
            }
            if (keyData == hotkeyConfig[HotkeyAction.LookupStation] && hotkeyConfig[HotkeyAction.LookupStation] != Keys.None)
            {
                LookupFocusedCall();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.ListenMode])
            {
                listenModeButton_Click(null, null);
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.NextCall])
            {
                if (advTx1ListBox.Visible && advTx1ListBox.Focused)
                    wsjtxClient.NextBestPriorityCallFromTx1();
                else if (advTx2ListBox.Visible && advTx2ListBox.Focused)
                    wsjtxClient.NextBestPriorityCallFromTx2();
                else if (advRawListBox.Visible && advRawListBox.Focused)
                    wsjtxClient.NextBestPriorityCallFromRaw();
                else
                    wsjtxClient.NextBestPriorityCall();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.ManualCall])
            {
                OpenManualCallDialog();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.TxPeriod])
            {
                return wsjtxClient.ToggleTxFirst();
            }

            if (keyData == hotkeyConfig[HotkeyAction.AnnounceFreq] && hotkeyConfig[HotkeyAction.AnnounceFreq] != Keys.None)
                return wsjtxClient.AnnounceRxTxFrequencies();
            if (keyData == hotkeyConfig[HotkeyAction.TxFreqUp] && hotkeyConfig[HotkeyAction.TxFreqUp] != Keys.None)
                return wsjtxClient.NudgeTxFrequency(+1);
            if (keyData == hotkeyConfig[HotkeyAction.TxFreqDown] && hotkeyConfig[HotkeyAction.TxFreqDown] != Keys.None)
                return wsjtxClient.NudgeTxFrequency(-1);
            if (keyData == hotkeyConfig[HotkeyAction.RxFreqUp] && hotkeyConfig[HotkeyAction.RxFreqUp] != Keys.None)
                return wsjtxClient.NudgeRxFrequency(+1);
            if (keyData == hotkeyConfig[HotkeyAction.RxFreqDown] && hotkeyConfig[HotkeyAction.RxFreqDown] != Keys.None)
                return wsjtxClient.NudgeRxFrequency(-1);
            if (keyData == hotkeyConfig[HotkeyAction.TxFromRx] && hotkeyConfig[HotkeyAction.TxFromRx] != Keys.None)
                return wsjtxClient.SetTxFromRx();
            if (keyData == hotkeyConfig[HotkeyAction.RxFromTx] && hotkeyConfig[HotkeyAction.RxFromTx] != Keys.None)
                return wsjtxClient.SetRxFromTx();
            if (keyData == hotkeyConfig[HotkeyAction.SetTxFreq] && hotkeyConfig[HotkeyAction.SetTxFreq] != Keys.None)
            {
                OpenSetTxFrequencyDialog();
                return true;
            }
            if (keyData == hotkeyConfig[HotkeyAction.OpenRxTxFreqControls] && hotkeyConfig[HotkeyAction.OpenRxTxFreqControls] != Keys.None)
            {
                OpenRxTxFreqControlsDialog();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.PowerSwr])
            {
                return wsjtxClient.ReportPowerSwr();
            }

            if (keyData == hotkeyConfig[HotkeyAction.ClockStatus] && hotkeyConfig[HotkeyAction.ClockStatus] != Keys.None)
            {
                return wsjtxClient.ReportClockStatus();
            }

            if (keyData == hotkeyConfig[HotkeyAction.SmartStartStatus] && hotkeyConfig[HotkeyAction.SmartStartStatus] != Keys.None)
            {
                return wsjtxClient.ReportSmartStartStatus();
            }

            // Smart Mode stations window (operator, 2026-10-04): with Smart Mode set to one station
            // there is no list to manage, and the key does nothing.
            if (keyData == hotkeyConfig[HotkeyAction.OpenSmartModeWindow] && hotkeyConfig[HotkeyAction.OpenSmartModeWindow] != Keys.None)
            {
                if (smartModeStations > 1) OpenSmartModeWindow();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.StationWatchStatus] && hotkeyConfig[HotkeyAction.StationWatchStatus] != Keys.None)
            {
                return wsjtxClient.ReportStationWatchStatus();
            }

            if (keyData == hotkeyConfig[HotkeyAction.PathToStation] && hotkeyConfig[HotkeyAction.PathToStation] != Keys.None)
            {
                SayPathToSelectedStation();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.BestTimes] && hotkeyConfig[HotkeyAction.BestTimes] != Keys.None)
            {
                SayBestTimesForSelectedStation();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.TransmitOn] && hotkeyConfig[HotkeyAction.TransmitOn] != Keys.None)
            {
                wsjtxClient?.TransmitOnAfterCatLoss();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.WhoHearsMeStartFresh] && hotkeyConfig[HotkeyAction.WhoHearsMeStartFresh] != Keys.None)
            {
                WhoHearsMeStartFresh();
                ShowMessage(Wording.Get("Msg.HeardStartFresh"), false);
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.TuneMode])
            {
                return wsjtxClient.ToggleTuningProcess();
            }

            if (keyData == hotkeyConfig[HotkeyAction.AntennaTuner] && hotkeyConfig[HotkeyAction.AntennaTuner] != Keys.None)
            {
                return wsjtxClient.ToggleAntennaTuner();
            }

            if (keyData == hotkeyConfig[HotkeyAction.SortOrder])
            {
                OpenSortOrderEditor();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.RowOrder])
            {
                OpenRowDisplayOrderEditor();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.ResetWindowSize])
            {
                ResetWindowSize();
                return true;
            }

            if (keyData == hotkeyConfig[HotkeyAction.AudioUp])
            {
                return AudioLevelKey(ref msg, true);
            }

            if (keyData == hotkeyConfig[HotkeyAction.AudioDown])
            {
                return AudioLevelKey(ref msg, false);
            }

            return base.ProcessCmdKey(ref msg, keyData); // Let other keys be processed normally
        }

        // True when the control that currently has focus is an editable (non-read-only) text
        // field -- a TextBox / RichTextBox / MaskedTextBox etc. In that case Ctrl+Z must stay
        // as WinForms' built-in Undo and NOT be swallowed as the "report latest transmit-slot
        // analysis" hotkey. hwnd is ProcessCmdKey's msg.HWnd, i.e. the focused control's handle.
        private static bool IsEditableTextControlFocused(IntPtr hwnd)
        {
            return Control.FromHandle(hwnd) is TextBoxBase tb && !tb.ReadOnly;
        }

        // UdpLoop() (the classic WSJT-X UDP transport's own per-tick pump) was removed
        // 2026-08-18 along with ConnectNativeEngine -- see WsjtxClient.Protocol.cs's own
        // top-of-file banner comment. Direct mode (WsjtxClient.Direct.cs) polls on its own
        // System.Windows.Forms.Timer (_directPollTimer), not this one; mainLoopTimer_Tick
        // itself is left wired (Controller.Designer.cs) in case a future need for a fast
        // (10ms) UI-thread tick arises, but has nothing left to do every tick today.
        private void mainLoopTimer_Tick(object sender, EventArgs e)
        {
        }

        private void statusMsgTimer_Tick(object sender, EventArgs e)
        {
            statusMsgTimer.Stop();
            wsjtxClient.UpdateCallInProg();
        }

        private void initialConnFaultTimer_Tick(object sender, EventArgs e)
        {
            if (IsJimmyForegrounded()) BringToFront();
            wsjtxClient.ConnectionDialog();
        }

        private void debugHighlightTimer_Tick(object sender, EventArgs e)
        {
            debugHighlightTimer.Stop();
            label17.ForeColor = Color.Black;
            label24.ForeColor = Color.Black;
            label25.ForeColor = Color.Black;
            label13.ForeColor = Color.Black;
            label10.ForeColor = Color.Black;
            label20.ForeColor = Color.Black;
            label21.ForeColor = Color.Black;
            label8.ForeColor = Color.Black;
            label19.ForeColor = Color.Black;
            label18.ForeColor = Color.Black;
            label12.ForeColor = Color.Black;
            label4.ForeColor = Color.Black;
            label14.ForeColor = Color.Black;
            label15.ForeColor = Color.Black;
            label16.ForeColor = Color.Black;
            label26.ForeColor = Color.Black;
            label27.ForeColor = Color.Black;
            label1.ForeColor = Color.Black;
            label2.ForeColor = Color.Black;
            label28.ForeColor = Color.Black;
            label11.ForeColor = Color.Black;
        }

        private void timeoutNumUpDown_ValueChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            if (timeoutNumUpDown.Value < minSkipCount)
            {
                timeoutNumUpDown.Value = minSkipCount;
            }

            if (timeoutNumUpDown.Value > maxSkipCount)
            {
                timeoutNumUpDown.Value = maxSkipCount;
            }
            UpdateTxLabel();

            wsjtxClient.TxRepeatChanged();
            optionsDlg?.UpdateView();
        }

        private void UpdateTxLabel()
        {
            if (timeoutNumUpDown.Value == 1)
            {
                repeatLabel.Text = "Tx per msg";
            }
            else
            {
                repeatLabel.Text = "repeated Tx";
            }
        }

        private void replyDirCqCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            if (replyDirCqCheckBox.Checked) ignoreNonDxCheckBox.Checked = false;

            CheckManualSelection();

            alertTextBox.Enabled = replyDirCqCheckBox.Checked;
            if (replyDirCqCheckBox.Checked && alertTextBox.Text == separateBySpaces)
            {
                alertTextBox.Clear();
                alertTextBox.ForeColor = System.Drawing.Color.Black;
            }
            if (!replyDirCqCheckBox.Checked && alertTextBox.Text == "") alertTextBox.Text = separateBySpaces;

            optionsDlg?.UpdateView();
        }

        private void loggedCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (formLoaded && loggedCheckBox.Checked) wsjtxClient.Sounds.PlaySoundEvent(true, soundFile_Logged);
        }

        private void mycallCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (formLoaded && mycallCheckBox.Checked) wsjtxClient.Sounds.PlaySoundEvent(true, soundFile_CallingMe);
        }

        private void verLabel_DoubleClick(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.debug = !wsjtxClient.debug;
            UpdateDebug();
            if (formLoaded) wsjtxClient.DebugChanged();
        }

        private bool _inResize;
        private void Controller_Resize(object sender, EventArgs e)
        {
            if (!formLoaded || _inResize) return;
            _inResize = true;
            try { ApplyAdvancedLayout(); } finally { _inResize = false; }
        }

        private void ResetWindowSize()
        {
            this.WindowState = FormWindowState.Normal;
            this.Location = new Point(0, 0);
            this.Size = this.MinimumSize;   // natural size for the currently visible lists
            ApplyAdvancedLayout();

            // 2026-09-11 (notification-joining fix): routed through CoordinatedSpeak, the one
            // shared nudge primitive, instead of its own raw write+nudge -- see ShowMsg's own
            // comment for why. The operator-requested focus move stays exactly as before.
            if (!statusText.Focused) statusText.Focus();
            BeginInvoke((Action)(() => CoordinatedSpeak("Window size and position reset to default.")));
        }

        // Bottom Y of the last fixed control in the main button/label stack (verLabel/
        // verLabel2, below logbookButton/otaSpotsButton). Single source of truth for where
        // the advanced-list block and Simple-mode's minimum height may start -- previously
        // this was two separately-hardcoded "376" literals (one here, one in
        // ApplyAdvancedLayout) that happened to agree with each other and with verLabel's
        // designer position, but nothing enforced that agreement; a future change to the
        // button stack could silently reintroduce the overlap this replaces.
        private int ButtonBlockBottom() => Math.Max(verLabel.Bottom, verLabel2.Bottom);

        // First Y the advanced-list block (TX1/TX2/Raw/Spot Watch labels) may use.
        // Below the Tx period row too while that row is showing: it sits under the version line,
        // where the first advanced list used to start, so the two were on top of each other.
        private int AdvancedListStartY() =>
            Math.Max(ButtonBlockBottom(), periodComboBox != null && periodComboBox.Parent == this && PeriodRowShown ? Math.Max(periodComboBox.Bottom, periodLabel.Bottom) : 0) + AppLook.Px(6);
        // Its own setting, not Control.Visible (which is false for everything until the window is shown).
        private bool PeriodRowShown => Visible ? periodComboBox.Visible : _periodRowShown;
        private bool _periodRowShown;
        internal void PeriodRowNowShown() { if (_periodRowShown) return; _periodRowShown = true; if (formLoaded && !_inResize) ApplyAdvancedLayout(); }

        // Vertical gap between one advanced list's bottom and the next section's heading.
        // Was two separately-hardcoded "6"s (one here, one in ApplyAdvancedLayout) -- visual
        // review with TX1/TX2/Raw/Spot Watch all enabled found 6px too subtle to read as
        // separate sections at a glance. Single shared constant this time so the two call
        // sites can't drift the way the old startY literals did.
        // (All of this layout's numbers are pixels at 100 percent text; AppLook.Px brings each to
        // the text size in force, as AppLook does for the designed controls around them.)
        private static int AdvancedListGroupGap => AppLook.Px(11);

        // Natural (unstretched) bottom Y of the advanced lists block for however many of
        // TX1/TX2/Raw are shown, always derived from the fixed base sizes below -- never
        // from the lists' current (possibly window-stretched) positions/sizes. Sharing this
        // between ApplyAdvancedLayout and UpdateDebug keeps the per-configuration minimum
        // window height stable instead of ratcheting up every time the window grows.
        private int NaturalAdvancedListsBottom(bool showTx1, bool showTx2, bool showRaw, out int baseListH, out int baseRawH)
        {
            int startY = AdvancedListStartY();
            int labelH   = AppLook.Px(14);    // approx height of bold 8.25pt label
            int labelGap = AppLook.Px(2);     // gap between label bottom and list top
            int groupGap = AdvancedListGroupGap;

            int count = (showTx1 ? 1 : 0) + (showTx2 ? 1 : 0) + (showRaw ? 1 : 0);
            switch (count)
            {
                case 1:  baseListH = 200; baseRawH = 200; break;
                case 2:  baseListH = 120; baseRawH = 120; break;
                default: baseListH = 77;  baseRawH = 92;  break;   // 3 lists: original proportions
            }
            baseListH = AppLook.Px(baseListH);
            baseRawH  = AppLook.Px(baseRawH);

            int bottom = startY;
            if (showTx1) bottom += labelH + labelGap + baseListH + groupGap;
            if (showTx2) bottom += labelH + labelGap + baseListH + groupGap;
            if (showRaw) bottom += labelH + labelGap + baseRawH + groupGap;
            return bottom;
        }

        private void UpdateDebug()
        {
            SuspendLayout();
            FormBorderStyle = FormBorderStyle.Sizable;
            label1.Visible = wsjtxClient.debug;
            label2.Visible = wsjtxClient.debug;
            label4.Visible = wsjtxClient.debug;
            label5.Visible = wsjtxClient.debug;
            label6.Visible = wsjtxClient.debug;
            label7.Visible = wsjtxClient.debug;
            label8.Visible = wsjtxClient.debug;
            label9.Visible = wsjtxClient.debug;
            label10.Visible = wsjtxClient.debug;
            label11.Visible = wsjtxClient.debug;
            label12.Visible = wsjtxClient.debug;
            label13.Visible = wsjtxClient.debug;
            label14.Visible = wsjtxClient.debug;
            label15.Visible = wsjtxClient.debug;
            label16.Visible = wsjtxClient.debug;
            label17.Visible = wsjtxClient.debug;
            label18.Visible = wsjtxClient.debug;
            label19.Visible = wsjtxClient.debug;
            label20.Visible = wsjtxClient.debug;
            label21.Visible = wsjtxClient.debug;
            label22.Visible = wsjtxClient.debug;
            label23.Visible = wsjtxClient.debug;
            label24.Visible = wsjtxClient.debug;
            label25.Visible = wsjtxClient.debug;
            label26.Visible = wsjtxClient.debug;
            label27.Visible = wsjtxClient.debug;
            label28.Visible = wsjtxClient.debug;
            label29.Visible = wsjtxClient.debug;
            label30.Visible = wsjtxClient.debug;
            label31.Visible = wsjtxClient.debug;
            label32.Visible = wsjtxClient.debug;
            label33.Visible = wsjtxClient.debug;
            label34.Visible = wsjtxClient.debug;
            if (wsjtxClient.debug)
            {
#if DEBUG
                AllocConsole();
                ShowWindow(GetConsoleWindow(), 5);
#endif
                WindowState = FormWindowState.Maximized;
                wsjtxClient.UpdateDebug();
            }
            else
            {
                bool anyAdvList = advancedCallLayout && (advShowTx1 || advShowTx2 || advShowRaw);
                int naturalHeight;
                if (anyAdvList)
                {
                    int bottom = NaturalAdvancedListsBottom(advShowTx1, advShowTx2, advShowRaw, out _, out _);
                    naturalHeight = bottom + AppLook.Px(45);
                    if (advancedCallLayout && showSpotWatch) naturalHeight += AppLook.Px(14 + 2 + 92);
                }
                else
                {
                    // Was based on sortOrderButton alone, which never accounted for
                    // logbookButton/otaSpotsButton/verLabel/verLabel2 below it -- Simple
                    // mode's minimum height could be smaller than the button stack it must
                    // contain. ButtonBlockBottom() is the real bottom of that stack.
                    naturalHeight = ButtonBlockBottom() + AppLook.Px(45);
                }
                // Spot Watch now requires Advanced Call Layout to be enabled, so its own height
                // requirement only applies when both flags are on.
                // (Spot Watch's own height is in naturalHeight above, from its fixed size -- not from
                // where the list happens to be now, which ApplyAdvancedLayout may have squeezed.)
                // 390 is the original Designer minimum height (today's default/safe floor);
                // never let the per-configuration natural height shrink below it.
                // Never taller than the screen it is on (larger text with every list showing):
                // ApplyAdvancedLayout then gives each list less height instead.
                int screenH = Screen.FromControl(this).WorkingArea.Height;
                MinimumSize = new Size(AppLook.Px(420), Math.Min(screenH, Math.Max(AppLook.Px(390), naturalHeight)));
#if DEBUG
                ShowWindow(GetConsoleWindow(), 0);
#endif
            }
            ResumeLayout();
        }

        private void skipGridCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            skipGridCheckBox.Text = "Skip grid (pending)";
            skipGridCheckBox.ForeColor = Color.DarkGreen;
            wsjtxClient.WsjtxSettingChanged();
        }

        private void useRR73CheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            useRR73CheckBox.Text = "Use RR73 (pending)";
            useRR73CheckBox.ForeColor = Color.DarkGreen;
            wsjtxClient.WsjtxSettingChanged();
        }

        public void WsjtxSettingConfirmed()
        {
            skipGridCheckBox.Text = "Skip grid msg";
            skipGridCheckBox.ForeColor = Color.Black;
            useRR73CheckBox.Text = "Use RR73 msg";
            useRR73CheckBox.ForeColor = Color.Black;
        }

        // Ongoing safety-net repairs, every startup: a missing DXCC entity (and blank country /
        // continent) from Club Log's offline data -- which is why it runs after RuleLibrary.ClubLog
        // is set -- and a blank state the callsign gives (offline only: FCC ULS / cached QRZ data
        // via lookupManager.Build, then grid.dat; never a live query). Each finds nothing once the
        // gaps are filled. On a background task that first waits (bounded) for the engine that
        // keeps the log to answer, so startup never waits on it; Still Need is refreshed
        // afterwards when anything was filled.
        // Where WE are operating now, as ADIF fields for a new contact (2026-10-04): the active
        // profile's state and county, our DXCC from our own callsign, and the TQSL station location
        // in force with a fingerprint of what it says -- so the contact is later signed with that
        // location, and a location deleted or changed meanwhile is caught before signing. When the
        // profile and that TQSL location disagree, the contact carries a review note.
        internal List<(string Tag, string Value)> OurLocationNow()
        {
            var f = new List<(string, string)>();
            string myCall = (wsjtxClient?.myCall ?? "").Trim().ToUpperInvariant();
            // MY_STATE / MY_CNTY by Nexus's own rule (2026-12-17, #651): in the US and Canada only
            // a state or province code, the county only behind it; elsewhere the county as Nexus writes it. Nothing
            // when the engine cannot answer -- it keeps the log, so no contact is written then.
            string state = "";
            if (new ExternalDataClient().OwnLocation(myCall, StationSettings.NormalizeQthState(Station?.QthState),
                    (Station?.County ?? "").Trim(), out string myState, out string myCnty, out string locErr))
            {
                state = myState ?? "";
                if (state.Length > 0) f.Add(("MY_STATE", state));
                if (!string.IsNullOrEmpty(myCnty)) f.Add(("MY_CNTY", myCnty));
            }
            else
                wsjtxClient?.DebugOutput($"{DateTime.UtcNow:HH:mm:ss} our state and county not set: {locErr}");
            int dxcc = 0; string country = "", cont = "";
            if (myCall.Length > 0) AdifImporter.FillEntityGaps(myCall, ref dxcc, ref country, ref cont);
            if (dxcc > 0) f.Add(("MY_DXCC", dxcc.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (country.Length > 0) f.Add(("MY_COUNTRY", country));

            string locName = (tqslStationLocation ?? "").Trim();
            f.Add(("APP_JIMMY_TQSL_LOCATION", locName.Length > 0 ? locName : TqslNoLocation));
            if (locName.Length > 0)
            {
                var all = TqslStationData.Load(out string err);
                if (all != null && all.TryGetValue(locName, out var loc))
                {
                    f.Add(("APP_JIMMY_TQSL_LOC_FP", loc.Fingerprint));
                    var diffs = new List<string>();
                    if (loc.Call.Length > 0 && myCall.Length > 0 && !string.Equals(loc.Call, myCall, StringComparison.OrdinalIgnoreCase))
                        diffs.Add($"callsign {myCall} vs {loc.Call}");
                    string myGrid = (wsjtxClient?.myGrid ?? "").Trim().ToUpperInvariant();
                    int n = Math.Min(myGrid.Length, loc.Grid.Length);
                    if (n >= 4 && !string.Equals(myGrid.Substring(0, n), loc.Grid.Substring(0, n), StringComparison.OrdinalIgnoreCase))
                        diffs.Add($"grid {myGrid} vs {loc.Grid}");
                    if (state.Length > 0 && loc.State.Length > 0 && !string.Equals(state, loc.State, StringComparison.OrdinalIgnoreCase))
                        diffs.Add($"state {state} vs {loc.State}");
                    if (diffs.Count > 0)
                        f.Add(("APP_JIMMY_REVIEW", $"our location differs from TQSL location '{locName}': {string.Join(", ", diffs)}"));
                }
                else
                {
                    f.Add(("APP_JIMMY_TQSL_LOC_FP", TqslLocationMissing));
                    // Said when it happens, once per cause (2026-10-12): the contact is logged all
                    // the same, but TQSL cannot sign with a location it does not have, and the operator
                    // used to learn that only at upload.
                    string cause = all == null ? (err ?? "TQSL's station locations could not be read") : $"TQSL has no station location named '{locName}'";
                    if (_tqslCaptureWarned != cause)
                    {
                        _tqslCaptureWarned = cause;
                        wsjtxClient?.Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "TQSL station location",
                            cause.TrimEnd('.') + ". Contacts are still logged, but LoTW cannot take them until this is fixed. " +
                            "Create the location in TQSL, or choose another in Options, Logbooks and Lookups, LoTW."));
                    }
                    return f;
                }
                _tqslCaptureWarned = null;   // captured again: a later failure is news
            }
            return f;
        }
        private string _tqslCaptureWarned;

        internal const string TqslNoLocation = "(none)";
        internal const string TqslLocationMissing = "(not found)";

        // Rebuilds WsjtxClient's live-tag cache from every Rule Definition currently checked
        // in activeAwardRuleIds -- the ONE engine behind every live award tag now (WAS/DXCC/WAZ
        // included; see Controller's activeAwardRuleIds migration and AwardTagger.DeriveCategory,
        // which retired the old separate hardcoded HRC-database cache). Several awards can be
        // tracked at once; each gets its own entry in wsjtxClient.activeAwardTags, carrying both
        // a Needed set (Target=All only) and an Unconfirmed set (any Target type -- see
        // RuleResult.WorkedUnconfirmed). Only evaluates the RuleEngine here, at selection/refresh
        // time; decode-time matching is a plain HashSet lookup per active award. Safe to call any
        // time. Rules that can't be found, fail RuleEngine.SupportsLiveTag(def), or whose
        // universe/limitTo failed to resolve are simply left out.
        //
        // Only scoped to the current band when the award definition itself restricts to specific
        // bands ([Match] Bands=). Most shipped awards (Colonies13, DXCC, WAS, WAZ, ...) don't set
        // Bands=, since they all count a
        // station worked on any band -- for those, evaluating against the current band only was a
        // bug: work a station on 20m, switch to 15m, and it would wrongly show as still needed
        // again. Matches the Still Need tab's own "All Bands" default for the same reason.
        // A handful of awards DO set Bands= to a single fixed band (e.g. the WAS_*M per-band
        // awards), so BandAppliesToLiveTag() gates the whole thing on the current band actually
        // being one of the award's own bands -- otherwise the current band would get silently
        // substituted for the award's band, tagging decodes on the wrong band as "needed" for it.
        // Set when "Logbook loading" was announced, so "Logbook ready" is said once, only then.
        private bool _announcedLogbookLoading;

        // The call lookup the Add QSO dialog fills state, country, grid and name from (the chat
        // window's Log contact uses the same one as the Logbook window).
        internal LookupRecord LookupForLog(string call) => lookupManager?.Build(call);

        public void RefreshStillNeedCache()
        {
            if (wsjtxClient == null) return;

            // Logbook migration: while the Nexus logbook is loading there is no real log to judge
            // "still needed" against -- no tags, no award alerts, until it is ready (LogBecameReady
            // calls this again).
            if (!NexusLogbook.LogReady)
            {
                wsjtxClient.activeAwardTags = new Dictionary<string, WsjtxClient.ActiveAwardTag>();
                wsjtxClient.RefreshQueuedAwardTags();
                return;
            }

            // The one refresh: whatever a spot list worked out for other bands is stale too.
            _awardTagsByBand.Clear();
            _allBandAwardTags.Clear();
            wsjtxClient.activeAwardTags = AwardTagsForBand(wsjtxClient.CurrentBandStr);
            wsjtxClient.RefreshQueuedAwardTags();
        }

        // The checked awards as they stand for one band (2026-10-12) -- the radio's own band for
        // the station lists (RefreshStillNeedCache), a spot's band for the spot lists, by the
        // SAME rules: an award with no band restriction counts every band and is evaluated once
        // for all of them; a band-restricted award is evaluated for that band, and is absent on
        // a band that is not one of its own. Each evaluation is done once and kept until the
        // next RefreshStillNeedCache (a contact logged, a download merged, an award checked or
        // changed), so a list of hundreds of spots costs set look-ups, not log evaluations.
        private readonly Dictionary<string, Dictionary<string, WsjtxClient.ActiveAwardTag>> _awardTagsByBand =
            new Dictionary<string, Dictionary<string, WsjtxClient.ActiveAwardTag>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, WsjtxClient.ActiveAwardTag> _allBandAwardTags = new Dictionary<string, WsjtxClient.ActiveAwardTag>();

        public Dictionary<string, WsjtxClient.ActiveAwardTag> AwardTagsForBand(string band)
        {
            var tags = new Dictionary<string, WsjtxClient.ActiveAwardTag>();
            if (!NexusLogbook.LogReady) return tags;   // no log to judge against yet: no labels, never "not needed"
            string key = band ?? "";
            if (_awardTagsByBand.TryGetValue(key, out var kept)) return kept;
            foreach (string ruleId in activeAwardRuleIds)
            {
                var def = RuleLibrary.Definitions.FirstOrDefault(d => d.Enabled && d.Id == ruleId);
                if (!RuleEngine.SupportsLiveTag(def)) continue;
                if (!BandAppliesToLiveTag(def.Bands, band)) continue;

                try
                {
                    bool allBands = def.Bands.Count == 0;
                    if (allBands && _allBandAwardTags.TryGetValue(ruleId, out var same)) { tags[ruleId] = same; continue; }
                    var result = RuleEngine.EvaluateBand(def, allBands ? null : band);
                    if (result.EvaluationError != null) continue;   // e.g. universe unresolvable

                    // StillNeeded (Target=All only) drives "Needed"; WorkedUnconfirmed (any
                    // Target type -- see its own comment on RuleResult) drives "Unconf". A
                    // Target=Count award like DXCC has no Set, only an UnconfirmedSet, and that
                    // alone is still worth an entry here -- this used to require StillNeeded !=
                    // null, which is exactly why DXCC could never retire the old hardcoded
                    // DXCC_UNCONFIRMED HRC category (see RuleEngineCountTargetStillNeededTests).
                    var tag = new WsjtxClient.ActiveAwardTag
                    {
                        RuleId         = ruleId,
                        RuleName       = def.Name,
                        ShortName      = def.ShortName,
                        StatusName     = def.StatusName,
                        ShowInStatus   = def.ShowInStatus,
                        GroupBy        = def.GroupBy,
                        Set            = result.StillNeeded != null
                            ? new HashSet<string>(result.StillNeeded, StringComparer.OrdinalIgnoreCase)
                            : new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                        UnconfirmedSet = result.WorkedUnconfirmed != null
                            ? new HashSet<string>(result.WorkedUnconfirmed, StringComparer.OrdinalIgnoreCase)
                            : new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                        // WPX has no checklist (any prefix counts): a prefix not yet worked is
                        // needed (2026-11-02). DXCC's new entity is its own category already.
                        WorkedSet      = result.StillNeeded == null && def.GroupBy == RuleGroupBy.Prefix
                            ? new HashSet<string>(result.WorkedItems ?? new List<string>(), StringComparer.OrdinalIgnoreCase)
                            : null,
                    };
                    tags[ruleId] = tag;
                    if (allBands) _allBandAwardTags[ruleId] = tag;
                }
                catch { /* skip this rule, keep the others */ }
            }
            _awardTagsByBand[key] = tags;
            return tags;
        }

        // Row order of the three spot lists (their Row Order buttons, 2026-10-12): which fields a
        // row has and in what order. Saved per profile; an unknown or repeated name is dropped.
        internal List<string> SpotRowOrder(string list)
        {
            var set = list == "dx" ? SpotRows.Dx : list == "heard" ? SpotRows.Heard : SpotRows.Pota;
            return ParseRowOrder(iniFile?.Read(SpotRowOrderKey(list)), set.All) ?? new List<string>(set.Defaults);
        }
        internal void SaveSpotRowOrder(string list, List<string> fields) => iniFile?.Write(SpotRowOrderKey(list), string.Join(",", fields));
        // Path to Selected Station (2026-11-09): Nexus's path model to the selected station on the
        // current band, said in one line. The model takes well under a second; it runs off the UI
        // thread. Nothing is changed -- the radio, the antenna and transmit are left alone.
        internal void SayPathToSelectedStation()
        {
            string call = ResolveFocusedOrSelectedCall();
            if (string.IsNullOrEmpty(call)) { ShowMessage(Wording.Get("Msg.PathNoStation"), false); return; }
            string grid = wsjtxClient?.GridHeardFrom(call);
            if (string.IsNullOrEmpty(grid)) { ShowMessage(Wording.Fill("Msg.PathNoGrid", ("Call", call)), false); return; }
            string band = wsjtxClient?.CurrentBandStr ?? "20m";
            bool full = pathModelFull;
            System.Threading.Tasks.Task.Run(() =>
            {
                var r = new ExternalDataClient().GetPathTo(grid, band, full, out string error);
                string said = error != null || r == null ? "Path not available: " + (error ?? "no answer.")
                    : r.Error != null ? "Path not available: " + r.Error + "."
                    : PathSentence(call, r);
                SafeBeginInvoke(() => ShowMessage(said, false));
            });
        }

        // The model's call in words: the route it favours this hour (or the short path when it
        // makes none), that route's heading, and the band's day on that route.
        internal static string PathSentence(string call, PathToResult r)
        {
            bool longWay = r.Verdict == "long";
            string route;
            switch (r.Verdict)
            {
                case "short":   route = "short path " + (r.Confidence ?? "likely"); break;
                case "long":    route = "long path " + (r.Confidence ?? "likely"); break;
                case "either":  route = "either path"; break;
                case "unknown": route = "both paths closed now"; break;
                default:        route = "short path"; break;
            }
            string work = longWay ? r.LongWorkability : r.Workability;
            string window = WindowWords(longWay ? r.LongWindow : r.Window);
            string day = string.IsNullOrEmpty(window) ? $"{work ?? "No"} opening today" : $"{work}, best {window}";
            if (string.IsNullOrEmpty(work)) day = "No outlook for this band";
            string heading = ((int)Math.Round(longWay ? r.LongBearingDeg : r.ShortBearingDeg)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string said = Wording.Fill("Msg.Path", ("Call", call), ("Band", SpaceWeatherAlerts.BandWords(r.Band)),
                ("Route", route), ("Heading", heading), ("Day", day));
            if (!r.MeasuredSpaceWeather) said += " Space weather not yet read.";
            return said;
        }

        // "Transmit on" button (Nexus 1.24, 2026-11-12): the same as the Transmit On hotkey, for a
        // mouse user. Shown only while Nexus holds transmit off after a CAT loss, in the Options
        // button's row (left half; Options keeps the right), just before Options in the Tab order.
        // Showing it never moves focus.
        private Button _transmitOnButton;
        private Rectangle? _optionsButtonBoundsBeforeTransmitOn;

        internal void UpdateTransmitOnButton(bool show)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { SafeBeginInvoke(() => UpdateTransmitOnButton(show)); return; }
            if (show == (_transmitOnButton?.Visible ?? false)) return;
            if (_transmitOnButton == null)
            {
                _transmitOnButton = new Button
                {
                    Text = "Transmit on",
                    AccessibleName = "Transmit on",
                    AccessibleDescription = "Turn transmit back on after the radio stopped answering CAT",
                    Font = optionsButton.Font,
                    UseVisualStyleBackColor = true,
                    TabStop = true,
                    TabIndex = 103,
                    Visible = false,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left,
                };
                _transmitOnButton.Click += (s, e) => wsjtxClient?.TransmitOnAfterCatLoss();
                Controls.Add(_transmitOnButton);
            }
            if (show)
            {
                var b = optionsButton.Bounds;
                _optionsButtonBoundsBeforeTransmitOn = b;
                int half = b.Width / 2;
                _transmitOnButton.Bounds = new Rectangle(b.Left, b.Top, half - 4, b.Height);
                optionsButton.Bounds = new Rectangle(b.Left + half, b.Top, b.Width - half, b.Height);
                _transmitOnButton.Visible = true;
            }
            else
            {
                _transmitOnButton.Visible = false;
                if (_optionsButtonBoundsBeforeTransmitOn.HasValue)
                {
                    var b = _optionsButtonBoundsBeforeTransmitOn.Value;
                    // Keep any width change made while it showed (the window resized): Options is
                    // anchored left and right, so its right edge has followed the window.
                    optionsButton.Bounds = new Rectangle(b.Left, b.Top, optionsButton.Right - b.Left, b.Height);
                    _optionsButtonBoundsBeforeTransmitOn = null;
                }
            }
        }

        // Best Times to Work Selected Station (Nexus 1.24, 2026-11-12): Nexus's own answer for the
        // selected station, in the current mode -- now, the next two windows, and storm days this
        // week. Same station and grid rules as Path to; off the UI thread; changes nothing.
        internal void SayBestTimesForSelectedStation()
        {
            string call = ResolveFocusedOrSelectedCall();
            if (string.IsNullOrEmpty(call)) { ShowMessage(Wording.Get("Msg.PathNoStation"), false); return; }
            string grid = wsjtxClient?.GridHeardFrom(call);
            if (string.IsNullOrEmpty(grid)) { ShowMessage(Wording.Fill("Msg.PathNoGrid", ("Call", call)), false); return; }
            // FT2 asks for FT4's figures: Nexus's best times knows only FT8, FT4, CW and SSB.
            string mode = wsjtxClient?.CurrentMode == "FT4" || wsjtxClient?.CurrentMode == "FT2" ? "FT4" : "FT8";
            bool full = pathModelFull;
            System.Threading.Tasks.Task.Run(() =>
            {
                var r = new ExternalDataClient().GetBestTimes(grid, mode, full, out string error);
                string said = error != null || r == null ? "Best times not available: " + (error ?? "no answer.")
                    : r.Error != null ? "Best times not available: " + r.Error + "."
                    : BestTimesSentence(call, r, DateTime.UtcNow, DisplayTime.Zone);
                SafeBeginInvoke(() => ShowMessage(said, false));
            });
        }

        // Nexus's Best times answer in a few short sentences: now (band, word, until when), the next
        // two windows that have not started, and the forecast storm days. Never a percentage; times
        // in the display zone (UTC unless "my selected time zone" is on), named once.
        internal static string BestTimesSentence(string call, BestTimesResult r, DateTime nowUtc, TimeZoneInfo zone)
        {
            if (r.State == "tooClose") return Wording.Fill("Msg.BestTooClose", ("Call", call));
            var a = r.Answer;
            if (a == null) return "Best times not available: no answer.";
            if (a.NoTxBand) return Wording.Fill("Msg.BestNoBand", ("Call", call), ("Mode", a.Mode ?? "FT8"));
            string zoneName = DisplayTime.Abbreviation(nowUtc, zone);
            string Hhmm(long unix) => TimeZoneInfo.ConvertTimeFromUtc(DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime, zone)
                .ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture);
            string Band(string band, string route) =>
                SpaceWeatherAlerts.BandWords(band) + (route == "long" ? " long path" : "");

            var parts = new List<string>();
            var now = a.Now;
            string until = now == null ? "" : now.AllDay ? ", all day" : now.UntilUnix.HasValue ? $", until {Hhmm(now.UntilUnix.Value)} {zoneName}" : "";
            if (now != null && now.Kind == "try" && now.Band != null)
            {
                string s = Wording.Fill("Msg.BestNow", ("Call", call), ("Band", Band(now.Band, now.Route)), ("Word", now.Word ?? ""), ("Until", until));
                if (now.RunnerUp?.Band != null) s = s.TrimEnd('.') + $", also {SpaceWeatherAlerts.BandWords(now.RunnerUp.Band)}.";
                parts.Add(s);
            }
            else if (now != null && now.Kind == "longShot" && now.Band != null)
                parts.Add(Wording.Fill("Msg.BestLongShot", ("Call", call), ("Band", Band(now.Band, now.Route)), ("Until", until)));
            else
                parts.Add(Wording.Fill("Msg.BestNotNow", ("Call", call)));
            if (now?.PassedOver?.Band != null)
                parts.Add($"{SpaceWeatherAlerts.BandWords(now.PassedOver.Band)} absorbed now.");

            long nowUnix = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
            var next = (a.Windows ?? new List<BestTimesWindow>()).Where(w => w.FromUnix > nowUnix).Take(2)
                .Select(w => $"{Band(w.Band, w.Route)} {Hhmm(w.FromUnix)} to {Hhmm(w.ToUnix)}, {w.Word}"
                             + (w.Greyline ? ", greyline" : "") + (w.LongShot ? ", long shot" : ""))
                .ToList();
            if (next.Count > 0) parts.Add(Wording.Fill("Msg.BestNext", ("Windows", string.Join("; ", next) + " " + zoneName)));

            var flags = a.Week?.Flags ?? new List<BestTimesWeekFlag>();
            if (flags.Count > 0)
            {
                string days = string.Join(", ", flags.Select(f =>
                    TimeZoneInfo.ConvertTimeFromUtc(DateTimeOffset.FromUnixTimeSeconds(f.DayUnix).UtcDateTime, TimeZoneInfo.Utc)
                        .ToString("dddd", System.Globalization.CultureInfo.InvariantCulture)
                    + " Kp " + f.Kp.ToString("0", System.Globalization.CultureInfo.InvariantCulture)));
                parts.Add(Wording.Fill("Msg.BestStorm", ("Days", days)));
            }
            if (!r.MeasuredSpaceWeather) parts.Add("Space weather not yet read.");
            return string.Join(" ", parts);
        }

        // Nexus's window ("1400–1700Z", "~1015Z greyline", "—") as said: "1400 to 1700 UTC".
        internal static string WindowWords(string window)
        {
            window = (window ?? "").Trim();
            if (window.Length == 0 || window == "—" || window == "-") return "";
            return window.Replace("–", " to ").Replace("~", "about ").Replace("Z", " UTC").Replace("  ", " ").Trim();
        }

        // Options > General "Path prediction: full ITU model" (2026-11-09): Nexus's P.533 engine,
        // which models the long path; off = Nexus's quick model, short path only. Saved per profile.
        internal bool pathModelFull
        {
            get => iniFile == null || !iniFile.KeyExists("pathModelFull") || iniFile.Read("pathModelFull") != "False";
            set => iniFile?.Write("pathModelFull", value ? "True" : "False");
        }

        // Options > General "Distance units" (2026-11-12, GitHub #3): auto, miles or km, saved
        // per profile. See DistanceUnits for the automatic rule.
        internal string distanceUnits
        {
            get => DistanceUnits.Setting;
            set
            {
                DistanceUnits.Setting = value;
                iniFile?.Write("distanceUnits", DistanceUnits.Setting);
            }
        }

        // One SPACE_WX read off the UI thread; what is new is published on it. Nothing while no
        // engine runs (test mode included) -- the reply would only say there is no engine.
        private void CheckSpaceWeather()
        {
            if (_spaceWeatherInFlight || TestModeGuard.IsTestMode) return;
            var client = nativeEngineClient;
            if (client == null || !client.Running) return;
            _spaceWeatherInFlight = true;
            System.Threading.Tasks.Task.Run(() =>
            {
                SpaceWxResult result = null;
                try { result = new ExternalDataClient().GetSpaceWx(out _); } catch { }
                SafeBeginInvoke(() =>
                {
                    _spaceWeatherInFlight = false;
                    if (result == null) return;
                    foreach (var ev in _spaceWeatherAlerts.Check(result.SpaceNow, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                        wsjtxClient?.Notify?.Publish(ev);
                });
            });
        }

        // Who Hears Me's Start fresh (2026-11-09): reports of your signal before this time (Unix
        // seconds) are left out -- Nexus's own `since`. This session only; null = the plain time
        // window. Set by the tab's button or its hotkey; the tab follows WhoHearsMeSinceChanged.
        internal long? whoHearsMeSinceUnix;
        internal event Action WhoHearsMeSinceChanged;
        internal void WhoHearsMeStartFresh() => SetWhoHearsMeSince(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        internal void SetWhoHearsMeSince(long? since)
        {
            whoHearsMeSinceUnix = since;
            WhoHearsMeSinceChanged?.Invoke();
        }

        // Who Hears Me's sort (2026-11-09): Nexus's own four orders, saved per profile.
        internal string WhoHearsMeSort
        {
            get => iniFile?.Read("whoHearsMeSort") ?? "";
            set => iniFile?.Write("whoHearsMeSort", value ?? "");
        }

        internal static string SpotRowOrderKey(string list) => list == "dx" ? "dxSpotsRowOrder" : list == "heard" ? "whoHearsMeRowOrder" : "potaSpotsRowOrder";

        public void RefreshLogbookWindowIfOpen()
        {
            if (_logbookWindow != null && !_logbookWindow.IsDisposed)
                _logbookWindow.RefreshCurrentPage();
        }

        public void OpenLogbookWindow()
        {
            if (_logbookWindow != null && !_logbookWindow.IsDisposed)
            {
                // With one of its dialogs open, that dialog is where the Logbook is.
                if (!ModalElsewhere.BringOpenDialogForward(this, _logbookWindow)) _logbookWindow.Activate();
                return;
            }
            try
            {
                _logbookWindow = new LogbookWindow(iniFile,
                    () => qrzLogbookApiKey, () => lotwLogbookUser, () => lotwLogbookPass,
                    () => clubLogUploadEmail, () => clubLogUploadPassword, () => clubLogUploadCallsign,
                    () => eqslUsername, () => eqslPassword,
                    // Background shutdown / quiescence, 2026-08-23 (independent audit finding):
                    // SafeBeginInvoke -- an import running in the child LogbookWindow can finish
                    // after this parent form starts closing.
                    onImportComplete: () => SafeBeginInvoke(() =>
                        { PruneStaleActiveAwardRuleIds(); RefreshStillNeedCache(); }),
                    initialActiveAwardRuleIds: activeAwardRuleIds,
                    onActiveAwardRuleIdsChanged: (ruleId, isTracked) =>
                    {
                        if (isTracked) activeAwardRuleIds.Add(ruleId);
                        else activeAwardRuleIds.Remove(ruleId);
                        iniFile?.Write("activeAwardRuleIds", FormatActiveAwardRuleIds(activeAwardRuleIds));
                        RefreshStillNeedCache();
                    },
                    resolveUsState: call => lookupManager?.Build(call)?.State,
                    isWsjtxConnected: () => wsjtxClient != null && wsjtxClient.ConnectedToWsjtx(),
                    currentBand: () => wsjtxClient?.CurrentBandStr,
                    currentMode: () => wsjtxClient?.CurrentMode,
                    lookupCallsign: call => lookupManager?.Build(call),
                    onQsoLogged: () => wsjtxClient?.Sounds?.PlaySoundEvent(soundEnabled_Logged, soundFile_Logged),
                    // Duplicates Nexus refused show in Logbook Center's Status field (D2) -- only
                    // while Nexus owns the logbook.
                    nexusOutbox: NexusLogbook.Active ? NexusLogbook.Outbox : null);
                // Deliberately no Owner assignment -- an owned window is always kept in front
                // of its owner at the Win32 level, which made it impossible to Alt+Tab back to
                // Jimmy's main window while the Logbook was open (found 2026-07-11: previously
                // added as a belt-and-suspenders way to ensure this closes with Jimmy, but
                // Controller_FormClosing already does that explicitly via _logbookWindow?.Close()
                // below, so Owner was redundant for that and only cost the Alt+Tab behavior).
                _logbookWindow.UploadToLotw = ids => wsjtxClient?.UploadLotwContacts(ids);
                _logbookWindow.FormClosed += (s, e) => _logbookWindow = null;
                _logbookWindow.Show();
            }
            catch (Exception ex)
            {
                _logbookWindow = null;
                MessageBox.Show(
                    ex.GetType().Name + ": " + ex.Message + "\r\n\r\n" + ex.StackTrace,
                    "Logbook Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        public void OpenOtaSpotsWindow()
        {
            if (_otaSpotsWindow != null && !_otaSpotsWindow.IsDisposed)
            {
                _otaSpotsWindow.Activate();
                return;
            }
            try
            {
                _otaSpotsWindow = new OtaSpotsWindow(lookupManager,
                    () => wsjtxClient?.activeAwardTags, () => wsjtxClient?.CurrentBandStr,
                    new OtaSpotsWindow.Host
                    {
                        AwardTagsForBand = band => AwardTagsForBand(band).Values,
                        IsWanted = call => wsjtxClient != null && !string.IsNullOrEmpty(call) && wsjtxClient.wantedCalls.Contains(call),
                        RowOrder = SpotRowOrder,
                        SaveRowOrder = SaveSpotRowOrder,
                        HeardSince = () => whoHearsMeSinceUnix,
                        SetHeardSince = SetWhoHearsMeSince,
                        HeardSort = () => WhoHearsMeSort,
                        SaveHeardSort = v => WhoHearsMeSort = v,
                        OtaPrograms = () => iniFile != null && iniFile.KeyExists("otaPrograms") ? iniFile.Read("otaPrograms") : null,
                        SaveOtaPrograms = v => iniFile?.Write("otaPrograms", v ?? ""),
                        OtaHiddenModes = () => iniFile != null && iniFile.KeyExists("otaHiddenModes") ? iniFile.Read("otaHiddenModes") : null,
                        SaveOtaHiddenModes = v => iniFile?.Write("otaHiddenModes", v ?? ""),
                        OtaHiddenBands = () => iniFile != null && iniFile.KeyExists("otaHiddenBands") ? iniFile.Read("otaHiddenBands") : null,
                        SaveOtaHiddenBands = v => iniFile?.Write("otaHiddenBands", v ?? ""),
                        PlanSpot = (call, spotMode, freqKhz) => wsjtxClient?.PlanSpot(call, spotMode, freqKhz),
                        PrepareWouldInterrupt = () => wsjtxClient?.PrepareWouldInterrupt(),
                        PrepareMovesRadio = plan => wsjtxClient == null || wsjtxClient.PrepareMovesRadio(plan),
                        PrepareSpot = plan => wsjtxClient == null ? "The radio is not available." : wsjtxClient.PrepareSpot(plan),
                    });
                // Deliberately no Owner assignment -- see the matching comment on
                // _logbookWindow's Show() call above; Controller_FormClosing already closes
                // this explicitly via _otaSpotsWindow?.Close().
                var spotsWindow = _otaSpotsWindow;
                Action sinceChanged = () => SafeBeginInvoke(() => { if (!spotsWindow.IsDisposed) spotsWindow.HeardSinceChanged(); });
                WhoHearsMeSinceChanged += sinceChanged;
                _otaSpotsWindow.FormClosed += (s, e) => { WhoHearsMeSinceChanged -= sinceChanged; _otaSpotsWindow = null; };
                _otaSpotsWindow.Show();
            }
            catch (Exception ex)
            {
                _otaSpotsWindow = null;
                MessageBox.Show(
                    ex.GetType().Name + ": " + ex.Message + "\r\n\r\n" + ex.StackTrace,
                    "POTA / SOTA / DX Spots Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        // Nexus contesting foundation. Opens (or activates/focuses) the standalone Contesting
        // window -- the SAME instance either way, whether called from Options -> Station &
        // Operator's "Open Contesting" button or the configurable Contesting hotkey (live JAWS
        // testing, 2026-09-25, found an earlier "Contesting tab inside Logbook Center" design
        // confusing; see ContestingWindow.cs's own header comment).
        public void OpenContestingWindow()
        {
            if (_contestingWindow != null && !_contestingWindow.IsDisposed)
            {
                _contestingWindow.Activate();
                return;
            }
            try
            {
                _contestingWindow = new ContestingWindow(
                    () => NativeEngine.MyCall, () => NativeEngine.MyGrid,
                    () => Station.OperatorCallsign,
                    () => contestWorkflow, () => Station);
                _contestingWindow.FormClosed += (s, e) => _contestingWindow = null;
                _contestingWindow.Show();
            }
            catch (Exception ex)
            {
                _contestingWindow = null;
                MessageBox.Show(
                    ex.GetType().Name + ": " + ex.Message + "\r\n\r\n" + ex.StackTrace,
                    "Contesting Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        public void OpenNotificationHistoryWindow()
        {
            if (_notificationHistoryWindow != null && !_notificationHistoryWindow.IsDisposed)
            {
                _notificationHistoryWindow.Activate();
                return;
            }
            try
            {
                _notificationHistoryReturnFocus = this.ActiveControl;
                _notificationHistoryWindow = new NotificationHistoryWindow(
                    NotificationHistory,
                    () => notificationHistoryIncludeRoutineStatus,
                    v =>
                    {
                        notificationHistoryIncludeRoutineStatus = v;
                        try { iniFile.Write("notificationHistoryIncludeRoutineStatus", v.ToString()); } catch { }
                    });
                // Deliberately no Owner -- matches _logbookWindow / _otaSpotsWindow; the window
                // is closed explicitly in Controller_FormClosing.
                _notificationHistoryWindow.FormClosed += (s, e) =>
                {
                    _notificationHistoryWindow = null;
                    RestoreFocus(_notificationHistoryReturnFocus);
                    _notificationHistoryReturnFocus = null;
                };
                _notificationHistoryWindow.Show();
            }
            catch (Exception ex)
            {
                _notificationHistoryWindow = null;
                MessageBox.Show(ex.GetType().Name + ": " + ex.Message + "\r\n\r\n" + ex.StackTrace,
                    "Notification History Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        public void optionsButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;
            if (wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
            initialConnFaultTimer.Stop();

            if (optionsDlg != null)
            {
                optionsDlg.BringToFront();
                return;
            }

            guideTimer.Start();
        }

        private void guideTimer_Tick(object sender, EventArgs e)
        {
            guideTimer.Stop();
            optionsDlg = new OptionsDlg(wsjtxClient, this);
            if (_openOptionsInSetupMode) { _openOptionsInSetupMode = false; optionsDlg.EnterSetupMode(); }
            // No Owner -- see the matching comment on _logbookWindow's Show() call; an owned
            // window always stays in front of its owner at the Win32 level, which breaks
            // Alt+Tab back to the main window. Controller_FormClosing already closes this
            // explicitly (optionsDlg?.Close()), so Owner isn't needed for that either.
            optionsDlg.Show();
        }

        public void OptionsDlgClosed()
        {
            bool closedSetup = optionsDlg?.InSetupMode ?? false;
            initialConnFaultTimer.Start();
            TopMost = alwaysOnTop;
            wsjtxClient.suspendComm   = false;
            wsjtxClient.lotwBoostEnabled = lotwBoostEnabled;
            wsjtxClient.Sounds.RefreshResourceFileCache();
            optionsDlg = null;
            if (closedSetup) _setupPending = false;
            if (closedSetup && !SetupComplete) ShowMsg(SetupMessage(), true);
            lookupManager?.Initialize(
                useLookupData,
                qrzEnabled, qrzUsername, qrzPassword, qrzCacheDays,
                lotwEnabled, LookupManager.LotwUsersDays,
                ClubLogAppKey.Resolve(), LookupManager.ClubLogDays,
                fccUlsEnabled,
                qrzLookupPolicy, qrzMinIntervalSeconds,
                callsignLookupProvider,
                hamQthEnabled, hamQthUsername, hamQthPassword, hamQthCacheDays);
            lookupManager?.StartBackgroundRefreshIfNeeded();
            wsjtxClient.SortCallsPublic();  // re-rank if LoTW boost changed
        }

        // Whichever list currently has keyboard focus wins, so the caller always matches what's
        // actually selected -- works the same in every list (normal, TX1, TX2, Raw, Logged).
        // Extracted from LookupFocusedCall (2.0.63) so Toggle Station Watch can share the exact
        // same "current normal list, TX1, TX2, and Raw where current Jimmy semantics allow
        // selection" resolution instead of duplicating it.
        private string ResolveFocusedOrSelectedCall()
        {
            string call = null;

            if (callListBox.Visible && callListBox.Focused)
            {
                int idx = callListBox.SelectedIndex;
                if (idx >= 0)
                    call = wsjtxClient.GetCallAtIndex(wsjtxClient.MapNormalListIndex(idx));
            }
            else if (advTx1ListBox.Visible && advTx1ListBox.Focused)
            {
                int idx = advTx1ListBox.SelectedIndex;
                if (idx >= 0) call = wsjtxClient.GetCallAtTx1Index(idx);
            }
            else if (advTx2ListBox.Visible && advTx2ListBox.Focused)
            {
                int idx = advTx2ListBox.SelectedIndex;
                if (idx >= 0) call = wsjtxClient.GetCallAtTx2Index(idx);
            }
            else if (advRawListBox.Visible && advRawListBox.Focused)
            {
                int idx = advRawListBox.SelectedIndex;
                if (idx >= 0) call = wsjtxClient.GetCallAtRawIndex(idx);
            }
            else if (logListBox.Visible && logListBox.Focused)
            {
                int idx = logListBox.SelectedIndex;
                if (idx >= 0 && idx < _loggedKeys.Count) call = _loggedKeys[idx];
            }
            else if (callListBox.Visible)
            {
                // Nothing focused (e.g. hotkey pressed from main status) -- fall back to
                // the normal-layout "Stations calling" selection, as before.
                int idx = callListBox.SelectedIndex;
                if (idx >= 0)
                    call = wsjtxClient.GetCallAtIndex(wsjtxClient.MapNormalListIndex(idx));
            }
            else
            {
                // Advanced layout, nothing focused: try TX1 then TX2 selected index.
                int idx = advTx1ListBox.SelectedIndex;
                if (idx >= 0) call = wsjtxClient.GetCallAtTx1Index(idx);
                if (call == null)
                {
                    idx = advTx2ListBox.SelectedIndex;
                    if (idx >= 0) call = wsjtxClient.GetCallAtTx2Index(idx);
                }
            }
            return call;
        }

        public void LookupFocusedCall() => LookupCall(ResolveFocusedOrSelectedCall(), this);

        // Look up one call, the dialog owned by the window it was asked from (the main window, or
        // a chat or WSPR window's list -- Jim, 2026-12-24).
        internal void LookupCall(string call, IWin32Window owner)
        {
            if (string.IsNullOrEmpty(call)) return;
            using (var dlg = new LookupInfoDlg(call, lookupManager))
            {
                dlg.ShowDialog(owner);
                if (dlg.PrimaryLookupOccurred)
                    wsjtxClient?.DebugChanged();
            }
        }
        // The support report form: one per main window, not owned (so it never sits in front
        // of the main window), kept until the operator closes it or sends the report. Opening it
        // again brings the same form, with what was typed, to the front.
        private SupportReportDlg _supportReportWindow;
        internal SupportReportDlg SupportReportWindowForTest => _supportReportWindow;
        internal void OpenSupportReport()
        {
            if (_supportReportWindow != null && !_supportReportWindow.IsDisposed)
            {
                if (_supportReportWindow.WindowState == FormWindowState.Minimized) _supportReportWindow.WindowState = FormWindowState.Normal;
                _supportReportWindow.Activate();
                return;
            }
            string prefill = null;
            try { prefill = wsjtxClient?.myCall; } catch { }
            var window = new SupportReportDlg(this, prefill);
            window.FormClosed += (s, e) => { if (_supportReportWindow == window) _supportReportWindow = null; };
            _supportReportWindow = window;
            window.Show();
        }

        public void HelpClosed()
        {
            initialConnFaultTimer.Start();
            helpDlg = null;
            RestoreFocus(_helpReturnFocus);
            _helpReturnFocus = null;
        }

        public void ShowMsg(string text, bool sound)
        {
            // A message whose wording is set silent (Wording "") is neither said nor shown.
            if (string.IsNullOrWhiteSpace(text)) return;
            // The answer to a key pressed in the Radio window is said there, while it is in front.
            if (_activeHotkeyOrigin != null && _radioWindow != null && Form.ActiveForm == _radioWindow) _radioWindow.Say(text);
            // No raw Windows system beep here, ever -- confirmed with the user, 2026-08-11:
            // only Jimmy's own configured notification sounds (Options > Sounds) should ever
            // be audible; hotkeys, Escape, and invalid-key rejection must stay silent. `sound`
            // is kept as a parameter (unused now) so every existing call site stays valid.

            // 2026-09-11 (notification-joining fix, inventory finding): this used to carry its
            // OWN independent statusText write + foreground check + SendKeys.Send -- a second,
            // completely uncoordinated nudge path that could interleave with SpeechCoordinator's
            // own Now-batch nudges (an operator pressing a hotkey at the exact instant a Smart
            // Start narration fires could reproduce the very swallowing bug this whole feature
            // fixes). Now routed through CoordinatedSpeak, the SAME one primitive every other
            // spoken status update funnels through -- this is a direct, one-shot operator-
            // feedback message, so it is the Immediate lane's DEFER case (speaks now, unmodified,
            // never touches a pending Now-batch; see SpeechCoordinator's own header comment).
            var speech = wsjtxClient?.Notify?.Speech;
            // Not while a Station Watch has routine speech held back: the queue would throw the
            // message away (2026-10-12: "not heard after 10 calls; Smart Mode stopped" was never
            // said, with a watch on another station). It is said directly then, as it is with
            // the queue off.
            if (queueSpeechExperiment && speech != null && _activeHotkeyOrigin == null && !speech.StationWatchSuppressingRoutine)
                speech.SubmitMessage(text);   // joins whatever else is being said (speech experiment)
            else
            {
                CoordinatedSpeak(text);       // a key press's answer: at once
                speech?.NoteExternalSpeech();
            }

            // 2.0.58 Notification History: recorded HERE, unconditionally, for every direct
            // operator-feedback message -- independent of whether it was actually spoken (that is
            // CoordinatedSpeak's own, separate decision). A delivered NotificationCenter
            // notification does NOT come through here; it calls CoordinatedSpeak directly via
            // StatusViewNotificationDelivery.Announce and records its own History entry earlier,
            // in NotificationCenter.Deliver (before the coordinator even sees it) -- see that
            // method's own comment. _activeHotkeyOrigin tags a message produced synchronously
            // inside a hotkey handler; it is null otherwise.
            NotificationHistory?.Record(text, _activeHotkeyOrigin);
        }

        // QRZ/Club Log upload progress (catch-up loop, real-time circuit breaker)
        // goes here instead of plain ShowMsg -- mirrors the same message into the
        // Ham Radio Center's own status bar when it's open, so someone working in
        // that window (Awards, My Log, etc.) can watch upload progress there too,
        // not just on the main form.
        public void ShowUploadStatus(string text, bool sound)
        {
            // The result comes long after the key, so ShowMsg no longer knows it answers one: the
            // Radio window, while it is in front, is told here.
            if (_activeHotkeyOrigin == null && _radioWindow != null && Form.ActiveForm == _radioWindow) _radioWindow.Say(text);
            ShowMsg(text, sound);
            if (_logbookWindow != null && !_logbookWindow.IsDisposed)
                _logbookWindow.SetStatus(text);
        }

        // Logbook window's own status bar only, no main-form announcement -- used for
        // LogbookAutoSync's per-service detail messages, which would be too noisy for
        // the main status bar (up to 3 services' worth of start/result messages). If
        // the window isn't open, this is a silent no-op; the sync still runs either way.
        public void ShowLogbookWindowStatus(string text)
        {
            if (_logbookWindow != null && !_logbookWindow.IsDisposed)
                _logbookWindow.SetStatus(text);
        }

        // Fires once per session, the first time WsjtxClient.CheckActive() transitions
        // START->ACTIVE (see the call site there). Waits a fixed delay so the auto-sync
        // check never collides with the startup status announcement, then runs
        // LogbookAutoSync -- which itself no-ops entirely if nothing is due.
        public void OnJimmyReachedActive()
        {
            if (logbookAutoSyncTimer != null) return; // already scheduled/ran this session
            logbookAutoSyncTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            logbookAutoSyncTimer.Tick += async (s, e) =>
            {
                logbookAutoSyncTimer.Stop();
                var sync = new LogbookAutoSync(iniFile,
                    () => qrzLogbookApiKey, () => lotwLogbookUser, () => lotwLogbookPass,
                    () => clubLogUploadEmail, () => clubLogUploadPassword, () => clubLogUploadCallsign,
                    call => lookupManager?.Build(call)?.State,
                    text => ShowMsg(text, false),
                    ShowLogbookWindowStatus)
                {
                    QrzAutoSyncEnabled     = qrzLogbookAutoSyncEnabled,
                    QrzRefreshDays         = qrzLogbookRefreshDays,
                    LotwAutoSyncEnabled    = lotwLogbookAutoSyncEnabled,
                    LotwRefreshDays        = lotwLogbookRefreshDays,
                    ClubLogAutoSyncEnabled = clubLogLogbookAutoSyncEnabled,
                    ClubLogRefreshDays     = clubLogLogbookRefreshDays,
                };
                try { await sync.RunDueSyncsAsync(); }
                catch (Exception ex) { ShowMsg(Wording.Fill("Msg.LogbookSyncError", ("Error", ex.Message)), false); }
            };
            logbookAutoSyncTimer.Start();
        }

        // IJimmyStatusView / IJimmyQueueView / IJimmyLogView (Phase 2.3/2.4 first wave) --
        // these bodies are moved verbatim from WsjtxClient.ShowStatus()/ShowQueue()/ShowLogged()'s
        // former UI-touching tails; the business logic that builds headerText/items/colors stays
        // in WsjtxClient, which now calls these instead of touching controls directly.
        // Below this gap, a second RenderStatus() call with byte-identical text is treated
        // as an accidental duplicate (two code paths independently deciding to announce the
        // same thing), not a legitimate periodic re-announcement -- the shortest real T/R
        // period (FT4) is 7.5s, so any genuine "still Receiving"-style repeat is always many
        // times further apart than this.
        private static readonly TimeSpan RepeatStatusAnnounceSuppressWindow = TimeSpan.FromSeconds(3);
        private string _lastAnnouncedStatusText;
        private DateTime _lastAnnouncedStatusTime = DateTime.MinValue;

        // ── The status box: always the truth right now (operator, 2026-10-02) ────────────────────
        // Three sources, one rule:
        //   * the ROUTINE line (ShowStatus -> RenderStatusVisible) is what is true now;
        //   * a NOTIFICATION / message (CoordinatedSpeak) shows the moment it is said -- so what
        //     was just heard can be read back -- and gives way to the routine line at the first
        //     routine update at least TransientMinMs later;
        //   * a lasting PROBLEM (SetStatusProblem -- the clock) sits at the front of the routine
        //     line until it is fixed. It is not repeated inside notifications, so it is not heard
        //     before every sentence.
        // An empty routine line blanks the box when "Clear the display when this summary becomes
        // empty" is on (ShouldClearStaleReceiveCycleSummary); otherwise the last real routine line
        // stays, as it always did. This replaces the speech experiment's "an unchanged routine
        // line never re-writes the box" rule, which left notifications up long after they
        // stopped being true (I1RJP, 2026-10-01: "Smart Mode is on, no target" read after Enter).
        internal const int TransientMinMs = 2500;
        // Test seam: the clock the transient rule reads (milliseconds, monotonic).
        internal Func<long> StatusClockMs = () => Environment.TickCount64;
        private string _routineLine = "";          // what the box shows when nothing else does
        private string _transientText;             // a notification/message just said, or null
        private long _transientAtMs;
        private readonly List<KeyValuePair<string, string>> _statusProblems = new List<KeyValuePair<string, string>>();

        // Item 1/2 split, 2026-09-03: VISIBLE + HISTORY only -- it never nudges the screen reader.
        // WsjtxClient.ShowStatus() calls this every time and separately hands the text to the
        // SpeechCoordinator, which owns the WHEN of speech and drives CoordinatedSpeak() below.
        // Returns whether Jimmy is really foregrounded/focused right now, for the coordinator's
        // "would this have been spoken now" hint.
        public bool RenderStatusVisible(string headingText, string statusText, Color foreColor, Color backColor,
            bool isReceiveCycleSummaryRender = false)
        {
            // Heading / accessible name track the current band+mode (never wordless -- "17m FT8"
            // or "Status:"), so keep them in sync on every render.
            // An empty heading = the operator silenced the box's name: the screen-reader name is
            // empty, the on-screen label still says "Status:". Assigned only on a real change.
            string label = string.IsNullOrEmpty(headingText) ? "Status:" : headingText;
            if (statusHeadingLabel.Text != label) statusHeadingLabel.Text = label;
            string statusName = string.IsNullOrEmpty(headingText) ? "" : ProtocolKeyName(headingText, HotkeyAction.NavStatus);
            if (this.statusText.AccessibleName != statusName) this.statusText.AccessibleName = statusName;

            if (WsjtxClient.HasSpeakableContent(statusText))
            {
                this.statusText.ForeColor = foreColor;
                this.statusText.BackColor = backColor;
                _routineLine = statusText;

                // 2.0.58 Notification History: the routine status render path -- recorded HERE,
                // immediately and independent of whether/when the line is spoken. Deduplicated on
                // change inside RecordRoutineStatus (called with identical text every poll tick).
                if (notificationHistoryIncludeRoutineStatus)
                    NotificationHistory?.RecordRoutineStatus(statusText);
            }
            // A wordless routine render (every clause disabled or nothing to report) keeps the
            // last real line -- a screen-reader user comes back to re-read it -- unless the
            // operator chose to clear an emptied summary (opt-in, enabled, field-driven template).
            else if (isReceiveCycleSummaryRender && ShouldClearStaleReceiveCycleSummary())
                _routineLine = "";

            // A notification just said stays readable for a moment, then the truth returns.
            if (_transientText != null && StatusClockMs() - _transientAtMs >= TransientMinMs)
                _transientText = null;
            RefreshStatusBox();

            return this.statusText.Focused && Form.ActiveForm == this && GetForegroundWindow() == this.Handle;
        }

        // A lasting problem shown at the front of the routine line until it is fixed (text null =
        // fixed). Keyed, so one problem is shown once however often it is reported.
        public void SetStatusProblem(string key, string text)
        {
            int i = _statusProblems.FindIndex(kv => kv.Key == key);
            if (string.IsNullOrEmpty(text)) { if (i >= 0) _statusProblems.RemoveAt(i); }
            else if (i >= 0) _statusProblems[i] = new KeyValuePair<string, string>(key, text);
            else _statusProblems.Add(new KeyValuePair<string, string>(key, text));
            RefreshStatusBox();
        }

        // A message gives way to the truth even when no routine update follows (a long transmit
        // over renders nothing new): a one-shot timer ends it TransientMinMs after it was shown.
        private System.Windows.Forms.Timer _transientExpiryTimer;
        private void StartTransientExpiry()
        {
            if (_transientExpiryTimer == null)
            {
                _transientExpiryTimer = new System.Windows.Forms.Timer { Interval = TransientMinMs };
                _transientExpiryTimer.Tick += (s, e) =>
                {
                    _transientExpiryTimer.Stop();
                    if (_transientText != null && StatusClockMs() - _transientAtMs >= TransientMinMs)
                    {
                        _transientText = null;
                        RefreshStatusBox();
                    }
                    else if (_transientText != null)
                        StartTransientExpiry();   // a newer message arrived meanwhile -- wait for it
                };
            }
            _transientExpiryTimer.Stop();
            long left = _transientText == null ? TransientMinMs : TransientMinMs - (StatusClockMs() - _transientAtMs);
            _transientExpiryTimer.Interval = (int)Math.Max(50, Math.Min(TransientMinMs, left));
            _transientExpiryTimer.Start();
        }

        // What the box shows: the notification just said, else the problems + the routine line.
        private void RefreshStatusBox()
        {
            string text = _transientText;
            if (text == null)
            {
                var parts = _statusProblems.Select(kv => kv.Value).ToList();
                if (!string.IsNullOrEmpty(_routineLine)) parts.Add(_routineLine);
                text = string.Join(" ", parts);
            }
            if (this.statusText.Text != text)
            {
                this.statusText.Text = text;
                this.statusText.SelectionStart = 0;
                this.statusText.SelectionLength = 0;
            }
        }

        // The new clear-when-empty option only ever engages for a genuinely live, currently
        // ENABLED Receive cycle summary whose template can actually vary (at least one {Field}
        // reference) -- never for a disabled row (a static off switch, not a "recalculated to
        // nothing" event) and never for a template that is permanently wordless by design (plain
        // literal text or "" with no fields at all -- it never had real content to lose). This is
        // what keeps "the event is disabled" / "the template deliberately has no fields" /
        // "the enabled live summary currently has nothing to report" three genuinely different
        // states -- the new behaviour applies only to the last one.
        // The same words, setting aside the leading ", " and trailing "." a status line is joined
        // with -- the written and the spoken form of one summary.
        internal static bool SameStatusWords(string a, string b)
        {
            string Core(string s) => (s ?? "").Trim().TrimStart(',', ' ').TrimEnd('.', ' ');
            return Core(a).Length > 0 && Core(a) == Core(b);
        }

        private bool ShouldClearStaleReceiveCycleSummary()
        {
            if (!Notifications.ClearReceiveCycleSummaryWhenEmpty) return false;
            if (!Notifications.Policies.TryGetValue(NotificationEventType.ReceiveCycleSummary, out var policy)) return false;
            if (!policy.Enabled) return false;
            return NotificationTemplateEngine.ExtractVariableNames(policy.Template).Count > 0;
        }

        // Item 1/2, 2026-09-03: the ONE screen-reader nudge seam. Called only by
        // SpeechCoordinator (routine status via SubmitRoutineStatus, typed notifications via
        // NotificationCenter -> StatusViewNotificationDelivery). Sets statusText.Text if it isn't
        // already showing `text` (idempotent -- a routine render already set it; a notification's
        // text is set here), applies the real OS-foreground guard AND the 3-second exact/
        // near-immediate duplicate suppression (both refactored here from the old inline
        // RenderStatus path -- they are accessibility-load-bearing, not cosmetic), then
        // SendKeys("{UP}"). Records NO history. Does NOT raise the off-focus UIA alert -- that
        // stays UiaAlertNotificationDelivery's job, so it decorates this exactly as before.
        public void CoordinatedSpeak(string text, bool isDeliberateRepeat = false)
        {
            // 2026-09-11 root-cause fix (traced live): a genuinely blank string is just as
            // pointless to nudge as null -- there is no legitimate case where speaking silence
            // helps the operator. Live evidence: ShowStatus rendered a wordless idle summary
            // ("status:''") at one point in a session; 95 seconds later, selecting a call in the
            // list triggered MoveFocusToStatusIfEnabled's "announce whatever is currently
            // displayed" nudge, which found that same blank text still sitting in statusText and
            // fired SendKeys into it anyway -- an [ANNOUNCE announced=True] '' entry with nothing
            // for the screen reader to actually say. RenderStatusVisible's own deliberate
            // "clear a stale summary" writes still go straight to statusText, unaffected -- this
            // guard is scoped to the ONE nudge seam every spoken path shares.
            if (string.IsNullOrEmpty(text)) return;
            // What is said shows at once, so it can be read back (see RefreshStatusBox). A
            // deliberate repeat / focus read IS the box's own text -- not a new message.
            if (!isDeliberateRepeat && this.statusText.Text != text)
            {
                _transientText = text;
                _transientAtMs = StatusClockMs();
                RefreshStatusBox();
                StartTransientExpiry();
            }
            // Real OS foreground state, not just the two WinForms-internal properties -- see
            // ShowMsg's own comment for the 2026-08-19 root cause (SendKeys.Send targets whatever
            // Windows currently considers foreground; firing it while that isn't this window can
            // leave keyboard input going nowhere for the rest of the session).
            // A chat or WSPR window open: its Status box is the status line in use (Jim, 2026-12-24).
            // The message shows there, and it is said when THAT box has the focus, by the same rule.
            var ps = ActiveProtocolStatus;
            if (ps != null && !isDeliberateRepeat) ps.StatusLine.Show(text);
            var speakBox = ps?.StatusLine.Box ?? (Control)this.statusText;
            bool foreground = ps != null ? StatusBoxForeground(ps) : this.statusText.Focused && Form.ActiveForm == this && GetForegroundWindow() == this.Handle;
            // Suppress the nudge for a near-immediate repeat of the exact same text -- root-caused
            // live from a real QSO with W4MAA (a decode arriving ~269ms after a transmit-start
            // event produced two RenderStatus() calls with identical "Transmitting, W4MAA,
            // sending EN34." text, heard as a doubled/garbled announcement). Now that both the
            // routine-status and typed-notification paths land here, this one shared window also
            // stops a notification and an identical routine line from running into each other.
            // isDeliberateRepeat bypasses ONLY this gate -- see IJimmyStatusView.CoordinatedSpeak's
            // own comment. The check itself is factored into IsNearImmediateRepeat (a pure,
            // side-effect-free predicate) so it is unit-testable without any real OS focus state.
            bool nearImmediateRepeat = foreground &&
                IsNearImmediateRepeat(text, _lastAnnouncedStatusText, _lastAnnouncedStatusTime,
                    DateTime.UtcNow, RepeatStatusAnnounceSuppressWindow, isDeliberateRepeat);
            bool announced = foreground && !nearImmediateRepeat;
            wsjtxClient?.DebugOutput($"{wsjtxClient.Time()} [ANNOUNCE announced={announced}]{(nearImmediateRepeat ? " (repeat suppressed)" : "")}{(isDeliberateRepeat ? " (deliberate repeat)" : "")} '{text}'");
            if (announced)
            {
                if (queueSpeechExperiment)
                {
                    // Queued: the screen reader says it after what it is saying now.
                    try
                    {
                        speakBox.AccessibilityObject.RaiseAutomationNotification(
                            System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                            System.Windows.Forms.Automation.AutomationNotificationProcessing.All, text);
                    }
                    catch { SendKeys.Send("{UP}"); }
                }
                else
                    SendKeys.Send("{UP}");  //triggers screen reader
            }
            (_lastAnnouncedStatusText, _lastAnnouncedStatusTime) = NextRepeatWindow(
                _lastAnnouncedStatusText, _lastAnnouncedStatusTime, text, announced, nearImmediateRepeat, DateTime.UtcNow);
        }

        // What the near-repeat gate compares the next line with. A spoken line starts the window;
        // a line held back as a repeat restarts it, so the same words coming back moments later
        // stay quiet too (operator, 2026-10-05, KB5YNF: "Sending 7 3" held back at transmit start,
        // then said 1.3 s later because the window still ran from the joined line 3.9 s before).
        internal static (string Text, DateTime Time) NextRepeatWindow(string lastText, DateTime lastTime,
            string text, bool announced, bool heldBack, DateTime nowUtc) =>
            announced ? (text, nowUtc) : heldBack ? (lastText, nowUtc) : (lastText, lastTime);

        // Pure predicate behind CoordinatedSpeak's near-duplicate gate -- factored out so it can
        // be unit-tested directly, since real OS foreground/focus state (and therefore SendKeys
        // actually firing) cannot be driven headlessly in an automated test. isDeliberateRepeat
        // (2026-09-11) always returns false (never a "repeat", so never suppressed) -- this is
        // the ONE thing that lets NavStatus/MoveFocusToStatusIfEnabled announce twice on two
        // presses of the same text; every ordinary automatic caller passes isDeliberateRepeat:
        // false (CoordinatedSpeak's default), so this bypass cannot be reached by accident.
        internal static bool IsNearImmediateRepeat(string candidateText, string lastAnnouncedText,
            DateTime lastAnnouncedUtc, DateTime nowUtc, TimeSpan suppressWindow, bool isDeliberateRepeat) =>
            !isDeliberateRepeat && (nowUtc - lastAnnouncedUtc) < suppressWindow
            && (candidateText == lastAnnouncedText || IsTailOf(candidateText, lastAnnouncedText));

        // The same words again as the END of what was just said (operator, 2026-10-05): "Sending
        // 7 3" a moment after "W 4 H H N final 73, Logged QSO with W 4 H H N, Sending 7 3." Whole
        // phrases only -- the tail must start after a space or punctuation.
        private static bool IsTailOf(string candidate, string last)
        {
            string c = (candidate ?? "").Trim().TrimEnd('.', ' ');
            string l = (last ?? "").Trim().TrimEnd('.', ' ');
            return c.Length > 0 && l.Length > c.Length && l.EndsWith(c, StringComparison.Ordinal)
                && " ,.;".IndexOf(l[l.Length - c.Length - 1]) >= 0;
        }

        public void ShowMessage(string text, bool sound) => ShowMsg(text, sound);

        // See IJimmyStatusView.WouldAnnounce's own comment. Mirrors ShowMsg's internal
        // `announced` check exactly (statusText.Focused && Form.ActiveForm == this &&
        // GetForegroundWindow() == this.Handle, via IsJimmyForegrounded()) -- the two must never
        // drift apart, since this exists specifically to answer "would ShowMsg's own path already
        // say this out loud?"
        //
        // Release-audit finding, 2026-08-20 (confirmed bug, high severity): this WAS missing the
        // GetForegroundWindow() == this.Handle clause -- commit 8e44527 ("Harden every SendKeys
        // re-announce with a real OS foreground check") added that third condition to ShowMsg's
        // own `announced` (line 2230 above) but never updated this property to match, despite
        // this comment already claiming the two "must never drift apart". Effect: exactly when
        // WinForms-internal focus state says "focused/active" but the real OS foreground window
        // is something else (the scenario the foreground hardening exists for), ShowMsg's real
        // `announced` correctly comes back false (stays silent), but this used to still return
        // true -- UiaAlertNotificationDelivery (NotificationDelivery.cs) then skips raising its
        // own UIA notification, believing ShowMsg already spoke it. Net result: an Important
        // notification (connection lost, CAT link lost, high-SWR halt, clock out of sync) was
        // announced through NEITHER path -- a genuinely lost notification. Only reachable with
        // "Announce important notifications when focus is elsewhere" enabled (off by default).
        public bool WouldAnnounce => ActiveProtocolStatus is IProtocolStatusWindow ps
            ? StatusBoxForeground(ps)
            : statusText.Focused && Form.ActiveForm == this && IsJimmyForegrounded();

        // The chat or WSPR window now open, as the status line in use; null while the main window is.
        private IProtocolStatusWindow ActiveProtocolStatus => wsjtxClient?.OpenProtocolWindow as IProtocolStatusWindow;

        // That window's Status box has the focus and the window is really in front.
        private static bool StatusBoxForeground(IProtocolStatusWindow ps) =>
            ps is Form f && !f.IsDisposed && ps.StatusLine.Box.Focused && Form.ActiveForm == f && GetForegroundWindow() == f.Handle;

        // See IJimmyStatusView.RaiseAccessibleAlert's own comment. AutomationNotificationKind.
        // Other / AutomationNotificationProcessing.ImportantMostRecent are a reasonable starting
        // point (interrupts any currently-queued same-source notification with this one), not a
        // value confirmed against real JAWS/NVDA behavior yet -- see the "Announce important
        // notifications when focus is elsewhere" General-tab option's own comment for why this
        // stays off by default until that live testing happens.
        public void RaiseAccessibleAlert(string text)
        {
            try
            {
                // From the window in use: a hidden main window's status line would not be heard.
                Control box = ActiveProtocolStatus?.StatusLine.Box ?? (Control)statusText;
                box.AccessibilityObject.RaiseAutomationNotification(
                    System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent,
                    text);
            }
            catch
            {
                // Best-effort only -- an AT/OS combination that doesn't support UIA notifications
                // must never crash Jimmy or fall back to focus movement/self-voicing.
            }
        }

        // Finds where the previously-selected row (identified by oldKeys[oldSelectedIndex])
        // landed in the new list, by identity rather than raw position. Returns -1 (no
        // selection) if oldSelectedIndex was invalid or that key is no longer present --
        // a safe failure mode, since guessing a nearby replacement risks silently landing
        // on an unrelated station (see the WM3PEN/N8BB mismatch this was built to fix).
        public static int FindPreservedSelectionIndex(List<string> oldKeys, int oldSelectedIndex, List<string> newKeys)
        {
            if (oldKeys == null || newKeys == null) return -1;
            if (oldSelectedIndex < 0 || oldSelectedIndex >= oldKeys.Count) return -1;
            return newKeys.IndexOf(oldKeys[oldSelectedIndex]);
        }

        // Whether a band-restricted award ([Match] Bands=) should live-tag decodes on the
        // radio's current band. An award with no band restriction always applies (band is
        // irrelevant to it). An award restricted to specific bands only applies when the
        // current band is actually one of them -- otherwise RefreshStillNeedCache() must skip
        // it rather than substitute the current band for the award's own band, which would
        // silently tag decodes on the wrong band as satisfying that award (e.g. tagging a 15m
        // station as "Needed" for a 160m-only award while operating on 15m).
        public static bool BandAppliesToLiveTag(List<string> defBands, string currentBand)
        {
            if (defBands == null || defBands.Count == 0) return true;
            if (string.IsNullOrEmpty(currentBand)) return false;
            return defBands.Any(b => b.Equals(currentBand, StringComparison.OrdinalIgnoreCase));
        }

        private List<string> _callQueueKeys = new List<string>();
        private List<WsjtxClient.CallCategory> _callQueueCategories = new List<WsjtxClient.CallCategory>();

        public void RenderCallQueue(string headerText, List<string> items, List<string> keys, List<WsjtxClient.CallCategory> categories, SelectionMode selectionMode)
        {
            replyListLabel.Text = headerText;
            _callQueueCategories = categories;

            bool changed = callListBox.SelectionMode != selectionMode || callListBox.Items.Count != items.Count;
            if (!changed)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if ((string)callListBox.Items[i] != items[i]) { changed = true; break; }
                }
            }
            if (!changed) return;

            bool focused = callListBox.Focused;
            int prevIndex = focused ? callListBox.SelectedIndex : -1;
            int newIndex = FindPreservedSelectionIndex(_callQueueKeys, prevIndex, keys);
            _callQueueKeys = keys;

            if (callListBox.SelectionMode != selectionMode)
                callListBox.SelectionMode = selectionMode;

            callListBox.BeginUpdate();
            try
            {
                callListBox.Items.Clear();
                callListBox.Items.AddRange(items.ToArray());
            }
            finally { callListBox.EndUpdate(); }

            if (focused && selectionMode != SelectionMode.None && newIndex >= 0)
                callListBox.SelectedIndex = newIndex;
        }

        private List<string> _rawDecodeKeys = new List<string>();
        private List<WsjtxClient.CallCategory> _rawDecodeCategories = new List<WsjtxClient.CallCategory>();

        public void RenderRawDecodes(List<string> items, List<string> keys, List<WsjtxClient.CallCategory> categories)
        {
            _rawDecodeCategories = categories;
            bool focused = advRawListBox.Focused;
            int prevIdx = focused ? advRawListBox.SelectedIndex : -1;
            bool changed = advRawListBox.Items.Count != items.Count;
            if (!changed)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if ((string)advRawListBox.Items[i] != items[i]) { changed = true; break; }
                }
            }
            if (!changed) return;

            // The station you are on stays selected as the list refreshes, as in the main call list
            // (NU7I, 2026-10-21: the selection was dropped, and Enter then called the top station).
            int newIdx = FindPreservedSelectionIndex(_rawDecodeKeys, prevIdx, keys);
            _rawDecodeKeys = keys;

            advRawListBox.BeginUpdate();
            try
            {
                advRawListBox.Items.Clear();
                advRawListBox.Items.AddRange(items.ToArray());
            }
            finally { advRawListBox.EndUpdate(); }
            if (focused && newIdx >= 0 && advRawListBox.Items.Count > 0)
                advRawListBox.SelectedIndex = newIdx;
        }

        private List<string> _tx1Keys = new List<string>();
        private List<string> _tx2Keys = new List<string>();
        private List<WsjtxClient.CallCategory> _tx1Categories = new List<WsjtxClient.CallCategory>();
        private List<WsjtxClient.CallCategory> _tx2Categories = new List<WsjtxClient.CallCategory>();

        // Note: unlike RenderCallQueue/RenderLoggedList/RenderRawDecodes, this does NOT return
        // early when nothing changed -- it mirrors WsjtxClient.ShowAdvancedQueue()'s original
        // structure exactly, which always attempts the selection restore after the list update
        // (a no-op in practice when nothing changed, but preserved verbatim rather than "cleaned up").
        public void RenderAdvancedList(bool isTx1Side, string accessibleName, List<string> items, List<string> keys, List<WsjtxClient.CallCategory> categories)
        {
            ListBox lb = isTx1Side ? advTx1ListBox : advTx2ListBox;
            if (lb.AccessibleName != accessibleName) lb.AccessibleName = accessibleName;
            if (isTx1Side) _tx1Categories = categories; else _tx2Categories = categories;

            bool focused = lb.Focused;
            int prevIdx = focused ? lb.SelectedIndex : -1;
            List<string> oldKeys = isTx1Side ? _tx1Keys : _tx2Keys;
            // The station you are on stays selected as the list refreshes (see RenderRawDecodes).
            int newIdx = FindPreservedSelectionIndex(oldKeys, prevIdx, keys);
            if (isTx1Side) _tx1Keys = keys; else _tx2Keys = keys;

            bool changed = lb.Items.Count != items.Count;
            if (!changed)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if ((string)lb.Items[i] != items[i]) { changed = true; break; }
                }
            }
            if (changed)
            {
                lb.BeginUpdate();
                try
                {
                    lb.Items.Clear();
                    lb.Items.AddRange(items.ToArray());
                }
                finally { lb.EndUpdate(); }
            }

            // Only when it moves: selecting the same row again makes the screen reader say it again.
            if (focused && newIdx >= 0 && lb.Items.Count > 0 && lb.SelectedIndex != newIdx)
                lb.SelectedIndex = newIdx;
        }

        private List<string> _loggedKeys = new List<string>();

        public void RenderLoggedList(string headerText, List<string> items, List<string> keys)
        {
            loggedLabel.Text = headerText;

            bool changed = logListBox.Items.Count != items.Count;
            if (!changed)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if ((string)logListBox.Items[i] != items[i]) { changed = true; break; }
                }
            }
            if (!changed) return;

            bool focused = logListBox.Focused;
            int prevIdx = focused ? logListBox.SelectedIndex : -1;
            int newIdx = FindPreservedSelectionIndex(_loggedKeys, prevIdx, keys);
            _loggedKeys = keys;

            logListBox.BeginUpdate();
            try
            {
                logListBox.Items.Clear();
                logListBox.Items.AddRange(items.ToArray());
            }
            finally { logListBox.EndUpdate(); }
            if (focused && newIdx >= 0 && logListBox.Items.Count > 0)
                logListBox.SelectedIndex = newIdx;
        }

        private List<string> _spotWatchKeys = new List<string>();

        // Runs every 60 seconds so each row's "last spotted X min ago" age counts forward
        // smoothly, instead of only updating whenever a new MQTT spot happens to arrive for
        // some watched call (which could leave the display frozen for many minutes, then jump).
        // RenderSpotWatchList's own change-detection guard keeps this a no-op (no redraw, no
        // screen-reader chatter) unless a formatted row string actually changed.
        private void spotWatchAgeTimer_Tick(object sender, EventArgs e)
        {
            RenderSpotWatchList();
        }

        // Native-only: Jimmy always runs its own engine host -- called once at startup and
        // again whenever OptionsDlg's Radio tab is saved (COM port/audio device/rig model
        // changes take effect immediately, no restart needed, matching ApplyRadioSettings'
        // own "Done when" shape).
        //
        // ConnectDirectEngine (WsjtxClient.Direct.cs) connects straight to the engine host's
        // known local control port -- no "detect a separately-running real WSJT-X" dance of
        // any kind (that legacy path used to flat-out crash the engine host and, separately,
        // could freeze the whole window; both confirmed live, 2026-08-07/08, and removed for
        // good along with the rest of the WSJT-X-external/Andy-fork compatibility code, and
        // then the classic-UDP transport itself, ConnectNativeEngine/UdpLoop, was removed
        // entirely in the 2026-08-18 UDP-to-Direct test-harness migration once nothing --
        // production or test mode -- called it anymore).
        //
        // TestModeGuard.IsTestMode connects over the exact same Direct control-port protocol
        // production uses (JimmyDirectReplay.py's fake control-port server stands in for the
        // real jimmy-engine-host.exe, answering SNAPSHOT/REPLY/etc. on 127.0.0.1:<ControlPort>)
        // but this method still never spawns the actual jimmy-engine-host.exe process (see the
        // early return below), so a replay-test session can never open a real audio device, a
        // real COM port, or key a real radio.
        public void ApplyEngineMode()
        {
            // Still needed below for the real engine host's own --jimmy-addr argument (Launch()
            // passes it unconditionally; Nexus's run_radio sends legacy WSJT-X-protocol UDP
            // packets there regardless of transport mode -- Jimmy's own Direct-mode client simply
            // never listens for them in production, exactly as ARCHITECTURE.md documents). Not
            // related to the TestModeGuard.IsTestMode branch below at all -- kept exactly as
            // before, just no longer read by anything in the test-mode branch itself.
            int jimmyPort = wsjtxClient?.port > 0 ? wsjtxClient.port : 2237;
            if (TryAdoptHandedOffEngine(jimmyPort)) return;
            // UDP-to-Direct test-harness migration, 2026-08-18: TestModeGuard.IsTestMode used to
            // force the classic WSJT-X UDP path here unconditionally (ConnectNativeEngine),
            // because JimmyReplay.py only spoke that standard protocol, not the Direct control
            // channel. That was the last piece of load-bearing UDP infrastructure in this
            // codebase -- production itself has been Direct-only since the 2026-08-12 parity
            // pass (see WsjtxClient.Direct.cs's own header comment). Closing that gap the right
            // way means test mode uses the SAME transport production does, not a parallel one
            // that only proves the (now-dead) UDP path still parses bytes correctly. Test mode
            // and production now differ in exactly one way: test mode never launches the real
            // engine host (the early "if (TestModeGuard.IsTestMode) return;" below), so
            // JimmyDirectReplay.py's fake control-port server is what Jimmy actually talks to
            // instead of jimmy-engine-host.exe -- everything downstream of ConnectDirectEngine
            // (classification, awards, call-queue ranking, notifications, band tracking) runs
            // completely unchanged, because it never knew UDP vs Direct in the first place, let
            // alone real-engine vs fake-engine-for-testing.
            // T6 fix, 2026-08-23 (Codex finding 1/12, confirmed bug): previously this disconnected
            // and disposed the OLD engine session immediately below with no halt at all, unlike
            // WsjtxClient.Closing() (normal exit), which sends HALT_TX and waits for confirmation
            // before the engine loses its control channel. An Options save that restarts the
            // engine (Radio tab, or a restart-required Decode setting) could therefore leave a
            // keyed/tuning radio to raw process teardown (NativeEngineClient.Dispose() ->
            // Process.Kill()) instead of a graceful stop. HaltAndConfirmTxStopped() is the exact
            // same bounded halt-and-wait sequence Closing() uses -- see its own comment; it is a
            // best-effort grace period only, never a guarantee, so the dispose/relaunch sequence
            // below still runs unconditionally afterward regardless of whether it confirmed.
            // Independent audit finding, 2026-08-23 (HALT/restart stopped-state confirmation):
            // captured so a restart that could only fall back to forced process termination
            // (below, nativeEngineClient.Dispose() -> Process.Kill()) is reported accessibly --
            // an operator relying on JAWS/NVDA gets no other signal that this restart didn't get
            // the graceful stopped-state confirmation a normal one does. Not published for a
            // never-connected/already-disconnected session (HaltAndConfirmTxStopped's own early-
            // return true cases) -- those aren't a fallback at all, nothing to report.
            bool haltConfirmed = wsjtxClient?.HaltAndConfirmTxStopped() ?? true;
            if (!haltConfirmed)
            {
                wsjtxClient?.Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "Native engine restart",
                    "could not confirm the previous engine session's transmitter stopped -- forcing it to close"));
            }

            // Engine-restart interrupt handling, 2026-08-28 (approved fix-list item B): a restart
            // here -- an Options save that bounces the engine, or an unexpected-exit auto-restart
            // (OnNativeEngineUnexpectedExit routes back through this method) -- leaves the fresh
            // engine with no knowledge of an in-progress QSO. callInProg/replyDecode survive on
            // Jimmy's side but nothing re-arms the REPLY, so before this the operator sat silent
            // mid-exchange with the status still reading "working X" and no signal anything was
            // wrong. Tear the QSO down exactly as Escape does (re-queue the call so it can be
            // re-selected as a normal reply to the fresh engine, then clear the in-progress
            // state) and tell the operator. Deliberately does NOT re-enable TX or re-send REPLY:
            // an engine restart must never cause an unexpected transmission -- the operator
            // resumes explicitly. Skipped in test mode (no real restart; keeps the replay
            // harness's state assertions untouched).
            if (!TestModeGuard.IsTestMode)
            {
                string interruptedCall = wsjtxClient?.callInProg;
                if (interruptedCall != null)
                {
                    wsjtxClient.RequeueAbortedCall();   // must precede CancelQso (needs callInProg/replyDecode)
                    wsjtxClient.CancelQso();
                    wsjtxClient.Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Contact interrupted",
                        $"the engine restarted while working {interruptedCall} -- select {interruptedCall} again to resume"));
                }
            }

            wsjtxClient?.DisconnectDirectEngine();
            // EngineHost ownership / session identity, 2026-08-23: a fresh per-launch nonce so
            // ConnectDirectEngine/DirectPollTick can refuse to trust a stale/orphan process left
            // listening on the fixed control port (see WsjtxClient.Direct.cs's own comment on
            // _directExpectedSessionToken). null in test mode, deliberately: JimmyDirectReplay.py's
            // fake control-port server has no way to know a real launch's random token, and
            // ConnectDirectEngine's own default (no token requested = no check performed) already
            // preserves every existing replay test's TX-arming behavior unchanged -- authentication
            // itself is covered directly against the stub engine host in JimmyTests.cs instead of
            // through the replay harness.
            string sessionToken = TestModeGuard.IsTestMode ? null : Guid.NewGuid().ToString("N");
            _engineSessionToken = sessionToken;
            // Ready to operate (2026-10-01, operator): callsign, grid AND a radio with both its
            // audio devices (RadioSetUp). Until then nothing touches a sound card -- no radio loop,
            // no Windows volume changes, no radio status polling -- and the engine, when the
            // callsign and grid let it start at all, keeps the logbook only (--no-radio), so the
            // log, imports, uploads and lookups all work. Test mode keeps its own fake engine.
            bool radioReady = RadioSetUp;
            string configProblem = NativeEngineClient.DescribeConfigProblem(NativeEngine.MyCall, NativeEngine.MyGrid);
            if (TestModeGuard.IsTestMode || (configProblem == null && radioReady))
                wsjtxClient?.ConnectDirectEngine(NativeEngine.MyCall, NativeEngine.MyGrid, sessionToken);

            nativeEngineClient?.Dispose();
            nativeEngineClient = null;
            if (TestModeGuard.IsTestMode) return;

            // 2026-09-23: reapply the Windows ENDPOINT (device) master input/output levels here,
            // not gated on My Call/My Grid being configured below -- this is a pure Windows
            // device operation, independent of whether the engine itself can launch. ApplyEngine
            // Mode() is the one method already called at every trigger this needs to cover:
            // Jimmy startup (Form_Load), an Engine Host restart (OnNativeEngineUnexpectedExit
            // routes back through here), and the operator changing either selected audio device
            // (OptionsDlg.SaveRadioTab's engineIdentityChanged calls ApplyEngineMode()) -- so one
            // call site here covers all three without separate wiring at each trigger.
            // 2026-10-01: only once the radio and its audio devices are set up (RadioSetUp) --
            // never Windows' default device.
            if (radioReady) ApplyRadioMasterAudioLevels();

            // 2026-08-19 fresh-install usability fix (release blocker): a genuine "not
            // configured yet" state, checked and handled BEFORE ever attempting Launch() --
            // not a reactive failure caught after the fact. Previously this method always
            // built a NativeEngineClient and started the background Launch() Task regardless
            // of whether My Call/My Grid were even set, which then failed via LastError and
            // surfaced through the "Native engine" ErrorWarningEvent (Error severity, forces
            // an audible cue) -- correct behavior, but framed exactly like a real malfunction
            // (exe missing, launch exception) instead of the normal, expected, first-run
            // condition it actually is, and worded around "the native engine", a concept the
            // operator should never need to know exists. ConnectDirectEngine() above still runs
            // unconditionally (test-mode's own fake control-port server needs that same Direct
            // state-tracking reset regardless of My Call/My Grid), and nativeEngineClient is
            // already null from just above, so engine-dependent functions correctly stay
            // unavailable -- everything else (Options, menus, the rest of the UI) is untouched.
            // The moment My Call/My Grid are saved as valid, OptionsDlg's own engineIdentityChanged
            // check already calls ApplyEngineMode() again (no restart needed) -- this re-evaluates
            // the same check and proceeds to Launch() normally below.
            if (configProblem != null || !radioReady)
            {
                // Not while Jimmy Next is starting (setup is about to open) or while setup is open:
                // give the operator the chance to set it up first. OptionsDlgClosed says it once
                // if setup closes with something still missing (operator, 2026-10-01).
                if (formLoaded && !(optionsDlg?.InSetupMode ?? false)) ShowMsg(SetupMessage(), true);
                // No callsign/grid: no engine at all (Nexus stamps the log with the station's own
                // callsign -- never a stand-in). No radio yet: the logbook-only engine, once the
                // log has moved to Nexus.
                if (configProblem != null || !(NexusLogbook.Active && NexusLogbook.Moved)) return;
            }
            bool logbookOnly = !radioReady;

            // Self-sufficiency plan Phase 5: no control-channel listener to stand up anymore --
            // the native engine host builds its own Rig directly (from the CLI args
            // NativeEngineClient.Launch derives from `Radio` below) whenever Radio.Mode ==
            // HamlibRigctld, regardless of Radio.PttEnabled (control and PTT are independent --
            // S-meter/frequency tracking stays live even with PTT itself off; Launch forces the
            // PTT method to Vox when PttEnabled is false, so it never attempts to key the radio
            // in that case -- degrades to receive-only for PTT specifically, not a silent
            // failure). Under WsjtxCat, Launch passes no rig args at all -- receive-only for
            // radio entirely, exactly as before.
            var client = new NativeEngineClient();
            nativeEngineClient = client;
            string myCall = NativeEngine.MyCall, myGrid = NativeEngine.MyGrid;
            string inDevice = NativeEngine.AudioInputDevice, outDevice = NativeEngine.AudioOutputDevice;
            RadioSettings radioSnapshot = Radio;
            DecodeSettings decodeSnapshot = Decode;
            WsjtxClient wsjtx = wsjtxClient;
            // Repeat limit / TX watchdog authority split, 2026-08-24: feeds
            // NativeEngineClient.ComputeAutomaticTxWatchdogMinutes -- see its own comment for the
            // full calculation. Captured here, on the UI thread, same reasoning as every other
            // snapshot on this page (myCall/radioSnapshot/etc.) -- Launch() itself runs on the
            // background Task below.
            int repeatLimitSnapshot = (int)timeoutNumUpDown.Value;
            // Frequency-override authority split, 2026-08-24: WorkingFreqArg is a fresh,
            // immutable-in-practice snapshot (BuildWorkingFrequencyEntries copies each entry's
            // primitive/string values out of Frequencies.Bands) -- built here, on the UI thread,
            // same reasoning as every other snapshot on this page: Launch() itself runs on the
            // background Task below, and Frequencies.Bands could otherwise be concurrently
            // mutated by OptionsDlg's own SaveFrequenciesTab (also UI-thread, but not
            // necessarily this exact call).
            var workingFrequenciesSnapshot = WsjtxClient.BuildWorkingFrequencyEntries(Frequencies);
            bool pskReporterSnapshot = wsjtx != null && wsjtx.usePskReporter;
            string licenseClassSnapshot = Station.EngineLicenseClass;
            string wsjtxOutSnapshot = OtherProgramsArg(jimmyPort);

            // Launch() (specifically Process.Start()) runs on a background thread -- Process.Start()
            // for a new, unsigned exe is well known to be able to block synchronously on real-time
            // AV scanning or SmartScreen's Mark-of-the-Web check.
            System.Threading.Tasks.Task.Run(() =>
            {
                // Before onUnexpectedExit existed, a real crash of the engine host was completely
                // silent -- Jimmy kept showing stale decode/radio state forever with no sign the
                // process backing it was gone (found live, 2026-08-06/07, auditing everything else
                // wrong with real-time visibility into the native engine's health). Marshal to the
                // UI thread explicitly -- Process.Exited fires on a threadpool thread, and
                // ShowMessage touches statusText.
                // Background shutdown / quiescence, 2026-08-23 (independent audit finding):
                // SafeBeginInvoke for both marshaled callbacks below -- the native engine process
                // can exit, or Launch itself can fail/return, after this form starts closing;
                // neither must crash trying to marshal onto a torn-down handle.
                bool ok = client.Launch(myCall, myGrid, inDevice, jimmyPort, outDevice, radioSnapshot,
                    msg => wsjtx?.DebugOutput(msg),
                    () => SafeBeginInvoke(() => OnNativeEngineUnexpectedExit(client)),
                    decodeSnapshot, pskReporterSnapshot,
                    dxClusterAddress, sessionToken, repeatLimitSnapshot, workingFrequenciesSnapshot,
                    NativeEngine.TuneTimeoutSeconds, NativeEngine.ClockCheck, logbookOnly, licenseClassSnapshot, wsjtxOutSnapshot,
                    NativeEngine.LogSpaceWeather, NativeEngine.StationPowerW, NativeEngine.LogStationPowerWithAmp);
                if (!ok && nativeEngineClient == client)
                {
                    // Promoted from a raw ShowMessage (2026-08-19, notification-system-
                    // consistency pass) to the existing "Native engine" ErrorWarningEvent
                    // convention (same Source string already used by WsjtxClient.Protocol.cs's
                    // own engine-related errors) -- Error severity forces Important (a beep, and
                    // now also eligible for the off-focus UIA announcement), matching this
                    // event's own weight: TX/decode cannot work at all until this is resolved.
                    SafeBeginInvoke(() =>
                        wsjtx?.Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Native engine", client.LastError)));
                }
            });
        }

        // 2026-09-23: reapplies the Windows ENDPOINT (device) master volume for the currently
        // selected input/output audio devices -- Options > Decode Engine's "Radio input/output
        // master level percent" controls. A saved percent (ctrl.NativeEngine.Input/
        // OutputMasterLevelPercent) is pushed onto the device; with no saved value yet, the
        // device's OWN current Windows master level is read and adopted as the new saved
        // baseline instead of forcing a level the operator never set in Jimmy. Called from
        // ApplyEngineMode() -- see its own call site comment for why that single place covers
        // every trigger this needs (startup, engine restart, device change).
        // Logbook migration Phase 4: a radio/audio settings save applied to the RUNNING engine,
        // the way the Nexus desktop applies a settings save -- no engine restart, so no dropped
        // contact, no Direct reconnect, and the logbook host keeps running. False when there is
        // no running engine or it did not accept the change; the caller then restarts it as before.
        // The engine a profile switch handed to this window (Program.Main), taken over only when this
        // window's own launch would give it exactly the same command line, radio and audio aside --
        // those then go to it live. Otherwise it is shut down and ApplyEngineMode launches afresh,
        // exactly as before. Used once: the first ApplyEngineMode of a reopened window.
        private bool TryAdoptHandedOffEngine(int jimmyPort)
        {
            var handoff = _engineHandoffIn;
            _engineHandoffIn = null;
            if (handoff == null) return false;
            var client = handoff.Client;
            string wanted = NativeEngineClient.BuildArgs(NativeEngine.MyCall, NativeEngine.MyGrid, NativeEngine.AudioInputDevice, jimmyPort,
                NativeEngine.AudioOutputDevice, Radio, Decode, wsjtxClient != null && wsjtxClient.usePskReporter, dxClusterAddress, null,
                (int)timeoutNumUpDown.Value, WsjtxClient.BuildWorkingFrequencyEntries(Frequencies),
                NativeEngine.TuneTimeoutSeconds, NativeEngine.ClockCheck, radioAndAudio: false, logbookOnly: !RadioSetUp, licenseClass: Station.EngineLicenseClass, wsjtxOut: OtherProgramsArg(jimmyPort));
            if (TestModeGuard.IsTestMode || !client.Running || client.LaunchKey != wanted)
            {
                wsjtxClient?.DebugOutput("[NativeEngine] profile switch: engine settings differ -- restarting the engine");
                client.Dispose();
                return false;
            }
            nativeEngineClient = client;
            _engineSessionToken = handoff.SessionToken;
            client.Rebind(msg => wsjtxClient?.DebugOutput(msg), () => SafeBeginInvoke(() => OnNativeEngineUnexpectedExit(client)));
            wsjtxClient?.ConnectDirectEngine(NativeEngine.MyCall, NativeEngine.MyGrid, handoff.SessionToken);
            if (!TryApplyEngineSettingsLive())
            {
                // Not accepted: the normal path shuts this engine down and launches a new one.
                wsjtxClient?.DebugOutput("[NativeEngine] profile switch: live settings not accepted -- restarting the engine");
                return false;
            }
            wsjtxClient?.DebugOutput("[NativeEngine] profile switch: kept the running engine");
            return true;
        }

        // Ready to operate, radio half (2026-10-01): a Hamlib radio model, its COM port (or an
        // external rigctld address), and BOTH audio devices chosen -- never Windows' default.
        internal bool RadioSetUp => RadioConnectionSetUp && RadioAudioSetUp;

        internal bool SetupComplete =>
            NativeEngineClient.DescribeConfigProblem(NativeEngine.MyCall, NativeEngine.MyGrid) == null && RadioSetUp;

        // The one setup message: exactly what is still missing, and the Options page for each
        // (setup also reopens at every start until all of it is set).
        internal bool RadioConnectionSetUp =>
            Radio.Mode == RadioControlMode.HamlibRigctld
            && !string.IsNullOrWhiteSpace(Radio.RigModel)
            && (Radio.UseExternalRigctld ? !string.IsNullOrWhiteSpace(Radio.RigctldHost) : !string.IsNullOrWhiteSpace(Radio.ComPort));
        internal bool RadioAudioSetUp =>
            !string.IsNullOrWhiteSpace(NativeEngine.AudioInputDevice) && !string.IsNullOrWhiteSpace(NativeEngine.AudioOutputDevice);

        internal string SetupMessage()
        {
            var parts = new List<string>();
            if (NativeEngineClient.DescribeConfigProblem(NativeEngine.MyCall, NativeEngine.MyGrid) != null)
                parts.Add(Wording.Get("Status.SetupCallGrid"));
            if (!RadioConnectionSetUp) parts.Add(Wording.Get("Status.SetupRadio"));
            if (!RadioAudioSetUp) parts.Add(Wording.Get("Status.SetupAudio"));
            if (parts.Count == 0) return null;
            string list = parts.Count == 1 ? parts[0]
                : string.Join(", ", parts.Take(parts.Count - 1)) + ", and " + parts[parts.Count - 1];
            return Wording.Fill("Status.SetupNeeded", ("List", list));
        }

        // Options as setup (OptionsDlg.EnterSetupMode): Station & Operator, Radio, Decode Engine,
        // with Back / Next / Finish. Opened at start while setup is incomplete.
        private bool _openOptionsInSetupMode;
        // From start until setup closes: the status line says only "Setting up Jimmy Next." -- a
        // screen reader reads it as the main window takes focus, before setup opens.
        private bool _setupPending;
        // Also the whole of loading: the status line is first drawn then, before the end of load
        // decides to open setup (it always does while setup is incomplete).
        internal bool SetupInProgress => !formLoaded || _setupPending || (optionsDlg?.InSetupMode ?? false);
        internal void OpenSetup()
        {
            if (optionsDlg != null) { optionsDlg.BringToFront(); return; }
            _openOptionsInSetupMode = true;
            optionsButton_Click(null, EventArgs.Empty);
        }

        public bool TryApplyEngineSettingsLive()
        {
            if (TestModeGuard.IsTestMode) return false;
            // Not set up (an audio device cleared, say): never hand a running engine an empty
            // device -- Windows' default. The caller restarts it, logbook-only (2026-10-01).
            if (!RadioSetUp) return false;
            var client = nativeEngineClient;
            if (client == null || !client.Running) return false;
            if (!client.ApplySettingsLive(Radio, NativeEngine.AudioInputDevice, NativeEngine.AudioOutputDevice))
                return false;
            if (!client.SetClockCheckLive(NativeEngine.ClockCheck))
                return false;
            if (!client.SetLogSpaceWeatherLive(NativeEngine.LogSpaceWeather))
                return false;
            if (!client.SetStationPowerLive(NativeEngine.StationPowerW, NativeEngine.LogStationPowerWithAmp))
                return false;
            ApplyRadioMasterAudioLevels();
            wsjtxClient?.DebugOutput("[NativeEngine] radio/audio settings and time check applied live (no restart)");
            return true;
        }

        // Options > General's internet time check, on the running engine. False: none running,
        // or it did not accept -- the caller restarts the engine as before.
        // Options > Logbook's "Save space weather with each contact", on the running engine. False:
        // none running, or it did not accept -- the caller restarts the engine.
        // Options > General's station power and "an amplifier is inline", on the running engine.
        public bool TryApplyStationPowerLive()
        {
            if (TestModeGuard.IsTestMode) return false;
            var client = nativeEngineClient;
            if (client == null || !client.Running || !client.SetStationPowerLive(NativeEngine.StationPowerW, NativeEngine.LogStationPowerWithAmp)) return false;
            wsjtxClient?.DebugOutput($"[NativeEngine] station power {NativeEngine.StationPowerW} W, amplifier inline {(NativeEngine.LogStationPowerWithAmp ? "on" : "off")} applied live");
            return true;
        }

        public bool TryApplyLogSpaceWeatherLive()
        {
            if (TestModeGuard.IsTestMode) return false;
            var client = nativeEngineClient;
            if (client == null || !client.Running || !client.SetLogSpaceWeatherLive(NativeEngine.LogSpaceWeather)) return false;
            wsjtxClient?.DebugOutput($"[NativeEngine] space weather with each contact {(NativeEngine.LogSpaceWeather ? "on" : "off")} applied live");
            return true;
        }

        public bool TryApplyClockCheckLive()
        {
            if (TestModeGuard.IsTestMode) return false;
            var client = nativeEngineClient;
            if (client == null || !client.Running || !client.SetClockCheckLive(NativeEngine.ClockCheck)) return false;
            wsjtxClient?.DebugOutput($"[NativeEngine] internet time check {(NativeEngine.ClockCheck ? "on" : "off")} applied live (no restart)");
            return true;
        }

        // Options > Station & Operator's licence class, on the running engine: the engine stops
        // transmitting first and stays stopped (SET_LICENSE_CLASS). False: none running, or it
        // did not accept -- the caller restarts the engine, which starts with the new class.
        public bool TryApplyLicenseClassLive()
        {
            if (TestModeGuard.IsTestMode) return false;
            var client = nativeEngineClient;
            if (client == null || !client.Running || !client.SetLicenseClassLive(Station.EngineLicenseClass)) return false;
            client.InvalidateLaunchKey();   // started with another class: a later profile switch restarts it
            wsjtxClient?.DebugOutput($"[NativeEngine] licence class '{Station.LicenseClass}' applied live (transmit stopped first, no restart)");
            return true;
        }

        // Output to other programs, as the engine is started with it (OtherPrograms): on, to
        // Jimmy's own port on this computer, unless the profile says otherwise.
        private string OtherProgramsArg(int jimmyPort) =>
            OtherPrograms.EngineArg(iniFile?.Read(OtherPrograms.EnabledKey) != "False", iniFile?.Read(OtherPrograms.TargetsKey), jimmyPort);

        public void ApplyRadioMasterAudioLevels()
        {
            ApplyOneRadioMasterAudioLevel(isRender: false);
            ApplyOneRadioMasterAudioLevel(isRender: true);
        }

        private void ApplyOneRadioMasterAudioLevel(bool isRender)
        {
            string device = isRender ? NativeEngine.AudioOutputDevice : NativeEngine.AudioInputDevice;
            int? saved = isRender ? NativeEngine.OutputMasterLevelPercent : NativeEngine.InputMasterLevelPercent;
            Action<string> log = m => wsjtxClient?.DebugOutput("[NativeEngine] " + m);
            if (saved.HasValue)
            {
                AudioEndpointMasterVolume.SetVolume(device, isRender, saved.Value / 100f, log);
                return;
            }
            float? current = AudioEndpointMasterVolume.GetVolume(device, isRender, log);
            if (!current.HasValue) return;
            int pct = Math.Max(0, Math.Min(100, (int)Math.Round(current.Value * 100f)));
            if (isRender) NativeEngine.OutputMasterLevelPercent = pct;
            else NativeEngine.InputMasterLevelPercent = pct;
        }

        // Confirmed live, 2026-08-08: a real crash still happens occasionally (intermittently --
        // reproduced once in ~24s of a session, then not again across an hour-plus of runtime in
        // other sessions), and it's inside the native engine itself, not anything Jimmy's C# side
        // sends it (traced with cmd:7 -- the previously-confirmed crash trigger -- fully removed
        // from the codebase; the crash still happened). Root cause not yet found. Rather than
        // leave the operator stuck with a dead engine (no decoding, no TX) until they notice and
        // manually reopen Options, auto-restart once the message is shown -- "never knowingly lose
        // a valid FT8/FT4 station or QSO opportunity" applies just as much to Jimmy's own crashes
        // as to missed decodes. Capped and backed off so a persistently-crashing engine (a real
        // config problem, not a transient fault) degrades to a clear "stopped trying" message
        // instead of a tight restart loop hammering the audio device/COM port.
        private const int MaxNativeEngineAutoRestartsPerWindow = 5;
        private static readonly TimeSpan NativeEngineAutoRestartWindow = TimeSpan.FromMinutes(5);
        // Extracted (see EngineRestartPolicy.cs's own comment) -- same bounded-retry counting,
        // now independently testable without a Form/Controller instance.
        private readonly EngineRestartPolicy _nativeEngineRestartPolicy =
            new EngineRestartPolicy(MaxNativeEngineAutoRestartsPerWindow, NativeEngineAutoRestartWindow);

        private void OnNativeEngineUnexpectedExit(NativeEngineClient exitedClient)
        {
            if (nativeEngineClient != exitedClient) return;    // superseded by a newer launch already

            if (!_nativeEngineRestartPolicy.RecordAttemptAndShouldRestart(out int attemptNumber))
            {
                // Promoted (2026-08-19, notification-system-consistency pass): the terminal
                // "gave up" moment -- distinct from the per-attempt "restarting (N/M)..."
                // message just below, which stays a routine status line (an automatic recovery
                // is already in progress at that point; nothing yet needs the operator's
                // attention). This one genuinely does: auto-recovery has stopped, and the
                // operator must act. Same "Native engine" ErrorWarningEvent convention as the
                // launch-failure path above.
                wsjtxClient?.Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Error, "Native engine",
                    "stopped unexpectedly -- gave up auto-restarting after repeated crashes. Check Options > Audio and try again."));
                return;
            }

            ShowMessage(Wording.Fill("Msg.EngineRestarting", ("Attempt", attemptNumber.ToString()), ("Max", MaxNativeEngineAutoRestartsPerWindow.ToString())), true);
            var restartTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            restartTimer.Tick += (s, e) =>
            {
                restartTimer.Stop();
                restartTimer.Dispose();
                if (nativeEngineClient == exitedClient) ApplyEngineMode();
            };
            restartTimer.Start();
        }

        // Called (via BeginInvoke, already marshalled to the UI thread) whenever
        // DxSpotWatcher's watch list or any watched call's last-seen data changes. One row per
        // watched call, alphabetical (stable order -- see DxSpotWatcher.Snapshot). Quiet update:
        // no sound, no forced screen-reader announcement, same change-detection + identity-based
        // selection-preservation shape as every other Render* method here.
        // Public wrapper so OptionsDlg can force a re-render after changing the
        // sort order (Spot Watch tab) -- RenderSpotWatchList itself stays private,
        // matching every other Render* method here.
        public void RefreshSpotWatchDisplay() => RenderSpotWatchList();

        private void RenderSpotWatchList()
        {
            // Closing() nulls dxSpotWatcher (and Dispose()s it) while a SafeBeginInvoke(
            // RenderSpotWatchList) queued from DxSpotWatcher's own Updated event (raised on the
            // MQTT background thread) can still be pending -- SafeBeginInvoke guards the form
            // being disposed, but not this field going null between the marshal and the body.
            // A snapshot of the reference is enough: nothing below re-reads the field.
            var watcher = dxSpotWatcher;
            if (watcher == null) return;
            var snapshot = watcher.Snapshot();

            // Snapshot() itself is always alphabetical (a stable base order); apply
            // the user's chosen display sort here, on top of it, so ties (e.g. two
            // calls both "Even") keep a predictable alphabetical secondary order --
            // OrderBy/OrderByDescending are stable sorts.
            IEnumerable<KeyValuePair<string, SpotInfo>> ordered = snapshot;
            switch ((spotWatchSortKey ?? "callsign").ToLowerInvariant())
            {
                case "evenodd":
                    ordered = snapshot.OrderBy(kv => kv.Value == null
                        ? 2 : (DxSpotWatcher.IsEvenPeriod(kv.Value.UtcTime, kv.Value.Mode) ? 0 : 1));
                    break;
                case "snr":
                    ordered = snapshot.OrderByDescending(kv => kv.Value?.Snr ?? int.MinValue);
                    break;
            }

            var items = new List<string>(snapshot.Count);
            var keys = new List<string>(snapshot.Count);
            foreach (var kv in ordered)
            {
                keys.Add(kv.Key);
                items.Add(FormatSpotWatchRow(kv.Key, kv.Value));
            }

            bool changed = spotWatchListBox.Items.Count != items.Count;
            if (!changed)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if ((string)spotWatchListBox.Items[i] != items[i]) { changed = true; break; }
                }
            }
            if (!changed) return;

            bool focused = spotWatchListBox.Focused;
            int prevIdx = focused ? spotWatchListBox.SelectedIndex : -1;
            int newIdx = FindPreservedSelectionIndex(_spotWatchKeys, prevIdx, keys);
            _spotWatchKeys = keys;

            spotWatchListBox.BeginUpdate();
            try
            {
                spotWatchListBox.Items.Clear();
                spotWatchListBox.Items.AddRange(items.ToArray());
            }
            finally { spotWatchListBox.EndUpdate(); }
            if (focused && newIdx >= 0 && spotWatchListBox.Items.Count > 0)
                spotWatchListBox.SelectedIndex = newIdx;
        }

        private string FormatSpotWatchRow(string call, SpotInfo spot)
        {
            // Spot Watch is one of the five surfaces "Space callsigns and grids" opts into:
            // the watched call, the spotter's call, and both grids follow the checkbox.
            bool sp = spaceCallsignsAndGrids;
            string dispCall = WsjtxClient.DisplayCallsign(call, sp);
            if (spot == null) return $"{dispCall} -- not yet spotted";

            string spotterCall = WsjtxClient.DisplayCallsign(spot.SpotterCall, sp);
            string spotterGridDisp = WsjtxClient.DisplayGrid(spot.SpotterGrid, sp);
            string fallback = $"{dispCall} -- last spotted {FormatSpotAge(spot.UtcTime)}, {spot.Band} {spot.Mode}, by {spotterCall}" +
                (string.IsNullOrEmpty(spot.SpotterGrid) ? "" : $" ({spotterGridDisp})");

            string country = "";
            if (wsjtxClient?.lookupManager != null && wsjtxClient.lookupManager.Enabled)
            {
                var rec = wsjtxClient.lookupManager.Build(call);
                // QRZ contributes Country as "United States"; Club Log (the fallback when
                // QRZ has no cached data for this call) contributes its own raw entity name,
                // "United States of America", plus a Dxcc entity number QRZ never sets --
                // check both, or a Club Log-sourced record silently fails this test and skips
                // the state substitution below entirely.
                bool isUsa = string.Equals(rec.Country, "United States", StringComparison.OrdinalIgnoreCase)
                             || rec.Dxcc == 291;
                if (isUsa && showUsStateCheckBox.Checked)
                {
                    // Same QRZ-first, grid.dat-fallback priority used everywhere else --
                    // show the actual state instead of just "United States".
                    string gridState = string.IsNullOrEmpty(spot.SenderGrid) ? null : WsjtxClient.GridToUsState(spot.SenderGrid);
                    string state = WsjtxClient.ResolveUsState(rec.State, gridState);
                    country = state != null ? $", {state}" : ", United States";
                }
                else if (!string.IsNullOrEmpty(rec.Country))
                {
                    country = $", {rec.Country}";
                }
            }

            // Spotter's country/state -- sourced entirely offline. Country comes from
            // PSKReporter's own DXCC entity number in the payload (free, authoritative,
            // no lookup needed). State-if-USA tries the FCC ULS database (only if the
            // user has downloaded it) then falls back to the spotter's own grid square;
            // QRZ is deliberately never queried here, since spotters are an unbounded,
            // uncontrolled set of stations worldwide (unlike the small curated watch
            // list the "country" field above resolves).
            string spotterCountry = "";
            if (spot.SpotterDxccEntity.HasValue && wsjtxClient?.lookupManager?.ClubLog != null)
            {
                var entity = wsjtxClient.lookupManager.ClubLog.AllEntities
                    .FirstOrDefault(e => e.Adif == spot.SpotterDxccEntity.Value);
                if (entity != null && !string.IsNullOrEmpty(entity.Name))
                {
                    const int UsaAdif = 291;
                    if (entity.Adif == UsaAdif && showUsStateCheckBox.Checked)
                    {
                        string fccState = wsjtxClient.lookupManager.FccUls.IsEnabled
                            ? wsjtxClient.lookupManager.FccUls.Lookup(spot.SpotterCall)
                            : null;
                        string gridState = string.IsNullOrEmpty(spot.SpotterGrid) ? null : WsjtxClient.GridToUsState(spot.SpotterGrid);
                        string state = !string.IsNullOrEmpty(fccState) ? fccState : gridState;
                        spotterCountry = state != null ? $", {state}" : $", {entity.Name}";
                    }
                    else
                    {
                        spotterCountry = $", {entity.Name}";
                    }
                }
            }

            string frequency = "";
            if (spot.Frequency.HasValue)
            {
                double kHz = spot.Frequency.Value / 1000.0;
                frequency = $", {kHz.ToString("0.0")} kHz";
            }

            var fieldMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "callsign",       dispCall },
                { "age",            $", last spotted {FormatSpotAge(spot.UtcTime)}" },
                { "band",           string.IsNullOrEmpty(spot.Band) ? "" : $", {spot.Band}" },
                { "frequency",      frequency },
                { "mode",           string.IsNullOrEmpty(spot.Mode) ? "" : $", {spot.Mode}" },
                { "evenOdd",        string.IsNullOrEmpty(spot.Mode) ? "" : $", {(DxSpotWatcher.IsEvenPeriod(spot.UtcTime, spot.Mode) ? "Even" : "Odd")}" },
                { "snr",            spot.Snr.HasValue ? $", {spot.Snr.Value.ToString("+#;-#;0")}dB" : "" },
                { "senderGrid",     string.IsNullOrEmpty(spot.SenderGrid) ? "" : $", grid {WsjtxClient.DisplayGrid(spot.SenderGrid, sp)}" },
                { "country",        country },
                { "spottercall",    string.IsNullOrEmpty(spot.SpotterCall) ? "" : $", by {spotterCall}" },
                { "spottercountry", spotterCountry },
                { "spottergrid",    string.IsNullOrEmpty(spot.SpotterGrid) ? "" : $" ({spotterGridDisp})" },
            };

            return RowFormatter.BuildOrderedRow(fieldMap, spotWatchRowOrderFields, fallback);
        }

        // Test-only (JimmyTests, InternalsVisibleTo): SpaceCallsignsAndGridsTests renders a
        // Spot Watch row to prove its callsigns/grids follow "Space callsigns and grids".
        internal string TestFormatSpotWatchRow(string call, SpotInfo spot) => FormatSpotWatchRow(call, spot);

        private static string FormatSpotAge(DateTime utcTime)
        {
            var age = DateTime.UtcNow - utcTime;
            if (age.TotalSeconds < 90) return "just now";
            if (age.TotalMinutes < 90) return $"{(int)age.TotalMinutes} min ago";
            if (age.TotalHours < 36) return $"{(int)age.TotalHours} hr ago";
            return $"{(int)age.TotalDays} days ago";
        }

        private void IncludeHelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"The 'Reply to new calls' section allows you to choose which messages from new callers you want to add to the 'Stations calling' list." +
                $"{nl}{nl}- Select 'CQ' if you want to reply only to CQ messages." +
                $"{nl}- Select 'CQ/grid' if you want to reply only to messages with grid information, allowing you to prioritize calls based on distance or azimuth." +
                $"{nl}- Select 'any' to reply to any message." +
                $"{nl}{nl}Note: The selections here don't affect replies to 'new countries' or 'new countries on band', which are enabled when 'Reply to new DXCC' is selected.");
        }

        private void IgnoreNonDxHelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"When calling 'CQ DX', select 'Ignore non-DX reply' to disable replying to calls to {MyCall()} from continents other than your continent." +
                $"{nl}{nl}This also disables replies to calls not directed to {MyCall()}.");
        }

        private void UseDirectedHelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"To send directed CQs:{nl}" +
                $"- Enter the code(s) for the directed CQs you want to transmit (2 to 4 letters each), separated by spaces." +
                $"{nl}- Don't enter 'DX' here." +
                $"{nl}{nl}The directed CQs will be used in random order." +
                $"{nl}{nl}Example: EU SA OC");
        }

        private void AlertDirectedHelpLabel_Click(object sender, EventArgs e)
        {
            string continent = wsjtxClient.myContinent == null ? "" : $" '{wsjtxClient.myContinent}'";
            ShowHelp($"Enter targets such as POTA SOTA DX." +
                $"{nl}{nl}Matching calls such as CQ POTA are added to the waiting list as Directed CQ calls." +
                $"{nl}{nl}If you enter 'DX', there will be no reply if the caller is on your continent." +
                $"{nl}{nl}There is no need to enter 'DX' or your continent{continent} if you have selected 'DX' and 'CQ/73' at 'Reply to new calls'." +
                $"{nl}{nl}(Note: 'CQ POTA' is an exception to the 'already worked' rule, these calls will allow a reply if you haven't already logged that call in the current mode/band in the current day).");
        }

        private void LogEarlyHelpLabel_Click(object sender, EventArgs e)
        {
            // 2026-12-17 (KC1QXL, KF4CCG): testers read "early" as "before my own 73"; say first what
            // the option never changes.
            ShowHelp($"A contact is always logged as soon as the other station sends RR73 or 73, and your own 73 still goes out after that. This option only decides whether an RRR is enough to log." +
                $"{nl}{nl}To maximize the chance of completed QSOs, consider 'early logging':" +
                $"{nl}{nl}" +
                $"The defining requirement for any QSO is the exchange of call signs and signal reports." +
                $"{nl}Once either party sends an 'RRR' message (and reports have been exchanged), those requirements have been met... a '73' is not necessary for logging the QSO." +
                $"{nl}{nl}Note that the QSO will continue after early logging, completing when 'RR73' or '73' is sent, or '73' is received." +
                $"{nl}{nl}New countries are an exception to early logging. In this case, logging is only after confirmation with a '73' or 'RR73'.");
        }

        private void verLabel2_Click(object sender, EventArgs e)
        {
            string ver = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? string.Empty;
            string command = "https://blindsea.com/jimmy20?v=" + Uri.EscapeDataString(ver);
            try
            {
                // UseShellExecute=true, explicit: on .NET (Core) 5+, Process.Start(string) no
                // longer implies shell execution the way it did on .NET Framework -- without
                // this, launching a URL fails with Win32Exception "The system cannot find the
                // file specified" because it tries to run the literal URL text as a program.
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(command) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not open the update page:{nl}{ex.Message}", "Update Check Failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExcludeHelpLabel_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.UpdateMaxAutoGenEnqueue();
            string continent = wsjtxClient.myContinent == null ? "" : $" '{wsjtxClient.myContinent}'";
            string onBand = $"{bandComboBox.Items[1]}";
            ShowHelp($"{friendlyName} will add up to {wsjtxClient.maxAutoGenEnqueue} calls to the 'Stations calling' list that meet these conditions:" +
                $"{nl}{nl}- The call has not been worked before 'for 1 band' or '{onBand}'." +
                $"{nl}- The call is 'DX' or originated in your continent{continent}." +
                $"{nl}- The received message can be" +
                $"{nl}     * CQ, 73 or RR73 (the best time to reply), or" +
                $"{nl}     * grid information (for distance calculation), or" +
                $"{nl}     * any type (for maximum number of replies)." +
                $"{nl}- The caller is on your Rx time slot (if in 'Call CQ' mode)." +
                $"{nl}- The caller hasn't been replied to more than {wsjtxClient.maxPrevTo} times during this mode / band session." +
                $"{nl}{nl}If you select 'DX', {friendlyName} will reply to calls from continents other than yours." +
                $"{nl}{nl}For example, this is useful in case you've already worked all states/entities on your continent, and only want to reply to calls you haven't worked yet from other continents." +
                $"{nl}{nl}- If you select your continent{continent}, {friendlyName} will reply only to those calls." +
                $"{nl}{nl}For example, this is useful in case you're running QRP, and expect you can't be heard on other continents, and only want to reply to calls from your continent." +
                $"{nl}{nl}Select 'for 1 band' if you want to reply to calls you haven't worked before, but only need new calls on one band. Select '{onBand}' to also reply to calls that you haven't worked before on the current band." +
                $"{nl}{nl}Note: If you have entered 'directed CQs' to reply to, those CQs will be replied to regardless of the 'DX',{continent}, 'from messages', or new 'for 1 band' or '{onBand}' settings here.");
        }

        private void modeHelpLabel_Click(object sender, EventArgs e)
        {
            if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
            ShowHelp(BuildHelpText());
        }

        // The first line of Alt+K help in every window (2026-12-28, Jim): version and build time.
        internal string HelpVersionLine()
        {
            string ver = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? string.Empty;

            // 2026-12-07 (operator): when this build was made, so testers can tell one copy of a
            // version from the next -- the newer of Jimmy Next and its engine, which is built on its own.
            string built = "";
            try
            {
                DateTime t = File.GetLastWriteTime(Assembly.GetExecutingAssembly().Location);
                string engineExe = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "", "Resources", "EngineHost", "jimmy-engine-host.exe");
                if (File.Exists(engineExe) && File.GetLastWriteTime(engineExe) > t) t = File.GetLastWriteTime(engineExe);
                built = ", built " + t.ToString("MMMM d, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { }
            return $"{friendlyName} {ver}{built}";
        }

        // internal (not private): JimmyTests renders this directly to verify "Not assigned"
        // and section coverage (InternalsVisibleTo, see AssemblyInfo.Testing.cs). The command
        // list itself lives in HotkeyHelpReference -- one ordered definition shared with the
        // parity test so a new HotkeyAction cannot be silently missing from Alt+K Help.
        internal string BuildHelpText()
        {
            string K(HotkeyAction a)
            {
                Keys k = hotkeyConfig[a];
                return k == Keys.None ? "Not assigned" : HotkeyConfig.FormatKeysForHelp(k);
            }
            var sb = new System.Text.StringBuilder();
            sb.Append(HelpVersionLine());
            sb.Append($"{nl}{nl}{friendlyName} processes 'QSO's by selecting one of two modes:");
            sb.Append($"{nl}'Call CQ' mode, and 'Listen for calls' mode.");
            sb.Append($"{nl}Stations you haven't worked yet are added to the 'Stations calling' list.");
            sb.Append($"{nl}Stations calling you directly have priority on this list, and are moved to the top.");
            sb.Append($"{nl}{nl}You can leave this window open, for reference, as you run {friendlyName}.");
            sb.Append($"{nl}{nl}Each command shows your current key. 'Not assigned' means no key is set for it yet; you can add one under Options, Hotkeys.");

            foreach (var section in HotkeyHelpReference.Sections)
            {
                sb.Append($"{nl}{nl}{section.Title}:");
                foreach (var item in section.Items)
                    sb.Append($"{nl}{K(item.Action)}: {item.Description}");
                foreach (var extra in section.Js8Lines.Concat(section.ExtraLines))
                    sb.Append($"{nl}{extra}");
            }
            return sb.ToString();
        }

        // Alt+K in the chat or WSPR window (2026-12-24): that window's own keys, then the
        // main-window keys that also work there, each with the operator's current key.
        internal string BuildProtocolHelpText(HotkeyWindow window, string mode = null)
        {
            string K(HotkeyAction a)
            {
                Keys k = hotkeyConfig[a];
                return k == Keys.None ? "Not assigned" : HotkeyConfig.FormatKeysForHelp(k);
            }
            ChatMode chat = ChatModes.ByLabel(mode);   // null: not a chat mode, every key is listed
            string title = window == HotkeyWindow.Wspr ? HotkeyHelpReference.WsprTitle : window == HotkeyWindow.Radio ? "Radio window" : HotkeyHelpReference.ChatTitle;
            var sb = new System.Text.StringBuilder();
            sb.Append(HelpVersionLine());
            sb.Append($"{nl}{(string.IsNullOrEmpty(mode) ? title : mode + " window")} keys.");
            sb.Append($"{nl}Each command shows your current key. You can change them under Options, Hotkeys.");
            if (window == HotkeyWindow.Radio)
                sb.Append($"{nl}{nl}This window:{nl}Tab: Move from Readings, which you can only read, to Radio settings, which you can change, then the buttons and the status line.{nl}Up and Down: Move through the list.{nl}Left and Right: Change the setting, by 1 where it is a percent."
                    + $"{nl}Ctrl+Left and Ctrl+Right: Change a percent by 5."
                    + $"{nl}Space: Turn the setting on or off, or change the VFO. On other lines, hear the current value.{nl}Enter: Choose from a list, or type a value."
                    + $"{nl}Your band keys: Put that band's own frequency and mode back."
                    + $"{nl}Escape: Stop a tune or the antenna tuner; otherwise close the window.");
            foreach (var section in HotkeyHelpReference.Sections)
            {
                if (section.Title != title) continue;
                sb.Append($"{nl}{nl}This window:");
                foreach (var item in section.Items)
                    if (HotkeyHelpReference.ChatKeyWorksIn(item.Action, chat, k => SettingsIni?.Read(k)))
                        sb.Append($"{nl}{K(item.Action)}: {item.Description}");
                if (chat == null || chat == ChatModes.Js8)
                    foreach (var line in section.Js8Lines) sb.Append($"{nl}{line}");
                foreach (var extra in section.ExtraLines)
                    sb.Append($"{nl}{extra}");
            }
            sb.Append($"{nl}{nl}Main window keys that work here:");
            foreach (var section in HotkeyHelpReference.Sections)
                foreach (var item in section.Items)
                {
                    if (HotkeyConfig.WindowOf.ContainsKey(item.Action) || !HotkeyConfig.WorksIn(item.Action, window)) continue;
                    // Add Manual QSO logs the station being worked in a chat window; WSPR has no contacts.
                    if (item.Action == HotkeyAction.AddManualQso && window == HotkeyWindow.Wspr) continue;
                    string what = item.Action == HotkeyAction.NavStatus ? "Read the status box at the top of this window."
                        : item.Action == HotkeyAction.AddManualQso && window == HotkeyWindow.Chat ? "Log a contact with the station you are on, filled in."
                        : item.Description;
                    sb.Append($"{nl}{K(item.Action)}: {what}");
                }
            return sb.ToString();
        }

        public void cqModeButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.TxModeChanged(WsjtxClient.TxModes.CALL_CQ);
            optionsDlg?.UpdateView();
        }

        public void listenModeButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.TxModeChanged(WsjtxClient.TxModes.LISTEN);
            optionsDlg?.UpdateView();
        }

        // Sets the 4-radio from the current txMode (called when mode flips between LISTEN and CALL_CQ)
        public void SyncCqIntentFromMode()
        {
            if (wsjtxClient == null) return;
            if (wsjtxClient.txMode == WsjtxClient.TxModes.LISTEN)
                cqIntentListenButton.Checked = true;
            else
                SyncCqSubtypeRadio();
        }

        // Sets the CQ subtype radio (CQ only / CQ DX only / CQ and CQ DX) from the checkboxes
        private void SyncCqSubtypeRadio()
        {
            bool callCq = callNonDirCqCheckBox.Checked;
            bool callCqDx = callCqDxCheckBox.Checked;
            if (callCq && callCqDx)
                cqIntentCqAndDxButton.Checked = true;
            else if (!callCq && callCqDx)
                cqIntentCqDxOnlyButton.Checked = true;
            else
                cqIntentCqOnlyButton.Checked = true;
        }

        // Called when CQ checkboxes change: only updates CQ subtype radio if a CQ intent is already selected
        public void SyncCqIntentFromCheckboxes()
        {
            if (_suppressIntentSync) return;
            if (!cqIntentListenButton.Checked)
                SyncCqSubtypeRadio();
        }

        // Click handlers for the 4 operating-mode intent radio buttons

        private void cqIntentListenButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;
            listenModeButton_Click(null, null);
        }

        private void cqIntentCqOnlyButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;
            _suppressIntentSync = true;
            callNonDirCqCheckBox.Checked = true;
            callCqDxCheckBox.Checked = false;
            _suppressIntentSync = false;
            optionsDlg?.UpdateView();
        }

        private void cqIntentCqDxOnlyButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;
            _suppressIntentSync = true;
            callCqDxCheckBox.Checked = true;
            callNonDirCqCheckBox.Checked = false;
            _suppressIntentSync = false;
            optionsDlg?.UpdateView();
        }

        private void cqIntentCqAndDxButton_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;
            _suppressIntentSync = true;
            callNonDirCqCheckBox.Checked = true;
            callCqDxCheckBox.Checked = true;
            _suppressIntentSync = false;
            optionsDlg?.UpdateView();
        }

        private void freqCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.WsjtxSettingChanged();
            wsjtxClient.AutoFreqChanged(freqCheckBox.Checked, false);
            optionsDlg?.UpdateView();
        }

        // ini "txFreqMode" -> enum. Unrecognised/empty falls back on the legacy bestOffset
        // flag: box checked = BestFree, box unchecked = Hold (the old unchecked behavior).
        internal static WsjtxClient.TxFreqMode ParseTxFreqMode(string raw, bool bestOffsetFlag)
        {
            if (Enum.TryParse(raw, true, out WsjtxClient.TxFreqMode m) && Enum.IsDefined(typeof(WsjtxClient.TxFreqMode), m))
                return m;
            return bestOffsetFlag ? WsjtxClient.TxFreqMode.BestFree : WsjtxClient.TxFreqMode.Hold;
        }

        // Called by the Options > Transmit "Transmit frequency" radio group. Keeps
        // freqCheckBox.Checked (the internal "best-free analysis active" flag, and its ~20 call
        // sites) in lock-step with the chosen mode, then runs the same settings-changed /
        // AutoFreqChanged path the checkbox used to.
        public void SetTxFreqMode(WsjtxClient.TxFreqMode mode)
        {
            txFreqMode = mode;
            bool wantBest = mode == WsjtxClient.TxFreqMode.BestFree;
            if (freqCheckBox.Checked != wantBest)
            {
                freqCheckBox.Checked = wantBest;   // fires freqCheckBox_CheckedChanged
            }
            else if (formLoaded)
            {
                wsjtxClient.WsjtxSettingChanged();
                wsjtxClient.AutoFreqChanged(freqCheckBox.Checked, false);
            }
            wsjtxClient?.OnTxFreqModeChanged();
            optionsDlg?.UpdateView();
        }

        private void LimitTxHelpLabel_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            string adv = wsjtxClient != null ? $"{nl}{nl}If 'Optimize throughput' is selected, the maximum number of replies and CQs for the current call is automatically adjusted lower than the specified limit (if possible), to help process the call queue faster." : "";
            ShowHelp($"This will limit the number of times the same message is transmitted." +
                $"{nl}{nl}For example, it will limit the number of repeated transmitted replies or CQs for the current call. If there is no response to your reply messages when the limit is reached, the next call in the queue is processed (or if the call queue is empty, CQing (or listening) will resume)." +
                $"{nl}{nl}As the repeat limit is reduced, the number of times a call can be automatically re-added to the call queue is increased, to compensate.{adv}");
        }

        private void optimizeCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (formLoaded) wsjtxClient.TxRepeatChanged();
        }

        private void directedTextBox_KeyPress(object sender, KeyPressEventArgs e)
        {
            e.KeyChar = char.ToUpper(e.KeyChar);
            char c = e.KeyChar;
            if (c == (char)Keys.Back || c == ' ' || (c >= 'A' && c <= 'Z')) return;
            e.Handled = true;
        }

        private void alertTextBox_KeyPress(object sender, KeyPressEventArgs e)
        {
            e.KeyChar = char.ToUpper(e.KeyChar);
            char c = e.KeyChar;
            if (c == (char)Keys.Back || c == ' ' || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return;
            e.Handled = true;
        }

        private void ReplyRR73HelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"Select 'Reply to RR73 msg' if you want to reply '73' to an RR73 message received at the end of a QSO." +
                $"{nl}{nl}'RR73' means:" +
                $"{nl}- 'Signal report received', and" +
                $"{nl}- 'Best regards', and" +
                $"{nl}- 'I'm confident you will see this', so" +
                $"{nl}- 'No further reply requested'." +
                $"{nl}{nl}You can safely skip replying to 'RR73' to speed up the QSO cycle, if conditions allow." +
                $"{nl}{nl}Exceptions:" +
                $"{nl}- If from a new country, RR73 is always replied to with a '73'." +
                $"{nl}- If a Fox/Hound-style (multi-stream) 'RR73' message, no '73' is expected by the caller, so it's not sent.");
        }

        private void PeriodHelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"'Tx period' allows you to select which period you want {friendlyName} to use for transmit when in 'Listen for calls' mode." +
                $"{nl}{nl}If you are using multiple transmitters at your station, you may want for all of them to use the same Tx period, to avoid interference." +
                $"{nl}{nl}Otherwise, the normal selection is 'any'.");
        }

        private void AutoFreqHelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"The Tx audio frequency is automatically set to an unused part of the audio spectrum." +
                $"{nl}{nl}After a period of no replies being received, transmitting is temporarily suspended for one Tx cycle, the received audio is re-sampled, and the best Tx frequency is re-calculated.");
        }

        private void blockHelpLabel_Click(object sender, EventArgs e)
        {
            ShowHelp($"To block replies to a specific call sign:" +
                $"{nl}{nl}If the call sign is in the 'Stations calling' list:" +
                $"{nl}- Hold the 'Ctrl' key down and click on the call sign." +
                $"{nl}{nl}Otherwise," +
                $"{nl}- Enter the call sign in the 'Block any reply' box, with each call sign separated by a space." +
                $"{nl}{nl}Note: If you manually select a blocked call, it will be unblocked to allow replies.");
        }

        private void callAddedCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (formLoaded && callAddedCheckBox.Checked) wsjtxClient.Sounds.PlaySoundEvent(true, soundFile_CallAdded);
        }

        private void exceptTextBox_KeyPress(object sender, KeyPressEventArgs e)
        {
            e.KeyChar = char.ToUpper(e.KeyChar);
            char c = e.KeyChar;
            if (c == (char)Keys.Back || c == ' ' || c == '/' || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return;
            e.Handled = true;
        }

        private void callCqDxCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            ignoreNonDxCheckBox.Enabled = callCqDxCheckBox.Checked;

            if (callDirCqCheckBox.Checked || callNonDirCqCheckBox.Checked || replyDirCqCheckBox.Checked || replyDxCheckBox.Checked || replyLocalCheckBox.Checked)
            {
                if (callCqDxCheckBox.Checked) ignoreNonDxCheckBox.Checked = false;
            }

            ValidateDirCqTextBox();
            if (!callCqDxCheckBox.Checked && !callDirCqCheckBox.Checked && !callNonDirCqCheckBox.Checked)
            {
                callNonDirCqCheckBox.Checked = true;
            }

            optionsDlg?.UpdateView();
            SyncCqIntentFromCheckboxes();

            if (formLoaded) wsjtxClient.WsjtxSettingChanged();
        }

        private void directedTextBox_Leave(object sender, EventArgs e)
        {
            if (directedTextBox.Text == separateBySpaces) return;

            ValidateDirCqTextBox();

            if (directedTextBox.Text == "")
            {
                callDirCqCheckBox.Checked = false;
                return;
            }
        }

        private void ignoreNonDxCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (ignoreNonDxCheckBox.Checked)
            {
                callDirCqCheckBox.Checked = false;
                callNonDirCqCheckBox.Checked = false;
                replyDirCqCheckBox.Checked = false;
                replyLocalCheckBox.Checked = false;
                replyDxCheckBox.Checked = false;
            }
        }

        private void callDirCqCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            directedTextBox.Enabled = callDirCqCheckBox.Checked;
            if (callDirCqCheckBox.Checked && directedTextBox.Text == separateBySpaces)
            {
                ignoreDirectedChange = true;
                directedTextBox.Clear();
                directedTextBox.ForeColor = System.Drawing.Color.Black;
            }
            if (!callDirCqCheckBox.Checked && directedTextBox.Text == "") directedTextBox.Text = separateBySpaces;

            if (callDirCqCheckBox.Checked)
            {
                if (callCqDxCheckBox.Checked) ignoreNonDxCheckBox.Checked = false;
            }
            else
            {
                if (!callCqDxCheckBox.Checked)
                {
                    callNonDirCqCheckBox.Checked = true;
                }
            }
            wsjtxClient.WsjtxSettingChanged();              //resets CQ to not directed

            optionsDlg?.UpdateView();
        }

        private void callNonDirCqCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (callNonDirCqCheckBox.Checked)
            {
                if (callCqDxCheckBox.Checked) ignoreNonDxCheckBox.Checked = false;
            }
            else
            {
                ValidateDirCqTextBox();
                if (!callCqDxCheckBox.Checked && !callDirCqCheckBox.Checked)
                {
                    callNonDirCqCheckBox.Checked = true;
                }
            }
            if (formLoaded) wsjtxClient.WsjtxSettingChanged();              //resets CQ to non-directed

            optionsDlg?.UpdateView();
            SyncCqIntentFromCheckboxes();
        }

        private void alertTextBox_Leave(object sender, EventArgs e)
        {
            ValidateAlertTextBox();
        }

        private void ValidateAlertTextBox()
        {
            if (alertTextBox.Text == separateBySpaces) return;

            var dirArray = alertTextBox.Text.Trim().ToUpper().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string corrText = "";
            string delim = "";
            foreach (string dir in dirArray)
            {
                if (dir.Length >= 2 && dir.Length <= 4 && (!Regex.IsMatch(dir, alphaOnly) || !Regex.IsMatch(dir, numericOnly))) corrText = corrText + delim + dir;
                delim = " ";
            }
            alertTextBox.Text = corrText;
        }

        private void ValidateDirCqTextBox()
        {
            if (directedTextBox.Text == separateBySpaces) return;

            string text = directedTextBox.Text.Replace("*", "");        //obsoleted
            var dirArray = text.Trim().ToUpper().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string corrText = "";
            string delim = "";
            foreach (string dir in dirArray)
            {
                if (dir.Length >= 2 && dir.Length <= 4)
                {
                    corrText = corrText + delim + dir;
                    delim = " ";
                }
            }
            directedTextBox.Text = corrText;

            if (corrText == "") callDirCqCheckBox.Checked = false;
        }

        private void useRR73CheckBox_Click(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.useRR73 = useRR73CheckBox.Checked;
        }

        private void replyLocalCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (replyLocalCheckBox.Checked) ignoreNonDxCheckBox.Checked = false;
            UpdateCqNewOnBand();
            CheckManualSelection();
            optionsDlg?.UpdateView();
        }

        private void CheckManualSelection()
        {
            if (formLoaded && listenModeButton.Checked && !replyDxCheckBox.Checked && !replyLocalCheckBox.Checked && !replyDirCqCheckBox.Checked)
            {
                ShowMsg(Wording.Get("Msg.SelectCallsManually"), true);
            }
        }

        private void replyDxCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (replyDxCheckBox.Checked) ignoreNonDxCheckBox.Checked = false;
            UpdateCqNewOnBand();
            CheckManualSelection();
            optionsDlg?.UpdateView();
        }

        private void Controller_KeyDown(object sender, KeyEventArgs e)
        {
            // Found live, 2026-08-26: none of the branches below ever set e.SuppressKeyPress
            // (or e.Handled), unlike the General Commands hotkeys (dispatched through
            // ProcessCmdKey, which fully consumes the key by returning true) and unlike the
            // list-specific Enter/Space handlers elsewhere in this file, which already do this
            // correctly with the exact same comment. Without it, Windows keeps processing the
            // same keystroke as if Jimmy had never touched it -- confirmed live: Ctrl+A
            // collided with "select all" in whatever text control had focus, and ALT+A (after
            // remapping to test) triggered the OS's own "no matching menu accelerator" beep,
            // since Alt+<letter> combos with nothing consuming them are treated as a menu
            // shortcut lookup. Every matched branch below now suppresses further processing of
            // that keystroke, the same way the rest of this codebase's key handlers already do.
            if (e.Control && e.Shift && e.KeyCode == Keys.O)
            {
                e.SuppressKeyPress = true;
                optionsButton_Click(null, null);
            }

            if (e.Control && e.Shift && e.KeyCode == Keys.D)
            {
                e.SuppressKeyPress = true;
                verLabel_DoubleClick(null, null);
            }

            if (e.KeyData == hotkeyConfig[HotkeyAction.NavStatus])
            {
                e.SuppressKeyPress = true;
                if (!statusText.Focused)
                {
                    statusText.Focus();
                }
                // 2026-09-11 (notification-joining fix): routed through CoordinatedSpeak instead
                // of a raw SendKeys -- see ShowMsg's own comment. The operator explicitly asked to
                // (re-)hear the current status text, so this re-announces whatever is already
                // displayed there. isDeliberateRepeat:true -- pressing this hotkey twice in a row
                // on unchanged text must announce twice, not be silently swallowed by the ordinary
                // 3-second near-duplicate gate.
                BeginInvoke((Action)(() => CoordinatedSpeak(statusText.Text, isDeliberateRepeat: true)));
            }

            //past this point all keys cause tuning to halt

            if (e.KeyData == hotkeyConfig[HotkeyAction.NavLoggedList])
            {
                e.SuppressKeyPress = true;
                if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                logListBox.Focus();
            }

            if (e.KeyData == hotkeyConfig[HotkeyAction.NavLoggedCount])
            {
                // Live-testing finding, 2026-08-21: this used to call loggedLabel.Focus() --
                // Label controls aren't focusable by default (no TabStop), so Focus() silently
                // failed and keyboard focus fell through to whatever the next real Tab stop
                // happened to be ("the buttons"), and only ever worked on the very first press
                // before focus had already drifted away from wherever the operator actually was.
                // A count is a quick, one-shot fact the operator wants read out without being
                // relocated -- unlike NavLoggedList (a real list worth navigating INTO), there's
                // nothing here to interact with afterward. Announces via UI Automation's
                // Notification event (RaiseAccessibleAlert, same mechanism the off-focus
                // important-alert feature uses) instead of moving focus at all. loggedLabel.Text
                // already holds the live "Auto-logged: N" header RenderLoggedList last wrote.
                e.SuppressKeyPress = true;
                if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                RaiseAccessibleAlert(loggedLabel.Text);
            }

            if (e.KeyData == hotkeyConfig[HotkeyAction.NavCallList])
            {
                // Live-testing finding, 2026-08-21: callListBox is the BEGINNER/simple-layout
                // list only -- Advanced Call Layout replaces it with the TX1/TX2/Raw Decodes
                // lists (their own NavAdvTx1/NavAdvTx2/NavAdvRaw hotkeys). callListBox.Visible
                // alone isn't a reliable "beginner mode" gate on its own: it can still be true
                // even with Advanced Call Layout checked, if the operator hasn't individually
                // enabled any of the TX1/TX2/Raw sub-displays -- this hotkey must not fire in
                // that case either, since Advanced Call Layout being on means this window is
                // conceptually not the operator's current one to navigate to.
                if (!advancedCallLayout && callListBox.Visible)
                {
                    e.SuppressKeyPress = true;
                    if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                    callListBox.Focus();
                }
            }

            if (e.KeyData == hotkeyConfig[HotkeyAction.NavPendingCount])
            {
                // Live-testing finding, 2026-08-21: same fix as NavLoggedCount just above (see
                // its own comment) -- replyListLabel.Focus() silently failed (Labels aren't
                // focusable by default) and only ever appeared to work once, before focus had
                // already drifted. Announces the live "Stations calling: N" header text without
                // relocating focus.
                e.SuppressKeyPress = true;
                if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                RaiseAccessibleAlert(replyListLabel.Text);
            }

            if (hotkeyConfig[HotkeyAction.NavAdvTx1] != Keys.None && e.KeyData == hotkeyConfig[HotkeyAction.NavAdvTx1])
            {
                if (advTx1ListBox.Visible)
                {
                    e.SuppressKeyPress = true;
                    if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                    advTx1ListBox.Focus();
                }
            }

            if (hotkeyConfig[HotkeyAction.NavAdvTx2] != Keys.None && e.KeyData == hotkeyConfig[HotkeyAction.NavAdvTx2])
            {
                if (advTx2ListBox.Visible)
                {
                    e.SuppressKeyPress = true;
                    if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                    advTx2ListBox.Focus();
                }
            }

            if (hotkeyConfig[HotkeyAction.NavAdvRaw] != Keys.None && e.KeyData == hotkeyConfig[HotkeyAction.NavAdvRaw])
            {
                if (advRawListBox.Visible)
                {
                    e.SuppressKeyPress = true;
                    if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                    advRawListBox.Focus();
                    if (advRawListBox.Items.Count > 0 && advRawListBox.SelectionMode != SelectionMode.None && advRawListBox.SelectedIndex < 0)
                        advRawListBox.SelectedIndex = 0;
                }
            }

            if (hotkeyConfig[HotkeyAction.NavSpotWatch] != Keys.None && e.KeyData == hotkeyConfig[HotkeyAction.NavSpotWatch])
            {
                if (spotWatchListBox.Visible)
                {
                    e.SuppressKeyPress = true;
                    if (formLoaded && wsjtxClient.ConnectedToWsjtx()) wsjtxClient.HaltTuning();
                    spotWatchListBox.Focus();
                    if (spotWatchListBox.Items.Count > 0 && spotWatchListBox.SelectionMode != SelectionMode.None && spotWatchListBox.SelectedIndex < 0)
                        spotWatchListBox.SelectedIndex = 0;
                }
            }

            if (!formLoaded) return;

            if (e.KeyCode == Keys.Escape)               //halt Tx, return to Listen mode
            {
                e.SuppressKeyPress = true;
                var focused = this.ActiveControl;
                if (wsjtxClient.ConnectedToWsjtx())
                {
                    // Found live, 2026-08-26: "Tx halted" used to be announced unconditionally
                    // on every Escape press, even already in Listen mode with nothing
                    // transmitting -- misleading (there was nothing to halt) and exactly the
                    // kind of redundant announcement this project's own accessibility rules
                    // call out. Captured BEFORE the halt sequence below, which changes these.
                    // The predicate (shared with Alt+H) prefers the fresh engine-snapshot
                    // facts and cross-checks Jimmy's CQ/QSO intent against `txEnabled` so a
                    // stale mirror after a reconnect/completion can't speak -- see
                    // WsjtxClient.HasActiveTxOrCycle. The halt/reset actions themselves stay
                    // fully unconditional (safety net, same as before) -- only the spoken
                    // announcement is gated.
                    bool hadSomethingToHalt = wsjtxClient.HasActiveTxOrCycle;
                    // N4BP live-radio audit -- fix 6: Smart Start while only WAITING has nothing
                    // transmitting, so "Tx halted" would not fire -- confirm the cancel instead.
                    bool smartStartWasActive = wsjtxClient.SmartStartActive;
                    string smartStartTarget = wsjtxClient.SmartStartTarget;

                    // Smart Mode with more than one station (operator, 2026-10-02): the first
                    // Escape stops only the station being worked; the next Escape stops it all.
                    if (wsjtxClient.EscapeOneStation(out string stoppedCall, out string stillWaiting))
                    {
                        wsjtxClient.ResetTxToCq();
                        listenModeButton_Click(null, null);
                        ShowMsg(Wording.Fill("Msg.SmartEscapedOne", ("Call", stoppedCall), ("Calls", stillWaiting)), true);
                    }
                    else
                    {
                        wsjtxClient.AbortContact();         // unconditional: works in both CQ and Listen mode
                        wsjtxClient.ResetTxToCq();
                        listenModeButton_Click(null, null);
                        if (hadSomethingToHalt) ShowMsg(Wording.Get("Msg.TxHalted"), true);
                        else if (smartStartWasActive)
                            ShowMsg(string.IsNullOrEmpty(smartStartTarget) ? Wording.Get("Msg.SmartModeStopped") : Wording.Fill("Msg.SmartModeStoppedFor", ("Call", WsjtxClient.DisplayCallsign(smartStartTarget, spaceCallsignsAndGrids))), true);
                    }
                }
                BeginInvoke((Action)(() =>
                    BeginInvoke((Action)(() => RestoreFocus(focused)))
                ));
            }
        }

        private SmartModeWindow _smartModeWindow;

        private void OpenSmartModeWindow()
        {
            if (wsjtxClient == null) return;
            if (_smartModeWindow == null || _smartModeWindow.IsDisposed)
            {
                _smartModeWindow = new SmartModeWindow(this);
                // A window of its own, like Logbook Center: no Owner (an owned window always sits
                // in front of Jimmy's main window and leaves Alt+Tab), closed with Jimmy on exit.
                _smartModeWindow.FormClosed += (s, e) => _smartModeWindow = null;
                _smartModeWindow.Show();
            }
            else
                _smartModeWindow.Activate();
        }

        // The Smart Mode stations window's row parts, in order (its Row Order button, 2026-10-04).
        internal List<string> SmartWindowRowOrder
        {
            get => ParseRowOrder(iniFile?.Read("smartWindowRowOrder"), SmartModeWindow.DefaultFields)
                   ?? new List<string>(SmartModeWindow.DefaultFields);
            set => iniFile?.Write("smartWindowRowOrder", string.Join(",", value));
        }

        internal List<WsjtxClient.SmartStationRow> SmartStationRows() =>
            wsjtxClient?.SmartStationRows() ?? new List<WsjtxClient.SmartStationRow>();

        // Cancel from the Smart Mode stations window. A station being called is confirmed first:
        // cancelling it stops the transmission at once, as the first Escape does.
        internal void CancelSmartStation(string call, IWin32Window owner)
        {
            if (wsjtxClient == null || string.IsNullOrEmpty(call)) return;
            string shown = WsjtxClient.DisplayCallsign(call, spaceCallsignsAndGrids);
            if (wsjtxClient.SmartStationBeingCalled(call)
                && MessageBox.Show(owner, Wording.Fill("Msg.SmartCancelCallingConfirm", ("Call", shown)),
                       "Smart Mode", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (!wsjtxClient.CancelSmartStation(call, out bool stoppedTx, out string stillWaiting)) return;
            if (stoppedTx)
            {
                wsjtxClient.ResetTxToCq();
                listenModeButton_Click(null, null);
            }
            ShowMsg(string.IsNullOrEmpty(stillWaiting)
                ? Wording.Fill("Msg.SmartModeStoppedFor", ("Call", shown))
                : Wording.Fill("Msg.SmartEscapedOne", ("Call", shown), ("Calls", stillWaiting)), true);
        }

        private void RestoreFocus(Control c)
        {
            if (c != null && !c.IsDisposed && c.IsHandleCreated && c.Visible && c.Enabled && c.CanFocus)
                c.Focus();
        }

        // Parses a comma-separated row-order INI value: ASCII comma, ignoring invalid
        // tokens (not in allowedFields) and duplicates after the first occurrence.
        // Returns null (not an empty list) if nothing valid was found, so callers can
        // tell "not set" from "set to nothing" and fall back to the field's own
        // compiled-in default instead of an empty row.
        public static List<string> ParseRowOrder(string orderStr, IEnumerable<string> allowedFields)
        {
            if (string.IsNullOrWhiteSpace(orderStr)) return null;

            var allowed = new HashSet<string>(allowedFields, StringComparer.OrdinalIgnoreCase);
            var parsed = new List<string>();
            foreach (var tok in orderStr.Split(new char[] { (char)44 }, StringSplitOptions.RemoveEmptyEntries))
            {
                var f = tok.Trim();
                if (f.Length == 0) continue;
                if (!allowed.Contains(f)) continue;
                if (parsed.Exists(s => string.Equals(s, f, StringComparison.OrdinalIgnoreCase))) continue;
                parsed.Add(f);
            }
            return parsed.Count > 0 ? parsed : null;
        }

        private void OpenRowDisplayOrderEditor()
        {
            if (iniFile == null || wsjtxClient == null) return;

            var currentCallWaitingOrder = wsjtxClient.callWaitingRowOrderFields;
            var currentRawDecodeOrder = wsjtxClient.rawDecodeRowOrderFields;
            var currentSpotWatchOrder = spotWatchRowOrderFields;
            // The whole order of each list, unchecked fields included (display only: rows are
            // built from the checked lists above).
            List<string> AllOrder(string key) => (iniFile.Read(key) ?? "").Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            using (var dlg = new RowDisplayOrderDlg(currentCallWaitingOrder, currentRawDecodeOrder, currentSpotWatchOrder, wsjtxClient.debug,
                AllOrder("callWaitingRowOrderAll"), AllOrder("rawDecodeRowOrderAll"), AllOrder("spotWatchRowOrderAll"),
                loggedRowOrderFields, AllOrder("loggedRowOrderAll")))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                iniFile.Write("callWaitingRowOrderAll", string.Join(",", dlg.AllCallWaitingFields));
                iniFile.Write("rawDecodeRowOrderAll", string.Join(",", dlg.AllRawDecodeFields));
                iniFile.Write("spotWatchRowOrderAll", string.Join(",", dlg.AllSpotWatchFields));

                iniFile.Write("callWaitingRowOrder", string.Join(",", dlg.SelectedCallWaitingFields));
                wsjtxClient.callWaitingRowOrderFields = new List<string>(dlg.SelectedCallWaitingFields);

                iniFile.Write("rawDecodeRowOrder", string.Join(",", dlg.SelectedRawDecodeFields));
                wsjtxClient.rawDecodeRowOrderFields = new List<string>(dlg.SelectedRawDecodeFields);

                iniFile.Write("spotWatchRowOrder", string.Join(",", dlg.SelectedSpotWatchFields));
                spotWatchRowOrderFields = new List<string>(dlg.SelectedSpotWatchFields);

                iniFile.Write("loggedRowOrderAll", string.Join(",", dlg.AllLoggedFields));
                iniFile.Write("loggedRowOrder", string.Join(",", dlg.SelectedLoggedFields));
                loggedRowOrderFields = new List<string>(dlg.SelectedLoggedFields);

                wsjtxClient.RefreshCallWaitingRows();
                wsjtxClient.RefreshAdvancedLists();
                RenderSpotWatchList();
                wsjtxClient.RefreshLoggedRows();
            }
        }

        public void ShowHelp(string s)
        {
            helpTimer.Tag = s;
            helpTimer.Start();
        }

        private void helpTimer_Tick(object sender, EventArgs e)
        {
            helpTimer.Stop();
            // Help's own dialog still open (ModalElsewhere): finish it before Help is replaced.
            if (helpDlg != null && ModalElsewhere.BringOpenDialogForward(this, helpDlg)) return;
            _helpReturnFocus = this.ActiveControl;
            if (helpDlg != null) helpDlg.Close();
            helpDlg = new HelpDlg(this, $"{wsjtxClient.pgmName}{helpSuffix}", (string)helpTimer.Tag);
            // No Owner -- see the matching comment on _logbookWindow's Show() call.
            // Show() already activates a freshly-created ownerless window (same pattern as
            // _logbookWindow / _otaSpotsWindow); a redundant Activate() only fired an extra
            // HelpDlg_Activated, part of the Alt+K "version announced ~3 times" pile-up.
            helpDlg.Show();
        }

        private void cqModeButton_CheckedChanged(object sender, EventArgs e)
        {
            SyncCqIntentFromMode();
        }

        private void listenModeButton_CheckedChanged(object sender, EventArgs e)
        {
            SyncCqIntentFromMode();
        }

        private void UpdateCqNewOnBand()
        {
            anyMsgRadioButton.Enabled = cqGridRadioButton.Enabled = cqOnlyRadioButton.Enabled = bandComboBox.Enabled = replyDxCheckBox.Checked || replyLocalCheckBox.Checked;
        }

        private void OpenSortOrderEditor()
        {
            if (iniFile == null || wsjtxClient == null) return;

            // The whole order of each list, unchecked items included (display only: ranking and
            // Alt+N use the checked lists, rankOrder and callingPriorities).
            var allSort = new List<WsjtxClient.RankMethods>();
            foreach (var tok in (iniFile.Read("rankOrderAll") ?? "").Split(','))
                if (RankIdToMethod(tok.Trim(), out var m) && !allSort.Contains(m)) allSort.Add(m);
            var allCalling = new List<WsjtxClient.CallCategory>();
            foreach (var tok in (iniFile.Read("callingPrioritiesAll") ?? "").Split(','))
                if (System.Enum.TryParse(tok.Trim(), out WsjtxClient.CallCategory c) && !allCalling.Contains(c)) allCalling.Add(c);
            using (var dlg = new RankOrderDlg(
                wsjtxClient.Ranker.rankOrderList,
                wsjtxClient.Ranker.rankBeamMethod,
                wsjtxClient.Ranker.callingEnabled,
                allSort, allCalling))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                iniFile.Write("rankOrderAll",         string.Join(",", dlg.AllSortOrder.Select(m => MethodToRankId(m))));
                iniFile.Write("callingPrioritiesAll", FormatCallingPriorities(dlg.AllCallingOrder));

                wsjtxClient.ApplySortOrder(dlg.SelectedOrder, dlg.SelectedBeam);
                wsjtxClient.ApplyCategoryWeights(dlg.SelectedCategoryWeights);
                wsjtxClient.ApplyCallingPriorities(dlg.SelectedCallingPriorities);
                // "Still Need (worked, unconfirmed)" decides whether a station is labelled Unconf at
                // all (AD9CA, 2026-12-15): re-label the stations already listed when it changes.
                wsjtxClient.RefreshQueuedAwardTags();
                // Found live, 2026-08-10: ApplySortOrder/ApplyCategoryWeights/ApplyCallingPriorities
                // only update the ranking SETTINGS -- none of them re-rank the calls already sitting
                // in the queue, so a new primary sort criterion (e.g. "strongest signal") never
                // visibly reordered anything until enough new decodes trickled in on their own to
                // re-sort it incidentally. SortCallsPublic() already exists for exactly this
                // ("re-rank if LoTW boost changed" is its other, pre-existing call site) -- this
                // dialog just never called it. Confirmed present, unchanged, since before v1.90.9.
                wsjtxClient.SortCallsPublic();

                iniFile.Write("rankOrder",         string.Join(",", dlg.SelectedOrder.Select(m => MethodToRankId(m))));
                iniFile.Write("rankBeam",          dlg.SelectedBeam.HasValue ? MethodToBeamId(dlg.SelectedBeam.Value) : "none");
                iniFile.Write("rankMethod",        wsjtxClient.Ranker.rankMethodIdx.ToString());
                iniFile.Write("categoryWeights",   FormatCategoryWeights(dlg.SelectedCategoryWeights));
                iniFile.Write("callingPriorities", FormatCallingPriorities(dlg.SelectedCallingPriorities));

                optionsDlg?.UpdateView();
            }
        }

        private static List<WsjtxClient.RankMethods> ParseRankOrder(string rankOrderStr, int legacyIdx)
        {
            if (!string.IsNullOrWhiteSpace(rankOrderStr))
            {
                var result = new List<WsjtxClient.RankMethods>();
                foreach (var tok in rankOrderStr.Split(','))
                {
                    WsjtxClient.RankMethods m;
                    if (RankIdToMethod(tok.Trim(), out m) && !result.Contains(m))
                        result.Add(m);
                }
                if (result.Count > 0) return result;
            }
            if (legacyIdx >= (int)WsjtxClient.RankMethods.AZ_NQUAD)
                return new List<WsjtxClient.RankMethods> { WsjtxClient.RankMethods.MOST_RECENT };
            if (Enum.IsDefined(typeof(WsjtxClient.RankMethods), legacyIdx))
                return new List<WsjtxClient.RankMethods> { (WsjtxClient.RankMethods)legacyIdx };
            return new List<WsjtxClient.RankMethods> { WsjtxClient.RankMethods.MOST_RECENT };
        }

        private static WsjtxClient.RankMethods? ParseRankBeam(string rankBeamStr, int legacyIdx)
        {
            if (!string.IsNullOrWhiteSpace(rankBeamStr))
            {
                WsjtxClient.RankMethods? b;
                if (BeamIdToMethod(rankBeamStr.Trim(), out b)) return b;
                return null;
            }
            if (legacyIdx >= (int)WsjtxClient.RankMethods.AZ_NQUAD &&
                Enum.IsDefined(typeof(WsjtxClient.RankMethods), legacyIdx))
                return (WsjtxClient.RankMethods)legacyIdx;
            return null;
        }

        // internal (not private): JimmyTests exercises the rank-id round trip directly
        // (InternalsVisibleTo, see AssemblyInfo.Testing.cs) to prove "most_recent" still loads.
        internal static bool RankIdToMethod(string id, out WsjtxClient.RankMethods method)
        {
            switch (id?.ToLowerInvariant())
            {
                case "call_order":   method = WsjtxClient.RankMethods.CALL_ORDER;   return true;
                case "most_recent":  method = WsjtxClient.RankMethods.MOST_RECENT;  return true;
                case "oldest_first": method = WsjtxClient.RankMethods.OLDEST_FIRST; return true;
                case "dist_near":   method = WsjtxClient.RankMethods.DIST_INCR;   return true;
                case "dist_far":    method = WsjtxClient.RankMethods.DIST_DECR;   return true;
                case "snr_weak":    method = WsjtxClient.RankMethods.SNR_INCR;    return true;
                case "snr_strong":  method = WsjtxClient.RankMethods.SNR_DECR;    return true;
                case "osn_chance":  method = WsjtxClient.RankMethods.SCORE_DECR;  return true;
                default:            method = default;                              return false;
            }
        }

        private static bool BeamIdToMethod(string id, out WsjtxClient.RankMethods? method)
        {
            switch (id?.ToLowerInvariant())
            {
                case "none":  method = null;                                  return true;
                case "az_n":  method = WsjtxClient.RankMethods.AZ_NQUAD;   return true;
                case "az_ne": method = WsjtxClient.RankMethods.AZ_NEQUAD;  return true;
                case "az_e":  method = WsjtxClient.RankMethods.AZ_EQUAD;   return true;
                case "az_se": method = WsjtxClient.RankMethods.AZ_SEQUAD;  return true;
                case "az_s":  method = WsjtxClient.RankMethods.AZ_SQUAD;   return true;
                case "az_sw": method = WsjtxClient.RankMethods.AZ_SWQUAD;  return true;
                case "az_w":  method = WsjtxClient.RankMethods.AZ_WQUAD;   return true;
                case "az_nw": method = WsjtxClient.RankMethods.AZ_NWQUAD;  return true;
                default:      method = null;                                  return false;
            }
        }

        internal static string MethodToRankId(WsjtxClient.RankMethods method)
        {
            switch (method)
            {
                case WsjtxClient.RankMethods.CALL_ORDER:   return "call_order";
                case WsjtxClient.RankMethods.MOST_RECENT:  return "most_recent";
                case WsjtxClient.RankMethods.OLDEST_FIRST: return "oldest_first";
                case WsjtxClient.RankMethods.DIST_INCR:   return "dist_near";
                case WsjtxClient.RankMethods.DIST_DECR:   return "dist_far";
                case WsjtxClient.RankMethods.SNR_INCR:    return "snr_weak";
                case WsjtxClient.RankMethods.SNR_DECR:    return "snr_strong";
                case WsjtxClient.RankMethods.SCORE_DECR:  return "osn_chance";
                default:                                   return "most_recent";
            }
        }

        private static string MethodToBeamId(WsjtxClient.RankMethods method)
        {
            switch (method)
            {
                case WsjtxClient.RankMethods.AZ_NQUAD:  return "az_n";
                case WsjtxClient.RankMethods.AZ_NEQUAD: return "az_ne";
                case WsjtxClient.RankMethods.AZ_EQUAD:  return "az_e";
                case WsjtxClient.RankMethods.AZ_SEQUAD: return "az_se";
                case WsjtxClient.RankMethods.AZ_SQUAD:  return "az_s";
                case WsjtxClient.RankMethods.AZ_SWQUAD: return "az_sw";
                case WsjtxClient.RankMethods.AZ_WQUAD:  return "az_w";
                case WsjtxClient.RankMethods.AZ_NWQUAD: return "az_nw";
                default:                                 return "none";
            }
        }

        // Serialize categoryWeight to a comma-separated string of "CATEGORY=tier" pairs.
        // Order follows the CallCategory enum so it is stable and human-readable.
        private static string FormatCategoryWeights(Dictionary<WsjtxClient.CallCategory, int> weights)
        {
            var parts = new System.Text.StringBuilder();
            foreach (WsjtxClient.CallCategory cat in System.Enum.GetValues(typeof(WsjtxClient.CallCategory)))
            {
                if (parts.Length > 0) parts.Append(',');
                int tier;
                weights.TryGetValue(cat, out tier);
                parts.Append($"{cat}={tier}");
            }
            return parts.ToString();
        }

        // Parse a categoryWeights INI string back into a dictionary.
        // Returns null if the string is absent or malformed; caller falls back to defaults.
        private static Dictionary<WsjtxClient.CallCategory, int> ParseCategoryWeights(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var result = new Dictionary<WsjtxClient.CallCategory, int>();
            foreach (var tok in s.Split(','))
            {
                var kv = tok.Trim().Split('=');
                if (kv.Length != 2) return null;
                WsjtxClient.CallCategory cat;
                int tier;
                if (!System.Enum.TryParse(kv[0].Trim(), out cat)) return null;
                if (!int.TryParse(kv[1].Trim(), out tier) || tier < 0) return null;
                result[cat] = tier;
            }
            return result;
        }

        // True exactly once per ini for the given migration key (then records it), so a
        // Call Filters migration never undoes the operator's later choice on a later start.
        private bool RunCallingMigrationOnce(string key)
        {
            if (iniFile.KeyExists(key)) return false;
            iniFile.Write(key, "True");
            return true;
        }

        // Serialize callingEnabled to a comma-separated string preserving list order.
        private static string FormatCallingPriorities(List<WsjtxClient.CallCategory> enabled)
        {
            if (enabled == null) return string.Empty;
            return string.Join(",", enabled.Select(cat => cat.ToString()));
        }

        // Parse a callingPriorities INI string into an ordered List of enabled categories.
        // INI token order is preserved — that order drives Alt+N category selection.
        // callingStr: new "callingPriorities" key (comma-separated enabled categories in order).
        // legacyDisabledStr: old "categoryDisabled" key used for migration if callingStr absent.
        // Returns default priority order on missing/malformed input.
        private static List<WsjtxClient.CallCategory> ParseCallingPriorities(
            string callingStr, string legacyDisabledStr = null)
        {
            if (!string.IsNullOrWhiteSpace(callingStr))
            {
                var result = new List<WsjtxClient.CallCategory>();
                foreach (var tok in callingStr.Split(','))
                {
                    WsjtxClient.CallCategory cat;
                    if (System.Enum.TryParse(tok.Trim(), out cat) && !result.Contains(cat))
                        result.Add(cat);   // order preserved; DEFAULT (Ordinary CQ) is permitted
                }
                if (result.Count > 0) return result;
            }

            // Migration: if old categoryDisabled exists, derive callingPriorities from it.
            // Enabled categories go in default priority order; disabled ones are excluded.
            if (!string.IsNullOrWhiteSpace(legacyDisabledStr))
            {
                var disabled = new HashSet<WsjtxClient.CallCategory>();
                foreach (var tok in legacyDisabledStr.Split(','))
                {
                    WsjtxClient.CallCategory cat;
                    if (System.Enum.TryParse(tok.Trim(), out cat) && cat != WsjtxClient.CallCategory.DEFAULT)
                        disabled.Add(cat);
                }
                var result = new List<WsjtxClient.CallCategory>();
                foreach (WsjtxClient.CallCategory cat in DefaultCallingOrder)
                {
                    if (!disabled.Contains(cat)) result.Add(cat);
                }
                return result;
            }

            // Default: all non-DEFAULT categories in default priority order.
            return new List<WsjtxClient.CallCategory>(DefaultCallingOrder);
        }

        // Canonical default Alt+N priority order (highest → lowest).
        private static readonly WsjtxClient.CallCategory[] DefaultCallingOrder =
        {
            WsjtxClient.CallCategory.TO_MYCALL,
            WsjtxClient.CallCategory.NEW_COUNTRY_ON_BAND,
            WsjtxClient.CallCategory.NEW_COUNTRY,
            WsjtxClient.CallCategory.WANTED_CQ,
            WsjtxClient.CallCategory.ALWAYS_WANTED,
            WsjtxClient.CallCategory.WAS_NEEDED,
            WsjtxClient.CallCategory.WAS_UNCONFIRMED,
            WsjtxClient.CallCategory.DXCC_UNCONFIRMED,
            WsjtxClient.CallCategory.ZONE_NEEDED,
            WsjtxClient.CallCategory.STILL_NEEDED,
            // STILL_UNCONFIRMED is off for a new configuration (operator, 2026-10-02) -- turned on
            // in Row Order's Call Filters by whoever wants worked-but-unconfirmed stations called.
            WsjtxClient.CallCategory.DEFAULT,
        };

        // wantedCalls is read and written exactly as spotWatchCalls is (a comma-separated list of
        // callsigns, uppercase, trimmed, no duplicates), so it shares that code; the two lists and
        // their settings stay separate.
        private static string FormatWantedCalls(HashSet<string> calls) => FormatSpotWatchCalls(calls);
        private static HashSet<string> ParseWantedCalls(string s) => ParseSpotWatchCalls(s);

        // A tracked Still Need award's Rule Definition file can be deleted out from under
        // it (individually via the Rule Definition Manager, or in bulk via Restore Default
        // Awards) -- RefreshStillNeedCache already no-ops safely when an Id has no matching
        // definition, but nothing previously dropped the stale Id itself, so it would sit
        // in the ini forever and silently resume tracking if that exact Id were ever reused
        // by an unrelated future award. Called after every Rule Definition Manager action
        // (see onImportComplete above), not just Restore Defaults.
        private void PruneStaleActiveAwardRuleIds()
        {
            var liveIds = new HashSet<string>(RuleLibrary.Definitions.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            if (activeAwardRuleIds.RemoveWhere(id => !liveIds.Contains(id)) > 0)
                iniFile?.Write("activeAwardRuleIds", FormatActiveAwardRuleIds(activeAwardRuleIds));
        }

        // Serialize activeAwardRuleIds to a comma-separated list of Rule Definition Ids.
        public static string FormatActiveAwardRuleIds(HashSet<string> ids)
        {
            if (ids == null || ids.Count == 0) return string.Empty;
            var sorted = new List<string>(ids);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join(",", sorted);
        }

        // Parse an activeAwardRuleIds INI string into a HashSet (trimmed, no duplicates).
        public static HashSet<string> ParseActiveAwardRuleIds(string s)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(s)) return result;
            foreach (var tok in s.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string id = tok.Trim();
                if (!string.IsNullOrEmpty(id)) result.Add(id);
            }
            return result;
        }

        // Called by OptionsDlg when the Wanted Calls tab is saved.
        public void ApplyAndSaveWantedCalls(HashSet<string> normalized)
        {
            wsjtxClient.ApplyWantedCalls(normalized);
            if (iniFile != null)
                iniFile.Write("wantedCalls", FormatWantedCalls(normalized));
        }

        // Serialize spotWatchCalls to a comma-separated list of callsigns.
        // Deliberately its own list, separate from wantedCalls, so adding a call here has no
        // effect on call-queue ranking priority -- see project decision, 2026-07-07.
        // Public (unlike FormatWantedCalls) so JimmyTests can cover the round-trip directly --
        // matches the existing FormatActiveAwardRuleIds/ParseActiveAwardRuleIds precedent below.
        public static string FormatSpotWatchCalls(HashSet<string> calls)
        {
            if (calls == null || calls.Count == 0) return string.Empty;
            var sorted = new List<string>(calls);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join(",", sorted);
        }

        // Parse a spotWatchCalls INI string into a HashSet (uppercase, trimmed, no duplicates).
        public static HashSet<string> ParseSpotWatchCalls(string s)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(s)) return result;
            foreach (var tok in s.Split(new char[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string call = tok.Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(call)) result.Add(call);
            }
            return result;
        }

        // Called by OptionsDlg when the Spot Watch tab is saved.
        public void ApplyAndSaveSpotWatchCalls(HashSet<string> normalized)
        {
            wsjtxClient.ApplySpotWatchCalls(normalized);
            if (iniFile != null)
                iniFile.Write("spotWatchCalls", FormatSpotWatchCalls(normalized));
            _ = (dxSpotWatcher?.UpdateWatchList(normalized)); // fire-and-observe -- see UpdateWatchList's own comment
        }

        // Double-click does what Enter does (operator, 2026-12-30). Right-click selects the station
        // and does what Delete does; Ctrl+click blocks it.
        private void callListBox_MouseDown(object sender, MouseEventArgs e)
        {
            if (!formLoaded || callListBox.SelectionMode == SelectionMode.None) return;
            int idx = MouseRows.DoubleClicked(callListBox, e);
            if (idx >= 0)
            {
                int mappedIdx = wsjtxClient.MapNormalListIndex(idx);
                wsjtxClient.NextCall(false, mappedIdx, operatorSelected: true, expectedCall: wsjtxClient.GetCallAtIndex(mappedIdx));
                BeginInvoke(new Action(() => MoveFocusToStatusIfEnabled()));
                return;
            }
            idx = MouseRows.RowAt(callListBox, e);
            if (idx < 0) return;
            if (e.Button == MouseButtons.Right && Control.ModifierKeys != Keys.Control)
            {
                callListBox.SelectedIndex = idx;
                wsjtxClient.EditCallQueue(wsjtxClient.MapNormalListIndex(idx));
            }
            else if (e.Button == MouseButtons.Left && e.Clicks == 1 && Control.ModifierKeys == Keys.Control)
                wsjtxClient.BlockCall(wsjtxClient.MapNormalListIndex(idx));
        }

        private string MyCall()
        {
            return (wsjtxClient == null || wsjtxClient.myCall == null) ? "my call" : wsjtxClient.myCall;
        }

        private void cqOnlyRadioButton_Click(object sender, EventArgs e)
        {
            anyMsgRadioButton.Checked = cqGridRadioButton.Checked = false;
        }

        private void cqGridRadioButton_Click(object sender, EventArgs e)
        {
            anyMsgRadioButton.Checked = cqOnlyRadioButton.Checked = false;
        }

        private void anyMsgRadioButton_Click(object sender, EventArgs e)
        {
            cqGridRadioButton.Checked = cqOnlyRadioButton.Checked = false;
        }

        private void periodComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            wsjtxClient.TxPeriodIdxChanged(periodComboBox.SelectedIndex);
            optionsDlg?.UpdateView();
        }

        private void directedTextBox_TextChanged(object sender, EventArgs e)
        {
            if (ignoreDirectedChange)
            {
                ignoreDirectedChange = false;
                return;           //was cleared initially
            }
            if (directedTextBox.Text == "") callDirCqCheckBox.Checked = false;
            optionsDlg?.UpdateView();
            if (formLoaded) wsjtxClient.WsjtxSettingChanged();
        }

        public void GuideListenMode()
        {
            listenModeButton_Click(null, null);
            periodComboBox.SelectedIndex = (int)WsjtxClient.ListenModeTxPeriods.ANY;
        }

        public void GuideCqMode()
        {
            cqModeButton_Click(null, null);
        }
        public void ToggleDx()
        {
            replyDxCheckBox.Checked = !replyDxCheckBox.Checked;
        }

        public void ToggleLocal()
        {
            replyLocalCheckBox.Checked = !replyLocalCheckBox.Checked;
        }

        public void ToggleActivator()
        {
            ValidateDirCqTextBox();
            if (directedTextBox.Text == separateBySpaces || directedTextBox.Text == "") directedTextBox.Text = " ";
            if (directedTextBox.Text == "POTA" && callDirCqCheckBox.Checked && !callCqDxCheckBox.Checked && !callNonDirCqCheckBox.Checked)
            {
                directedTextBox.Text = directedTextBox.Text = "";
                callDirCqCheckBox.Checked = false;
            }
            else
            {
                directedTextBox.Text = "POTA";
                callDirCqCheckBox.Checked = true;
                callCqDxCheckBox.Checked = callNonDirCqCheckBox.Checked = false;
            }
            ValidateDirCqTextBox();
        }
        public void ToggleHunter()
        {
            bool origState = replyDirCqCheckBox.Checked;
            ValidateAlertTextBox();
            if (alertTextBox.Text == separateBySpaces || alertTextBox.Text == "") alertTextBox.Text = " ";
            if (alertTextBox.Text.Contains("POTA") && replyDirCqCheckBox.Checked)
            {
                alertTextBox.Text = alertTextBox.Text.Replace("POTA", "");
                if (alertTextBox.Text.Length == 0) replyDirCqCheckBox.Checked = false;
            }
            else
            {
                if (!alertTextBox.Text.Contains("POTA")) alertTextBox.Text = $"{alertTextBox.Text} POTA";
                replyDirCqCheckBox.Checked = true;
            }
            ValidateAlertTextBox();
        }

        private void alertTextBox_TextChanged(object sender, EventArgs e)
        {
            optionsDlg?.UpdateView();
        }

        private void rowOrderButton_Click(object sender, EventArgs e)
        {
            OpenRowDisplayOrderEditor();
        }

        private void sortOrderButton_Click(object sender, EventArgs e)
        {
            OpenSortOrderEditor();
        }

        public string[] CallDirCqEntries()
        {
            ValidateDirCqTextBox();
            return directedTextBox.Text.Trim().ToUpper().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public string[] ReplyDirCqEntries()
        {
            ValidateAlertTextBox();
            return alertTextBox.Text.Trim().ToUpper().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private void replyRR73CheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (formLoaded) wsjtxClient.ReplyRR73Changed(replyRR73CheckBox.Checked);
        }

        private void exceptTextBox_TextChanged(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            if (exceptTextBox.Text == separateBySpaces || exceptTextBox.Text.Trim() == "" || ignoreExceptChange) return;
            wsjtxClient.BlockedTextChanged(exceptTextBox.Text);
        }

        public bool ExceptTextBoxRemove(string call)
        {
            if (call == null || !exceptTextBox.Text.Contains(call)) return false;

            exceptTextBox_Enter(null, null);
            exceptTextBox.Text = exceptTextBox.Text.Replace(call, "");      //triggers exceptTextBox_TextChanged()
            exceptTextBox_Leave(null, null);
            return true;
        }

        public void ExceptTextBoxAdd(string call)
        {
            //call known to be non-null
            exceptTextBox_Enter(null, null);
            exceptTextBox.Text = $"{call} {exceptTextBox.Text}";      //triggers exceptTextBox_TextChanged()
            exceptTextBox_Leave(null, null);
        }

        private void exceptTextBox_Enter(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            exceptTextBox.ForeColor = Color.Black;
            if (exceptTextBox.Text == separateBySpaces)
            {
                exceptTextBox.Text = "";
            }
        }

        private void exceptTextBox_Leave(object sender, EventArgs e)
        {
            if (!formLoaded) return;

            exceptTextBox.ForeColor = Color.Black;

            StringBuilder sb = new StringBuilder();
            string sep = "";
            var blockedCalls = exceptTextBox.Text.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList<string>();
            foreach (string call in blockedCalls)
            {
                sb.Append($"{sep}{call}");
                sep = " ";
            }

            ignoreExceptChange = true;
            exceptTextBox.Text = sb.ToString();
            ignoreExceptChange = false;

            if (exceptTextBox.Text == "")
            {
                exceptTextBox.Text = separateBySpaces;
                exceptTextBox.ForeColor = Color.Gray;
            }
        }

        private void callListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (!formLoaded) return;
            if (callListBox.SelectionMode == SelectionMode.None) return;
            if (e.KeyCode != Keys.Space && e.KeyCode != Keys.Enter) return;

            // SuppressKeyPress (not KeyPress's own Handled) is what actually stops the native
            // ListBox from treating Space/Enter as a type-ahead search character -- found live,
            // 2026-08-10: Space in particular always matched nothing (no item starts with a
            // literal space), so the ListBox played the default Windows "no match" beep on every
            // single selection, Handled=true on KeyPress notwithstanding (that only stops
            // WinForms' own OnKeyPress from re-firing; it does not reach back and stop the
            // KeyDown-level default processing that already decided to beep).
            e.SuppressKeyPress = true;
            int idx = callListBox.SelectedIndex;
            int mappedIdx = wsjtxClient.MapNormalListIndex(idx);
            wsjtxClient.NextCall(false, mappedIdx, operatorSelected: true, expectedCall: wsjtxClient.GetCallAtIndex(mappedIdx));
            MoveFocusToStatusIfEnabled();
        }

        // Optional accessibility behavior (Options > General): after selecting a call via
        // Enter/Space in any call list (simple-mode callListBox or the advanced TX1/TX2/Raw
        // lists), move focus to statusText and force NVDA/JAWS to announce the resulting
        // status -- same technique already used by the NavStatus hotkey. Off by default;
        // not everyone wants focus to jump after every selection.
        //
        // sendReadNudge: the SendKeys "{UP}" is what forces the screen reader to speak the
        // resulting status line. It is right for a call selection (which has no spoken
        // confirmation of its own), but it MUST NOT be used from a chorded hotkey whose own
        // modifiers may still be held: SendKeys injects the Up while e.g. Ctrl+Shift are still
        // physically down, so the app's ProcessCmdKey sees Ctrl+Shift+Up and fires whatever
        // THAT is bound to. Confirmed live 2026-09-05: Ctrl+Shift+W (Toggle Station Watch) with
        // this option on injected Ctrl+Shift+Up = TxFreqUp, a transmit-frequency change from a
        // receive-only watch hotkey. The Station Watch path passes false and relies on its own
        // spoken "Watching X" announcement.
        private void MoveFocusToStatusIfEnabled(bool sendReadNudge = true)
        {
            if (!moveFocusToStatusOnCallSelect) return;
            if (!statusText.Focused)
            {
                statusText.Focus();
            }
            // Defence in depth for every caller: never let the injected Up combine with a
            // still-held modifier into a different command. If any modifier is currently down
            // (a chorded hotkey the operator has not released yet), skip the read nudge.
            //
            // 2026-09-11 correction (KF0VZS live-radio audit): every call site of this method
            // (callListBox_KeyDown, AdvTx1/Tx2/RawListBox_KeyDown -- traced exhaustively) is
            // AUTOMATIC FOCUS PLACEMENT performed as part of selecting/starting work on a
            // station, NOT an explicit "repeat/read current status" request the way the NavStatus
            // hotkey is. isDeliberateRepeat WAS being passed true here, which bypassed the
            // near-duplicate gate and force-announced WHATEVER text happened to be sitting in
            // statusText at that exact synchronous instant -- live evidence: at 3:20:23 this fired
            // 95ms before the real Smart Start narration for the very same selection had a chance
            // to land, forcing a stale, unrelated "1 Worked All States - 80m Needed." repeat right
            // before "Waiting to work KF0VZS...". Reverted to the ordinary (default false) path:
            // if the status text has not genuinely changed yet, nothing extra is said; the real
            // narration still announces normally, on its own, once it arrives.
            if (sendReadNudge && (Control.ModifierKeys & (Keys.Control | Keys.Shift | Keys.Alt)) == Keys.None)
                ReadStatusAfterSelection();
        }

        // I1RJP (2026-10-01): reading the box the instant focus lands read the OLD line ("Smart Mode
        // is on, no target") 11 ms after Enter, and the real news ("Waiting to work I1RJP") came
        // 100 ms later -- the selection's own announcement is collected for a moment so related
        // facts join. So the read waits FocusReadDelayMs: if anything was announced meanwhile, that
        // news WAS the answer and nothing more is said; otherwise the (current) box is read.
        internal const int FocusReadDelayMs = 400;
        private System.Windows.Forms.Timer _focusReadTimer;
        private void ReadStatusAfterSelection()
        {
            DateTime announcedBefore = _lastAnnouncedStatusTime;
            _focusReadTimer?.Stop();
            _focusReadTimer?.Dispose();
            _focusReadTimer = new System.Windows.Forms.Timer { Interval = FocusReadDelayMs };
            _focusReadTimer.Tick += (s, e) =>
            {
                var t = (System.Windows.Forms.Timer)s;
                t.Stop();
                t.Dispose();
                if (ReferenceEquals(_focusReadTimer, t)) _focusReadTimer = null;
                if (_lastAnnouncedStatusTime != announcedBefore) return;   // the news already spoke
                CoordinatedSpeak(statusText.Text);
            };
            _focusReadTimer.Start();
        }

        private void statusText_TextChanged(object sender, EventArgs e)
        {

        }

        private void statusText_Enter(object sender, EventArgs e)
        {
            if (statusText.SelectionLength > 0)
            {
                statusText.SelectionStart = 0;
                statusText.SelectionLength = 0;
            }
        }

        private void Controller_Enter(object sender, EventArgs e)
        {
            //tempOnly
            //statusText_Enter(null, null);
            //statusText.Focus();
        }

        private void Controller_Activated(object sender, EventArgs e)
        {
        }

        private void CallListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (!formLoaded) return;

            if (e.Control && e.KeyCode == Keys.C)
            {
                if (callListBox.SelectionMode == SelectionMode.None) return;
                int idx = callListBox.SelectedIndex;
                if (idx < 0) return;
                string call = wsjtxClient.GetCallAtIndex(wsjtxClient.MapNormalListIndex(idx));
                if (call != null)
                {
                    try { Clipboard.SetText(call); }
                    catch { MessageBox.Show("Could not copy callsign to the clipboard.", friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode != Keys.Delete) return;

            int selIdx = callListBox.SelectedIndex;
            wsjtxClient.EditCallQueue(wsjtxClient.MapNormalListIndex(selIdx));
        }

        // Pre-fills the Manual Call dialog on its next open -- overwrite to call
        // someone new, or just hit Enter/OK again to repeat the same call.
        private string _lastManualCall = "";

        private CallCqDlg _callCqDlg;

        // Requested 2026-08-21: Alt+C (HotkeyAction.CallCqMode) starts calling CQ using
        // whichever CQ variant (directed CQ / CQ DX only / CQ and CQ DX, etc.) is currently set
        // in this dialog -- but those settings persist from whatever they were last saved as,
        // possibly from a previous session, and an operator who never opens this dialog in a
        // given Jimmy session has no way to know that. False at every process start (never
        // persisted -- this is a per-SESSION reminder, not a permanent setting); set true the
        // moment the dialog is actually opened (see OpenCallCqDialog below) or once the operator
        // has explicitly been asked and chosen to proceed anyway (see the CallCqMode handler in
        // ProcessCmdKey) -- either way, asked at most once per session.

        // Non-modal (Show(), not ShowDialog()) -- found 2026-07-11: a modal dialog here
        // blocked Alt+Tab back to the main window's status bar entirely, which matters a lot
        // for this one specifically since its own "Find open slot" button kicks off up to a
        // minute of live status updates on the main window. No Owner either, same reasoning
        // as Logbook/Options/Help (see their Show() call sites) -- an owned window is always
        // kept in front of its owner at the Win32 level regardless of modality.
        private void OpenCallCqDialog()
        {
            if (_callCqDlg != null && !_callCqDlg.IsDisposed)
            {
                _callCqDlg.Activate();
                return;
            }
            _callCqDlg = new CallCqDlg(this, wsjtxClient);
            _callCqDlg.FormClosed += (s, e) => _callCqDlg = null;
            _callCqDlg.Show();
        }

        private void OpenSetTxFrequencyDialog()
        {
            using (var dlg = new SetTxFreqDlg(
                wsjtxClient.CurrentTxOffsetHz,
                wsjtxClient.AudioOffsetMinHz,
                wsjtxClient.AudioOffsetMaxHz,
                wsjtxClient.CurrentFreqStepHz))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                wsjtxClient.SetTxFrequencyHz(dlg.Hz);
            }
        }

        private RxTxFreqDlg _rxTxFreqDlg;

        // Item 3 (2026-09-10): the accessible RX/TX Audio Frequency Controls window. Modeless
        // and single-instance -- a second launch (Options > Transmit button, or an operator-
        // assigned hotkey) just brings the existing one forward. No Owner, same pattern as the
        // Help / Logbook / Call CQ windows. The dialog only ever calls the existing
        // Nudge/Set Rx/Tx frequency methods; it holds no radio state of its own.
        internal void OpenRxTxFreqControlsDialog()
        {
            if (_rxTxFreqDlg != null && !_rxTxFreqDlg.IsDisposed)
            {
                _rxTxFreqDlg.Activate();
                return;
            }
            _rxTxFreqDlg = new RxTxFreqDlg(this, wsjtxClient);
            _rxTxFreqDlg.FormClosed += (s, e) => _rxTxFreqDlg = null;
            _rxTxFreqDlg.Show();
        }

        private void OpenManualCallDialog()
        {
            if (!wsjtxClient.ConnectedToWsjtx())
            {
                MessageBox.Show("The radio engine is not connected.", friendlyName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (var dlg = new ManualCallDlg(_lastManualCall, wsjtxClient.lookupManager))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string callsign = dlg.Callsign;
                if (wsjtxClient.IsBlockedCall(callsign))
                {
                    MessageBox.Show($"{callsign} is blocked.", friendlyName,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _lastManualCall = callsign;
                bool started = wsjtxClient.ManualEnqueueCall(callsign);
                if (started)
                    ShowMsg(Wording.Fill("Msg.ManualCallStarted", ("Call", WsjtxClient.DisplayCallsign(callsign, spaceCallsignsAndGrids))), false);
                else
                    // Found live, 2026-08-10: this used to be a silent no-op on failure -- the
                    // operator got zero feedback that anything went wrong, indistinguishable
                    // from Jimmy simply doing nothing.
                    ShowMsg(Wording.Fill("Msg.ManualCallFailed", ("Call", WsjtxClient.DisplayCallsign(callsign, spaceCallsignsAndGrids))), true);
            }
        }

        public void ApplyAdvancedLayout()
        {
            bool show     = advancedCallLayout;
            bool showTx1  = show && advShowTx1;
            bool showTx2  = show && advShowTx2;
            bool showRaw  = show && advShowRaw;
            bool anyAdvList = showTx1 || showTx2 || showRaw;
            bool showSpot   = show && showSpotWatch;

            SuspendLayout();

            // Normal call list is visible only when no advanced list is replacing it
            callListBox.Visible    = !anyAdvList;
            replyListLabel.Visible = !anyAdvList;

            advTx1Label.Visible   = showTx1;
            advTx1ListBox.Visible = showTx1;
            advTx2Label.Visible   = showTx2;
            advTx2ListBox.Visible = showTx2;
            advRawLabel.Visible   = showRaw;
            advRawListBox.Visible = showRaw;

            // Spot Watch requires Advanced Call Layout to be enabled -- gated on both its own
            // flag and advancedCallLayout -- but it shares the same stacked column below the
            // main controls (x=10, full width), so its position/size is computed in the same
            // block as Tx1/Tx2/Raw rather than fighting over the same screen space with an
            // independent layout pass. It never hides callListBox.
            spotWatchLabel.Visible   = showSpot;
            spotWatchListBox.Visible = showSpot;

            // Reposition and resize visible advanced/spot-watch lists so they stack tightly
            // starting just below the last main-control row, with height scaled to count.
            if (anyAdvList || showSpot)
            {
                int startY = AdvancedListStartY();
                int labelH   = AppLook.Px(14);    // approx height of bold 8.25pt label
                int labelGap = AppLook.Px(2);     // gap between label bottom and list top
                int groupGap = AdvancedListGroupGap;
                int listX    = AppLook.Px(10);

                // Lists widen to fill the window, never below today's default 280px.
                int listW = Math.Max(AppLook.Px(280), this.ClientSize.Width - 2 * listX);

                // callListBox is hidden while any advanced list is shown, which would
                // otherwise leave a large blank rectangle where it used to sit. Give the
                // logged-calls list that reclaimed space instead of leaving it empty --
                // restored to its normal narrow, right-pinned spot when back in simple mode.
                //
                // logListX must stay strictly greater than callListBox's own X (it's never
                // moved and stays the leftmost control in this row): JimmyDirectReplay.py's
                // JimmyVerifier (carried over unchanged from the retired JimmyReplay.py)
                // identifies callListBox/logListBox by sorting same-row ListBoxes left-to-right,
                // with no visibility check, so if this ever sorted before callListBox the test
                // harness would silently swap which list it thinks is which.
                int logListX = callListBox.Location.X + 1;
                loggedLabel.Location = new Point(logListX, AppLook.Px(6));
                logListBox.Location  = new Point(logListX, AppLook.Px(24));
                logListBox.Size      = new Size(listW - 1, AppLook.Px(107));
                logListBox.Anchor    = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

                int count = (showTx1 ? 1 : 0) + (showTx2 ? 1 : 0) + (showRaw ? 1 : 0);

                // Spot Watch's own fixed space, reserved up front so TX1/TX2/Raw never expand
                // to consume the whole window and push it off the bottom (it used to get
                // tacked on after the extra-space distribution below, with no space guaranteed).
                int spotWatchH = AppLook.Px(92);
                int spotWatchReserve = showSpot ? (labelH + labelGap + spotWatchH) : 0;

                // Extra vertical room the current window height offers beyond the natural
                // (unstretched) size for however many lists are shown, split evenly between
                // them — grows TX1/TX2/Raw with the window without shrinking below the base sizes.
                int naturalBottom = NaturalAdvancedListsBottom(showTx1, showTx2, showRaw, out int baseListH, out int baseRawH);
                int extra = Math.Max(0, this.Height - (naturalBottom + spotWatchReserve + AppLook.Px(45)));
                int extraPerList = count > 0 ? extra / count : 0;

                int listH = baseListH + extraPerList;
                int rawH  = baseRawH + extraPerList;

                // A window that cannot be as tall as the lists want (larger text on a small
                // screen): every list gives up the same share of its height, down to about
                // two rows, so all of them and Spot Watch stay inside the window.
                int needed = naturalBottom + spotWatchReserve + AppLook.Px(45);
                if (needed > this.Height)
                {
                    int lists = (showTx1 ? baseListH : 0) + (showTx2 ? baseListH : 0) + (showRaw ? baseRawH : 0) + (showSpot ? spotWatchH : 0);
                    int floor = AppLook.RowHeight(advRawListBox.Font) + 4;   // one row at the very least
                    double keep = lists > 0 ? Math.Max(0.0, (lists - (needed - this.Height)) / (double)lists) : 1.0;
                    listH = Math.Max(floor, (int)(baseListH * keep));
                    rawH = Math.Max(floor, (int)(baseRawH * keep));
                    spotWatchH = Math.Max(floor, (int)(spotWatchH * keep));
                }

                int y = startY;
                if (showTx1)
                {
                    advTx1Label.Location   = new Point(listX, y);
                    y += labelH + labelGap;
                    advTx1ListBox.Location = new Point(listX, y);
                    advTx1ListBox.Size     = new Size(listW, listH);
                    y += listH + groupGap;
                }
                if (showTx2)
                {
                    advTx2Label.Location   = new Point(listX, y);
                    y += labelH + labelGap;
                    advTx2ListBox.Location = new Point(listX, y);
                    advTx2ListBox.Size     = new Size(listW, listH);
                    y += listH + groupGap;
                }
                if (showRaw)
                {
                    advRawLabel.Location   = new Point(listX, y);
                    y += labelH + labelGap;
                    advRawListBox.Location = new Point(listX, y);
                    advRawListBox.Size     = new Size(listW, rawH);
                    y += rawH + groupGap;
                }
                if (showSpot)
                {
                    spotWatchLabel.Location   = new Point(listX, y);
                    y += labelH + labelGap;
                    spotWatchListBox.Location = new Point(listX, y);
                    spotWatchListBox.Size     = new Size(listW, spotWatchH);
                }
            }
            else
            {
                // Simple mode: callListBox is visible again, so restore logListBox's
                // normal narrow, right-pinned position beside it.
                // The window's width between its two lists: the Logged list on the right at its
                // usual width, or the share of the width chosen in Options > Appearance (the
                // keyboard way to move the divider between them); the station list has the rest.
                int margin = callListBox.Left;
                int gap    = AppLook.Px(16);
                int room   = this.ClientSize.Width - 2 * margin - gap;
                int logW   = Settings.LoggedListPercent > 0 ? room * Settings.LoggedListPercent / 100 : AppLook.Px(140);
                logW = Math.Max(AppLook.Px(90), Math.Min(logW, room - AppLook.Px(150)));
                int logX = this.ClientSize.Width - margin + 1 - logW;
                callListBox.Anchor   = AnchorStyles.Top | AnchorStyles.Left;
                callListBox.Width    = Math.Max(AppLook.Px(150), logX - gap - margin);
                loggedLabel.Location = new Point(logX, AppLook.Px(6));
                logListBox.Location  = new Point(logX, AppLook.Px(24));
                logListBox.Size      = new Size(logW, AppLook.Px(107));
                logListBox.Anchor    = AnchorStyles.Top | AnchorStyles.Left;
            }

            ResumeLayout(false);

            if (!show)
                wsjtxClient?.UpdateCallListAccessibleName(force: true);

            UpdateDebug();

            if (show && wsjtxClient != null)
                wsjtxClient.RefreshAdvancedLists();
        }

        // Shared alternating-row-color painter, used by callListBox/logListBox/advTx1ListBox/
        // advTx2ListBox/advRawListBox. Purely visual -- item text/accessible behavior is
        // unchanged, so screen readers are unaffected. Reads Font/BackColor/ForeColor live
        // from the control at paint time, so Appearance settings apply with no changes here;
        // AdvListAltRowColor is the one true constant, now settable via ApplyListAppearance().
        private Color AdvListAltRowColor = Color.FromArgb(233, 233, 233);

        // Applies the current Appearance settings to every window. Called once at startup
        // (after Settings.LoadFromIni) and again whenever Options saves. The look itself --
        // theme, text size, row spacing, the list font and colours, and which window gets
        // what -- is AppLook's (AppLook.cs); the five main lists here are its station lists,
        // drawn by AdvListBox_DrawItem below because their rows carry alert colours.
        public void ApplyListAppearance()
        {
            if (!_mainListsMarked)
            {
                _mainListsMarked = true;
                foreach (var lb in new ListBox[] { callListBox, logListBox, advTx1ListBox, advTx2ListBox, advRawListBox })
                    AppLook.MainList(lb, ownPainter: true);
                AppLook.AfterChange(this, () => { AdvListAltRowColor = AppLook.ListAlt; if (formLoaded) ApplyAdvancedLayout(); });
            }
            AppLook.Use(Settings);
            AdvListAltRowColor = AppLook.ListAlt;
        }
        private bool _mainListsMarked;

        // Per-category alert colors (Options > Appearance) only apply to the lists that carry
        // a CallCategory per row -- callListBox/advRawListBox/advTx1ListBox/advTx2ListBox.
        // logListBox has no category concept (logged calls aren't tagged), so it's absent here
        // and always falls through to the plain alternating-row colors below.
        private List<WsjtxClient.CallCategory> CategoriesForList(ListBox lb)
        {
            if (lb == callListBox) return _callQueueCategories;
            if (lb == advRawListBox) return _rawDecodeCategories;
            if (lb == advTx1ListBox) return _tx1Categories;
            if (lb == advTx2ListBox) return _tx2Categories;
            return null;
        }

        private void AdvListBox_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var lb = (ListBox)sender;
            string text = lb.Items[e.Index].ToString();

            var categories = CategoriesForList(lb);
            WsjtxClient.CallCategory category = (categories != null && e.Index < categories.Count)
                ? categories[e.Index] : WsjtxClient.CallCategory.DEFAULT;
            Color? alertBack = null, alertFore = null;
            if (category != WsjtxClient.CallCategory.DEFAULT)
            {
                Settings.AlertBackColors.TryGetValue(category, out alertBack);
                Settings.AlertForeColors.TryGetValue(category, out alertFore);
            }

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            // An alert category's colours as AppLook lets them be drawn: none while Windows
            // high contrast is on, and a text colour that cannot be read on its row is moved.
            Color rowBack = (e.Index % 2 == 0) ? lb.BackColor : AdvListAltRowColor;
            AppLook.AlertColors(alertBack, alertFore, rowBack, lb.ForeColor, out Color backColor, out Color foreColor);
            if (selected) { backColor = SystemColors.Highlight; foreColor = SystemColors.HighlightText; }

            using (var backBrush = new SolidBrush(backColor))
                e.Graphics.FillRectangle(backBrush, e.Bounds);

            TextRenderer.DrawText(e.Graphics, text, lb.Font, e.Bounds, foreColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            e.DrawFocusRectangle();
        }

        private void AdvTx1ListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (!formLoaded) return;

            if (e.Control && e.KeyCode == Keys.C)
            {
                int idx = advTx1ListBox.SelectedIndex;
                if (idx < 0) return;
                string call = wsjtxClient.GetCallAtTx1Index(idx);
                if (call != null)
                {
                    try { Clipboard.SetText(call); }
                    catch { MessageBox.Show("Could not copy callsign.", friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode == Keys.Delete)
            {
                int idx = advTx1ListBox.SelectedIndex;
                if (idx < 0) return;
                int queueIdx = wsjtxClient.GetQueueIndexForTx1(idx);
                if (queueIdx >= 0) wsjtxClient.EditCallQueue(queueIdx);
                return;
            }

            // SuppressKeyPress (not a KeyPress handler's own Handled) is what actually stops the
            // native ListBox from treating Space/Enter as a type-ahead search character -- found
            // live, 2026-08-10: Space in particular always matched nothing (no item starts with a
            // literal space), so the ListBox played the default Windows "no match" beep on every
            // single selection. Folded into this existing KeyDown handler (was a separate
            // KeyPress handler) since SuppressKeyPress must be set here, at KeyDown, to work.
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                int idx = advTx1ListBox.SelectedIndex;
                if (idx < 0) { SayNoStationSelected(advTx1ListBox); return; }   // never the top station instead (NU7I, 2026-10-21)
                wsjtxClient.NextCallFromTx1(idx);
                MoveFocusToStatusIfEnabled();
            }
        }

        private void AdvTx2ListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (!formLoaded) return;

            if (e.Control && e.KeyCode == Keys.C)
            {
                int idx = advTx2ListBox.SelectedIndex;
                if (idx < 0) return;
                string call = wsjtxClient.GetCallAtTx2Index(idx);
                if (call != null)
                {
                    try { Clipboard.SetText(call); }
                    catch { MessageBox.Show("Could not copy callsign.", friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (e.KeyCode == Keys.Delete)
            {
                int idx = advTx2ListBox.SelectedIndex;
                if (idx < 0) return;
                int queueIdx = wsjtxClient.GetQueueIndexForTx2(idx);
                if (queueIdx >= 0) wsjtxClient.EditCallQueue(queueIdx);
                return;
            }

            // SuppressKeyPress (not a KeyPress handler's own Handled) is what actually stops the
            // native ListBox from treating Space/Enter as a type-ahead search character -- found
            // live, 2026-08-10: Space in particular always matched nothing (no item starts with a
            // literal space), so the ListBox played the default Windows "no match" beep on every
            // single selection. Folded into this existing KeyDown handler (was a separate
            // KeyPress handler) since SuppressKeyPress must be set here, at KeyDown, to work.
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                int idx = advTx2ListBox.SelectedIndex;
                if (idx < 0) { SayNoStationSelected(advTx2ListBox); return; }   // never the top station instead (NU7I, 2026-10-21)
                wsjtxClient.NextCallFromTx2(idx);
                MoveFocusToStatusIfEnabled();
            }
        }

        // Enter/Space in a station list with nothing selected calls no one; say so, so the key
        // isn't silently ignored (2026-11-06, after testers missed the old top-station call).
        // Spoken from the list itself: focus stays put and the status box is untouched.
        private static void SayNoStationSelected(ListBox lb)
        {
            try
            {
                lb.AccessibilityObject.RaiseAutomationNotification(
                    System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                    System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent,
                    "No station selected.");
            }
            catch { }   // best effort: a screen reader without UIA notifications hears nothing
        }

        // Double-click on a station in the TX1/TX2/Raw Decodes lists does what Enter does there,
        // so a mouse user can call from them too (operator, 2026-10-01). Right-click in the
        // TX1/TX2 lists selects the station and does what Delete does, as in the main call list.
        // Only on a row.
        private void AdvListBox_MouseDown(object sender, MouseEventArgs e)
        {
            if (!formLoaded) return;
            var lb = (ListBox)sender;
            int idx = MouseRows.DoubleClicked(lb, e);
            if (idx >= 0)
            {
                if (lb == advTx1ListBox) wsjtxClient.NextCallFromTx1(idx);
                else if (lb == advTx2ListBox) wsjtxClient.NextCallFromTx2(idx);
                else if (lb == advRawListBox) wsjtxClient.NextCallFromRawDecode(idx);
                else return;
                BeginInvoke(new Action(() => MoveFocusToStatusIfEnabled()));
                return;
            }
            if (e.Button != MouseButtons.Right || Control.ModifierKeys != Keys.None) return;
            idx = MouseRows.RowAt(lb, e);
            if (idx < 0) return;
            lb.SelectedIndex = idx;
            int queueIdx = lb == advTx1ListBox ? wsjtxClient.GetQueueIndexForTx1(idx)
                : lb == advTx2ListBox ? wsjtxClient.GetQueueIndexForTx2(idx) : -1;
            if (queueIdx >= 0) wsjtxClient.EditCallQueue(queueIdx);
        }

        private void AdvRawListBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (!formLoaded) return;

            if (e.Control && e.KeyCode == Keys.C)
            {
                int idx = advRawListBox.SelectedIndex;
                if (idx < 0) return;
                string text = wsjtxClient.GetRawDecodeCallOrText(idx);
                if (text != null)
                {
                    try { Clipboard.SetText(text); }
                    catch { MessageBox.Show("Could not copy to clipboard.", friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            // SuppressKeyPress (not a KeyPress handler's own Handled) is what actually stops the
            // native ListBox from treating Space/Enter as a type-ahead search character -- found
            // live, 2026-08-10: Space in particular always matched nothing (no item starts with a
            // literal space), so the ListBox played the default Windows "no match" beep on every
            // single selection. Folded into this existing KeyDown handler (was a separate
            // KeyPress handler) since SuppressKeyPress must be set here, at KeyDown, to work.
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                int idx = advRawListBox.SelectedIndex;
                if (idx < 0) { SayNoStationSelected(advRawListBox); return; }
                wsjtxClient.NextCallFromRawDecode(idx);
                MoveFocusToStatusIfEnabled();
            }
        }
    }
}

