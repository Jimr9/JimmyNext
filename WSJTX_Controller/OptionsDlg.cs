using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    public partial class OptionsDlg : Form
    {
        private Color normalFore;
        private Color normalBack;
        private Color highlightFore;
        private Color highlightBack;
        private Color highlightBackDisabled;

        private bool cqButtonEnabled = false;
        private bool activatorEnabled = false;
        private bool hunterEnabled = false;
        private bool cqDxButtonEnabled = false;
        private bool nonDxButtonEnabled = false;
        private bool dxButtonEnabled = false;
        private bool dxccButtonEnabled = false;

        private List<CheckBox> disableList;

        private WsjtxClient wsjtxClient;
        private Controller ctrl;

        // Index into _categoryListBox (2026-08-10, Options accessibility reorg -- replaces the
        // old tabControl1.SelectedIndex jump). Must match "Hotkeys"'s position in the Items list
        // populated in OptionsDlg.Designer.cs's InitializeComponent(). The other four sibling
        // constants that used to live here (AdvUiTabIndex/WantedCallsTabIndex/SpotWatchTabIndex/
        // SoundsTabIndex) were already dead code before this change -- nothing ever read them --
        // so they're not being carried forward.
        private const int HotkeysCategoryIndex = 4;   // 2026-12-21: Smart Mode page added after Transmit
        private System.Windows.Forms.Panel smartModePanel;
        private System.Windows.Forms.Panel rawDecodesPanel, speechPanel;   // 2026-12-22: pages split off Advanced UI and Notifications   // 2026-10-01: Basic (was 0) is now setup's last step

        // Advanced UI tab — controls created dynamically in BuildAdvancedUiTab()
        private System.Windows.Forms.CheckBox advCallLayoutCheckBox;
        private System.Windows.Forms.CheckBox advShowTx1CheckBox;
        private System.Windows.Forms.CheckBox advShowTx2CheckBox;
        private System.Windows.Forms.CheckBox advShowRawCheckBox;
        private System.Windows.Forms.NumericUpDown rawMaxRowsNumeric;
        private System.Windows.Forms.NumericUpDown _maxQueuedCallsNumeric;
        private System.Windows.Forms.CheckBox _clockCheckCheckBox;
        private System.Windows.Forms.CheckBox _logSpaceWeatherCheckBox;
        // Open Spotting Network (2026-12-06), Options > General.
        private System.Windows.Forms.CheckBox _osnTakePartCheckBox;
        private System.Windows.Forms.CheckBox _osnShowScoresCheckBox;
        private System.Windows.Forms.TextBox _osnStatusBox;
        private System.Windows.Forms.Button _osnDeleteButton;
        private System.Windows.Forms.Button _osnFullTextButton;
        private System.Windows.Forms.Button _osnWaitingButton;
        private System.Windows.Forms.TextBox _osnStationBox;
        // "What taking part sends" answered Yes in this dialog (applied as OpenSpotting.Consented on OK).
        private bool _osnConsentYes;
        private bool _osnUnticking;
        private System.Windows.Forms.CheckBox _pathModelFullCheckBox;
        private System.Windows.Forms.ComboBox _distanceUnitsCombo;
        private System.Windows.Forms.NumericUpDown _stationPowerUpDown;
        private System.Windows.Forms.TextBox _antennaTextBox;
        private System.Windows.Forms.ComboBox _antennaKindCombo;
        private System.Windows.Forms.CheckBox _antennaRotatableCheckBox;
        private System.Windows.Forms.NumericUpDown _antennaGainUpDown;
        private System.Windows.Forms.CheckBox _ampInlineCheckBox;
        private static readonly string[] DistanceUnitValues = { DistanceUnits.Auto, DistanceUnits.Miles, DistanceUnits.Kilometers };
        private System.Windows.Forms.NumericUpDown _maxCallQueueAgeNumeric;
        private System.Windows.Forms.CheckBox rawShowCqCheckBox;
        private System.Windows.Forms.CheckBox rawShowDirectedCheckBox;
        private System.Windows.Forms.CheckBox rawShowReportsCheckBox;
        private System.Windows.Forms.CheckBox rawShowRR73CheckBox;
        private System.Windows.Forms.CheckBox rawShow73CheckBox;
        private System.Windows.Forms.CheckBox rawShowPotaCheckBox;
        private System.Windows.Forms.CheckBox rawShowSotaCheckBox;
        private System.Windows.Forms.CheckBox rawShowDxCheckBox;
        private System.Windows.Forms.CheckBox rawShowSnrCheckBox;
        private System.Windows.Forms.CheckBox rawShowGridCheckBox;
        private System.Windows.Forms.CheckBox rawShowCountryCheckBox;
        private System.Windows.Forms.CheckBox rawShowDistAzCheckBox;
        private System.Windows.Forms.CheckBox rawOnlyCallsignsCheckBox;
        private System.Windows.Forms.CheckBox rawOnlyUnworkedCheckBox;
        private System.Windows.Forms.CheckBox rawOnlyRankedCheckBox;
        private System.Windows.Forms.CheckBox rawPriorityTagsCheckBox;
        private System.Windows.Forms.CheckBox rawNewestFirstCheckBox;
        private System.Windows.Forms.CheckBox keepTransmitListDuringTxCheckBox;
        private List<System.Windows.Forms.Control> _advUiDependentControls;

        // Sounds tab state
        private System.Windows.Forms.CheckedListBox _soundsListBox;
        private System.Windows.Forms.TextBox        _soundFilePathTb;
        private System.Windows.Forms.Button          _soundAssignBtn;
        private System.Windows.Forms.Button          _soundTestBtn;
        private System.Windows.Forms.CheckBox _soundsEnabledCb;

        // Lookup / Data tab state
        private System.Windows.Forms.CheckBox        _useLookupDataCb;
        private System.Windows.Forms.CheckBox        _qrzEnabledCb;
        private System.Windows.Forms.TextBox         _qrzUsernameTb;
        private System.Windows.Forms.TextBox         _qrzPasswordTb;
        private System.Windows.Forms.NumericUpDown   _qrzCacheDaysNum;
        private System.Windows.Forms.ComboBox        _qrzPolicyCb;
        private System.Windows.Forms.NumericUpDown   _qrzIntervalNum;
        private System.Windows.Forms.Button          _qrzTestBtn;
        private System.Windows.Forms.TextBox         _qrzStatusLbl;
        private System.Windows.Forms.TextBox         _qrzLogbookApiKeyTb;
        private System.Windows.Forms.CheckBox        _qrzUploadEnabledCb;
        private System.Windows.Forms.CheckBox        _qrzUploadRealtimeCb;
        private System.Windows.Forms.CheckBox        _qrzLogbookAutoSyncCb;
        private System.Windows.Forms.NumericUpDown   _qrzLogbookRefreshDaysNum;
        private System.Windows.Forms.CheckBox        _lotwEnabledCb;
        private System.Windows.Forms.CheckBox        _lotwBoostCb;
        private System.Windows.Forms.Button          _lotwUpdateBtn;
        private System.Windows.Forms.TextBox         _lotwStatusLbl;
        private System.Windows.Forms.CheckBox        _lotwUploadEnabledCb;
        private System.Windows.Forms.TextBox         _lotwLogbookUserTb;
        private System.Windows.Forms.TextBox         _lotwLogbookPassTb;
        private System.Windows.Forms.CheckBox        _lotwLogbookAutoSyncCb;
        private System.Windows.Forms.NumericUpDown   _lotwLogbookRefreshDaysNum;
        private System.Windows.Forms.Button          _clubLogUpdateBtn;
        private System.Windows.Forms.TextBox         _clubLogStatusLbl;
        private System.Windows.Forms.CheckBox        _fccUlsEnabledCb;
        private System.Windows.Forms.Button          _fccUlsUpdateBtn;
        private System.Windows.Forms.TextBox         _fccUlsStatusLbl;
        private System.Windows.Forms.CheckBox        _clubLogUploadEnabledCb;
        private System.Windows.Forms.CheckBox        _clubLogUploadRealtimeCb;
        private System.Windows.Forms.TextBox         _clubLogUploadEmailTb;
        private System.Windows.Forms.TextBox         _clubLogUploadPasswordTb;
        private System.Windows.Forms.TextBox         _clubLogUploadCallsignTb;
        private System.Windows.Forms.CheckBox        _clubLogLogbookAutoSyncCb;
        private System.Windows.Forms.NumericUpDown   _clubLogLogbookRefreshDaysNum;
        private System.Windows.Forms.CheckBox        _hrdLogUploadEnabledCb;
        private System.Windows.Forms.CheckBox        _hrdLogUploadRealtimeCb;
        private System.Windows.Forms.TextBox         _hrdLogUploadCallsignTb;
        private System.Windows.Forms.TextBox         _hrdLogUploadCodeTb;
        private System.Windows.Forms.TextBox         _tqslStationLocationTb;
        private System.Windows.Forms.CheckBox        _eqslUploadEnabledCb;
        private System.Windows.Forms.CheckBox        _eqslUploadRealtimeCb;
        private System.Windows.Forms.TextBox         _eqslUsernameTb;
        private System.Windows.Forms.TextBox         _eqslPasswordTb;
        private System.Windows.Forms.CheckBox        _n3fjpUploadEnabledCb;
        private System.Windows.Forms.TextBox         _n3fjpHostTb;
        private System.Windows.Forms.NumericUpDown   _n3fjpPortNum;
        private System.Windows.Forms.CheckBox        _hamQthEnabledCb;
        private System.Windows.Forms.TextBox         _hamQthUsernameTb;
        private System.Windows.Forms.TextBox         _hamQthPasswordTb;
        private System.Windows.Forms.NumericUpDown   _hamQthCacheDaysNum;
        private System.Windows.Forms.Button          _hamQthTestBtn;
        private System.Windows.Forms.TextBox         _hamQthStatusLbl;
        private System.Windows.Forms.ComboBox        _callsignLookupProviderCb;

        // Fix, 2026-09-14: redesigned Sounds tab -- one CheckedListBox row per event (matching
        // the Stations Available row editor's own list style, RowDisplayOrderDlg's
        // callWaitingListBox) instead of 13 always-visible checkbox+textbox+Browse+Test
        // quintuples. FilePath is mutable (Assign updates it in place) -- the list only ever
        // displays Label via ToString(), so mutating this does not need to touch the
        // CheckedListBox's own Items collection.
        private sealed class SoundListItem
        {
            public string Key;
            public string Label;
            public string FilePath;
            public override string ToString() => Label;
        }

        // Hotkeys tab state
        private Dictionary<HotkeyAction, Keys> _pendingKeys;
        private List<HotkeyAction?>             _listActionMap;
        private HotkeyCaptureBox                _sharedCaptureBox;
        private int                              _lastRealActionIndex = -1;
        private ListBox                         _actionListBox;

        // Wanted Calls tab
        private System.Windows.Forms.TextBox    wantedCallsTextBox;
        private System.Windows.Forms.CheckBox   _wantedCallAnywhereCheckBox;

        // Spot Watch tab
        private System.Windows.Forms.TextBox    spotWatchCallsTextBox;
        private System.Windows.Forms.CheckBox   _showSpotWatchCheckBox;
        private System.Windows.Forms.ComboBox   _spotWatchSortCb;

        // Receive / Auto Reply tab -- 2.0.58 operator continent selector (persisted as a
        // 2-letter code: "" / AF / AN / AS / EU / NA / OC / SA).
        private System.Windows.Forms.ComboBox _myContinentCombo;
        private static readonly string[] _continentDisplay =
            { "Not specified", "Africa", "Antarctica", "Asia", "Europe", "North America", "Oceania", "South America" };
        private static readonly string[] _continentCode = { "", "AF", "AN", "AS", "EU", "NA", "OC", "SA" };

        // General tab
        private System.Windows.Forms.CheckBox pskReporterCheckBox;
        private System.Windows.Forms.CheckBox moveFocusToStatusCheckBox;
        private System.Windows.Forms.CheckBox checkForUpdatesCheckBox;
        private System.Windows.Forms.CheckBox spaceCallsignsAndGridsCheckBox;
        private System.Windows.Forms.CheckBox _displayInZoneCheckBox;
        private System.Windows.Forms.ComboBox _displayZoneCombo;
        private List<(string Id, string Name)> _displayZoneEntries;
        private System.Windows.Forms.CheckBox _smartQsoStartCheckBox;
        private System.Windows.Forms.NumericUpDown _smartStartSilencePeriodsNumeric;
        private System.Windows.Forms.NumericUpDown _smartStartBusyQuietNumeric;
        private System.Windows.Forms.NumericUpDown _smartStartMaxStandbyRoundsNumeric;
        private System.Windows.Forms.NumericUpDown _smartStartTimeLimitMinutesNumeric;
        private System.Windows.Forms.NumericUpDown _smartStartCallsBeforeSwitchNumeric;
        private System.Windows.Forms.NumericUpDown _smartModeStationsNumeric;
        private System.Windows.Forms.CheckBox _smartStartAnnounceAttemptsCheckBox;
        private System.Windows.Forms.NumericUpDown _smartStartAnnounceEveryNumeric;
        private System.Windows.Forms.CheckBox _manualCallAnnounceAttemptsCheckBox;
        private System.Windows.Forms.CheckBox _smartModeForCqPicksCheckBox;
        private System.Windows.Forms.NumericUpDown _otherStationRepliesBeforeYieldingNumeric;
        private System.Windows.Forms.Button _rxTxFreqControlsButton;

        // Appearance tab
        private System.Windows.Forms.ComboBox appearanceThemeCombo;
        private System.Windows.Forms.NumericUpDown appearanceFontSizeNumeric;
        private System.Windows.Forms.Button appearanceBackColorButton;
        private System.Windows.Forms.Button appearanceForeColorButton;
        private System.Windows.Forms.Button appearanceAltRowColorButton;
        private Color _appearanceBackColor;
        private Color _appearanceForeColor;
        private Color _appearanceAltRowColor;

        private System.Windows.Forms.ComboBox _appearanceTextSizeCombo, _appearanceRowSpacingCombo;
        private System.Windows.Forms.NumericUpDown _appearanceLoggedPercentNumeric;
        // Alert category colors (Options > Appearance)
        private System.Windows.Forms.ComboBox alertCategoryCombo;
        private System.Windows.Forms.Button alertForeColorButton;
        private System.Windows.Forms.Button alertBackColorButton;
        private System.Windows.Forms.Button alertClearColorButton;
        private Dictionary<WsjtxClient.CallCategory, Color?> _alertForeColors;
        private Dictionary<WsjtxClient.CallCategory, Color?> _alertBackColors;

        private Dictionary<Control, Control> originalParents = new Dictionary<Control, Control>();
        private Dictionary<Control, Point> originalLocations = new Dictionary<Control, Point>();
        private List<Control> reparentedControls = new List<Control>();

        // Repeat limit / TX watchdog authority split, 2026-08-24: timeoutNumUpDown ("Repeat
        // limit") is a live main-form control -- its own ValueChanged already applies Jimmy's
        // local (attempt-count) enforcement immediately, with no Options-dialog-local staging the
        // way every other tab's fields have. But NativeEngineClient.ComputeAutomaticTxWatchdogMinutes
        // (the engine-side safety-backstop sizing) is startup-CLI-arg-only -- see that method's
        // own comment -- so it only takes effect on the next ApplyEngineMode() restart. Captured
        // here, in the constructor, before the operator can have touched anything this Options
        // session -- SaveRepeatLimitTab (below) compares against the CURRENT value at OK-save time
        // and restarts once, only if it actually changed, same "don't restart on an unrelated tab"
        // discipline SaveRadioTab already established (2026-08-07 finding).
        private readonly decimal _wasRepeatLimit;

        public OptionsDlg(WsjtxClient wsjtxClient, Controller ctrl)
        {
            InitializeComponent();

            this.wsjtxClient = wsjtxClient;
            this.ctrl = ctrl;
            // Null-tolerant (OptionsDlgConstructionTests' own "InitializeComponent alone must not
            // throw, even with ctrl/wsjtxClient null" regression coverage) -- production always
            // passes a real Controller (Controller.cs's own optionsDlg = new OptionsDlg(...)
            // call site), so this only matters for that isolated construction-only test.
            _wasRepeatLimit = ctrl?.timeoutNumUpDown?.Value ?? 0m;

            normalFore = okButton.ForeColor;
            normalBack = okButton.BackColor;
            highlightFore = Color.White;
            highlightBack = Color.Gray;
            highlightBackDisabled = Color.LightGray;

            disableList = new List<CheckBox>
            {
                listenButton, callCqButton,
                cqButton, cqDxButton,
                dxButton, nonDxButton,
                potaButton, hunterButton,
                allButton, recentButton
            };

            // label9's Width must be set explicitly from basicPanel's real client width,
            // refreshed on every resize -- not via Anchor=Right, which an independent runtime
            // check found let it balloon to ~1450px inside an ~830px-wide panel because
            // basicPanel has AutoScroll=true (see label9's own comment in
            // OptionsDlg.Designer.cs). Wrapping happened to still look right at that width by
            // coincidence, not because the box was actually sized correctly.
            void SizeLabel9() => label9.Width = Math.Max(50, basicPanel.ClientSize.Width - label9.Left - 10);
            SizeLabel9();
            basicPanel.Resize += (s, e) => SizeLabel9();
            AppLook.Attach(this);   // the shared look: theme, text size, list colours
            AppLook.RememberBounds(this, "Options");   // opens where it was last closed
        }

        public void UpdateView()
        {
            UpdateAllButtons();
        }

        private void OptionsDlg_Load(object sender, EventArgs e)
        {
            Screen screen = Screen.FromControl(ctrl);
            var workingArea = screen.WorkingArea;

            // MinimumSize is the smaller of the dialog's designed size (today's actual Size,
            // which already includes OS chrome) and what the current screen's usable work
            // area can actually show -- so a normal monitor keeps the tested-good 830x418-ish
            // floor, while a screen too small for that can't leave the dialog stuck bigger
            // than the display itself.
            MinimumSize = new Size(
                Math.Min(Width,  workingArea.Width),
                Math.Min(Height, workingArea.Height));

            // Fit the dialog within the usable work area (not the full monitor Bounds, which
            // would let it land under the taskbar) before centering.
            Size = new Size(
                Math.Min(Width,  workingArea.Width),
                Math.Min(Height, workingArea.Height));
            Location = new Point(
                workingArea.X + Math.Max(0, (workingArea.Width  - Width)  / 2),
                workingArea.Y + Math.Max(0, (workingArea.Height - Height) / 2));

            udpOnTopCheckBox.Checked = ctrl.alwaysOnTop;
            udpDiagLogCheckBox.Checked = wsjtxClient.diagLog;
            BuildGeneralTab();
            BuildTransmitTab();
            BuildHotkeysTab();
            BuildAdvancedUiTab();
            BuildWantedCallsTab();
            BuildSpotWatchTab();
            BuildRadioTab();
            BuildDecodeEngineTab();
            BuildDecodeTab();
            BuildFrequenciesTab();
            BuildNotificationsTab();
            BuildSoundsTab();
            BuildServicesTab();   // Logbooks and Lookups (was Logbook Sync + Lookup Data)
            BuildAppearanceTab();
            BuildStationOperatorTab();
            BuildProfilesTab();
            ReparentControlsToDialog();
            ApplyOptionsLayout();   // 2026-12-21: settings moved to their new pages (OptionsDlg.Layout.cs)

            // Order must match _categoryListBox.Items (OptionsDlg.Designer.cs) and
            // HotkeysCategoryIndex above -- generalPanel first (Basic left the list 2026-10-01). profilesPanel is appended
            // last, matching "Profiles" being appended last in the Designer's own item list --
            // every other category keeps its existing index unchanged.
            // 2026-10-01: basicPanel is no longer an Options page -- it is setup's "Operating" step
            // (EnterSetupMode), every choice on it also set elsewhere.
            var categoryPanels = _categoryPanels = new List<Control> {
                generalPanel, receiveReplyPanel, transmitPanel, smartModePanel, hotkeysPanel,
                advUiPanel, rawDecodesPanel, wantedCallsPanel, spotWatchPanel, spottingNetworksPanel, soundsPanel, radioPanel,
                decodeEnginePanel, decodePanel, frequenciesPanel, notificationsPanel, speechPanel, logbookSyncPanel,
                appearancePanel, stationOperatorPanel, profilesPanel
            };
            AddWsprCategory(categoryPanels);   // WSPR, right after FT Frequencies (Protocols\WSPR\OptionsDlg.Wspr.cs)
            AddChatCategories(categoryPanels); // Chat Frequencies and Chat Modes, after WSPR (Protocols\Chat\OptionsDlg.Chat.cs)
            AddOtherProgramsCategory(categoryPanels);   // output to other programs (OptionsDlg.OtherPrograms.cs)
            AddSupportCategories(categoryPanels);   // Support / Support Helper, when switched on (OptionsDlg.Support.cs)
            CategoryListNav.Wire(_categoryListBox, _categoryDetailHost, categoryPanels);

            // Accessibility fix, 2026-09-17: every NumericUpDown here is a composite control --
            // internally it hosts its own child TextBox (the editable number) plus spin buttons.
            // JAWS was announcing both the NumericUpDown itself ("...edit spin box") AND that
            // internal child ("...Edit") as two separate stops with the same borrowed name (e.g.
            // "SWR halt threshold edit spin box" / "SWR halt threshold Edit" / "2.5"). The child
            // is never an independent Tab stop -- this walks every category panel once, up
            // front, to mark each NumericUpDown's internal TextBox as accessibility-invisible
            // (AccessibleRole.None) so only the composite control itself is announced. Applies
            // to every numeric control in the dialog, not just the ones named in the original
            // report, and needs no changes at each individual NumericUpDown's own construction.
            foreach (var panel in categoryPanels)
                SuppressNumericUpDownChildAccessibility(panel);

            UpdateAllButtons();
            dxccButtonEnabled = false;  // Phase 3: New DXCC exclusive mode removed
            UpdateAllButtons();

            // Accessibility fix, 2026-09-19: initial focus must be on the Categories list
            // itself (JAWS announces "Options categories, Basic, 1 of 18" the instant Alt+O
            // opens this dialog), not on Basic's own content. Load fires before the window is
            // actually shown/activated, so a .Focus() call made here (the previous
            // subtitleLabel.Focus()) is unreliable -- live JAWS testing showed focus landing on
            // _categoryListBox anyway, but only because that call silently failed and
            // WinForms' own post-activation default (lowest TabIndex control) picked
            // _categoryListBox regardless, coincidentally producing the right result for the
            // wrong reason. Doing it explicitly in Shown (which fires once the window is
            // genuinely visible and activated) makes the actual intent reliable instead of
            // accidental.
            this.Shown += (s, e) => _categoryListBox.Focus();
        }

        // Generalizes WireServiceList (below, still used as-is inside Logbook Sync/Lookup Data)
        // to the whole dialog: shows only the item matching _categoryListBox's current
        // selection, hiding the rest. Control instead of GroupBox purely for generality --
        // every one of the 16 top-level items is a plain Panel (basicPanel included: originally
        // a bare TabPage, converted to a Panel here -- confirmed live that WinForms' TabPage
        // throws ArgumentException if reparented to anything other than a real TabControl,
        // despite TabPage technically inheriting from Panel).
        //
        // The mechanism itself now lives in CategoryListNav.Wire (extracted 2026-09-25 once
        // Logbook Center and Contesting each needed their own copy of this same method) --
        // this call site, and this comment's own reasoning, are unchanged.

        // Recursively finds every NumericUpDown under root and marks its internal editable
        // TextBox part as accessibility-invisible. NumericUpDown is a composite Win32 control
        // (an UpDownEdit TextBox plus spin buttons as real child controls); WinForms exposes
        // that internal TextBox as its own separate, independently-named accessible object,
        // which is what let JAWS announce the control twice under one borrowed name. The
        // NumericUpDown's own composite accessible object (name/value/spin-button semantics)
        // is untouched -- only its non-Tab-stop internal child is hidden from the tree.
        private static void SuppressNumericUpDownChildAccessibility(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (child is NumericUpDown nud)
                {
                    foreach (Control nudChild in nud.Controls)
                    {
                        if (nudChild is TextBox)
                            nudChild.AccessibleRole = AccessibleRole.None;
                    }
                }
                SuppressNumericUpDownChildAccessibility(child);
            }
        }

        // ===== GENERAL TAB =====

        // internal (not private): JimmyTests builds this tab directly to check the
        // "Max call-queue age" numeric bounds (InternalsVisibleTo, see AssemblyInfo.Testing.cs)
        // -- same pattern as BuildFrequenciesTab / BuildNotificationsTab.
        internal void BuildGeneralTab()
        {
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);

            pskReporterCheckBox = new System.Windows.Forms.CheckBox
            {
                Text                  = "PSK Reporter Enabled",
                AccessibleName        = "PSK Reporter enabled",
                AutoSize              = true,
                Location              = new System.Drawing.Point(10, 38),
                TabIndex              = 1,
                Checked               = wsjtxClient.usePskReporter,
                Font                  = font,
            };
            generalPanel.Controls.Add(pskReporterCheckBox);

            moveFocusToStatusCheckBox = new System.Windows.Forms.CheckBox
            {
                Text                  = "Move focus to status after selecting a call",
                AccessibleName        = "Move focus to status after selecting a call",
                AutoSize              = true,
                Location              = new System.Drawing.Point(10, 62),
                TabIndex              = 2,
                Checked               = ctrl.moveFocusToStatusOnCallSelect,
                Font                  = font,
            };
            generalPanel.Controls.Add(moveFocusToStatusCheckBox);

            var maxCallQueueAgeLabel = new System.Windows.Forms.Label
            {
                Text     = "Max call-queue age (periods):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 90),
                Font     = font,
                TabStop  = false
            };
            generalPanel.Controls.Add(maxCallQueueAgeLabel);

            _maxCallQueueAgeNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName        = "Max call-queue age in periods",
                Location              = new System.Drawing.Point(210, 87),
                Size                  = new System.Drawing.Size(70, 20),
                TabIndex              = 3,
                // Floor lowered 4 -> 1 (2026-09-09): "1 period" means drop a station the moment
                // one full receive period passes with no fresh qualifying decode. Age/expiry
                // uses the authoritative last-heard, so a station still being heard is never
                // pruned. Default stays 16.
                Minimum               = 1,
                Maximum               = 200,
                Value                 = Math.Max(1, Math.Min(200, ctrl.maxCallQueueAgePeriods)),
                Font                  = font,
            };
            generalPanel.Controls.Add(_maxCallQueueAgeNumeric);

            // Live-testing finding, 2026-08-21: moved here from the Advanced UI tab's "Advanced
            // Call Layout" group, where it was inaccessible/disabled to a beginner-mode operator
            // despite governing the same call queue their own simple list displays -- see
            // BuildAdvancedUiTab's own comment. Default matches ctrl.maxQueuedCallsBase's own
            // field default (5).
            var maxQueuedLabel = new System.Windows.Forms.Label
            {
                Text     = "Max calls shown in the list:",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 168),
                Font     = font,
                TabStop  = false
            };
            generalPanel.Controls.Add(maxQueuedLabel);

            _maxQueuedCallsNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Max calls shown in the list",
                Location       = new System.Drawing.Point(210, 165),
                Size           = new System.Drawing.Size(70, 20),
                TabIndex       = 6,
                Minimum        = 4,
                Maximum        = 100,
                Value          = Math.Max(4, Math.Min(100, ctrl.maxQueuedCallsBase)),
                Font           = font,
            };
            generalPanel.Controls.Add(_maxQueuedCallsNumeric);

            checkForUpdatesCheckBox = new System.Windows.Forms.CheckBox
            {
                Text                  = "Check for updates on startup",
                AccessibleName        = "Check for updates on startup",
                AutoSize              = true,
                Location              = new System.Drawing.Point(10, 115),
                TabIndex              = 4,
                Checked               = ctrl.checkForUpdatesOnStartup,
                Font                  = font,
            };
            generalPanel.Controls.Add(checkForUpdatesCheckBox);

            // Presentation-only: spaces callsign and grid characters ("K B 0 U Z T", "E N 34")
            // for screen readers at the display/speech sites that already use Spacify() /
            // SpacifyPayload(). Default checked (preserves current behavior).
            spaceCallsignsAndGridsCheckBox = new System.Windows.Forms.CheckBox
            {
                Text                  = "Space callsigns and grids",
                AccessibleName        = "Space callsigns and grids",
                AutoSize              = true,
                Location              = new System.Drawing.Point(10, 140),
                TabIndex              = 5,
                Checked               = ctrl.spaceCallsignsAndGrids,
                Font                  = font,
            };
            generalPanel.Controls.Add(spaceCallsignsAndGridsCheckBox);

            // 2026-09-28: Nexus's own internet time check (Settings.clock_check). On: Nexus
            // measures the PC clock against time servers and corrects TX / decode timing by it.
            // Applied to the running engine (Controller.TryApplyClockCheckLive), 2026-09-29.
            _clockCheckCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Check clock with internet time servers",
                AccessibleName = "Check clock with internet time servers",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 193),
                TabIndex       = 7,
                Checked        = ctrl.NativeEngine.ClockCheck,
                Font           = font,
            };
            generalPanel.Controls.Add(_clockCheckCheckBox);

            // 2026-10-05: off by default -- displays stay UTC. The zone itself is picked on the
            // Station & Operator page. Display only; logged times, ADIF and Cabrillo stay UTC.
            _displayInZoneCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Display dates and times in my selected time zone",
                AccessibleName = "Display dates and times in my selected time zone",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 218),
                TabIndex       = 8,
                Checked        = ctrl.displayInSelectedTimeZone,
                Font           = font,
            };
            generalPanel.Controls.Add(_displayInZoneCheckBox);

            // 2026-11-09: Nexus's own Settings.log_space_weather -- the solar flux, K index and
            // (once NOAA has issued it) the day's A index saved with each new contact.
            _logSpaceWeatherCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Save space weather with each contact",
                AccessibleName = "Save space weather with each contact",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 243),
                TabIndex       = 9,
                Checked        = ctrl.NativeEngine.LogSpaceWeather,
                Font           = font,
            };
            generalPanel.Controls.Add(_logSpaceWeatherCheckBox);

            // 2026-11-09: which of Nexus's path models Path to Selected Station uses.
            _pathModelFullCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Path prediction uses the full ITU model, with long path",
                AccessibleName = "Path prediction uses the full ITU model",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 268),
                TabIndex       = 10,
                Checked        = ctrl.pathModelFull,
                Font           = font,
            };
            generalPanel.Controls.Add(_pathModelFullCheckBox);

            // 2026-11-12 (GitHub #3): miles or kilometers in every list and announcement that
            // gives a distance. Automatic follows the Windows region, as Nexus does.
            generalPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text     = "Distance units:",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 296),
                Font     = font,
                TabStop  = false
            });
            _distanceUnitsCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle  = System.Windows.Forms.ComboBoxStyle.DropDownList,
                AccessibleName = "Distance units",
                Location       = new System.Drawing.Point(130, 293),
                Size           = new System.Drawing.Size(240, 21),
                TabIndex       = 11,
                Font           = font,
            };
            _distanceUnitsCombo.Items.AddRange(new object[] { "Automatic (from Windows region)", "Miles", "Kilometers" });
            _distanceUnitsCombo.SelectedIndex = Math.Max(0, Array.IndexOf(DistanceUnitValues, ctrl.distanceUnits));
            generalPanel.Controls.Add(_distanceUnitsCombo);

            // 2026-11-22: Nexus's Settings.station_power_w and (1.25, #534) "an amplifier Nexus
            // can't read is inline: log my Station power". The power is logged when the radio
            // reports none; with the box ticked it is logged in place of the radio's figure,
            // which behind an amplifier is only the drive. Logging only: transmit is untouched.
            generalPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text     = "Station power (W):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 324),
                Font     = font,
                TabStop  = false
            });
            _stationPowerUpDown = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Station power in watts, 0 for not set",
                Location       = new System.Drawing.Point(130, 321),
                Size           = new System.Drawing.Size(80, 21),
                Minimum        = 0,
                Maximum        = 2000,
                Value          = Math.Max(0, Math.Min(2000, ctrl.NativeEngine.StationPowerW)),
                TabIndex       = 12,
                Font           = font,
            };
            generalPanel.Controls.Add(_stationPowerUpDown);
            _ampInlineCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "An amplifier is inline: log my station power, not the radio's",
                AccessibleName = "Amplifier inline: log station power",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 350),
                TabIndex       = 13,
                Checked        = ctrl.NativeEngine.LogStationPowerWithAmp,
                Font           = font,
            };
            generalPanel.Controls.Add(_ampInlineCheckBox);

            // 2026-12-10: the profile's antenna, as a Nexus station profile holds it. The
            // description is logged as MY_ANTENNA on each new contact; with the type, the beam and
            // the gain it goes with the Open Spotting Network's station details while taking part.
            generalPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Antenna:", AutoSize = true, Location = new System.Drawing.Point(10, 380), Font = font, TabStop = false,
            });
            _antennaTextBox = new System.Windows.Forms.TextBox
            {
                AccessibleName        = "Antenna",
                AccessibleDescription = "Describe it in your own words, for example EFHW at 30 feet. Logged with each contact.",
                Location              = new System.Drawing.Point(130, 377),
                Size                  = new System.Drawing.Size(300, 21),
                MaxLength             = 200,
                Text                  = ctrl.NativeEngine.Antenna ?? "",
                TabIndex              = 14,
                Font                  = font,
            };
            generalPanel.Controls.Add(_antennaTextBox);
            generalPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Antenna type:", AutoSize = true, Location = new System.Drawing.Point(10, 408), Font = font, TabStop = false,
            });
            _antennaKindCombo = new System.Windows.Forms.ComboBox
            {
                AccessibleName        = "Antenna type",
                AccessibleDescription = "Not chosen: worked out from your description.",
                DropDownStyle         = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location              = new System.Drawing.Point(130, 405),
                Size                  = new System.Drawing.Size(160, 21),
                TabIndex              = 15,
                Font                  = font,
            };
            _antennaKindCombo.Items.Add("Not chosen");
            foreach (var k in NativeEngineSettings.AntennaKinds) _antennaKindCombo.Items.Add(k.Name);
            _antennaKindCombo.SelectedIndex = 1 + Array.FindIndex(NativeEngineSettings.AntennaKinds, k => k.Kind == ctrl.NativeEngine.AntennaKind);
            generalPanel.Controls.Add(_antennaKindCombo);
            _antennaRotatableCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "The beam can be turned",
                AccessibleName = "The beam can be turned",
                AccessibleDescription = "For a beam on a rotator.",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 432),
                TabIndex       = 16,
                Checked        = ctrl.NativeEngine.AntennaRotatable,
                Font           = font,
            };
            generalPanel.Controls.Add(_antennaRotatableCheckBox);
            generalPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Antenna gain (dBi):", AutoSize = true, Location = new System.Drawing.Point(10, 459), Font = font, TabStop = false,
            });
            _antennaGainUpDown = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Antenna gain in dBi, 0 for not set",
                Location       = new System.Drawing.Point(130, 456),
                Size           = new System.Drawing.Size(80, 21),
                Minimum        = -30,
                Maximum        = 40,
                DecimalPlaces  = 1,
                Increment      = 0.5m,
                Value          = (decimal)Math.Max(-30, Math.Min(40, ctrl.NativeEngine.AntennaGainDbi)),
                TabIndex       = 17,
                Font           = font,
            };
            generalPanel.Controls.Add(_antennaGainUpDown);

            // 2026-12-06: the Open Spotting Network (Nexus 1.26), both off by default. What is sent
            // and when is Nexus's own rule (EngineHost osn_host.rs); the description says it once.
            _osnTakePartCheckBox = new System.Windows.Forms.CheckBox
            {
                // 2026-12-10: Nexus 1.26.1's name and short description. Turning either switch on
                // the first time asks "What taking part sends" (OsnTextDlg); only Yes turns it on.
                Text           = "Share how my calls end (Open Spotting Network)",
                AccessibleName = "Share how my calls end",
                AccessibleDescription = "About once a minute asks the server for scores, and the server keeps its reply; after each station "
                                      + "you call at least twice, sends one record of how the call ended. Nothing during a contest.",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 484),
                TabIndex       = 18,
                Checked        = OpenSpotting.TakePart,
                Font           = font,
            };
            generalPanel.Controls.Add(_osnTakePartCheckBox);
            _osnShowScoresCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Show contact chance scores",
                AccessibleName = "Show contact chance scores",
                AccessibleDescription = "Also sends your callsign, grid, band, mode and the calls you decode about once a minute. "
                                      + "Adds Contact chance to Row Display Order and Best contact chance first to the sort order. "
                                      + "Most stations show no score for now.",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 508),
                TabIndex       = 19,
                Checked        = OpenSpotting.ShowScores,
                Font           = font,
            };
            generalPanel.Controls.Add(_osnShowScoresCheckBox);
            _osnStatusBox = new System.Windows.Forms.TextBox
            {
                AccessibleName = "Open Spotting Network status",
                ReadOnly       = true,
                TabStop        = true,
                Location       = new System.Drawing.Point(10, 534),
                Size           = new System.Drawing.Size(420, 20),
                TabIndex       = 20,
                Font           = font,
                Text           = "Off",
            };
            generalPanel.Controls.Add(_osnStatusBox);
            _osnDeleteButton = new System.Windows.Forms.Button
            {
                Text           = "Delete unsent records",
                AccessibleName = "Delete unsent records",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 560),
                TabIndex       = 21,
                Font           = font,
            };
            _osnDeleteButton.Click += OsnDeleteButton_Click;
            generalPanel.Controls.Add(_osnDeleteButton);
            // 2026-12-10, as Nexus 1.26.1's Settings page: the full text, the records waiting
            // exactly as they will be sent, and the station details that go with them.
            _osnFullTextButton = new System.Windows.Forms.Button
            {
                Text           = "What is sent and kept",
                AccessibleName = "What is sent and kept",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 588),
                TabIndex       = 22,
                Font           = font,
            };
            _osnFullTextButton.Click += (s, e) => OsnTextDlg.ShowText(this, "What is sent and kept",
                "Everything the Open Spotting Network is sent and keeps, in full.", OpenSpotting.FullText);
            generalPanel.Controls.Add(_osnFullTextButton);
            _osnWaitingButton = new System.Windows.Forms.Button
            {
                Text           = "Waiting to be sent",
                AccessibleName = "Waiting to be sent",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 616),
                TabIndex       = 23,
                Font           = font,
            };
            _osnWaitingButton.Click += OsnWaitingButton_Click;
            generalPanel.Controls.Add(_osnWaitingButton);
            _osnStationBox = new System.Windows.Forms.TextBox
            {
                AccessibleName = "Station details sent",
                AccessibleDescription = "From Station power and the antenna above, sent while Share how my calls end is on.",
                ReadOnly       = true,
                TabStop        = true,
                Location       = new System.Drawing.Point(10, 646),
                Size           = new System.Drawing.Size(420, 20),
                TabIndex       = 24,
                Font           = font,
                Text           = "",
            };
            generalPanel.Controls.Add(_osnStationBox);
            _osnTakePartCheckBox.CheckedChanged += OsnSwitch_CheckedChanged;
            _osnShowScoresCheckBox.CheckedChanged += OsnSwitch_CheckedChanged;
            RefreshOsnStatus();

            // The tab is now taller than the dialog at larger text sizes: scroll rather than clip,
            // as receiveReplyPanel does.
            generalPanel.AutoScroll = true;

            // "Announce important notifications when focus is elsewhere" moved to
            // Options > Notifications > Global speech behaviour (2026-09-04) so all automatic-
            // speech behaviour is configured in one place. Same Controller setting / INI key.

            // Smart QSO Start controls moved to Options > Transmit (2.0.64) -- it governs when an
            // Enter selection turns into a transmission, so it belongs with the other transmit
            // controls. Built by BuildTransmitTab(); persisted keys (smartQsoStartEnabled /
            // smartStartSilencePeriods) are unchanged -- placement only, no settings migration.
        }

        // ===== TRANSMIT TAB (Smart QSO Start group) =====
        // The rest of the Transmit tab (Transmit frequency, repeat limit, period, etc.) is
        // assembled from Controller-owned controls in ReparentControlsToDialog(); this adds the
        // dialog-owned Smart QSO Start group beneath it.
        private void BuildTransmitTab()
        {
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);

            // AutoScroll (2026-09-13): the group below grew by two rows for the new adjustable
            // busy-round-cap / time-limit settings -- guarantees nothing below it is ever clipped
            // regardless of the exact available height, matching notificationsPanel's own
            // established pattern rather than hand-tuning pixel budgets.
            transmitPanel.AutoScroll = true;

            // Say which call it is on for a station called with Smart Mode off (KF4CCG,
            // 2026-12-15): "K1ABC, call 2 of 10", out of the Repeat limit just above. Its own
            // switch, separate from Smart Mode's (Jim). Last row of the Transmit group, which
            // grows by one row for it; everything below moves down the same 22.
            rcvTransmitGroupBox.Height = 187;
            _manualCallAnnounceAttemptsCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Announce each call when Smart Mode is off, for example call 2 of 10",
                AccessibleName = "Announce each call, Smart Mode off",
                AccessibleDescription = "Says which call it is on for a station you call yourself, out of the Repeat limit. Wording in Options, Notifications: Call attempt (Smart Mode off).",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 156),
                TabIndex       = 50,
                Checked        = ctrl.manualCallAnnounceAttempts,
                Font           = font,
            };
            rcvTransmitGroupBox.Controls.Add(_manualCallAnnounceAttemptsCheckBox);

            // Smart Mode is its own Options page, right after Transmit (Jim, 2026-12-21: most of
            // the Transmit page was Smart Mode). The page itself carries the name, so no group
            // box repeats it; every setting keeps its place, order and saved value.
            var smartStartGroup = smartModePanel = new System.Windows.Forms.Panel
            {
                AccessibleName = "Smart Mode",
                AutoScroll     = true,
                Dock           = System.Windows.Forms.DockStyle.Fill,
                Name           = "smartModePanel",
                Font           = font,
            };

            // OFF preserves today's Enter behaviour exactly; ON means "work this station when it
            // is appropriate" instead of transmitting immediately -- see TargetMonitor /
            // WsjtxClient.StationWatch.cs.
            _smartQsoStartCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Smart Mode (Enter means \"work when appropriate\", not immediately)",
                AccessibleName = "Smart Mode",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 20),
                TabIndex       = 0,
                Checked        = ctrl.smartQsoStartEnabled,
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartQsoStartCheckBox);

            var smartStartSilenceLabel = new System.Windows.Forms.Label
            {
                Text     = "Start after target not heard for (receive periods):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 48),
                Font     = font,
                TabStop  = false,
            };
            smartStartGroup.Controls.Add(smartStartSilenceLabel);

            _smartStartSilencePeriodsNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Smart Mode silence periods",
                Location       = new System.Drawing.Point(335, 45),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 1,
                Minimum        = 1,
                Maximum        = 10,
                Value          = Math.Max(1, Math.Min(10, ctrl.smartStartSilencePeriods)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartSilencePeriodsNumeric);

            // Same row, right after it in Tab order (2026-10-01): quiet periods after the target
            // was heard working another station (TargetMonitor.BusySilenceThreshold).
            smartStartGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "after busy:", AutoSize = true, Location = new System.Drawing.Point(400, 48), Font = font, TabStop = false,
            });
            _smartStartBusyQuietNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Smart Mode quiet periods after target busy",
                Location       = new System.Drawing.Point(475, 45),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 1,
                Minimum        = 1,
                Maximum        = 10,
                Value          = Math.Max(1, Math.Min(10, ctrl.smartStartBusyQuietPeriods)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartBusyQuietNumeric);

            // Operator request (2026-09-13), reworked 2026-09-22 from "busy dead-end" round
            // counting into a consecutive target-not-heard limit -- same underlying setting
            // (ctrl.smartStartMaxStandbyRounds), only its meaning and this visible wording changed.
            // See WsjtxClient.StationWatch.cs's own comment on that setting, and TargetMonitor.
            // NoteCallOverCompletedAndCheckNotHeardLimit, for exactly what counts as "not heard".
            var smartStartMaxStandbyRoundsLabel = new System.Windows.Forms.Label
            {
                Text     = "Give up after this many consecutive calls with no target heard:",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 76),
                Font     = font,
                TabStop  = false,
            };
            smartStartGroup.Controls.Add(smartStartMaxStandbyRoundsLabel);

            _smartStartMaxStandbyRoundsNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Consecutive target-not-heard limit",
                Location       = new System.Drawing.Point(335, 73),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 2,
                Minimum        = 1,
                Maximum        = 20,
                Value          = Math.Max(1, Math.Min(20, ctrl.smartStartMaxStandbyRounds)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartMaxStandbyRoundsNumeric);

            // Operator request (2026-09-13): an absolute wall-clock backstop on the whole Smart
            // Start effort, independent of the Repeat Limit and the consecutive target-not-heard
            // limit above -- "so they know an hour later their radio will not start trying to call
            // the station."
            // 0 = no limit (default, unchanged behavior).
            var smartStartTimeLimitLabel = new System.Windows.Forms.Label
            {
                Text     = "Overall time limit in minutes (0 = no limit):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 104),
                Font     = font,
                TabStop  = false,
            };
            smartStartGroup.Controls.Add(smartStartTimeLimitLabel);

            _smartStartTimeLimitMinutesNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Smart Mode time limit in minutes",
                Location       = new System.Drawing.Point(335, 101),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 3,
                Minimum        = 0,
                Maximum        = 999,
                Value          = Math.Max(0, Math.Min(999, ctrl.smartStartTimeLimitMinutes)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartTimeLimitMinutesNumeric);

            // VP5/K5UR live incident (2026-09-14): how many DISTINCT other-station transmit
            // periods in a row -- not decodes -- the active-partner-working-another guard
            // (WsjtxClient.cs) requires before it yields the contact, instead of reacting to the
            // very first one. Applies to manual/Enter-started QSOs too, not just Smart Start (see
            // WsjtxClient's own comment) -- it lives in this group for lack of a better home.
            var otherStationRepliesLabel = new System.Windows.Forms.Label
            {
                Text     = "Other-station replies before yielding (Smart Mode):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 132),
                Font     = font,
                TabStop  = false,
            };
            smartStartGroup.Controls.Add(otherStationRepliesLabel);

            _otherStationRepliesBeforeYieldingNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Other-station replies before yielding, Smart Mode",
                Location       = new System.Drawing.Point(335, 129),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 4,
                Minimum        = 1,
                Maximum        = 6,
                Value          = Math.Max(1, Math.Min(6, ctrl.otherStationRepliesBeforeYielding)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_otherStationRepliesBeforeYieldingNumeric);

            // Operator request (2026-10-05): after this many unanswered calls, try another station
            // on the list that is free now (WsjtxClient.SmartTurnSwitchAtPeriodEnd). 0 = never.
            smartStartGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text     = "Calls before trying another station on the list (0 = never):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 160),
                Font     = font,
                TabStop  = false,
            });
            _smartStartCallsBeforeSwitchNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Calls before trying another station",
                Location       = new System.Drawing.Point(335, 157),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 5,
                Minimum        = 0,
                Maximum        = 20,
                Value          = Math.Max(0, Math.Min(20, ctrl.smartStartCallsBeforeSwitch)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartCallsBeforeSwitchNumeric);

            // How many stations the list holds (operator, 2026-10-06: per profile, in Options; was
            // set by hand in Shared.ini). 1 = one station at a time, no list.
            smartStartGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text     = "Stations Smart Mode waits for (1 = one at a time):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 188),
                Font     = font,
                TabStop  = false,
            });
            _smartModeStationsNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Smart Mode stations",
                Location       = new System.Drawing.Point(335, 185),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 6,
                Minimum        = 1,
                Maximum        = 10,
                Value          = Math.Max(1, Math.Min(10, ctrl.smartModeStations)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartModeStationsNumeric);

            // Say which call it is on (operator, 2026-12-10), per station: the wording and timing
            // are the "Smart Mode call attempt" notification's (Options > Notifications).
            _smartStartAnnounceAttemptsCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Announce each call attempt, every this many calls:",
                AccessibleName = "Announce each call attempt",
                AccessibleDescription = "Says which call Smart Mode is on for each station, for example call 3 of 10. Wording in Options, Notifications: Smart Mode call attempt.",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 215),
                TabIndex       = 7,
                Checked        = ctrl.smartStartAnnounceAttempts,
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartAnnounceAttemptsCheckBox);
            _smartStartAnnounceEveryNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Announce every this many calls",
                Location       = new System.Drawing.Point(335, 213),
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = 8,
                Minimum        = 1,
                Maximum        = 20,
                Value          = Math.Max(1, Math.Min(20, ctrl.smartStartAnnounceEvery)),
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartStartAnnounceEveryNumeric);

            // A station picked during a QSO waits on Smart Mode's list instead of replacing that
            // QSO (operator, 2026-12-12, KF4CCG + KC1QXL; every QSO, not only calling CQ, since
            // 2026-12-21). Off: as before.
            _smartModeForCqPicksCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Stations I pick during a QSO wait in Smart Mode",
                AccessibleName = "Picks during a QSO wait in Smart Mode",
                AccessibleDescription = "A station you pick during a QSO goes on Smart Mode's list and is worked when the QSO ends, instead of replacing it.",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 243),
                TabIndex       = 9,
                Checked        = ctrl.smartModeForCqPicks,
                Font           = font,
            };
            smartStartGroup.Controls.Add(_smartModeForCqPicksCheckBox);

            // Item 3 (2026-09-10): launcher for the accessible RX/TX Audio Frequency Controls
            // window. Lives here (not Options > Radio) because this tab already owns the
            // transmit-frequency mode and the frequency step in Hz -- the same context those
            // controls operate on. Modeless / single-instance (Controller owns the instance).
            // Location moved down (2026-09-14) to make room for the Smart QSO Start group's new
            // "Other-station replies before yielding" row above.
            _rxTxFreqControlsButton = new System.Windows.Forms.Button
            {
                Text           = "RX/TX Audio Frequency Controls...",
                AccessibleName = "RX/TX Audio Frequency Controls",
                AutoSize       = true,
                Location       = new System.Drawing.Point(10, 200),
                TabIndex       = 5,
                Font           = font,
            };
            _rxTxFreqControlsButton.Click += (s, e) => ctrl.OpenRxTxFreqControlsDialog();
            transmitPanel.Controls.Add(_rxTxFreqControlsButton);
        }

        private void SaveTransmitTab()
        {
            ctrl.smartQsoStartEnabled = _smartQsoStartCheckBox?.Checked ?? false;
            int silencePeriods = (int)(_smartStartSilencePeriodsNumeric?.Value ?? 2);
            ctrl.smartStartSilencePeriods = Math.Max(1, Math.Min(10, silencePeriods));
            ctrl.smartStartBusyQuietPeriods = Math.Max(1, Math.Min(10, (int)(_smartStartBusyQuietNumeric?.Value ?? 2)));
            int maxStandbyRounds = (int)(_smartStartMaxStandbyRoundsNumeric?.Value ?? 4);
            ctrl.smartStartMaxStandbyRounds = Math.Max(1, Math.Min(20, maxStandbyRounds));
            int timeLimitMinutes = (int)(_smartStartTimeLimitMinutesNumeric?.Value ?? 0);
            ctrl.smartStartTimeLimitMinutes = Math.Max(0, Math.Min(999, timeLimitMinutes));
            int repliesBeforeYielding = (int)(_otherStationRepliesBeforeYieldingNumeric?.Value ?? 2);
            ctrl.otherStationRepliesBeforeYielding = Math.Max(1, Math.Min(6, repliesBeforeYielding));
            ctrl.smartStartCallsBeforeSwitch = Math.Max(0, Math.Min(20, (int)(_smartStartCallsBeforeSwitchNumeric?.Value ?? 0)));
            ctrl.smartModeStations = Math.Max(1, Math.Min(10, (int)(_smartModeStationsNumeric?.Value ?? WsjtxClient.DefaultSmartModeStations)));
            ctrl.smartStartAnnounceAttempts = _smartStartAnnounceAttemptsCheckBox?.Checked ?? false;
            ctrl.smartStartAnnounceEvery = Math.Max(1, Math.Min(20, (int)(_smartStartAnnounceEveryNumeric?.Value ?? 1)));
            ctrl.smartModeForCqPicks = _smartModeForCqPicksCheckBox?.Checked ?? false;
            ctrl.manualCallAnnounceAttempts = _manualCallAnnounceAttemptsCheckBox?.Checked ?? false;
        }

        private void ApplyGeneralSettings()
        {
            if (pskReporterCheckBox != null &&
                pskReporterCheckBox.Checked != wsjtxClient.usePskReporter)
            {
                wsjtxClient.TogglePskReporter();
            }

            ctrl.moveFocusToStatusOnCallSelect = moveFocusToStatusCheckBox?.Checked ?? false;
            ctrl.checkForUpdatesOnStartup = checkForUpdatesCheckBox?.Checked ?? false;
            // Presentation-only; applied live (next status render) and persisted to the active
            // profile immediately. Default true if the control is somehow absent.
            ctrl.SetAndPersistSpaceCallsignsAndGrids(spaceCallsignsAndGridsCheckBox?.Checked ?? true);
            ctrl.SetAndPersistDisplayTimeZone(ctrl.Station.DisplayTimeZone, _displayInZoneCheckBox?.Checked ?? ctrl.displayInSelectedTimeZone);
            // announceImportantAlertsWhenFocusElsewhere is applied by SaveNotificationsTab now.
            // Smart QSO Start is applied by SaveTransmitTab now (controls moved to the Transmit tab).

            int maxAge = (int)(_maxCallQueueAgeNumeric?.Value ?? 16);
            ctrl.maxCallQueueAgePeriods = Math.Max(1, Math.Min(200, maxAge));

            // Moved here from SaveAdvancedUiTab, 2026-08-21 -- see BuildGeneralTab's own comment.
            int maxQueued = (int)(_maxQueuedCallsNumeric?.Value ?? 5);
            ctrl.maxQueuedCallsBase = Math.Max(4, Math.Min(100, maxQueued));

            // Internet time check: applied to the running engine; only if it does not take it
            // (none running, an older engine) is the engine restarted as before.
            bool clockCheck = _clockCheckCheckBox?.Checked ?? ctrl.NativeEngine.ClockCheck;
            if (clockCheck != ctrl.NativeEngine.ClockCheck)
            {
                ctrl.NativeEngine.ClockCheck = clockCheck;
                if (!ctrl.TryApplyClockCheckLive()) ctrl.ApplyEngineMode();
            }

            // Space weather with each contact: live on a running engine; otherwise the next
            // launch carries it (--log-space-wx). Never worth an engine restart.
            if (_pathModelFullCheckBox != null) ctrl.pathModelFull = _pathModelFullCheckBox.Checked;
            if (_distanceUnitsCombo != null && _distanceUnitsCombo.SelectedIndex >= 0)
                ctrl.distanceUnits = DistanceUnitValues[_distanceUnitsCombo.SelectedIndex];

            int stationPower = _stationPowerUpDown != null ? (int)_stationPowerUpDown.Value : ctrl.NativeEngine.StationPowerW;
            bool ampInline = _ampInlineCheckBox?.Checked ?? ctrl.NativeEngine.LogStationPowerWithAmp;
            if (stationPower != ctrl.NativeEngine.StationPowerW || ampInline != ctrl.NativeEngine.LogStationPowerWithAmp)
            {
                ctrl.NativeEngine.StationPowerW = stationPower;
                ctrl.NativeEngine.LogStationPowerWithAmp = ampInline;
                ctrl.TryApplyStationPowerLive();
            }

            // The profile's antenna (2026-12-10): to the engine at once when it changed.
            if (_antennaTextBox != null)
            {
                string antenna = _antennaTextBox.Text.Trim();
                int ki = _antennaKindCombo.SelectedIndex;
                string kind = ki >= 1 ? NativeEngineSettings.AntennaKinds[ki - 1].Kind : "";
                bool rotatable = _antennaRotatableCheckBox.Checked;
                double gain = (double)_antennaGainUpDown.Value;
                var ne = ctrl.NativeEngine;
                if (antenna != (ne.Antenna ?? "").Trim() || kind != (ne.AntennaKind ?? "") || rotatable != ne.AntennaRotatable || gain != ne.AntennaGainDbi)
                {
                    ne.Antenna = antenna;
                    ne.AntennaKind = kind;
                    ne.AntennaRotatable = rotatable;
                    ne.AntennaGainDbi = gain;
                    wsjtxClient.DirectSendStationAntenna();
                }
            }

            bool logSpaceWeather = _logSpaceWeatherCheckBox?.Checked ?? ctrl.NativeEngine.LogSpaceWeather;
            if (logSpaceWeather != ctrl.NativeEngine.LogSpaceWeather)
            {
                ctrl.NativeEngine.LogSpaceWeather = logSpaceWeather;
                ctrl.TryApplyLogSpaceWeatherLive();
            }

            bool osnTakePart = _osnTakePartCheckBox?.Checked ?? OpenSpotting.TakePart;
            bool osnShowScores = _osnShowScoresCheckBox?.Checked ?? OpenSpotting.ShowScores;
            // A switch can stand ticked here only after Yes (or an earlier yes): the consent, kept.
            if (_osnConsentYes && (osnTakePart || osnShowScores)) OpenSpotting.Consented = true;
            if (osnTakePart != OpenSpotting.TakePart || osnShowScores != OpenSpotting.ShowScores)
            {
                OpenSpotting.TakePart = osnTakePart;
                OpenSpotting.ShowScores = osnShowScores;
                if (!osnShowScores) OpenSpotting.ApplyScores(null);   // nothing shown from now on
                wsjtxClient.DirectSendOpenSpotting();
                wsjtxClient.RefreshCallWaitingRows();
                wsjtxClient.RefreshAdvancedLists();
            }

            ctrl.alwaysOnTop = udpOnTopCheckBox.Checked;
            wsjtxClient.LogModeChanged(udpDiagLogCheckBox.Checked);
        }

        // The status box: what the engine host's client says, read off the UI thread. "Off" while
        // neither switch is on.
        private void RefreshOsnStatus()
        {
            if (_osnStatusBox == null) return;
            bool on = OpenSpotting.TakePart || OpenSpotting.ShowScores;
            if (!on) _osnStatusBox.Text = "Off";
            // The station details are shown whether or not a switch is on, as Nexus shows them.
            System.Threading.Tasks.Task.Run(() => new ExternalDataClient().GetOsnView()).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated || _osnStatusBox.IsDisposed) return;
                var v = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : null;
                BeginInvoke((Action)(() =>
                {
                    if (_osnStatusBox.IsDisposed) return;
                    if (on) _osnStatusBox.Text = OsnStatusText(v);
                    if (_osnStationBox != null && !_osnStationBox.IsDisposed)
                        _osnStationBox.Text = v == null ? "The engine did not answer." : OpenSpotting.StationText(v.Station);
                }));
            });
        }

        // Turning either switch on: the first time ever, "What taking part sends" is asked, and only
        // Yes leaves it ticked (Nexus asks once and never again, also after turning it off).
        private void OsnSwitch_CheckedChanged(object sender, EventArgs e)
        {
            if (_osnUnticking || !(sender is System.Windows.Forms.CheckBox box) || !box.Checked) return;
            if (OpenSpotting.Consented || _osnConsentYes) return;
            if (OsnTextDlg.AskConsent(this)) { _osnConsentYes = true; return; }
            _osnUnticking = true;
            try { box.Checked = false; } finally { _osnUnticking = false; }
        }

        private void OsnWaitingButton_Click(object sender, EventArgs e)
        {
            var v = new ExternalDataClient().GetOsnView();
            string body = v == null ? "The engine did not answer."
                        : string.IsNullOrWhiteSpace(v.Outbox) ? "No records are waiting to be sent."
                        : OpenSpotting.MaskHidden(v.Outbox);
            OsnTextDlg.ShowText(this, "Waiting to be sent",
                "The file that will be sent, exactly as it is, one record per line. A score you were not shown is written here as hidden; the file sends it unchanged.",
                body);
        }

        // "Last sent 14:02 UTC. Accepted 12, waiting 3." -- or the engine's silence said plainly.
        internal static string OsnStatusText(ExternalDataClient.OsnViewResult v)
        {
            if (v == null) return "The engine did not answer.";
            string status = string.IsNullOrWhiteSpace(v.Status) ? "Starting" : v.Status.Trim().TrimEnd('.');
            return $"{status}. Accepted {v.CountedSent}, waiting {v.Waiting}.";
        }

        private void OsnDeleteButton_Click(object sender, EventArgs e)
        {
            System.Threading.Tasks.Task.Run(() => new ExternalDataClient().DeleteOsnUnsent()).ContinueWith(t =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                bool ok = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && t.Result;
                BeginInvoke((Action)(() =>
                {
                    if (_osnDeleteButton.IsDisposed) return;
                    try
                    {
                        _osnDeleteButton.AccessibilityObject.RaiseAutomationNotification(
                            System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                            System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent,
                            ok ? "Unsent records deleted." : "The engine did not answer.");
                    }
                    catch { }
                    RefreshOsnStatus();
                }));
            });
        }

        private void OptionsDlg_FormClosing(object sender, FormClosingEventArgs e)
        {
        }

        private void OptionsDlg_FormClosed(object sender, FormClosedEventArgs e)
        {
            if (_radioTxLevelRefreshTimer != null)
            {
                _radioTxLevelRefreshTimer.Stop();
                _radioTxLevelRefreshTimer.Dispose();
                _radioTxLevelRefreshTimer = null;
            }
            if (_decodeStatusTimer != null)
            {
                _decodeStatusTimer.Stop();
                _decodeStatusTimer.Dispose();
                _decodeStatusTimer = null;
            }
            ReparentControlsBack();
            ctrl.OptionsDlgClosed();
        }

        private void OptionsDlg_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; e.SuppressKeyPress = true; Close(); return; }
            // When the capture box has focus, let the key pass through to it.
            if (IsCaptureFieldFocused()) return;
            if (e.Control && e.KeyCode == Keys.Q) Close();
        }

        // ===== OK / CANCEL =====

        // ── Setup (2026-10-01, operator): Options as an installer -- Station & Operator, Radio,
        // Decode Engine -- with Back / Next / Finish. The same pages, fields and save as Options;
        // Finish is OK. Opened by Controller.OpenSetup while the callsign, grid, radio or its
        // audio devices are missing. The step line takes focus on every step, so the screen
        // reader says where you are; Tab goes on into the page. Enter is Next, then Finish. ──
        private List<Control> _categoryPanels;
        internal bool InSetupMode { get; private set; }
        private System.Windows.Forms.GroupBox[] _setupStepGroups;
        private System.Windows.Forms.Button _setupBackButton, _setupNextButton;
        private int _setupStep;
        private (Control Panel, string Title, string Hint)[] _setupSteps;

        internal void EnterSetupMode()
        {
            // The pages' controls are built in OptionsDlg_Load (when the window first shows), so the
            // setup pages are assembled right after it -- this handler is added after Designer's own.
            InSetupMode = true;
            Load += (s, e) => BuildSetupSteps();
            Text = "Jimmy Next setup";
            _categoryListBox.Visible = false;
            _categoryListBox.TabStop = false;
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            _setupBackButton = new System.Windows.Forms.Button
            {
                Text = "&Back", Location = new System.Drawing.Point(okButton.Left - 210, okButton.Top),
                Size = okButton.Size, Font = okButton.Font, AccessibleName = "Back",
            };
            _setupNextButton = new System.Windows.Forms.Button
            {
                Text = "&Next", Location = new System.Drawing.Point(okButton.Left - 105, okButton.Top),
                Size = okButton.Size, Font = okButton.Font, AccessibleName = "Next",
            };
            _setupBackButton.Click += (s, e) => ShowSetupStep(_setupStep - 1);
            _setupNextButton.Click += (s, e) => ShowSetupStep(_setupStep + 1);
            Controls.Add(_setupBackButton);
            Controls.Add(_setupNextButton);
            // Tab as on screen: Back, Next, Finish, Cancel (added last, they would follow Cancel).
            _setupBackButton.TabIndex = okButton.TabIndex;
            _setupNextButton.TabIndex = okButton.TabIndex + 1;
            okButton.TabIndex += 2;
            cancelButton.TabIndex += 2;
            okButton.Text = "&Finish";
            okButton.AccessibleName = "Finish";
            Shown += (s, e) => ShowSetupStep(0);
        }

        // The old Basic page as setup's last step, in the style of the newer pages: one line saying
        // what it is, then each question as a labelled group of plain checkboxes. The SAME controls
        // and click handlers as before -- every choice works exactly as it did. The empty "Reply to
        // new calls" box and the two guide lines are gone.
        private bool _plainOperatingChecks;

        private void BuildOperatingStep()
        {
            _plainOperatingChecks = true;
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            foreach (Control old in new Control[] { subtitleLabel, label9, filterGroupBox, modeLabel, label12, label2, label4, label5 })
                basicPanel.Controls.Remove(old);
            int y = 8, tab = 0;
            basicPanel.Controls.Add(new System.Windows.Forms.TextBox
            {
                ReadOnly = true, Multiline = true, BorderStyle = System.Windows.Forms.BorderStyle.None,
                BackColor = basicPanel.BackColor, ForeColor = System.Drawing.SystemColors.ControlText,
                Location = new System.Drawing.Point(10, y), Size = new System.Drawing.Size(600, 32), TabStop = false, Font = font,
                Text = "How you want to operate. Each can be changed later from the main window or the Call CQ and " +
                       "Receive / Auto Reply options.",
            });
            y += 40;
            void Group(string title, (CheckBox Box, string Text) a, (CheckBox Box, string Text) b)
            {
                var g = new System.Windows.Forms.GroupBox
                {
                    Text = title, Location = new System.Drawing.Point(10, y), Size = new System.Drawing.Size(600, 48),
                    Font = font, TabIndex = tab++,
                };
                int x = 12, i = 0;
                foreach (var (box, text) in new[] { a, b })
                {
                    basicPanel.Controls.Remove(box);
                    box.Appearance = System.Windows.Forms.Appearance.Normal;
                    box.FlatStyle = System.Windows.Forms.FlatStyle.Standard;
                    box.ForeColor = System.Drawing.SystemColors.ControlText;
                    box.BackColor = System.Drawing.Color.Transparent;
                    box.UseVisualStyleBackColor = true;
                    box.AutoSize = true;
                    box.Text = text;
                    box.AccessibleName = text;
                    box.Font = font;
                    box.Location = new System.Drawing.Point(x, 20);
                    box.TabIndex = i++;
                    g.Controls.Add(box);
                    x += 260;
                }
                basicPanel.Controls.Add(g);
                y += 56;
            }
            Group("Operating mode",           (callCqButton, "Call CQ"),           (listenButton, "Listen for calls"));
            Group("When calling CQ",          (cqButton, "CQ"),                    (cqDxButton, "CQ DX"));
            Group("Also reply to",            (dxButton, "DX stations"),          (nonDxButton, "Stations on my continent"));
            Group("Parks on the Air",         (potaButton, "Activator"),           (hunterButton, "Hunter"));
            Group("Reply order",              (allButton, "In the order received"), (recentButton, "Most recent first"));
            UpdateAllButtons();
        }

        // A first setup asks only what it needs (operator, 2026-10-01): its own clean pages, each
        // holding just the controls a first setup needs -- the SAME control objects moved over from
        // their Options pages, so the same save code reads them on Finish. Everything else stays on
        // its Options page. (Hiding controls inside the Options pages did not hold: a page not yet
        // on screen reports every control invisible, and the Radio page re-shows controls to match
        // its own settings.)
        private System.Windows.Forms.Panel NewSetupPage() => new System.Windows.Forms.Panel
        {
            Dock = System.Windows.Forms.DockStyle.Fill, AutoScroll = true, BackColor = radioPanel.BackColor,
        };

        // Moves `control` onto `page` at the next row, with a label above it when `label` is given.
        private int SetupRow(System.Windows.Forms.Panel page, int y, string label, Control control, ref int tab)
        {
            if (control == null) return y;
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            if (label != null)
            {
                page.Controls.Add(new System.Windows.Forms.Label
                {
                    Text = label, AutoSize = true, Location = new System.Drawing.Point(12, y), Font = font, TabStop = false,
                });
                y += 18;
            }
            control.Parent?.Controls.Remove(control);
            control.Location = new System.Drawing.Point(12, y);
            control.Visible = true;
            control.TabIndex = tab++;
            page.Controls.Add(control);
            return y + control.Height + 12;
        }

        // Every Station & Operator field (operator, 2026-10-01) -- not the "This profile only"
        // boxes or Open Contesting -- two to a row, in Tab order left then right.
        private Control BuildSetupStationPage()
        {
            var page = NewSetupPage(); int y = 12, tab = 0;
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            void Pair(string l1, Control c1, string l2, Control c2)
            {
                int bottom = y;
                foreach (var (label, control, x) in new[] { (l1, c1, 12), (l2, c2, 330) })
                {
                    if (control == null) continue;
                    page.Controls.Add(new System.Windows.Forms.Label
                    {
                        Text = label, AutoSize = true, Location = new System.Drawing.Point(x, y), Font = font, TabStop = false,
                    });
                    control.Parent?.Controls.Remove(control);
                    control.Location = new System.Drawing.Point(x, y + 18);
                    control.Visible = true;
                    control.TabIndex = tab++;
                    page.Controls.Add(control);
                    bottom = Math.Max(bottom, y + 18 + control.Height);
                }
                y = bottom + 12;
            }
            Pair("Station callsign:", _engineMyCallTextBox, "Grid locator:", _engineMyGridTextBox);
            Pair("Operator callsign:", _stationOperatorCallTextBox, "Operator name:", _stationOperatorNameTextBox);
            Pair("Contest-log email:", _stationContestEmailTextBox, "My continent:", _myContinentCombo);
            Pair("State/Province:", _stationQthStateTextBox, "County:", _stationCountyTextBox);
            Pair("ARRL/RAC section:", _stationArrlSectionTextBox, "CQ zone:", _stationCqZoneTextBox);
            Pair("ITU zone:", _stationItuZoneTextBox, null, null);
            // The operator callsign starts as the station callsign, filled as you leave it.
            if (_engineMyCallTextBox != null && _stationOperatorCallTextBox != null)
                _engineMyCallTextBox.Leave += (s, e) =>
                {
                    if (string.IsNullOrWhiteSpace(_stationOperatorCallTextBox.Text))
                        _stationOperatorCallTextBox.Text = _engineMyCallTextBox.Text.Trim().ToUpperInvariant();
                };
            return page;
        }

        private Control BuildSetupRadioPage()
        {
            var page = NewSetupPage(); int y = 12, tab = 0;
            y = SetupRow(page, y, "Rig model:", _radioRigModelCombo, ref tab);
            y = SetupRow(page, y, "COM port:", _radioComPortTextBox, ref tab);
            y = SetupRow(page, y, "Baud rate (blank = Hamlib's default for this rig):", _radioBaudRateTextBox, ref tab);
            y = SetupRow(page, y, null, _radioPttEnabledCheckBox, ref tab);
            y = SetupRow(page, y, "PTT method:", _radioPttMethodCombo, ref tab);
            y = SetupRow(page, y, "PTT port (blank = same as CAT):", _radioPttSerialPortCombo, ref tab);
            y = SetupRow(page, y, null, _radioModeGroupBox, ref tab);
            y = SetupRow(page, y, null, _radioPttDataSourceCheckBox, ref tab);
            y = SetupRow(page, y, null, _radioHaltTxOnHighSwrCheckBox, ref tab);
            y = SetupRow(page, y, "SWR halt threshold:", _radioSwrHaltThresholdUpDown, ref tab);
            y = SetupRow(page, y, null, _radioTestButton, ref tab);
            return page;
        }

        private Control BuildSetupAudioPage()
        {
            var page = NewSetupPage(); int y = 12, tab = 0;
            y = SetupRow(page, y, "Audio input device (from the radio):", _engineAudioDeviceCombo, ref tab);
            y = SetupRow(page, y, "Audio output device (to the radio):", _engineAudioOutputDeviceCombo, ref tab);
            return page;
        }

        internal void BuildSetupSteps()
        {
            if (_setupSteps != null) return;
            _setupSteps = new (Control, string, string)[]
            {
                (BuildSetupStationPage(), "Station", "Enter your callsign and grid."),
                (BuildSetupRadioPage(),   "Radio",   "Choose your radio model and its COM port."),
                (BuildSetupAudioPage(),   "Audio",   "Choose your radio's audio input and output devices."),
                (basicPanel,              "Operating", "How you want to operate."),
            };
            BuildOperatingStep();
            // The first step's title before the window shows, so it is announced once.
            Text = $"Jimmy Next setup, step 1 of {_setupSteps.Length}: {_setupSteps[0].Title}";
            // Each page inside a group titled with its step: focus lands on the page's first
            // field and the screen reader announces the group as it enters -- "Step 1 of 4:
            // Station. Enter your callsign and grid. group, Station callsign edit".
            _setupStepGroups = new System.Windows.Forms.GroupBox[_setupSteps.Length];
            for (int i = 0; i < _setupSteps.Length; i++)
            {
                var (page, title, hint) = _setupSteps[i];
                var g = new System.Windows.Forms.GroupBox
                {
                    Text = $"Step {i + 1} of {_setupSteps.Length}: {title}. {hint}",
                    Dock = System.Windows.Forms.DockStyle.Fill,
                    Font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F),
                };
                page.Parent?.Controls.Remove(page);
                page.Dock = System.Windows.Forms.DockStyle.Fill;
                g.Controls.Add(page);
                _setupStepGroups[i] = g;
            }
        }

        // The first control on a page that takes focus, in Tab order.
        private static Control FirstField(Control root)
        {
            foreach (Control c in System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Cast<Control>(root.Controls), x => x.TabIndex))
            {
                if (c.Visible && c.Enabled && c.TabStop && !(c is System.Windows.Forms.Label) && !(c is System.Windows.Forms.GroupBox)
                    && !(c is System.Windows.Forms.Panel) && !(c is System.Windows.Forms.TextBox tb && tb.ReadOnly))
                    return c;
                var inner = FirstField(c);
                if (inner != null) return inner;
            }
            return null;
        }

        private void ShowSetupStep(int step)
        {
            if (_setupSteps == null || step < 0 || step >= _setupSteps.Length) return;
            _setupStep = step;
            var (panel, title, hint) = _setupSteps[step];
            // The step's group, straight into the page area (Operating is not in the Options list).
            _categoryDetailHost.Controls.Clear();
            _categoryDetailHost.Controls.Add(_setupStepGroups[step]);
            bool last = step == _setupSteps.Length - 1;
            _setupBackButton.Enabled = step > 0;
            _setupNextButton.Visible = !last;
            okButton.Visible = last;
            AcceptButton = last ? (System.Windows.Forms.IButtonControl)okButton : _setupNextButton;
            // Only when it changes: setting the same title again makes the screen reader say it again.
            string stepTitle = $"Jimmy Next setup, step {step + 1} of {_setupSteps.Length}: {title}";
            if (Text != stepTitle) Text = stepTitle;
            var first = FirstField(_setupStepGroups[step]);
            if (first != null) BeginInvoke(new Action(() => first.Focus()));
        }

        private void okButton_Click(object sender, EventArgs e)
        {
            if (!ValidateHotkeys()) return;
            if (!ValidateOtherPrograms()) return;
            if (!ValidateStationState()) return;
            // Setup's Finish: an empty Operator callsign starts as the Station callsign (the
            // Station & Operator page in Options keeps them separate for a guest operator).
            if (InSetupMode && _stationOperatorCallTextBox != null && _engineMyCallTextBox != null
                && string.IsNullOrWhiteSpace(_stationOperatorCallTextBox.Text))
                _stationOperatorCallTextBox.Text = _engineMyCallTextBox.Text.Trim().ToUpperInvariant();
            // Perf, 2026-09-23: every Save*Tab() below (plus SaveOptionsRelatedSettings and
            // whatever they call, e.g. SetAndPersistMyContinent/SaveHotkeyConfig) writes straight
            // to the active ini. Batched into one atomic save instead of one disk write per
            // setting -- see IniFile.BeginBatchScope's own comment.
            using (var batch = ctrl.BeginSettingsBatch())
            {
            ApplyProfileOnlyChoices(); // first: decides where the call, grid and logins below are saved
            ApplyGeneralSettings();
            SaveTransmitTab();
            SaveHotkeysTab();
            SaveAdvancedUiTab();
            SaveWantedCallsTab();
            SaveSpotWatchTab();
            SaveRadioTab();
            SaveStationOperatorTab();
            SaveDecodeTab();
            SaveRepeatLimitTab();
            SaveFrequenciesTab();
            SaveNotificationsTab();
            SaveSoundsTab();
            SaveLookupTab();
            SaveAppearanceTab();
            SaveOtherPrograms();
            SaveWspr();
            SaveChat();
            // Release-audit finding, 2026-08-20: commit these settings to disk NOW, not only on
            // the next clean app shutdown -- see SaveOptionsRelatedSettings's own comment
            // (Controller.cs). Every Save*Tab() above already applied its changes live to
            // memory; this just makes that change durable immediately too.
            ctrl.SaveOptionsRelatedSettings();
            batch?.Commit();
            }
            // Give Club Log real-time upload another chance now that the user has
            // had an opportunity to fix credentials/settings -- see
            // LiveQsoUploadOrchestrator's circuit breaker.
            ctrl.wsjtxClient?.LiveQsoUploader?.ResetClubLogRealtimeBreaker();
            ctrl.ApplyAdvancedLayout();
            ctrl.ApplyListAppearance();
            Close();
        }

        private void cancelButton_Click(object sender, EventArgs e)
        {
            Close();
        }

        // ===== ADVANCED UI TAB =====

        private void BuildAdvancedUiTab()
        {
            advUiPanel.Controls.Clear();
            _advUiDependentControls = new List<System.Windows.Forms.Control>();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            var boldFont = new System.Drawing.Font("Microsoft Sans Serif", 8.25F, System.Drawing.FontStyle.Bold);
            int y = 8;
            const int left = 5;
            const int right = 330;
            const int groupW = 315;
            const int fullW = 650;

            // ── Group: Advanced call waiting layout ──────────────────────────────
            var layoutGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Advanced stations available layout",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(fullW, 157),
                Font = font,
                TabStop = false,
                AccessibleName = "Advanced stations available layout options"
            };

            advCallLayoutCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Enable advanced stations available layout",
                AccessibleName = "Enable advanced stations available layout",
                AutoSize = true,
                Location = new System.Drawing.Point(8, 20),
                TabIndex = 0,
                Font = boldFont,
                Checked = ctrl.advancedCallLayout
            };
            advCallLayoutCheckBox.CheckedChanged += (s, e) => UpdateAdvUiDependentEnabled();
            layoutGroup.Controls.Add(advCallLayoutCheckBox);

            advShowTx1CheckBox = MakeCheck(layoutGroup, "Show TX1 available stations", "Show TX1 available stations", 8, 44, 1, ctrl.advShowTx1, font);
            advShowTx2CheckBox = MakeCheck(layoutGroup, "Show TX2 available stations", "Show TX2 available stations", 210, 44, 2, ctrl.advShowTx2, font);
            advShowRawCheckBox = MakeCheck(layoutGroup, "Show raw decodes", "Show raw decodes", 8, 66, 3, ctrl.advShowRaw, font);
            keepTransmitListDuringTxCheckBox = MakeCheck(layoutGroup, "Keep transmit list during transmit", "Keep transmit list during transmit", 8, 88, 4, ctrl.keepTransmitListDuringTx, font);
            var maxLabel = new System.Windows.Forms.Label
            {
                Text = "Maximum raw decode rows:",
                AutoSize = true,
                Location = new System.Drawing.Point(8, 113),
                Font = font,
                TabStop = false
            };
            layoutGroup.Controls.Add(maxLabel);

            rawMaxRowsNumeric = new System.Windows.Forms.NumericUpDown
            {
                AccessibleName = "Maximum raw decode rows",
                Location = new System.Drawing.Point(195, 110),
                Size = new System.Drawing.Size(70, 20),
                TabIndex = 5,
                Minimum = 10,
                Maximum = 5000,
                Value = Math.Max(10, Math.Min(5000, ctrl.rawMaxRows)),
                Font = font
            };
            layoutGroup.Controls.Add(rawMaxRowsNumeric);
            _advUiDependentControls.Add(maxLabel);
            _advUiDependentControls.Add(rawMaxRowsNumeric);

            // Live-testing finding, 2026-08-21: "Max queued calls" used to live here, inside the
            // Advanced Call Layout group -- disabled/inaccessible whenever Advanced Call Layout
            // was unchecked. But it governs the SAME underlying call queue the plain BEGINNER-
            // mode callListBox displays too (CallQueueStore/UpdateMaxAutoGenEnqueue read
            // ctrl.maxQueuedCallsBase regardless of layout mode) -- a beginner-mode operator had
            // no way to change how many calls their own list could ever hold without first
            // turning on a layout feature they don't use. Moved to the General tab (see
            // BuildGeneralTab/ApplyGeneralSettings) where it's available in both modes.

            advUiPanel.Controls.Add(layoutGroup);

            // Raw Decodes is its own Options page, right after Advanced UI (Jim, 2026-12-22):
            // the three groups below are all about that list. The page says first that they work
            // with the advanced layout, since they are dimmed (and skipped by Tab) while it is off.
            if (rawDecodesPanel == null)
                rawDecodesPanel = new System.Windows.Forms.Panel { AccessibleName = "Raw Decodes", AutoScroll = true, Dock = System.Windows.Forms.DockStyle.Fill, Name = "rawDecodesPanel" };
            else rawDecodesPanel.Controls.Clear();
            rawDecodesPanel.Controls.Add(new System.Windows.Forms.TextBox
            {
                ReadOnly = true, Multiline = true, BorderStyle = System.Windows.Forms.BorderStyle.None, BackColor = System.Drawing.SystemColors.Control,
                TabStop = true, TabIndex = 0, Font = font, AccessibleName = "About raw decodes",
                Location = new System.Drawing.Point(8, 8), Size = new System.Drawing.Size(640, 34),
                Text = "What the Raw Decodes list shows. These settings work when the advanced stations available layout is on, on the Advanced UI page.",
            });
            y = 48;

            // ── Group: Message types ──────────────────────────────────────────────
            var msgGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Message types to show in raw decodes",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(groupW, 125),
                Font = font,
                TabStop = false,
                AccessibleName = "Message types in raw decodes"
            };
            rawShowCqCheckBox       = MakeCheck(msgGroup, "CQ messages",     "CQ messages",       8,   22,  5, ctrl.rawShowCq,       font);
            rawShowDirectedCheckBox = MakeCheck(msgGroup, "Directed calls",   "Directed calls",    8,   44,  6, ctrl.rawShowDirected,  font);
            rawShowReportsCheckBox  = MakeCheck(msgGroup, "Signal reports",   "Signal reports",    8,   66,  7, ctrl.rawShowReports,   font);
            rawShowRR73CheckBox     = MakeCheck(msgGroup, "RR73 messages",    "RR73 messages",     8,   88,  8, ctrl.rawShowRR73,      font);
            rawShow73CheckBox       = MakeCheck(msgGroup, "73 messages",      "73 messages",       165, 22,  9, ctrl.rawShow73,        font);
            rawShowPotaCheckBox     = MakeCheck(msgGroup, "POTA messages",    "POTA messages",     165, 44, 10, ctrl.rawShowPota,      font);
            rawShowSotaCheckBox     = MakeCheck(msgGroup, "SOTA messages",    "SOTA messages",     165, 66, 11, ctrl.rawShowSota,      font);
            rawShowDxCheckBox       = MakeCheck(msgGroup, "DX messages",      "DX messages",       165, 88, 12, ctrl.rawShowDx,        font);
            rawDecodesPanel.Controls.Add(msgGroup);

            // ── Group: Display fields ─────────────────────────────────────────────
            var displayGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Display fields in raw decodes",
                Location = new System.Drawing.Point(right, y),
                Size = new System.Drawing.Size(groupW, 125),
                Font = font,
                TabStop = false,
                AccessibleName = "Display fields in raw decodes"
            };
            rawShowSnrCheckBox     = MakeCheck(displayGroup, "SNR",               "Show SNR",                8,   22, 13, ctrl.rawShowSnr,     font);
            rawShowGridCheckBox    = MakeCheck(displayGroup, "Grid",              "Show Grid",               8,   44, 14, ctrl.rawShowGrid,     font);
            rawShowCountryCheckBox = MakeCheck(displayGroup, "Country",           "Show Country",            8,   66, 15, ctrl.rawShowCountry,  font);
            rawShowDistAzCheckBox  = MakeCheck(displayGroup, "Distance/Azimuth",  "Show Distance Azimuth",  165, 22, 16, ctrl.rawShowDistAz,   font);
            rawDecodesPanel.Controls.Add(displayGroup);
            y += 132;

            // ── Group: Advanced filters ───────────────────────────────────────────
            var filtersGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Advanced filters",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(fullW, 144),   // five rows; at 120 the last one was cut off
                Font = font,
                TabStop = false,
                AccessibleName = "Advanced filters group"
            };
            rawOnlyCallsignsCheckBox = MakeCheck(filtersGroup, "Show only decodes containing callsigns",           "Only callsigns",         8,  20, 18, ctrl.rawOnlyCallsigns, font);
            rawOnlyUnworkedCheckBox  = MakeCheck(filtersGroup, "Show only stations not previously worked",          "Only unworked",           8,  44, 19, ctrl.rawOnlyUnworked,  font);
            rawOnlyRankedCheckBox    = MakeCheck(filtersGroup, "Show only stations matching current ranking filters","Only ranked",             8,  68, 20, ctrl.rawOnlyRanked,    font);
            rawPriorityTagsCheckBox  = MakeCheck(filtersGroup, "Show priority tags in Raw Decodes",                 "Show priority tags",      8,  92, 21, ctrl.rawPriorityTags,  font);
            rawNewestFirstCheckBox   = MakeCheck(filtersGroup, "Show newest decodes at top",                        "Newest at top",           8, 116, 22, ctrl.rawNewestFirst,   font);
            rawDecodesPanel.Controls.Add(filtersGroup);

            // All groups (except the enable checkbox itself) are dependent controls
            _advUiDependentControls.Add(advShowTx1CheckBox);
            _advUiDependentControls.Add(advShowTx2CheckBox);
            _advUiDependentControls.Add(advShowRawCheckBox);
            _advUiDependentControls.Add(keepTransmitListDuringTxCheckBox);
            _advUiDependentControls.Add(msgGroup);
            _advUiDependentControls.Add(displayGroup);
            _advUiDependentControls.Add(filtersGroup);
            _advUiDependentControls.Add(rawPriorityTagsCheckBox);

            UpdateAdvUiDependentEnabled();
        }

        private System.Windows.Forms.CheckBox MakeCheck(
            System.Windows.Forms.Control parent, string text, string accessibleName,
            int x, int y, int tabIndex, bool chk, System.Drawing.Font font)
        {
            var cb = new System.Windows.Forms.CheckBox
            {
                Text = text,
                AccessibleName = accessibleName,
                AutoSize = true,
                Location = new System.Drawing.Point(x, y),
                TabIndex = tabIndex,
                Checked = chk,
                Font = font
            };
            parent.Controls.Add(cb);
            return cb;
        }

        private void UpdateAdvUiDependentEnabled()
        {
            bool en = advCallLayoutCheckBox?.Checked ?? false;
            if (_advUiDependentControls == null) return;
            foreach (var c in _advUiDependentControls)
                c.Enabled = en;
        }

        private void SaveAdvancedUiTab()
        {
            ctrl.advancedCallLayout = advCallLayoutCheckBox?.Checked ?? false;
            ctrl.advShowTx1 = advShowTx1CheckBox?.Checked ?? true;
            ctrl.advShowTx2 = advShowTx2CheckBox?.Checked ?? true;
            ctrl.advShowRaw = advShowRawCheckBox?.Checked ?? true;
            ctrl.rawShowCq        = rawShowCqCheckBox?.Checked ?? true;
            ctrl.rawShowDirected  = rawShowDirectedCheckBox?.Checked ?? true;
            ctrl.rawShowReports   = rawShowReportsCheckBox?.Checked ?? true;
            ctrl.rawShowRR73      = rawShowRR73CheckBox?.Checked ?? false;
            ctrl.rawShow73        = rawShow73CheckBox?.Checked ?? false;
            ctrl.rawShowPota      = rawShowPotaCheckBox?.Checked ?? true;
            ctrl.rawShowSota      = rawShowSotaCheckBox?.Checked ?? true;
            ctrl.rawShowDx        = rawShowDxCheckBox?.Checked ?? true;
            ctrl.rawShowSnr       = rawShowSnrCheckBox?.Checked ?? true;
            ctrl.rawShowGrid      = rawShowGridCheckBox?.Checked ?? true;
            ctrl.rawShowCountry   = rawShowCountryCheckBox?.Checked ?? true;
            ctrl.rawShowDistAz    = rawShowDistAzCheckBox?.Checked ?? false;
            ctrl.rawOnlyCallsigns  = rawOnlyCallsignsCheckBox?.Checked ?? false;
            ctrl.rawOnlyUnworked   = rawOnlyUnworkedCheckBox?.Checked ?? false;
            ctrl.rawOnlyRanked     = rawOnlyRankedCheckBox?.Checked ?? false;
            ctrl.rawPriorityTags   = rawPriorityTagsCheckBox?.Checked ?? false;
            if (ctrl.wsjtxClient != null) ctrl.wsjtxClient.rawPriorityTags = ctrl.rawPriorityTags;
            ctrl.rawNewestFirst    = rawNewestFirstCheckBox?.Checked ?? false;
            ctrl.keepTransmitListDuringTx = keepTransmitListDuringTxCheckBox?.Checked ?? false;
            int rawMax = (int)(rawMaxRowsNumeric?.Value ?? 100);
            ctrl.rawMaxRows = Math.Max(10, Math.Min(5000, rawMax));
            // "Max queued calls" (_maxQueuedCallsNumeric) moved to the General tab, 2026-08-21 --
            // see BuildAdvancedUiTab's own comment; saved from ApplyGeneralSettings now.
        }

        // ===== WANTED CALLS TAB =====

        private void BuildWantedCallsTab()
        {
            wantedCallsPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 8;
            const int w = 640;

            // Instruction label
            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly       = true,
                Multiline      = true,
                BorderStyle    = System.Windows.Forms.BorderStyle.None,
                BackColor      = wantedCallsPanel.BackColor,
                ForeColor      = System.Drawing.SystemColors.ControlText,
                Location       = new System.Drawing.Point(left, y),
                Size           = new System.Drawing.Size(w, 60),
                Text           = "Enter callsigns to always elevate in priority (one per line, or comma/space separated).\r\n" +
                                 "Examples: W1AW/0, VP8SGI, 3Y0K\r\n" +
                                 "Matching calls receive the \"Always Wanted Calls\" category. Case-insensitive. Duplicates are ignored.",
                TabStop        = false,
                Font           = font,
            };
            wantedCallsPanel.Controls.Add(instrBox);
            y += 68;

            // Edit box label
            var editLabel = new System.Windows.Forms.Label
            {
                Text           = "Wanted callsigns:",
                AutoSize       = true,
                Location       = new System.Drawing.Point(left, y),
                Font           = font,
                TabStop        = false,
            };
            wantedCallsPanel.Controls.Add(editLabel);
            y += 20;

            // Multiline text box
            wantedCallsTextBox = new System.Windows.Forms.TextBox
            {
                Multiline      = true,
                ScrollBars     = System.Windows.Forms.ScrollBars.Vertical,
                Location       = new System.Drawing.Point(left, y),
                Size           = new System.Drawing.Size(w, 220),
                TabIndex       = 0,
                AccessibleName = "Wanted callsigns",
                Font           = font,
            };
            // Populate from current wanted calls (sorted for readability)
            var sorted = new List<string>(wsjtxClient.wantedCalls);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            wantedCallsTextBox.Text = string.Join(Environment.NewLine, sorted);
            wantedCallsPanel.Controls.Add(wantedCallsTextBox);
            y += 228;

            // Checkbox: alert when wanted call heard anywhere
            _wantedCallAnywhereCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Alert when wanted call is heard anywhere",
                Checked        = ctrl.wantedCallAnywhereEnabled,
                Location       = new System.Drawing.Point(left, y),
                AutoSize       = true,
                TabIndex       = 1,
                Font           = font,
                AccessibleName = "Alert when wanted call is heard anywhere",
            };
            wantedCallsPanel.Controls.Add(_wantedCallAnywhereCheckBox);
        }

        private void SaveWantedCallsTab()
        {
            if (wantedCallsTextBox == null) return;
            var raw = wantedCallsTextBox.Text ?? string.Empty;
            // Parse: accept newlines, commas, and spaces as separators
            var tokens = raw.Split(new char[] { '\r', '\n', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tok in tokens)
            {
                string call = tok.Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(call))
                    normalized.Add(call);
            }
            ctrl.ApplyAndSaveWantedCalls(normalized);
            ctrl.wantedCallAnywhereEnabled = _wantedCallAnywhereCheckBox?.Checked ?? false;
        }

        // ===== SPOT WATCH TAB =====

        private void BuildSpotWatchTab()
        {
            spotWatchPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 8;
            const int w = 640;

            // Instruction label
            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly       = true,
                Multiline      = true,
                BorderStyle    = System.Windows.Forms.BorderStyle.None,
                BackColor      = spotWatchPanel.BackColor,
                ForeColor      = System.Drawing.SystemColors.ControlText,
                Location       = new System.Drawing.Point(left, y),
                Size           = new System.Drawing.Size(w, 60),
                Text           = "Enter callsigns to watch for \"last spotted\" reports via PSKReporter (one per line, or comma/space separated).\r\n" +
                                 "Examples: K2A, W1AW/13\r\n" +
                                 "Separate from Wanted Calls -- adding a call here has no effect on call-queue priority.",
                TabStop        = false,
                Font           = font,
            };
            spotWatchPanel.Controls.Add(instrBox);
            y += 68;

            // Edit box label
            var editLabel = new System.Windows.Forms.Label
            {
                Text           = "Watched callsigns:",
                AutoSize       = true,
                Location       = new System.Drawing.Point(left, y),
                Font           = font,
                TabStop        = false,
            };
            spotWatchPanel.Controls.Add(editLabel);
            y += 20;

            // Multiline text box
            spotWatchCallsTextBox = new System.Windows.Forms.TextBox
            {
                Multiline      = true,
                ScrollBars     = System.Windows.Forms.ScrollBars.Vertical,
                Location       = new System.Drawing.Point(left, y),
                Size           = new System.Drawing.Size(w, 220),
                TabIndex       = 0,
                AccessibleName = "Watched callsigns",
                Font           = font,
            };
            // Populate from current spot watch list (sorted for readability)
            var sorted = new List<string>(wsjtxClient.spotWatchCalls);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            spotWatchCallsTextBox.Text = string.Join(Environment.NewLine, sorted);
            spotWatchPanel.Controls.Add(spotWatchCallsTextBox);
            y += 228;

            // Checkbox: show the Spot Watch list in the main window
            _showSpotWatchCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Show Spot Watch list in main window",
                Checked        = ctrl.showSpotWatch,
                Location       = new System.Drawing.Point(left, y),
                AutoSize       = true,
                TabIndex       = 1,
                Font           = font,
                AccessibleName = "Show Spot Watch list in main window",
            };
            spotWatchPanel.Controls.Add(_showSpotWatchCheckBox);
            y += 24;

            // Spot Watch display now requires Advanced Call Layout to be enabled.
            _advUiDependentControls?.Add(_showSpotWatchCheckBox);
            UpdateAdvUiDependentEnabled();

            // Sort order for the Spot Watch list -- separate from row field order
            // (Alt+I), which only controls which fields appear, not the row order.
            var sortLabel = new System.Windows.Forms.Label
            {
                Text           = "Sort by:",
                AutoSize       = true,
                Location       = new System.Drawing.Point(left, y + 3),
                Font           = font,
                TabStop        = false,
            };
            spotWatchPanel.Controls.Add(sortLabel);

            _spotWatchSortCb = new System.Windows.Forms.ComboBox
            {
                DropDownStyle  = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location       = new System.Drawing.Point(left + 60, y),
                Size           = new System.Drawing.Size(160, 21),
                TabIndex       = 2,
                Font           = font,
                AccessibleName = "Spot Watch sort order",
            };
            _spotWatchSortCb.Items.AddRange(new object[] { "Callsign (A-Z)", "Even/Odd Period", "SNR (Strongest First)" });
            int sortIdx = (ctrl.spotWatchSortKey ?? "callsign").ToLowerInvariant() == "evenodd" ? 1
                : (ctrl.spotWatchSortKey ?? "callsign").ToLowerInvariant() == "snr" ? 2 : 0;
            _spotWatchSortCb.SelectedIndex = sortIdx;
            spotWatchPanel.Controls.Add(_spotWatchSortCb);
        }

        private void SaveSpotWatchTab()
        {
            if (spotWatchCallsTextBox == null) return;
            var raw = spotWatchCallsTextBox.Text ?? string.Empty;
            // Parse: accept newlines, commas, and spaces as separators
            var tokens = raw.Split(new char[] { '\r', '\n', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tok in tokens)
            {
                string call = tok.Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(call))
                    normalized.Add(call);
            }
            ctrl.ApplyAndSaveSpotWatchCalls(normalized);
            ctrl.showSpotWatch = _showSpotWatchCheckBox?.Checked ?? false;

            string[] sortKeys = { "callsign", "evenodd", "snr" };
            int idx = _spotWatchSortCb?.SelectedIndex ?? 0;
            ctrl.spotWatchSortKey = sortKeys[idx >= 0 && idx < sortKeys.Length ? idx : 0];
            ctrl.RefreshSpotWatchDisplay();
        }

        // ===== RADIO TAB (self-sufficiency plan, Phase 1) =====

        private System.Windows.Forms.ComboBox _radioRigModelCombo;
        private System.Windows.Forms.ComboBox _radioComPortTextBox;
        private System.Windows.Forms.ComboBox _radioBaudRateTextBox;
        private System.Windows.Forms.ComboBox _radioPttMethodCombo;
        private System.Windows.Forms.CheckBox _radioUseExternalCheckBox;
        private System.Windows.Forms.TextBox _radioHostTextBox;
        private System.Windows.Forms.TextBox _radioPortTextBox;
        private System.Windows.Forms.CheckBox _radioPttEnabledCheckBox;
        private System.Windows.Forms.Button _radioTestButton;
        private AnnouncingLabel _radioTestResultLabel;

        private System.Windows.Forms.TextBox _engineMyCallTextBox;
        private System.Windows.Forms.TextBox _engineMyGridTextBox;
        // Nexus contesting foundation, phase 1: Station & Operator page (BuildStationOperatorTab/
        // SaveStationOperatorTab, StationSettings.cs).
        private System.Windows.Forms.TextBox _stationOperatorCallTextBox;
        private System.Windows.Forms.TextBox _stationOperatorNameTextBox;
        private System.Windows.Forms.TextBox _stationContestEmailTextBox;
        private System.Windows.Forms.TextBox _stationQthStateTextBox;
        private System.Windows.Forms.TextBox _stationCountyTextBox;
        private System.Windows.Forms.TextBox _stationMyParkTextBox;
        private System.Windows.Forms.TextBox _stationArrlSectionTextBox;
        private System.Windows.Forms.TextBox _stationCqZoneTextBox;
        private System.Windows.Forms.TextBox _stationItuZoneTextBox;
        private System.Windows.Forms.ComboBox _engineAudioDeviceCombo;
        private System.Windows.Forms.ComboBox _engineAudioOutputDeviceCombo;
        // T13 fix, 2026-08-23: the audio input/output device combos' visible name for the
        // stored-empty-string "use whatever Windows currently has as its default" choice --
        // previously a blank item with no accessible name to announce. internal (not private):
        // JimmyTests exercises the translation helpers directly.
        internal const string SystemDefaultDeviceLabel = "System default";
        // 2026-10-01: an empty setting now shows an empty box -- "System default" (Windows'
        // default device) is no longer offered; a saved "System default" text still stores "".
        internal static string ToDisplayDeviceName(string stored) =>
            string.IsNullOrEmpty(stored) ? "" : stored;
        internal static string ToStoredDeviceName(string display) =>
            display == SystemDefaultDeviceLabel ? "" : display;

        // 2.0.64 -- audio devices are stored and matched by Windows friendly-name string, not a
        // stable endpoint id, so a driver update / feature update / USB re-enumeration that
        // renames an endpoint ("Speakers (USB Audio CODEC)" -> "Speakers (2- USB Audio CODEC)")
        // leaves a perfectly valid stored name that no longer resolves. When that happens the
        // engine falls back to the system default at runtime while the INI keeps the operator's
        // choice. This surfaces the mismatch -- to the diag log, and as a non-stealing gray hint
        // beside the combo -- WITHOUT changing the stored value: Jimmy never replaces the
        // operator's saved device with a resolved/fallback name (see NativeEngineSettings and
        // SaveRadioTab, which round-trip whatever text the combo holds). Returns the extra
        // vertical space consumed (0 when the device is present or empty), so the caller can keep
        // laying out controls below it.
        private int NoteIfSavedAudioDeviceUnavailable(System.Windows.Forms.ComboBox combo, string storedName, string kind, int left, int y)
        {
            if (string.IsNullOrWhiteSpace(storedName)) return 0;

            foreach (var it in combo.Items)
                if (string.Equals(it as string, storedName, StringComparison.OrdinalIgnoreCase))
                    return 0;   // present -- nothing to warn about

            var available = new System.Collections.Generic.List<string>();
            foreach (var it in combo.Items)
                if (it is string s && s != SystemDefaultDeviceLabel) available.Add(s);
            wsjtxClient?.DebugOutput($"[audio] saved {kind} audio device '{storedName}' is NOT among the devices currently available: " +
                (available.Count > 0 ? string.Join(", ", available) : "(none enumerated)") +
                " -- keeping the saved selection; the engine falls back to the system default until it reappears");

            var warn = new System.Windows.Forms.Label
            {
                Text           = "Saved device not currently available - check the device/driver. Your selection is kept.",
                AutoSize       = true,
                ForeColor      = System.Drawing.Color.FromArgb(150, 90, 0),
                Location       = new System.Drawing.Point(left, y),
                Font           = new System.Drawing.Font("Microsoft Sans Serif", 8.25F),
                TabStop        = false,
                AccessibleName = $"Saved {kind} audio device is not currently available; your selection is kept",
            };
            decodeEnginePanel.Controls.Add(warn);
            return 18;
        }

        // 2026-09-23 redesign: these used to drive the Engine Host's own per-application Windows
        // Volume Mixer session volume (ProcessAudioSessionVolume) -- they now drive the Windows
        // ENDPOINT (device) master volume for the selected input/output device instead
        // (AudioEndpointMasterVolume), saved in the profile ini as ctrl.NativeEngine.
        // InputMasterLevelPercent/OutputMasterLevelPercent. The old per-application OUTPUT level
        // still exists as a hidden, ini-only setting (EngineAudioOutputAppLevel), applied once the
        // engine's own render session appears -- see WsjtxClient.Direct.cs's
        // ApplyEngineOutputAppLevelOnceAvailable. The old input one is removed (2026-09-26).
        private System.Windows.Forms.NumericUpDown _radioInputMasterLevelUpDown;
        private System.Windows.Forms.NumericUpDown _radioOutputMasterLevelUpDown;
        private System.Windows.Forms.TextBox _dxClusterAddressTextBox;
        private System.Windows.Forms.CheckBox _radioPttDataSourceCheckBox;
        private System.Windows.Forms.ComboBox _radioPttSerialPortCombo;
        private System.Windows.Forms.GroupBox _radioModeGroupBox;
        private System.Windows.Forms.RadioButton _radioModeNoneRb;
        private System.Windows.Forms.RadioButton _radioModeUsbRb;
        private System.Windows.Forms.RadioButton _radioModeDataPktRb;
        private System.Windows.Forms.GroupBox _radioSplitGroupBox;
        private System.Windows.Forms.RadioButton _radioSplitNoneRb;
        private System.Windows.Forms.RadioButton _radioSplitRigRb;
        private System.Windows.Forms.RadioButton _radioSplitFakeItRb;
        private System.Windows.Forms.CheckBox _radioHaltTxOnHighSwrCheckBox;
        private System.Windows.Forms.NumericUpDown _radioSwrHaltThresholdUpDown;
        private System.Windows.Forms.NumericUpDown _radioAudioStepUpDown;
        private System.Windows.Forms.CheckBox _radioRememberTxLevelPerBandCheckBox;
        private System.Windows.Forms.CheckBox _radioExplainMeterReadingsCheckBox;
        private System.Windows.Forms.ComboBox _radioMeterFeedbackCombo;
        private System.Windows.Forms.GroupBox _radioTxLevelGroupBox;
        private System.Windows.Forms.TextBox _radioConfirmedBandBox;
        private System.Windows.Forms.NumericUpDown _radioEngineTxLevelUpDown;
        private AnnouncingLabel _radioEngineTxLevelStatusLabel;
        private System.Windows.Forms.Timer _radioTxLevelRefreshTimer;
        private System.Windows.Forms.Timer _decodeStatusTimer;
        private System.Windows.Forms.TextBox _decodeStatusBox;
        private bool _radioEngineTxLevelSuppressChange;
        private bool _radioEngineTxLevelApplying;
        private decimal _radioEngineTxLevelLastConfirmedPercent = 90m;
        private decimal? _radioEngineTxLevelPendingPercent;

        private System.Windows.Forms.ComboBox _decodeDepthCombo;
        private System.Windows.Forms.NumericUpDown _decodeFLowUpDown;
        private System.Windows.Forms.NumericUpDown _decodeFHighUpDown;
        private System.Windows.Forms.CheckBox _decodeApDecodeCheckBox;
        private System.Windows.Forms.CheckBox _decodeApCqOnlyCheckBox;
        private System.Windows.Forms.CheckBox _decodeSingleDecodeCheckBox;
        private System.Windows.Forms.ComboBox _decodeFt8DecoderCombo;
        private System.Windows.Forms.ComboBox _decodeFt4DecoderCombo;
        private System.Windows.Forms.ComboBox _decodeJtdxPresetCombo;
        private System.Windows.Forms.NumericUpDown _decodeJtdxCyclesUpDown;
        private System.Windows.Forms.NumericUpDown _decodeJtdxSensitivityUpDown;
        private System.Windows.Forms.NumericUpDown _decodeJtdxRxSensitivityUpDown;
        private System.Windows.Forms.NumericUpDown _decodeJtdxThreadsUpDown;
        private System.Windows.Forms.NumericUpDown _decodeJtdxCandThinUpDown;
        private System.Windows.Forms.CheckBox _decodeJtdxWideDxCheckBox;
        private System.Windows.Forms.CheckBox _decodeJtdxSwlCheckBox;
        private static readonly string[] DecoderKeys = { "standard", "jtdx" };
        private static readonly string[] JtdxPresetKeys = { "easy", "keen", "ludicrous", "custom" };

        // Working copy, cloned from ctrl.Frequencies.Bands when the dialog opens, mutated freely
        // by Add/Remove/edit within this session, only committed back in SaveFrequenciesTab (OK
        // button) -- Cancel just discards this instance, same pending-until-OK shape as the
        // Hotkeys panel's own _pendingKeys.
        private List<FrequencyEntry>[] _pendingFreqBands;
        private System.Windows.Forms.ListBox _freqListBox;
        private List<FrequencyEntry> _freqListBoxEntries;      // parallel to _freqListBox.Items
        private List<int> _freqListBoxBandIdx;                 // parallel to _freqListBox.Items -- which band each row belongs to
        private System.Windows.Forms.NumericUpDown _freqValueUpDown;
        private System.Windows.Forms.CheckBox _freqMainCheck;   // "Main frequency for this band" (2026-12-26)
        // T18 fix, 2026-08-23: lets the operator configure FrequencyEntry.Sideband per row --
        // previously RetuneBand hardcoded "USB" for every entry with no way to change it.
        private System.Windows.Forms.ComboBox _freqSidebandCombo;
        private HotkeyCaptureBox _freqHotkeyCaptureBox;
        private System.Windows.Forms.Button _freqClearHotkeyButton;
        private System.Windows.Forms.Button _freqAddButton;
        private System.Windows.Forms.Button _freqRemoveButton;
        // Re-entrancy guard: true while code (not the operator) is setting field values to
        // reflect a newly-selected list entry -- keeps those programmatic updates from being
        // mistaken for edits and written back into the entry that's only just been read FROM.
        private bool _freqUpdatingFields;

        // ===== NOTIFICATIONS TAB fields =====
        // Working copy, cloned from ctrl.Notifications.Policies when the dialog opens -- same
        // pending-until-OK shape as every other tab here (Hotkeys' _pendingKeys, Frequencies'
        // _pendingFreqBands). The template STRING is the only thing persisted per type; the
        // variable checklist and its order are always re-derived FROM that string (via
        // NotificationTemplateEngine.ParseComponents), never stored separately -- see
        // RefreshNotifyVarsList's own comment.
        private Dictionary<NotificationEventType, NotificationPolicy> _pendingNotifyPolicies;
        private List<NotificationEventType> _notifyTypeOrder;
        private System.Windows.Forms.CheckedListBox _notifyTypesListBox;
        // 2026-09-04 rebuild: a plain (single-select) list of the fields VALID for the selected
        // event -- "Insert field" adds one to the template, Move Earlier/Later reorder it within
        // the template. Replaces the old CheckedListBox where "checked" meant "used in template"
        // (confusing with JAWS).
        private System.Windows.Forms.ListBox _notifyVarsListBox;
        private List<NotificationVariable> _notifyVarsListEntries;   // parallel to _notifyVarsListBox.Items
        private System.Windows.Forms.Button _notifyInsertFieldButton;
        private System.Windows.Forms.Button _notifyVarMoveUpButton;
        private System.Windows.Forms.Button _notifyVarMoveDownButton;
        private System.Windows.Forms.TextBox _notifyTemplateTextBox;
        // Per-event delivery-timing combo. Backed by NotificationPolicy.SpeakWhen (the PRIMARY
        // boundary -- also what routine-status clause composition uses).
        private System.Windows.Forms.ComboBox _notifySpeakWhenComboBox;
        // Per-event EXTRA delivery boundaries (2026-09-09): a published notification can be
        // spoken at more than one boundary at once. Checked items, together with the primary
        // from the combo above, become NotificationPolicy.SpeakWhenSet. Disabled for
        // routine-status clause rows (they compose into one utterance).
        private System.Windows.Forms.CheckedListBox _notifySpeakWhenExtraList;
        private SpeakWhen[] _notifySpeakWhenExtraValues = System.Array.Empty<SpeakWhen>();
        // Per-event status-area delivery choice (2026-09-09): Normal / Send immediately /
        // Latest only. Backed by NotificationPolicy.StatusDelivery. Disabled for clause rows.
        private System.Windows.Forms.ComboBox _notifyStatusDeliveryComboBox;
        // The GLOBAL "when to speak the routine RX/TX/QSO status line" combo -- routine status is
        // not a NotificationEventType. Backed by Controller.routineStatusSpeakWhen.
        private System.Windows.Forms.ComboBox _notifyRoutineStatusSpeakWhenComboBox;
        // Per-event speech-eligibility (Always / During a QSO only / Outside a QSO only / Never),
        // backed by NotificationPolicy.Condition; and the global routine-status one backed by
        // Controller.routineStatusCondition.
        private System.Windows.Forms.ComboBox _notifyDuringQsoComboBox;
        private System.Windows.Forms.ComboBox _notifyRoutineStatusDuringQsoComboBox;
        private System.Windows.Forms.CheckBox _suppressReceiveDuringTxCheckBox;
        // Moved here from the General tab (2026-09-04) so all automatic-speech behaviour is in
        // one place. Same Controller.announceImportantAlertsWhenFocusElsewhere setting/key.
        private System.Windows.Forms.CheckBox _notifyAnnounceOffFocusCheckBox;
        private System.Windows.Forms.CheckBox _notifyRepeatUnchangedTargetActivityCheckBox;
        private System.Windows.Forms.CheckBox _notifyQueueSpeechCheckBox;
        private System.Windows.Forms.CheckBox _notifyJoinReplyWithTransmitCheckBox;
        private System.Windows.Forms.CheckBox _notifyStayOnStatusLineCheckBox;
        private System.Windows.Forms.NumericUpDown _notifyRepeatSecondsUpDown;
        private System.Windows.Forms.NumericUpDown _notifyThrottleMsUpDown;
        private System.Windows.Forms.CheckBox _notifySuppressUnchangedCheckBox;
        private System.Windows.Forms.ComboBox _notifyPriorityComboBox;
        private AnnouncingLabel _notifyValidationLabel;
        // Plain-language explanation of the current condition + timing + priority combination,
        // and (for a routine-status wording row) a note that those controls don't apply.
        private System.Windows.Forms.Label _notifyDeliveryExplainLabel;
        private System.Windows.Forms.Label _notifyClauseNoteLabel;
        // The routine-status wording rows -- their per-event condition/timing/priority/repeat are
        // not meaningful (they are clauses of the one routine status utterance).
        private static readonly HashSet<NotificationEventType> _routineClauseTypes = new HashSet<NotificationEventType>
        {
            NotificationEventType.ReceiveCycleSummary, NotificationEventType.ReceiveCycleSummaryCq,
            NotificationEventType.ReceiveStateSummary,
            NotificationEventType.OperatingModeSummary, NotificationEventType.QsoStarted,
            NotificationEventType.QsoCompleted, NotificationEventType.TxMessageChanged,
            NotificationEventType.ReceivedReply, NotificationEventType.NoDecodeWarning,
        };
        // Re-entrancy guard, same role as _freqUpdatingFields above: true while code is
        // populating fields from a newly-selected type/re-synced template, so those
        // programmatic changes never get mistaken for operator edits.
        private bool _notifyUpdatingFields;

        // Codex #7: the Global speech behaviour controls are now PENDING until OK, like the
        // per-event policies -- Cancel discards them. Seeded from ctrl.* in BuildNotificationsTab,
        // committed by SaveNotificationsTab. (The two checkboxes were already pending via
        // SaveNotificationsTab; these two combos used to mutate Controller + persist immediately.)
        private SpeakWhen _pendingRoutineStatusSpeakWhen;
        private SpeakCondition _pendingRoutineStatusCondition;
        // 2026-09-05: the two receive-side role scopes (advanced call layout). Pending until OK,
        // like the routine combos above. Seeded from ctrl.Notifications in BuildNotificationsTab.
        private System.Windows.Forms.ComboBox _notifyReceiveSideIdScopeComboBox;
        private System.Windows.Forms.ComboBox _notifyReceiveCountScopeComboBox;
        private ReceiveSideScope _pendingReceiveSideIdScope;
        private ReceiveSideScope _pendingReceiveCountScope;
        // 2026-09-10: Receive cycle summary's own opt-in "clear when it becomes empty" checkbox.
        // A plain checkbox (no pending variable needed) -- read directly from .Checked in
        // SaveNotificationsTab, same as _suppressReceiveDuringTxCheckBox / _notifyAnnounceOffFocusCheckBox.
        private System.Windows.Forms.CheckBox _notifyClearReceiveCycleSummaryWhenEmptyCheckBox;
        // Combo position -> ReceiveSideScope. Order matches the enum so position == (int)value.
        private static readonly ReceiveSideScope[] _receiveSideScopeValues =
        {
            ReceiveSideScope.Both, ReceiveSideScope.RxSideOnly,
            ReceiveSideScope.TxSideOnly, ReceiveSideScope.Neither,
        };
        private static readonly string[] _receiveSideScopeLabels =
        {
            "Both sides", "Current RX side only", "Current TX side only", "Neither side",
        };
        // Position -> SpeakWhen for the GLOBAL routine timing combo (Codex #5: "After the QSO
        // ends" is dropped when the global condition is "Only during a QSO").
        private SpeakWhen[] _routineTimingComboValues = System.Array.Empty<SpeakWhen>();

        private void BuildRadioTab()
        {
            radioPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 8;
            const int w = 640;

            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly       = true,
                Multiline      = true,
                BorderStyle    = System.Windows.Forms.BorderStyle.None,
                BackColor      = radioPanel.BackColor,
                ForeColor      = System.Drawing.SystemColors.ControlText,
                Location       = new System.Drawing.Point(left, y),
                Size           = new System.Drawing.Size(w, 48),
                // T9 fix, 2026-08-23 (CONFIRMED bug): "power" removed -- RFPOWER polling/control
                // was intentionally retired (front-panel RF output power is authoritative; Jimmy
                // never polls or sets it). Now describes only what Hamlib rigctld actually adds:
                // CAT frequency tracking, a real S-meter, and SWR.
                Text           = "Jimmy Next controls your radio through Hamlib rigctld: frequency tracking, the " +
                                 "S-meter, SWR and PTT. Choose your radio model and its COM port. RF output power is " +
                                 "always controlled from the radio's own front panel, never by Jimmy.",
                TabStop        = false,
                Font           = font,
            };
            radioPanel.Controls.Add(instrBox);
            y += 56;

            // 2026-10-01: the Receive Only / Hamlib choice is gone -- Hamlib rigctld is the only way
            // Jimmy Next controls a radio (with no CAT connection there is no radio).
            y += 8;

            var rigModelLabel = new System.Windows.Forms.Label
            {
                Text = "Rig model:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(rigModelLabel);
            y += 20;

            _radioRigModelCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(320, 21),
                TabIndex = 2,
                Font = font,
                AccessibleName = "Rig model",
            };
            // Live list from the bundled rigctl.exe itself (Resources\hamlib\rigctl.exe --list)
            // -- always matches whichever Hamlib version actually ships with Jimmy, never a
            // separately maintained list that could drift out of sync with it. Sorted by
            // manufacturer then model so typing the first few letters of either jumps close to
            // the right entry (a plain DropDownList's own built-in incremental-search behavior).
            var rigModels = RigctldClient.ListRigModels();
            rigModels.Sort((a, b) =>
            {
                int c = string.Compare(a.Mfg, b.Mfg, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.Model, b.Model, StringComparison.OrdinalIgnoreCase);
            });
            bool foundCurrent = false;
            foreach (var m in rigModels)
            {
                _radioRigModelCombo.Items.Add(m.Display);
                if (m.Id.ToString() == (ctrl.Radio.RigModel ?? "").Trim()) foundCurrent = true;
            }
            // Never lose an already-configured value just because this Hamlib build's --list
            // didn't include it (or --list itself failed to run) -- keep it selectable and
            // selected rather than silently switching the operator to a different rig.
            string curRigModel = (ctrl.Radio.RigModel ?? "").Trim();
            if (!foundCurrent && curRigModel.Length > 0)
                _radioRigModelCombo.Items.Insert(0, $"(currently configured: {curRigModel})");
            if (curRigModel.Length > 0)
            {
                foreach (var item in _radioRigModelCombo.Items)
                {
                    string s = (string)item;
                    if (s.Contains($"({curRigModel})") || s == $"(currently configured: {curRigModel})")
                    {
                        _radioRigModelCombo.SelectedItem = s;
                        break;
                    }
                }
            }
            radioPanel.Controls.Add(_radioRigModelCombo);
            y += 28;

            var comPortLabel = new System.Windows.Forms.Label
            {
                Text = "COM port:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(comPortLabel);
            y += 20;

            // DropDownList (a closed list, not free-text DropDown) -- reported live, 2026-08-06,
            // as the more reliable style with JAWS; it also makes the "typed 4 instead of COM4"
            // class of mistake structurally impossible (rigctld launched with -r 4 -- not a real
            // Windows device path -- silently could never talk to the radio, and every symptom
            // that followed, from a hung Test-connection to a stalled S-meter poll, traced back
            // to that one bad string). Real detected ports come from
            // System.IO.Ports.SerialPort.GetPortNames(); the currently-saved value is always
            // included even if not currently detected (radio powered off/unplugged at the
            // moment Options happens to be open must never silently hide or lose the setting).
            _radioComPortTextBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(100, 21),
                TabIndex = 3,
                Font = font,
                AccessibleName = "COM port",
            };
            _radioComPortTextBox.Items.Add("");   // blank = not configured
            var detectedPorts = new System.Collections.Generic.List<string>(System.IO.Ports.SerialPort.GetPortNames());
            detectedPorts.Sort((a, b) =>
            {
                int an, bn;
                bool aNum = int.TryParse(new string(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(a, char.IsDigit))), out an);
                bool bNum = int.TryParse(new string(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(b, char.IsDigit))), out bn);
                return aNum && bNum ? an.CompareTo(bn) : string.CompareOrdinal(a, b);
            });
            foreach (var p in detectedPorts)
                _radioComPortTextBox.Items.Add(p);
            // Add the saved value verbatim (no suffix/decoration -- DropDownList's .Text IS the
            // selected item's exact text, so decorating it here would corrupt the actual saved
            // setting) if it's not already in the detected list, so a radio that's simply
            // powered off/unplugged right now never silently loses its configured port.
            if (!string.IsNullOrWhiteSpace(ctrl.Radio.ComPort) && !detectedPorts.Contains(ctrl.Radio.ComPort))
                _radioComPortTextBox.Items.Add(ctrl.Radio.ComPort);
            _radioComPortTextBox.Text = ctrl.Radio.ComPort;
            radioPanel.Controls.Add(_radioComPortTextBox);
            y += 32;

            var baudRateLabel = new System.Windows.Forms.Label
            {
                Text = "Baud rate (blank = Hamlib's default for this rig):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(baudRateLabel);
            y += 20;

            // DropDownList (closed list), not free-text DropDown -- reported live, 2026-08-06, as
            // the more reliable style with JAWS. If the saved rate isn't one of the standard
            // ones it's still added to the list below (so an unusual real value is never
            // silently discarded), just not typeable ad hoc anymore.
            _radioBaudRateTextBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(100, 21),
                TabIndex = 4,
                Font = font,
                AccessibleName = "Baud rate",
            };
            // Standard RS-232 rates, same set real WSJT-X's own Radio tab offers.
            _radioBaudRateTextBox.Items.Add("");   // blank = Hamlib's own default
            var standardBauds = new[] { "1200", "4800", "9600", "19200", "38400", "57600", "115200" };
            foreach (var rate in standardBauds)
                _radioBaudRateTextBox.Items.Add(rate);
            if (!string.IsNullOrWhiteSpace(ctrl.Radio.BaudRate) && System.Array.IndexOf(standardBauds, ctrl.Radio.BaudRate) < 0)
                _radioBaudRateTextBox.Items.Add(ctrl.Radio.BaudRate);
            _radioBaudRateTextBox.Text = ctrl.Radio.BaudRate;
            radioPanel.Controls.Add(_radioBaudRateTextBox);
            y += 32;

            _radioUseExternalCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Use an external rigctld instead of Jimmy's own bundled copy",
                Checked = ctrl.Radio.UseExternalRigctld,
                Location = new System.Drawing.Point(left, y),
                AutoSize = true,
                TabIndex = 5,
                Font = font,
                AccessibleName = "Use external rigctld",
            };
            _radioUseExternalCheckBox.CheckedChanged += (s, e) => UpdateRadioHostPortEnabled();
            radioPanel.Controls.Add(_radioUseExternalCheckBox);
            y += 28;

            var hostLabel = new System.Windows.Forms.Label
            {
                Text = "Host:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(hostLabel);

            _radioHostTextBox = new System.Windows.Forms.TextBox
            {
                Text = ctrl.Radio.RigctldHost,
                Location = new System.Drawing.Point(left + 45, y),
                Size = new System.Drawing.Size(120, 21),
                TabIndex = 6,
                Font = font,
                AccessibleName = "rigctld host",
            };
            radioPanel.Controls.Add(_radioHostTextBox);

            var portLabel = new System.Windows.Forms.Label
            {
                Text = "Port:",
                AutoSize = true,
                Location = new System.Drawing.Point(left + 175, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(portLabel);

            _radioPortTextBox = new System.Windows.Forms.TextBox
            {
                Text = ctrl.Radio.RigctldPort.ToString(),
                Location = new System.Drawing.Point(left + 215, y),
                Size = new System.Drawing.Size(60, 21),
                TabIndex = 7,
                Font = font,
                AccessibleName = "rigctld port",
            };
            radioPanel.Controls.Add(_radioPortTextBox);
            y += 32;

            _radioPttEnabledCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Use rigctld for PTT (instead of VOX)",
                Checked = ctrl.Radio.PttEnabled,
                Location = new System.Drawing.Point(left, y),
                AutoSize = true,
                TabIndex = 8,
                Font = font,
                AccessibleName = "Use rigctld for PTT",
            };
            radioPanel.Controls.Add(_radioPttEnabledCheckBox);

            // Placed on the SAME row as the checkbox above (not a new row) -- the Radio tab
            // already hit a real Tab-unreachable overflow bug once today from adding rows one at
            // a time without re-checking the total against the tab's visible height; the fix
            // that time was splitting Decode Engine into its own tab, which isn't warranted for
            // one more field here, so this stays deliberately width-wise instead of tall-wise.
            var pttMethodLabel = new System.Windows.Forms.Label
            {
                Text = "PTT method:",
                AutoSize = true,
                Location = new System.Drawing.Point(left + 400, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(pttMethodLabel);

            _radioPttMethodCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 480, y),
                Size = new System.Drawing.Size(110, 21),
                TabIndex = 9,
                Font = font,
                AccessibleName = "PTT method",
            };
            foreach (PttMethod m in Enum.GetValues(typeof(PttMethod)))
                _radioPttMethodCombo.Items.Add(m.ToString());
            _radioPttMethodCombo.SelectedItem = ctrl.Radio.PttMethod.ToString();
            radioPanel.Controls.Add(_radioPttMethodCombo);
            y += 32;

            // WSJT-X Radio tab "PTT Method" > "Port" -- a separate serial port for RTS/DTR PTT
            // when it differs from the CAT port (an SO2R controller). Nexus's engine already
            // supported this (Settings.ptt_serial_port); it was just never exposed here before.
            var pttSerialPortLabel = new System.Windows.Forms.Label
            {
                Text = "PTT port (blank = same as CAT):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(pttSerialPortLabel);
            _radioPttSerialPortCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 260, y),
                Size = new System.Drawing.Size(100, 21),
                TabIndex = 10,
                Font = font,
                AccessibleName = "PTT port",
            };
            _radioPttSerialPortCombo.Items.Add("");
            foreach (var p in detectedPorts)
                _radioPttSerialPortCombo.Items.Add(p);
            if (!string.IsNullOrWhiteSpace(ctrl.Radio.PttSerialPort) && !detectedPorts.Contains(ctrl.Radio.PttSerialPort))
                _radioPttSerialPortCombo.Items.Add(ctrl.Radio.PttSerialPort);
            _radioPttSerialPortCombo.Text = ctrl.Radio.PttSerialPort;
            radioPanel.Controls.Add(_radioPttSerialPortCombo);
            y += 32;

            // Same row/placement family as real WSJT-X's own Radio tab, which puts its "Mode:
            // None/USB/Data-Pkt" choice right above "Test CAT" -- confirmed live, 2026-08-07, via
            // the operator's own JAWS navigation transcript of WSJT-X 3.0.0 rc1 mod's Radio tab.
            // Originally placed on Jimmy's Decode Engine tab instead (next to the audio device
            // pickers), which the operator flagged as the wrong location: WSJT-X keeps rig-mode
            // choices with its other CAT/PTT controls, not with audio device selection, and
            // Jimmy should match that grouping for anyone already familiar with WSJT-X's layout.
            // Real radio buttons now (all three of WSJT-X's choices, including None), not a
            // checkbox -- the operator flagged the old on/off checkbox as confusing, 2026-08-11.
            _radioModeGroupBox = new System.Windows.Forms.GroupBox
            {
                Text = "Mode",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(380, 45),
                TabIndex = 16,
                Font = font,
                AccessibleName = "Mode",
            };
            _radioModeNoneRb = new System.Windows.Forms.RadioButton
            {
                Text = "None", Location = new System.Drawing.Point(10, 18), AutoSize = true,
                TabIndex = 0, Font = font, Checked = ctrl.Radio.TxMode == RadioTxMode.None,
            };
            _radioModeUsbRb = new System.Windows.Forms.RadioButton
            {
                Text = "USB", Location = new System.Drawing.Point(130, 18), AutoSize = true,
                TabIndex = 1, Font = font, Checked = ctrl.Radio.TxMode == RadioTxMode.Usb,
            };
            _radioModeDataPktRb = new System.Windows.Forms.RadioButton
            {
                Text = "Data/Pkt", Location = new System.Drawing.Point(240, 18), AutoSize = true,
                TabIndex = 2, Font = font, Checked = ctrl.Radio.TxMode == RadioTxMode.DataPkt,
            };
            _radioModeGroupBox.Controls.Add(_radioModeNoneRb);
            _radioModeGroupBox.Controls.Add(_radioModeUsbRb);
            _radioModeGroupBox.Controls.Add(_radioModeDataPktRb);
            radioPanel.Controls.Add(_radioModeGroupBox);
            y += 52;

            // Matches real WSJT-X's own Radio tab "Transmit Audio Source: Mic / Data" choice
            // (Configuration.cpp's TX_audio_source_button_group) -- a SEPARATE control from
            // Mode above: that one changes the CAT *mode* command (M USB vs M PKTUSB); this one
            // changes the PTT command itself (RIG_PTT_ON vs RIG_PTT_ON_DATA), telling a rig with
            // separate mic/data audio inputs which one to key from. Confirmed live, 2026-08-07: a
            // real TS-590SG transmitted mic audio instead of the FT8 tone even though CAT mode
            // already correctly showed the DATA submode -- this is the actual fix for that, not
            // the Mode group above.
            _radioPttDataSourceCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Transmit Audio Source: Data (not Mic)",
                Checked = ctrl.Radio.PttDataSource,
                Location = new System.Drawing.Point(left, y),
                AutoSize = true,
                TabIndex = 17,
                Font = font,
                AccessibleName = "Transmit Audio Source Data not Mic",
            };
            radioPanel.Controls.Add(_radioPttDataSourceCheckBox);
            y += 32;

            // Rig Data section, packed two-controls-per-row like PTT Method above it -- same
            // "don't grow the tab tall enough to go Tab-unreachable" discipline. Matches WSJT-X's
            // own Radio tab "Rig Data" grouping (Split Operation, Poll Interval, Read/display
            // PWR+SWR, Halt Tx on high SWR) per the operator's own request and JAWS navigation
            // transcript of WSJT-X 3.0.0 rc1 mod, 2026-08-07 -- kept on THIS tab rather than a
            // separate one because the operator explicitly said WSJT-X has it all on one Radio
            // tab and Jimmy should match that. Real radio buttons now (all three of WSJT-X's
            // choices, including Fake It -- Engine::split_reduce/apply_tx_dial_shift already
            // fully implement it), not a checkbox.
            _radioSplitGroupBox = new System.Windows.Forms.GroupBox
            {
                Text = "Split Operation",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(380, 45),
                TabIndex = 18,
                Font = font,
                AccessibleName = "Split Operation",
            };
            _radioSplitNoneRb = new System.Windows.Forms.RadioButton
            {
                Text = "None", Location = new System.Drawing.Point(10, 18), AutoSize = true,
                TabIndex = 0, Font = font, Checked = ctrl.Radio.SplitMode == RadioSplitMode.None,
            };
            _radioSplitRigRb = new System.Windows.Forms.RadioButton
            {
                Text = "Rig", Location = new System.Drawing.Point(130, 18), AutoSize = true,
                TabIndex = 1, Font = font, Checked = ctrl.Radio.SplitMode == RadioSplitMode.Rig,
            };
            _radioSplitFakeItRb = new System.Windows.Forms.RadioButton
            {
                Text = "Fake It", Location = new System.Drawing.Point(240, 18), AutoSize = true,
                TabIndex = 2, Font = font, Checked = ctrl.Radio.SplitMode == RadioSplitMode.FakeIt,
            };
            _radioSplitGroupBox.Controls.Add(_radioSplitNoneRb);
            _radioSplitGroupBox.Controls.Add(_radioSplitRigRb);
            _radioSplitGroupBox.Controls.Add(_radioSplitFakeItRb);
            radioPanel.Controls.Add(_radioSplitGroupBox);
            y += 52;

            // Split Operation is HOW an audio offset is realized on the rig (CAT VFO split /
            // dial-shift emulation), independent of WHERE in the passband Jimmy receives and
            // transmits -- that is the Transmit tab's "Transmit frequency" chooser and the
            // Rx/Tx frequency hotkeys.
            var splitHelp = new System.Windows.Forms.Label
            {
                Text = "How the offset reaches the rig; the Rx/Tx audio frequency itself is on the Transmit tab.",
                Location = new System.Drawing.Point(left, y),
                AutoSize = true,
                Font = font,
            };
            radioPanel.Controls.Add(splitHelp);
            y += 24;

            _radioHaltTxOnHighSwrCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Halt Tx when SWR >",
                Checked = ctrl.Radio.HaltTxOnHighSwr,
                Location = new System.Drawing.Point(left, y),
                AutoSize = true,
                TabIndex = 19,
                Font = font,
                AccessibleName = "Halt Tx when SWR exceeds threshold",
                // Codex Audit 02 finding, 2026-08-21: AccessibleName stays terse per this
                // project's own "short, clear AccessibleName" rule -- the caveat belongs in
                // AccessibleDescription instead (JAWS/NVDA surface it on request, not on every
                // focus announcement). Real limits worth stating: this reads the engine's own
                // SNAPSHOT (radio.txSwr, DirectApplyStatus) roughly once a second, not
                // instantaneously, and only ever reports a value at all when the rig's own CAT
                // interface exposes SWR (not every rig does) -- it is a best-effort software
                // safeguard, never a substitute for a real hardware SWR/power protection circuit.
                AccessibleDescription = "Best-effort only, checked about once a second from the radio's own reported SWR reading when the rig provides one -- not a substitute for hardware protection.",
            };
            radioPanel.Controls.Add(_radioHaltTxOnHighSwrCheckBox);

            _radioSwrHaltThresholdUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 1.0m,
                Maximum = 10.0m,
                DecimalPlaces = 1,
                Increment = 0.1m,
                Value = (decimal)Math.Max(1.0, Math.Min(10.0, ctrl.Radio.SwrHaltThreshold)),
                Location = new System.Drawing.Point(left + 180, y),
                Size = new System.Drawing.Size(55, 21),
                TabIndex = 20,
                Font = font,
                AccessibleName = "SWR halt threshold",
            };
            radioPanel.Controls.Add(_radioSwrHaltThresholdUpDown);
            y += 32;

            // FT8/FT4 transmit tone level -- the engine's own software TX drive level (WSJT-X's
            // "Pwr" slider equivalent), NOT the Windows master input/output levels on the Decode
            // Engine tab. Grouped so the confirmed band, the live level, the F11/F12 step
            // size and the per-band option read as one thing. The band and the live level refresh
            // on a 1s timer (RadioTxLevelRefreshTick) because Options is modeless and F11/F12 can
            // move the level while this is open.
            _radioTxLevelGroupBox = new System.Windows.Forms.GroupBox
            {
                Text = "FT8/FT4 transmit tone level",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(390, 176),
                TabIndex = 26,
                Font = font,
                AccessibleName = "FT8 FT4 transmit tone level",
            };

            var txLevelHelp = new System.Windows.Forms.Label
            {
                Text = "The engine's FT8/FT4 transmit tone (drive) level -- the software \"Pwr\" control. " +
                       "Separate from the radio input and output levels above.",
                Location = new System.Drawing.Point(10, 18),
                Size = new System.Drawing.Size(372, 40),
                Font = font,
                TabStop = false,
            };
            _radioTxLevelGroupBox.Controls.Add(txLevelHelp);

            var confirmedBandLabel = new System.Windows.Forms.Label
            {
                Text = "Confirmed band:",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 65),
                Font = font,
                TabStop = false,
            };
            _radioTxLevelGroupBox.Controls.Add(confirmedBandLabel);

            _radioConfirmedBandBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Text = "(reading...)",
                Location = new System.Drawing.Point(125, 62),
                Size = new System.Drawing.Size(150, 21),
                TabIndex = 0,
                Font = font,
                AccessibleName = "Confirmed band",
            };
            _radioTxLevelGroupBox.Controls.Add(_radioConfirmedBandBox);

            var engineTxLevelLabel = new System.Windows.Forms.Label
            {
                Text = "Current level (%):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 92),
                Font = font,
                TabStop = false,
            };
            _radioTxLevelGroupBox.Controls.Add(engineTxLevelLabel);

            _radioEngineTxLevelUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 0m,
                Maximum = 100m,
                DecimalPlaces = 1,
                Increment = 0.5m,
                Value = 90m,
                Enabled = false,
                Location = new System.Drawing.Point(125, 89),
                Size = new System.Drawing.Size(64, 21),
                TabIndex = 1,
                Font = font,
                AccessibleName = "Engine transmit tone level percent",
                AccessibleDescription = "The FT8/FT4 transmit tone drive level inside the engine, in 0.5 percent steps. " +
                    "Separate from the Radio input/output master level on the Audio page. Sent to the " +
                    "engine live; the shown value only changes once the engine confirms it.",
            };
            _radioTxLevelGroupBox.Controls.Add(_radioEngineTxLevelUpDown);

            _radioEngineTxLevelStatusLabel = new AnnouncingLabel
            {
                Text = "",
                // Two lines' room inside the group: on one line the longer messages ran out
                // past the group's right edge.
                AutoSize = false,
                Location = new System.Drawing.Point(200, 86),
                Size = new System.Drawing.Size(182, 30),
                Font = font,
                TabStop = false,
                AccessibleName = "Engine transmit tone level status",
            };
            _radioTxLevelGroupBox.Controls.Add(_radioEngineTxLevelStatusLabel);

            var audioStepLabel = new System.Windows.Forms.Label
            {
                Text = "F11/F12 step (dB):",
                AutoSize = true,
                Location = new System.Drawing.Point(10, 119),
                Font = font,
                TabStop = false,
            };
            _radioTxLevelGroupBox.Controls.Add(audioStepLabel);

            _radioAudioStepUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = (decimal)RadioSettings.AudioStepDbMin,
                Maximum = (decimal)RadioSettings.AudioStepDbMax,
                DecimalPlaces = 1,
                Increment = 0.1m,
                Value = (decimal)Math.Max(RadioSettings.AudioStepDbMin, Math.Min(RadioSettings.AudioStepDbMax, ctrl.Radio.AudioStepDb)),
                Location = new System.Drawing.Point(125, 116),
                Size = new System.Drawing.Size(64, 21),
                TabIndex = 2,
                Font = font,
                AccessibleName = "F11 F12 audio level step dB",
            };
            _radioTxLevelGroupBox.Controls.Add(_radioAudioStepUpDown);

            _radioRememberTxLevelPerBandCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Remember F11/F12 audio level per band and mode",
                Checked = ctrl.Radio.RememberTxLevelPerBand,
                AutoSize = true,
                Location = new System.Drawing.Point(10, 145),
                Font = font,
                TabIndex = 3,
                AccessibleName = "Remember F11 F12 audio level per band and mode",
            };
            _radioTxLevelGroupBox.Controls.Add(_radioRememberTxLevelPerBandCheckBox);

            radioPanel.Controls.Add(_radioTxLevelGroupBox);
            y += 184;

            _radioEngineTxLevelUpDown.ValueChanged += RadioEngineTxLevelUpDown_ValueChanged;
            InitRadioEngineTxLevelControl();

            _radioExplainMeterReadingsCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Explain meter readings (Alt+Q)",
                Checked = ctrl.Radio.ExplainMeterReadings,
                AutoSize = true,
                Location = new System.Drawing.Point(left, y),
                Font = font,
                TabIndex = 28,
                AccessibleName = "Explain meter readings",
                AccessibleDescription = "When on, the Alt+Q power and SWR check adds a short plain-language hint to each reading, such as \"good\" or \"reduce audio\", and includes the radio's S-meter in S-units while receiving.",
            };
            radioPanel.Controls.Add(_radioExplainMeterReadingsCheckBox);
            y += 32;

            // Meter feedback while setting the drive with F11/F12 (TxMeterFeedback). Items in
            // TxMeterFeedbackMode order. The tone plays on the PC speaker, never the radio's device.
            radioPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Meter feedback while tuning or pressing F11/F12:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            });
            _radioMeterFeedbackCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 300, y),
                Size = new System.Drawing.Size(140, 21),
                Font = font,
                TabIndex = 30,
                AccessibleName = "Meter feedback",
                AccessibleDescription = "While tuning, and for a few seconds after F11 or F12 while transmitting: a tone whose pitch rises as ALC rises, spoken power and ALC readings, both, or off.",
            };
            _radioMeterFeedbackCombo.Items.AddRange(new object[] { "Off", "Tone", "Speech", "Tone and speech" });
            _radioMeterFeedbackCombo.SelectedIndex = (int)ctrl.Radio.TxMeterFeedback;
            radioPanel.Controls.Add(_radioMeterFeedbackCombo);
            y += 32;

            _radioTestButton = new System.Windows.Forms.Button
            {
                Text = "Test connection",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(120, 24),
                TabIndex = 31,
                Font = font,
                AccessibleName = "Test radio connection",
            };
            _radioTestButton.Click += RadioTestButton_Click;
            radioPanel.Controls.Add(_radioTestButton);

            _radioTestResultLabel = new AnnouncingLabel
            {
                Text = "",
                AccessibleName = "Radio test result",
                AutoSize = true,
                Location = new System.Drawing.Point(left + 130, y + 4),
                Font = font,
                TabStop = false,
            };
            radioPanel.Controls.Add(_radioTestResultLabel);
            y += 40;

            UpdateRadioHostPortEnabled();
            UpdateSwrHaltEnabled();
        }

        // Engine "FT8/FT4 transmit tone level" group (Radio tab). Seeds the readouts from the
        // engine's current confirmed state and starts the 1s refresh so F11/F12 presses and band
        // changes made while this modeless dialog is open stay reflected here.
        private void InitRadioEngineTxLevelControl()
        {
            RadioTxLevelRefreshTick(null, null);
            if (_radioTxLevelRefreshTimer == null)
            {
                _radioTxLevelRefreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
                _radioTxLevelRefreshTimer.Tick += RadioTxLevelRefreshTick;
            }
            _radioTxLevelRefreshTimer.Start();
        }

        // Keeps "Confirmed band" and -- only when the operator isn't mid-edit and no change is in
        // flight -- the displayed engine level in step with the engine's own state. Never steals
        // focus: updates label text and, when idle, the spinner value only. When the engine has no
        // confirmed level (not connected / no snapshot yet) the spinner is disabled with an honest
        // status rather than showing a guessed number.
        private void RadioTxLevelRefreshTick(object sender, EventArgs e)
        {
            if (_radioEngineTxLevelUpDown == null || _radioEngineTxLevelUpDown.IsDisposed
                || _radioConfirmedBandBox == null) return;

            string band = wsjtxClient?.CurrentBandStr;
            band = string.IsNullOrEmpty(band) ? "not yet known" : band;
            if (_radioConfirmedBandBox.Text != band) _radioConfirmedBandBox.Text = band;

            double? level = wsjtxClient?.EngineTxLevel;
            if (level == null)
            {
                if (_radioEngineTxLevelUpDown.Enabled)
                {
                    _radioEngineTxLevelSuppressChange = true;
                    _radioEngineTxLevelUpDown.Enabled = false;
                    _radioEngineTxLevelSuppressChange = false;
                }
                SetRadioEngineTxLevelStatus("Engine not connected -- level unavailable.");
                return;
            }

            if (!_radioEngineTxLevelUpDown.Enabled && !_radioEngineTxLevelApplying)
            {
                _radioEngineTxLevelSuppressChange = true;
                _radioEngineTxLevelUpDown.Enabled = true;
                _radioEngineTxLevelSuppressChange = false;
            }

            // Don't fight the operator's own edit, and don't clobber a change that's still being
            // confirmed -- the confirmation callback / next idle tick will reconcile the display.
            if (_radioEngineTxLevelUpDown.Focused || _radioEngineTxLevelApplying) return;

            decimal pct = Math.Round((decimal)(level.Value * 100.0), 1, MidpointRounding.AwayFromZero);
            if (pct < 0m) pct = 0m;
            if (pct > 100m) pct = 100m;
            if (_radioEngineTxLevelUpDown.Value != pct)
            {
                _radioEngineTxLevelSuppressChange = true;
                _radioEngineTxLevelUpDown.Value = pct;
                _radioEngineTxLevelSuppressChange = false;
                _radioEngineTxLevelLastConfirmedPercent = pct;
                SetRadioEngineTxLevelStatus($"Engine level {pct:0.0}% on {band}.");
            }
            else if (string.IsNullOrEmpty(_radioEngineTxLevelStatusLabel.Text))
            {
                _radioEngineTxLevelLastConfirmedPercent = pct;
                SetRadioEngineTxLevelStatus($"Engine level {pct:0.0}% on {band}.");
            }
        }

        private void SetRadioEngineTxLevelStatus(string text)
        {
            if (_radioEngineTxLevelStatusLabel == null || _radioEngineTxLevelStatusLabel.IsDisposed
                || _radioEngineTxLevelStatusLabel.Text == text) return;
            _radioEngineTxLevelStatusLabel.Text = text;
            _radioEngineTxLevelStatusLabel.AnnounceTextChanged();
        }

        // Operator moved the engine transmit tone level spinner. Sent live; the shown value, the
        // cache and (via DirectSetEngineTxLevel) the per-band remembered value update ONLY after
        // the engine confirms. On failure the spinner snaps back to the last confirmed value and
        // says why -- never an unconfirmed number left showing.
        //
        // The control is deliberately NOT disabled during the round-trip: disabling the focused
        // NumericUpDown makes WinForms move keyboard focus to the next control (the F11/F12 step
        // spinner), so every arrow press "jumped" out of the level field. Overlapping presses are
        // instead serialized by _radioEngineTxLevelApplying and coalesced to one pending value --
        // whatever number the operator last dialed is what finally gets sent.
        private void RadioEngineTxLevelUpDown_ValueChanged(object sender, EventArgs e)
        {
            if (_radioEngineTxLevelSuppressChange || wsjtxClient == null) return;

            if (_radioEngineTxLevelApplying)
            {
                _radioEngineTxLevelPendingPercent = _radioEngineTxLevelUpDown.Value;
                return;
            }
            SendRadioEngineTxLevel(_radioEngineTxLevelUpDown.Value);
        }

        private void SendRadioEngineTxLevel(decimal targetPercent)
        {
            _radioEngineTxLevelApplying = true;
            _radioEngineTxLevelPendingPercent = null;
            SetRadioEngineTxLevelStatus("Setting engine level...");

            wsjtxClient.DirectSetEngineTxLevel((double)(targetPercent / 100m), (ok, applied) =>
            {
                if (_radioEngineTxLevelUpDown == null || _radioEngineTxLevelUpDown.IsDisposed) return;
                _radioEngineTxLevelApplying = false;

                // A newer value was dialed while this one was in flight -- chase it rather than
                // leave the operator's latest intent unsent or snap the spinner back off it.
                if (_radioEngineTxLevelPendingPercent is decimal pending && pending != targetPercent)
                {
                    SendRadioEngineTxLevel(pending);
                    return;
                }
                _radioEngineTxLevelPendingPercent = null;

                if (ok)
                {
                    decimal p = Math.Round((decimal)(applied * 100.0), 1, MidpointRounding.AwayFromZero);
                    if (p < _radioEngineTxLevelUpDown.Minimum) p = _radioEngineTxLevelUpDown.Minimum;
                    if (p > _radioEngineTxLevelUpDown.Maximum) p = _radioEngineTxLevelUpDown.Maximum;
                    _radioEngineTxLevelSuppressChange = true;
                    _radioEngineTxLevelUpDown.Value = p;
                    _radioEngineTxLevelSuppressChange = false;
                    _radioEngineTxLevelLastConfirmedPercent = p;
                    SetRadioEngineTxLevelStatus($"Engine level set to {p:0.0}%.");
                }
                else
                {
                    string why = wsjtxClient.EngineTxLevel == null
                        ? "engine not responding"
                        : "another level change was in progress";
                    _radioEngineTxLevelSuppressChange = true;
                    _radioEngineTxLevelUpDown.Value = _radioEngineTxLevelLastConfirmedPercent;
                    _radioEngineTxLevelSuppressChange = false;
                    SetRadioEngineTxLevelStatus($"Change not confirmed ({why}) -- level unchanged.");
                }
            });
        }

        // 2026-08-20: used to gate these on "Read/Display Pwr+SWR" (pollOn), since SWR-halt used
        // to depend on the SAME RigctldClient poll loop that checkbox enabled. That poll loop is
        // retired -- SWR-halt now reads the engine's own SNAPSHOT (radio.txSwr) unconditionally,
        // via WsjtxClient.Direct.cs's DirectApplyStatus -- so it no longer depends on that
        // checkbox at all, and gating it there would leave a real safety feature unreachable
        // (greyed out) for an operator who happens to have Pwr+SWR display turned off.
        private void UpdateSwrHaltEnabled()
        {
            if (_radioHaltTxOnHighSwrCheckBox != null) _radioHaltTxOnHighSwrCheckBox.Enabled = true;
            if (_radioSwrHaltThresholdUpDown != null) _radioSwrHaltThresholdUpDown.Enabled = true;
        }

        // Split out from BuildRadioTab: this section had grown tall enough to render below the
        // Radio tab's visible area, and AutoScroll being set on that panel did not make it
        // reachable by Tab with a real screen reader -- confirmed live with JAWS/NVDA,
        // 2026-08-06 (tabbing from "Test radio connection" went straight to OK/Cancel, skipping
        // this whole section entirely). Its own tab has plenty of room and needs no scrolling.
        private void BuildDecodeEngineTab()
        {
            decodeEnginePanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 8;
            const int w = 640;

            var engineInstrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Multiline = true,
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                BackColor = decodeEnginePanel.BackColor,
                ForeColor = System.Drawing.SystemColors.ControlText,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(w, 48),
                Text = "Jimmy decodes FT8 and FT4 audio itself -- no separate decoding program is needed. Replying " +
                       "WILL transmit for real -- with real PTT and real audio -- if Radio Mode (Radio tab) is " +
                       "set to Hamlib rigctld with PTT enabled; otherwise it stays receive-only with nowhere " +
                       "to key PTT.",
                TabStop = false,
                Font = font,
            };
            decodeEnginePanel.Controls.Add(engineInstrBox);
            y += 56;

            // My Call/My Grid moved to the new Station & Operator category (Nexus contesting
            // foundation, phase 1) -- see BuildStationOperatorTab. _engineMyCallTextBox/
            // _engineMyGridTextBox are unchanged field instances, just built/parented there now;
            // SaveRadioTab() below still reads them directly and needs no change.

            var audioDeviceLabel = new System.Windows.Forms.Label
            {
                Text = "Audio input device:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodeEnginePanel.Controls.Add(audioDeviceLabel);
            y += 20;

            _engineAudioDeviceCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDown,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(320, 21),
                TabIndex = 4,
                Font = font,
                AccessibleName = "Audio input device",
            };
            // T13 fix, 2026-08-23 (PARTIALLY CONFIRMED -- combo-box accessibility, reported
            // 2026-08-21): the blank sentinel item (still stored as "" -- SaveDecodeEngineTab's
            // own Trim() below is unaffected) is now a real, meaningfully-named entry instead of
            // an empty string. Confirmed real per the audit: a blank ComboBox item has no
            // accessible name for JAWS/NVDA to announce, which plausibly explained the reported
            // "3 items" / missing "x of y" position confusion for what the operator saw as 2
            // real devices -- every item now has a real name to announce, whatever the platform's
            // own item-count/position behavior otherwise does.
            // 2026-10-01: no "System default" -- the radio's own device, chosen explicitly.
            bool engineSessionActive = ctrl.nativeEngineClient != null && ctrl.nativeEngineClient.Running;
            foreach (var dev in NativeEngineClient.ListAudioDevices(engineSessionActive))
                _engineAudioDeviceCombo.Items.Add(dev);
            _engineAudioDeviceCombo.Text = ToDisplayDeviceName(ctrl.NativeEngine.AudioInputDevice);
            decodeEnginePanel.Controls.Add(_engineAudioDeviceCombo);
            y += 24;
            y += NoteIfSavedAudioDeviceUnavailable(_engineAudioDeviceCombo, ctrl.NativeEngine.AudioInputDevice, "input", left, y);

            var audioInputLevelLabel = new System.Windows.Forms.Label
            {
                Text = "Radio input master level (%):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodeEnginePanel.Controls.Add(audioInputLevelLabel);

            // 2026-09-23 redesign: the Windows ENDPOINT (device) master volume for the input
            // device above -- the same slider Windows Sound settings shows for that device,
            // set via AudioEndpointMasterVolume -- the ONLY input level control. The engine's own
            // capture session level is never set (Windows links it to this same master level; the
            // old hidden setting for it was removed 2026-09-26). Separate from mic_gain (F11/F12), which scales the TX waveform
            // digitally before it ever reaches Windows. Live -- applies immediately on change --
            // and also saved to the profile ini (ctrl.NativeEngine.InputMasterLevelPercent),
            // reapplied at startup, on an engine restart, and whenever this device changes (see
            // Controller.ApplyRadioMasterAudioLevels).
            _radioInputMasterLevelUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 0,
                Maximum = 100,
                Location = new System.Drawing.Point(left + 190, y),
                Size = new System.Drawing.Size(55, 21),
                TabIndex = 5,
                Font = font,
                AccessibleName = "Radio input master level percent",
            };
            decodeEnginePanel.Controls.Add(_radioInputMasterLevelUpDown);
            InitRadioMasterLevelControl(_radioInputMasterLevelUpDown, isRender: false);
            y += 32;

            var audioOutputDeviceLabel = new System.Windows.Forms.Label
            {
                Text = "Audio output device (TX):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodeEnginePanel.Controls.Add(audioOutputDeviceLabel);
            y += 20;

            _engineAudioOutputDeviceCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDown,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(320, 21),
                TabIndex = 6,
                Font = font,
                AccessibleName = "Audio output device",
            };
            // T13 fix, 2026-08-23: see the input combo's own comment above.
            // 2026-10-01: no "System default" -- the radio's own device, chosen explicitly.
            foreach (var dev in NativeEngineClient.ListOutputAudioDevices(engineSessionActive))
                _engineAudioOutputDeviceCombo.Items.Add(dev);
            _engineAudioOutputDeviceCombo.Text = ToDisplayDeviceName(ctrl.NativeEngine.AudioOutputDevice);
            decodeEnginePanel.Controls.Add(_engineAudioOutputDeviceCombo);
            y += 24;
            y += NoteIfSavedAudioDeviceUnavailable(_engineAudioOutputDeviceCombo, ctrl.NativeEngine.AudioOutputDevice, "output", left, y);

            var audioOutputLevelLabel = new System.Windows.Forms.Label
            {
                Text = "Radio output master level (%):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodeEnginePanel.Controls.Add(audioOutputLevelLabel);

            // Same idea as the input master level control above, for the output device above --
            // this is the one that actually feeds the radio. Windows ENDPOINT master volume, not
            // the engine's own per-application session level. Live -- applies immediately on
            // change -- and saved/reapplied the same way (ctrl.NativeEngine.
            // OutputMasterLevelPercent).
            _radioOutputMasterLevelUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 0,
                Maximum = 100,
                Location = new System.Drawing.Point(left + 190, y),
                Size = new System.Drawing.Size(55, 21),
                TabIndex = 7,
                Font = font,
                AccessibleName = "Radio output master level percent",
            };
            decodeEnginePanel.Controls.Add(_radioOutputMasterLevelUpDown);
            InitRadioMasterLevelControl(_radioOutputMasterLevelUpDown, isRender: true);
            y += 32;

            var dxClusterLabel = new System.Windows.Forms.Label
            {
                Text = "Additional human DX Cluster server (optional, host:port):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodeEnginePanel.Controls.Add(dxClusterLabel);
            y += 20;

            // Feeds the DX Spots tab of the Spots & Conditions window (Alt+G), alongside RBN's
            // digital skimmer feed (FT8/FT4/RTTY/PSK), which is ALWAYS on and needs no setting
            // here -- same "wired automatically" default official Nexus's own desktop app uses
            // (EngineHost/src/live_feeds.rs's own module comment). This field is now purely
            // additive: an optional human-run DX-cluster node for SSB/phone and human-typed
            // spots RBN's automated skimmers don't cover -- there's no single universal default
            // for THAT (DX clusters are an independently-run federation of nodes), so it stays
            // operator-picked. Leave blank and the DX Spots tab still works (RBN only).
            // Startup-only, like every other control on this tab -- changing it restarts the
            // engine, same as My Call/My Grid/audio device above.
            _dxClusterAddressTextBox = new System.Windows.Forms.TextBox
            {
                Text = ctrl.dxClusterAddress ?? "",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(240, 21),
                TabIndex = 8,
                Font = font,
                AccessibleName = "Additional human DX Cluster server address",
                // dxc.wa9pie.net:8000 is a genuine human-node example (Nexus's own default
                // secondary node) -- the previous example, dxc.nc7j.com:7373, is actually
                // NC7J's *skimmer* port per Nexus's own settings.rs comment, not a human node,
                // and would have just duplicated RBN spots Jimmy Next already pulls in.
            };
            decodeEnginePanel.Controls.Add(_dxClusterAddressTextBox);
            y += 24;
        }

        // Nexus contesting foundation, phase 1: the operator's persistent station/operator/
        // location profile. Station Callsign and Grid Locator are the SAME _engineMyCallTextBox/
        // _engineMyGridTextBox fields BuildDecodeEngineTab used to build -- moved here, same ini
        // keys (nativeEngineMyCall/nativeEngineMyGrid via NativeEngineSettings), same
        // engine-relaunch behavior (SaveRadioTab's engineIdentityChanged check reads these same
        // field instances and needs no change), same Profiles behavior (a profile is a full ini
        // swap, unaffected by which panel currently parents the control). Only their
        // Text/AccessibleName wording changes, to match this page's field names.
        //
        // Every other field here is new (StationSettings.cs) and has exactly one authoritative
        // saved location: no other class persists these values. CqZone/ItuZone/ArrlSection/
        // QthState/County are free text (not yet validated against Nexus's own rules/domains --
        // that validation is Nexus's job once the contest bridge consumes these values, not
        // Jimmy's to duplicate here).
        // internal (not private): JimmyTests builds this tab directly to check the relocated
        // My Continent control (InternalsVisibleTo, see AssemblyInfo.Testing.cs) -- same pattern
        // as BuildGeneralTab/BuildFrequenciesTab/BuildNotificationsTab.
        internal void BuildStationOperatorTab()
        {
            stationOperatorPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 8;
            const int w = 640;
            const int col2Label = 300;   // was 280: the first box (150 to 290) covered the start of the second label
            const int col2Box = 450;
            const int boxW = 140;

            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Multiline = true,
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                BackColor = stationOperatorPanel.BackColor,
                ForeColor = System.Drawing.SystemColors.ControlText,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(w, 40),
                Text = "Your persistent station, operator, and location profile. Station Callsign and Grid " +
                       "Locator drive the decode engine directly; everything else here is used by logging, " +
                       "exports, and future contest support.",
                TabStop = false,
                Font = font,
            };
            stationOperatorPanel.Controls.Add(instrBox);
            y += 48;

            void AddRow(string label1, out System.Windows.Forms.TextBox box1, string accessibleName1, int tabIndex1,
                        string label2, out System.Windows.Forms.TextBox box2, string accessibleName2, int tabIndex2)
            {
                var lbl1 = new System.Windows.Forms.Label
                {
                    Text = label1,
                    AutoSize = true,
                    Location = new System.Drawing.Point(left, y + 3),
                    Font = font,
                    TabStop = false,
                };
                stationOperatorPanel.Controls.Add(lbl1);
                box1 = new System.Windows.Forms.TextBox
                {
                    Location = new System.Drawing.Point(left + 150, y),
                    Size = new System.Drawing.Size(boxW, 21),
                    TabIndex = tabIndex1,
                    Font = font,
                    AccessibleName = accessibleName1,
                };
                stationOperatorPanel.Controls.Add(box1);

                if (label2 != null)
                {
                    var lbl2 = new System.Windows.Forms.Label
                    {
                        Text = label2,
                        AutoSize = true,
                        Location = new System.Drawing.Point(left + col2Label, y + 3),
                        Font = font,
                        TabStop = false,
                    };
                    stationOperatorPanel.Controls.Add(lbl2);
                    box2 = new System.Windows.Forms.TextBox
                    {
                        Location = new System.Drawing.Point(left + col2Box, y),
                        Size = new System.Drawing.Size(boxW, 21),
                        TabIndex = tabIndex2,
                        Font = font,
                        AccessibleName = accessibleName2,
                    };
                    stationOperatorPanel.Controls.Add(box2);
                }
                else
                {
                    box2 = null;
                }
                y += 28;
            }

            AddRow("Station Callsign:", out _engineMyCallTextBox, "Station Callsign", 1,
                   "Grid Locator:", out _engineMyGridTextBox, "Grid Locator", 2);
            _engineMyCallTextBox.Text = ctrl.NativeEngine.MyCall;
            _engineMyGridTextBox.Text = ctrl.NativeEngine.MyGrid;
            _engineMyGridTextBox.CharacterCasing = CharacterCasing.Upper;

            AddRow("Operator Callsign:", out _stationOperatorCallTextBox, "Operator Callsign", 3,
                   "Operator Name:", out _stationOperatorNameTextBox, "Operator Name", 4);
            _stationOperatorCallTextBox.Text = ctrl.Station.OperatorCallsign;
            _stationOperatorNameTextBox.Text = ctrl.Station.OperatorName;

            var emailLabel = new System.Windows.Forms.Label
            {
                Text = "Contest-Log Email:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            stationOperatorPanel.Controls.Add(emailLabel);
            _stationContestEmailTextBox = new System.Windows.Forms.TextBox
            {
                Text = ctrl.Station.ContestEmail,
                Location = new System.Drawing.Point(left + 150, y),
                Size = new System.Drawing.Size(300, 21),
                TabIndex = 5,
                Font = font,
                AccessibleName = "Contest-Log Email",
            };
            stationOperatorPanel.Controls.Add(_stationContestEmailTextBox);
            y += 28;

            AddRow("State/Province:", out _stationQthStateTextBox, "State/Province", 6,
                   "County:", out _stationCountyTextBox, "County", 7);
            _stationQthStateTextBox.Text = ctrl.Station.QthState;
            _stationCountyTextBox.Text = ctrl.Station.County;

            AddRow("ARRL/RAC Section:", out _stationArrlSectionTextBox, "ARRL/RAC Section", 8,
                   "CQ Zone:", out _stationCqZoneTextBox, "CQ Zone", 9);
            _stationArrlSectionTextBox.Text = ctrl.Station.ArrlSection;
            _stationCqZoneTextBox.Text = ctrl.Station.CqZone;

            AddRow("ITU Zone:", out _stationItuZoneTextBox, "ITU Zone", 10,
                   "My POTA park:", out _stationMyParkTextBox, "My POTA park when activating, optional", 10);
            _stationItuZoneTextBox.Text = ctrl.Station.ItuZone;
            _stationMyParkTextBox.Text = ctrl.Station.MyPark;

            // Relocated from Options -> Receive / Auto Reply (2026-09-25 correction pass): this
            // is station/location information, so it belongs on this page with everything else
            // that describes the operator -- not a settings migration, the INI key
            // (SetAndPersistMyContinent's own "myContinent"), saved value, public behavior
            // (WsjtxClient.myContinent/NormalizeContinent and every DX-classification consumer),
            // and blank-means-"not specified" semantics are all completely unchanged, only this
            // control's own parent tab moved. See SaveStationOperatorTab's own continent-save
            // block below (folded in from the old, now-removed SaveReceiveReplyTab).
            var continentLabel = new System.Windows.Forms.Label
            {
                Text = "My Continent:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            stationOperatorPanel.Controls.Add(continentLabel);
            _myContinentCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 150, y),
                Size = new System.Drawing.Size(160, 21),
                TabIndex = 11,
                Font = font,
                AccessibleName = "My continent",
            };
            _myContinentCombo.Items.AddRange(_continentDisplay);
            int curContinentIdx = System.Array.IndexOf(_continentCode,
                WsjtxClient.NormalizeContinent(ctrl.wsjtxClient?.myContinent) ?? "");
            _myContinentCombo.SelectedIndex = curContinentIdx >= 0 ? curContinentIdx : 0;
            stationOperatorPanel.Controls.Add(_myContinentCombo);
            y += 28;

            // 2026-10-05: the zone displays use when Options > General "Display dates and times in
            // my selected time zone" is on. A real Windows zone, so daylight saving is automatic.
            var zoneLabel = new System.Windows.Forms.Label
            {
                Text = "Display time zone:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            stationOperatorPanel.Controls.Add(zoneLabel);
            _displayZoneEntries = DisplayTime.PickerEntries();
            _displayZoneCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 150, y),
                Size = new System.Drawing.Size(360, 21),
                TabIndex = 11,
                Font = font,
                AccessibleName = "Display time zone",
            };
            _displayZoneCombo.Items.AddRange(_displayZoneEntries.Select(z => (object)z.Name).ToArray());
            int zi = _displayZoneEntries.FindIndex(z => string.Equals(z.Id, ctrl.Station.DisplayTimeZone ?? "", StringComparison.OrdinalIgnoreCase));
            _displayZoneCombo.SelectedIndex = zi >= 0 ? zi : 0;
            stationOperatorPanel.Controls.Add(_displayZoneCombo);
            y += 28;
            y += 12;

            // Nexus contesting foundation, JAWS correction pass (2026-09-25): opens/focuses the
            // SAME standalone Contesting window (Controller.OpenContestingWindow, a singleton)
            // the configurable Contesting hotkey also opens -- never a second instance. Lives
            // here, not as a main-window button or its own Options page, per that pass's explicit
            // instructions; Station & Operator is where it belongs because entering a contest
            // reads this same page's own Station Callsign/Grid/Operator Callsign/Contest Email.
            var openContestingBtn = new System.Windows.Forms.Button
            {
                Text = "Open &Contesting",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(150, 26),
                Font = font,
                TabIndex = 12,
                AccessibleName = "Open Contesting",
                AccessibleDescription = "Opens the standalone Contesting window to select, configure, enter, and log a contest.",
            };
            openContestingBtn.Click += (s, e) => ctrl.OpenContestingWindow();
            stationOperatorPanel.Controls.Add(openContestingBtn);

            // Licence class (2026-10-12): directly under the callsign and grid it belongs with, and
            // above their "This profile only" box. Put in after the rest of the page is laid out:
            // everything below moves down one row and one place later in the Tab order.
            int licenseTop = _engineMyCallTextBox.Bottom + 7;
            foreach (System.Windows.Forms.Control c in stationOperatorPanel.Controls)
            {
                if (c.Top >= licenseTop) c.Top += 28;
                if (c.TabIndex > _engineMyGridTextBox.TabIndex) c.TabIndex++;
            }
            stationOperatorPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "License class:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, licenseTop + 3),
                Font = font,
                TabStop = false,
            });
            _licenseClassCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(_engineMyCallTextBox.Left, licenseTop),
                Size = new System.Drawing.Size(360, 21),
                TabIndex = _engineMyGridTextBox.TabIndex + 1,
                Font = font,
                AccessibleName = "License class",
                AccessibleDescription = "With a United States class chosen, Jimmy Next will not transmit on a frequency outside that class. Novice and Advanced classes and other countries' rules are not included; choose Outside the United States or Not set and no limits are applied. This is an aid; you remain responsible for where you transmit.",
            };
            _licenseClassCombo.Items.AddRange(StationSettings.LicenseClassNames);
            _licenseClassCombo.SelectedIndex = System.Math.Max(0, System.Array.IndexOf(StationSettings.LicenseClassValues, ctrl.Station.LicenseClass ?? ""));
            stationOperatorPanel.Controls.Add(_licenseClassCombo);

            AddProfileOnlyCheckBox("Station", _licenseClassCombo, _engineMyCallTextBox.Left, font, _engineMyCallTextBox, _engineMyGridTextBox);
            if (_profileOnlyCbs.TryGetValue("Station", out var stationOnly))
                stationOnly.CheckedChanged += (s, e) =>
                {
                    if (stationOnly.Checked) return;   // back to the shared class, like the callsign and grid
                    string shared = StationSettings.NormalizeLicenseClass(SharedSettings.SharedPlain(ctrl.SettingsIni, "stationLicenseClass"));
                    _licenseClassCombo.SelectedIndex = System.Math.Max(0, System.Array.IndexOf(StationSettings.LicenseClassValues, shared));
                };
            AddProfileOnlyCheckBox("Operator", _stationContestEmailTextBox, _engineMyCallTextBox.Left, font, _stationOperatorNameTextBox, _stationContestEmailTextBox);
        }

        // "This profile only" (shared settings, 2026-09-29 -- see SharedSettings): one per group,
        // right under the group's fields, the controls below moving down to make room and the
        // tab order following it. Unchecked, the group's fields show and save the values every
        // profile shares; unticking shows the shared values again. Applied on OK, before any
        // setting is saved (ApplyProfileOnlyChoices). `fields` are in SharedSettings.KeysOf order.
        private System.Windows.Forms.ComboBox _licenseClassCombo;
        private readonly Dictionary<string, System.Windows.Forms.CheckBox> _profileOnlyCbs =
            new Dictionary<string, System.Windows.Forms.CheckBox>();

        private void AddProfileOnlyCheckBox(string group, System.Windows.Forms.Control after, int x,
            System.Drawing.Font font, params System.Windows.Forms.TextBox[] fields)
        {
            var ini = ctrl.SettingsIni;
            var container = after.Parent;
            if (ini == null || !ini.SharesGroup(group) || container == null) return;
            string[] keys = SharedSettings.KeysOf(group);
            int top = after.Bottom + 4;
            foreach (System.Windows.Forms.Control c in container.Controls)
            {
                if (c.Top >= top) c.Top += 24;
                if (c.TabIndex > after.TabIndex) c.TabIndex++;
            }
            var cb = new System.Windows.Forms.CheckBox
            {
                Text           = "This profile only",
                AccessibleName = "This profile only",
                AccessibleDescription = ProfileOnlyDescription(group),
                AutoSize       = true,
                Location       = new System.Drawing.Point(x, top),
                TabIndex       = after.TabIndex + 1,
                Font           = font,
                Checked        = SharedSettings.IsProfileOnly(ini, group),
            };
            cb.CheckedChanged += (s, e) =>
            {
                if (cb.Checked) return;
                for (int i = 0; i < fields.Length && i < keys.Length; i++)
                    fields[i].Text = SharedSettings.SharedPlain(ini, keys[i]);
            };
            container.Controls.Add(cb);
            _profileOnlyCbs[group] = cb;
        }

        private static string ProfileOnlyDescription(string group)
        {
            switch (group)
            {
                case "Station": return "Callsign, grid and license class";
                case "Operator": return "Operator name and contest email";
                case "QrzLookup": return "QRZ lookup login";
                case "QrzLogbook": return "QRZ logbook key";
                case "Lotw": return "LoTW login";
                case "TqslLocation": return "TQSL station location";
                case "ClubLog": return "Club Log login";
                case "HrdLog": return "HRDLog login";
                case "Eqsl": return "eQSL login";
                case "HamQth": return "HamQTH login";
                default: return null;
            }
        }

        private void ApplyProfileOnlyChoices()
        {
            foreach (var kv in _profileOnlyCbs)
                SharedSettings.SetProfileOnly(ctrl.SettingsIni, kv.Key, kv.Value.Checked);
        }

        // Mirrors SaveRadioTab's own MyCall/MyGrid normalization (trim/uppercase, callsign- and
        // grid-shaped) for Operator Callsign, and uppercases State/Province/ARRL Section to match
        // ham-radio convention (both are short codes, e.g. "MO", "ON") -- County/Operator
        // Name/Contest Email/CQ Zone/ITU Zone are trimmed only, never case-forced. No engine
        // restart is needed for any field here -- see StationSettings.cs's own comment: these are
        // pure Jimmy-side values with no EngineHost launch-arg dependency today.
        // internal (not private): JimmyTests calls this directly to verify the relocated My
        // Continent control's save path (InternalsVisibleTo, see AssemblyInfo.Testing.cs).
        // "us-1234, us-5678" -> "US-1234,US-5678"; anything that is not a POTA reference is dropped.
        internal static string NormalizeParkList(string text) =>
            string.Join(",", (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim().ToUpperInvariant())
                .Where(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^[A-Z0-9]{1,4}-\d{4,5}$")).Distinct());

        // Our state for a station in the United States or Canada must be a state or province (its
        // name is turned into its code on save): anything else is refused by TQSL on every contact,
        // as KF4CCG's county in the state box was (2026-10-22). Asked, not forced -- No (the
        // default) goes back to the box.
        private bool ValidateStationState()
        {
            if (_stationQthStateTextBox == null || InSetupMode) return true;
            string typed = _stationQthStateTextBox.Text.Trim();
            if (typed.Length == 0 || SpotRows.StateCode(typed) != null) return true;
            string call = (_engineMyCallTextBox?.Text ?? "").Trim();
            if (call.Length == 0) call = ctrl.wsjtxClient?.myCall ?? "";
            int dxcc = 0; string country = "", cont = "";
            if (call.Length > 0) AdifImporter.FillEntityGaps(call.ToUpperInvariant(), ref dxcc, ref country, ref cont);
            if (dxcc != 291 && dxcc != 6 && dxcc != 110 && dxcc != 1) return true;
            if (MessageBox.Show(this, $"{typed.ToUpperInvariant()} is not a state or province. LoTW needs its two-letter code, such as KY; a county goes in the County box. If you save it anyway, it will not go on your contacts.\n\nSave it anyway?",
                    "State/Province", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) return true;
            for (Control p = _stationQthStateTextBox; p != null; p = p.Parent)
            {
                int idx = _categoryPanels.IndexOf(p);
                if (idx >= 0) { _categoryListBox.SelectedIndex = idx; break; }
            }
            _stationQthStateTextBox.Focus();
            return false;
        }

        internal void SaveStationOperatorTab()
        {
            if (_stationOperatorCallTextBox == null) return;

            ctrl.Station.OperatorCallsign = _stationOperatorCallTextBox.Text.Trim().ToUpperInvariant();
            ctrl.Station.OperatorName = _stationOperatorNameTextBox.Text.Trim();
            ctrl.Station.ContestEmail = _stationContestEmailTextBox.Text.Trim();
            ctrl.Station.QthState = StationSettings.NormalizeQthState(_stationQthStateTextBox.Text);
            ctrl.Station.County = _stationCountyTextBox.Text.Trim();
            ctrl.Station.ArrlSection = _stationArrlSectionTextBox.Text.Trim().ToUpperInvariant();
            ctrl.Station.CqZone = _stationCqZoneTextBox.Text.Trim();
            ctrl.Station.ItuZone = _stationItuZoneTextBox.Text.Trim();
            ctrl.Station.MyPark = NormalizeParkList(_stationMyParkTextBox?.Text);
            // Licence class: a change goes to the running engine at once, which stops transmitting
            // first and does not start again by itself. No engine running: the next start has it.
            if (_licenseClassCombo != null && _licenseClassCombo.SelectedIndex >= 0)
            {
                string chosen = StationSettings.LicenseClassValues[_licenseClassCombo.SelectedIndex];
                if (chosen != (ctrl.Station.LicenseClass ?? ""))
                {
                    string engineBefore = ctrl.Station.EngineLicenseClass;
                    ctrl.Station.LicenseClass = chosen;
                    if (ctrl.Station.EngineLicenseClass != engineBefore && !ctrl.TryApplyLicenseClassLive())
                        ctrl.ApplyEngineMode();   // not taken live (no engine yet, or an older one): start it with the new class
                }
            }
            if (_displayZoneCombo != null && _displayZoneCombo.SelectedIndex >= 0 && _displayZoneEntries != null)
                ctrl.SetAndPersistDisplayTimeZone(_displayZoneEntries[_displayZoneCombo.SelectedIndex].Id, _displayInZoneCheckBox?.Checked ?? ctrl.displayInSelectedTimeZone);

            // 2.0.58, relocated here 2026-09-25 (see BuildStationOperatorTab's own comment):
            // persist the operator continent selector. Stored as a 2-letter code (never a
            // friendly display string); index 0 ("Not specified") stores blank. Jimmy does NOT
            // derive the operator's continent when it is blank -- the wording says exactly that.
            if (_myContinentCombo != null)
            {
                int i = _myContinentCombo.SelectedIndex;
                string code = (i >= 0 && i < _continentCode.Length) ? _continentCode[i] : "";
                ctrl.SetAndPersistMyContinent(code);
            }
        }

        // Seeds the Windows ENDPOINT (device) master level for the given direction (input
        // device combo's saved device for isRender:false, output device combo's for
        // isRender:true): the saved profile value if one exists, else the device's own current
        // Windows master level (read-only seed here -- Controller.ApplyRadioMasterAudioLevels is
        // what actually adopts that reading as the new saved baseline, at startup/restart/device
        // change). Wires ValueChanged to apply live (AudioEndpointMasterVolume) AND remember the
        // new value in the profile (ctrl.NativeEngine.Input/OutputMasterLevelPercent) -- the
        // actual ini write happens through this dialog's normal Save, same as every other field
        // on this tab.
        private void InitRadioMasterLevelControl(System.Windows.Forms.NumericUpDown upDown, bool isRender)
        {
            string deviceName = isRender ? ctrl.NativeEngine.AudioOutputDevice : ctrl.NativeEngine.AudioInputDevice;
            int? saved = isRender ? ctrl.NativeEngine.OutputMasterLevelPercent : ctrl.NativeEngine.InputMasterLevelPercent;
            int display;
            if (saved.HasValue)
            {
                display = saved.Value;
            }
            else
            {
                float? current = AudioEndpointMasterVolume.GetVolume(deviceName, isRender);
                display = current.HasValue ? (int)Math.Round(current.Value * 100f) : 100;
            }
            upDown.Value = Math.Max(0, Math.Min(100, display));

            upDown.ValueChanged += (s, e) =>
            {
                int pct = (int)upDown.Value;
                string liveDeviceName = isRender ? ctrl.NativeEngine.AudioOutputDevice : ctrl.NativeEngine.AudioInputDevice;
                AudioEndpointMasterVolume.SetVolume(liveDeviceName, isRender, pct / 100f);
                if (isRender) ctrl.NativeEngine.OutputMasterLevelPercent = pct;
                else ctrl.NativeEngine.InputMasterLevelPercent = pct;
            };
        }

        // WSJT-X's own decode-related settings, ported over in Nexus but never previously
        // exposed to Jimmy -- see DecodeSettings.cs's own comment for the full list and which
        // ones are live vs. startup-only. Jimmy Next always runs the native engine (Controller.cs
        // Form_Load's ApplyEngineMode() call, unconditional -- there is no remaining "WSJT-X
        // External" mode to switch to), so this always applies.
        private void BuildDecodeTab()
        {
            decodePanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 8;
            const int w = 640;

            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Multiline = true,
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                BackColor = decodePanel.BackColor,
                ForeColor = System.Drawing.SystemColors.ControlText,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(w, 48),
                Text = "The engine's decode settings. Decode depth, the decoders " +
                       "and the JTDX settings take effect immediately; the rest take effect the next time " +
                       "the engine restarts (changing them here, or changing audio or radio settings, restarts it).",
                TabStop = false,
                Font = font,
            };
            decodePanel.Controls.Add(instrBox);
            y += 56;

            var depthLabel = new System.Windows.Forms.Label
            {
                Text = "Decode depth:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodePanel.Controls.Add(depthLabel);

            _decodeDepthCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 100, y),
                Size = new System.Drawing.Size(100, 21),
                TabIndex = 0,
                Font = font,
                AccessibleName = "Decode depth",
            };
            _decodeDepthCombo.Items.AddRange(new object[] { "Fast", "Normal", "Deep" });
            _decodeDepthCombo.SelectedIndex = Math.Max(0, Math.Min(2, ctrl.Decode.DecodeDepth - 1));
            decodePanel.Controls.Add(_decodeDepthCombo);
            y += 32;

            // Nexus 1.25: which decoder runs each mode's full pass, and the JTDX-style decoder's
            // preset (shared by both modes) with Custom's knobs. Decode depth above is Standard's.
            _decodeFt8DecoderCombo = AddDecodeCombo("FT8 decoder:", "FT8 decoder", left, ref y, 1,
                new object[] { "Standard", "JTDX" }, Array.IndexOf(DecoderKeys, ctrl.Decode.Ft8Decoder), font);
            _decodeFt4DecoderCombo = AddDecodeCombo("FT4 decoder:", "FT4 decoder", left, ref y, 2,
                new object[] { "Standard", "JTDX" }, Array.IndexOf(DecoderKeys, ctrl.Decode.Ft4Decoder), font);
            _decodeJtdxPresetCombo = AddDecodeCombo("JTDX preset:", "JTDX preset", left, ref y, 3,
                new object[] { "Easy", "Keen", "Ludicrous", "Custom" }, Array.IndexOf(JtdxPresetKeys, ctrl.Decode.JtdxPreset), font);
            _decodeJtdxCyclesUpDown = AddDecodeNumber("Decoding cycles:", "Decoding cycles", left, ref y, 4, 1, 3, ctrl.Decode.JtdxCycles, font);
            _decodeJtdxSensitivityUpDown = AddDecodeNumber("Sensitivity:", "Sensitivity", left, ref y, 5, 1, 3, ctrl.Decode.JtdxSensitivity, font);
            _decodeJtdxRxSensitivityUpDown = AddDecodeNumber("RX sensitivity:", "RX frequency sensitivity", left, ref y, 6, 1, 3, ctrl.Decode.JtdxRxSensitivity, font);
            _decodeJtdxThreadsUpDown = AddDecodeNumber("Cores (0 = auto):", "Cores, 0 automatic", left, ref y, 7, 0, 12, ctrl.Decode.JtdxThreads, font);
            _decodeJtdxCandThinUpDown = AddDecodeNumber("Candidates kept %:", "Candidates kept percent", left, ref y, 8, 1, 100, ctrl.Decode.JtdxCandThin, font);
            _decodeJtdxWideDxCheckBox = MakeCheck(decodePanel,
                "Band-wide DX call search", "Band-wide DX call search",
                left, y, 9, ctrl.Decode.JtdxWideDxSearch, font);
            y += 24;
            _decodeJtdxSwlCheckBox = MakeCheck(decodePanel,
                "SWL mode", "SWL mode",
                left, y, 10, ctrl.Decode.JtdxSwl, font);
            y += 28;

            // Nexus 1.26 (#583): what decoding costs this computer, live from each SNAPSHOT
            // (WsjtxClient.DecodingStatusText). Read-only; it holds still while it has focus so a
            // screen reader is never interrupted, and never speaks by itself.
            var statusLabel = new System.Windows.Forms.Label
            {
                Text = "Decoding status:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodePanel.Controls.Add(statusLabel);
            _decodeStatusBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Location = new System.Drawing.Point(left + 100, y),
                Size = new System.Drawing.Size(w - 100, 21),
                TabIndex = 10,
                Font = font,
                AccessibleName = "Decoding status",
                Text = WsjtxClient.DecodingStatusText,
            };
            decodePanel.Controls.Add(_decodeStatusBox);
            if (_decodeStatusTimer == null)
            {
                _decodeStatusTimer = new System.Windows.Forms.Timer { Interval = 1000 };
                _decodeStatusTimer.Tick += (s, e) =>
                {
                    if (_decodeStatusBox == null || _decodeStatusBox.IsDisposed || _decodeStatusBox.Focused) return;
                    string t = WsjtxClient.DecodingStatusText;
                    if (_decodeStatusBox.Text != t) _decodeStatusBox.Text = t;
                };
            }
            _decodeStatusTimer.Start();
            y += 32;
            _decodeFt8DecoderCombo.SelectedIndexChanged += (s, e) => UpdateJtdxEnabled();
            _decodeFt4DecoderCombo.SelectedIndexChanged += (s, e) => UpdateJtdxEnabled();
            _decodeJtdxPresetCombo.SelectedIndexChanged += (s, e) => UpdateJtdxEnabled();

            var flowLabel = new System.Windows.Forms.Label
            {
                Text = "F Low (Hz):",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            decodePanel.Controls.Add(flowLabel);

            _decodeFLowUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 200,
                Maximum = 3900,
                Value = Math.Max(200, Math.Min(3900, ctrl.Decode.DecodeFLowHz)),
                Location = new System.Drawing.Point(left + 100, y),
                Size = new System.Drawing.Size(70, 21),
                TabIndex = 11,
                Font = font,
                AccessibleName = "Decode F Low Hz",
            };
            decodePanel.Controls.Add(_decodeFLowUpDown);

            var fhighLabel = new System.Windows.Forms.Label
            {
                Text = "F High (Hz):",
                AutoSize = true,
                Location = new System.Drawing.Point(left + 190, y + 3),
                Font = font,
                TabStop = false,
            };
            decodePanel.Controls.Add(fhighLabel);

            _decodeFHighUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 200,
                Maximum = 3900,
                Value = Math.Max(200, Math.Min(3900, ctrl.Decode.DecodeFHighHz)),
                Location = new System.Drawing.Point(left + 290, y),
                Size = new System.Drawing.Size(70, 21),
                TabIndex = 12,
                Font = font,
                AccessibleName = "Decode F High Hz",
            };
            decodePanel.Controls.Add(_decodeFHighUpDown);
            y += 32;

            _decodeApDecodeCheckBox = MakeCheck(decodePanel,
                "Enable AP", "Enable AP",
                left, y, 13, ctrl.Decode.ApDecode, font);
            _decodeApDecodeCheckBox.CheckedChanged += (s, e) => UpdateApCqOnlyEnabled();
            y += 24;

            _decodeApCqOnlyCheckBox = MakeCheck(decodePanel,
                "AP for CQ only (expert)", "AP for CQ only, expert",
                left, y, 14, ctrl.Decode.ApCqOnly, font);
            y += 24;

            _decodeSingleDecodeCheckBox = MakeCheck(decodePanel,
                "Single decode", "Single decode",
                left, y, 15, ctrl.Decode.SingleDecode, font);
            y += 32;

            UpdateApCqOnlyEnabled();
            UpdateJtdxEnabled();
        }

        private System.Windows.Forms.ComboBox AddDecodeCombo(string label, string accessibleName,
            int left, ref int y, int tabIndex, object[] items, int selected, System.Drawing.Font font)
        {
            decodePanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label, AutoSize = true, Location = new System.Drawing.Point(left, y + 3), Font = font, TabStop = false,
            });
            var combo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left + 130, y),
                Size = new System.Drawing.Size(100, 21),
                TabIndex = tabIndex,
                Font = font,
                AccessibleName = accessibleName,
            };
            combo.Items.AddRange(items);
            combo.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
            decodePanel.Controls.Add(combo);
            y += 32;
            return combo;
        }

        private System.Windows.Forms.NumericUpDown AddDecodeNumber(string label, string accessibleName,
            int left, ref int y, int tabIndex, int min, int max, int value, System.Drawing.Font font)
        {
            decodePanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = label, AutoSize = true, Location = new System.Drawing.Point(left, y + 3), Font = font, TabStop = false,
            });
            var num = new System.Windows.Forms.NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Max(min, Math.Min(max, value)),
                Location = new System.Drawing.Point(left + 130, y),
                Size = new System.Drawing.Size(70, 21),
                TabIndex = tabIndex,
                Font = font,
                AccessibleName = accessibleName,
            };
            decodePanel.Controls.Add(num);
            y += 32;
            return num;
        }

        // The JTDX preset only matters while a mode uses JTDX; Custom's knobs only under Custom.
        private void UpdateJtdxEnabled()
        {
            if (_decodeJtdxPresetCombo == null) return;
            bool anyJtdx = _decodeFt8DecoderCombo.SelectedIndex == 1 || _decodeFt4DecoderCombo.SelectedIndex == 1;
            _decodeJtdxPresetCombo.Enabled = anyJtdx;
            bool custom = anyJtdx && _decodeJtdxPresetCombo.SelectedIndex == 3;
            foreach (System.Windows.Forms.Control c in new System.Windows.Forms.Control[] {
                _decodeJtdxCyclesUpDown, _decodeJtdxSensitivityUpDown, _decodeJtdxRxSensitivityUpDown,
                _decodeJtdxThreadsUpDown, _decodeJtdxCandThinUpDown, _decodeJtdxWideDxCheckBox, _decodeJtdxSwlCheckBox })
                c.Enabled = custom;
        }

        private void UpdateApCqOnlyEnabled()
        {
            if (_decodeApCqOnlyCheckBox != null)
                _decodeApCqOnlyCheckBox.Enabled = _decodeApDecodeCheckBox?.Checked ?? false;
        }

        // Options > Frequencies panel, rebuilt 2026-08-12 (and again same day per live
        // feedback -- "make it more like the Hotkeys panel, this doesn't navigate well"): ONE
        // flat list, same shape as BuildHotkeysTab/BuildActionList below -- every band's entries
        // in a single ListBox (group name folded into each band's first item, exactly like
        // "General Commands: Options"), a small fixed set of edit fields to the right that
        // always reflect whichever row is selected, no separate band/mode picker to navigate
        // through first. Replaces the old fixed one-NumericUpDown-per-band-per-mode grid (22
        // always-visible fields) and the old fixed per-band hotkeys (HotkeyAction.Band160m..
        // Band6m, removed entirely -- not worth carrying forward, all defaulted to Keys.None).
        //
        // internal (not private): JimmyTests calls this directly (see InternalsVisibleTo in
        // AssemblyInfo.Testing.cs) to exercise the exact method that crashed live, 2026-08-12,
        // without needing the rest of OptionsDlg_Load's other 15 Build*Tab() calls (several of
        // which need their own unrelated scaffolding -- e.g. BuildHotkeysTab needs a real
        // Controller.hotkeyConfig, BuildRadioTab touches System.IO.Ports -- not needed just to
        // cover this bug).
        internal void BuildFrequenciesTab()
        {
            frequenciesPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int tabIdx = 0;

            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Multiline = true,
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                BackColor = frequenciesPanel.BackColor,
                ForeColor = System.Drawing.SystemColors.ControlText,
                Location = new System.Drawing.Point(8, 8),
                Size = new System.Drawing.Size(640, 34),
                Text = "Choose a frequency, then tab to the field you want to change, or the shortcut field to assign a hotkey.",
                TabStop = false,
                Font = font,
            };
            frequenciesPanel.Controls.Add(instrBox);

            // Deep-clone into a working copy -- Add/Remove/edit below only ever touch this;
            // SaveFrequenciesTab (OK button only) is what commits it back to ctrl.Frequencies.
            // Cancel just discards this OptionsDlg instance, same pending-until-OK shape the
            // Hotkeys panel's own _pendingKeys already uses. Every band gets its built-in
            // defaults materialized up front (not lazily per-band) since the whole list is
            // always on screen at once now, not revealed one band at a time.
            _pendingFreqBands = new List<FrequencyEntry>[ctrl.Frequencies.Bands.Length];
            for (int i = 0; i < _pendingFreqBands.Length; i++)
            {
                _pendingFreqBands[i] = new List<FrequencyEntry>();
                foreach (var e in ctrl.Frequencies.Bands[i]) _pendingFreqBands[i].Add(e.Clone());
                EnsureBandHasEntries(i);
                _pendingFreqBands[i].Sort((a, b) => a.FreqKHz.CompareTo(b.FreqKHz));
            }

            // Frequencies list box -- Tab stop 0, same position/size as the Hotkeys panel's own
            // action list.
            _freqListBox = new System.Windows.Forms.ListBox
            {
                Location = new System.Drawing.Point(8, 50),
                Size = new System.Drawing.Size(330, 262),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Frequencies",
            };
            // NOT populated here: BuildFreqList() ends by calling LoadSelectedFreqEntry(),
            // which reads _freqValueUpDown/_freqHotkeyCaptureBox/_freqClearHotkeyButton/
            // _freqRemoveButton -- none of which exist yet at this point in construction.
            // Root-caused live, 2026-08-12: calling it this early threw a NullReferenceException
            // the instant Options opened (Alt+O), before any of those controls were created --
            // moved to the end of this method, after everything it touches actually exists.
            _freqListBox.SelectedIndexChanged += (s, e) => LoadSelectedFreqEntry();
            frequenciesPanel.Controls.Add(_freqListBox);

            frequenciesPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Frequency (kHz):",
                Location = new System.Drawing.Point(356, 50),
                Size = new System.Drawing.Size(140, 18),
                Font = font,
                TabStop = false,
            });

            // Tab stop 1 -- edits whichever entry is selected in the list.
            _freqValueUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 1800,
                Maximum = 54000,
                // Tenths of a kHz (2026-12-26): Nexus's 40 m FT4 dial is 7047.5.
                DecimalPlaces = 1,
                Increment = 0.1m,
                Location = new System.Drawing.Point(356, 70),
                Size = new System.Drawing.Size(100, 22),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Selected frequency kHz",
            };
            _freqValueUpDown.Leave += (s, e) => CommitFreqValue();
            frequenciesPanel.Controls.Add(_freqValueUpDown);

            // Where band keys, band up and down and a return from another protocol go when the
            // band has more than one frequency of this mode (2026-12-26); else the default row,
            // else the lowest.
            _freqMainCheck = new System.Windows.Forms.CheckBox
            {
                Text = "Main frequency for this band",
                Location = new System.Drawing.Point(466, 71),
                AutoSize = true,
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Main frequency for this band",
            };
            _freqMainCheck.CheckedChanged += (s, e) => CommitFreqMain();
            frequenciesPanel.Controls.Add(_freqMainCheck);

            frequenciesPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Sideband:",
                Location = new System.Drawing.Point(356, 100),
                Size = new System.Drawing.Size(140, 18),
                Font = font,
                TabStop = false,
            });

            // T18 fix, 2026-08-23: Tab stop 2 -- the CAT sideband/data mode RetuneBand commands
            // when this entry is selected. DropDownList (not editable DropDown): only "USB"/"LSB"
            // are ever meaningful values, matching Engine::set_frequency's own accepted literals
            // (WsjtxClient.Direct.cs's own DirectSetFrequency comment) -- nothing to type.
            _freqSidebandCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(356, 120),
                Size = new System.Drawing.Size(100, 22),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Selected entry sideband",
                AccessibleDescription = "USB is correct for nearly every rig/band -- change only if your specific radio/wiring needs LSB for digital modes.",
            };
            _freqSidebandCombo.Items.Add("USB");
            _freqSidebandCombo.Items.Add("LSB");
            _freqSidebandCombo.SelectedIndexChanged += (s, e) => CommitFreqSideband();
            frequenciesPanel.Controls.Add(_freqSidebandCombo);

            frequenciesPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Hotkey:",
                Location = new System.Drawing.Point(356, 150),
                Size = new System.Drawing.Size(140, 18),
                Font = font,
                TabStop = false,
            });

            // Tab stop 3 -- one shared capture box, same idiom as the Hotkeys panel's own
            // _sharedCaptureBox. Deliberately no ReadOnly here, matching _sharedCaptureBox --
            // HotkeyCaptureBox already suppresses OnKeyPress itself (see that class), so
            // ReadOnly adds no real protection, only an extra "read only" JAWS/NVDA announcement
            // that the Hotkeys panel's own box doesn't have. Blind operator feedback, 2026-08-12.
            _freqHotkeyCaptureBox = new HotkeyCaptureBox
            {
                Location = new System.Drawing.Point(356, 170),
                Size = new System.Drawing.Size(160, 22),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Selected entry hotkey",
                // Rewritten 2026-08-18 (root-caused live): used to say "switching mode if
                // needed", which was true right up until it caused a real bug -- pressing a
                // hotkey attached to the wrong mode's row for a band (easy to do on 40m, the
                // one band where the FT4 row sorts before FT8 in this list) silently switched
                // the operator's mode. A hotkey no longer ever switches mode: it means "go to
                // this band", and always resolves to whichever row matches whatever mode you're
                // already in (WsjtxClient.SelectFrequencyHotkey). One hotkey per band is enough
                // for FT8 and FT4 both -- assign it to either row.
            };
            _freqHotkeyCaptureBox.KeyCaptured += (s, ev) => OnFreqKeyCaptured(ev.Keys);
            frequenciesPanel.Controls.Add(_freqHotkeyCaptureBox);

            _freqClearHotkeyButton = new System.Windows.Forms.Button
            {
                Text = "Clear",
                Location = new System.Drawing.Point(522, 169),
                Size = new System.Drawing.Size(55, 23),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Clear selected entry's hotkey",
            };
            _freqClearHotkeyButton.Click += (s, e) => OnFreqKeyCaptured(System.Windows.Forms.Keys.None);
            frequenciesPanel.Controls.Add(_freqClearHotkeyButton);

            _freqAddButton = new System.Windows.Forms.Button
            {
                Text = "Add",
                Location = new System.Drawing.Point(356, 206),
                Size = new System.Drawing.Size(80, 24),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Add frequency",
            };
            _freqAddButton.Click += FreqAddButton_Click;
            frequenciesPanel.Controls.Add(_freqAddButton);

            _freqRemoveButton = new System.Windows.Forms.Button
            {
                Text = "Remove",
                Location = new System.Drawing.Point(446, 206),
                Size = new System.Drawing.Size(80, 24),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Remove frequency",
            };
            _freqRemoveButton.Click += FreqRemoveButton_Click;
            frequenciesPanel.Controls.Add(_freqRemoveButton);

            // Nexus's frequencies back (2026-12-26): each band and mode keeps one row, a default
            // one that follows Nexus from then on, with the hotkey and sideband of its main row.
            // Extra frequencies are removed. Only this page; applied with OK, as every edit here.
            var resetBandButton = new System.Windows.Forms.Button
            {
                Text = "Reset this band",
                Location = new System.Drawing.Point(356, 242),
                Size = new System.Drawing.Size(120, 27),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Reset this band",
            };
            resetBandButton.Click += (s, e) =>
            {
                if (_freqListBox.SelectedIndex < 0) return;
                int bandIdx = _freqListBoxBandIdx[_freqListBox.SelectedIndex];
                ResetFreqBand(bandIdx);
                BuildFreqList();
                SelectFirstFreqRowOf(bandIdx);
                _freqListBox.Focus();
            };
            frequenciesPanel.Controls.Add(resetBandButton);

            var restoreButton = new System.Windows.Forms.Button
            {
                Text = "Reset all frequencies",
                Location = new System.Drawing.Point(482, 242),
                Size = new System.Drawing.Size(140, 27),
                TabIndex = tabIdx++,
                Font = font,
                AccessibleName = "Reset all frequencies",
            };
            restoreButton.Click += (s, e) =>
            {
                for (int i = 0; i < _pendingFreqBands.Length; i++) ResetFreqBand(i);
                BuildFreqList();
                _freqListBox.Focus();
            };
            frequenciesPanel.Controls.Add(restoreButton);

            // Populates the list AND (via its own trailing LoadSelectedFreqEntry() call) syncs
            // the edit fields to the initial selection -- safe here, now that every control it
            // touches has actually been created above.
            BuildFreqList();
        }

        // Every band+mode always has at least one real entry once this runs -- an operator who
        // never customized a band sees its built-in default here rather than the panel needing
        // separate "no entries yet" display logic anywhere else.
        private void EnsureBandHasEntries(int bandIdx)
        {
            // Per mode (2026-12-22, FT2): a band saved before FT2 existed has FT8 and FT4 rows
            // only; its FT2 row is added here from the built-in default, which is also the dial
            // bandToFreq falls back to for a mode with no row.
            var defaults = wsjtxClient.FreqsDictDefaults;
            foreach (string m in new[] { "FT8", "FT4", "FT2" })
                if (!_pendingFreqBands[bandIdx].Exists(e => e.Mode == m) && defaults.ContainsKey(m) && defaults[m][bandIdx] > 0)
                    _pendingFreqBands[bandIdx].Add(new FrequencyEntry { Mode = m, FreqKHz = defaults[m][bandIdx], IsDefault = true });
        }

        // One default row per mode, carrying the main row's hotkey and sideband (2026-12-26).
        private void ResetFreqBand(int bandIdx)
        {
            var defaults = wsjtxClient.FreqsDictDefaults;
            var band = _pendingFreqBands[bandIdx];
            var fresh = new List<FrequencyEntry>();
            foreach (string m in new[] { "FT8", "FT4", "FT2" })
            {
                if (!defaults.ContainsKey(m) || defaults[m][bandIdx] <= 0) continue; // no dial (FT4 160 m, 60 m)
                var main = FrequencySettings.MainFor(band, m);
                Keys key = main != null && main.Hotkey != Keys.None ? main.Hotkey
                    : band.Find(x => x.Mode == m && x.Hotkey != Keys.None)?.Hotkey ?? Keys.None;
                fresh.Add(new FrequencyEntry { Mode = m, FreqKHz = defaults[m][bandIdx], IsDefault = true,
                    Hotkey = key, Sideband = main?.Sideband ?? "USB" });
            }
            band.Clear();
            band.AddRange(fresh);
            band.Sort((a, b) => a.FreqKHz.CompareTo(b.FreqKHz));
        }

        private void SelectFirstFreqRowOf(int bandIdx)
        {
            int at = _freqListBoxBandIdx.IndexOf(bandIdx);
            if (at >= 0) _freqListBox.SelectedIndex = at;
        }

        // Main frequency for this band: one per band and mode, so checking one unchecks the others.
        private void CommitFreqMain()
        {
            if (_freqUpdatingFields || _freqListBox.SelectedIndex < 0) return;
            var entry = _freqListBoxEntries[_freqListBox.SelectedIndex];
            int bandIdx = _freqListBoxBandIdx[_freqListBox.SelectedIndex];
            if (entry.IsMain == _freqMainCheck.Checked) return;
            if (_freqMainCheck.Checked)
                foreach (var other in _pendingFreqBands[bandIdx]) if (other.Mode == entry.Mode) other.IsMain = false;
            entry.IsMain = _freqMainCheck.Checked;
            int selectedIdx = _freqListBox.SelectedIndex;
            BuildFreqList();
            _freqListBox.SelectedIndex = selectedIdx;
        }

        // Rebuilds the flat list from every band's _pendingFreqBands entries -- each band's
        // first entry gets the band name folded into its own row text ("160 Meter Band: FT8 —
        // 1,840 kHz"), every other entry in that band just indents, exactly the same grouping
        // idiom BuildActionList uses for "General Commands:" / "Accessibility Navigation:".
        //
        // T18 fix, 2026-08-23 (CONFIRMED bug -- display order): iterated ascending by bandIdx
        // (160m first, 6m last) before this fix -- _pendingFreqBands is index-aligned with
        // WsjtxClient.bands (160/80/60/40/30/20/17/15/12/10/6), a persistence/CAT-facing index
        // this fix deliberately leaves untouched (Radio.LastBandIdx and every other bandIdx
        // consumer would need a matching migration otherwise). Reversed here for DISPLAY only --
        // highest-frequency band first (6m, 10m, 12m, 15m, 17m, 20m, 30m, 40m, 60m, 80m, 160m),
        // the order requested in testing feedback -- with no change to what bandIdx actually
        // means anywhere else in the app.
        private void BuildFreqList()
        {
            var bandsMeters = wsjtxClient.BandsMeters;
            _freqListBox.Items.Clear();
            _freqListBoxEntries = new List<FrequencyEntry>();
            _freqListBoxBandIdx = new List<int>();
            for (int b = _pendingFreqBands.Length - 1; b >= 0; b--)
            {
                var entries = _pendingFreqBands[b];
                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    _freqListBoxEntries.Add(entry);
                    _freqListBoxBandIdx.Add(b);
                    string prefix = i == 0 ? $"{bandsMeters[b]} Meter Band: " : "  ";
                    _freqListBox.Items.Add(prefix + FreqRowText(entry));
                }
            }
            _freqListBox.SelectedIndex = _freqListBoxEntries.Count > 0 ? 0 : -1;
            // Setting SelectedIndex above only fires SelectedIndexChanged on an actual change --
            // harmless to also call this directly so the edit fields are never left stale.
            LoadSelectedFreqEntry();
        }

        // Matches the Hotkeys panel's own BuildActionList: the row is just the one thing it's
        // primarily about (mode + frequency here, action name there) -- the hotkey, if any, is
        // shown only in the separate capture box below once selected, not folded into the row
        // text. Blind operator feedback, 2026-08-12: embedding it here made every row read as
        // a run-on "Mode — Freq kHz [Hotkey]" phrase instead of one clean piece of information.
        private static string FreqRowText(FrequencyEntry entry)
        {
            // T18 fix, 2026-08-23: sideband only appended when it's the non-default LSB -- USB
            // (the overwhelmingly common case) stays out of the row text, matching this method's
            // own established "one clean piece of information, not a run-on phrase" philosophy
            // (Hotkey, similarly, is shown only in the separate capture box below once selected,
            // not folded in here); an LSB row is the exception worth flagging at a glance.
            string sidebandSuffix = entry.Sideband == "LSB" ? " (LSB)" : "";
            // ", main" when the operator chose it as the band's main one; ", default" when it
            // follows Nexus's frequency (2026-12-26).
            string marks = (entry.IsMain ? ", main" : "") + (entry.IsDefault ? ", default" : "");
            return $"{entry.Mode} — {entry.FreqKHz.ToString("#,0.###", System.Globalization.CultureInfo.CurrentCulture)} kHz{sidebandSuffix}{marks}";
        }

        private void LoadSelectedFreqEntry()
        {
            bool hasSelection = _freqListBoxEntries != null
                && _freqListBox.SelectedIndex >= 0 && _freqListBox.SelectedIndex < _freqListBoxEntries.Count;
            _freqValueUpDown.Enabled = hasSelection;
            _freqMainCheck.Enabled = hasSelection;
            _freqSidebandCombo.Enabled = hasSelection;
            _freqHotkeyCaptureBox.Enabled = hasSelection;
            _freqClearHotkeyButton.Enabled = hasSelection;
            _freqRemoveButton.Enabled = hasSelection;
            if (!hasSelection) return;

            var entry = _freqListBoxEntries[_freqListBox.SelectedIndex];
            _freqUpdatingFields = true;
            try
            {
                _freqValueUpDown.Value = Math.Max(_freqValueUpDown.Minimum, Math.Min(_freqValueUpDown.Maximum, entry.FreqKHz));
                _freqSidebandCombo.SelectedItem = entry.Sideband == "LSB" ? "LSB" : "USB";
                _freqMainCheck.Checked = entry.IsMain;
                _freqHotkeyCaptureBox.SetValue(entry.Hotkey);
            }
            finally
            {
                _freqUpdatingFields = false;
            }
        }

        // T18 fix, 2026-08-23: same commit idiom as CommitFreqValue below -- the combo's own
        // SelectedIndexChanged fires for BOTH an operator's real change and LoadSelectedFreqEntry
        // programmatically syncing it to a newly-selected row, so _freqUpdatingFields guards it
        // the same way.
        private void CommitFreqSideband()
        {
            if (_freqUpdatingFields || _freqListBox.SelectedIndex < 0) return;
            var entry = _freqListBoxEntries[_freqListBox.SelectedIndex];
            string newVal = (string)_freqSidebandCombo.SelectedItem == "LSB" ? "LSB" : "USB";
            if (entry.Sideband == newVal) return;
            entry.Sideband = newVal;
            int selectedIdx = _freqListBox.SelectedIndex;
            BuildFreqList();
            _freqListBox.SelectedIndex = selectedIdx;
        }

        private void CommitFreqValue()
        {
            if (_freqUpdatingFields || _freqListBox.SelectedIndex < 0) return;
            var entry = _freqListBoxEntries[_freqListBox.SelectedIndex];
            decimal newVal = Math.Round(_freqValueUpDown.Value, 1);
            if (entry.FreqKHz == newVal) return;
            int bandIdx = _freqListBoxBandIdx[_freqListBox.SelectedIndex];
            entry.FreqKHz = newVal;
            entry.IsDefault = false;   // typed in: it keeps this frequency (2026-12-26)
            _pendingFreqBands[bandIdx].Sort((a, b) => a.FreqKHz.CompareTo(b.FreqKHz));
            BuildFreqList();
            int idx = _freqListBoxEntries.IndexOf(entry);
            if (idx >= 0) _freqListBox.SelectedIndex = idx;
        }

        private void FreqAddButton_Click(object sender, EventArgs e)
        {
            if (_freqListBox.SelectedIndex < 0) return;
            int bandIdx = _freqListBoxBandIdx[_freqListBox.SelectedIndex];
            var selected = _freqListBoxEntries[_freqListBox.SelectedIndex];
            var newEntry = new FrequencyEntry { Mode = selected.Mode, FreqKHz = selected.FreqKHz, Hotkey = Keys.None, Sideband = selected.Sideband };
            _pendingFreqBands[bandIdx].Add(newEntry);
            _pendingFreqBands[bandIdx].Sort((a, b) => a.FreqKHz.CompareTo(b.FreqKHz));
            BuildFreqList();
            int idx = _freqListBoxEntries.IndexOf(newEntry);
            if (idx >= 0) _freqListBox.SelectedIndex = idx;
            // Blind operator feedback, 2026-08-12: without this, focus stayed on the Add button
            // after the click -- JAWS only announces a selection change on a control that has
            // focus, so the new entry (and the fact anything happened at all) went completely
            // unannounced.
            _freqListBox.Focus();
        }

        private void FreqRemoveButton_Click(object sender, EventArgs e)
        {
            if (_freqListBox.SelectedIndex < 0) return;
            int bandIdx = _freqListBoxBandIdx[_freqListBox.SelectedIndex];
            var entry = _freqListBoxEntries[_freqListBox.SelectedIndex];
            int othersOfMode = 0;
            foreach (var other in _pendingFreqBands[bandIdx]) if (other != entry && other.Mode == entry.Mode) othersOfMode++;
            if (othersOfMode == 0)
            {
                MessageBox.Show($"Can't remove the last {entry.Mode} entry on this band.",
                    ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            int removedIdx = _freqListBox.SelectedIndex;
            _pendingFreqBands[bandIdx].Remove(entry);
            BuildFreqList();
            if (_freqListBoxEntries.Count > 0)
                _freqListBox.SelectedIndex = Math.Min(removedIdx, _freqListBoxEntries.Count - 1);
            // Same focus fix as FreqAddButton_Click -- without it, the removal (and whatever
            // entry ends up selected afterward) went completely unannounced.
            _freqListBox.Focus();
        }

        // Mirrors OnKeyCaptured (Hotkeys panel) -- same reserved/valid checks, plus
        // conflict-checking against both the pending Hotkeys-panel assignments and every other
        // frequency entry across every band (a hotkey has to be globally unique regardless of
        // which panel assigned it, not just unique within the current band).
        private void OnFreqKeyCaptured(Keys keys)
        {
            if (_freqListBox.SelectedIndex < 0) return;
            var entry = _freqListBoxEntries[_freqListBox.SelectedIndex];

            if (keys != Keys.None)
            {
                string keyStr = HotkeyConfig.FormatKeys(keys);
                if (HotkeyConfig.IsReserved(keys))
                {
                    MessageBox.Show($"{keyStr} is a reserved system shortcut and cannot be assigned.",
                        ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _freqHotkeyCaptureBox.SetValue(entry.Hotkey);
                    return;
                }
                if (!HotkeyConfig.IsValid(keys))
                {
                    MessageBox.Show(
                        $"{keyStr} is not a valid shortcut.\r\n\r\nUse a combination with Alt or Ctrl, or a function key (F1-F24).",
                        ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _freqHotkeyCaptureBox.SetValue(entry.Hotkey);
                    return;
                }
                if (_pendingKeys != null)
                {
                    foreach (var kv in _pendingKeys)
                    {
                        // Only keys that work in the main window, where FT band keys work: a chat or
                        // WSPR window key may share it (2026-12-24).
                        if (kv.Value != keys || !HotkeyConfig.WorksIn(kv.Key, HotkeyWindow.Main)) continue;
                        MessageBox.Show($"{keyStr} is already assigned to {HotkeyConfig.DisplayNames[kv.Key]}.",
                            ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        _freqHotkeyCaptureBox.SetValue(entry.Hotkey);
                        return;
                    }
                }
                foreach (var bandList in _pendingFreqBands)
                {
                    foreach (var other in bandList)
                    {
                        if (other == entry || other.Hotkey != keys) continue;
                        MessageBox.Show($"{keyStr} is already assigned to another frequency entry.",
                            ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        _freqHotkeyCaptureBox.SetValue(entry.Hotkey);
                        return;
                    }
                }
            }

            entry.Hotkey = keys;
            BuildFreqList();
            int idx = _freqListBoxEntries.IndexOf(entry);
            if (idx >= 0) _freqListBox.SelectedIndex = idx;
        }

        // Frequency-override authority split, 2026-08-24: live counterpart of the startup
        // --working-frequencies CLI arg (NativeEngineClient.Launch) -- see
        // WsjtxClient.BuildWorkingFrequencyEntries' own comment for why this exists (Nexus's own
        // internal auto-QSY otherwise fights any band the operator has customized here). Compares
        // JSON before/after (simpler and just as correct as a manual per-entry diff across 11
        // bands x 2 modes) so an Options save that never touched this tab doesn't send an
        // unnecessary live command, matching the "don't act on an unrelated tab" discipline
        // SaveRadioTab/SaveDecodeTab already established.
        private void SaveFrequenciesTab()
        {
            if (_pendingFreqBands == null) return;
            string wasJson = System.Text.Json.JsonSerializer.Serialize(
                WsjtxClient.BuildWorkingFrequencyEntries(ctrl.Frequencies), WsjtxClient.DirectJsonOptions);

            for (int i = 0; i < _pendingFreqBands.Length; i++)
            {
                ctrl.Frequencies.Bands[i].Clear();
                ctrl.Frequencies.Bands[i].AddRange(_pendingFreqBands[i]);
            }

            var newEntries = WsjtxClient.BuildWorkingFrequencyEntries(ctrl.Frequencies);
            string newJson = System.Text.Json.JsonSerializer.Serialize(newEntries, WsjtxClient.DirectJsonOptions);
            if (newJson != wasJson)
                ctrl.wsjtxClient?.DirectSetWorkingFrequencies(newEntries, null);
        }

        // ===== NOTIFICATIONS TAB (rebuilt 2026-09-04 for a linear, accessible layout) =====
        //
        // Top-to-bottom, tab order == visual order, no overlapping controls:
        //   A. Intro
        //   B. Automatic speech events (the list -- checked = enabled)
        //   C. Selected event: speech condition, spoken message template, available fields,
        //      Insert / Move Earlier / Move Later, validation, Reset this event
        //   D. Delivery: when to deliver, priority, plain-language explanation
        //   E. Repeats: don't-repeat-if-unchanged, minimum seconds, minimum gap
        //   F. Global speech behaviour (only what can't be modelled per event)
        //   G. Reset all events / Reset global speech settings
        //
        // The routine-status wording rows (Receive cycle summary / QSO started / QSO logged /
        // Transmit message) are clauses of the ONE routine status line: only their Enabled flag
        // and template apply, so D and E are disabled for them with a note pointing at F.
        internal void BuildNotificationsTab()   // internal: OptionsDlg tests (matches BuildFrequenciesTab)
        {
            notificationsPanel.Controls.Clear();
            notificationsPanel.AutoScroll = true;

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int tabIdx = 0;
            const int L = 12;
            const int W = 640;
            int y = 10;

            // ── A. Intro ──────────────────────────────────────────────────────────────────────
            notificationsPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Control Jimmy's automatic operating and alert speech. Choose an event, "
                     + "then set what it says and when.",
                Location = new System.Drawing.Point(L, y), Size = new System.Drawing.Size(W, 32),
                Font = font, TabStop = false,
            });
            y += 38;

            // Working copy -- every control below only touches this; SaveNotificationsTab (OK)
            // commits it back to ctrl.Notifications, Cancel discards this dialog instance.
            _pendingNotifyPolicies = new Dictionary<NotificationEventType, NotificationPolicy>();
            foreach (var kv in ctrl.Notifications.Policies) _pendingNotifyPolicies[kv.Key] = kv.Value.Clone();

            // Every entry is a LIVE event whose settings control real behaviour. Alerts first
            // (independent spoken notifications), then the routine-status wording rows.
            _notifyTypeOrder = new List<NotificationEventType>
            {
                NotificationEventType.ErrorWarning,
                NotificationEventType.ConnectionLost,
                NotificationEventType.RadioCatLost,
                NotificationEventType.RadioCatRecovered,
                NotificationEventType.TransmitOffCat,
                NotificationEventType.DecoderSteppedDown,
                NotificationEventType.QsoNotLoggedNoReport,
                NotificationEventType.ClockOutOfSync,
                NotificationEventType.ClockSynced,
                NotificationEventType.AutoTxResume,
                NotificationEventType.ReceiveStateSummary,
                NotificationEventType.ReceiveCycleSummary,
                NotificationEventType.ReceiveCycleSummaryCq,
                NotificationEventType.OperatingModeSummary,
                NotificationEventType.QsoStarted,
                NotificationEventType.QsoCompleted,
                NotificationEventType.TxMessageChanged,
                NotificationEventType.ReceivedReply,
                NotificationEventType.NoDecodeWarning,
                NotificationEventType.StationWatchStarted,
                NotificationEventType.StationWatchStopped,
                NotificationEventType.StationWatchActivity,
                NotificationEventType.StationWatchAmbiguous,
                NotificationEventType.SmartStartArmed,
                NotificationEventType.SmartStartCallStarting,
                NotificationEventType.SmartStartTargetBusy,
                NotificationEventType.SmartStartYielded,
                NotificationEventType.SmartStartTargetAvailable,
                NotificationEventType.SmartStartEngaged,
                NotificationEventType.SmartStartCallAttempt,
                NotificationEventType.ManualCallAttempt,
                NotificationEventType.SmartStartWaiting,
                NotificationEventType.SpaceWeatherStormWatch,
                NotificationEventType.SpaceWeatherFlare,
                NotificationEventType.SpaceWeatherProtons,
                NotificationEventType.WsprHeard,
                NotificationEventType.ChatText,
            };

            // ── B. Event list ────────────────────────────────────────────────────────────────
            notificationsPanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Automatic speech events (check to enable):",
                Location = new System.Drawing.Point(L, y), Size = new System.Drawing.Size(W, 18),
                Font = font, TabStop = false,
            });
            y += 20;
            _notifyTypesListBox = new System.Windows.Forms.CheckedListBox
            {
                Location = new System.Drawing.Point(L, y), Size = new System.Drawing.Size(W, 156),
                TabIndex = tabIdx++, Font = font, CheckOnClick = true,
                AccessibleName = "Automatic speech events",
            };
            foreach (var type in _notifyTypeOrder)
                _notifyTypesListBox.Items.Add(NotificationDefaults.DisplayNames[type], _pendingNotifyPolicies[type].Enabled);
            _notifyTypesListBox.SelectedIndexChanged += (s, e) => LoadSelectedNotifyType();
            _notifyTypesListBox.ItemCheck += (s, e) =>
            {
                var type = _notifyTypeOrder[e.Index];
                _pendingNotifyPolicies[type].Enabled = e.NewValue == System.Windows.Forms.CheckState.Checked;
            };
            notificationsPanel.Controls.Add(_notifyTypesListBox);
            y += 156 + 8;

            // ── C. Selected event ───────────────────────────────────────────────────────────
            var selGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Selected event",
                Location = new System.Drawing.Point(L, y), Size = new System.Drawing.Size(W, 250),
                Font = font,
            };
            notificationsPanel.Controls.Add(selGroup);
            int gx = 12, gy = 22, gw = W - 24;

            selGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Speak this event:", Location = new System.Drawing.Point(gx, gy + 2),
                Size = new System.Drawing.Size(150, 18), Font = font, TabStop = false,
            });
            _notifyDuringQsoComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(gx + 160, gy), Size = new System.Drawing.Size(300, 22),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Speak this event",
            };
            _notifyDuringQsoComboBox.Items.AddRange(new object[]
            {
                "Always speak", "Only during a QSO", "Only when not in a QSO",
                "Never speak (show on screen/history only)",
            });
            _notifyDuringQsoComboBox.SelectedIndexChanged += (s, e) => CommitNotifyCheckboxes();
            selGroup.Controls.Add(_notifyDuringQsoComboBox);
            gy += 28;

            selGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Spoken message template (type any wording; use {Field} names from the list):",
                Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw, 18),
                Font = font, TabStop = false,
            });
            gy += 18;
            _notifyTemplateTextBox = new System.Windows.Forms.TextBox
            {
                Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw, 22),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Spoken message template",
            };
            _notifyTemplateTextBox.Leave += (s, e) => CommitNotifyTemplateText();
            selGroup.Controls.Add(_notifyTemplateTextBox);
            gy += 26;
            _notifyValidationLabel = new AnnouncingLabel
            {
                Text = "", Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw, 16),
                Font = font, ForeColor = System.Drawing.Color.Firebrick,
                AccessibleName = "Template validation result", TabStop = false,
            };
            selGroup.Controls.Add(_notifyValidationLabel);
            gy += 18;

            selGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Available fields for this event:", Location = new System.Drawing.Point(gx, gy),
                Size = new System.Drawing.Size(gw, 18), Font = font, TabStop = false,
            });
            gy += 18;
            _notifyVarsListBox = new System.Windows.Forms.ListBox
            {
                Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw - 130, 84),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Available fields for this event",
            };
            selGroup.Controls.Add(_notifyVarsListBox);
            _notifyInsertFieldButton = new System.Windows.Forms.Button
            {
                Text = "Insert field", Location = new System.Drawing.Point(gx + gw - 122, gy),
                Size = new System.Drawing.Size(118, 24), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Insert the selected field into the template",
            };
            _notifyInsertFieldButton.Click += (s, e) => InsertNotifyField();
            selGroup.Controls.Add(_notifyInsertFieldButton);
            _notifyVarMoveUpButton = new System.Windows.Forms.Button
            {
                Text = "Move earlier", Location = new System.Drawing.Point(gx + gw - 122, gy + 28),
                Size = new System.Drawing.Size(118, 24), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Move the selected field earlier in the template",
            };
            _notifyVarMoveUpButton.Click += (s, e) => MoveNotifyVar(-1);
            selGroup.Controls.Add(_notifyVarMoveUpButton);
            _notifyVarMoveDownButton = new System.Windows.Forms.Button
            {
                Text = "Move later", Location = new System.Drawing.Point(gx + gw - 122, gy + 56),
                Size = new System.Drawing.Size(118, 24), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Move the selected field later in the template",
            };
            _notifyVarMoveDownButton.Click += (s, e) => MoveNotifyVar(1);
            selGroup.Controls.Add(_notifyVarMoveDownButton);
            gy += 90;

            _notifyClauseNoteLabel = new System.Windows.Forms.Label
            {
                Text = "A clause of the one routine status line. It has its own condition and "
                     + "timing, but no priority or repeat control -- clauses sharing a boundary "
                     + "are still spoken as one announcement.",
                Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw - 210, 32),
                Font = font, ForeColor = System.Drawing.SystemColors.GrayText, TabStop = false, Visible = false,
            };
            selGroup.Controls.Add(_notifyClauseNoteLabel);

            var resetThisButton = new System.Windows.Forms.Button
            {
                Text = "Reset this event to default", Location = new System.Drawing.Point(gx + gw - 200, gy),
                Size = new System.Drawing.Size(200, 26), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Reset this event to default",
            };
            resetThisButton.Click += ResetThisNotification_Click;
            selGroup.Controls.Add(resetThisButton);
            gy += 36;

            // 2026-09-10: belongs to Receive cycle summary specifically -- not applicable to any
            // other event (one-time/sticky events have no repeatedly-recalculated "became empty"
            // lifecycle to clear; see Controller.RenderStatusVisible's own eligibility rule).
            // Shown/enabled only while that event is the one selected above -- LoadSelectedNotifyType
            // sets .Visible. Default off (unchecked): an existing profile's status area behaves
            // exactly as before.
            _notifyClearReceiveCycleSummaryWhenEmptyCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Clear the display when this summary becomes empty",
                AccessibleName = "Clear the display when this summary becomes empty",
                Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw, 20),
                TabIndex = tabIdx++, Font = font,
                Checked = ctrl.Notifications.ClearReceiveCycleSummaryWhenEmpty,
                Visible = false,
            };
            selGroup.Controls.Add(_notifyClearReceiveCycleSummaryWhenEmptyCheckBox);
            gy += 24;

            // 2026-10-02 (operator): a lasting problem stays at the front of the status line until
            // it is fixed. Offered only for the problems nothing else keeps on the line (the clock;
            // NotificationCenter.ProblemResolvedBy) -- shown while one of them is selected.
            _notifyStayOnStatusLineCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Keep on the status line until fixed",
                AccessibleName = "Keep on the status line until fixed",
                Location = new System.Drawing.Point(gx, gy), Size = new System.Drawing.Size(gw, 20),
                TabIndex = tabIdx++, Font = font,
                Visible = false,
            };
            _notifyStayOnStatusLineCheckBox.CheckedChanged += (s, e) => CommitNotifyCheckboxes();
            selGroup.Controls.Add(_notifyStayOnStatusLineCheckBox);
            gy += 24;

            selGroup.Height = gy + 12;
            y += selGroup.Height + 8;

            // ── D. Delivery ─────────────────────────────────────────────────────────────────
            var deliveryGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Delivery", Location = new System.Drawing.Point(L, y),
                Size = new System.Drawing.Size(W, 250), Font = font,
            };
            notificationsPanel.Controls.Add(deliveryGroup);
            deliveryGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "When to deliver:", Location = new System.Drawing.Point(12, 26),
                Size = new System.Drawing.Size(110, 18), Font = font, TabStop = false,
            });
            _notifySpeakWhenComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(126, 24), Size = new System.Drawing.Size(230, 22),
                TabIndex = tabIdx++, Font = font, AccessibleName = "When to deliver this event",
            };
            RebuildTimingComboItems(SpeakCondition.Always);
            _notifySpeakWhenComboBox.SelectedIndexChanged += (s, e) => CommitNotifyCheckboxes();
            deliveryGroup.Controls.Add(_notifySpeakWhenComboBox);

            deliveryGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Priority:", Location = new System.Drawing.Point(378, 26),
                Size = new System.Drawing.Size(56, 18), Font = font, TabStop = false,
            });
            _notifyPriorityComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(436, 24), Size = new System.Drawing.Size(180, 22),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Priority",
            };
            // Positions match the NotificationPriority enum (Normal=0, Important=1, Critical=2).
            _notifyPriorityComboBox.Items.AddRange(new object[] { "Standard", "Important", "Critical" });
            _notifyPriorityComboBox.SelectedIndexChanged += (s, e) => CommitNotifyCheckboxes();
            deliveryGroup.Controls.Add(_notifyPriorityComboBox);

            // Status-area delivery choice (2026-09-09).
            deliveryGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Status area:", Location = new System.Drawing.Point(12, 54),
                Size = new System.Drawing.Size(110, 18), Font = font, TabStop = false,
            });
            _notifyStatusDeliveryComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(126, 52), Size = new System.Drawing.Size(230, 22),
                TabIndex = tabIdx++, Font = font,
                AccessibleName = "Status area delivery for this event",
            };
            // Positions match NotificationStatusDelivery (Normal=0, SendImmediately=1, LatestOnly=2).
            _notifyStatusDeliveryComboBox.Items.AddRange(new object[] { "Normal", "Send immediately", "Latest only" });
            _notifyStatusDeliveryComboBox.SelectedIndexChanged += (s, e) => CommitNotifyCheckboxes();
            deliveryGroup.Controls.Add(_notifyStatusDeliveryComboBox);

            // Extra delivery boundaries -- "also speak at these times" (2026-09-09 multi-delivery).
            deliveryGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Also speak at these times (in addition to the one above):",
                Location = new System.Drawing.Point(12, 82), Size = new System.Drawing.Size(W - 24, 18),
                Font = font, TabStop = false,
            });
            _notifySpeakWhenExtraList = new System.Windows.Forms.CheckedListBox
            {
                Location = new System.Drawing.Point(12, 102), Size = new System.Drawing.Size(W - 24, 92),
                TabIndex = tabIdx++, Font = font, CheckOnClick = true,
                AccessibleName = "Also speak this event at these additional times",
            };
            RebuildSpeakWhenExtraItems(SpeakCondition.Always);
            _notifySpeakWhenExtraList.ItemCheck += (s, e) =>
            {
                if (_notifyUpdatingFields) return;
                // Commit AFTER the ItemCheck's own state change settles. BeginInvoke needs a
                // window handle (absent in headless tests) -- fall back to a direct commit,
                // reading the pending check via e.NewValue for the item being toggled.
                if (IsHandleCreated) BeginInvoke((Action)CommitNotifyCheckboxes);
                else CommitNotifyCheckboxes();
            };
            deliveryGroup.Controls.Add(_notifySpeakWhenExtraList);

            _notifyDeliveryExplainLabel = new System.Windows.Forms.Label
            {
                Text = "", Location = new System.Drawing.Point(12, 198), Size = new System.Drawing.Size(W - 24, 46),
                Font = font, ForeColor = System.Drawing.SystemColors.GrayText, TabStop = false,
            };
            deliveryGroup.Controls.Add(_notifyDeliveryExplainLabel);
            y += deliveryGroup.Height + 8;

            // ── E. Repeats ──────────────────────────────────────────────────────────────────
            var repeatsGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Repeats", Location = new System.Drawing.Point(L, y),
                Size = new System.Drawing.Size(W, 80), Font = font,
            };
            notificationsPanel.Controls.Add(repeatsGroup);
            _notifySuppressUnchangedCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Don't repeat if nothing changed",
                Location = new System.Drawing.Point(12, 22), Size = new System.Drawing.Size(280, 20),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Don't repeat if nothing changed",
            };
            _notifySuppressUnchangedCheckBox.CheckedChanged += (s, e) => CommitNotifyCheckboxes();
            repeatsGroup.Controls.Add(_notifySuppressUnchangedCheckBox);
            repeatsGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Minimum seconds between repeats (0 = no limit):",
                Location = new System.Drawing.Point(12, 50), Size = new System.Drawing.Size(256, 18),
                Font = font, TabStop = false,
            });
            // (This row was label to 312, box at 316, label 392 to about 600, box at 560: the
            // second label ran under its box. Now each box follows its own label.)
            _notifyRepeatSecondsUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 0, Maximum = 600, Location = new System.Drawing.Point(270, 48),
                Size = new System.Drawing.Size(64, 22), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Minimum seconds between repeats",
            };
            _notifyRepeatSecondsUpDown.ValueChanged += (s, e) => CommitNotifyNumeric();
            repeatsGroup.Controls.Add(_notifyRepeatSecondsUpDown);
            repeatsGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Minimum gap between any two (ms):",
                Location = new System.Drawing.Point(344, 50), Size = new System.Drawing.Size(200, 18),
                Font = font, TabStop = false,
            });
            _notifyThrottleMsUpDown = new System.Windows.Forms.NumericUpDown
            {
                Minimum = 0, Maximum = 60000, Increment = 100,
                Location = new System.Drawing.Point(546, 48), Size = new System.Drawing.Size(70, 22),
                TabIndex = tabIdx++, Font = font,
                AccessibleName = "Minimum milliseconds between any two announcements of this event",
            };
            _notifyThrottleMsUpDown.ValueChanged += (s, e) => CommitNotifyNumeric();
            repeatsGroup.Controls.Add(_notifyThrottleMsUpDown);
            y += repeatsGroup.Height + 8;

            // ── F. Global speech behaviour ─────────────────────────────────────────────────
            // Its own Options page, Speech, right after Notifications (Jim, 2026-12-22): this
            // page sets up one event at a time; Speech holds what applies to all of them, with
            // its reset button and Notification order.
            if (speechPanel == null)
                speechPanel = new System.Windows.Forms.Panel { AccessibleName = "Speech", AutoScroll = true, Dock = System.Windows.Forms.DockStyle.Fill, Name = "speechPanel" };
            else speechPanel.Controls.Clear();
            int eventsBottom = y;
            y = 8;
            var globalGroup = new System.Windows.Forms.GroupBox
            {
                Text = "Global speech behaviour", Location = new System.Drawing.Point(L, y),
                Size = new System.Drawing.Size(W, 244), Font = font,
            };
            speechPanel.Controls.Add(globalGroup);
            globalGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Routine RX / TX / QSO status line -- when to speak:",
                Location = new System.Drawing.Point(12, 24), Size = new System.Drawing.Size(320, 18),
                Font = font, TabStop = false,
            });
            _pendingRoutineStatusSpeakWhen = ctrl.routineStatusSpeakWhen;
            _pendingRoutineStatusCondition = ctrl.routineStatusCondition;
            _notifyRoutineStatusSpeakWhenComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(336, 22), Size = new System.Drawing.Size(288, 22),
                TabIndex = tabIdx++, Font = font,
                AccessibleName = "When to speak the routine RX, TX and QSO status line",
            };
            RebuildRoutineTimingComboItems(_pendingRoutineStatusCondition);
            _notifyRoutineStatusSpeakWhenComboBox.SelectedIndex = RoutineTimingIndexOf(_pendingRoutineStatusSpeakWhen);
            _notifyRoutineStatusSpeakWhenComboBox.SelectedIndexChanged += (s, e) =>
            {
                if (_notifyUpdatingFields) return;
                int i = _notifyRoutineStatusSpeakWhenComboBox.SelectedIndex;
                if (i >= 0 && i < _routineTimingComboValues.Length)
                    _pendingRoutineStatusSpeakWhen = _routineTimingComboValues[i];
            };
            globalGroup.Controls.Add(_notifyRoutineStatusSpeakWhenComboBox);

            globalGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Routine status line -- operating condition:",
                Location = new System.Drawing.Point(12, 50), Size = new System.Drawing.Size(320, 18),
                Font = font, TabStop = false,
            });
            _notifyRoutineStatusDuringQsoComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(336, 48), Size = new System.Drawing.Size(288, 22),
                TabIndex = tabIdx++, Font = font,
                AccessibleName = "Operating condition for the routine RX, TX and QSO status line",
            };
            _notifyRoutineStatusDuringQsoComboBox.Items.AddRange(new object[]
            {
                "Always speak", "Only during a QSO", "Only when not in a QSO", "Never speak",
            });
            _notifyRoutineStatusDuringQsoComboBox.SelectedIndex = (int)_pendingRoutineStatusCondition;
            _notifyRoutineStatusDuringQsoComboBox.SelectedIndexChanged += (s, e) =>
            {
                if (_notifyUpdatingFields) return;
                _pendingRoutineStatusCondition = (SpeakCondition)_notifyRoutineStatusDuringQsoComboBox.SelectedIndex;
                // Codex #5: keep the global timing list consistent with the condition.
                SpeakWhen prev = _pendingRoutineStatusSpeakWhen;
                _notifyUpdatingFields = true;
                RebuildRoutineTimingComboItems(_pendingRoutineStatusCondition);
                if (_pendingRoutineStatusCondition == SpeakCondition.DuringQsoOnly && prev == SpeakWhen.AfterQso)
                    _pendingRoutineStatusSpeakWhen = SpeakWhen.Now;
                _notifyRoutineStatusSpeakWhenComboBox.SelectedIndex = RoutineTimingIndexOf(_pendingRoutineStatusSpeakWhen);
                _notifyUpdatingFields = false;
            };
            globalGroup.Controls.Add(_notifyRoutineStatusDuringQsoComboBox);

            _suppressReceiveDuringTxCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "While transmitting, don't speak the receive-side \"available stations\" summary",
                AccessibleName = "While transmitting, do not speak the receive-side available stations summary",
                Location = new System.Drawing.Point(12, 76), Size = new System.Drawing.Size(W - 24, 20),
                TabIndex = tabIdx++, Font = font, Checked = ctrl.suppressReceiveNotificationsDuringTx,
            };
            globalGroup.Controls.Add(_suppressReceiveDuringTxCheckBox);

            // 2026-09-05: the two receive-side role scopes. Advanced call layout has two
            // alternating slots that BOTH receive/listen; these choose which slot's routine
            // receive speech Jimmy produces, following the current RX/TX roles when they flip.
            // "Current TX side" still means that slot's RECEIVE information -- physical transmit
            // speech ("sending 73") is a separate clause and is never affected here.
            _pendingReceiveSideIdScope = ctrl.Notifications.ReceiveSideIdScope;
            _pendingReceiveCountScope = ctrl.Notifications.ReceiveCountScope;

            globalGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Receive side name (RX1 / TX2) -- speak for:",
                Location = new System.Drawing.Point(12, 102), Size = new System.Drawing.Size(320, 18),
                Font = font, TabStop = false,
            });
            _notifyReceiveSideIdScopeComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(336, 100), Size = new System.Drawing.Size(288, 22),
                TabIndex = tabIdx++, Font = font,
                AccessibleName = "Which side to speak the receive side name for",
            };
            _notifyReceiveSideIdScopeComboBox.Items.AddRange(_receiveSideScopeLabels);
            _notifyReceiveSideIdScopeComboBox.SelectedIndex = (int)_pendingReceiveSideIdScope;
            _notifyReceiveSideIdScopeComboBox.SelectedIndexChanged += (s, e) =>
            {
                if (_notifyUpdatingFields) return;
                int i = _notifyReceiveSideIdScopeComboBox.SelectedIndex;
                if (i >= 0 && i < _receiveSideScopeValues.Length)
                    _pendingReceiveSideIdScope = _receiveSideScopeValues[i];
            };
            globalGroup.Controls.Add(_notifyReceiveSideIdScopeComboBox);

            globalGroup.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Available-station count -- speak for:",
                Location = new System.Drawing.Point(12, 128), Size = new System.Drawing.Size(320, 18),
                Font = font, TabStop = false,
            });
            _notifyReceiveCountScopeComboBox = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(336, 126), Size = new System.Drawing.Size(288, 22),
                TabIndex = tabIdx++, Font = font,
                AccessibleName = "Which side to speak the available-station count for",
            };
            _notifyReceiveCountScopeComboBox.Items.AddRange(_receiveSideScopeLabels);
            _notifyReceiveCountScopeComboBox.SelectedIndex = (int)_pendingReceiveCountScope;
            _notifyReceiveCountScopeComboBox.SelectedIndexChanged += (s, e) =>
            {
                if (_notifyUpdatingFields) return;
                int i = _notifyReceiveCountScopeComboBox.SelectedIndex;
                if (i >= 0 && i < _receiveSideScopeValues.Length)
                    _pendingReceiveCountScope = _receiveSideScopeValues[i];
            };
            globalGroup.Controls.Add(_notifyReceiveCountScopeComboBox);

            _notifyAnnounceOffFocusCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Announce Important and Critical events when Jimmy's window is not focused",
                AccessibleName = "Announce important and critical events when focus is elsewhere",
                Location = new System.Drawing.Point(12, 158), Size = new System.Drawing.Size(W - 24, 20),
                TabIndex = tabIdx++, Font = font, Checked = ctrl.announceImportantAlertsWhenFocusElsewhere,
            };
            globalGroup.Controls.Add(_notifyAnnounceOffFocusCheckBox);

            // Target-activity unification (2026-09-11): the ONE knob for how often the shared
            // "target is working peer" fact (Smart Start / Station Watch / ordinary callInProg
            // narration alike) repeats while unchanged -- see TargetActivityTracker.cs. Default
            // ON: matches otherStr's own long-standing periodic behavior, so an upgrading
            // profile hears no change. Turning it off asks for change-only narration instead.
            _notifyRepeatUnchangedTargetActivityCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Repeat unchanged station progress each period (repeats say \"still\")",
                AccessibleName = "Repeat unchanged station progress each period",
                Location = new System.Drawing.Point(12, 184), Size = new System.Drawing.Size(W - 24, 20),
                TabIndex = tabIdx++, Font = font,
                Checked = ctrl.Notifications.RepeatUnchangedTargetActivityEachPeriod,
            };
            globalGroup.Controls.Add(_notifyRepeatUnchangedTargetActivityCheckBox);

            // Experiment (Controller.queueSpeechExperiment): queue speech instead of interrupting.
            _notifyQueueSpeechCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "Queue speech instead of interrupting (experimental)",
                AccessibleName = "Queue speech instead of interrupting, experimental",
                Location = new System.Drawing.Point(12, 210), Size = new System.Drawing.Size(W - 24, 20),
                TabIndex = tabIdx++, Font = font, Checked = ctrl.queueSpeechExperiment,
            };
            globalGroup.Controls.Add(_notifyQueueSpeechCheckBox);

            // 2026-10-02 (operator): in a QSO, say what was received together with what is sent,
            // when the transmission starts -- one sentence instead of one cutting off the other.
            _notifyJoinReplyWithTransmitCheckBox = new System.Windows.Forms.CheckBox
            {
                Text = "In a QSO, say what I received together with what I send, at transmit start",
                AccessibleName = "In a QSO, join what I received with what I send",
                Location = new System.Drawing.Point(12, 236), Size = new System.Drawing.Size(W - 24, 20),
                TabIndex = tabIdx++, Font = font, Checked = ctrl.Notifications.JoinReplyWithTransmit,
            };
            globalGroup.Controls.Add(_notifyJoinReplyWithTransmitCheckBox);
            globalGroup.Height += 26;
            y += globalGroup.Height + 10;

            // ── G. Reset ────────────────────────────────────────────────────────────────────
            var resetAllButton = new System.Windows.Forms.Button
            {
                Text = "Reset all events to defaults", Location = new System.Drawing.Point(L, eventsBottom),
                Size = new System.Drawing.Size(210, 27), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Reset all events to defaults",
            };
            resetAllButton.Click += ResetAllNotifications_Click;
            notificationsPanel.Controls.Add(resetAllButton);
            var resetGlobalButton = new System.Windows.Forms.Button
            {
                Text = "Reset global speech settings", Location = new System.Drawing.Point(L, y),
                Size = new System.Drawing.Size(210, 27), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Reset global speech settings to defaults",
            };
            resetGlobalButton.Click += ResetGlobalSpeech_Click;
            speechPanel.Controls.Add(resetGlobalButton);

            // Notification-joining support (2026-09-11): opens NotificationJoinOrderDlg, applying
            // immediately (like Controller.OpenRowDisplayOrderEditor's row-order dialogs) rather
            // than deferring to this dialog's own OK -- it is a self-contained OK/Cancel dialog of
            // its own.
            var notificationOrderButton = new System.Windows.Forms.Button
            {
                Text = "Notification order...", Location = new System.Drawing.Point(L + 222, y),
                Size = new System.Drawing.Size(180, 27), TabIndex = tabIdx++, Font = font,
                AccessibleName = "Notification order",
            };
            notificationOrderButton.Click += NotificationOrder_Click;
            speechPanel.Controls.Add(notificationOrderButton);

            // Only for a Jimmy Next started with --wording (Controller.wordingEditorUnlocked).
            if (ctrl.wordingEditorUnlocked)
            {
                var wordingButton = new System.Windows.Forms.Button
                {
                    Text = "Wording...", Location = new System.Drawing.Point(L + 222, eventsBottom),
                    Size = new System.Drawing.Size(120, 27), TabIndex = tabIdx++, Font = font,
                    AccessibleName = "Wording",
                };
                wordingButton.Click += (s, e) => { using (var dlg = new WordingEditorDlg()) dlg.ShowDialog(this); };
                notificationsPanel.Controls.Add(wordingButton);
            }

            _notifyTypesListBox.SelectedIndex = 0;
        }

        private void NotificationOrder_Click(object sender, EventArgs e)
        {
            using (var dlg = new NotificationJoinOrderDlg(new List<NotificationEventType>(ctrl.Notifications.NotificationJoinOrder)))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                ctrl.Notifications.NotificationJoinOrder = dlg.SelectedOrder;
                ctrl.wsjtxClient?.Notify?.UpdateJoinOrder(dlg.SelectedOrder);
            }
        }

        // Timing-combo items depend on the chosen condition: "After the QSO ends" is dropped for
        // "Only during a QSO" -- at that boundary the condition can never hold (a genuine
        // contradiction). Positions map to SpeakWhen via _timingComboValues.
        private SpeakWhen[] _timingComboValues = System.Array.Empty<SpeakWhen>();
        private void RebuildTimingComboItems(SpeakCondition condition)
        {
            var vals = new List<SpeakWhen> { SpeakWhen.Now, SpeakWhen.TxStart, SpeakWhen.AfterRx, SpeakWhen.AfterTx };
            if (condition != SpeakCondition.DuringQsoOnly) vals.Add(SpeakWhen.AfterQso);
            _timingComboValues = vals.ToArray();
            _notifySpeakWhenComboBox.Items.Clear();
            foreach (var v in vals) _notifySpeakWhenComboBox.Items.Add(TimingLabel(v));
        }
        private static string TimingLabel(SpeakWhen w)
        {
            switch (w)
            {
                case SpeakWhen.RxStart:  return "When receive begins";
                case SpeakWhen.TxStart:  return "When transmit starts";
                case SpeakWhen.AfterRx:  return "After the receive cycle";
                case SpeakWhen.AfterTx:  return "After transmit ends";
                case SpeakWhen.AfterQso: return "After the QSO ends";
                default:                 return "Immediately";
            }
        }

        // The per-event "also speak at these times" checked list (2026-09-09 multi-delivery).
        // Same contradiction rule as RebuildTimingComboItems -- "After the QSO ends" is dropped
        // when the condition is "Only during a QSO". Checked state is preserved by value across
        // a rebuild so toggling the condition does not silently lose the operator's picks.
        private void RebuildSpeakWhenExtraItems(SpeakCondition condition)
        {
            var prevChecked = new System.Collections.Generic.HashSet<SpeakWhen>();
            for (int i = 0; i < _notifySpeakWhenExtraValues.Length && i < _notifySpeakWhenExtraList.Items.Count; i++)
                if (_notifySpeakWhenExtraList.GetItemChecked(i)) prevChecked.Add(_notifySpeakWhenExtraValues[i]);

            var vals = new List<SpeakWhen>
            {
                SpeakWhen.Now, SpeakWhen.RxStart, SpeakWhen.TxStart, SpeakWhen.AfterRx, SpeakWhen.AfterTx,
            };
            if (condition != SpeakCondition.DuringQsoOnly) vals.Add(SpeakWhen.AfterQso);
            _notifySpeakWhenExtraValues = vals.ToArray();
            _notifySpeakWhenExtraList.Items.Clear();
            foreach (var v in vals) _notifySpeakWhenExtraList.Items.Add(TimingLabel(v), prevChecked.Contains(v));
        }
        private int IndexOfTiming(SpeakWhen w)
        {
            for (int i = 0; i < _timingComboValues.Length; i++) if (_timingComboValues[i] == w) return i;
            return 0;
        }
        // GLOBAL routine-status timing combo items. Immediately / After the receive cycle /
        // After transmit ends, plus "After the QSO ends" UNLESS the global condition is
        // "Only during a QSO" (that pair necessarily discards speech -- Codex #5, matching the
        // per-event rule). Selection preserved where still valid; a now-invalid "After the QSO
        // ends" falls back to "Immediately".
        private void RebuildRoutineTimingComboItems(SpeakCondition condition)
        {
            var vals = new List<SpeakWhen> { SpeakWhen.Now, SpeakWhen.AfterRx, SpeakWhen.AfterTx };
            if (condition != SpeakCondition.DuringQsoOnly) vals.Add(SpeakWhen.AfterQso);
            _routineTimingComboValues = vals.ToArray();
            _notifyRoutineStatusSpeakWhenComboBox.Items.Clear();
            foreach (var v in vals) _notifyRoutineStatusSpeakWhenComboBox.Items.Add(TimingLabel(v));
        }
        private int RoutineTimingIndexOf(SpeakWhen w)
        {
            for (int i = 0; i < _routineTimingComboValues.Length; i++) if (_routineTimingComboValues[i] == w) return i;
            return 0;
        }


        private NotificationPolicy CurrentNotifyPolicy()
        {
            if (_notifyTypesListBox.SelectedIndex < 0) return null;
            return _pendingNotifyPolicies[_notifyTypeOrder[_notifyTypesListBox.SelectedIndex]];
        }

        private void LoadSelectedNotifyType()
        {
            var policy = CurrentNotifyPolicy();
            bool has = policy != null;
            NotificationEventType type = has ? _notifyTypeOrder[_notifyTypesListBox.SelectedIndex] : default;
            bool isClause = has && _routineClauseTypes.Contains(type);

            // Template + fields + speech condition + delivery timing apply to EVERY row.
            // Priority and the repeat/gap controls apply only to the independent alert rows: a
            // routine-status wording row is a clause of the one composed status line, not a
            // NotificationCenter event, so it has no priority or per-identity dedup of its own.
            _notifyVarsListBox.Enabled = has;
            _notifyInsertFieldButton.Enabled = has;
            _notifyVarMoveUpButton.Enabled = has;
            _notifyVarMoveDownButton.Enabled = has;
            _notifyTemplateTextBox.Enabled = has;
            _notifyDuringQsoComboBox.Enabled = has;
            _notifySpeakWhenComboBox.Enabled = has;
            // Multi-delivery + status-area choice apply only to published notifications -- a
            // routine-status clause composes into the one status line and has no per-event
            // publish path.
            _notifySpeakWhenExtraList.Enabled = has && !isClause;
            _notifyStatusDeliveryComboBox.Enabled = has && !isClause;
            _notifyPriorityComboBox.Enabled = has && !isClause;
            _notifySuppressUnchangedCheckBox.Enabled = has && !isClause;
            _notifyRepeatSecondsUpDown.Enabled = has && !isClause;
            _notifyThrottleMsUpDown.Enabled = has && !isClause;
            _notifyClauseNoteLabel.Visible = isClause;
            // Receive cycle summary's own opt-in "clear when empty" checkbox -- not applicable
            // to any other event (see its own construction comment).
            bool isReceiveCycleSummary = has && type == NotificationEventType.ReceiveCycleSummary;
            _notifyClearReceiveCycleSummaryWhenEmptyCheckBox.Visible = isReceiveCycleSummary;
            _notifyClearReceiveCycleSummaryWhenEmptyCheckBox.Enabled = isReceiveCycleSummary;
            bool isLastingProblem = has && NotificationCenter.ProblemResolvedBy.ContainsKey(type);
            _notifyStayOnStatusLineCheckBox.Visible = isLastingProblem;
            _notifyStayOnStatusLineCheckBox.Enabled = isLastingProblem;
            if (!has) { _notifyDeliveryExplainLabel.Text = ""; return; }

            _notifyUpdatingFields = true;
            try
            {
                _notifyTemplateTextBox.Text = policy.Template;
                // Codex #8: if the saved wording for this event failed validation at load, say
                // so -- Jimmy is showing/using the default, not the rejected text.
                _notifyValidationLabel.Text =
                    (ctrl.Notifications.RejectedTemplates != null
                     && ctrl.Notifications.RejectedTemplates.ContainsKey(type))
                        ? "Your saved wording for this event was not valid and Jimmy is using the "
                          + "default shown. Edit and save to replace it."
                        : "";
                _notifyDuringQsoComboBox.SelectedIndex = (int)policy.Condition;
                RebuildTimingComboItems(policy.Condition);
                _notifySpeakWhenComboBox.SelectedIndex = IndexOfTiming(policy.SpeakWhen);
                _notifyStatusDeliveryComboBox.SelectedIndex = (int)policy.StatusDelivery;
                // "Also speak at" -- check every boundary in the effective set (the primary
                // included; changing the primary combo later just re-classifies it as an extra).
                RebuildSpeakWhenExtraItems(policy.Condition);
                var effSet = new System.Collections.Generic.HashSet<SpeakWhen>(policy.EffectiveSpeakWhenSet());
                for (int i = 0; i < _notifySpeakWhenExtraValues.Length && i < _notifySpeakWhenExtraList.Items.Count; i++)
                    _notifySpeakWhenExtraList.SetItemChecked(i, effSet.Contains(_notifySpeakWhenExtraValues[i]));
                _notifySuppressUnchangedCheckBox.Checked = policy.SuppressUnchanged;
                _notifyStayOnStatusLineCheckBox.Checked = policy.StayOnStatusLine;
                _notifyRepeatSecondsUpDown.Value = System.Math.Max(_notifyRepeatSecondsUpDown.Minimum, System.Math.Min(_notifyRepeatSecondsUpDown.Maximum, policy.RepeatSeconds));
                _notifyThrottleMsUpDown.Value = System.Math.Max(_notifyThrottleMsUpDown.Minimum, System.Math.Min(_notifyThrottleMsUpDown.Maximum, policy.ThrottleMilliseconds));
                _notifyPriorityComboBox.SelectedIndex = (int)policy.Priority;
                RefreshNotifyVarsList();
            }
            finally
            {
                _notifyUpdatingFields = false;
            }
            UpdateNotifyDeliveryExplain(policy, isClause);
        }

        // Plain-language read-out of what the current condition + timing + priority actually do,
        // and how a contradictory combination is resolved.
        private void UpdateNotifyDeliveryExplain(NotificationPolicy policy, bool isClause)
        {
            string clausePrefix = isClause
                ? "This wording is a clause of the one routine status line. Clauses that share a "
                  + "boundary are spoken together as one announcement. "
                : "";
            string cond;
            switch (policy.Condition)
            {
                case SpeakCondition.DuringQsoOnly:  cond = "only while a QSO is active"; break;
                case SpeakCondition.OutsideQsoOnly: cond = "only when no QSO is active"; break;
                case SpeakCondition.Never:          cond = "never (shown on screen and in history only)"; break;
                default:                            cond = "whether or not a QSO is active"; break;
            }
            string timing;
            switch (policy.SpeakWhen)
            {
                case SpeakWhen.TxStart:  timing = "when transmission physically starts"; break;
                case SpeakWhen.AfterRx:  timing = "after the receive cycle's decodes are processed"; break;
                case SpeakWhen.AfterTx:  timing = "after transmission physically ends"; break;
                case SpeakWhen.AfterQso: timing = "after the QSO ends"; break;
                default:                 timing = "immediately"; break;
            }
            string text;
            if (policy.Condition == SpeakCondition.Never)
                text = clausePrefix + "Spoken " + cond + ".";
            else
            {
                text = clausePrefix + "Spoken " + cond + ", delivered " + timing + ".";
                if (policy.Condition == SpeakCondition.OutsideQsoOnly && policy.SpeakWhen == SpeakWhen.AfterQso)
                    text += " (Can occur during a QSO, held, then spoken once the QSO ends.)";
                if (!isClause && policy.Priority == NotificationPriority.Critical)
                    text = "Critical: spoken the instant it happens, overriding the condition and timing above, "
                         + "and always announced to your screen reader even when Jimmy's window is not focused. "
                         + "Safety events should not be set to \"Never speak\". (No beep -- Jimmy plays only its "
                         + "own Options > Sounds cues.)";
                else if (!isClause && policy.Priority == NotificationPriority.Important)
                    text += " Important: also announced to your screen reader while Jimmy's window is not "
                          + "focused, when \"Announce Important and Critical events when focus is elsewhere\" "
                          + "is on below. No beep.";
            }
            _notifyDeliveryExplainLabel.Text = text;
        }

        // Rebuilds the Available-fields list from the CURRENT template text -- the template
        // string is the single source of truth. Fields already used in the template are listed
        // first, in template order (so Move earlier / Move later track sensibly); the rest
        // follow in registry order. A plain list -- selection, not check state.
        private void RefreshNotifyVarsList()
        {
            var type = _notifyTypeOrder[_notifyTypesListBox.SelectedIndex];
            var applicable = NotificationVariableRegistry.For(type);
            var present = NotificationTemplateEngine.ExtractVariableNames(_notifyTemplateTextBox.Text);

            _notifyVarsListEntries = new List<NotificationVariable>();
            foreach (string key in present)
            {
                NotificationVariable found = null;
                foreach (var x in applicable) { if (x.Key == key) { found = x; break; } }
                if (found != null && !_notifyVarsListEntries.Contains(found)) _notifyVarsListEntries.Add(found);
            }
            foreach (var v in applicable)
                if (!_notifyVarsListEntries.Contains(v)) _notifyVarsListEntries.Add(v);

            var presentSet = new HashSet<string>(present);
            _notifyUpdatingFields = true;
            _notifyVarsListBox.BeginUpdate();
            try
            {
                _notifyVarsListBox.Items.Clear();
                foreach (var v in _notifyVarsListEntries)
                {
                    // Codex: plain words, not a symbol -- JAWS/NVDA read "In use:" reliably.
                    string mark = presentSet.Contains(v.Key) ? "In use: " : "Not used: ";
                    _notifyVarsListBox.Items.Add($"{mark}{{{v.Key}}} — {v.Description}");
                }
            }
            finally
            {
                _notifyVarsListBox.EndUpdate();
                _notifyUpdatingFields = false;
            }
        }

        // Insert the selected field's {Token} into the template at the caret (or append it,
        // comma-separated, when the caret is at the end). Literal text is never disturbed.
        private void InsertNotifyField()
        {
            var policy = CurrentNotifyPolicy();
            if (policy == null || _notifyVarsListBox.SelectedIndex < 0
                || _notifyVarsListBox.SelectedIndex >= _notifyVarsListEntries.Count) return;
            string token = "{" + _notifyVarsListEntries[_notifyVarsListBox.SelectedIndex].Key + "}";

            string cur = _notifyTemplateTextBox.Text ?? "";
            int caret = _notifyTemplateTextBox.SelectionStart;
            if (caret < 0 || caret > cur.Length) caret = cur.Length;
            string insert = token;
            if (caret == cur.Length && cur.Length > 0 && !cur.EndsWith(" ") && !cur.EndsWith(","))
                insert = ", " + token;   // appending -> separate from the preceding word
            string next = cur.Substring(0, caret) + insert + cur.Substring(caret);

            var type = _notifyTypeOrder[_notifyTypesListBox.SelectedIndex];
            string error = NotificationVariableRegistry.Validate(next, type);
            if (error != null) { _notifyValidationLabel.Text = error; return; }

            policy.Template = next;
            _notifyUpdatingFields = true;
            _notifyTemplateTextBox.Text = next;
            _notifyTemplateTextBox.SelectionStart = caret + insert.Length;
            _notifyValidationLabel.Text = "";
            _notifyUpdatingFields = false;
            RefreshNotifyVarsList();
        }

        private void MoveNotifyVar(int direction)
        {
            var policy = CurrentNotifyPolicy();
            if (policy == null || _notifyVarsListBox.SelectedIndex < 0
                || _notifyVarsListBox.SelectedIndex >= _notifyVarsListEntries.Count) return;
            var variable = _notifyVarsListEntries[_notifyVarsListBox.SelectedIndex];

            var components = NotificationTemplateEngine.ParseComponents(policy.Template);
            var varIndexes = new List<int>();
            for (int i = 0; i < components.Count; i++) if (components[i].IsVariable) varIndexes.Add(i);
            int thisPos = varIndexes.FindIndex(i => components[i].Text == variable.Key);
            int swapWith = thisPos + direction;
            if (thisPos < 0 || swapWith < 0 || swapWith >= varIndexes.Count)
            {
                _notifyValidationLabel.Text = "That field is not in the template, or is already at the "
                    + (direction < 0 ? "start" : "end") + ".";
                return;
            }

            // Swap just the two variable TOKENS in place -- every literal-text component stays
            // exactly where it is, so nothing an operator typed around them ever moves.
            int a = varIndexes[thisPos], b = varIndexes[swapWith];
            var tmp = components[a];
            components[a] = components[b];
            components[b] = tmp;

            var sb = new System.Text.StringBuilder();
            foreach (var c in components) sb.Append(c.IsVariable ? "{" + c.Text + "}" : c.Text);
            policy.Template = sb.ToString();

            ApplyNotifyTemplateChange(policy, resyncVars: true);
            int newIdx = _notifyVarsListEntries.FindIndex(v => v.Key == variable.Key);
            if (newIdx >= 0) _notifyVarsListBox.SelectedIndex = newIdx;
        }

        private void CommitNotifyTemplateText()
        {
            if (_notifyUpdatingFields) return;
            var policy = CurrentNotifyPolicy();
            if (policy == null) return;
            if (policy.Template == _notifyTemplateTextBox.Text) return;

            var type = _notifyTypeOrder[_notifyTypesListBox.SelectedIndex];
            string error = NotificationVariableRegistry.Validate(_notifyTemplateTextBox.Text, type);
            if (error != null)
            {
                // Do NOT touch policy.Template or the text box's own text -- the operator's edit
                // stays exactly as typed so they can fix it.
                _notifyValidationLabel.Text = error;
                return;
            }

            _notifyValidationLabel.Text = "";
            policy.Template = _notifyTemplateTextBox.Text;
            RefreshNotifyVarsList();
        }

        // Shared tail for the Move earlier / Move later edits: the new text is well-formed
        // (built from real components), so there's nothing to validate -- push it into the text
        // box and resync the field list from it.
        private void ApplyNotifyTemplateChange(NotificationPolicy policy, bool resyncVars)
        {
            _notifyUpdatingFields = true;
            try
            {
                _notifyTemplateTextBox.Text = policy.Template;
                _notifyValidationLabel.Text = "";
            }
            finally
            {
                _notifyUpdatingFields = false;
            }
            if (resyncVars) RefreshNotifyVarsList();
        }

        private void CommitNotifyCheckboxes()
        {
            if (_notifyUpdatingFields) return;
            var policy = CurrentNotifyPolicy();
            if (policy == null) return;

            var condition = (SpeakCondition)_notifyDuringQsoComboBox.SelectedIndex;   // 0..3 map directly

            // Contradiction handling: "Only during a QSO" cannot pair with "After the QSO ends".
            // Rebuild the timing list to add/remove that option, keeping the current pick where
            // it is still valid (falling back to Immediately if it was the now-invalid one).
            bool afterQsoAllowed = condition != SpeakCondition.DuringQsoOnly;
            bool afterQsoListed = System.Array.IndexOf(_timingComboValues, SpeakWhen.AfterQso) >= 0;
            if (afterQsoAllowed != afterQsoListed)
            {
                SpeakWhen prev = _notifySpeakWhenComboBox.SelectedIndex >= 0
                    && _notifySpeakWhenComboBox.SelectedIndex < _timingComboValues.Length
                    ? _timingComboValues[_notifySpeakWhenComboBox.SelectedIndex] : SpeakWhen.Now;
                _notifyUpdatingFields = true;
                RebuildTimingComboItems(condition);
                _notifySpeakWhenComboBox.SelectedIndex =
                    IndexOfTiming((!afterQsoAllowed && prev == SpeakWhen.AfterQso) ? SpeakWhen.Now : prev);
                // Keep the "also speak at" list's After-the-QSO-ends option in step too.
                RebuildSpeakWhenExtraItems(condition);
                _notifyUpdatingFields = false;
            }

            SpeakWhen timing = _notifySpeakWhenComboBox.SelectedIndex >= 0
                && _notifySpeakWhenComboBox.SelectedIndex < _timingComboValues.Length
                ? _timingComboValues[_notifySpeakWhenComboBox.SelectedIndex] : SpeakWhen.Now;

            bool isClause = _notifyTypesListBox.SelectedIndex >= 0
                && _routineClauseTypes.Contains(_notifyTypeOrder[_notifyTypesListBox.SelectedIndex]);

            policy.Condition = condition;
            policy.SpeakWhen = timing;
            // Keep the legacy fields loosely in step for a clean rollback to a pre-SpeakWhen build.
            policy.Timing = timing == SpeakWhen.AfterRx
                ? NotificationTiming.NextPeriodBoundary : NotificationTiming.Immediate;
            policy.DeferWhileTransmitting = timing == SpeakWhen.AfterTx;
            policy.SuppressUnchanged = _notifySuppressUnchangedCheckBox.Checked;
            if (_notifyStayOnStatusLineCheckBox.Visible) policy.StayOnStatusLine = _notifyStayOnStatusLineCheckBox.Checked;
            int pi = _notifyPriorityComboBox.SelectedIndex;
            policy.Priority = pi == 2 ? NotificationPriority.Critical
                            : pi == 1 ? NotificationPriority.Important
                            : NotificationPriority.Normal;

            // 2026-09-09 -- status-area delivery choice (published events only).
            int sd = _notifyStatusDeliveryComboBox.SelectedIndex;
            policy.StatusDelivery = sd == 1 ? NotificationStatusDelivery.SendImmediately
                                  : sd == 2 ? NotificationStatusDelivery.LatestOnly
                                  : NotificationStatusDelivery.Normal;

            // 2026-09-09 -- the multi-delivery set: the primary boundary plus any checked
            // "also speak at" boundaries. Just the primary -> leave the set null so the policy
            // is byte-identical to a single-boundary one. A routine-status clause never gets a
            // multi-set (it composes into one utterance).
            if (isClause)
            {
                policy.SpeakWhenSet = null;
            }
            else
            {
                var set = new List<SpeakWhen> { timing };
                for (int i = 0; i < _notifySpeakWhenExtraValues.Length && i < _notifySpeakWhenExtraList.Items.Count; i++)
                    if (_notifySpeakWhenExtraList.GetItemChecked(i) && !set.Contains(_notifySpeakWhenExtraValues[i]))
                        set.Add(_notifySpeakWhenExtraValues[i]);
                policy.SpeakWhenSet = set.Count > 1 ? set : null;
            }

            UpdateNotifyDeliveryExplain(policy, isClause);
        }

        private void CommitNotifyNumeric()
        {
            if (_notifyUpdatingFields) return;
            var policy = CurrentNotifyPolicy();
            if (policy == null) return;
            policy.RepeatSeconds = (int)_notifyRepeatSecondsUpDown.Value;
            policy.ThrottleMilliseconds = (int)_notifyThrottleMsUpDown.Value;
        }

        private void ResetThisNotification_Click(object sender, EventArgs e)
        {
            if (_notifyTypesListBox.SelectedIndex < 0) return;
            var type = _notifyTypeOrder[_notifyTypesListBox.SelectedIndex];
            _pendingNotifyPolicies[type] = NotificationDefaults.Policies[type].Clone();
            _notifyUpdatingFields = true;
            _notifyTypesListBox.SetItemChecked(_notifyTypesListBox.SelectedIndex, _pendingNotifyPolicies[type].Enabled);
            _notifyUpdatingFields = false;
            LoadSelectedNotifyType();
        }

        private void ResetAllNotifications_Click(object sender, EventArgs e)
        {
            var result = MessageBox.Show(
                "Reset every event's template, condition, timing, priority and repeat settings to "
                + "Jimmy's built-in defaults? (This does not touch the Global speech behaviour "
                + "settings -- use \"Reset global speech settings\" for those.)",
                ctrl.friendlyName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (result != DialogResult.Yes) return;

            foreach (var type in _notifyTypeOrder)
                _pendingNotifyPolicies[type] = NotificationDefaults.Policies[type].Clone();

            _notifyUpdatingFields = true;
            for (int i = 0; i < _notifyTypeOrder.Count; i++)
                _notifyTypesListBox.SetItemChecked(i, _pendingNotifyPolicies[_notifyTypeOrder[i]].Enabled);
            _notifyUpdatingFields = false;
            LoadSelectedNotifyType();
        }

        // Section F -- the global controls. Like every other Options setting these are PENDING
        // until OK (Codex #7): this only resets the pending values + widgets; nothing reaches
        // Controller / the INI unless the operator then presses OK.
        private void ResetGlobalSpeech_Click(object sender, EventArgs e)
        {
            var result = MessageBox.Show(
                "Reset the Global speech behaviour settings (routine status timing and condition, "
                + "the receive side name and available-station count scopes, the transmit-time "
                + "summary suppression, and the off-focus announcement) to defaults? This takes "
                + "effect when you press OK.",
                ctrl.friendlyName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (result != DialogResult.Yes) return;

            _pendingRoutineStatusSpeakWhen = SpeakWhen.Now;
            _pendingRoutineStatusCondition = SpeakCondition.Always;
            _pendingReceiveSideIdScope = ReceiveSideScope.Both;
            _pendingReceiveCountScope = ReceiveSideScope.Both;

            _notifyUpdatingFields = true;
            RebuildRoutineTimingComboItems(_pendingRoutineStatusCondition);
            _notifyRoutineStatusSpeakWhenComboBox.SelectedIndex = RoutineTimingIndexOf(_pendingRoutineStatusSpeakWhen);
            _notifyRoutineStatusDuringQsoComboBox.SelectedIndex = (int)_pendingRoutineStatusCondition;
            _notifyReceiveSideIdScopeComboBox.SelectedIndex = (int)_pendingReceiveSideIdScope;
            _notifyReceiveCountScopeComboBox.SelectedIndex = (int)_pendingReceiveCountScope;
            _suppressReceiveDuringTxCheckBox.Checked = false;
            _notifyAnnounceOffFocusCheckBox.Checked = false;
            _notifyRepeatUnchangedTargetActivityCheckBox.Checked = true;
            _notifyJoinReplyWithTransmitCheckBox.Checked = false;
            _notifyUpdatingFields = false;
        }

        private void SaveNotificationsTab()
        {
            if (_pendingNotifyPolicies == null) return;
            // Commit the field the operator is currently sitting in, in case OK was clicked
            // without ever leaving the Template box (Leave never fired).
            CommitNotifyTemplateText();
            foreach (var kv in _pendingNotifyPolicies)
                ctrl.Notifications.Policies[kv.Key] = kv.Value;
            // On OK the committed policies ARE the accepted state -- clear the load-time
            // rejected-template notices so a reopen doesn't keep warning about wording the
            // operator has now seen (and possibly replaced).
            ctrl.Notifications.RejectedTemplates?.Clear();

            // Global speech behaviour -- committed here (Codex #7), not by the live handlers.
            ctrl.suppressReceiveNotificationsDuringTx = _suppressReceiveDuringTxCheckBox?.Checked ?? false;
            ctrl.announceImportantAlertsWhenFocusElsewhere = _notifyAnnounceOffFocusCheckBox?.Checked ?? false;
            ctrl.queueSpeechExperiment = _notifyQueueSpeechCheckBox?.Checked ?? false;
            if (ctrl.wsjtxClient?.Notify != null) ctrl.wsjtxClient.Notify.Speech.JoinEverything = ctrl.queueSpeechExperiment;
            ctrl.routineStatusSpeakWhen = _pendingRoutineStatusSpeakWhen;
            ctrl.routineStatusCondition = _pendingRoutineStatusCondition;
            ctrl.Notifications.ReceiveSideIdScope = _pendingReceiveSideIdScope;
            ctrl.Notifications.ReceiveCountScope = _pendingReceiveCountScope;
            ctrl.Notifications.ClearReceiveCycleSummaryWhenEmpty = _notifyClearReceiveCycleSummaryWhenEmptyCheckBox?.Checked ?? false;
            ctrl.Notifications.RepeatUnchangedTargetActivityEachPeriod = _notifyRepeatUnchangedTargetActivityCheckBox?.Checked ?? true;
            ctrl.Notifications.JoinReplyWithTransmit = _notifyJoinReplyWithTransmitCheckBox?.Checked ?? false;
            ctrl.PersistRoutineStatusSpeakWhen();
        }


        private void UpdateRadioHostPortEnabled()
        {
            bool external = _radioUseExternalCheckBox?.Checked ?? false;
            if (_radioHostTextBox != null) _radioHostTextBox.Enabled = external;
            if (_radioPortTextBox != null) _radioPortTextBox.Enabled = external;
            if (_radioRigModelCombo != null) _radioRigModelCombo.Enabled = !external;
            if (_radioComPortTextBox != null) _radioComPortTextBox.Enabled = !external;
            if (_radioBaudRateTextBox != null) _radioBaudRateTextBox.Enabled = !external;
        }

        // Sets the test-result label's text AND fires the MSAA NameChanged notification --
        // JAWS/NVDA do not announce a plain Label.Text change on an unfocused control, so
        // without this the result was only ever visible to sighted users (confirmed live,
        // 2026-08-06: "when i do the test radio button nothing happens either"). Does NOT move
        // focus -- this is the correct, non-focus-stealing way to announce a status change in
        // response to the user's own just-taken action.
        private void SetRadioTestResult(string text)
        {
            _radioTestResultLabel.Text = text;
            _radioTestResultLabel.AnnounceTextChanged();
        }

        // AccessibilityNotifyClients is `protected` on Control -- a plain Label can't be told to
        // fire it from outside its own class, hence this thin subclass exposing it publicly. See
        // SetRadioTestResult's own comment for why this exists at all.
        private class AnnouncingLabel : System.Windows.Forms.Label
        {
            public void AnnounceTextChanged() =>
                AccessibilityNotifyClients(System.Windows.Forms.AccessibleEvents.NameChange, -1);
        }

        // A label change alone was reported live, 2026-08-06, as unreliable ("got nothing back")
        // -- AccessibilityNotifyClients announces out of context if the operator has already
        // tabbed elsewhere, and is silent if they haven't yet interacted with the label at all.
        // A modal MessageBox always steals focus and is always announced by JAWS/NVDA, so it is
        // the result path that cannot be missed; the label is kept too for sighted users glancing
        // at the dialog.
        // Nexus's own Test CAT through the engine (2026-12-17): the engine's radio loop re-probes the
        // radio with the saved settings and says what it found, as the Nexus desktop does. It
        // replaces a separate rigctld test that only asked whether a port answered.
        private async void RadioTestButton_Click(object sender, EventArgs e)
        {
            SetRadioTestResult("Testing...");
            _radioTestButton.Enabled = false;
            bool ok = false; string detail = null, error = null;
            await System.Threading.Tasks.Task.Run(() => ok = new ExternalDataClient().TestCat(out detail, out error));
            if (IsDisposed) return;
            _radioTestButton.Enabled = true;
            string resultText = error != null ? "FAIL: " + error
                              : (ok ? "PASS" : "FAIL") + (string.IsNullOrWhiteSpace(detail) ? "" : ": " + detail.Trim());
            SetRadioTestResult(resultText);
            System.Windows.Forms.MessageBox.Show(this, resultText, "Radio Test Result",
                System.Windows.Forms.MessageBoxButtons.OK,
                ok ? System.Windows.Forms.MessageBoxIcon.Information : System.Windows.Forms.MessageBoxIcon.Error);
        }

        // Repeat limit / TX watchdog authority split, 2026-08-24: see _wasRepeatLimit's own
        // comment. Deliberately does NOT touch timeoutNumUpDown.Value itself -- that already
        // applied live the instant the operator changed it (ValueChanged); this only restarts the
        // engine so its own tx_watchdog_min catches up, and only when the value genuinely
        // changed during this Options session.
        private void SaveRepeatLimitTab()
        {
            if (ctrl.timeoutNumUpDown.Value != _wasRepeatLimit)
                ctrl.ApplyEngineMode();
        }

        private void SaveRadioTab()
        {
            if (_radioRigModelCombo == null) return;

            // Snapshot everything ApplyEngineMode() actually cares about, from BEFORE this
            // save's writes below -- confirmed live, 2026-08-07: it used to run unconditionally
            // on every single Options save, restarting the live native engine even when the
            // operator only touched an unrelated tab (e.g. Logbook Sync). That restart does not
            // durably preserve the radio's actual current frequency, so it retuned the
            // operator's real radio away from what it was actually on (40m -> 20m), with no
            // radio-related change intended at all. Now: only restart when something that
            // actually feeds into it changed.
            string wasMyCall = ctrl.NativeEngine.MyCall;
            string wasMyGrid = ctrl.NativeEngine.MyGrid;
            string wasAudioIn = ctrl.NativeEngine.AudioInputDevice;
            string wasAudioOut = ctrl.NativeEngine.AudioOutputDevice;
            string wasDxClusterAddress = ctrl.dxClusterAddress;
            var r = ctrl.Radio;
            var wasRadioMode = r.Mode;
            string wasRigModel = r.RigModel;
            string wasComPort = r.ComPort;
            string wasBaudRate = r.BaudRate;
            bool wasUseExternal = r.UseExternalRigctld;
            string wasHost = r.RigctldHost;
            int wasPort = r.RigctldPort;
            bool wasPttEnabled = r.PttEnabled;
            PttMethod wasPttMethod = r.PttMethod;
            RadioTxMode wasTxMode = r.TxMode;
            bool wasPttDataSource = r.PttDataSource;
            RadioSplitMode wasSplitMode = r.SplitMode;
            string wasPttSerialPort = r.PttSerialPort;

            ctrl.Radio.Mode = RadioControlMode.HamlibRigctld;   // the only radio mode (2026-10-01)
            ctrl.Radio.RigModel = ExtractRigModelId(_radioRigModelCombo.Text.Trim());
            ctrl.Radio.ComPort = _radioComPortTextBox.Text.Trim();
            ctrl.Radio.BaudRate = _radioBaudRateTextBox.Text.Trim();
            ctrl.Radio.UseExternalRigctld = _radioUseExternalCheckBox.Checked;
            ctrl.Radio.RigctldHost = _radioHostTextBox.Text.Trim();
            // Release-audit finding, 2026-08-20: an invalid/out-of-range port used to be
            // silently discarded here -- ctrl.Radio.RigctldPort just kept its previous value
            // with no warning, no correction, and no re-highlighting, unlike RadioTestButton_
            // Click's own handling of the same field (falls back to a sensible default on the
            // same bad input). Now surfaced to the operator instead of disappearing silently.
            if (int.TryParse(_radioPortTextBox.Text.Trim(), out int port) && port > 0 && port <= 65535)
            {
                ctrl.Radio.RigctldPort = port;
            }
            else
            {
                MessageBox.Show(
                    $"'{_radioPortTextBox.Text.Trim()}' is not a valid rigctld port (must be 1-65535). Keeping the previous port, {ctrl.Radio.RigctldPort}.",
                    "Invalid Radio Port", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _radioPortTextBox.Text = ctrl.Radio.RigctldPort.ToString();
            }
            ctrl.Radio.PttEnabled = _radioPttEnabledCheckBox.Checked;
            ctrl.Radio.PttMethod = _radioPttMethodCombo != null && Enum.TryParse(_radioPttMethodCombo.SelectedItem as string, out PttMethod pttMethod)
                ? pttMethod : ctrl.Radio.PttMethod;
            if (_radioModeNoneRb != null)
            {
                ctrl.Radio.TxMode = _radioModeNoneRb.Checked ? RadioTxMode.None
                    : _radioModeUsbRb.Checked ? RadioTxMode.Usb
                    : RadioTxMode.DataPkt;
            }
            if (_radioPttDataSourceCheckBox != null) ctrl.Radio.PttDataSource = _radioPttDataSourceCheckBox.Checked;
            if (_radioSplitNoneRb != null)
            {
                ctrl.Radio.SplitMode = _radioSplitRigRb.Checked ? RadioSplitMode.Rig
                    : _radioSplitFakeItRb.Checked ? RadioSplitMode.FakeIt
                    : RadioSplitMode.None;
            }
            if (_radioPttSerialPortCombo != null) ctrl.Radio.PttSerialPort = _radioPttSerialPortCombo.Text.Trim();
            // Release-audit finding, 2026-08-20: HaltTxOnHighSwr/SwrHaltThreshold used to be
            // included in radioSettingsChanged below, forcing a full EngineHost/radio/audio
            // restart (interrupting decode/audio/CAT, risking a missed slot) for what is really a
            // live-read-only Jimmy-side setting -- DirectApplyStatus (WsjtxClient.Direct.cs)
            // reads ctrl.Radio.HaltTxOnHighSwr/SwrHaltThreshold directly on every SNAPSHOT poll
            // tick; neither one is ever baked into the engine host's own launch args the way an
            // actual radio-identity setting (rig model, CAT port, PTT method, ...) is. Same
            // "not part of radioSettingsChanged, read live" shape as AudioStepDb/
            // RememberTxLevelPerBand just below -- moved to sit with them instead of with the
            // real restart-requiring radio settings above.
            if (_radioHaltTxOnHighSwrCheckBox != null) ctrl.Radio.HaltTxOnHighSwr = _radioHaltTxOnHighSwrCheckBox.Checked;
            if (_radioSwrHaltThresholdUpDown != null) ctrl.Radio.SwrHaltThreshold = (double)_radioSwrHaltThresholdUpDown.Value;
            // Not part of radioSettingsChanged below -- read live on every AudioLevel() call
            // (WsjtxClient.BandAudio.cs), never baked into the engine's own launch args, so no
            // restart is ever needed for this one to take effect.
            if (_radioAudioStepUpDown != null) ctrl.Radio.AudioStepDb = (double)_radioAudioStepUpDown.Value;
            // No restart needed: the engine does the remembering (Nexus 1.23), so a change is
            // handed to it straight away (WsjtxClient.BandAudio.cs's DirectSendFtDriveMemory).
            if (_radioRememberTxLevelPerBandCheckBox != null
                && ctrl.Radio.RememberTxLevelPerBand != _radioRememberTxLevelPerBandCheckBox.Checked)
            {
                ctrl.Radio.RememberTxLevelPerBand = _radioRememberTxLevelPerBandCheckBox.Checked;
                wsjtxClient?.DirectSendFtDriveMemory();
            }
            // Same live-read, no-restart-needed shape -- WsjtxClient.BandAudio.cs's ReportPowerSwr()
            // (Alt+Q) reads this directly off ctrl.Radio on each press.
            if (_radioExplainMeterReadingsCheckBox != null) ctrl.Radio.ExplainMeterReadings = _radioExplainMeterReadingsCheckBox.Checked;
            if (_radioMeterFeedbackCombo != null && _radioMeterFeedbackCombo.SelectedIndex >= 0)
                ctrl.Radio.TxMeterFeedback = (TxMeterFeedbackMode)_radioMeterFeedbackCombo.SelectedIndex;

            // Normalize case on entry: this call/grid flows straight into jimmy-engine-host's
            // --mycall (see DecodeMessage.IsCallTo's own comment on the 2026-08-07
            // case-sensitivity bug that came from an operator-typed lower-case callsign never
            // matching upper-case decoded wire text). Fixing the comparison to be
            // case-insensitive is the real fix; normalizing here too is defense in depth, and
            // makes the field actually look right either way.
            ctrl.NativeEngine.MyCall = _engineMyCallTextBox.Text.Trim().ToUpperInvariant();
            ctrl.NativeEngine.MyGrid = FormatGridSquare(_engineMyGridTextBox.Text.Trim());
            // T13 fix, 2026-08-23: translate the visible "System default" label back to the
            // empty string NativeEngine.AudioInputDevice/AudioOutputDevice have always stored it
            // as -- no INI/storage format change, only the combo's own displayed text changed.
            ctrl.NativeEngine.AudioInputDevice = ToStoredDeviceName(_engineAudioDeviceCombo.Text.Trim());
            ctrl.NativeEngine.AudioOutputDevice = ToStoredDeviceName(_engineAudioOutputDeviceCombo.Text.Trim());
            if (_dxClusterAddressTextBox != null) ctrl.dxClusterAddress = _dxClusterAddressTextBox.Text.Trim();

            // Only restart if something it actually depends on changed -- see this method's own
            // opening comment. radioSettingsChanged feeds ApplyEngineMode(): Launch() bakes the
            // whole Radio settings object into the engine host's own CLI args, so a Radio-only
            // change still needs a restart to take effect.
            bool engineIdentityChanged =
                wasMyCall != ctrl.NativeEngine.MyCall || wasMyGrid != ctrl.NativeEngine.MyGrid ||
                wasAudioIn != ctrl.NativeEngine.AudioInputDevice || wasAudioOut != ctrl.NativeEngine.AudioOutputDevice ||
                wasDxClusterAddress != ctrl.dxClusterAddress;
            bool radioSettingsChanged =
                wasRadioMode != r.Mode || wasRigModel != r.RigModel || wasComPort != r.ComPort ||
                wasBaudRate != r.BaudRate || wasUseExternal != r.UseExternalRigctld || wasHost != r.RigctldHost ||
                wasPort != r.RigctldPort || wasPttEnabled != r.PttEnabled || wasPttMethod != r.PttMethod ||
                wasTxMode != r.TxMode || wasPttDataSource != r.PttDataSource ||
                wasSplitMode != r.SplitMode || wasPttSerialPort != r.PttSerialPort;

            if (engineIdentityChanged || radioSettingsChanged)
            {
                // Phase 4: radio and audio changes go to the running engine live (Nexus's own radio
                // loop rebuilds CAT / reopens audio). A callsign, grid or DX cluster change still
                // restarts the engine, as does a live apply that was not accepted.
                bool identityOrClusterChanged =
                    wasMyCall != ctrl.NativeEngine.MyCall || wasMyGrid != ctrl.NativeEngine.MyGrid ||
                    wasDxClusterAddress != ctrl.dxClusterAddress;
                if (identityOrClusterChanged || !ctrl.TryApplyEngineSettingsLive())
                    ctrl.ApplyEngineMode();
            }
        }

        // Options > Decode tab. Only DecodeDepth has a live control-port path (see
        // DirectSetDecodeDepth's own comment) -- the other four are baked into the engine host's
        // CLI args at launch, same as Radio tab settings, so changing any of THEM needs a full
        // ApplyEngineMode() restart. If a restart is already happening (because one of those
        // four changed), it picks up a simultaneous depth change for free -- no need to also
        // send the live command in that case.
        private void SaveDecodeTab()
        {
            if (_decodeDepthCombo == null) return;

            var d = ctrl.Decode;
            int wasDecodeDepth = d.DecodeDepth;
            int wasFLow = d.DecodeFLowHz;
            int wasFHigh = d.DecodeFHighHz;
            bool wasApDecode = d.ApDecode;
            bool wasApCqOnly = d.ApCqOnly;
            bool wasSingleDecode = d.SingleDecode;

            d.DecodeDepth = _decodeDepthCombo.SelectedIndex + 1;

            string wasDecoders = d.DecoderSpec();
            d.Ft8Decoder = DecoderKeys[_decodeFt8DecoderCombo.SelectedIndex];
            d.Ft4Decoder = DecoderKeys[_decodeFt4DecoderCombo.SelectedIndex];
            d.JtdxPreset = JtdxPresetKeys[_decodeJtdxPresetCombo.SelectedIndex];
            d.JtdxCycles = (int)_decodeJtdxCyclesUpDown.Value;
            d.JtdxSensitivity = (int)_decodeJtdxSensitivityUpDown.Value;
            d.JtdxRxSensitivity = (int)_decodeJtdxRxSensitivityUpDown.Value;
            d.JtdxThreads = (int)_decodeJtdxThreadsUpDown.Value;
            d.JtdxCandThin = (int)_decodeJtdxCandThinUpDown.Value;
            d.JtdxWideDxSearch = _decodeJtdxWideDxCheckBox.Checked;
            d.JtdxSwl = _decodeJtdxSwlCheckBox.Checked;
            bool decodersChanged = wasDecoders != d.DecoderSpec();

            // Release-audit finding, 2026-08-20: F Low and F High used to each be independently
            // clamped to [200, 3900] but never cross-validated against each other -- an operator
            // could save FLow=3900, FHigh=200 (or any other inverted range) and have it flow
            // straight into the native engine's launch args via ApplyEngineMode() below.
            int newFLow = (int)_decodeFLowUpDown.Value;
            int newFHigh = (int)_decodeFHighUpDown.Value;
            if (newFLow >= newFHigh)
            {
                MessageBox.Show(
                    $"Decode F Low ({newFLow} Hz) must be less than F High ({newFHigh} Hz). Keeping the previous values, F Low {wasFLow} Hz and F High {wasFHigh} Hz.",
                    "Invalid Decode Frequency Range", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _decodeFLowUpDown.Value = wasFLow;
                _decodeFHighUpDown.Value = wasFHigh;
            }
            else
            {
                d.DecodeFLowHz = newFLow;
                d.DecodeFHighHz = newFHigh;
            }
            d.ApDecode = _decodeApDecodeCheckBox.Checked;
            d.ApCqOnly = _decodeApCqOnlyCheckBox.Checked;
            d.SingleDecode = _decodeSingleDecodeCheckBox.Checked;

            bool restartNeededChanged =
                wasFLow != d.DecodeFLowHz || wasFHigh != d.DecodeFHighHz ||
                wasApDecode != d.ApDecode || wasApCqOnly != d.ApCqOnly ||
                wasSingleDecode != d.SingleDecode;
            bool depthChanged = wasDecodeDepth != d.DecodeDepth;

            if (restartNeededChanged)
                ctrl.ApplyEngineMode();
            else
            {
                if (depthChanged)
                    ctrl.wsjtxClient?.DirectSetDecodeDepth(d.DecodeDepth);
                if (decodersChanged)
                    ctrl.wsjtxClient?.DirectSetDecoders(d.DecoderSpec());
            }
        }

        // ===== SOUNDS TAB =====

        private void BuildSoundsTab()
        {
            soundsPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);

            // Global sounds enabled checkbox
            int tabIdx = 0;
            _soundsEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Sounds enabled",
                Checked        = ctrl.soundsEnabled,
                Location       = new System.Drawing.Point(8, 6),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                TabStop        = true,
                AccessibleName = "All Jimmy sounds enabled",
                Font           = font,
            };
            soundsPanel.Controls.Add(_soundsEnabledCb);

            // Instruction label
            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly       = true,
                Multiline      = true,
                BorderStyle    = System.Windows.Forms.BorderStyle.None,
                BackColor      = soundsPanel.BackColor,
                ForeColor      = System.Drawing.SystemColors.ControlText,
                Location       = new System.Drawing.Point(8, 28),
                Size           = new System.Drawing.Size(648, 32),
                Text           = "Check an event to enable its sound. Select an event, then Assign a WAV file or Test the one it already has.",
                TabStop        = false,
                Font           = font,
            };
            soundsPanel.Controls.Add(instrBox);

            var eventDefs = new[]
            {
                new { Key = "CallAdded",      Label = "Call added",                       Enabled = ctrl.soundEnabled_CallAdded,      File = ctrl.soundFile_CallAdded      },
                new { Key = "CallingMe",      Label = "Calling me",                       Enabled = ctrl.soundEnabled_CallingMe,      File = ctrl.soundFile_CallingMe      },
                new { Key = "Logged",         Label = "Logged",                           Enabled = ctrl.soundEnabled_Logged,         File = ctrl.soundFile_Logged         },
                new { Key = "TxEnabled",      Label = "TX enabled",                       Enabled = ctrl.soundEnabled_TxEnabled,      File = ctrl.soundFile_TxEnabled       },
                new { Key = "Disconnected",   Label = "Engine disconnected",              Enabled = ctrl.soundEnabled_Disconnected,   File = ctrl.soundFile_Disconnected    },
                new { Key = "NewDxcc",        Label = "New DXCC",                         Enabled = ctrl.soundEnabled_NewDxcc,        File = ctrl.soundFile_NewDxcc         },
                new { Key = "NewDxccOnBand",  Label = "New DXCC on band",                 Enabled = ctrl.soundEnabled_NewDxccOnBand,  File = ctrl.soundFile_NewDxccOnBand   },
                new { Key = "NewGrid",        Label = "New grid",                         Enabled = ctrl.soundEnabled_NewGrid,        File = ctrl.soundFile_NewGrid         },
                new { Key = "NewGridOnBand",  Label = "New grid on band",                 Enabled = ctrl.soundEnabled_NewGridOnBand,  File = ctrl.soundFile_NewGridOnBand   },
                new { Key = "AlwaysWanted",   Label = "Always Wanted",                    Enabled = ctrl.soundEnabled_AlwaysWanted,   File = ctrl.soundFile_AlwaysWanted    },
                new { Key = "DirectedCq",     Label = "Directed CQ",                      Enabled = ctrl.soundEnabled_DirectedCq,     File = ctrl.soundFile_DirectedCq      },
                new { Key = "Pota",           Label = "POTA",                             Enabled = ctrl.soundEnabled_Pota,           File = ctrl.soundFile_Pota            },
                new { Key = "Sota",           Label = "SOTA",                             Enabled = ctrl.soundEnabled_Sota,           File = ctrl.soundFile_Sota            },
                new { Key = "WantedAnywhere", Label = "Wanted call heard anywhere",       Enabled = ctrl.soundEnabled_WantedAnywhere, File = ctrl.soundFile_WantedAnywhere  },
                new { Key = "OppositePeriod", Label = "Interesting call opposite period", Enabled = ctrl.soundEnabled_OppositePeriod, File = ctrl.soundFile_OppositePeriod  },
                new { Key = "AwardNeeded",    Label = "Award needed (tracked award)",    Enabled = ctrl.soundEnabled_AwardNeeded,    File = ctrl.soundFile_AwardNeeded     },
                new { Key = "SmartDropped",   Label = "Smart Mode station dropped",       Enabled = ctrl.soundEnabled_SmartDropped,   File = ctrl.soundFile_SmartDropped    },
                new { Key = "SmartListEmpty", Label = "Smart Mode list empty",            Enabled = ctrl.soundEnabled_SmartListEmpty, File = ctrl.soundFile_SmartListEmpty  },
                new { Key = "SmartListFull",  Label = "Smart Mode list full",             Enabled = ctrl.soundEnabled_SmartListFull,  File = ctrl.soundFile_SmartListFull   },
            };

            _soundsListBox = new System.Windows.Forms.CheckedListBox
            {
                Location        = new System.Drawing.Point(8, 66),
                Size            = new System.Drawing.Size(300, 280),
                TabIndex        = tabIdx++,
                CheckOnClick    = true,
                IntegralHeight  = false,
                AccessibleName  = "Sound events",
                Font            = font,
            };
            foreach (var ev in eventDefs)
                _soundsListBox.Items.Add(new SoundListItem { Key = ev.Key, Label = ev.Label, FilePath = ev.File ?? "" }, ev.Enabled);
            // JS8's sounds, Nexus's (2026-12-24). A JS8 message to me plays Calling me above.
            foreach (var js in Js8.Sounds)
                _soundsListBox.Items.Add(new SoundListItem { Key = js.Key, Label = "JS8: " + js.Name, FilePath = ctrl.SettingsIni?.Read(js.Key) ?? "" },
                    ChatModes.Flag(k => ctrl.SettingsIni?.Read(k), js.Key + "On", false));
            soundsPanel.Controls.Add(_soundsListBox);

            var fileLabel = new System.Windows.Forms.Label
            {
                Text     = "WAV file:",
                AutoSize = true,
                Location = new System.Drawing.Point(320, 66),
                Font     = font,
                TabStop  = false,
            };
            soundsPanel.Controls.Add(fileLabel);

            _soundFilePathTb = new System.Windows.Forms.TextBox
            {
                ReadOnly       = true,
                Location       = new System.Drawing.Point(320, 84),
                Size           = new System.Drawing.Size(328, 20),
                // Accessibility: tab-reachable (not TabStop=false) so JAWS/NVDA can actually read
                // the selected event's current file -- a read-only edit control is a standard,
                // fully accessible way to expose this, and it's otherwise undiscoverable by a
                // screen-reader user (Assign's OpenFileDialog doesn't pre-fill the current path,
                // and CheckedListBox selection only announces the event label, not its file).
                TabIndex       = tabIdx++,
                AccessibleName = "Selected sound event's WAV file, empty means no sound",
                Font           = font,
            };
            soundsPanel.Controls.Add(_soundFilePathTb);

            _soundAssignBtn = new System.Windows.Forms.Button
            {
                Text           = "Assign...",
                Location       = new System.Drawing.Point(320, 110),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                AccessibleName = "Assign a WAV file to the selected sound event",
                Font           = font,
            };
            _soundAssignBtn.Click += SoundAssignBtn_Click;
            soundsPanel.Controls.Add(_soundAssignBtn);

            _soundTestBtn = new System.Windows.Forms.Button
            {
                Text           = "Test",
                Location       = new System.Drawing.Point(418, 110),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                AccessibleName = "Test the selected sound event's WAV file",
                Font           = font,
            };
            _soundTestBtn.Click += (s, e) => TestSoundFile(SelectedSoundItem()?.FilePath);
            soundsPanel.Controls.Add(_soundTestBtn);

            // Alert regions (AlertRegions), beside the alert sounds they govern.
            _alertRegionsDraft = AlertRegions.Parse(ctrl.alertRegions);
            var regionsLabel = new System.Windows.Forms.Label
            {
                Text = "Alert regions:", AutoSize = true, Location = new System.Drawing.Point(320, 150), Font = font, TabStop = false,
            };
            soundsPanel.Controls.Add(regionsLabel);
            _alertRegionsSummary = new System.Windows.Forms.TextBox
            {
                ReadOnly = true, Location = new System.Drawing.Point(320, 168), Size = new System.Drawing.Size(328, 20),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Alert regions",
                Text = _alertRegionsDraft.Describe(CountryNameOf),
            };
            soundsPanel.Controls.Add(_alertRegionsSummary);
            var regionsBtn = new System.Windows.Forms.Button
            {
                Text = "Choose &regions...", Location = new System.Drawing.Point(320, 194), Size = new System.Drawing.Size(140, 24),
                TabIndex = tabIdx++, Font = font, AccessibleName = "Choose alert regions",
            };
            regionsBtn.Click += (s, e) =>
            {
                using (var dlg = new AlertRegionsDlg(_alertRegionsDraft, ctrl.wsjtxClient?.lookupManager?.ClubLog?.AllEntities, font))
                {
                    if (dlg.ShowDialog(this) != System.Windows.Forms.DialogResult.OK || dlg.Result == null) return;
                    _alertRegionsDraft = dlg.Result;
                    _alertRegionsSummary.Text = _alertRegionsDraft.Describe(CountryNameOf);
                }
            };
            soundsPanel.Controls.Add(regionsBtn);

            // Each kind of station sound at most once per receive period (2026-10-01).
            _soundNewOncePerPeriodCb = new System.Windows.Forms.CheckBox
            {
                Text = "One sound of each kind per receive period", AutoSize = true,
                Location = new System.Drawing.Point(320, 226), TabIndex = tabIdx++, Font = font,
                AccessibleName = "One sound of each kind per receive period",
                Checked = ctrl.soundNewOncePerPeriod,
            };
            soundsPanel.Controls.Add(_soundNewOncePerPeriodCb);

            _soundsListBox.SelectedIndexChanged += (s, e) => RefreshSelectedSoundFileDisplay();
            if (_soundsListBox.Items.Count > 0) _soundsListBox.SelectedIndex = 0;
            RefreshSelectedSoundFileDisplay();
        }

        private SoundListItem SelectedSoundItem() =>
            _soundsListBox?.SelectedItem as SoundListItem;

        private void RefreshSelectedSoundFileDisplay()
        {
            var item = SelectedSoundItem();
            _soundFilePathTb.Text = item?.FilePath ?? "";
            _soundTestBtn.Enabled = !string.IsNullOrEmpty(item?.FilePath);
        }

        private void SoundAssignBtn_Click(object sender, EventArgs e)
        {
            var item = SelectedSoundItem();
            if (item == null) return;
            using (var dlg = new System.Windows.Forms.OpenFileDialog())
            {
                dlg.Title = "Select sound file for: " + item.Label;
                dlg.Filter = "WAV files (*.wav)|*.wav|All files (*.*)|*.*";
                dlg.FilterIndex = 1;
                dlg.CheckFileExists = true;
                // Start in your own sounds folder once it has a sound in it, else the shipped
                // sounds; a current sound that is a file elsewhere opens its own folder.
                bool ownSounds = false;
                try
                {
                    ownSounds = System.IO.Directory.Exists(NotificationSounds.UserSoundsFolder)
                        && System.Linq.Enumerable.Any(System.IO.Directory.EnumerateFiles(NotificationSounds.UserSoundsFolder, "*.wav"));
                }
                catch { }
                if (ownSounds)
                    dlg.InitialDirectory = NotificationSounds.UserSoundsFolder;
                else if (System.IO.Directory.Exists(NotificationSounds.SoundsFolder))
                    dlg.InitialDirectory = NotificationSounds.SoundsFolder;
                if (!string.IsNullOrEmpty(item.FilePath))
                {
                    try
                    {
                        if (System.IO.File.Exists(item.FilePath))
                            dlg.InitialDirectory = System.IO.Path.GetDirectoryName(item.FilePath);
                    }
                    catch { }
                }
                if (dlg.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                {
                    item.FilePath = dlg.FileName;
                    RefreshSelectedSoundFileDisplay();
                }
            }
        }

        private void TestSoundFile(string filePath)
        {
            if (!string.IsNullOrEmpty(filePath))
                wsjtxClient.Sounds.TestPlaySound(filePath);
        }

        private AlertRegions _alertRegionsDraft = new AlertRegions();
        private System.Windows.Forms.CheckBox _soundNewOncePerPeriodCb;
        private System.Windows.Forms.TextBox _alertRegionsSummary;

        private string CountryNameOf(int adif) =>
            System.Linq.Enumerable.FirstOrDefault(ctrl.wsjtxClient?.lookupManager?.ClubLog?.AllEntities ?? new ClubLogEntity[0], e => e.Adif == adif)?.Name ?? ("DXCC " + adif);

        private void SaveSoundsTab()
        {
            ctrl.alertRegions = _alertRegionsDraft.Format();
            if (_soundNewOncePerPeriodCb != null) ctrl.soundNewOncePerPeriod = _soundNewOncePerPeriodCb.Checked;
            if (_soundsListBox == null) return;
            if (_soundsEnabledCb != null) ctrl.soundsEnabled = _soundsEnabledCb.Checked;
            // Fix, 2026-09-14: reads the CheckedListBox's own items/checked-state directly --
            // no live UI control is ever assigned here, so saving can never trigger a play-sound
            // side effect the way the old CallAdded/CallingMe/Logged checkboxes used to.
            for (int i = 0; i < _soundsListBox.Items.Count; i++)
            {
                if (!(_soundsListBox.Items[i] is SoundListItem item)) continue;
                bool enabled = _soundsListBox.GetItemChecked(i);
                string file = item.FilePath ?? "";
                switch (item.Key)
                {
                    case "CallAdded":
                        ctrl.soundEnabled_CallAdded = enabled;
                        ctrl.soundFile_CallAdded = file;
                        break;
                    case "CallingMe":
                        ctrl.soundEnabled_CallingMe = enabled;
                        ctrl.soundFile_CallingMe = file;
                        break;
                    case "Logged":
                        ctrl.soundEnabled_Logged = enabled;
                        ctrl.soundFile_Logged = file;
                        break;
                    case "TxEnabled":
                        ctrl.soundEnabled_TxEnabled = enabled;
                        ctrl.soundFile_TxEnabled = file;
                        break;
                    case "Disconnected":
                        ctrl.soundEnabled_Disconnected = enabled;
                        ctrl.soundFile_Disconnected = file;
                        break;
                    case "NewDxcc":
                        ctrl.soundEnabled_NewDxcc = enabled;
                        ctrl.soundFile_NewDxcc = file;
                        break;
                    case "NewDxccOnBand":
                        ctrl.soundEnabled_NewDxccOnBand = enabled;
                        ctrl.soundFile_NewDxccOnBand = file;
                        break;
                    case "NewGrid":
                        ctrl.soundEnabled_NewGrid = enabled;
                        ctrl.soundFile_NewGrid = file;
                        break;
                    case "NewGridOnBand":
                        ctrl.soundEnabled_NewGridOnBand = enabled;
                        ctrl.soundFile_NewGridOnBand = file;
                        break;
                    case "AlwaysWanted":
                        ctrl.soundEnabled_AlwaysWanted = enabled;
                        ctrl.soundFile_AlwaysWanted = file;
                        break;
                    case "DirectedCq":
                        ctrl.soundEnabled_DirectedCq = enabled;
                        ctrl.soundFile_DirectedCq = file;
                        break;
                    case "Pota":
                        ctrl.soundEnabled_Pota = enabled;
                        ctrl.soundFile_Pota = file;
                        break;
                    case "Sota":
                        ctrl.soundEnabled_Sota = enabled;
                        ctrl.soundFile_Sota = file;
                        break;
                    case "WantedAnywhere":
                        ctrl.soundEnabled_WantedAnywhere = enabled;
                        ctrl.soundFile_WantedAnywhere = file;
                        break;
                    case "OppositePeriod":
                        ctrl.soundEnabled_OppositePeriod = enabled;
                        ctrl.soundFile_OppositePeriod = file;
                        break;
                    case "AwardNeeded":
                        ctrl.soundEnabled_AwardNeeded = enabled;
                        ctrl.soundFile_AwardNeeded = file;
                        break;
                    case "SmartDropped":
                        ctrl.soundEnabled_SmartDropped = enabled;
                        ctrl.soundFile_SmartDropped = file;
                        break;
                    case "SmartListEmpty":
                        ctrl.soundEnabled_SmartListEmpty = enabled;
                        ctrl.soundFile_SmartListEmpty = file;
                        break;
                    case "SmartListFull":
                        ctrl.soundEnabled_SmartListFull = enabled;
                        ctrl.soundFile_SmartListFull = file;
                        break;
                    default:
                        // JS8's sounds (2026-12-24), kept in the profile like the chat settings.
                        if (item.Key.StartsWith("chatJs8Sound") && ctrl.SettingsIni != null)
                        {
                            ctrl.SettingsIni.Write(item.Key, file);
                            ctrl.SettingsIni.Write(item.Key + "On", enabled ? "1" : "0");
                        }
                        break;
                }
            }
        }

        // ===== REPARENTING =====

        private void ReparentControlsToDialog()
        {
            // Calling / CQ Mode section (what kind of CQ, and its directed-CQ text) moved to
            // the Call CQ dialog (main screen button) -- no longer reparented into Options.
            ReparentTo(ctrl.ignoreNonDxCheckBox,  rcvCallingGroupBox, new Point(10, 18));
            ReparentTo(ctrl.IgnoreNonDxHelpLabel, rcvCallingGroupBox, new Point(350, 21));

            // Replying section (DX/Local + band/message filter) → Receive / Auto Reply tab
            ReparentTo(ctrl.replyNormCqLabel,   rcvReplyingGroupBox, new Point(8, 22));
            ReparentTo(ctrl.replyDxCheckBox,    rcvReplyingGroupBox, new Point(185, 20));
            ReparentTo(ctrl.replyLocalCheckBox, rcvReplyingGroupBox, new Point(275, 20));   // was 240: cut "DX stations" short

            // 2.0.58: operator continent selector -- affects DX classification only when set
            // (a blank value keeps the existing conservative "not DX unless known" fallback).
            // Relocated to Options -> Station & Operator (2026-09-25 correction pass, see
            // BuildStationOperatorTab's own comment) -- built there now, not reparented here.
            ReparentTo(ctrl.bandComboBox,        rcvReplyingGroupBox, new Point(112, 43));
            ReparentTo(ctrl.forLabel,            rcvReplyingGroupBox, new Point(190, 46));
            ReparentTo(ctrl.ExcludeHelpLabel,    rcvReplyingGroupBox, new Point(215, 46));
            ReparentTo(ctrl.includeLabel,        rcvReplyingGroupBox, new Point(8, 70));
            ReparentTo(ctrl.cqOnlyRadioButton,   rcvReplyingGroupBox, new Point(100, 68));
            ReparentTo(ctrl.cqGridRadioButton,   rcvReplyingGroupBox, new Point(162, 68));
            ReparentTo(ctrl.anyMsgRadioButton,   rcvReplyingGroupBox, new Point(232, 68));
            ReparentTo(ctrl.IncludeHelpLabel,    rcvReplyingGroupBox, new Point(282, 70));

            // Directed CQ Alert → Receive / Auto Reply tab
            ReparentTo(ctrl.replyDirCqCheckBox,     rcvDirectedCqGroupBox, new Point(10, 18));
            ReparentTo(ctrl.alertTextBox,           rcvDirectedCqGroupBox, new Point(180, 16));
            ReparentTo(ctrl.AlertDirectedHelpLabel, rcvDirectedCqGroupBox, new Point(300, 19));

            // Reply Behavior → Receive / Auto Reply tab
            ReparentTo(ctrl.replyRR73CheckBox,  rcvReplyBehaviorGroupBox, new Point(10, 18));
            ReparentTo(ctrl.ReplyRR73HelpLabel, rcvReplyBehaviorGroupBox, new Point(200, 20));

            // Block List → Receive / Auto Reply tab
            ReparentTo(ctrl.exceptLabel,   rcvBlockListGroupBox, new Point(10, 20));
            ReparentTo(ctrl.exceptTextBox, rcvBlockListGroupBox, new Point(110, 17));
            ReparentTo(ctrl.blockHelpLabel, rcvBlockListGroupBox, new Point(275, 20));

            // Weak-signal floor → same group, to the right of the block list
            ReparentTo(ctrl.minSnrTextLabel,        rcvBlockListGroupBox, new Point(320, 20));
            ReparentTo(ctrl.minSnrNumUpDown,        rcvBlockListGroupBox, new Point(478, 17));
            ReparentTo(ctrl.minSnrLabel,            rcvBlockListGroupBox, new Point(530, 20));

            // Transmit group → Transmit tab
            // "Transmit frequency" 3-way mode replaces the old single "Use best Tx frequency"
            // checkbox (the checkbox itself stays on the Controller form as the hidden internal
            // "best-free analysis active" flag, kept in sync by ctrl.SetTxFreqMode). One
            // ComboBox keeps the same one-line footprint the checkbox had and reads cleanly
            // under a screen reader. WSJT-X/Nexus-familiar wording.
            BuildTxFreqModeCombo();
            ReparentTo(ctrl.AutoFreqHelpLabel,  rcvTransmitGroupBox, new Point(465, 18));
            ReparentTo(ctrl.skipGridCheckBox,   rcvTransmitGroupBox, new Point(10, 40));
            ReparentTo(ctrl.useRR73CheckBox,    rcvTransmitGroupBox, new Point(110, 40));
            ReparentTo(ctrl.logEarlyCheckBox,   rcvTransmitGroupBox, new Point(10, 62));
            ReparentTo(ctrl.LogEarlyHelpLabel,  rcvTransmitGroupBox, new Point(190, 64));
            ReparentTo(ctrl.optimizeCheckBox,   rcvTransmitGroupBox, new Point(10, 84));
            ReparentTo(ctrl.limitLabel,         rcvTransmitGroupBox, new Point(10, 108));
            ReparentTo(ctrl.timeoutNumUpDown,   rcvTransmitGroupBox, new Point(57, 105));
            ctrl.timeoutNumUpDown.TabStop = true;
            ReparentTo(ctrl.repeatLabel,        rcvTransmitGroupBox, new Point(95, 108));
            ReparentTo(ctrl.LimitTxHelpLabel,   rcvTransmitGroupBox, new Point(240, 108));
            ReparentTo(ctrl.periodLabel,        rcvTransmitGroupBox, new Point(10, 132));
            ReparentTo(ctrl.periodComboBox,     rcvTransmitGroupBox, new Point(67, 129));
            ReparentTo(ctrl.PeriodHelpLabel,    rcvTransmitGroupBox, new Point(127, 132));

            // General tab
            // Below the last row: at (10, 61) it sat on top of "Move focus to status after
            // selecting a call". It is still last in the tab order, as before. Moved to 321
            // (2026-11-12): 2.0.89's space weather and path model rows had taken 243 and 268.
            ReparentTo(ctrl.showUsStateCheckBox, generalPanel, new Point(10, 321));
        }

        private System.Windows.Forms.Label _txFreqModeLabel;
        private System.Windows.Forms.ComboBox _txFreqModeCombo;
        private System.Windows.Forms.Label _freqStepLabel;
        private System.Windows.Forms.NumericUpDown _freqStepUpDown;

        // "Transmit frequency:" chooser on the Transmit tab. OptionsDlg-owned (not a reparented
        // Controller control) -- created fresh each time Options opens, torn down on close.
        // Items are in TxFreqMode enum order so SelectedIndex maps straight to (TxFreqMode).
        private void BuildTxFreqModeCombo()
        {
            if (_txFreqModeCombo != null)
            {
                rcvTransmitGroupBox.Controls.Remove(_txFreqModeLabel);
                rcvTransmitGroupBox.Controls.Remove(_txFreqModeCombo);
                rcvTransmitGroupBox.Controls.Remove(_freqStepLabel);
                rcvTransmitGroupBox.Controls.Remove(_freqStepUpDown);
                _txFreqModeLabel.Dispose();
                _txFreqModeCombo.Dispose();
                _freqStepLabel.Dispose();
                _freqStepUpDown.Dispose();
            }

            _txFreqModeLabel = new System.Windows.Forms.Label
            {
                Text = "Transmit frequency:",
                Location = new Point(10, 19),
                AutoSize = true,
                Font = rcvTransmitGroupBox.Font,
            };
            _txFreqModeCombo = new System.Windows.Forms.ComboBox
            {
                Location = new Point(120, 15),
                Size = new Size(200, 21),
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Font = rcvTransmitGroupBox.Font,
                AccessibleName = "Transmit frequency",
            };
            _txFreqModeCombo.Items.AddRange(new object[]
            {
                "Best free frequency (automatic)",   // TxFreqMode.BestFree
                "Hold Tx frequency",                 // TxFreqMode.Hold
                "Transmit on station's frequency",   // TxFreqMode.OnStation
            });
            _txFreqModeCombo.SelectedIndex = (int)ctrl.txFreqMode;
            _txFreqModeCombo.SelectedIndexChanged += (s, e) =>
            {
                var mode = (WsjtxClient.TxFreqMode)_txFreqModeCombo.SelectedIndex;
                ctrl.SetTxFreqMode(mode);
            };

            // "Frequency step (Hz)" -- how far the Tx/Rx frequency nudge hotkeys move per press.
            _freqStepLabel = new System.Windows.Forms.Label
            {
                Text = "Step (Hz):",
                Location = new Point(330, 19),
                AutoSize = true,
                Font = rcvTransmitGroupBox.Font,
            };
            _freqStepUpDown = new System.Windows.Forms.NumericUpDown
            {
                Location = new Point(395, 15),
                Size = new Size(58, 21),
                Minimum = WsjtxClient.MinFreqStepHz,
                Maximum = WsjtxClient.MaxFreqStepHz,
                Increment = 5,
                Font = rcvTransmitGroupBox.Font,
                AccessibleName = "Frequency step in hertz",
                Value = Math.Max(WsjtxClient.MinFreqStepHz, Math.Min(WsjtxClient.MaxFreqStepHz, ctrl.freqStepHz)),
            };
            _freqStepUpDown.ValueChanged += (s, e) => ctrl.freqStepHz = (int)_freqStepUpDown.Value;

            rcvTransmitGroupBox.Controls.Add(_txFreqModeLabel);
            rcvTransmitGroupBox.Controls.Add(_txFreqModeCombo);
            rcvTransmitGroupBox.Controls.Add(_freqStepLabel);
            rcvTransmitGroupBox.Controls.Add(_freqStepUpDown);
        }

        private void ReparentTo(Control c, Control newParent, Point newLocation)
        {
            originalParents[c] = c.Parent;
            // Kept as pixels at 100 percent text, so it goes back to the right place even if the
            // text size was changed while this dialog was open. newLocation is given that way too.
            originalLocations[c] = AppLook.At100(c.Location);
            c.Parent?.Controls.Remove(c);
            newParent.Controls.Add(c);
            c.Location = AppLook.Px(newLocation);
            c.Visible = true;
            reparentedControls.Add(c);
        }

        private void ReparentControlsBack()
        {
            foreach (Control c in reparentedControls)
            {
                c.Parent?.Controls.Remove(c);
                if (originalParents.TryGetValue(c, out Control origParent) && origParent != null)
                {
                    origParent.Controls.Add(c);
                    if (originalLocations.TryGetValue(c, out Point origLoc))
                        c.Location = AppLook.Px(origLoc);
                    c.Visible = false;
                }
            }
            reparentedControls.Clear();
            originalParents.Clear();
            originalLocations.Clear();

            if (_txFreqModeCombo != null)
            {
                rcvTransmitGroupBox.Controls.Remove(_txFreqModeLabel);
                rcvTransmitGroupBox.Controls.Remove(_txFreqModeCombo);
                rcvTransmitGroupBox.Controls.Remove(_freqStepLabel);
                rcvTransmitGroupBox.Controls.Remove(_freqStepUpDown);
                _txFreqModeLabel.Dispose();
                _txFreqModeCombo.Dispose();
                _freqStepLabel.Dispose();
                _freqStepUpDown.Dispose();
                _txFreqModeLabel = null;
                _txFreqModeCombo = null;
                _freqStepLabel = null;
                _freqStepUpDown = null;
            }
        }

        // ===== BASIC TAB WIZARD LOGIC (ported from Guide.cs) =====

        private void UpdateAllButtons()
        {
            foreach (CheckBox b in disableList)
                b.Enabled = !dxccButtonEnabled;

            SetState(listenButton,  wsjtxClient.txMode == WsjtxClient.TxModes.LISTEN && ctrl.periodComboBox.SelectedIndex == (int)WsjtxClient.ListenModeTxPeriods.ANY, true);
            SetState(callCqButton,  wsjtxClient.txMode == WsjtxClient.TxModes.CALL_CQ, true);

            SetState(cqButton,    (cqButtonEnabled    = ctrl.callNonDirCqCheckBox.Checked && !ctrl.callDirCqCheckBox.Checked), true);
            SetState(cqDxButton,  (cqDxButtonEnabled  = ctrl.callCqDxCheckBox.Checked    && !ctrl.callDirCqCheckBox.Checked), true);

            SetState(dxButton,    (dxButtonEnabled    = ctrl.replyDxCheckBox.Checked), true);
            SetState(nonDxButton, (nonDxButtonEnabled = ctrl.replyLocalCheckBox.Checked), true);

            SetState(potaButton, (activatorEnabled =
                wsjtxClient.txMode == WsjtxClient.TxModes.CALL_CQ &&
                ctrl.directedTextBox.Text == "POTA" &&
                ctrl.callDirCqCheckBox.Checked &&
                !ctrl.callCqDxCheckBox.Checked &&
                !ctrl.callNonDirCqCheckBox.Checked), true);

            SetState(hunterButton, (hunterEnabled =
                wsjtxClient.txMode == WsjtxClient.TxModes.LISTEN &&
                ctrl.alertTextBox.Text.Contains("POTA") &&
                ctrl.replyDirCqCheckBox.Checked), true);

            SetState(allButton,    (wsjtxClient.Ranker.rankOrderList.Count > 0 && wsjtxClient.Ranker.rankOrderList[0] == WsjtxClient.RankMethods.CALL_ORDER), true);
            SetState(recentButton, (wsjtxClient.Ranker.rankOrderList.Count > 0 && wsjtxClient.Ranker.rankOrderList[0] == WsjtxClient.RankMethods.MOST_RECENT), true);

            if (callCqButton.Checked)
                label9.Text = "You're now ready to start. Press OK to close this Options dialog, then enable CQ mode using Ctrl, E.";
            else
                label9.Text = "You're now ready to start. Press OK to close this Options dialog, and Listen mode is enabled.";
        }

        private void callCqButton_Click(object sender, EventArgs e)
        {
            ctrl.GuideCqMode();
            UpdateAllButtons();
        }

        private void listenButton_Click(object sender, EventArgs e)
        {
            ctrl.GuideListenMode();
            if (wsjtxClient.txMode == WsjtxClient.TxModes.LISTEN)
                ctrl.periodComboBox.SelectedIndex = (int)WsjtxClient.ListenModeTxPeriods.ANY;
            UpdateAllButtons();
        }

        private void cqButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            if (cqButtonEnabled)
                ctrl.callNonDirCqCheckBox.Checked = false;
            else
            {
                ctrl.callNonDirCqCheckBox.Checked = true;
                ctrl.callDirCqCheckBox.Checked = false;
            }
            UpdateAllButtons();
        }

        private void cqDxButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            if (cqDxButtonEnabled)
                ctrl.callCqDxCheckBox.Checked = false;
            else
            {
                ctrl.callCqDxCheckBox.Checked = true;
                ctrl.callDirCqCheckBox.Checked = false;
                ctrl.periodComboBox.SelectedIndex = (int)WsjtxClient.ListenModeTxPeriods.ANY;
            }
            UpdateAllButtons();
        }

        private void dxButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            ctrl.ToggleDx();
            UpdateAllButtons();
        }

        private void nonDxButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            ctrl.ToggleLocal();
            UpdateAllButtons();
        }

        private void potaButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            if (!activatorEnabled && hunterEnabled) ctrl.ToggleHunter();
            ctrl.ToggleActivator();
            ctrl.cqModeButton_Click(null, null);
            UpdateAllButtons();
        }

        private void hunterButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            if (!hunterEnabled && activatorEnabled) ctrl.ToggleActivator();
            ctrl.ToggleHunter();
            ctrl.listenModeButton_Click(null, null);
            ctrl.periodComboBox.SelectedIndex = (int)WsjtxClient.ListenModeTxPeriods.ANY;
            UpdateAllButtons();
        }

        private void allButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            if (!(wsjtxClient.Ranker.rankOrderList.Count > 0 && wsjtxClient.Ranker.rankOrderList[0] == WsjtxClient.RankMethods.CALL_ORDER) || ctrl.timeoutNumUpDown.Value != 3)
                wsjtxClient.ApplySortOrder(new List<WsjtxClient.RankMethods> { WsjtxClient.RankMethods.CALL_ORDER }, null);
            UpdateAllButtons();
        }

        private void recentButton_Click(object sender, EventArgs e)
        {
            UpdateAllButtons();
            if (!(wsjtxClient.Ranker.rankOrderList.Count > 0 && wsjtxClient.Ranker.rankOrderList[0] == WsjtxClient.RankMethods.MOST_RECENT) || ctrl.timeoutNumUpDown.Value != 1)
                wsjtxClient.ApplySortOrder(new List<WsjtxClient.RankMethods> { WsjtxClient.RankMethods.MOST_RECENT }, null);
            UpdateAllButtons();
        }

        private void SetState(CheckBox button, bool selected, bool enabled)
        {
            // Setup's Operating step shows these as plain checkboxes: checked or not, no colours.
            if (_plainOperatingChecks) { button.Checked = selected; return; }
            if (selected) HighLight(button, enabled);
            else Normal(button, enabled);
        }

        private void HighLight(CheckBox button, bool enabled)
        {
            button.ForeColor = highlightFore;
            button.BackColor = enabled ? highlightBack : highlightBackDisabled;
            button.Checked = true;
        }

        private void Normal(CheckBox button, bool enabled)
        {
            button.ForeColor = normalFore;
            button.BackColor = normalBack;
            button.Checked = false;
        }

        // ===== TEXTBOX FOCUS HANDLERS (suppress cursor on read-only labels) =====

        private void subtitleLabel_Enter(object sender, EventArgs e)
        { subtitleLabel.SelectionStart = 0; subtitleLabel.SelectionLength = 0; }

        private void modeLabel_Enter(object sender, EventArgs e)
        { modeLabel.SelectionStart = 0; modeLabel.SelectionLength = 0; }

        private void label12_Enter(object sender, EventArgs e)
        { label12.SelectionStart = 0; label12.SelectionLength = 0; }

        private void label2_Enter(object sender, EventArgs e)
        { label2.SelectionStart = 0; label2.SelectionLength = 0; }

        private void label4_Enter(object sender, EventArgs e)
        { label4.SelectionStart = 0; label4.SelectionLength = 0; }

        private void label5_Enter(object sender, EventArgs e)
        { label5.SelectionStart = 0; label5.SelectionLength = 0; }

        private void label9_Enter(object sender, EventArgs e)
        { label9.SelectionStart = 0; label9.SelectionLength = 0; }

        // ===== HOTKEYS TAB =====

        private bool IsCaptureFieldFocused()
            => _sharedCaptureBox != null && _sharedCaptureBox.Focused;

        private void BuildHotkeysTab()
        {
            hotkeysPanel.Controls.Clear();
            _listActionMap = new List<HotkeyAction?>();
            _pendingKeys   = new Dictionary<HotkeyAction, Keys>();

            // Initialise pending keys from the live config
            foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
                _pendingKeys[action] = ctrl.hotkeyConfig[action];

            // Instruction text (no tab stop)
            var instrBox = new TextBox
            {
                ReadOnly       = true,
                Multiline      = true,
                BorderStyle    = BorderStyle.None,
                BackColor      = hotkeysPanel.BackColor,
                ForeColor      = SystemColors.ControlText,
                Location       = new Point(8, 8),
                Size           = new Size(640, 34),
                Text           = "Choose an action, then tab to the shortcut field and press the new shortcut.",
                TabStop        = false,
            };
            hotkeysPanel.Controls.Add(instrBox);

            // Actions list box — Tab stop 0
            _actionListBox = new ListBox
            {
                Location       = new Point(8, 50),
                Size           = new Size(330, 262),
                TabIndex       = 0,
                AccessibleName = "Hotkey actions",
                Name           = "hkActionListBox",
            };
            BuildActionList();
            _actionListBox.SelectedIndexChanged += ActionListBox_SelectedIndexChanged;
            _actionListBox.KeyPress += ActionListBox_KeyPress;
            hotkeysPanel.Controls.Add(_actionListBox);

            // "Current shortcut:" static label (no tab stop)
            hotkeysPanel.Controls.Add(new Label
            {
                Text     = "Current shortcut:",
                Location = new Point(356, 50),
                Size     = new Size(140, 18),
                TabStop  = false,
            });

            // Shared capture box — Tab stop 1
            _sharedCaptureBox = new HotkeyCaptureBox
            {
                Location       = new Point(356, 70),
                Size           = new Size(240, 22),
                TabIndex       = 1,
                AccessibleName = "Shortcut key",
                Name           = "hkSharedCaptureBox",
            };
            _sharedCaptureBox.KeyCaptured += (s, ev) =>
                OnKeyCaptured(GetSelectedAction(), (HotkeyCaptureBox)s, ev.Keys);
            hotkeysPanel.Controls.Add(_sharedCaptureBox);

            // Reset All to Defaults button — Tab stop 2
            var resetBtn = new Button
            {
                Text     = "Reset All to Defaults",
                Location = new Point(356, 104),
                Size     = new Size(160, 27),
                TabIndex = 2,
                Name     = "hkResetButton",
            };
            resetBtn.Click += ResetHotkeys_Click;
            hotkeysPanel.Controls.Add(resetBtn);

            // Every list item is now a real, selectable action -- no header row to skip.
            _actionListBox.SelectedIndex = 0;
        }

        // The Options > Hotkeys action list, in display order. Curated: a HotkeyAction that is
        // reached only through its own button/menu need not appear here. internal static so a
        // JimmyTests regression check can confirm a newly added, operator-assignable action was
        // not forgotten from this list (as HotkeyAction.OpenRxTxFreqControls was on first add).
        internal static readonly HotkeyAction[] HotkeysTabGeneralActions =
        {
            HotkeyAction.Options,
            HotkeyAction.Help,
            HotkeyAction.UpdateCheck,
            HotkeyAction.CallCqMode,
            HotkeyAction.CallCqOptions,
            HotkeyAction.ListenMode,
            HotkeyAction.EnableTx,
            HotkeyAction.TransmitOn,
            HotkeyAction.HaltTx,
            HotkeyAction.NextCall,
            HotkeyAction.ManualCall,
            HotkeyAction.DeleteAllCalls,
            HotkeyAction.TxPeriod,
            HotkeyAction.TuneMode,
            HotkeyAction.AntennaTuner,
            HotkeyAction.AudioUp,
            HotkeyAction.AudioDown,
            HotkeyAction.PowerSwr,
            HotkeyAction.BandUp,
            HotkeyAction.BandDown,
            HotkeyAction.ToggleMode,
            HotkeyAction.ToggleHound,
            HotkeyAction.ProtocolMenu,
            HotkeyAction.AnnounceFreq,
            HotkeyAction.TxFreqUp,
            HotkeyAction.TxFreqDown,
            HotkeyAction.RxFreqUp,
            HotkeyAction.RxFreqDown,
            HotkeyAction.TxFromRx,
            HotkeyAction.RxFromTx,
            HotkeyAction.SetTxFreq,
            HotkeyAction.OpenRxTxFreqControls,
            HotkeyAction.PSKReporter,
            HotkeyAction.Prompts,
            HotkeyAction.UploadLotw,
            HotkeyAction.SortOrder,
            HotkeyAction.RowOrder,
            HotkeyAction.AnalyzeSlot,
            HotkeyAction.ClockStatus,
            HotkeyAction.SmartStartStatus,
            HotkeyAction.OpenSmartModeWindow,
            HotkeyAction.StationWatchStatus,
            HotkeyAction.LookupStation,
            HotkeyAction.PathToStation,
            HotkeyAction.BestTimes,
            HotkeyAction.OpenLogbook,
            HotkeyAction.AddManualQso,
            HotkeyAction.OpenOtaSpots,
            HotkeyAction.WhoHearsMeStartFresh,
            HotkeyAction.ResetWindowSize,
        };

        internal static readonly HotkeyAction[] HotkeysTabNavActions =
        {
            HotkeyAction.NavStatus,
            HotkeyAction.NavCallList,
            HotkeyAction.NavPendingCount,
            HotkeyAction.NavLoggedList,
            HotkeyAction.NavLoggedCount,
            HotkeyAction.NavAdvTx1,
            HotkeyAction.NavAdvTx2,
            HotkeyAction.NavAdvRaw,
            HotkeyAction.NavSpotWatch,
        };

        // The chat and WSPR windows' own keys (2026-12-24), each window its own group.
        internal static readonly HotkeyAction[] HotkeysTabChatActions =
        {
            HotkeyAction.ChatFocusBand, HotkeyAction.ChatFocusGoTo, HotkeyAction.ChatFocusTone,
            HotkeyAction.ChatFocusReading, HotkeyAction.ChatFocusSpeak, HotkeyAction.ChatFocusSpeed,
            HotkeyAction.ChatList1, HotkeyAction.ChatList2, HotkeyAction.ChatList3,
            HotkeyAction.ChatList4, HotkeyAction.ChatList5, HotkeyAction.ChatList6,
            HotkeyAction.ChatFocusMessage, HotkeyAction.ChatSend,
            HotkeyAction.ChatStopSend, HotkeyAction.ChatClear, HotkeyAction.ChatClose, HotkeyAction.ChatCallCq,
            HotkeyAction.ChatHeartbeat, HotkeyAction.ChatInbox, HotkeyAction.ChatSavedMessages,
            HotkeyAction.ChatReplyYes, HotkeyAction.ChatReplyNo,
            HotkeyAction.ChatFocusMacroSet,
            HotkeyAction.ChatMacro1, HotkeyAction.ChatMacro2, HotkeyAction.ChatMacro3, HotkeyAction.ChatMacro4, HotkeyAction.ChatMacro5, HotkeyAction.ChatMacro6, HotkeyAction.ChatMacro7, HotkeyAction.ChatMacro8,
        };

        internal static readonly HotkeyAction[] HotkeysTabWsprActions =
        {
            HotkeyAction.WsprFocusBand, HotkeyAction.WsprFocusFrequency, HotkeyAction.WsprFocusBeacon, HotkeyAction.WsprFocusHeard,
            HotkeyAction.WsprFocusHeardMe, HotkeyAction.WsprCheckNow, HotkeyAction.WsprClose,
        };

        private void BuildActionList()
        {
            var generalActions = HotkeysTabGeneralActions;
            var navActions = HotkeysTabNavActions;

            // Group header folded into the first real item's own text (e.g. "General
            // Commands: Options") instead of a separate list row -- a standalone header
            // row occupied a real ListBox item slot, which pushed every action's
            // 1-based JAWS/NVDA "N of 52" position one higher than its actual rank
            // among selectable actions (reported live, 2026-08-09: "Options" read as
            // "2 of 52" instead of "1 of ..."). Folding it in gives screen-reader users
            // the same grouping context, spoken as part of the item itself, with an
            // accurate position count -- and removes the need to skip a
            // never-selectable header row during arrow navigation.
            for (int i = 0; i < generalActions.Length; i++)
            {
                var a = generalActions[i];
                string text = i == 0
                    ? "General Commands: " + HotkeyConfig.DisplayNames[a]
                    : "  " + HotkeyConfig.DisplayNames[a];
                _actionListBox.Items.Add(text);
                _listActionMap.Add(a);
            }

            for (int i = 0; i < navActions.Length; i++)
            {
                var a = navActions[i];
                string text = i == 0
                    ? "Accessibility Navigation: " + HotkeyConfig.DisplayNames[a]
                    : "  " + HotkeyConfig.DisplayNames[a];
                _actionListBox.Items.Add(text);
                _listActionMap.Add(a);
            }

            AddActionGroup("Chat Window: ", HotkeysTabChatActions);
            AddActionGroup("WSPR Window: ", HotkeysTabWsprActions);
        }

        private void AddActionGroup(string header, HotkeyAction[] actions)
        {
            for (int i = 0; i < actions.Length; i++)
            {
                var a = actions[i];
                _actionListBox.Items.Add((i == 0 ? header : "  ") + HotkeyConfig.ListName(a));
                _listActionMap.Add(a);
            }
        }

        private void ActionListBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            int idx = _actionListBox?.SelectedIndex ?? -1;
            if (idx < 0 || idx >= _listActionMap.Count) return;

            // Group header selected — skip to the next real action in the direction
            // the selection came from, so Up-arrow at the top of a group moves up
            // into the previous group instead of bouncing back to where it started.
            if (_listActionMap[idx] == null)
            {
                bool movingUp = idx < _lastRealActionIndex;
                if (movingUp)
                {
                    for (int prev = idx - 1; prev >= 0; prev--)
                    {
                        if (_listActionMap[prev] != null)
                        {
                            _actionListBox.SelectedIndex = prev;
                            return;
                        }
                    }
                }

                for (int next = idx + 1; next < _listActionMap.Count; next++)
                {
                    if (_listActionMap[next] != null)
                    {
                        _actionListBox.SelectedIndex = next;
                        return;
                    }
                }
                return;
            }

            _lastRealActionIndex = idx;
            HotkeyAction action  = _listActionMap[idx].Value;
            string       name    = HotkeyConfig.DisplayNames[action];

            if (_sharedCaptureBox != null)
            {
                _sharedCaptureBox.AccessibleName = name + " shortcut key";
                _sharedCaptureBox.SetValue(_pendingKeys[action]);
            }
        }

        // Windows' native listbox jump-to-letter matches on the item's literal first
        // character, which is always a space here (used for visual indent) — so it
        // never matches. Do the prefix match ourselves against the display name instead.
        private void ActionListBox_KeyPress(object sender, KeyPressEventArgs e)
        {
            char ch = char.ToUpperInvariant(e.KeyChar);
            if (!char.IsLetterOrDigit(ch)) return;
            e.Handled = true;

            int count = _listActionMap.Count;
            if (count == 0) return;
            int start = _actionListBox.SelectedIndex;

            for (int step = 1; step <= count; step++)
            {
                int idx = (start + step) % count;
                var action = _listActionMap[idx];
                if (action == null) continue;
                string name = HotkeyConfig.ListName(action.Value);
                if (name.Length > 0 && char.ToUpperInvariant(name[0]) == ch)
                {
                    _actionListBox.SelectedIndex = idx;
                    return;
                }
            }
        }

        private HotkeyAction? GetSelectedAction()
        {
            int idx = _actionListBox?.SelectedIndex ?? -1;
            if (idx < 0 || idx >= _listActionMap.Count) return null;
            return _listActionMap[idx];
        }

        private void OnKeyCaptured(HotkeyAction? action, HotkeyCaptureBox box, Keys keys)
        {
            if (action == null) return;

            string keyStr = HotkeyConfig.FormatKeys(keys);

            if (HotkeyConfig.IsReserved(keys))
            {
                MessageBox.Show(
                    $"{keyStr} is a reserved system shortcut and cannot be assigned.",
                    ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!HotkeyConfig.IsValid(keys))
            {
                MessageBox.Show(
                    $"{keyStr} is not a valid shortcut.\r\n\r\n" +
                    "Use a combination with Alt or Ctrl, or a function key (F1-F24).\r\n" +
                    "Bare letters, numbers, and navigation keys are not allowed.",
                    ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Check for conflicts among all pending assignments
            foreach (var kv in _pendingKeys)
            {
                if (kv.Key == action.Value) continue;
                // Keys of different windows may be the same (a chat window key and an FT-only one).
                if (kv.Value == keys && HotkeyConfig.CanClash(kv.Key, action.Value))
                {
                    string conflictName = HotkeyConfig.DisplayNames[kv.Key];
                    MessageBox.Show(
                        $"{keyStr} is already assigned to {conflictName}.",
                        ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            // A chat or WSPR band key on Chat Frequencies or the WSPR page, in a window this key works in.
            foreach (var w in new[] { HotkeyWindow.Chat, HotkeyWindow.Wspr })
                if (HotkeyConfig.WorksIn(action.Value, w) && ProtocolBandKeyUsing(keys, w) is string used)
                {
                    MessageBox.Show($"{keyStr} is already {used}.", ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

            _pendingKeys[action.Value] = keys;
            box.SetValue(keys);
        }

        private bool ValidateHotkeys()
        {
            if (_pendingKeys == null) return true;

            var seen = new List<KeyValuePair<HotkeyAction, Keys>>();
            foreach (var kv in _pendingKeys)
            {
                Keys k = kv.Value;
                if (k == Keys.None)
                {
                    if (HotkeyConfig.OptionalActions.Contains(kv.Key)) continue;
                    string name = HotkeyConfig.DisplayNames[kv.Key];
                    MessageBox.Show(
                        $"Shortcut for '{name}' is not set.",
                        ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _categoryListBox.SelectedIndex = HotkeysCategoryIndex;
                    return false;
                }
                if (seen.Exists(o => o.Value == k && HotkeyConfig.CanClash(o.Key, kv.Key)))
                {
                    MessageBox.Show(
                        "Duplicate shortcut detected. Please correct the Hotkeys settings.",
                        ctrl.friendlyName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _categoryListBox.SelectedIndex = HotkeysCategoryIndex;
                    return false;
                }
                seen.Add(kv);
            }
            return true;
        }

        private void SaveHotkeysTab()
        {
            if (_pendingKeys == null || ctrl.hotkeyConfig == null) return;
            foreach (var kv in _pendingKeys)
                ctrl.hotkeyConfig.Apply(kv.Key, kv.Value);
            ctrl.SaveHotkeyConfig();
        }

        private void ResetHotkeys_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show(
                "Reset all shortcuts to their default values?",
                ctrl.friendlyName,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
            {
                if (HotkeyConfig.Defaults.TryGetValue(action, out Keys def))
                    _pendingKeys[action] = def;
            }

            // Refresh the capture box for the currently selected action
            ActionListBox_SelectedIndexChanged(null, null);
        }

        // ===== LOOKUP / DATA TAB =====

        // Two tabs share one "pick a service from a list, its settings show in a detail
        // panel beside it" mechanism -- see WireServiceList. Logbook Sync (this method)
        // covers the three services' own-account credentials and QSO upload/download;
        // Lookup Data (below) covers reference/enrichment data most of which needs no
        // personal account at all. Split decided with the user 2026-07-13: by *purpose*
        // (my logbook vs. helping Jimmy operate), not by brand -- QRZ legitimately has
        // an entry in both, since it genuinely does both jobs.
        private void BuildLogbookSyncTab()
        {
            // 2026-10-17: builds the logbook services' boxes only; BuildServicesTab places them on
            // the one "Logbooks and Lookups" page, grouped by company.
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            const int cw = ServiceDetailContentWidth;

            string uploadLotwKeyText = ctrl.hotkeyConfig != null
                ? HotkeyConfig.FormatKeys(ctrl.hotkeyConfig[HotkeyAction.UploadLotw])
                : "";
            if (string.IsNullOrEmpty(uploadLotwKeyText)) uploadLotwKeyText = "(unassigned hotkey)";

            int tabIdx;
            int y;

            // ── QRZ Logbook Download / Upload ────────────────────────────────────
            tabIdx = 1;
            var qrzLogbookBox = MakeServiceGroupBox("QRZ Logbook Download / Upload", font);

            qrzLogbookBox.Controls.Add(MakeLabel("API key:", 10, 23, font));
            _qrzLogbookApiKeyTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.qrzLogbookApiKey ?? "",
                Location       = new System.Drawing.Point(68, 20),
                Size           = new System.Drawing.Size(300, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "QRZ Logbook API key",
            };
            qrzLogbookBox.Controls.Add(_qrzLogbookApiKeyTb);
            PasswordReveal.Attach(_qrzLogbookApiKeyTb);

            var qrzDescLbl = MakeWrapLabel(
                "Downloads QSOs you've already logged to your QRZ online logbook (Logbook > Sync tab). " +
                "From qrz.com → Logbook → Settings → API Access. Requires a paid QRZ XML Data subscription " +
                "-- this key only reaches your own logbook, but also unlocks full Callsign Lookup data " +
                "(QRZ, Callsign lookup).",
                10, 48, cw, font);
            qrzLogbookBox.Controls.Add(qrzDescLbl);
            y = qrzDescLbl.Bottom + 8;

            _qrzUploadEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable QRZ Logbook upload (uses the same API key above)",
                Checked        = ctrl.qrzUploadEnabled,
                Location       = new System.Drawing.Point(10, y),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable QRZ Logbook upload",
            };
            qrzLogbookBox.Controls.Add(_qrzUploadEnabledCb);
            y += 22;

            _qrzUploadRealtimeCb = MakeWrapCheckBox(
                $"Upload automatically as each QSO completes (otherwise, use {uploadLotwKeyText})",
                ctrl.qrzUploadRealtime, 28, y, cw - 28, tabIdx++,
                "Upload to QRZ automatically in real time", font);
            qrzLogbookBox.Controls.Add(_qrzUploadRealtimeCb);
            y = _qrzUploadRealtimeCb.Bottom + 6;

            // Automatic download: opt-in (default off), reuses the exact same fetch/import
            // path the Logbook window's manual "Download from QRZ" button already uses --
            // see LogbookAutoSync.cs. Minimum=1 day is a hard floor (can't be set lower),
            // so this can never be configured into hammering QRZ's API.
            _qrzLogbookAutoSyncCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Automatically download and sync every",
                Checked        = ctrl.qrzLogbookAutoSyncEnabled,
                Location       = new System.Drawing.Point(10, y),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Automatically download and sync the QRZ Logbook",
            };
            qrzLogbookBox.Controls.Add(_qrzLogbookAutoSyncCb);

            _qrzLogbookRefreshDaysNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 1,
                Maximum        = 365,
                Value          = Math.Max(1, Math.Min(365, ctrl.qrzLogbookRefreshDays)),
                Location       = new System.Drawing.Point(234, y - 2),   // was 216, under the end of the check box text
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "QRZ Logbook automatic sync interval in days",
            };
            qrzLogbookBox.Controls.Add(_qrzLogbookRefreshDaysNum);
            qrzLogbookBox.Controls.Add(MakeLabel("days", 288, y, font));

            // ── LoTW Logbook Download ────────────────────────────────────────────
            tabIdx = 1;
            var lotwLogbookBox = MakeServiceGroupBox("LoTW Logbook Download", font);

            lotwLogbookBox.Controls.Add(MakeLabel("Username:", 10, 23, font));
            _lotwLogbookUserTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.lotwLogbookUser ?? "",
                Location       = new System.Drawing.Point(90, 20),
                Size           = new System.Drawing.Size(160, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "LoTW username for logbook download",
            };
            lotwLogbookBox.Controls.Add(_lotwLogbookUserTb);

            lotwLogbookBox.Controls.Add(MakeLabel("Password:", 10, 47, font));
            _lotwLogbookPassTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.lotwLogbookPass ?? "",
                Location       = new System.Drawing.Point(90, 44),
                Size           = new System.Drawing.Size(160, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "LoTW password for logbook download",
            };
            lotwLogbookBox.Controls.Add(_lotwLogbookPassTb);
            PasswordReveal.Attach(_lotwLogbookPassTb);

            var lotwDescLbl = MakeWrapLabel(
                "Downloads your confirmed QSOs from LoTW (Logbook > Sync tab). Separate feature from LoTW " +
                "user list below -- this is your standard LoTW.org login; no TQSL " +
                "certificate here.",
                10, 71, cw, font);
            lotwLogbookBox.Controls.Add(lotwDescLbl);
            y = lotwDescLbl.Bottom + 8;

            // Automatic download: opt-in (default off), same shape as QRZ's above -- see
            // LogbookAutoSync.cs. Minimum=1 day hard floor.
            _lotwLogbookAutoSyncCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Automatically download and sync every",
                Checked        = ctrl.lotwLogbookAutoSyncEnabled,
                Location       = new System.Drawing.Point(10, y),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Automatically download and sync the LoTW Logbook",
            };
            lotwLogbookBox.Controls.Add(_lotwLogbookAutoSyncCb);

            _lotwLogbookRefreshDaysNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 1,
                Maximum        = 365,
                Value          = Math.Max(1, Math.Min(365, ctrl.lotwLogbookRefreshDays)),
                Location       = new System.Drawing.Point(234, y - 2),   // was 216, under the end of the check box text
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "LoTW Logbook automatic sync interval in days",
            };
            lotwLogbookBox.Controls.Add(_lotwLogbookRefreshDaysNum);
            lotwLogbookBox.Controls.Add(MakeLabel("days", 288, y, font));
            y += 26;

            // ── LoTW upload (self-sufficiency plan, Phase 3) ────────────────
            // Independent of the download settings above -- this only affects what Alt+U's
            // LoTW leg does. Native-only: Jimmy always invokes TQSL itself (TqslUploadClient) --
            // there is no external WSJT-X to delegate to anymore -- needing only the Station
            // Location name below; TQSL's own certificate/passphrase setup stays exactly as
            // configured inside TQSL.
            lotwLogbookBox.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "――――――――――――――――――――――――――――――――――――――――――――――――――――――――――",
                Location = new System.Drawing.Point(10, y), AutoSize = true, Font = font, TabStop = false,
            });
            y += 11;

            lotwLogbookBox.Controls.Add(MakeLabel("TQSL Station Location:", 10, y + 3, font));
            _tqslStationLocationTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.tqslStationLocation ?? "",
                Location       = new System.Drawing.Point(160, y),
                Size           = new System.Drawing.Size(150, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "TQSL Station Location name",
            };
            lotwLogbookBox.Controls.Add(_tqslStationLocationTb);
            y += 23;

            lotwLogbookBox.Controls.Add(MakeWrapLabel(
                "A passphrase-protected certificate isn't supported here -- use a certificate TQSL doesn't " +
                "need to unlock.",
                10, y, cw, font));

            // ── Club Log Logbook Upload ──────────────────────────────────────────
            // A per-user credential (Application Password), entirely separate from
            // the app-wide Club Log key used for country data (Lookup Data tab) -- see
            // ClubLogUploadClient.cs for why these cannot be the same credential.
            tabIdx = 1;
            var clUploadBox = MakeServiceGroupBox("Club Log Logbook Upload", font);

            _clubLogUploadEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable Club Log Logbook upload",
                Checked        = ctrl.clubLogUploadEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable Club Log Logbook upload",
            };
            clUploadBox.Controls.Add(_clubLogUploadEnabledCb);

            _clubLogUploadRealtimeCb = MakeWrapCheckBox(
                $"Upload automatically as each QSO completes (otherwise, use {uploadLotwKeyText})",
                ctrl.clubLogUploadRealtime, 28, 42, cw - 28, tabIdx++,
                "Upload to Club Log automatically in real time", font);
            clUploadBox.Controls.Add(_clubLogUploadRealtimeCb);
            y = _clubLogUploadRealtimeCb.Bottom + 6;

            clUploadBox.Controls.Add(MakeLabel("Email:", 10, y + 3, font));
            _clubLogUploadEmailTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.clubLogUploadEmail ?? "",
                Location       = new System.Drawing.Point(90, y),
                Size           = new System.Drawing.Size(220, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Club Log account email for upload",
            };
            clUploadBox.Controls.Add(_clubLogUploadEmailTb);
            y += 24;

            clUploadBox.Controls.Add(MakeLabel("App Password:", 10, y + 3, font));
            _clubLogUploadPasswordTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.clubLogUploadPassword ?? "",
                Location       = new System.Drawing.Point(90, y),
                Size           = new System.Drawing.Size(220, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Club Log Application Password for upload",
            };
            clUploadBox.Controls.Add(_clubLogUploadPasswordTb);
            PasswordReveal.Attach(_clubLogUploadPasswordTb);
            y += 24;

            clUploadBox.Controls.Add(MakeLabel("Callsign:", 10, y + 3, font));
            _clubLogUploadCallsignTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.clubLogUploadCallsign ?? "",
                Location       = new System.Drawing.Point(90, y),
                Size           = new System.Drawing.Size(120, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Callsign for Club Log upload",
            };
            clUploadBox.Controls.Add(_clubLogUploadCallsignTb);
            y += 26;

            // Automatic download: opt-in (default off), same shape as QRZ/LoTW above --
            // see LogbookAutoSync.cs. Minimum=1 day hard floor -- worth being especially
            // conservative here given Club Log's own documented anti-abuse rules (a past
            // real incident: repeated failed requests can get an IP firewalled).
            _clubLogLogbookAutoSyncCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Automatically download and sync every",
                Checked        = ctrl.clubLogLogbookAutoSyncEnabled,
                Location       = new System.Drawing.Point(10, y),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Automatically download and sync the Club Log Logbook",
            };
            clUploadBox.Controls.Add(_clubLogLogbookAutoSyncCb);

            _clubLogLogbookRefreshDaysNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 1,
                Maximum        = 365,
                Value          = Math.Max(1, Math.Min(365, ctrl.clubLogLogbookRefreshDays)),
                Location       = new System.Drawing.Point(234, y - 2),   // was 216, under the end of the check box text
                Size           = new System.Drawing.Size(50, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Club Log Logbook automatic sync interval in days",
            };
            clUploadBox.Controls.Add(_clubLogLogbookRefreshDaysNum);
            clUploadBox.Controls.Add(MakeLabel("days", 288, y, font));
            y += 26;

            clUploadBox.Controls.Add(MakeWrapLabel(
                "Uploads QSOs to your Club Log online logbook (Logbook > Sync tab, or automatically as you " +
                "log each contact). Requires a Club Log Application Password (clublog.org → Settings → App " +
                "Passwords) -- NOT your normal Club Log website login. Separate from the country-data key " +
                "(Country data).",
                10, y, cw, font));

            // ── HRDLog.net Upload (self-sufficiency plan, Phase 2) ───────────────
            // HRDLog.net is the online logging/awards site at hrdlog.net -- NOT the Ham Radio
            // Deluxe *Logbook* desktop app, and NOT an ARRL confirmation source (an upload here
            // never earns DXCC/WAS credit, unlike LoTW). No auto-download here: HRDLog exposes
            // no bulk-fetch API, unlike QRZ/LoTW/Club Log above.
            tabIdx = 1;
            var hrdLogBox = MakeServiceGroupBox("HRDLog.net Upload", font);

            _hrdLogUploadEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable HRDLog.net upload",
                Checked        = ctrl.hrdLogUploadEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable HRDLog.net upload",
            };
            hrdLogBox.Controls.Add(_hrdLogUploadEnabledCb);

            _hrdLogUploadRealtimeCb = MakeWrapCheckBox(
                $"Upload automatically as each QSO completes (otherwise, use {uploadLotwKeyText})",
                ctrl.hrdLogUploadRealtime, 28, 42, cw - 28, tabIdx++,
                "Upload to HRDLog.net automatically in real time", font);
            hrdLogBox.Controls.Add(_hrdLogUploadRealtimeCb);
            y = _hrdLogUploadRealtimeCb.Bottom + 6;

            hrdLogBox.Controls.Add(MakeLabel("Callsign:", 10, y + 3, font));
            _hrdLogUploadCallsignTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.hrdLogUploadCallsign ?? "",
                Location       = new System.Drawing.Point(90, y),
                Size           = new System.Drawing.Size(120, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Callsign for HRDLog.net upload",
            };
            hrdLogBox.Controls.Add(_hrdLogUploadCallsignTb);
            y += 24;

            hrdLogBox.Controls.Add(MakeLabel("Upload code:", 10, y + 3, font));
            _hrdLogUploadCodeTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.hrdLogUploadCode ?? "",
                Location       = new System.Drawing.Point(90, y),
                Size           = new System.Drawing.Size(220, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "HRDLog.net upload code",
            };
            hrdLogBox.Controls.Add(_hrdLogUploadCodeTb);
            PasswordReveal.Attach(_hrdLogUploadCodeTb);
            y += 27;

            hrdLogBox.Controls.Add(MakeWrapLabel(
                "Uploads QSOs to your HRDLog.net account (Options -> your account -> Upload Code). This is " +
                "the online HRDLog.net live-logging/awards site, not Ham Radio Deluxe software, and does " +
                "not earn ARRL award credit -- LoTW above still handles DXCC/WAS confirmation.",
                10, y, cw, font));

            // ── eQSL.cc Upload ────────────────────────────────────────────────────
            // Uploaded via EngineHost/Nexus's own eQSL transport (propagation::live::eqsl) --
            // Jimmy Next supplies the operator's own eQSL.cc credentials and the completed
            // ADIF record; Nexus already implements the upload plumbing well, so it isn't
            // duplicated here (see ARCHITECTURE.md's logbook/logging comparison). No auto-
            // download here yet -- see ARCHITECTURE.md for the deferred download/reconciliation
            // contract.
            tabIdx = 1;
            var eqslBox = MakeServiceGroupBox("eQSL.cc Upload", font);

            _eqslUploadEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable eQSL.cc upload",
                Checked        = ctrl.eqslUploadEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable eQSL.cc upload",
            };
            eqslBox.Controls.Add(_eqslUploadEnabledCb);

            _eqslUploadRealtimeCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Upload automatically as each QSO completes",
                Checked        = ctrl.eqslUploadRealtime,
                Location       = new System.Drawing.Point(28, 42),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Upload to eQSL.cc automatically in real time",
            };
            eqslBox.Controls.Add(_eqslUploadRealtimeCb);

            eqslBox.Controls.Add(MakeLabel("Username:", 10, 68, font));
            _eqslUsernameTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.eqslUsername ?? "",
                Location       = new System.Drawing.Point(90, 65),
                Size           = new System.Drawing.Size(120, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "eQSL.cc username",
            };
            eqslBox.Controls.Add(_eqslUsernameTb);

            eqslBox.Controls.Add(MakeLabel("Password:", 10, 92, font));
            _eqslPasswordTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.eqslPassword ?? "",
                Location       = new System.Drawing.Point(90, 89),
                Size           = new System.Drawing.Size(160, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "eQSL.cc password",
            };
            eqslBox.Controls.Add(_eqslPasswordTb);
            PasswordReveal.Attach(_eqslPasswordTb);

            eqslBox.Controls.Add(MakeWrapLabel(
                "Uploads QSOs to your eQSL.cc account using your normal eQSL.cc login and password.",
                10, 116, cw, font));

            // ── N3FJP Amateur Contact Log ─────────────────────────────────────────
            // Each logged contact goes to N3FJP through its TCP API, by Nexus's own N3FJP sender
            // (EngineHost LOG_UPLOAD "n3fjp"); the Test is Nexus's handshake and adds nothing.
            tabIdx = 1;
            var n3fjpBox = MakeServiceGroupBox("N3FJP Amateur Contact Log", font);

            _n3fjpUploadEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Add each contact to N3FJP",
                Checked        = ctrl.n3fjpUploadEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Add each contact to N3FJP",
            };
            n3fjpBox.Controls.Add(_n3fjpUploadEnabledCb);

            n3fjpBox.Controls.Add(MakeLabel("Host:", 10, 47, font));
            _n3fjpHostTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.n3fjpHost ?? "127.0.0.1",
                Location       = new System.Drawing.Point(90, 44),
                Size           = new System.Drawing.Size(160, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "N3FJP host",
            };
            n3fjpBox.Controls.Add(_n3fjpHostTb);

            n3fjpBox.Controls.Add(MakeLabel("Port:", 10, 71, font));
            _n3fjpPortNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 1,
                Maximum        = 65535,
                Value          = Math.Max(1, Math.Min(65535, ctrl.n3fjpPort)),
                Location       = new System.Drawing.Point(90, 68),
                Size           = new System.Drawing.Size(70, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "N3FJP port",
            };
            n3fjpBox.Controls.Add(_n3fjpPortNum);

            n3fjpBox.Controls.Add(MakeWrapLabel(
                "In N3FJP, turn on Settings, Application Program Interface, TCP API. Host 127.0.0.1 is this " +
                "computer; port 1100 is N3FJP's default. A contact N3FJP already has is not added again.",
                10, 94, cw, font));

            AddProfileOnlyCheckBox("QrzLogbook", _qrzLogbookApiKeyTb, 10, font, _qrzLogbookApiKeyTb);
            AddProfileOnlyCheckBox("Lotw", _lotwLogbookPassTb, 10, font, _lotwLogbookUserTb, _lotwLogbookPassTb);
            AddProfileOnlyCheckBox("TqslLocation", _tqslStationLocationTb, 10, font, _tqslStationLocationTb);
            AddProfileOnlyCheckBox("ClubLog", _clubLogUploadCallsignTb, 10, font, _clubLogUploadEmailTb, _clubLogUploadPasswordTb, _clubLogUploadCallsignTb);
            AddProfileOnlyCheckBox("HrdLog", _hrdLogUploadCodeTb, 10, font, _hrdLogUploadCallsignTb, _hrdLogUploadCodeTb);
            AddProfileOnlyCheckBox("Eqsl", _eqslPasswordTb, 10, font, _eqslUsernameTb, _eqslPasswordTb);
            _svcQrzLogbook = qrzLogbookBox; _svcLotwLogbook = lotwLogbookBox; _svcClubLog = clUploadBox;
            _svcHrdLog = hrdLogBox; _svcEqsl = eqslBox; _svcN3fjp = n3fjpBox;
        }

        private void BuildLookupDataTab()
        {
            // 2026-10-17: builds the lookup services' boxes only; BuildServicesTab places them on
            // the one "Logbooks and Lookups" page, grouped by company.
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            const int cw = ServiceDetailContentWidth;

            // ── General ── an entry of its own on the services page (2026-10-17; was a full-width
            // box above the Lookup Data tab's list).
            var genBox = MakeServiceGroupBox("General", font);

            _useLookupDataCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Use lookup data (master enable — uncheck to disable all lookups without losing settings)",
                Checked        = ctrl.useLookupData,
                Location       = new System.Drawing.Point(10, 18),
                AutoSize       = true,
                TabIndex       = 0,
                Font           = font,
                AccessibleName = "Use lookup data master enable",
            };
            genBox.Controls.Add(_useLookupDataCb);

            genBox.Controls.Add(MakeLabel("Callsign Lookup Provider (primary automatic provider):", 10, 46, font));
            _callsignLookupProviderCb = new System.Windows.Forms.ComboBox
            {
                DropDownStyle  = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location       = new System.Drawing.Point(300, 43),
                Size           = new System.Drawing.Size(100, 21),
                TabIndex       = 1,
                Font           = font,
                AccessibleName = "Primary callsign lookup provider",
            };
            _callsignLookupProviderCb.Items.AddRange(new object[] { "QRZ", "HamQTH" });
            _callsignLookupProviderCb.SelectedIndex = (int)ctrl.callsignLookupProvider;
            genBox.Controls.Add(_callsignLookupProviderCb);

            int tabIdx;
            int y;

            // ── QRZ Callsign Lookup ──────────────────────────────────────────────
            tabIdx = 2;
            var qrzBox = MakeServiceGroupBox("QRZ Callsign Lookup", font);

            _qrzEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable QRZ callsign lookup",
                Checked        = ctrl.qrzEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable QRZ lookup",
            };
            qrzBox.Controls.Add(_qrzEnabledCb);

            qrzBox.Controls.Add(MakeLabel("Username:", 10, 46, font));
            _qrzUsernameTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.qrzUsername ?? "",
                Location       = new System.Drawing.Point(90, 43),
                Size           = new System.Drawing.Size(160, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "QRZ username",
            };
            qrzBox.Controls.Add(_qrzUsernameTb);

            qrzBox.Controls.Add(MakeLabel("Password:", 10, 70, font));
            _qrzPasswordTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.qrzPassword ?? "",
                Location       = new System.Drawing.Point(90, 67),
                Size           = new System.Drawing.Size(160, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "QRZ password",
            };
            qrzBox.Controls.Add(_qrzPasswordTb);
            PasswordReveal.Attach(_qrzPasswordTb);

            qrzBox.Controls.Add(MakeLabel("Cache (days):", 10, 94, font));
            _qrzCacheDaysNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 1,
                Maximum        = 365,
                Value          = Math.Max(1, Math.Min(365, ctrl.qrzCacheDays)),
                Location       = new System.Drawing.Point(100, 91),
                Size           = new System.Drawing.Size(60, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "QRZ cache lifetime in days",
            };
            qrzBox.Controls.Add(_qrzCacheDaysNum);

            // Label above the combo, not beside it -- the longest item ("Supplement offline —
            // queue entries offline data cannot identify", measured ~313px) never fit in the
            // old side-by-side layout's cw-136 (~274px) remaining width. Full cw width here
            // comfortably fits it (and the dropdown list, which defaults to the control's own
            // Width) with room to spare.
            qrzBox.Controls.Add(MakeLabel("Automatic lookup:", 10, 118, font));
            _qrzPolicyCb = new System.Windows.Forms.ComboBox
            {
                DropDownStyle  = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location       = new System.Drawing.Point(10, 136),
                Size           = new System.Drawing.Size(cw, 21),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "QRZ automatic lookup policy",
            };
            _qrzPolicyCb.Items.AddRange(new object[]
            {
                "Disabled (default) — no automatic QRZ requests",
                "Manual only — lookup dialog for focused call only",
                "Supplement offline — queue entries offline data cannot identify",
            });
            _qrzPolicyCb.SelectedIndex = (int)ctrl.qrzLookupPolicy;
            qrzBox.Controls.Add(_qrzPolicyCb);
            y = _qrzPolicyCb.Bottom + 8;

            qrzBox.Controls.Add(MakeLabel("Min interval (sec):", 10, y + 3, font));
            _qrzIntervalNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 5,
                Maximum        = 300,
                Value          = Math.Max(5, Math.Min(300, ctrl.qrzMinIntervalSeconds)),
                Location       = new System.Drawing.Point(138, y),
                Size           = new System.Drawing.Size(60, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Minimum seconds between automatic QRZ requests",
            };
            qrzBox.Controls.Add(_qrzIntervalNum);
            y = _qrzIntervalNum.Bottom + 4;
            // Was beside the interval box on the same row (x=205) -- too long to fit there
            // once the box is no longer ~630px wide, so it gets its own wrapped line below.
            var qrzIntervalNoteLbl = MakeWrapLabel(
                "(default 10 s — recommended for QRZ server courtesy)", 10, y, cw, font);
            qrzBox.Controls.Add(qrzIntervalNoteLbl);
            y = qrzIntervalNoteLbl.Bottom + 6;

            _qrzTestBtn = new System.Windows.Forms.Button
            {
                Text           = "Test Login",
                Location       = new System.Drawing.Point(10, y),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Test QRZ login credentials",
            };
            _qrzTestBtn.Click += QrzTestBtn_Click;
            qrzBox.Controls.Add(_qrzTestBtn);

            _qrzStatusLbl = MakeStatusBox(QrzStatusText(), 110, y + 2, tabIdx++, "QRZ login status", font);
            qrzBox.Controls.Add(_qrzStatusLbl);
            y += 40;   // was 32: the status box's second line ran into the note below

            qrzBox.Controls.Add(MakeWrapLabel(
                "Real-time station lookup by callsign (name, address, grid). Uses your normal QRZ.com " +
                "login -- any QRZ account works, but without a paid XML Data subscription QRZ returns " +
                "fewer data fields. The same subscription key (QRZ, Logbook) unlocks full " +
                "lookup data and log sync.",
                10, y, cw, font));

            // ── LoTW User Activity ───────────────────────────────────────────────
            string uploadLotwKeyText = ctrl.hotkeyConfig != null
                ? HotkeyConfig.FormatKeys(ctrl.hotkeyConfig[HotkeyAction.UploadLotw])
                : "";
            if (string.IsNullOrEmpty(uploadLotwKeyText)) uploadLotwKeyText = "(unassigned hotkey)";

            tabIdx = 2;
            var lotwBox = MakeServiceGroupBox("LoTW User Activity  (public download — no account required)", font);

            _lotwEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable LoTW user activity lookup",
                Checked        = ctrl.lotwEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable LoTW user lookup",
            };
            lotwBox.Controls.Add(_lotwEnabledCb);

            _lotwBoostCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Boost LoTW users (tiebreaker preference for DEFAULT-tier calls)",
                Checked        = ctrl.lotwBoostEnabled,
                Location       = new System.Drawing.Point(10, 42),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Boost LoTW users in call queue ordering",
            };
            lotwBox.Controls.Add(_lotwBoostCb);

            // No refresh interval to set (2026-10-17): the schedule is in the status line below.

            _lotwUpdateBtn = new System.Windows.Forms.Button
            {
                Text           = "Update Now",
                Location       = new System.Drawing.Point(10, 87),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Download LoTW user activity now",
            };
            _lotwUpdateBtn.Click += LoTWUpdateBtn_Click;
            lotwBox.Controls.Add(_lotwUpdateBtn);

            _lotwStatusLbl = MakeStatusBox(LoTWStatusText(), 110, 89, tabIdx++, "LoTW download status", font);
            lotwBox.Controls.Add(_lotwStatusLbl);
            y = _lotwStatusLbl.Bottom + 8;

            // LoTW upload itself stays a manual action (Jimmy invokes TQSL itself --
            // RunTqslUpload/TqslUploadClient.cs -- its own signing/upload is batch-oriented,
            // not a per-QSO API call like QRZ/Club Log, so there is no real-time-upload option
            // to offer here) -- this checkbox only gates whether the upload hotkey below tells
            // TQSL to do it at all, for operators who don't use LoTW and would otherwise see a
            // TQSL error.
            _lotwUploadEnabledCb = MakeWrapCheckBox(
                $"Upload to LoTW (via TQSL) when pressing {uploadLotwKeyText} (uncheck if you don't use LoTW)",
                ctrl.lotwUploadEnabled, 10, y, cw, tabIdx++,
                "Upload to LoTW when pressing the upload hotkey", font);
            lotwBox.Controls.Add(_lotwUploadEnabledCb);

            // ── Club Log Country Data + Big CTY aliases ──────────────────────────
            // Automatic Jimmy infrastructure, not a user-facing toggle -- country
            // data downloads unconditionally using Jimmy's own application key
            // (see ClubLogAppKey.cs), so Rule Definition awards (DXCC etc.) work
            // out of the box with no configuration. "Update Now" and the refresh
            // interval below cover both files: Club Log's clublog_cty.xml (Name/
            // Adif/Continent/Deleted per entity) and AD1C's real Big CTY cty.dat
            // (the full per-callarea prefix/exception data Club Log's own file
            // doesn't carry -- see ClubLogProvider.cs), which is what actually
            // resolves a decoded callsign to the right entity.
            tabIdx = 2;
            // "&&" (not "&") -- GroupBox.Text treats a single "&" as a mnemonic-underline
            // escape (silently swallowing it, e.g. "Country Prefix Data") rather than a
            // literal ampersand.
            var clBox = MakeServiceGroupBox("Country && Prefix Data (automatic — no account needed)", font);

            // No refresh interval to set (2026-10-17): the schedule is in the status line below.

            _clubLogUpdateBtn = new System.Windows.Forms.Button
            {
                Text           = "Update Now",
                Location       = new System.Drawing.Point(10, 43),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Download Club Log data now",
            };
            _clubLogUpdateBtn.Click += ClubLogUpdateBtn_Click;
            clBox.Controls.Add(_clubLogUpdateBtn);

            _clubLogStatusLbl = MakeStatusBox(ClubLogStatusText(), 110, 47, tabIdx++, "Club Log download status", font);
            clBox.Controls.Add(_clubLogStatusLbl);

            // ── FCC ULS US State Lookup ──────────────────────────────────────────
            // Opt-in (default off) since the full download is ~170MB, unlike Club
            // Log's small country file above. When enabled, its state answer takes
            // priority over QRZ's (see LookupManager's provider order) since it's
            // the FCC's own authoritative registration data.
            tabIdx = 2;
            var fccBox = MakeServiceGroupBox("FCC ULS US State Lookup (optional -- ~170MB download, no account needed)", font);

            _fccUlsEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable FCC ULS lookup",
                Checked        = ctrl.fccUlsEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable FCC ULS US state lookup",
            };
            fccBox.Controls.Add(_fccUlsEnabledCb);

            // No refresh interval to set (2026-10-17): the schedule is in the status line below.

            _fccUlsUpdateBtn = new System.Windows.Forms.Button
            {
                Text           = "Update Now",
                Location       = new System.Drawing.Point(10, 70),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Download FCC ULS data now",
            };
            _fccUlsUpdateBtn.Click += FccUlsUpdateBtn_Click;
            fccBox.Controls.Add(_fccUlsUpdateBtn);

            _fccUlsStatusLbl = MakeStatusBox(FccUlsStatusText(), 110, 74, tabIdx++, "FCC ULS download status", font);
            fccBox.Controls.Add(_fccUlsStatusLbl);
            y = _fccUlsStatusLbl.Bottom + 8;

            fccBox.Controls.Add(MakeWrapLabel(
                "The FCC's own free public amateur-license database -- gives the actual registered US " +
                "state for a callsign, offline and without needing QRZ. Weekly full refresh only (no " +
                "daily deltas).",
                10, y, cw, font));

            // ── HamQTH Callsign Lookup ───────────────────────────────────────────
            // Reached via EngineHost/Nexus's own HamQTH transport (propagation::live::hamqth) --
            // login+lookup combined per call, no session caching (see ExternalDataClient.
            // LookupHamQth). A real alternative to QRZ: HamQthProvider gives it the same
            // cache/policy shape as QrzProvider (own file cache, NeedsLookup/LookupAsync), and
            // the "Callsign Lookup Provider" selector above (General box) chooses which ONE is
            // the primary automatic provider -- see LookupManager.PrimaryProvider. Enabling
            // HamQTH here (independent of that selector) lets its cached data passively
            // supplement Build()'s merge and lets it BE selected as primary; it does not by
            // itself make live lookups run.
            tabIdx = 2;
            var hamQthBox = MakeServiceGroupBox("HamQTH Callsign Lookup", font);

            _hamQthEnabledCb = new System.Windows.Forms.CheckBox
            {
                Text           = "Enable HamQTH callsign lookup",
                Checked        = ctrl.hamQthEnabled,
                Location       = new System.Drawing.Point(10, 20),
                AutoSize       = true,
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Enable HamQTH lookup",
            };
            hamQthBox.Controls.Add(_hamQthEnabledCb);

            hamQthBox.Controls.Add(MakeLabel("Username:", 10, 46, font));
            _hamQthUsernameTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.hamQthUsername ?? "",
                Location       = new System.Drawing.Point(90, 43),
                Size           = new System.Drawing.Size(160, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "HamQTH username",
            };
            hamQthBox.Controls.Add(_hamQthUsernameTb);

            hamQthBox.Controls.Add(MakeLabel("Password:", 10, 70, font));
            _hamQthPasswordTb = new System.Windows.Forms.TextBox
            {
                Text           = ctrl.hamQthPassword ?? "",
                Location       = new System.Drawing.Point(90, 67),
                Size           = new System.Drawing.Size(160, 20),
                PasswordChar   = '●',
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "HamQTH password",
            };
            hamQthBox.Controls.Add(_hamQthPasswordTb);
            PasswordReveal.Attach(_hamQthPasswordTb);

            hamQthBox.Controls.Add(MakeLabel("Cache (days):", 10, 94, font));
            _hamQthCacheDaysNum = new System.Windows.Forms.NumericUpDown
            {
                Minimum        = 1,
                Maximum        = 365,
                Value          = Math.Max(1, Math.Min(365, ctrl.hamQthCacheDays)),
                Location       = new System.Drawing.Point(100, 91),
                Size           = new System.Drawing.Size(60, 20),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "HamQTH cache lifetime in days",
            };
            hamQthBox.Controls.Add(_hamQthCacheDaysNum);

            _hamQthTestBtn = new System.Windows.Forms.Button
            {
                Text           = "Test Login",
                Location       = new System.Drawing.Point(10, 119),
                Size           = new System.Drawing.Size(90, 24),
                TabIndex       = tabIdx++,
                Font           = font,
                AccessibleName = "Test HamQTH login credentials",
            };
            _hamQthTestBtn.Click += HamQthTestBtn_Click;
            hamQthBox.Controls.Add(_hamQthTestBtn);

            _hamQthStatusLbl = MakeStatusBox(HamQthStatusText(), 110, 121, tabIdx++, "HamQTH login status", font);
            hamQthBox.Controls.Add(_hamQthStatusLbl);
            y = _hamQthStatusLbl.Bottom + 8;

            hamQthBox.Controls.Add(MakeWrapLabel(
                "Uses your normal HamQTH.com login -- a free account is sufficient (unlike QRZ, whose " +
                "fuller data needs a paid XML subscription). Select HamQTH above to make it the primary " +
                "automatic provider, or leave QRZ selected and enable HamQTH here just to supplement it.",
                10, y, cw, font));

            AddProfileOnlyCheckBox("QrzLookup", _qrzPasswordTb, 10, font, _qrzUsernameTb, _qrzPasswordTb);
            AddProfileOnlyCheckBox("HamQth", _hamQthPasswordTb, 10, font, _hamQthUsernameTb, _hamQthPasswordTb);
            _svcGeneral = genBox; _svcQrzLookup = qrzBox; _svcLotwUsers = lotwBox; _svcCountry = clBox;
            _svcFcc = fccBox; _svcHamQth = hamQthBox;
        }

        // ── Logbooks and Lookups (2026-10-17) ──────────────────────────────────────────────
        // One page for every online service and data download, in place of the separate Logbook
        // Sync and Lookup Data pages, which split one account across two places (QRZ's two logins,
        // LoTW's download, TQSL upload and user list). The list goes by company -- how people think
        // of their accounts -- with Status first (how everything stands, one line each), then the
        // services you sign up for, then the data that downloads by itself. Each entry opens with
        // one sentence of what it does; the settings boxes inside are the ones the two builders
        // above make, unchanged, so every field, saved setting and test keeps working.
        private System.Windows.Forms.GroupBox _svcGeneral, _svcQrzLookup, _svcQrzLogbook, _svcLotwLogbook, _svcLotwUsers,
            _svcClubLog, _svcEqsl, _svcHrdLog, _svcN3fjp, _svcHamQth, _svcCountry, _svcFcc;
        private System.Windows.Forms.TextBox _servicesStatusTb;
        internal const string ServicesPageName = "Logbooks and Lookups";

        private void BuildServicesTab()
        {
            BuildLogbookSyncTab();
            BuildLookupDataTab();
            AddServiceTests(new System.Drawing.Font("Microsoft Sans Serif", 8.25F));
            logbookSyncPanel.Controls.Clear();
            // detailHost scrolls the selected entry itself; an AutoScroll page around it put the
            // entry in the wrong place (see AddServiceSelectorColumn).
            logbookSyncPanel.AutoScroll = false;
            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            var detailHost = AddServiceSelectorColumn(logbookSyncPanel, font, "Logbook and lookup services", out var list);
            var entries = new List<System.Windows.Forms.GroupBox>();
            void Add(string name, System.Windows.Forms.GroupBox box) { list.Items.Add(name); entries.Add(box); }

            Add("Status", StatusEntry(font));
            Add("General", WithIntro(_svcGeneral,
                "Turns callsign lookups on or off, and chooses which service looks up callsigns.", font));
            // The accounts you set up.
            Add("QRZ", CompanyEntry("QRZ",
                "QRZ looks up callsigns with your QRZ username and password, and keeps your online logbook " +
                "with your QRZ Logbook API key. These are two separate logins.", font,
                (_svcQrzLookup, "Callsign lookup"), (_svcQrzLogbook, "Logbook")));
            Add("LoTW", CompanyEntry("LoTW",
                "LoTW confirms contacts for ARRL awards. Your LoTW website login downloads confirmations, TQSL " +
                "uploads your contacts, and the user list shows which stations use LoTW.", font,
                (_svcLotwLogbook, "Confirmations and TQSL upload"), (_svcLotwUsers, "LoTW user list")));
            Add("Club Log", WithIntro(_svcClubLog,
                "Club Log keeps an online copy of your log. It needs a Club Log application password, not your " +
                "website password.", font, "Club Log"));
            Add("eQSL", WithIntro(_svcEqsl,
                "eQSL.cc exchanges electronic QSL cards, using your eQSL.cc username and password.", font, "eQSL"));
            Add("HRDLog", WithIntro(_svcHrdLog,
                "HRDLog.net keeps an online copy of your log, using your HRDLog.net upload code.", font, "HRDLog.net"));
            Add("N3FJP", WithIntro(_svcN3fjp,
                "N3FJP's Amateur Contact Log gets each contact as you log it, through its TCP API.", font, "N3FJP"));
            Add("Automatic log copy", LogCopyEntry(font));
            Add("HamQTH", WithIntro(_svcHamQth,
                "HamQTH is a free alternative to QRZ for looking up callsigns.", font, "HamQTH"));
            // The data that downloads by itself.
            Add("Country data", WithIntro(_svcCountry,
                "Which country each callsign belongs to, from Club Log and Big CTY. Downloads by itself; no " +
                "account needed.", font, "Country data"));
            Add("FCC license data", WithIntro(_svcFcc,
                "Each US callsign's state, from the FCC's license database, for WAS. Downloads by itself; no " +
                "account needed.", font, "FCC license data"));

            WireServiceList(list, detailHost, entries);
            // Status reads how things stand each time it is shown.
            list.SelectedIndexChanged += (s, e) => { if (list.SelectedIndex == 0) _servicesStatusTb.Text = ServicesStatusText(); };
        }

        // ── Test buttons (2026-10-17) ──────────────────────────────────────────────────────
        // Every test only reads: QRZ's STATUS action, a LoTW and an eQSL download limited to today
        // (thrown away), and TQSL's own files. Nothing is uploaded, changed or deleted anywhere.
        // The result lands in the status box beside the button, which takes the focus so a screen
        // reader says it (the operator pressed the button), as Test Login already does.
        private void AddTestRow(System.Windows.Forms.GroupBox box, string buttonText, string buttonName,
                                string statusName, System.Drawing.Font font, Func<string> test)
        {
            int bottom = 0, tab = 0;
            foreach (System.Windows.Forms.Control c in box.Controls) { bottom = Math.Max(bottom, c.Bottom); tab = Math.Max(tab, c.TabIndex); }
            var btn = new System.Windows.Forms.Button
            {
                Text = buttonText, Location = new System.Drawing.Point(10, bottom + 8), Size = new System.Drawing.Size(110, 24),
                TabIndex = tab + 1, Font = font, AccessibleName = buttonName,
            };
            var status = MakeStatusBox("Not tested yet.", 130, bottom + 10, tab + 2, statusName, font);
            btn.Click += async (s, e) =>
            {
                btn.Enabled = false;
                status.Text = "Testing…";
                string result;
                try { result = await System.Threading.Tasks.Task.Run(test); }
                catch (Exception ex) { result = "The test could not run: " + ex.Message; }
                if (IsDisposed) return;
                status.Text = result;
                btn.Enabled = true;
                status.Focus();
            };
            box.Controls.Add(btn);
            box.Controls.Add(status);
        }

        private void AddServiceTests(System.Drawing.Font font)
        {
            string MyCall() => (wsjtxClient?.myCall ?? "").Trim().ToUpperInvariant();
            AddTestRow(_svcQrzLogbook, "Test key", "Test the QRZ Logbook API key", "QRZ Logbook key test result", font, () =>
            {
                string key = _qrzLogbookApiKeyTb.Text.Trim();
                if (key.Length == 0) return "Enter your QRZ Logbook API key first.";
                bool ok = new ExternalDataClient().TestQrzLogbook(key, out string owner, out int count, out string error);
                return QrzKeyTestResult(ok, owner, count, error, MyCall());
            });
            AddTestRow(_svcLotwLogbook, "Test sign-in", "Test the LoTW sign-in", "LoTW sign-in test result", font, () =>
            {
                string user = _lotwLogbookUserTb.Text.Trim(), pass = _lotwLogbookPassTb.Text;
                if (user.Length == 0 || pass.Length == 0) return "Enter your LoTW username and password first.";
                new ExternalDataClient().DownloadLotw(user, pass, DateTime.UtcNow.ToString("yyyy-MM-dd"), null, out string error);
                return error == null ? "Signed in to LoTW." : "Could not sign in to LoTW: " + error;
            });
            AddTestRow(_svcLotwLogbook, "Check TQSL", "Check TQSL and its station location", "TQSL check result", font, () =>
            {
                string tqsl = TqslUploadClient.LocateTqsl();
                var locations = tqsl == null ? null : TqslStationData.Load(out string loadError);
                return TqslCheckResult(tqsl != null, locations, _tqslStationLocationTb.Text.Trim(), MyCall());
            });
            AddTestRow(_svcEqsl, "Test sign-in", "Test the eQSL sign-in", "eQSL sign-in test result", font, () =>
            {
                string user = _eqslUsernameTb.Text.Trim(), pass = _eqslPasswordTb.Text;
                if (user.Length == 0 || pass.Length == 0) return "Enter your eQSL username and password first.";
                new ExternalDataClient().DownloadEqsl(user, pass, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out string error);
                return error == null ? "Signed in to eQSL." : "Could not sign in to eQSL: " + error;
            });
            AddTestRow(_svcClubLog, "Test sign-in", "Test the Club Log sign-in", "Club Log sign-in test result", font, () =>
            {
                string email = _clubLogUploadEmailTb.Text.Trim(), pass = _clubLogUploadPasswordTb.Text,
                       call = _clubLogUploadCallsignTb.Text.Trim().ToUpperInvariant();
                if (email.Length == 0 || pass.Length == 0 || call.Length == 0)
                    return "Enter your Club Log email, Application Password and callsign first.";
                new ExternalDataClient().TestClubLog(email, pass, call, ClubLogAppKey.Resolve(), out string error);
                return error == null ? "Signed in to Club Log." : "Could not sign in to Club Log: " + error;
            });
            AddTestRow(_svcN3fjp, "Test N3FJP", "Test the N3FJP connection", "N3FJP test result", font, () =>
            {
                string host = _n3fjpHostTb.Text.Trim();
                if (host.Length == 0) return "Enter the N3FJP host first.";
                bool ok = new ExternalDataClient().TestN3fjp(host, (int)_n3fjpPortNum.Value, out string program, out string error);
                return N3fjpTestResult(ok, program, error);
            });
        }

        // The QRZ Logbook key test's sentence. A key that opens another call's logbook is said:
        // uploads would go to that logbook.
        // The N3FJP Test's sentence, telling apart what Nexus's handshake tells apart.
        internal static string N3fjpTestResult(bool ok, string program, string error)
        {
            if (ok) return "Connected to " + (string.IsNullOrWhiteSpace(program) ? "N3FJP" : program.Trim()) + ".";
            switch ((error ?? "").Trim())
            {
                case "refused": return "N3FJP refused the connection. Turn on its TCP API, and check the port.";
                case "unreachable": return "That computer did not answer. Check the host, and the firewall on that computer.";
                case "hostnotfound": return "That host name was not found.";
                default: return "Could not connect to N3FJP: " + (string.IsNullOrWhiteSpace(error) ? "no reason given." : error.Trim());
            }
        }

        internal static string QrzKeyTestResult(bool ok, string owner, int count, string error, string myCall)
        {
            if (!ok) return "QRZ did not accept the key: " + (string.IsNullOrWhiteSpace(error) ? "no reason given." : error.TrimEnd('.') + ".");
            string book = string.IsNullOrWhiteSpace(owner) ? "your logbook" : owner.Trim().ToUpperInvariant() + "'s logbook";
            string s = $"The key works: it opens {book}, {count:N0} contacts.";
            if (!string.IsNullOrWhiteSpace(owner) && myCall.Length > 0
                && !string.Equals(owner.Trim(), myCall, StringComparison.OrdinalIgnoreCase))
                s += $" That is not {myCall}'s logbook.";
            return s;
        }

        // The TQSL check's sentence: TQSL installed, and the station location named here present,
        // with the call it signs as.
        internal static string TqslCheckResult(bool installed, Dictionary<string, TqslStationData.Location> locations, string name, string myCall)
        {
            if (!installed) return "TQSL is not installed.";
            if (name.Length == 0) return "TQSL is installed. Enter the name of your TQSL station location.";
            if (locations == null || !locations.TryGetValue(name, out var loc))
                return $"TQSL is installed, but it has no station location named {name}.";
            string call = (loc.Call ?? "").Trim().ToUpperInvariant();
            string s = $"TQSL is installed, with station location {name}" + (call.Length > 0 ? $" for {call}." : ".");
            if (call.Length > 0 && myCall.Length > 0 && call != myCall) s += $" That is not {myCall}.";
            return s;
        }

        private System.Windows.Forms.GroupBox StatusEntry(System.Drawing.Font font)
        {
            var box = MakeServiceGroupBox("Status", font);
            var intro = MakeWrapLabel("How each service and download stands, one line each. Choose a service in the " +
                "list to change it.", 10, 20, ServiceDetailContentWidth, font);
            box.Controls.Add(intro);
            _servicesStatusTb = new System.Windows.Forms.TextBox
            {
                Text           = ServicesStatusText(),
                Location       = new System.Drawing.Point(10, intro.Bottom + 6),
                Size           = new System.Drawing.Size(ServiceDetailContentWidth, 260),
                Multiline      = true,
                WordWrap       = true,
                ReadOnly       = true,
                ScrollBars     = System.Windows.Forms.ScrollBars.Vertical,
                TabStop        = true,
                TabIndex       = 0,
                Font           = font,
                AccessibleName = "Status of logbook and lookup services",
            };
            box.Controls.Add(_servicesStatusTb);
            return box;
        }

        // An entry of one settings box: its title, and one sentence at the top (the box's own
        // controls move down to make room).
        private static System.Windows.Forms.GroupBox WithIntro(System.Windows.Forms.GroupBox box, string intro,
                                                              System.Drawing.Font font, string title = null)
        {
            if (title != null) box.Text = title;
            var lbl = MakeWrapLabel(intro, 10, 20, ServiceDetailContentWidth, font);
            int shift = lbl.Height + 6;
            foreach (System.Windows.Forms.Control c in box.Controls) c.Top += shift;
            box.Controls.Add(lbl);
            return box;
        }

        // An entry of several settings boxes for one company, one under the other, each under its
        // own short title (a screen reader names the group as it is entered).
        private static System.Windows.Forms.GroupBox CompanyEntry(string title, string intro, System.Drawing.Font font,
            params (System.Windows.Forms.GroupBox Box, string Title)[] parts)
        {
            var outer = MakeServiceGroupBox(title, font);
            var lbl = MakeWrapLabel(intro, 10, 20, ServiceDetailContentWidth, font);
            outer.Controls.Add(lbl);
            int y = lbl.Bottom + 6, tab = 0;
            foreach (var (box, name) in parts)
            {
                box.Text = name;
                int bottom = 0;
                foreach (System.Windows.Forms.Control c in box.Controls) bottom = Math.Max(bottom, c.Bottom);
                box.Location = new System.Drawing.Point(8, y);
                box.Size = new System.Drawing.Size(ServiceDetailContentWidth + 24, bottom + 10);
                box.TabIndex = tab++;
                outer.Controls.Add(box);
                y = box.Bottom + 8;
            }
            // The parts follow the entry's width (it is sized to the page when shown).
            outer.Resize += (s, e) =>
            {
                foreach (var (box, _) in parts) box.Width = Math.Max(ServiceDetailContentWidth + 24, outer.ClientSize.Width - 16);
            };
            return outer;
        }

        // Status, one line per service: whether it is set up (as the page shows it now) and how it
        // last went. Plain sentences for a screen reader, read a line at a time.
        internal string ServicesStatusText()
        {
            string Last(string key)
            {
                string raw = ctrl.SettingsIni?.Read(key);
                return DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t.ToLocalTime().ToString("g") : "never";
            }
            bool Has(System.Windows.Forms.TextBox tb) => !string.IsNullOrWhiteSpace(tb?.Text);
            bool On(System.Windows.Forms.CheckBox cb) => cb?.Checked == true;
            var lines = new List<string>();

            lines.Add("QRZ callsign lookup: " + (!On(_qrzEnabledCb) ? "off." : !Has(_qrzUsernameTb) ? "on, but no username." : QrzStatusText()));
            lines.Add("QRZ Logbook: " + (!Has(_qrzLogbookApiKeyTb) ? "not set up." :
                $"API key set; upload {(On(_qrzUploadEnabledCb) ? "on" : "off")}; " +
                $"{(On(_qrzLogbookAutoSyncCb) ? $"downloads every {_qrzLogbookRefreshDaysNum?.Value} days" : "downloads when you ask")}; " +
                $"last download {Last("LogbookLastQrzRefresh")}."));
            lines.Add("LoTW confirmations: " + (!Has(_lotwLogbookUserTb) || !Has(_lotwLogbookPassTb) ? "not set up." :
                $"login set; {(On(_lotwLogbookAutoSyncCb) ? $"downloads every {_lotwLogbookRefreshDaysNum?.Value} days" : "downloads when you ask")}; " +
                $"last download {Last("LogbookLastLoTWRefresh")}."));
            lines.Add("LoTW upload with TQSL: " + (!On(_lotwUploadEnabledCb) ? "off." :
                Has(_tqslStationLocationTb) ? $"on, station location {_tqslStationLocationTb.Text.Trim()}." : "on, but no TQSL station location."));
            lines.Add("Club Log: " + (!On(_clubLogUploadEnabledCb) ? "off." :
                !Has(_clubLogUploadEmailTb) || !Has(_clubLogUploadPasswordTb) || !Has(_clubLogUploadCallsignTb) ? "on, but the login is not complete." :
                $"upload on; last download {Last("LogbookLastClubLogRefresh")}."));
            lines.Add("eQSL: " + (!On(_eqslUploadEnabledCb) ? "off." :
                !Has(_eqslUsernameTb) || !Has(_eqslPasswordTb) ? "on, but the login is not complete." :
                $"upload on; last download {Last("LogbookLastEqslRefresh")}."));
            lines.Add("HRDLog.net: " + (!On(_hrdLogUploadEnabledCb) ? "off." :
                !Has(_hrdLogUploadCallsignTb) || !Has(_hrdLogUploadCodeTb) ? "on, but the callsign or upload code is missing." : "upload on."));
            lines.Add("N3FJP: " + (!On(_n3fjpUploadEnabledCb) ? "off." :
                !Has(_n3fjpHostTb) ? "on, but the host is missing." : $"on, {_n3fjpHostTb.Text.Trim()} port {_n3fjpPortNum?.Value}."));
            lines.Add("HamQTH: " + (!On(_hamQthEnabledCb) ? "off." : HamQthStatusText()));
            lines.Add("LoTW user list: " + LoTWStatusText());
            lines.Add("Country data: " + ClubLogStatusText());
            lines.Add("FCC license data: " + FccUlsStatusText());
            return string.Join(Environment.NewLine, lines);
        }

        private string HamQthStatusText() =>
            string.IsNullOrEmpty(ctrl.lookupManager?.HamQth?.LastError)
                ? (ctrl.lookupManager != null && ctrl.lookupManager.HamQth.IsEnabled ? "Not tested yet." : "Not configured.")
                : "Error: " + ctrl.lookupManager.HamQth.LastError;

        private async void HamQthTestBtn_Click(object sender, EventArgs e)
        {
            if (ctrl.lookupManager == null) return;
            ctrl.lookupManager.HamQth.Configure(
                true,
                _hamQthUsernameTb?.Text ?? "",
                _hamQthPasswordTb?.Text ?? "",
                (int)(_hamQthCacheDaysNum?.Value ?? 7));
            _hamQthTestBtn.Enabled = false;
            _hamQthStatusLbl.Text  = "Testing login…";

            bool loginOk = await ctrl.lookupManager.TestHamQthAsync();

            if (!IsDisposed)
            {
                _hamQthStatusLbl.Text = loginOk
                    ? "Login successful!"
                    : $"Login error: {ctrl.lookupManager.HamQth.LastError}";
                _hamQthTestBtn.Enabled = true;
                _hamQthStatusLbl.Focus();
            }
        }

        // Shows only the panel matching the current list selection, hiding the rest --
        // same idea as the Logbook window's Awards-tab combo-driven detail view, just
        // backed by a persistent ListBox instead of a dropdown.
        //
        // Added 2026-08-10: only the CURRENTLY selected panel is ever actually present in
        // host.Controls -- the others are fully removed, not just Visible=false. Confirmed live
        // (real JAWS testing) that the old Visible-toggle-only approach left stale content from
        // a PREVIOUSLY-shown panel getting announced interleaved with the newly-selected one's
        // real controls (e.g. Lookup Data's own FCC ULS description text bleeding into the QRZ
        // panel's announcement after switching services) -- JAWS's own accessibility-tree/
        // virtual-buffer cache does not reliably invalidate for a sibling control that's still
        // physically parented in the same window, merely hidden. Actually removing the control
        // from the tree, not just hiding it, is what a native TabControl's own tab-switch does
        // structurally and is the fix that's actually needed here too.
        private static void WireServiceList(System.Windows.Forms.ListBox listBox, System.Windows.Forms.Control host, List<System.Windows.Forms.GroupBox> panels)
        {
            System.Windows.Forms.GroupBox current = null;

            // Explicit Location/Size instead of Dock=Fill (see MakeServiceGroupBox's own
            // comment for why) -- width always matches the host so a box never needs
            // horizontal scrolling; height comes from the box's own content so the
            // AutoScroll host can offer vertical scrolling when a box doesn't fit.
            void ResizeCurrent()
            {
                if (current == null) return;
                int contentBottom = 0;
                foreach (System.Windows.Forms.Control c in current.Controls)
                    contentBottom = Math.Max(contentBottom, c.Bottom);
                current.Location = new System.Drawing.Point(host.Padding.Left, host.Padding.Top);
                current.Width = Math.Max(0, host.ClientSize.Width - host.Padding.Horizontal);
                current.Height = contentBottom + 10;
                current.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left | System.Windows.Forms.AnchorStyles.Right;
            }

            void UpdateVisibility()
            {
                if (current != null) host.Controls.Remove(current);
                int idx = listBox.SelectedIndex;
                current = (idx >= 0 && idx < panels.Count) ? panels[idx] : null;
                if (current != null)
                {
                    ResizeCurrent();
                    host.Controls.Add(current);
                }
            }
            listBox.SelectedIndexChanged += (s, e) => UpdateVisibility();
            // Anchor keeps width in sync on most resizes, but a MinimumSize-clamped resize
            // (or one that happens while a box is already shown) needs an explicit refresh.
            host.Resize += (s, e) => ResizeCurrent();
            if (listBox.Items.Count > 0) listBox.SelectedIndex = 0;
            UpdateVisibility();
        }

        private static System.Windows.Forms.GroupBox MakeGroupBox(string text, int x, int y, int w, int h, System.Drawing.Font font)
        {
            return new System.Windows.Forms.GroupBox
            {
                Text     = text,
                Location = new System.Drawing.Point(x, y),
                Size     = new System.Drawing.Size(w, h),
                TabStop  = false,
                Font     = font,
            };
        }

        private static System.Windows.Forms.Label MakeLabel(string text, int x, int y, System.Drawing.Font font)
        {
            return new System.Windows.Forms.Label
            {
                Text     = text,
                Location = new System.Drawing.Point(x, y),
                AutoSize = true,
                TabStop  = false,
                Font     = font,
            };
        }

        // ── Shared "service selector + detail box" layout ───────────────────────────
        // Used by both the Logbook Sync and Lookup Data tabs, each of which lists several
        // providers (QRZ, LoTW, Club Log, ...) in a ListBox on the left and shows the
        // selected one's settings in a GroupBox on the right (WireServiceList swaps which
        // GroupBox is parented into the detail host as the selection changes).
        //
        // Previously each provider's GroupBox was built at a fixed Location(175, y) and
        // Size(630, h) -- 630 being the *whole* category detail host's usable width, reused
        // unchanged even though the box itself started 175px in. That put every one of the
        // 10 provider boxes' right edge at x=805, about 171px past the ~634px-wide visible
        // area, and WireServiceList never repositions the box it shows -- so most of each
        // box's own controls (status text, Test/Update buttons, credential fields) needed
        // horizontal scrolling to reach even though the box's title looked fine at a glance.
        //
        // Fix: the selector list is Dock=Left at a fixed width, and the detail host is
        // Dock=Fill for whatever remains -- so the active GroupBox (also Dock=Fill inside
        // the host) always matches the real available width, including as the now-resizable
        // Options dialog is resized. ServiceDetailContentWidth is the width every provider's
        // internal controls are laid out against, chosen to fit inside that space even at
        // the dialog's MinimumSize; extra room on a larger window is just unused margin.
        private const int ServiceDetailContentWidth = 410;

        private static System.Windows.Forms.Panel AddServiceSelectorColumn(
            System.Windows.Forms.Panel page, System.Drawing.Font font,
            string listAccessibleName, out System.Windows.Forms.ListBox serviceList, int topOffset = 0)
        {
            // detailHost is deliberately NOT Dock=Fill -- verified live, repeatedly, that
            // giving it Dock=Fill here made it ignore whichever sibling was docked to an
            // edge (Top and/or Left) and claim `page`'s *entire* client area from (0,0),
            // overlapping that sibling instead of starting after it. This reproduced
            // identically across every other variable tried (add order, AutoScroll on/off,
            // an extra wrapper panel, the child GroupBox's own Dock vs Anchor) -- Dock=Fill
            // on this specific control, relative to `page`, was the one constant. Anchor with
            // geometry computed from serviceList/topOffset's real values, refreshed on
            // `page`'s own Resize, avoids Dock for this relationship entirely.
            const int selectorWidth = 165;
            var list = new System.Windows.Forms.ListBox
            {
                Dock           = System.Windows.Forms.DockStyle.Left,
                Width          = selectorWidth,
                Font           = font,
                TabIndex       = 0,
                AccessibleName = listAccessibleName,
            };
            serviceList = list;
            var detailHost = new System.Windows.Forms.Panel
            {
                AutoScroll = true,
                Padding    = new System.Windows.Forms.Padding(8, 5, 5, 5),
            };
            // selectorWidth and topOffset are pixels at 100 percent text; the page's own size is
            // whatever it is now. The host is sized from that, so AppLook is told it is already
            // at the text size in force (Placed) and does not size it a second time.
            void PositionDetailHost()
            {
                int left = AppLook.Px(selectorWidth), top = AppLook.Px(topOffset);
                var want = new System.Drawing.Rectangle(left, top,
                    Math.Max(0, page.ClientSize.Width - left),
                    Math.Max(0, page.ClientSize.Height - top));
                if (detailHost.Bounds != want) detailHost.Bounds = want;
            }
            PositionDetailHost();
            AppLook.Placed(detailHost);
            AppLook.AfterChange(page, PositionDetailHost);
            detailHost.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left
                | System.Windows.Forms.AnchorStyles.Right | System.Windows.Forms.AnchorStyles.Bottom;
            page.Resize += (s, e) => PositionDetailHost();
            // Also whenever the page lays out: a page that was not showing when the text size
            // changed is brought to it when it is next shown, and the host with it.
            page.Layout += (s, e) => PositionDetailHost();
            page.Controls.Add(serviceList);
            page.Controls.Add(detailHost);
            return detailHost;
        }

        // A provider detail box shown inside the AutoScroll detail host above. Deliberately
        // NOT Dock=Fill -- verified live that an AutoScroll panel's own Dock=Fill child
        // renders in the wrong place (confirmed via UI Automation bounding rectangles, not a
        // paint/timing artifact; reproduced two different ways: overlapping a Dock=Top
        // sibling of the AutoScroll panel by ~70px, and, once that sibling was structurally
        // separated out, still overlapping the Dock=Left selector by ~157px). WireServiceList
        // instead sizes/positions each box explicitly with Anchor=Top|Left|Right: width
        // tracks the host so nothing ever needs horizontal scrolling, height is measured from
        // the box's own content so the AutoScroll host correctly offers vertical scrolling
        // when a box is taller than the visible area -- Dock=Fill would have clamped the box
        // to the viewport height and silently clipped any overflow instead.
        private static System.Windows.Forms.GroupBox MakeServiceGroupBox(string text, System.Drawing.Font font)
        {
            return new System.Windows.Forms.GroupBox
            {
                Text    = text,
                TabStop = false,
                Font    = font,
            };
        }

        // Measures how tall `text` needs to be to wrap within `width` at `font`, instead of
        // hand-guessing a line count per string -- accurate for these labels/checkboxes
        // because their text is fixed at construction time (never reassigned later).
        private static int MeasureWrappedHeight(string text, int width, System.Drawing.Font font, int extraPadding = 6)
        {
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
            {
                var size = g.MeasureString(text, font, Math.Max(1, width));
                return (int)Math.Ceiling(size.Height) + extraPadding;
            }
        }

        // A label that wraps instead of clipping -- for the longer explanatory sentences in
        // each provider's box, which the old fixed-630px-wide layout could leave as a single
        // un-wrapped line but the new narrower width cannot. Text is never shortened, only
        // reflowed onto more lines.
        private static System.Windows.Forms.Label MakeWrapLabel(string text, int x, int y, int width, System.Drawing.Font font)
        {
            return new System.Windows.Forms.Label
            {
                Text     = text,
                Location = new System.Drawing.Point(x, y),
                Size     = new System.Drawing.Size(width, MeasureWrappedHeight(text, width, font)),
                AutoSize = false,
                Font     = font,
                TabStop  = false,
            };
        }

        // A checkbox whose text is long enough to need wrapping (e.g. it embeds a
        // user-configured hotkey string of unpredictable length) -- AutoSize=false with a
        // measured height wraps instead of the box silently growing wider than its
        // container the way an AutoSize CheckBox would.
        private static System.Windows.Forms.CheckBox MakeWrapCheckBox(
            string text, bool @checked, int x, int y, int width,
            int tabIndex, string accessibleName, System.Drawing.Font font)
        {
            // The checkbox glyph + padding eats into the available text width.
            int height = MeasureWrappedHeight(text, Math.Max(1, width - 20), font, extraPadding: 8);
            return new System.Windows.Forms.CheckBox
            {
                Text           = text,
                Checked        = @checked,
                Location       = new System.Drawing.Point(x, y),
                Size           = new System.Drawing.Size(width, height),
                AutoSize       = false,
                TabIndex       = tabIndex,
                Font           = font,
                AccessibleName = accessibleName,
            };
        }

        // The read-only status TextBox every provider box shows beside its Test/Update
        // button -- wraps to a couple of lines instead of clipping the runtime status/error
        // text (unpredictable length, reassigned repeatedly) the old fixed 500x18 single-line
        // box could not show in full. Height is a fixed generous allowance (not measured,
        // since the text changes after construction) matching the same approach used for
        // OptionsDlg's Basic-tab label9.
        private static System.Windows.Forms.TextBox MakeStatusBox(
            string text, int x, int y, int tabIndex, string accessibleName, System.Drawing.Font font)
        {
            return new System.Windows.Forms.TextBox
            {
                Text           = text,
                Location       = new System.Drawing.Point(x, y),
                Size           = new System.Drawing.Size(ServiceDetailContentWidth - x, 36),
                Multiline      = true,
                WordWrap       = true,
                Font           = font,
                ReadOnly       = true,
                BorderStyle    = System.Windows.Forms.BorderStyle.None,
                BackColor      = System.Drawing.SystemColors.Control,
                TabStop        = true,
                TabIndex       = tabIndex,
                AccessibleName = accessibleName,
            };
        }

        private string QrzStatusText()
        {
            var m = ctrl.lookupManager;
            if (m == null || !m.Qrz.IsEnabled) return "QRZ lookup disabled.";
            if (!string.IsNullOrEmpty(m.Qrz.LastError)) return $"Error: {m.Qrz.LastError}";
            string auth = !string.IsNullOrEmpty(m.Qrz.AuthCallsign) ? $" ({m.Qrz.AuthCallsign})" : "";
            string lastLookup = m.Qrz.LastSuccessfulLookup.HasValue
                ? $", last lookup cached {m.Qrz.LastSuccessfulLookup.Value.ToLocalTime():g}"
                : ", no lookups cached yet";
            return $"Configured: {m.Qrz.Username}{auth}{lastLookup}";
        }

        private string LoTWStatusText()
        {
            var m = ctrl.lookupManager;
            if (m == null || !m.LoTW.IsEnabled) return "LoTW lookup disabled.";
            if (m.LoTW.UserCount == 0) return "Not downloaded yet. Click Update Now.";
            var age = m.LoTW.LastUpdate == DateTime.MinValue ? "never" : m.LoTW.LastUpdate.ToLocalTime().ToString("g");
            return $"{m.LoTW.UserCount:N0} users, last updated {age}. Downloaded weekly.";
        }

        private string ClubLogStatusText()
        {
            var m = ctrl.lookupManager;
            if (m == null) return "Not available yet.";
            if (m.ClubLog.EntityCount == 0)
            {
                return string.IsNullOrEmpty(ClubLogAppKey.Resolve())
                    ? "No application key available in this build — Club Log data unavailable."
                    : "Not downloaded yet. Click Update Now.";
            }
            var age = m.ClubLog.LastUpdate == DateTime.MinValue ? "never" : m.ClubLog.LastUpdate.ToLocalTime().ToString("g");
            string bigCty = m.ClubLog.BigCtyAliasCount == 0
                ? "Big CTY aliases not downloaded yet"
                : $"{m.ClubLog.BigCtyAliasCount:N0} Big CTY aliases, updated " +
                  (m.ClubLog.BigCtyLastUpdate == DateTime.MinValue ? "never" : m.ClubLog.BigCtyLastUpdate.ToLocalTime().ToString("g"));
            return $"{m.ClubLog.EntityCount} entities, last updated {age}; {bigCty}. Club Log downloaded daily, Big CTY weekly.";
        }

        private void SaveLookupTab()
        {
            if (_useLookupDataCb == null) return;
            ctrl.useLookupData           = _useLookupDataCb.Checked;
            ctrl.qrzEnabled              = _qrzEnabledCb?.Checked              ?? false;
            ctrl.qrzUsername             = _qrzUsernameTb?.Text                ?? "";
            ctrl.qrzPassword             = _qrzPasswordTb?.Text                ?? "";
            ctrl.qrzCacheDays            = (int)(_qrzCacheDaysNum?.Value        ?? 7);
            ctrl.qrzLookupPolicy         = (QrzLookupPolicy)(_qrzPolicyCb?.SelectedIndex ?? 0);
            ctrl.qrzMinIntervalSeconds   = (int)(_qrzIntervalNum?.Value         ?? 10);
            ctrl.qrzLogbookApiKey        = _qrzLogbookApiKeyTb?.Text.Trim()     ?? "";
            ctrl.qrzUploadEnabled        = _qrzUploadEnabledCb?.Checked         ?? false;
            ctrl.qrzUploadRealtime       = _qrzUploadRealtimeCb?.Checked        ?? false;
            ctrl.qrzLogbookAutoSyncEnabled = _qrzLogbookAutoSyncCb?.Checked      ?? false;
            ctrl.qrzLogbookRefreshDays   = (int)(_qrzLogbookRefreshDaysNum?.Value ?? 7);
            ctrl.lotwEnabled             = _lotwEnabledCb?.Checked              ?? false;
            ctrl.lotwBoostEnabled        = _lotwBoostCb?.Checked                ?? false;
            ctrl.lotwUploadEnabled       = _lotwUploadEnabledCb?.Checked        ?? true;
            ctrl.lotwLogbookUser         = _lotwLogbookUserTb?.Text.Trim()      ?? "";
            ctrl.lotwLogbookPass         = _lotwLogbookPassTb?.Text            ?? "";
            ctrl.lotwLogbookAutoSyncEnabled = _lotwLogbookAutoSyncCb?.Checked    ?? false;
            ctrl.lotwLogbookRefreshDays  = (int)(_lotwLogbookRefreshDaysNum?.Value ?? 7);
            ctrl.clubLogUploadEnabled    = _clubLogUploadEnabledCb?.Checked     ?? false;
            ctrl.clubLogUploadRealtime   = _clubLogUploadRealtimeCb?.Checked    ?? false;
            ctrl.clubLogUploadEmail      = _clubLogUploadEmailTb?.Text.Trim()   ?? "";
            ctrl.clubLogUploadPassword   = _clubLogUploadPasswordTb?.Text      ?? "";
            ctrl.clubLogUploadCallsign   = _clubLogUploadCallsignTb?.Text.Trim().ToUpperInvariant() ?? "";
            ctrl.clubLogLogbookAutoSyncEnabled = _clubLogLogbookAutoSyncCb?.Checked ?? false;
            ctrl.clubLogLogbookRefreshDays = (int)(_clubLogLogbookRefreshDaysNum?.Value ?? 7);
            ctrl.hrdLogUploadEnabled     = _hrdLogUploadEnabledCb?.Checked          ?? false;
            ctrl.hrdLogUploadRealtime    = _hrdLogUploadRealtimeCb?.Checked         ?? false;
            ctrl.hrdLogUploadCallsign    = _hrdLogUploadCallsignTb?.Text.Trim().ToUpperInvariant() ?? "";
            ctrl.hrdLogUploadCode        = _hrdLogUploadCodeTb?.Text              ?? "";
            ctrl.n3fjpUploadEnabled      = _n3fjpUploadEnabledCb?.Checked           ?? false;
            if (_n3fjpHostTb != null && _n3fjpHostTb.Text.Trim().Length > 0) ctrl.n3fjpHost = _n3fjpHostTb.Text.Trim();
            if (_n3fjpPortNum != null) ctrl.n3fjpPort = (int)_n3fjpPortNum.Value;
            ctrl.tqslStationLocation     = _tqslStationLocationTb?.Text.Trim()    ?? "";
            ctrl.fccUlsEnabled           = _fccUlsEnabledCb?.Checked           ?? false;
            ctrl.eqslUploadEnabled       = _eqslUploadEnabledCb?.Checked       ?? false;
            ctrl.eqslUploadRealtime      = _eqslUploadRealtimeCb?.Checked      ?? false;
            ctrl.eqslUsername            = _eqslUsernameTb?.Text.Trim()        ?? "";
            ctrl.eqslPassword            = _eqslPasswordTb?.Text              ?? "";
            ctrl.hamQthEnabled           = _hamQthEnabledCb?.Checked           ?? false;
            ctrl.hamQthUsername          = _hamQthUsernameTb?.Text.Trim()      ?? "";
            ctrl.hamQthPassword          = _hamQthPasswordTb?.Text            ?? "";
            ctrl.hamQthCacheDays         = (int)(_hamQthCacheDaysNum?.Value    ?? 7);
            ctrl.callsignLookupProvider  = (CallsignLookupProvider)(_callsignLookupProviderCb?.SelectedIndex ?? 0);
        }

        // ===== APPEARANCE TAB =====

        private void BuildAppearanceTab()
        {
            appearancePanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);
            int y = 8;
            const int left = 10;

            _appearanceBackColor = ctrl.Settings.ListBackColor;
            _appearanceForeColor = ctrl.Settings.ListForeColor;
            _appearanceAltRowColor = ctrl.Settings.ListAltRowColor;
            _alertForeColors = new Dictionary<WsjtxClient.CallCategory, Color?>(ctrl.Settings.AlertForeColors);
            _alertBackColors = new Dictionary<WsjtxClient.CallCategory, Color?>(ctrl.Settings.AlertBackColors);

            // Theme, text size and row spacing are for every window (AppLook.cs); the list
            // colours and list font size below are the station lists' own, as before.
            System.Windows.Forms.ComboBox Choice(string label, string accessibleName, string[] items, int selected, int tabIndex)
            {
                appearancePanel.Controls.Add(new System.Windows.Forms.Label
                {
                    Text = label, AutoSize = true, Location = new System.Drawing.Point(left, y + 3), Font = font, TabStop = false,
                });
                var combo = new System.Windows.Forms.ComboBox
                {
                    DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                    Location = new System.Drawing.Point(left + 90, y),
                    Size = new System.Drawing.Size(160, 22),
                    TabIndex = tabIndex,
                    Font = font,
                    AccessibleName = accessibleName,
                };
                combo.Items.AddRange(items);
                combo.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
                appearancePanel.Controls.Add(combo);
                y += 30;
                return combo;
            }
            appearanceThemeCombo = Choice("Theme:", "Appearance theme, all windows", AppLook.ThemeNames, ctrl.Settings.AppTheme, 0);
            appearanceThemeCombo.SelectedIndexChanged += AppearanceThemeCombo_SelectedIndexChanged;
            _appearanceTextSizeCombo = Choice("Text size:", "Text size, all windows", AppLook.TextPercentNames,
                Array.IndexOf(AppLook.TextPercents, ctrl.Settings.AppTextPercent), 1);
            _appearanceRowSpacingCombo = Choice("Row spacing:", "List row spacing", new[] { "Compact", "Comfortable" },
                ctrl.Settings.RowSpacingComfortable ? 1 : 0, 2);
            y += 4;

            appearanceBackColorButton = new System.Windows.Forms.Button
            {
                Text = "List background color...",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(200, 24),
                TabIndex = 3,
                Font = font,
                AccessibleName = "List background color",
            };
            appearanceBackColorButton.Click += AppearanceBackColorButton_Click;
            appearancePanel.Controls.Add(appearanceBackColorButton);
            y += 30;

            appearanceForeColorButton = new System.Windows.Forms.Button
            {
                Text = "List text color...",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(200, 24),
                TabIndex = 4,
                Font = font,
                AccessibleName = "List text color",
            };
            appearanceForeColorButton.Click += AppearanceForeColorButton_Click;
            appearancePanel.Controls.Add(appearanceForeColorButton);
            y += 30;

            appearanceAltRowColorButton = new System.Windows.Forms.Button
            {
                Text = "Alternating row color...",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(200, 24),
                TabIndex = 5,
                Font = font,
                AccessibleName = "Alternating row color",
            };
            appearanceAltRowColorButton.Click += AppearanceAltRowColorButton_Click;
            appearancePanel.Controls.Add(appearanceAltRowColorButton);
            y += 38;

            var fontSizeLabel = new System.Windows.Forms.Label
            {
                Text = "List font size:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            appearancePanel.Controls.Add(fontSizeLabel);

            appearanceFontSizeNumeric = new System.Windows.Forms.NumericUpDown
            {
                Location = new System.Drawing.Point(left + 90, y),
                Size = new System.Drawing.Size(60, 22),
                TabIndex = 6,
                Minimum = 8,
                Maximum = 18,
                Value = Math.Max(8, Math.Min(18, ctrl.Settings.ListFontSize)),
                Font = font,
                AccessibleName = "List font size",
            };
            appearancePanel.Controls.Add(appearanceFontSizeNumeric);
            y += 30;

            // The divider between the main window's two lists, moved from the keyboard: the
            // Logged list's share of the width. 0 leaves it at its usual fixed width.
            appearancePanel.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Logged list width, percent (0 = usual):", AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3), Font = font, TabStop = false,
            });
            _appearanceLoggedPercentNumeric = new System.Windows.Forms.NumericUpDown
            {
                Location = new System.Drawing.Point(left + 220, y),
                Size = new System.Drawing.Size(60, 22),
                TabIndex = 7,
                Minimum = 0,
                Maximum = 70,
                Increment = 5,
                Value = Math.Max(0, Math.Min(70, ctrl.Settings.LoggedListPercent)),
                Font = font,
                AccessibleName = "Logged list width in the main window, percent of the two lists, 0 for the usual width",
            };
            appearancePanel.Controls.Add(_appearanceLoggedPercentNumeric);
            y += 36;

            var restoreDefaultsButton = new System.Windows.Forms.Button
            {
                Text = "Restore Defaults",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(140, 24),
                TabIndex = 8,
                Font = font,
                AccessibleName = "Restore appearance defaults",
            };
            restoreDefaultsButton.Click += AppearanceRestoreDefaultsButton_Click;
            appearancePanel.Controls.Add(restoreDefaultsButton);

            var resetWindowsButton = new System.Windows.Forms.Button
            {
                Text = "Reset Window Positions",
                Location = new System.Drawing.Point(left + 150, y),
                Size = new System.Drawing.Size(170, 24),
                TabIndex = 9,
                Font = font,
                AccessibleName = "Reset remembered window positions and sizes",
            };
            resetWindowsButton.Click += (s2, e2) =>
            {
                AppLook.ForgetBounds();
                System.Windows.Forms.MessageBox.Show(this, "Windows will open at their usual place and size the next time each is opened.",
                    "Appearance", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
            };
            appearancePanel.Controls.Add(resetWindowsButton);
            y += 32;

            // How these work together, where a screen reader can read it (Tab reaches it).
            appearancePanel.Controls.Add(new System.Windows.Forms.TextBox
            {
                ReadOnly = true, Multiline = true, BorderStyle = System.Windows.Forms.BorderStyle.None,
                Location = new System.Drawing.Point(left, y), Size = new System.Drawing.Size(600, 62),
                TabIndex = 10, Font = font,
                AccessibleName = "About these settings",
                Text = "Theme and text size apply to every window. List font size is the size of list rows before text size is applied. " +
                       "Follow Windows uses light or dark as Windows is set. " +
                       "While Windows high contrast is on, Windows' own colors are used everywhere, and the theme, list colors and alert colors chosen here wait until it is off.",
            });
            y += 70;

            var alertSectionLabel = new System.Windows.Forms.Label
            {
                Text = "Alert category colors:",
                AutoSize = true,
                Location = new System.Drawing.Point(left, y + 3),
                Font = font,
                TabStop = false,
            };
            appearancePanel.Controls.Add(alertSectionLabel);
            y += 26;

            alertCategoryCombo = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(220, 22),
                TabIndex = 11,
                Font = font,
                AccessibleName = "Alert category",
            };
            foreach (var cat in JimmySettings.AlertCategories)
                alertCategoryCombo.Items.Add(JimmySettings.AlertCategoryLabels[cat]);
            alertCategoryCombo.SelectedIndex = 0;
            alertCategoryCombo.SelectedIndexChanged += AlertCategoryCombo_SelectedIndexChanged;
            appearancePanel.Controls.Add(alertCategoryCombo);
            y += 34;

            alertForeColorButton = new System.Windows.Forms.Button
            {
                Text = "Alert text color...",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(220, 24),
                TabIndex = 12,
                Font = font,
            };
            alertForeColorButton.Click += AlertForeColorButton_Click;
            appearancePanel.Controls.Add(alertForeColorButton);
            y += 30;

            alertBackColorButton = new System.Windows.Forms.Button
            {
                Text = "Alert background color...",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(220, 24),
                TabIndex = 13,
                Font = font,
            };
            alertBackColorButton.Click += AlertBackColorButton_Click;
            appearancePanel.Controls.Add(alertBackColorButton);
            y += 30;

            alertClearColorButton = new System.Windows.Forms.Button
            {
                Text = "Clear This Category's Colors",
                Location = new System.Drawing.Point(left, y),
                Size = new System.Drawing.Size(220, 24),
                TabIndex = 14,
                Font = font,
            };
            alertClearColorButton.Click += AlertClearColorButton_Click;
            appearancePanel.Controls.Add(alertClearColorButton);

            UpdateAlertColorAccessibleNames();
        }

        // Choosing a theme also sets the lists to that theme's own colours, as it always did; the
        // three colour buttons then change them from there. (Follow Windows: the Default ones,
        // which are shown as the Dark ones while Windows is dark.)
        private void AppearanceThemeCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            AppLook.PresetListColors((LookTheme)Math.Max(0, appearanceThemeCombo.SelectedIndex),
                out _appearanceBackColor, out _appearanceForeColor, out _appearanceAltRowColor);
        }

        private void AppearanceBackColorButton_Click(object sender, EventArgs e)
        {
            using (var dlg = new System.Windows.Forms.ColorDialog { Color = _appearanceBackColor, FullOpen = true })
                if (dlg.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                    _appearanceBackColor = dlg.Color;
        }

        private void AppearanceForeColorButton_Click(object sender, EventArgs e)
        {
            using (var dlg = new System.Windows.Forms.ColorDialog { Color = _appearanceForeColor, FullOpen = true })
                if (dlg.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                    _appearanceForeColor = dlg.Color;
        }

        private void AppearanceAltRowColorButton_Click(object sender, EventArgs e)
        {
            using (var dlg = new System.Windows.Forms.ColorDialog { Color = _appearanceAltRowColor, FullOpen = true })
                if (dlg.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                    _appearanceAltRowColor = dlg.Color;
        }

        private void AppearanceRestoreDefaultsButton_Click(object sender, EventArgs e)
        {
            _appearanceBackColor = SystemColors.Window;
            _appearanceForeColor = SystemColors.WindowText;
            _appearanceAltRowColor = Color.FromArgb(233, 233, 233);
            appearanceThemeCombo.SelectedIndex = 0;
            appearanceFontSizeNumeric.Value = 10;
            _appearanceTextSizeCombo.SelectedIndex = 0;
            _appearanceRowSpacingCombo.SelectedIndex = 0;
            _appearanceLoggedPercentNumeric.Value = 0;
        }

        private static bool ColorsEqual(Color a, Color b) => a.ToArgb() == b.ToArgb();

        private WsjtxClient.CallCategory SelectedAlertCategory()
        {
            int idx = alertCategoryCombo.SelectedIndex;
            if (idx < 0 || idx >= JimmySettings.AlertCategories.Length) idx = 0;
            return JimmySettings.AlertCategories[idx];
        }

        private void AlertCategoryCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateAlertColorAccessibleNames();
        }

        private void AlertForeColorButton_Click(object sender, EventArgs e)
        {
            var cat = SelectedAlertCategory();
            Color current = _alertForeColors.TryGetValue(cat, out var c) && c.HasValue ? c.Value : _appearanceForeColor;
            using (var dlg = new System.Windows.Forms.ColorDialog { Color = current, FullOpen = true })
                if (dlg.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                {
                    _alertForeColors[cat] = dlg.Color;
                    UpdateAlertColorAccessibleNames();
                }
        }

        private void AlertBackColorButton_Click(object sender, EventArgs e)
        {
            var cat = SelectedAlertCategory();
            Color current = _alertBackColors.TryGetValue(cat, out var c) && c.HasValue ? c.Value : _appearanceBackColor;
            using (var dlg = new System.Windows.Forms.ColorDialog { Color = current, FullOpen = true })
                if (dlg.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                {
                    _alertBackColors[cat] = dlg.Color;
                    UpdateAlertColorAccessibleNames();
                }
        }

        private void AlertClearColorButton_Click(object sender, EventArgs e)
        {
            var cat = SelectedAlertCategory();
            _alertForeColors[cat] = null;
            _alertBackColors[cat] = null;
            UpdateAlertColorAccessibleNames();
        }

        // Keeps each alert color button's AccessibleName current so JAWS/NVDA announce the
        // selected category and its color on focus -- no visual swatch needed to convey state.
        private void UpdateAlertColorAccessibleNames()
        {
            if (alertCategoryCombo == null) return;
            var cat = SelectedAlertCategory();
            string label = JimmySettings.AlertCategoryLabels[cat];
            _alertForeColors.TryGetValue(cat, out var fc);
            _alertBackColors.TryGetValue(cat, out var bc);
            alertForeColorButton.AccessibleName = $"Alert text color for {label}, currently {ColorDisplayName(fc)}";
            alertBackColorButton.AccessibleName = $"Alert background color for {label}, currently {ColorDisplayName(bc)}";
            alertClearColorButton.AccessibleName = $"Clear alert color for {label}";
        }

        private static string ColorDisplayName(Color? c)
        {
            if (!c.HasValue) return "default";
            return c.Value.IsKnownColor ? c.Value.Name : $"RGB {c.Value.R}, {c.Value.G}, {c.Value.B}";
        }

        // The station grid is stored in capitals, all of it (operator, 2026-10-09: EN34RN, as the
        // contact editor and the logbook show it) -- it used to lower-case the last two letters
        // (EN34rn), so Options and the editor disagreed. Both spell the same locator.
        private static string FormatGridSquare(string grid) => NativeEngineSettings.NormalizeGrid(grid);

        // Turns the rig model combo's selected display text ("Kenwood TS-590SG (2037)", or the
        // "(currently configured: X)" fallback for an unlisted value) back into the raw Hamlib
        // model number ctrl.Radio.RigModel/LaunchBundled expect. Falls back to the text itself
        // for anything that doesn't match either pattern, so nothing ever silently disappears --
        // matches the plain-TextBox behavior this replaced.
        // Public (not private) so JimmyTests can reach it.
        public static string ExtractRigModelId(string display)
        {
            if (string.IsNullOrEmpty(display)) return display;
            var m = System.Text.RegularExpressions.Regex.Match(display, @"\((\d+)\)\s*$");
            if (m.Success) return m.Groups[1].Value;
            m = System.Text.RegularExpressions.Regex.Match(display, @"^\(currently configured:\s*(.+)\)$");
            return m.Success ? m.Groups[1].Value : display;
        }

        private void SaveAppearanceTab()
        {
            if (appearanceFontSizeNumeric == null) return;
            ctrl.Settings.ListBackColor = _appearanceBackColor;
            ctrl.Settings.ListForeColor = _appearanceForeColor;
            ctrl.Settings.ListAltRowColor = _appearanceAltRowColor;
            ctrl.Settings.ListFontSize = (int)appearanceFontSizeNumeric.Value;
            ctrl.Settings.AppTheme = Math.Max(0, appearanceThemeCombo.SelectedIndex);
            ctrl.Settings.AppTextPercent = AppLook.TextPercents[Math.Max(0, _appearanceTextSizeCombo.SelectedIndex)];
            ctrl.Settings.RowSpacingComfortable = _appearanceRowSpacingCombo.SelectedIndex == 1;
            int logged = (int)_appearanceLoggedPercentNumeric.Value;
            ctrl.Settings.LoggedListPercent = logged <= 0 ? 0 : Math.Max(15, logged);

            foreach (var cat in JimmySettings.AlertCategories)
            {
                ctrl.Settings.AlertForeColors[cat] = _alertForeColors.TryGetValue(cat, out var fc) ? fc : null;
                ctrl.Settings.AlertBackColors[cat] = _alertBackColors.TryGetValue(cat, out var bc) ? bc : null;
            }
        }

        // ===== PROFILES TAB =====
        //
        // Item 7, 2026-08-24 (operator request, clarified 2026-08-24): a real MenuStrip was
        // tried first and abandoned -- live JAWS testing showed tapping Alt/Alt+F10 stopped
        // reliably reaching it (Windows' own window system menu responded instead), on top of
        // every natural mnemonic letter already colliding with an existing global hotkey. This
        // category lives in the SAME already-JAWS/NVDA-verified _categoryListBox navigation
        // every other Options category already uses (see WireCategoryList's own comment) --
        // "things stay consistent" per the operator's own explicit choice -- and needs no change
        // to the main window's layout, Alt-key handling, or MinimumSize/ResetWindowSize math.
        // No Save*Tab()/pending-state pair the way most other categories have: Save/Load/Delete
        // each act immediately when clicked (Controller.cs's own SaveProfileAs_Click/
        // LoadProfile_Click/DeleteProfile_Click, unchanged from the abandoned menu -- only how
        // they're reached changed), matching how they always worked and how Load's own restart
        // can't sensibly wait for this dialog's OK button anyway.
        private void BuildProfilesTab()
        {
            profilesPanel.Controls.Clear();

            var font = new System.Drawing.Font("Microsoft Sans Serif", 8.25F);

            var instrBox = new System.Windows.Forms.TextBox
            {
                ReadOnly = true,
                Multiline = true,
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                BackColor = profilesPanel.BackColor,
                ForeColor = System.Drawing.SystemColors.ControlText,
                Location = new System.Drawing.Point(8, 8),
                Size = new System.Drawing.Size(560, 50),
                Text = "A profile is a complete, saved copy of every Jimmy setting. Save the " +
                    "current configuration under a name, then load it back (or a different " +
                    "one) at any time -- loading reopens the window with that profile's " +
                    "settings (the radio stays connected); it never merges into the current session.",
                TabStop = false,
                Font = font,
            };
            profilesPanel.Controls.Add(instrBox);

            // Operator feedback (2026-08-24): after loading a profile there was "no way to tell
            // what profile is loaded" short of re-opening Load Profile's own picker. This label
            // answers that directly and at a glance; Load Profile's picker also now marks and
            // preselects the active entry in its own list for the same reason.
            var activeLabel = new System.Windows.Forms.Label
            {
                Text = $"Active profile: {Controller.ActiveProfileDisplayName()}",
                AccessibleName = "Active profile",
                Location = new System.Drawing.Point(8, 62),
                Size = new System.Drawing.Size(560, 18),
                Font = new System.Drawing.Font(font, System.Drawing.FontStyle.Bold),
                TabStop = false,
            };
            profilesPanel.Controls.Add(activeLabel);

            var saveButton = new System.Windows.Forms.Button
            {
                Text = "Save Current Configuration As Profile...",
                AccessibleName = "Save current configuration as profile",
                Location = new System.Drawing.Point(8, 88),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 0,
                Font = font,
            };
            saveButton.Click += (s, e) => ctrl.SaveProfileAs_Click();
            profilesPanel.Controls.Add(saveButton);

            // 2.0.64: default checked = today's behaviour (the current profile's settings are
            // flushed to its .ini before the switch). Unchecked lets the operator try changes in
            // this session and load another profile WITHOUT baking those changes into the profile
            // being left. Safe shutdown (engine halt, upload cleanup) happens either way.
            var saveFirstCheckBox = new System.Windows.Forms.CheckBox
            {
                Text           = "Save current configuration first",
                AccessibleName = "Save current configuration first",
                AutoSize       = true,
                Location       = new System.Drawing.Point(8, 122),
                TabIndex       = 1,
                Checked        = Controller.ProfileSaveFirst,
                Font           = font,
            };
            saveFirstCheckBox.CheckedChanged += (s, e) => Controller.ProfileSaveFirst = saveFirstCheckBox.Checked;
            profilesPanel.Controls.Add(saveFirstCheckBox);

            var loadButton = new System.Windows.Forms.Button
            {
                Text = "Load Profile...",
                AccessibleName = "Load profile",
                Location = new System.Drawing.Point(8, 146),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 2,
                Font = font,
            };
            loadButton.Click += (s, e) => ctrl.LoadProfile_Click(saveFirstCheckBox.Checked);
            profilesPanel.Controls.Add(loadButton);

            var deleteButton = new System.Windows.Forms.Button
            {
                Text = "Delete Profile...",
                AccessibleName = "Delete profile",
                Location = new System.Drawing.Point(8, 180),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 3,
                Font = font,
            };
            deleteButton.Click += (s, e) => ctrl.DeleteProfile_Click();
            profilesPanel.Controls.Add(deleteButton);

            // Customization package (CustomizationPackage, 2026-10-01): wording, notifications,
            // sounds and optionally hotkeys and list display, to and from one file -- never radio,
            // audio, station, logins or windows.
            var exportButton = new System.Windows.Forms.Button
            {
                Text = "Export Customizations...",
                AccessibleName = "Export customizations",
                Location = new System.Drawing.Point(8, 222),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 4,
                Font = font,
            };
            exportButton.Click += (s, e) => ctrl.ExportCustomizations_Click();
            profilesPanel.Controls.Add(exportButton);

            var importButton = new System.Windows.Forms.Button
            {
                Text = "Import Customizations...",
                AccessibleName = "Import customizations",
                Location = new System.Drawing.Point(8, 256),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 5,
                Font = font,
            };
            importButton.Click += (s, e) => ctrl.ImportCustomizations_Click();
            profilesPanel.Controls.Add(importButton);

            // Undo an import (2026-10-02): puts back the settings from just before an import.
            var undoImportButton = new System.Windows.Forms.Button
            {
                Text = "Undo an Import...",
                AccessibleName = "Undo an import",
                Location = new System.Drawing.Point(8, 290),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 6,
                Font = font,
            };
            undoImportButton.Click += (s, e) => ctrl.UndoImport_Click();
            profilesPanel.Controls.Add(undoImportButton);

            // Moving Jimmy Next to another computer (ComputerMove, 2026-10-02): everything,
            // logins and the logbook included; radio settings only when asked.
            var exportAllButton = new System.Windows.Forms.Button
            {
                Text = "Export Everything (for another computer)...",
                AccessibleName = "Export everything for another computer",
                Location = new System.Drawing.Point(8, 332),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 7,
                Font = font,
            };
            exportAllButton.Click += (s, e) => ctrl.ExportEverything_Click();
            profilesPanel.Controls.Add(exportAllButton);

            var importAllButton = new System.Windows.Forms.Button
            {
                Text = "Import Everything...",
                AccessibleName = "Import everything from another computer",
                Location = new System.Drawing.Point(8, 366),
                Size = new System.Drawing.Size(280, 27),
                TabIndex = 8,
                Font = font,
            };
            importAllButton.Click += (s, e) => ctrl.ImportEverything_Click();
            profilesPanel.Controls.Add(importAllButton);

            BuildProfileLogbookGroup(font, 404);
        }

        // ── The logbook this profile keeps its contacts in (handoff 33) ──────────
        // The main logbook, or a separate one (a special event station's, say), which may be export
        // only. Choosing another reopens Jimmy Next on it. Keyboard: the logbook list, then Use for
        // This Profile, New Logbook, and the Export only box for the logbook selected in the list.
        private void BuildProfileLogbookGroup(System.Drawing.Font font, int y)
        {
            var group = new System.Windows.Forms.GroupBox
            {
                Text = "Logbook", Location = new System.Drawing.Point(8, y), Size = new System.Drawing.Size(560, 176),
                Font = font, TabIndex = 9,
            };
            profilesPanel.Controls.Add(group);
            var current = new System.Windows.Forms.TextBox
            {
                ReadOnly = true, BorderStyle = System.Windows.Forms.BorderStyle.None, BackColor = profilesPanel.BackColor,
                Location = new System.Drawing.Point(10, 20), Size = new System.Drawing.Size(540, 18), Font = font, TabIndex = 0,
                AccessibleName = "Logbook in use",
                Text = $"In use: {LogbookBooks.Active.Name}{(LogbookBooks.Active.ExportOnly ? ", export only" : "")}.",
            };
            group.Controls.Add(current);
            group.Controls.Add(new System.Windows.Forms.Label
            {
                Text = "Logbook for this profile:", AutoSize = true, Location = new System.Drawing.Point(10, 47), Font = font, TabStop = false,
            });
            var list = new System.Windows.Forms.ComboBox
            {
                DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                Location = new System.Drawing.Point(160, 44), Size = new System.Drawing.Size(250, 22), Font = font, TabIndex = 1,
                AccessibleName = "Logbook for this profile",
            };
            group.Controls.Add(list);
            var useButton = new System.Windows.Forms.Button
            {
                Text = "Use for This Profile", Location = new System.Drawing.Point(160, 74), Size = new System.Drawing.Size(150, 26),
                Font = font, TabIndex = 2, AccessibleName = "Use this logbook for this profile",
            };
            group.Controls.Add(useButton);
            var newButton = new System.Windows.Forms.Button
            {
                Text = "New Logbook...", Location = new System.Drawing.Point(320, 74), Size = new System.Drawing.Size(120, 26),
                Font = font, TabIndex = 3, AccessibleName = "New logbook",
            };
            group.Controls.Add(newButton);
            var exportOnly = new System.Windows.Forms.CheckBox
            {
                Text = "Export only: no uploads or downloads for this logbook", AutoSize = true,
                Location = new System.Drawing.Point(10, 108), Font = font, TabIndex = 4,
                AccessibleName = "Export only, no uploads or downloads, for the logbook selected",
            };
            group.Controls.Add(exportOnly);
            group.Controls.Add(new System.Windows.Forms.TextBox
            {
                ReadOnly = true, Multiline = true, BorderStyle = System.Windows.Forms.BorderStyle.None, BackColor = profilesPanel.BackColor,
                Location = new System.Drawing.Point(10, 132), Size = new System.Drawing.Size(540, 40), Font = font, TabIndex = 5,
                AccessibleName = "About logbooks",
                Text = "A separate logbook has its own contacts and its own worked-before. A new one starts empty and export only. " +
                       "Profiles can share a logbook. Deleting a profile never deletes a logbook.",
            });

            bool filling = false;
            void Fill(string select)
            {
                filling = true;
                var books = LogbookBooks.All();
                list.Items.Clear();
                foreach (var b in books) list.Items.Add(b.Name);
                int i = books.FindIndex(b => string.Equals(b.Id, select, System.StringComparison.OrdinalIgnoreCase));
                list.SelectedIndex = i < 0 ? 0 : i;
                list.Tag = books;
                filling = false;
                ShowSelected();
            }
            LogbookBooks.Book Selected() =>
                list.Tag is System.Collections.Generic.List<LogbookBooks.Book> books && list.SelectedIndex >= 0 ? books[list.SelectedIndex] : null;
            void ShowSelected()
            {
                var b = Selected();
                filling = true;
                exportOnly.Checked = b != null && b.ExportOnly;
                exportOnly.Enabled = b != null && b.Id.Length > 0;   // the main logbook's uploads are set in Options, as always
                filling = false;
            }
            list.SelectedIndexChanged += (s2, e2) => { if (!filling) ShowSelected(); };
            exportOnly.CheckedChanged += (s2, e2) =>
            {
                if (filling) return;
                var b = Selected();
                if (b == null || b.Id.Length == 0) return;
                LogbookBooks.SetExportOnly(b.Id, exportOnly.Checked);
                if (string.Equals(b.Id, LogbookBooks.ActiveId, System.StringComparison.OrdinalIgnoreCase))
                    current.Text = $"In use: {b.Name}{(exportOnly.Checked ? ", export only" : "")}.";
                Fill(b.Id);
            };
            newButton.Click += (s2, e2) =>
            {
                using (var prompt = new TextPromptDlg("New Logbook", "Name for the new logbook (for example K4B 2026):", "", "New logbook name"))
                {
                    if (prompt.ShowDialog(this) != System.Windows.Forms.DialogResult.OK) return;
                    try
                    {
                        var b = LogbookBooks.Create(prompt.Value);
                        Fill(b.Id);
                        System.Windows.Forms.MessageBox.Show(this, $"{b.Name} is ready: empty and export only. Press Use for This Profile to log into it.",
                            "New Logbook", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                        list.Focus();
                    }
                    catch (System.Exception ex)
                    {
                        System.Windows.Forms.MessageBox.Show(this, "The logbook was not made. " + ex.Message, "New Logbook",
                            System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
                    }
                }
            };
            useButton.Click += (s2, e2) =>
            {
                var b = Selected();
                if (b == null) return;
                if (string.Equals(b.Id, LogbookBooks.ActiveId, System.StringComparison.OrdinalIgnoreCase))
                {
                    System.Windows.Forms.MessageBox.Show(this, $"This profile already uses {b.Name}.", "Logbook",
                        System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
                    return;
                }
                ctrl.UseLogbookForThisProfile(b.Id, this);
            };
            Fill(LogbookBooks.ActiveId);
        }

        // Tests QRZ.com login (username/password) as before, and -- if a Logbook API key
        // is entered -- also validates that key (via a side-effect-free STATUS call), so a
        // bad key is caught here instead of only surfacing later as an upload/download
        // error. Skips the key check entirely when the field is blank.
        private async void QrzTestBtn_Click(object sender, EventArgs e)
        {
            if (ctrl.lookupManager == null) return;
            ctrl.lookupManager.Qrz.Configure(
                true,
                _qrzUsernameTb?.Text ?? "",
                _qrzPasswordTb?.Text ?? "",
                (int)(_qrzCacheDaysNum?.Value ?? 7));
            _qrzTestBtn.Enabled  = false;
            _qrzStatusLbl.Text   = "Testing login…";

            bool loginOk = await ctrl.lookupManager.TestQrzAsync();

            string loginResult;
            if (loginOk)
            {
                string callsign = ctrl.lookupManager.Qrz.AuthCallsign;
                loginResult = string.IsNullOrEmpty(callsign)
                    ? "Login successful!"
                    : $"Login successful — authenticated as {callsign}";
            }
            else
            {
                loginResult = $"Login error: {ctrl.lookupManager.Qrz.LastError}";
            }

            string apiKey = _qrzLogbookApiKeyTb?.Text.Trim() ?? "";
            string keyResult = null;
            if (!string.IsNullOrEmpty(apiKey))
            {
                if (!IsDisposed) _qrzStatusLbl.Text = "Testing login… Testing Logbook API key…";
                // Nexus's own STATUS check through the engine (2026-12-17), as the Test key button.
                string keyError = null;
                bool keyOk = await System.Threading.Tasks.Task.Run(() =>
                    new ExternalDataClient().TestQrzLogbook(apiKey, out _, out _, out keyError));
                keyResult = keyOk
                    ? "Logbook API key valid."
                    : $"Logbook API key error: {keyError}";
            }

            if (!IsDisposed)
            {
                _qrzStatusLbl.Text = keyResult == null ? loginResult : $"{loginResult}  {keyResult}";
                _qrzTestBtn.Enabled = true;
                _qrzStatusLbl.Focus();
            }
        }

        private async void LoTWUpdateBtn_Click(object sender, EventArgs e)
        {
            if (ctrl.lookupManager == null) return;
            _lotwUpdateBtn.Enabled = false;
            _lotwStatusLbl.Text   = "Downloading…";
            bool ok = await ctrl.lookupManager.LoTW.RefreshAsync();
            if (!IsDisposed)
            {
                _lotwStatusLbl.Text   = ok ? LoTWStatusText() : $"Error: {ctrl.lookupManager.LoTW.LastError}";
                _lotwUpdateBtn.Enabled = true;
                _lotwStatusLbl.Focus();
            }
        }

        private async void ClubLogUpdateBtn_Click(object sender, EventArgs e)
        {
            if (ctrl.lookupManager == null) return;
            ctrl.lookupManager.ClubLog.Configure(true, ClubLogAppKey.Resolve());
            _clubLogUpdateBtn.Enabled = false;
            _clubLogStatusLbl.Text   = "Downloading…";
            // Refresh both files -- clublog_cty.xml (Name/Adif/Continent/Deleted) and
            // the Big CTY alias/exception data (actual callsign->entity resolution).
            // LastError is shared by both calls on the same provider instance, so
            // capture each one immediately -- the second call's success would
            // otherwise clear the first call's failure message before it's read.
            bool okClubLog = await ctrl.lookupManager.ClubLog.RefreshAsync();
            string clubLogError = ctrl.lookupManager.ClubLog.LastError;
            bool okBigCty = await ctrl.lookupManager.ClubLog.RefreshBigCtyAsync();
            string bigCtyError = ctrl.lookupManager.ClubLog.LastError;
            if (!IsDisposed)
            {
                _clubLogStatusLbl.Text = (okClubLog && okBigCty)
                    ? ClubLogStatusText()
                    : $"Error: {(!okClubLog ? clubLogError : bigCtyError)}";
                _clubLogUpdateBtn.Enabled = true;
                _clubLogStatusLbl.Focus();
            }
        }

        private string FccUlsStatusText()
        {
            var m = ctrl.lookupManager;
            if (m == null || !m.FccUls.IsEnabled) return "FCC ULS lookup disabled.";
            if (!string.IsNullOrEmpty(m.FccUls.LastError)) return $"Error: {m.FccUls.LastError}";
            if (m.FccUls.RecordCount == 0) return "Not downloaded yet. Click Update Now.";
            var age = m.FccUls.LastUpdate == DateTime.MinValue ? "never" : m.FccUls.LastUpdate.ToLocalTime().ToString("g");
            return $"{m.FccUls.RecordCount:N0} callsigns, last updated {age}. Downloaded weekly.";
        }

        private async void FccUlsUpdateBtn_Click(object sender, EventArgs e)
        {
            if (ctrl.lookupManager == null) return;
            ctrl.lookupManager.FccUls.Configure(true);
            _fccUlsUpdateBtn.Enabled = false;
            _fccUlsStatusLbl.Text    = "Downloading (~170MB, may take a minute)…";
            bool ok = await ctrl.lookupManager.FccUls.RefreshAsync();
            if (!IsDisposed)
            {
                _fccUlsStatusLbl.Text    = ok ? FccUlsStatusText() : $"Error: {ctrl.lookupManager.FccUls.LastError}";
                _fccUlsUpdateBtn.Enabled = true;
                _fccUlsStatusLbl.Focus();
            }
        }
    }
}
