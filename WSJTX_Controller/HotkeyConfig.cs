using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace WSJTX_Controller
{
    public enum HotkeyAction
    {
        // General Commands
        Options,
        Help,
        UpdateCheck,
        CallCqMode,
        CallCqOptions,
        ListenMode,
        EnableTx,
        HaltTx,
        NextCall,
        ManualCall,
        DeleteAllCalls,
        TxPeriod,
        TuneMode,
        // 2026-09-29: start the radio's own automatic antenna tuner (Kenwood so far).
        AntennaTuner,
        AudioUp,
        AudioDown,
        PowerSwr,
        BandUp,
        BandDown,
        ToggleMode,
        // 2026-09-26: traditional FT8 DXpedition Hound on/off (session only -- see WsjtxClient.ToggleHound).
        ToggleHound,
        // 2026-12-22: a menu of every protocol (FT8, FT4, FT2, WSPR); Alt+M still cycles the FT modes.
        ProtocolMenu,
        // 2026-12-29: the Radio window -- the radio's status and settings.
        OpenRadioWindow,
        // Frequency Control
        AnnounceFreq,
        TxFreqUp,
        TxFreqDown,
        RxFreqUp,
        RxFreqDown,
        TxFromRx,
        RxFromTx,
        SetTxFreq,
        OpenRxTxFreqControls,
        PSKReporter,
        Prompts,
        UploadLotw,
        SortOrder,
        RowOrder,
        AnalyzeSlot,
        ReportSlotAnalysis,
        NotificationHistory,
        ClockStatus,
        LookupStation,
        OpenLogbook,
        AddManualQso,
        OpenOtaSpots,
        // Nexus contesting foundation, phase 6.
        OpenContesting,
        ResetWindowSize,
        // Accessibility Navigation
        NavStatus,
        NavCallList,
        NavPendingCount,
        NavLoggedList,
        NavLoggedCount,
        NavAdvTx1,
        NavAdvTx2,
        NavAdvRaw,
        NavSpotWatch,
        // Station Watch (2.0.63).
        ToggleStationWatch,
        WorkWatchedStationNow,
        // On-demand Smart Start / Station Watch status readout (operator request, 2026-09-12):
        // both features run silently in the background, and the operator has no way to ask
        // "is one of these actually doing anything right now?" without waiting for the next
        // narration. Two SEPARATE actions/hotkeys (operator feedback, same day: a combined line
        // that always mentions BOTH features reads as confusing/contradictory when only one is
        // actually being asked about) -- see WsjtxClient.StationWatch.cs's ReportSmartStartStatus/
        // ReportStationWatchStatus.
        SmartStartStatus,
        StationWatchStatus,
        // The Smart Mode stations window (operator, 2026-10-04). No default key.
        OpenSmartModeWindow,
        // Prepare Station moved the radio; the operator has tuned and is ready for the station
        // to go onto Smart Mode (operator, 2026-10-13; WsjtxClient.Spots.cs).
        PreparedStationReady,
        // Who Hears Me's Start fresh (2026-11-09): count only reports of your signal from now
        // on -- after an antenna change, say. No default key.
        WhoHearsMeStartFresh,
        // Short or long path to the selected station and which way to beam, from Nexus's own
        // path model (2026-11-09). No default key.
        PathToStation,
        // Nexus 1.24 (2026-11-12): turn transmit back on after Nexus turned it off because the
        // radio stopped answering CAT -- Nexus's own TX On. Ctrl+Shift+E, beside Alt+E.
        TransmitOn,
        // Nexus 1.24 (2026-11-12): Best times to work the selected station. No default key.
        BestTimes,
        // Chat window keys (2026-12-24): live only in the chat window.
        ChatFocusBand,
        ChatFocusGoTo,
        ChatFocusTone,
        ChatFocusReading,
        ChatFocusSpeak,
        ChatList1,
        ChatList4,
        ChatFocusMessage,
        ChatSend,
        ChatStopSend,
        ChatClear,
        ChatClose,
        ChatFocusSpeed,
        ChatList2,
        ChatList3,
        ChatCallCq,
        ChatHeartbeat,
        ChatInbox,
        ChatSavedMessages,
        ChatReplyYes,
        ChatReplyNo,
        // Chat window macros (2026-12-25): Shift+F1 to Shift+F8, and the macro set box.
        ChatMacro1,
        ChatMacro2,
        ChatMacro3,
        ChatMacro4,
        ChatMacro5,
        ChatMacro6,
        ChatMacro7,
        ChatMacro8,
        ChatFocusMacroSet,
        ChatFocusCwDecoder,
        ChatEndConversation,
        // WSPR window keys (2026-12-24): live only in the WSPR window.
        WsprFocusBand,
        WsprFocusFrequency,
        WsprFocusBeacon,
        WsprFocusHeard,
        WsprFocusHeardMe,
        WsprCheckNow,
        WsprClose,
    }

    // The window a hotkey works in. Keys of different windows may share a key.
    public enum HotkeyWindow { Main, Chat, Wspr, Radio }

    public class HotkeyConfig
    {
        private const string IniSection = "Hotkeys";

        private readonly Dictionary<HotkeyAction, Keys> _keys = new Dictionary<HotkeyAction, Keys>();

        public static readonly Dictionary<HotkeyAction, Keys> Defaults = new Dictionary<HotkeyAction, Keys>
        {
            [HotkeyAction.Options]         = Keys.Alt | Keys.O,
            [HotkeyAction.Help]            = Keys.Alt | Keys.K,
            [HotkeyAction.UpdateCheck]     = Keys.F4,
            [HotkeyAction.CallCqMode]      = Keys.Alt | Keys.C,
            // Requested 2026-08-21: the "Call CQ options..." button (directed CQ / CQ DX only /
            // CQ and CQ DX -- what CallCqMode/Alt+C actually calls CQ WITH) had no hotkey of its
            // own at all, easy to confuse with Alt+C itself given the name overlap. Alt+B is
            // free of conflicts with every other default above.
            [HotkeyAction.CallCqOptions]   = Keys.Alt | Keys.B,
            [HotkeyAction.ListenMode]      = Keys.Alt | Keys.L,
            [HotkeyAction.EnableTx]        = Keys.Alt | Keys.E,
            [HotkeyAction.HaltTx]          = Keys.Alt | Keys.H,
            [HotkeyAction.NextCall]        = Keys.Alt | Keys.N,
            [HotkeyAction.ManualCall]      = Keys.Alt | Keys.J,
            [HotkeyAction.DeleteAllCalls]  = Keys.Alt | Keys.D,
            [HotkeyAction.TxPeriod]        = Keys.Alt | Keys.F,
            [HotkeyAction.TuneMode]        = Keys.Alt | Keys.T,
            [HotkeyAction.AntennaTuner]    = Keys.Alt | Keys.Shift | Keys.T,
            [HotkeyAction.AudioUp]         = Keys.F12,
            [HotkeyAction.AudioDown]       = Keys.F11,
            [HotkeyAction.PowerSwr]        = Keys.Alt | Keys.Q,
            [HotkeyAction.BandUp]          = Keys.Alt | Keys.PageUp,
            [HotkeyAction.BandDown]        = Keys.Alt | Keys.PageDown,
            [HotkeyAction.ToggleMode]      = Keys.Alt | Keys.M,
            // 2026-09-26: Ctrl+Shift+D ("DXpedition") -- free of every default here; NewerActions
            // below keeps an upgrading operator's existing binding of it.
            [HotkeyAction.ToggleHound]     = Keys.Control | Keys.Shift | Keys.D,
            // 2026-12-22: Alt+Shift+M, beside Alt+M -- free of every default here; NewerActions
            // keeps an upgrading operator's existing binding of it.
            [HotkeyAction.ProtocolMenu]    = Keys.Alt | Keys.Shift | Keys.M,
            // Frequency Control -- accessible equivalents of dragging the waterfall markers.
            // No arrow keys (screen readers own those) and no F10 (menu bar / Shift+F10 context
            // menu). The F11/F12 family pairs with those two keys already being audio level
            // down/up: F12 = up / transmit side, F11 = down / receive side; Shift nudges Tx,
            // Ctrl+Shift nudges Rx, Ctrl snaps one marker to the other. Alt+V / Alt+W were the
            // last two free Alt-letters. None of these collide with a Windows or JAWS/NVDA key.
            [HotkeyAction.OpenRadioWindow] = Keys.Control | Keys.R,
            [HotkeyAction.AnnounceFreq]    = Keys.Alt | Keys.V,
            [HotkeyAction.TxFreqUp]        = Keys.Shift | Keys.F12,
            [HotkeyAction.TxFreqDown]      = Keys.Shift | Keys.F11,
            [HotkeyAction.RxFreqUp]        = Keys.Control | Keys.Shift | Keys.F12,
            [HotkeyAction.RxFreqDown]      = Keys.Control | Keys.Shift | Keys.F11,
            [HotkeyAction.TxFromRx]        = Keys.Control | Keys.F12,
            [HotkeyAction.RxFromTx]        = Keys.Control | Keys.F11,
            [HotkeyAction.SetTxFreq]       = Keys.Alt | Keys.W,
            // Requested 2026-09-10 (item 3): a discoverable, non-hotkey way into the RX/TX audio-
            // frequency commands. No default key -- the operator assigns one under Options >
            // Hotkeys if wanted; the Options > Transmit button is the primary entry point.
            [HotkeyAction.OpenRxTxFreqControls] = Keys.None,
            [HotkeyAction.PSKReporter]     = Keys.Alt | Keys.R,
            [HotkeyAction.Prompts]         = Keys.Alt | Keys.P,
            [HotkeyAction.UploadLotw]      = Keys.Alt | Keys.U,
            [HotkeyAction.SortOrder]       = Keys.Alt | Keys.S,
            [HotkeyAction.RowOrder]        = Keys.Alt | Keys.I,
            [HotkeyAction.AnalyzeSlot]     = Keys.Alt | Keys.Z,
            // 2.0.58: read back the most recent transmit-slot analysis without re-running it.
            // Ctrl+Z outside an editable text control -- ProcessCmdKey deliberately lets the key
            // through to a focused TextBox/RichTextBox so normal Undo still works there.
            [HotkeyAction.ReportSlotAnalysis] = Keys.Control | Keys.Z,
            // 2.0.58: open the session Notification History window. Ctrl+Shift+H is free of
            // conflicts with every other default and with default WinForms behavior.
            [HotkeyAction.NotificationHistory] = Keys.Control | Keys.Shift | Keys.H,
            // Item 4, 2026-08-24 (operator request): on-demand clock sync status, reusing the
            // exact same timeOffset/_clockWasAcceptable state the automatic ClockOutOfSync/
            // ClockSynced notifications already track (WsjtxClient.BandAudio.cs's own
            // CalcAvgTimeOffset) -- Alt+Y is free of conflicts with every other default above.
            [HotkeyAction.ClockStatus]     = Keys.Alt | Keys.Y,
            [HotkeyAction.LookupStation]   = Keys.None,
            [HotkeyAction.OpenLogbook]     = Keys.None,
            [HotkeyAction.AddManualQso]    = Keys.None,
            [HotkeyAction.OpenOtaSpots]    = Keys.Alt | Keys.G,
            // Unbound by default (same as OpenLogbook/AddManualQso) -- no free default combo
            // identified without risking a conflict; the operator binds it via Options > Hotkeys.
            [HotkeyAction.OpenContesting]  = Keys.None,
            [HotkeyAction.ResetWindowSize] = Keys.Control | Keys.Shift | Keys.R,
            [HotkeyAction.NavStatus]       = Keys.Control | Keys.S,
            [HotkeyAction.NavCallList]     = Keys.Control | Keys.W,
            [HotkeyAction.NavPendingCount] = Keys.Control | Keys.P,
            [HotkeyAction.NavLoggedList]   = Keys.Control | Keys.A,
            [HotkeyAction.NavLoggedCount]  = Keys.Control | Keys.T,
            // Ctrl+1/2/3 are free of conflicts with all existing defaults
            [HotkeyAction.NavAdvTx1]       = Keys.Control | Keys.D1,
            [HotkeyAction.NavAdvTx2]       = Keys.Control | Keys.D2,
            [HotkeyAction.NavAdvRaw]       = Keys.Control | Keys.D3,
            [HotkeyAction.NavSpotWatch]    = Keys.Control | Keys.D4,
            // Station Watch (2.0.63) -- Codex conflict audit confirmed both free of collisions
            // with every default above.
            [HotkeyAction.ToggleStationWatch]     = Keys.Control | Keys.Shift | Keys.W,
            [HotkeyAction.WorkWatchedStationNow]  = Keys.Control | Keys.Shift | Keys.Return,
            // No default key (operator request, 2026-09-12) -- the operator assigns one under
            // Options > Hotkeys if wanted, same as OpenRxTxFreqControls above.
            [HotkeyAction.SmartStartStatus]       = Keys.None,
            [HotkeyAction.OpenSmartModeWindow]    = Keys.None,
            [HotkeyAction.StationWatchStatus]     = Keys.None,
            // Beside Alt+Shift+T, the tune key it follows.
            [HotkeyAction.PreparedStationReady]   = Keys.Alt | Keys.Shift | Keys.P,
            [HotkeyAction.WhoHearsMeStartFresh]   = Keys.None,
            [HotkeyAction.PathToStation]          = Keys.None,
            [HotkeyAction.TransmitOn]             = Keys.Control | Keys.Shift | Keys.E,
            [HotkeyAction.BestTimes]              = Keys.None,
            // Chat and WSPR window keys (2026-12-24): clear of every main-window key that also
            // works in those windows (WorksInProtocolWindows).
            [HotkeyAction.ChatFocusBand] = Keys.Alt | Keys.Shift | Keys.B,
            [HotkeyAction.ChatFocusGoTo] = Keys.Alt | Keys.V,
            [HotkeyAction.ChatFocusTone] = Keys.Alt | Keys.W,
            [HotkeyAction.ChatFocusReading] = Keys.Alt | Keys.Shift | Keys.R,
            [HotkeyAction.ChatFocusSpeak] = Keys.Alt | Keys.Shift | Keys.K,
            [HotkeyAction.ChatList1] = Keys.Control | Keys.D1,
            [HotkeyAction.ChatList4] = Keys.Control | Keys.D4,
            [HotkeyAction.ChatFocusMessage] = Keys.Alt | Keys.J,
            [HotkeyAction.ChatSend] = Keys.Alt | Keys.E,
            [HotkeyAction.ChatStopSend] = Keys.Alt | Keys.L,
            [HotkeyAction.ChatClear] = Keys.Alt | Keys.D,
            [HotkeyAction.ChatClose] = Keys.None,
            [HotkeyAction.ChatFocusSpeed] = Keys.Alt | Keys.Shift | Keys.F,
            [HotkeyAction.ChatList2] = Keys.Control | Keys.D2,
            [HotkeyAction.ChatList3] = Keys.Control | Keys.D3,
            [HotkeyAction.ChatCallCq] = Keys.Alt | Keys.C,
            [HotkeyAction.ChatHeartbeat] = Keys.Alt | Keys.Shift | Keys.H,
            [HotkeyAction.ChatInbox] = Keys.Alt | Keys.Shift | Keys.I,
            [HotkeyAction.ChatSavedMessages] = Keys.Alt | Keys.Shift | Keys.S,
            [HotkeyAction.ChatReplyYes] = Keys.Control | Keys.Y,
            [HotkeyAction.ChatReplyNo] = Keys.Control | Keys.N,
            [HotkeyAction.ChatMacro1] = Keys.Shift | Keys.F1,
            [HotkeyAction.ChatMacro2] = Keys.Shift | Keys.F2,
            [HotkeyAction.ChatMacro3] = Keys.Shift | Keys.F3,
            [HotkeyAction.ChatMacro4] = Keys.Shift | Keys.F4,
            [HotkeyAction.ChatMacro5] = Keys.Shift | Keys.F5,
            [HotkeyAction.ChatMacro6] = Keys.Shift | Keys.F6,
            [HotkeyAction.ChatMacro7] = Keys.Shift | Keys.F7,
            [HotkeyAction.ChatMacro8] = Keys.Shift | Keys.F8,
            [HotkeyAction.ChatFocusMacroSet] = Keys.None,
            [HotkeyAction.ChatFocusCwDecoder] = Keys.None,
            [HotkeyAction.ChatEndConversation] = Keys.None,
            [HotkeyAction.WsprFocusBand] = Keys.Alt | Keys.Shift | Keys.B,
            [HotkeyAction.WsprFocusFrequency] = Keys.Alt | Keys.V,
            [HotkeyAction.WsprFocusBeacon] = Keys.Alt | Keys.E,
            [HotkeyAction.WsprFocusHeard] = Keys.Control | Keys.D1,
            [HotkeyAction.WsprFocusHeardMe] = Keys.Control | Keys.D2,
            [HotkeyAction.WsprCheckNow] = Keys.Alt | Keys.Shift | Keys.C,
            [HotkeyAction.WsprClose] = Keys.None,
        };

        public static readonly Dictionary<HotkeyAction, string> DisplayNames = new Dictionary<HotkeyAction, string>
        {
            [HotkeyAction.Options]         = "Options",
            [HotkeyAction.Help]            = "Help (show shortcuts)",
            [HotkeyAction.UpdateCheck]     = "Check for Update",
            [HotkeyAction.CallCqMode]      = "Start selected CQ mode",
            [HotkeyAction.CallCqOptions]   = "Call CQ Options",
            [HotkeyAction.ListenMode]      = "Listen for Calls Mode",
            [HotkeyAction.EnableTx]        = "Enable Transmit",
            [HotkeyAction.HaltTx]          = "Halt Transmit",
            [HotkeyAction.NextCall]        = "Skip to Next Call",
            [HotkeyAction.ManualCall]      = "Call Callsign Manually",
            [HotkeyAction.DeleteAllCalls]  = "Delete All Available Stations",
            [HotkeyAction.TxPeriod]        = "Toggle Transmit Period",
            [HotkeyAction.TuneMode]        = "Toggle Tune Mode",
            [HotkeyAction.AntennaTuner]    = "Start Antenna Tuner",
            [HotkeyAction.AudioUp]         = "Audio Level Up",
            [HotkeyAction.AudioDown]       = "Audio Level Down",
            [HotkeyAction.PowerSwr]        = "Quick Power / SWR Check",
            [HotkeyAction.BandUp]          = "Band Up",
            [HotkeyAction.BandDown]        = "Band Down",
            [HotkeyAction.ToggleMode]      = "Toggle Mode (FT8 / FT4 / FT2)",
            [HotkeyAction.ToggleHound]     = "Toggle Hound (FT8 DXpedition)",
            [HotkeyAction.ProtocolMenu]    = "Protocol Menu (FT, WSPR and chat modes)",
            [HotkeyAction.OpenRadioWindow] = "Open Radio",
            [HotkeyAction.AnnounceFreq]    = "Announce Rx / Tx Frequencies",
            [HotkeyAction.TxFreqUp]        = "Transmit Frequency Up",
            [HotkeyAction.TxFreqDown]      = "Transmit Frequency Down",
            [HotkeyAction.RxFreqUp]        = "Receive Frequency Up",
            [HotkeyAction.RxFreqDown]      = "Receive Frequency Down",
            [HotkeyAction.TxFromRx]        = "Set Transmit Frequency to Receive",
            [HotkeyAction.RxFromTx]        = "Set Receive Frequency to Transmit",
            [HotkeyAction.SetTxFreq]       = "Set Transmit Frequency...",
            [HotkeyAction.OpenRxTxFreqControls] = "Open RX/TX Audio Frequency Controls",
            [HotkeyAction.PSKReporter]     = "Toggle PSKReporter",
            [HotkeyAction.Prompts]         = "Show Command Prompts and Hotkeys",
            [HotkeyAction.UploadLotw]      = "Upload to Logbook of the World",
            [HotkeyAction.SortOrder]       = "Sort Order Editor",
            [HotkeyAction.RowOrder]        = "Row Order Editor",
            [HotkeyAction.AnalyzeSlot]     = "Analyze Transmit Slot",
            [HotkeyAction.ReportSlotAnalysis] = "Report Transmit Slot Analysis",
            [HotkeyAction.NotificationHistory] = "Open Notification History",
            [HotkeyAction.ClockStatus]     = "Report Clock Sync Status",
            [HotkeyAction.LookupStation]   = "Lookup Selected Station",
            [HotkeyAction.OpenLogbook]     = "Open Ham Radio Center Logbook",
            [HotkeyAction.AddManualQso]    = "Add Manual QSO to Logbook",
            [HotkeyAction.OpenOtaSpots]    = "Open POTA / SOTA / DX Spots",
            [HotkeyAction.OpenContesting]  = "Open Contesting",
            [HotkeyAction.ResetWindowSize] = "Reset Window Size to Default",
            [HotkeyAction.NavStatus]       = "Focus Status Area",
            [HotkeyAction.NavCallList]     = "Focus Available Stations List",
            [HotkeyAction.NavPendingCount] = "Focus Pending Count",
            [HotkeyAction.NavLoggedList]   = "Focus Auto Logged List",
            [HotkeyAction.NavLoggedCount]  = "Focus Auto Logged Count",
            [HotkeyAction.NavAdvTx1]       = "Focus TX1 Available Stations List",
            [HotkeyAction.NavAdvTx2]       = "Focus TX2 Available Stations List",
            [HotkeyAction.NavAdvRaw]       = "Focus Raw Decodes List",
            [HotkeyAction.NavSpotWatch]    = "Focus Spot Watch List",
            [HotkeyAction.ToggleStationWatch]    = "Toggle Station Watch",
            [HotkeyAction.WorkWatchedStationNow] = "Work Watched Station Now",
            [HotkeyAction.SmartStartStatus]      = "Report Smart Mode Status",
            [HotkeyAction.OpenSmartModeWindow]   = "Open Smart Mode Stations",
            [HotkeyAction.StationWatchStatus]    = "Report Station Watch Status",
            [HotkeyAction.PreparedStationReady]  = "Prepared Station Ready",
            [HotkeyAction.WhoHearsMeStartFresh]  = "Who Hears Me Start Fresh",
            [HotkeyAction.PathToStation]         = "Path to Selected Station",
            [HotkeyAction.TransmitOn]            = "Transmit On After CAT Loss",
            [HotkeyAction.BestTimes]             = "Best Times to Work Selected Station",
            [HotkeyAction.ChatFocusBand] = "Chat Window Band",
            [HotkeyAction.ChatFocusGoTo] = "Chat Window Frequency",
            [HotkeyAction.ChatFocusTone] = "Chat Window Audio tone",
            [HotkeyAction.ChatFocusReading] = "Chat Window Reading",
            [HotkeyAction.ChatFocusSpeak] = "Chat Window Speak what",
            [HotkeyAction.ChatList1] = "Chat Window List 1: Received, or Watch in JS8",
            [HotkeyAction.ChatList4] = "Chat Window List 4: JS8 switches",
            [HotkeyAction.ChatFocusMessage] = "Chat Window Message",
            [HotkeyAction.ChatSend] = "Chat Window Send",
            [HotkeyAction.ChatStopSend] = "Chat Window Stop",
            [HotkeyAction.ChatClear] = "Chat Window Clear",
            [HotkeyAction.ChatClose] = "Chat Window Close",
            [HotkeyAction.ChatFocusSpeed] = "Chat Window Speed",
            [HotkeyAction.ChatList2] = "Chat Window List 2: Heard, or Activity in JS8",
            [HotkeyAction.ChatList3] = "Chat Window List 3: Conversation, in JS8",
            [HotkeyAction.ChatCallCq] = "Chat Window Call CQ",
            [HotkeyAction.ChatHeartbeat] = "Chat Window Heartbeat",
            [HotkeyAction.ChatInbox] = "Chat Window Inbox",
            [HotkeyAction.ChatSavedMessages] = "Chat Window Macros",
            [HotkeyAction.ChatReplyYes] = "Chat Window Send waiting reply",
            [HotkeyAction.ChatReplyNo] = "Chat Window Drop waiting reply",
            [HotkeyAction.ChatMacro1] = "Chat Window Macro 1",
            [HotkeyAction.ChatMacro2] = "Chat Window Macro 2",
            [HotkeyAction.ChatMacro3] = "Chat Window Macro 3",
            [HotkeyAction.ChatMacro4] = "Chat Window Macro 4",
            [HotkeyAction.ChatMacro5] = "Chat Window Macro 5",
            [HotkeyAction.ChatMacro6] = "Chat Window Macro 6",
            [HotkeyAction.ChatMacro7] = "Chat Window Macro 7",
            [HotkeyAction.ChatMacro8] = "Chat Window Macro 8",
            [HotkeyAction.ChatFocusMacroSet] = "Chat Window Focus Macro set",
            [HotkeyAction.ChatFocusCwDecoder] = "Chat Window Focus CW decoder",
            [HotkeyAction.ChatEndConversation] = "Chat Window End conversation",
            [HotkeyAction.WsprFocusBand] = "WSPR Window Band",
            [HotkeyAction.WsprFocusFrequency] = "WSPR Window Frequency",
            [HotkeyAction.WsprFocusBeacon] = "WSPR Window Transmit beacon",
            [HotkeyAction.WsprFocusHeard] = "WSPR Window List 1: Heard",
            [HotkeyAction.WsprFocusHeardMe] = "WSPR Window List 2: Heard me",
            [HotkeyAction.WsprCheckNow] = "WSPR Window Check heard me now",
            [HotkeyAction.WsprClose] = "WSPR Window Close",
        };

        // The short name a window key has inside its own group (Options > Hotkeys list).
        public static readonly Dictionary<HotkeyAction, string> WindowKeyNames = new Dictionary<HotkeyAction, string>
        {
            [HotkeyAction.ChatFocusBand] = "Band",
            [HotkeyAction.ChatFocusGoTo] = "Frequency",
            [HotkeyAction.ChatFocusTone] = "Audio tone",
            [HotkeyAction.ChatFocusReading] = "Reading",
            [HotkeyAction.ChatFocusSpeak] = "Speak what",
            [HotkeyAction.ChatList1] = "List 1: Received, or Watch in JS8",
            [HotkeyAction.ChatList4] = "List 4: JS8 switches",
            [HotkeyAction.ChatFocusMessage] = "Message",
            [HotkeyAction.ChatSend] = "Send",
            [HotkeyAction.ChatStopSend] = "Stop",
            [HotkeyAction.ChatClear] = "Clear",
            [HotkeyAction.ChatClose] = "Close",
            [HotkeyAction.ChatFocusSpeed] = "Speed",
            [HotkeyAction.ChatList2] = "List 2: Heard, or Activity in JS8",
            [HotkeyAction.ChatList3] = "List 3: Conversation, in JS8",
            [HotkeyAction.ChatCallCq] = "Call CQ",
            [HotkeyAction.ChatHeartbeat] = "Heartbeat",
            [HotkeyAction.ChatInbox] = "Inbox",
            [HotkeyAction.ChatSavedMessages] = "Macros",
            [HotkeyAction.ChatReplyYes] = "Send waiting reply",
            [HotkeyAction.ChatReplyNo] = "Drop waiting reply",
            [HotkeyAction.ChatMacro1] = "Macro 1",
            [HotkeyAction.ChatMacro2] = "Macro 2",
            [HotkeyAction.ChatMacro3] = "Macro 3",
            [HotkeyAction.ChatMacro4] = "Macro 4",
            [HotkeyAction.ChatMacro5] = "Macro 5",
            [HotkeyAction.ChatMacro6] = "Macro 6",
            [HotkeyAction.ChatMacro7] = "Macro 7",
            [HotkeyAction.ChatMacro8] = "Macro 8",
            [HotkeyAction.ChatFocusMacroSet] = "Macro set",
            [HotkeyAction.ChatFocusCwDecoder] = "CW decoder",
            [HotkeyAction.ChatEndConversation] = "End conversation",
            [HotkeyAction.WsprFocusBand] = "Band",
            [HotkeyAction.WsprFocusFrequency] = "Frequency",
            [HotkeyAction.WsprFocusBeacon] = "Transmit beacon",
            [HotkeyAction.WsprFocusHeard] = "List 1: Heard",
            [HotkeyAction.WsprFocusHeardMe] = "List 2: Heard me",
            [HotkeyAction.WsprCheckNow] = "Check heard me now",
            [HotkeyAction.WsprClose] = "Close",
        };

        public static string ListName(HotkeyAction a) => WindowKeyNames.TryGetValue(a, out var n) ? n : DisplayNames[a];

        // Window keys; every other action belongs to the main window.
        public static readonly Dictionary<HotkeyAction, HotkeyWindow> WindowOf = new Dictionary<HotkeyAction, HotkeyWindow>
        {
            [HotkeyAction.ChatFocusBand] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusGoTo] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusTone] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusReading] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusSpeak] = HotkeyWindow.Chat,
            [HotkeyAction.ChatList1] = HotkeyWindow.Chat,
            [HotkeyAction.ChatList4] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusMessage] = HotkeyWindow.Chat,
            [HotkeyAction.ChatSend] = HotkeyWindow.Chat,
            [HotkeyAction.ChatStopSend] = HotkeyWindow.Chat,
            [HotkeyAction.ChatClear] = HotkeyWindow.Chat,
            [HotkeyAction.ChatClose] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusSpeed] = HotkeyWindow.Chat,
            [HotkeyAction.ChatList2] = HotkeyWindow.Chat,
            [HotkeyAction.ChatList3] = HotkeyWindow.Chat,
            [HotkeyAction.ChatCallCq] = HotkeyWindow.Chat,
            [HotkeyAction.ChatHeartbeat] = HotkeyWindow.Chat,
            [HotkeyAction.ChatInbox] = HotkeyWindow.Chat,
            [HotkeyAction.ChatSavedMessages] = HotkeyWindow.Chat,
            [HotkeyAction.ChatReplyYes] = HotkeyWindow.Chat,
            [HotkeyAction.ChatReplyNo] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro1] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro2] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro3] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro4] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro5] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro6] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro7] = HotkeyWindow.Chat,
            [HotkeyAction.ChatMacro8] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusMacroSet] = HotkeyWindow.Chat,
            [HotkeyAction.ChatFocusCwDecoder] = HotkeyWindow.Chat,
            [HotkeyAction.ChatEndConversation] = HotkeyWindow.Chat,
            [HotkeyAction.WsprFocusBand] = HotkeyWindow.Wspr,
            [HotkeyAction.WsprFocusFrequency] = HotkeyWindow.Wspr,
            [HotkeyAction.WsprFocusBeacon] = HotkeyWindow.Wspr,
            [HotkeyAction.WsprFocusHeard] = HotkeyWindow.Wspr,
            [HotkeyAction.WsprFocusHeardMe] = HotkeyWindow.Wspr,
            [HotkeyAction.WsprCheckNow] = HotkeyWindow.Wspr,
            [HotkeyAction.WsprClose] = HotkeyWindow.Wspr,
        };

        // Main-window keys that also work in the chat and WSPR windows (Controller.HandleProtocolWindowKey).
        public static readonly HashSet<HotkeyAction> WorksInProtocolWindows = new HashSet<HotkeyAction>
        {
            HotkeyAction.Help, HotkeyAction.Options, HotkeyAction.ProtocolMenu, HotkeyAction.ToggleMode,
            HotkeyAction.BandUp, HotkeyAction.BandDown, HotkeyAction.HaltTx, HotkeyAction.TuneMode,
            HotkeyAction.AntennaTuner, HotkeyAction.PowerSwr, HotkeyAction.AudioUp, HotkeyAction.AudioDown,
            HotkeyAction.NotificationHistory, HotkeyAction.NavStatus, HotkeyAction.Prompts, HotkeyAction.ClockStatus,
            HotkeyAction.LookupStation, HotkeyAction.AddManualQso, HotkeyAction.OpenRadioWindow,
            HotkeyAction.UploadLotw,
        };

        // Main-window keys that also work in the Radio window (Controller.HandleRadioWindowKey): the
        // radio's own, and those that need no station picked from a list and start no calling
        // (Jim, 2027-01-01). The rest say that they work in the main window. Mode and protocol
        // are left out on purpose: the window only sets the radio.
        public static readonly HashSet<HotkeyAction> WorksInRadioWindow = new HashSet<HotkeyAction>
        {
            HotkeyAction.Help, HotkeyAction.Options, HotkeyAction.HaltTx, HotkeyAction.TuneMode, HotkeyAction.AntennaTuner,
            HotkeyAction.PowerSwr, HotkeyAction.AudioUp, HotkeyAction.AudioDown, HotkeyAction.BandUp, HotkeyAction.BandDown,
            HotkeyAction.NavStatus,
            HotkeyAction.UploadLotw, HotkeyAction.TransmitOn, HotkeyAction.NotificationHistory, HotkeyAction.ClockStatus,
            HotkeyAction.AnnounceFreq, HotkeyAction.OpenLogbook, HotkeyAction.AddManualQso, HotkeyAction.OpenOtaSpots,
            HotkeyAction.OpenContesting, HotkeyAction.SmartStartStatus, HotkeyAction.StationWatchStatus,
            HotkeyAction.ReportSlotAnalysis, HotkeyAction.WhoHearsMeStartFresh, HotkeyAction.PSKReporter,
            HotkeyAction.Prompts, HotkeyAction.UpdateCheck,
        };

        public static bool WorksIn(HotkeyAction a, HotkeyWindow w) =>
            WindowOf.TryGetValue(a, out var aw) ? aw == w : (w == HotkeyWindow.Main || (w == HotkeyWindow.Radio ? WorksInRadioWindow : WorksInProtocolWindows).Contains(a));

        // Two actions may not share a key when both work in one window.
        public static bool CanClash(HotkeyAction a, HotkeyAction b)
        {
            foreach (HotkeyWindow w in Enum.GetValues(typeof(HotkeyWindow)))
                if (WorksIn(a, w) && WorksIn(b, w)) return true;
            return false;
        }

        // Actions that may be left unassigned (Keys.None) without triggering a validation error.
        public static readonly HashSet<HotkeyAction> OptionalActions = new HashSet<HotkeyAction>
        {
            HotkeyAction.AntennaTuner,
            HotkeyAction.AnalyzeSlot,
            HotkeyAction.ReportSlotAnalysis,
            HotkeyAction.NotificationHistory,
            HotkeyAction.LookupStation,
            HotkeyAction.OpenLogbook,
            HotkeyAction.AddManualQso,
            HotkeyAction.OpenOtaSpots,
            HotkeyAction.OpenContesting,
            HotkeyAction.CallCqOptions,
            HotkeyAction.NavAdvTx1,
            HotkeyAction.NavAdvTx2,
            HotkeyAction.NavAdvRaw,
            HotkeyAction.NavSpotWatch,
            // Frequency-control shortcuts are all optional extras -- and the load-time conflict
            // resolver (see LoadFromIni) can legitimately leave one unassigned.
            HotkeyAction.AnnounceFreq,
            HotkeyAction.TxFreqUp,
            HotkeyAction.TxFreqDown,
            HotkeyAction.RxFreqUp,
            HotkeyAction.RxFreqDown,
            HotkeyAction.TxFromRx,
            HotkeyAction.RxFromTx,
            HotkeyAction.SetTxFreq,
            // Item 3 (2026-09-10): ships unassigned by design -- the Options > Transmit button is
            // the primary way in; a key is purely optional.
            HotkeyAction.OpenRxTxFreqControls,
            // Station Watch (2.0.63): both have real defaults above, but the operator may still
            // unassign them (spec: "user may leave them unassigned").
            HotkeyAction.ToggleStationWatch,
            HotkeyAction.WorkWatchedStationNow,
            // 2026-09-26: has a default, but an upgrading operator's conflicting binding wins.
            HotkeyAction.ToggleHound,
            // 2026-12-22: the same.
            HotkeyAction.ProtocolMenu,
            HotkeyAction.OpenRadioWindow,
            // Ships with no default key (operator request, 2026-09-12) -- unassigned is expected,
            // not an error.
            HotkeyAction.SmartStartStatus,
            HotkeyAction.StationWatchStatus,
            HotkeyAction.OpenSmartModeWindow,
            // Has a default, but may be left unassigned: Prepare Station again does the same.
            HotkeyAction.PreparedStationReady,
            // No default key (2026-11-09).
            HotkeyAction.WhoHearsMeStartFresh,
            HotkeyAction.PathToStation,
            // 2026-11-12: Transmit On has a default but may be left unassigned (its button does
            // the same); Best times has none.
            HotkeyAction.TransmitOn,
            HotkeyAction.BestTimes,
            // Chat and WSPR window keys (2026-12-24): each may be left unassigned.
            HotkeyAction.ChatFocusBand,
            HotkeyAction.ChatFocusGoTo,
            HotkeyAction.ChatFocusTone,
            HotkeyAction.ChatFocusReading,
            HotkeyAction.ChatFocusSpeak,
            HotkeyAction.ChatList1,
            HotkeyAction.ChatList4,
            HotkeyAction.ChatFocusMessage,
            HotkeyAction.ChatSend,
            HotkeyAction.ChatStopSend,
            HotkeyAction.ChatClear,
            HotkeyAction.ChatClose,
            HotkeyAction.ChatFocusSpeed,
            HotkeyAction.ChatList2,
            HotkeyAction.ChatList3,
            HotkeyAction.ChatCallCq,
            HotkeyAction.ChatHeartbeat,
            HotkeyAction.ChatInbox,
            HotkeyAction.ChatSavedMessages,
            HotkeyAction.ChatReplyYes,
            HotkeyAction.ChatReplyNo,
            HotkeyAction.ChatMacro1,
            HotkeyAction.ChatMacro2,
            HotkeyAction.ChatMacro3,
            HotkeyAction.ChatMacro4,
            HotkeyAction.ChatMacro5,
            HotkeyAction.ChatMacro6,
            HotkeyAction.ChatMacro7,
            HotkeyAction.ChatMacro8,
            HotkeyAction.ChatFocusMacroSet,
            HotkeyAction.ChatFocusCwDecoder,
            HotkeyAction.ChatEndConversation,
            HotkeyAction.WsprFocusBand,
            HotkeyAction.WsprFocusFrequency,
            HotkeyAction.WsprFocusBeacon,
            HotkeyAction.WsprFocusHeard,
            HotkeyAction.WsprFocusHeardMe,
            HotkeyAction.WsprCheckNow,
            HotkeyAction.WsprClose,
        };

        private static readonly HashSet<Keys> ReservedKeys = new HashSet<Keys>
        {
            Keys.Alt  | Keys.F4,
            Keys.Alt  | Keys.Tab,
            Keys.Alt  | Keys.Space,
            Keys.Control | Keys.Alt | Keys.Delete,
            Keys.Control | Keys.Q,
            Keys.Escape,
        };

        public Keys this[HotkeyAction action] => _keys[action];

        // Actions added after the first public Jimmy Next betas (the frequency-control group).
        // An install that predates them has no ini entry for these, so they take their new
        // defaults -- which an operator's earlier custom binding may already occupy. When that
        // happens LoadFromIni unassigns the NEW action rather than let two actions share a key
        // (whichever ProcessCmdKey checks first would silently win). See UnassignedDueToConflict.
        private static readonly HashSet<HotkeyAction> NewerActions = new HashSet<HotkeyAction>
        {
            HotkeyAction.AnnounceFreq, HotkeyAction.TxFreqUp, HotkeyAction.TxFreqDown,
            HotkeyAction.RxFreqUp, HotkeyAction.RxFreqDown, HotkeyAction.TxFromRx,
            HotkeyAction.RxFromTx, HotkeyAction.SetTxFreq,
            // 2.0.58 additions -- if an upgrading operator's saved hotkeys already used Ctrl+Z
            // or Ctrl+Shift+H for something else, that binding wins and the new action is left
            // unassigned rather than double-bound.
            HotkeyAction.ReportSlotAnalysis, HotkeyAction.NotificationHistory,
            // 2.0.63 additions -- same protection for Ctrl+Shift+W / Ctrl+Shift+Enter.
            HotkeyAction.ToggleStationWatch, HotkeyAction.WorkWatchedStationNow,
            // 2026-09-26 -- same protection for Ctrl+Shift+D.
            HotkeyAction.ToggleHound,
            // 2026-09-29 -- same protection for Alt+Shift+T.
            HotkeyAction.AntennaTuner,
            // 2026-10-13 -- same protection for Alt+Shift+P.
            HotkeyAction.PreparedStationReady,
            // 2026-11-12 -- same protection for Ctrl+Shift+E.
            HotkeyAction.TransmitOn,
            // 2026-12-22 -- same protection for Alt+Shift+M.
            HotkeyAction.ProtocolMenu,
            // 2026-12-29 -- same protection for Ctrl+R.
            HotkeyAction.OpenRadioWindow,
            // 2026-12-24 -- the chat and WSPR window keys.
            HotkeyAction.ChatFocusBand,
            HotkeyAction.ChatFocusGoTo,
            HotkeyAction.ChatFocusTone,
            HotkeyAction.ChatFocusReading,
            HotkeyAction.ChatFocusSpeak,
            HotkeyAction.ChatList1,
            HotkeyAction.ChatList4,
            HotkeyAction.ChatFocusMessage,
            HotkeyAction.ChatSend,
            HotkeyAction.ChatStopSend,
            HotkeyAction.ChatClear,
            HotkeyAction.ChatClose,
            HotkeyAction.ChatFocusSpeed,
            HotkeyAction.ChatList2,
            HotkeyAction.ChatList3,
            HotkeyAction.ChatCallCq,
            HotkeyAction.ChatHeartbeat,
            HotkeyAction.ChatInbox,
            HotkeyAction.ChatSavedMessages,
            HotkeyAction.ChatReplyYes,
            HotkeyAction.ChatReplyNo,
            HotkeyAction.ChatMacro1,
            HotkeyAction.ChatMacro2,
            HotkeyAction.ChatMacro3,
            HotkeyAction.ChatMacro4,
            HotkeyAction.ChatMacro5,
            HotkeyAction.ChatMacro6,
            HotkeyAction.ChatMacro7,
            HotkeyAction.ChatMacro8,
            HotkeyAction.ChatFocusMacroSet,
            HotkeyAction.ChatFocusCwDecoder,
            HotkeyAction.ChatEndConversation,
            HotkeyAction.WsprFocusBand,
            HotkeyAction.WsprFocusFrequency,
            HotkeyAction.WsprFocusBeacon,
            HotkeyAction.WsprFocusHeard,
            HotkeyAction.WsprFocusHeardMe,
            HotkeyAction.WsprCheckNow,
            HotkeyAction.WsprClose,
        };

        // Populated by LoadFromIni: newer actions that were left unassigned because this
        // install's saved hotkeys already used their default key. Controller surfaces this once
        // at startup so the operator can rebind them in Options.
        public readonly List<HotkeyAction> UnassignedDueToConflict = new List<HotkeyAction>();

        public HotkeyConfig()
        {
            foreach (var kv in Defaults)
                _keys[kv.Key] = kv.Value;
        }

        // The chat and WSPR window keys as first shipped (2026-12-24). They clashed with keys that work
        // in those windows (Alt+P was both Stop sending and Prompts) and did other jobs than the main
        // window's same keys. A saved key still on its first default moves to the new one; a key the
        // operator changed stays as they set it (Jim, 2026-12-24). Done once, marked by WindowKeysMovedKey.
        private const string WindowKeysMovedKey = "windowKeysMoved";
        private static readonly Dictionary<HotkeyAction, Keys> FirstWindowDefaults = new Dictionary<HotkeyAction, Keys>
        {
            [HotkeyAction.ChatFocusBand] = Keys.Alt | Keys.B,
            [HotkeyAction.ChatFocusGoTo] = Keys.Alt | Keys.G,
            [HotkeyAction.ChatFocusTone] = Keys.Alt | Keys.U,
            [HotkeyAction.ChatFocusReading] = Keys.Alt | Keys.R,
            [HotkeyAction.ChatFocusSpeak] = Keys.Alt | Keys.W,
            [HotkeyAction.ChatFocusMessage] = Keys.Alt | Keys.Y,
            [HotkeyAction.ChatSend] = Keys.Alt | Keys.N,
            [HotkeyAction.ChatStopSend] = Keys.Alt | Keys.P,
            [HotkeyAction.ChatClear] = Keys.Alt | Keys.A,
            [HotkeyAction.ChatClose] = Keys.Alt | Keys.L,
            [HotkeyAction.ChatFocusSpeed] = Keys.Alt | Keys.F,
            [HotkeyAction.ChatCallCq] = Keys.Alt | Keys.Shift | Keys.C,
            [HotkeyAction.ChatInbox] = Keys.Alt | Keys.I,
            [HotkeyAction.WsprFocusBand] = Keys.Alt | Keys.B,
            [HotkeyAction.WsprFocusFrequency] = Keys.Alt | Keys.G,
            [HotkeyAction.WsprFocusBeacon] = Keys.Alt | Keys.X,
            [HotkeyAction.WsprFocusHeard] = Keys.Alt | Keys.D,
            [HotkeyAction.WsprFocusHeardMe] = Keys.Alt | Keys.E,
            [HotkeyAction.WsprCheckNow] = Keys.Alt | Keys.C,
            [HotkeyAction.WsprClose] = Keys.Alt | Keys.L,
        };

        public void LoadFromIni(IniFile ini)
        {
            bool move = ini.Read(WindowKeysMovedKey, IniSection) != "1";
            foreach (HotkeyAction action in Enum.GetValues(typeof(HotkeyAction)))
            {
                string stored = ini.Read(action.ToString(), IniSection);
                if (string.IsNullOrEmpty(stored)) continue;
                if (!int.TryParse(stored, out int val)) continue;
                Keys k = (Keys)val;
                if (move && FirstWindowDefaults.TryGetValue(action, out Keys first) && k == first) continue;
                if (IsValid(k) && !IsReserved(k))
                    _keys[action] = k;
            }

            // Now that every stored binding is in place, drop any newer action whose (usually
            // default) key collides with another action -- leave it unassigned, don't
            // double-bind. Only the newer action yields; an existing/custom binding is never
            // disturbed.
            UnassignedDueToConflict.Clear();
            foreach (HotkeyAction action in NewerActions)
            {
                Keys k = _keys[action];
                if (k == Keys.None) continue;
                HotkeyAction? other = FindConflict(k, action);
                // Upload came to the chat and WSPR windows later (2027-01-01): a key the operator
                // had already given one of those windows stays, and wins there.
                if (other == HotkeyAction.UploadLotw && WindowOf.ContainsKey(action)) continue;
                if (other != null)
                {
                    _keys[action] = Keys.None;
                    UnassignedDueToConflict.Add(action);
                }
            }
            if (move)
            {
                SaveToIni(ini);
                ini.Write(WindowKeysMovedKey, "1", IniSection);
            }
        }

        public void SaveToIni(IniFile ini)
        {
            foreach (var kv in _keys)
                ini.Write(kv.Key.ToString(), ((int)kv.Value).ToString(), IniSection);
        }

        public void ResetToDefaults()
        {
            foreach (var kv in Defaults)
                _keys[kv.Key] = kv.Value;
        }

        public void Apply(HotkeyAction action, Keys keys)
        {
            _keys[action] = keys;
        }

        public HotkeyAction? FindConflict(Keys keys, HotkeyAction excludeAction)
        {
            foreach (var kv in _keys)
            {
                if (kv.Key == excludeAction) continue;
                if (kv.Value == keys && CanClash(kv.Key, excludeAction)) return kv.Key;
            }
            return null;
        }

        public static bool IsReserved(Keys keys) => ReservedKeys.Contains(keys);

        public static bool IsValid(Keys keys)
        {
            if (keys == Keys.None) return false;
            Keys keyCode  = keys & Keys.KeyCode;
            Keys modifiers = keys & Keys.Modifiers;

            // Function keys F1-F24 are valid without a modifier
            if (keyCode >= Keys.F1 && keyCode <= Keys.F24)
                return true;

            // Everything else requires at least one non-Shift modifier
            if (modifiers == Keys.None)  return false;
            if (modifiers == Keys.Shift) return false;

            return true;
        }

        // "Alt+PageUp" format — used in capture boxes and conflict messages
        public static string FormatKeys(Keys keys)
        {
            if (keys == Keys.None) return "";
            var parts = new List<string>();
            if ((keys & Keys.Control) != 0) parts.Add("Ctrl");
            if ((keys & Keys.Alt)     != 0) parts.Add("Alt");
            if ((keys & Keys.Shift)   != 0) parts.Add("Shift");
            parts.Add(GetKeyName(keys & Keys.KeyCode));
            return string.Join("+", parts);
        }

        // "Alt, Page Up" format — screen-reader-friendly, used in the help dialog
        public static string FormatKeysForHelp(Keys keys) => FormatKeysForHelp(keys, ", ");

        // separator: between the parts ("Alt, E"); the spoken status hints take it from the
        // wording file (Status.KeySeparator), the help list always uses ", ".
        public static string FormatKeysForHelp(Keys keys, string separator)
        {
            if (keys == Keys.None) return "";
            var parts = new List<string>();
            if ((keys & Keys.Control) != 0) parts.Add("Ctrl");
            if ((keys & Keys.Alt)     != 0) parts.Add("Alt");
            if ((keys & Keys.Shift)   != 0) parts.Add("Shift");
            string name = GetKeyNameForHelp(keys & Keys.KeyCode);
            parts.Add(name);
            return string.Join(separator ?? ", ", parts);
        }

        // The number keys: Windows names them D0 to D9 ("D" for digit) and NumPad0 to NumPad9.
        // Shown and spoken as the number itself, "Ctrl+1", "Ctrl, 1" (Jim, 2026-12-24).
        private static string DigitName(Keys keyCode)
        {
            if (keyCode >= Keys.D0 && keyCode <= Keys.D9) return ((int)(keyCode - Keys.D0)).ToString();
            if (keyCode >= Keys.NumPad0 && keyCode <= Keys.NumPad9) return "NumPad " + ((int)(keyCode - Keys.NumPad0)).ToString();
            return null;
        }

        private static string GetKeyName(Keys keyCode)
        {
            switch ((int)keyCode)
            {
                case 33: return "PageUp";
                case 34: return "PageDown";
                case (int)Keys.Return:  return "Enter";
                case (int)Keys.Back:    return "Backspace";
                case (int)Keys.Escape:  return "Escape";
                case (int)Keys.Space:   return "Space";
                case (int)Keys.Delete:  return "Delete";
                case (int)Keys.Insert:  return "Insert";
                case (int)Keys.Left:    return "Left";
                case (int)Keys.Right:   return "Right";
                case (int)Keys.Up:      return "Up";
                case (int)Keys.Down:    return "Down";
                case (int)Keys.Home:    return "Home";
                case (int)Keys.End:     return "End";
                case (int)Keys.Tab:     return "Tab";
                default:                return DigitName(keyCode) ?? keyCode.ToString();
            }
        }

        private static string GetKeyNameForHelp(Keys keyCode)
        {
            switch ((int)keyCode)
            {
                case 33: return "Page Up";
                case 34: return "Page Down";
                case (int)Keys.Return:  return "Enter";
                case (int)Keys.Back:    return "Backspace";
                case (int)Keys.Escape:  return "Escape";
                case (int)Keys.Space:   return "Space";
                case (int)Keys.Delete:  return "Delete";
                case (int)Keys.Insert:  return "Insert";
                case (int)Keys.Left:    return "Left";
                case (int)Keys.Right:   return "Right";
                case (int)Keys.Up:      return "Up";
                case (int)Keys.Down:    return "Down";
                case (int)Keys.Home:    return "Home";
                case (int)Keys.End:     return "End";
                case (int)Keys.Tab:     return "Tab";
                default:
                    if (DigitName(keyCode) is string digit) return digit;
                    string s = keyCode.ToString();
                    // "F12" → "F 12" for screen readers
                    if (s.Length > 1 && s[0] == 'F' && char.IsDigit(s[1]))
                        return "F " + s.Substring(1);
                    return s;
            }
        }
    }
}
