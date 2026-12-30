using System;
using System.Collections.Generic;

namespace WSJTX_Controller
{
    // Single ordered source of truth for the Alt+K ("Help -- show shortcuts") reference card.
    //
    // Controller.BuildHelpText renders this list instead of keeping its own hand-maintained
    // copy of the command set. Every configurable HotkeyAction must appear here exactly once
    // (or in ExcludedFromHelp with a documented reason). HotkeyHelpReferenceParityTests in
    // JimmyTests fails if that stops being true, so a future HotkeyAction cannot be silently
    // left out of Alt+K Help the way five actions (Report Clock Sync Status, Focus TX1/TX2
    // Available Stations, Focus Raw Decodes, Focus Spot Watch) were before this was added.
    //
    // Descriptions are intentionally short and operational: Alt+K is a lookup card, not a
    // manual. The operator's actual configured key is formatted at render time; a command
    // left unassigned (Keys.None) renders as "Not assigned" so it can still be discovered
    // and bound under Options > Hotkeys.
    internal static class HotkeyHelpReference
    {
        internal sealed class Item
        {
            public readonly HotkeyAction Action;
            public readonly string Description;
            public Item(HotkeyAction action, string description)
            {
                Action = action;
                Description = description;
            }
        }

        internal sealed class Section
        {
            public readonly string Title;
            public readonly IReadOnlyList<Item> Items;
            // Fixed keys that are not part of the configurable registry (Delete, Escape),
            // shown verbatim at the end of the section they belong to.
            public readonly IReadOnlyList<string> ExtraLines;
            public readonly IReadOnlyList<string> Js8Lines;   // the chat window's lines for JS8 only
            public Section(string title, Item[] items, string[] extraLines = null, string[] js8Lines = null)
            {
                Title = title;
                Items = items;
                ExtraLines = extraLines ?? Array.Empty<string>();
                Js8Lines = js8Lines ?? Array.Empty<string>();
            }
        }

        // HotkeyActions deliberately omitted from the Alt+K card, each with a reason the
        // parity test prints. Keep empty unless there is a real reason to exclude one.
        internal static readonly IReadOnlyDictionary<HotkeyAction, string> ExcludedFromHelp =
            new Dictionary<HotkeyAction, string>();

        internal static readonly Section[] Sections =
        {
            new Section("Operating commands", new[]
            {
                new Item(HotkeyAction.CallCqMode,         "Start calling CQ with your Call CQ options (CQ only / CQ DX only / CQ and CQ DX), also from Listen mode."),
                new Item(HotkeyAction.CallCqOptions,      "Open Call CQ options (CQ only / CQ DX only / CQ and CQ DX, directed CQ, and more)."),
                new Item(HotkeyAction.ListenMode,         "Select 'Listen for calls' mode."),
                new Item(HotkeyAction.TransmitOn,          "Turn transmit back on after the radio stopped answering CAT."),
                new Item(HotkeyAction.EnableTx,           "Enable transmit, or re-enable a timed-out QSO."),
                new Item(HotkeyAction.HaltTx,             "Halt transmit immediately."),
                new Item(HotkeyAction.NextCall,           "Skip to the next available station."),
                new Item(HotkeyAction.ManualCall,         "Enter a callsign manually to call."),
                new Item(HotkeyAction.DeleteAllCalls,     "Delete all 'Stations calling'. In the Raw Decodes list, clear that list only."),
                new Item(HotkeyAction.TxPeriod,           "Toggle the transmit period."),
                new Item(HotkeyAction.ToggleMode,         "Select operating mode (FT8, FT4 or FT2)."),
                new Item(HotkeyAction.ProtocolMenu,       "Open the protocol menu: FT8, FT4, FT2, WSPR, RTTY, PSK31, JTTY, JS8 or CW."),
                new Item(HotkeyAction.ToggleHound,        "Turn FT8 DXpedition Hound mode on or off (FT8 only, this session only)."),
                new Item(HotkeyAction.AnalyzeSlot,        "Analyze the transmit slot to find the quietest CQ audio frequency (needs 'Use best Tx frequency')."),
                new Item(HotkeyAction.ReportSlotAnalysis, "Report the latest transmit slot analysis without re-running it."),
            }, new[]
            {
                "Delete key: Delete the selected call in 'Stations calling'.",
                "Escape key: Halt transmit, cancel the current QSO, and switch to Listen mode.",
            }),

            new Section("Station Watch", new[]
            {
                new Item(HotkeyAction.ToggleStationWatch,    "Start or stop watching the selected station (receive-only; never transmits)."),
                new Item(HotkeyAction.WorkWatchedStationNow, "Work the watched station now, using its most recent decode."),
                new Item(HotkeyAction.PreparedStationReady,  "After Prepare Station changed the band and you have tuned: put the prepared station on Smart Mode."),
            }),

            new Section("Radio and audio controls", new[]
            {
                new Item(HotkeyAction.OpenRadioWindow, "Open the Radio window: the radio's status and every setting it can change, such as band, frequency, mode, filter and volume."),
                new Item(HotkeyAction.TuneMode,  "Toggle Tune mode to set the audio output level to the radio."),
                new Item(HotkeyAction.AntennaTuner, "Start the radio's automatic antenna tuner, like its TUNE button; press again to stop (Kenwood, Yaesu, Icom and Xiegu radios)."),
                new Item(HotkeyAction.AudioUp,   "Increase the audio output level to the radio (during tune or transmit)."),
                new Item(HotkeyAction.AudioDown, "Decrease the audio output level to the radio (during tune or transmit)."),
                new Item(HotkeyAction.PowerSwr,  "Quick check of output power and SWR (transmit) or audio input level (receive)."),
                new Item(HotkeyAction.BandUp,    "Select the next higher band."),
                new Item(HotkeyAction.BandDown,  "Select the next lower band."),
            }),

            new Section("Frequency controls", new[]
            {
                new Item(HotkeyAction.AnnounceFreq, "Announce the current receive and transmit audio frequencies and mode."),
                new Item(HotkeyAction.TxFreqUp,     "Move the transmit audio frequency up by the step set on the Transmit tab."),
                new Item(HotkeyAction.TxFreqDown,   "Move the transmit audio frequency down by the same step."),
                new Item(HotkeyAction.RxFreqUp,     "Move the receive audio frequency up by the same step."),
                new Item(HotkeyAction.RxFreqDown,   "Move the receive audio frequency down by the same step."),
                new Item(HotkeyAction.TxFromRx,     "Set the transmit audio frequency to the current receive frequency."),
                new Item(HotkeyAction.RxFromTx,     "Set the receive audio frequency to the current transmit frequency."),
                new Item(HotkeyAction.SetTxFreq,    "Set the transmit audio frequency to an exact value."),
                new Item(HotkeyAction.OpenRxTxFreqControls, "Open the RX/TX Audio Frequency Controls window (also on Options, Transmit)."),
            }),

            new Section("Windows and tools", new[]
            {
                new Item(HotkeyAction.Options,             "Review or set options for processing QSOs."),
                new Item(HotkeyAction.SortOrder,           "Open the 'Stations available' sort order editor."),
                new Item(HotkeyAction.RowOrder,            "Open the 'Stations available' row order editor."),
                new Item(HotkeyAction.Prompts,             "Toggle command prompts in the status area."),
                new Item(HotkeyAction.PSKReporter,         "Toggle sending spots to PSKReporter."),
                new Item(HotkeyAction.UploadLotw,          "Upload to Logbook of the World."),
                new Item(HotkeyAction.NotificationHistory, "Open Notification History (what has been announced this session)."),
                new Item(HotkeyAction.ClockStatus,         "Report clock sync status."),
                new Item(HotkeyAction.SmartStartStatus,    "Report Smart Mode status."),
                new Item(HotkeyAction.OpenSmartModeWindow, "Open the Smart Mode stations window: each station's status, last heard, calls and time; cancel one. Escape closes it; Smart Mode keeps running."),
                new Item(HotkeyAction.StationWatchStatus,  "Report Station Watch status."),
                new Item(HotkeyAction.LookupStation,       "Look up the selected station (callsign, country, state, LoTW status, and more)."),
                new Item(HotkeyAction.PathToStation,       "Say the path to the selected station: short or long path, which way to beam, and when the band opens."),
                new Item(HotkeyAction.BestTimes,           "Say the best times to work the selected station: now, the next good windows, and storms this week."),
                new Item(HotkeyAction.WhoHearsMeStartFresh, "Who Hears Me: count only reports of your signal from now on, after an antenna change for example."),
                new Item(HotkeyAction.OpenLogbook,         "Open the Ham Radio Center logbook."),
                new Item(HotkeyAction.AddManualQso,        "Add a manually-logged QSO (worked on another mode or rig)."),
                new Item(HotkeyAction.OpenOtaSpots,        "Open POTA / SOTA spots, DX spots, band conditions, and space weather."),
                new Item(HotkeyAction.OpenContesting,      "Open the Contesting workspace (select a contest, enter/exit a session, manual contest logging)."),
                new Item(HotkeyAction.UpdateCheck,         "Check for a program update."),
                new Item(HotkeyAction.ResetWindowSize,     "Reset the window size and position to default."),
                new Item(HotkeyAction.Help,                "Read this list of shortcut keys."),
            }),

            new Section("Main navigation", new[]
            {
                new Item(HotkeyAction.NavStatus,       "Read QSO and radio status (the 'home' location)."),
                new Item(HotkeyAction.NavCallList,     "Read and select from the 'Stations calling' list."),
                new Item(HotkeyAction.NavPendingCount, "Read the number of pending 'Stations calling'."),
                new Item(HotkeyAction.NavLoggedList,   "Read the 'Auto-logged calls' list."),
                new Item(HotkeyAction.NavLoggedCount,  "Read the total number of 'Auto-logged calls'."),
            }),

            new Section("Advanced Call Layout navigation (Advanced Call Layout only)", new[]
            {
                new Item(HotkeyAction.NavAdvTx1,    "Focus the TX1 available-stations list."),
                new Item(HotkeyAction.NavAdvTx2,    "Focus the TX2 available-stations list."),
                new Item(HotkeyAction.NavAdvRaw,    "Focus the raw-decodes list."),
                new Item(HotkeyAction.NavSpotWatch, "Focus the Spot Watch list."),
            }),

            new Section(ChatTitle, new[]
            {
                new Item(HotkeyAction.ChatFocusBand,     "Go to the Band list."),
                new Item(HotkeyAction.ChatFocusGoTo,     "Go to the Frequency box: where the radio is. Type a frequency in MHz and press Enter; Up and Down step it."),
                new Item(HotkeyAction.ChatFocusTone,     "Go to the Audio tone box, or CW pitch. Type a tone and press Enter."),
                new Item(HotkeyAction.ChatFocusReading,  "Go to Reading: how received text is spoken."),
                new Item(HotkeyAction.ChatFocusSpeak,    "Go to Speak what: everything, only text with my call, or nothing."),
                new Item(HotkeyAction.ChatList1, "Go to the first list: Received text, or in JS8 the Watch list."),
                new Item(HotkeyAction.ChatList2, "Go to the second list: Heard in JTTY, or in JS8 Activity, every message heard. Enter on a call starts your message with it."),
                new Item(HotkeyAction.ChatList3, "Go to the JS8 Conversation: what you sent and what came back."),
                new Item(HotkeyAction.ChatList4, "Go to the JS8 switches: heartbeat, CQ repeat, auto-reply and relay. Space turns one on or off."),
                new Item(HotkeyAction.ChatFocusMessage,  "Go to the message box. Type, then Enter sends."),
                new Item(HotkeyAction.ChatSend,          "Send the message."),
                new Item(HotkeyAction.ChatStopSend,      "Stop sending, back to listening."),
                new Item(HotkeyAction.ChatClear,         "Clear the received text or lists, and the message. A band change does the same."),
                new Item(HotkeyAction.ChatClose,         "Close the chat window, back to FT. Alt+F4 also closes it."),
                new Item(HotkeyAction.ChatFocusSpeed, "Go to the JS8 Speed list."),
                new Item(HotkeyAction.ChatCallCq, "Send your JS8 CQ."),
                new Item(HotkeyAction.ChatHeartbeat, "Send a JS8 heartbeat now."),
                new Item(HotkeyAction.ChatInbox, "Open the JS8 inbox: messages held for you and for others."),
                new Item(HotkeyAction.ChatSavedMessages, "Pick a macro to put in the message box."),
                new Item(HotkeyAction.ChatReplyYes, "Send the JS8 automatic reply that is waiting for your yes."),
                new Item(HotkeyAction.ChatReplyNo, "Drop the JS8 automatic reply that is waiting."),
                new Item(HotkeyAction.ChatEndConversation, "End the JS8 conversation with the station you are on. Nothing is sent."),
                new Item(HotkeyAction.ChatFocusMacroSet, "Go to the Macro set box: Everyday or Contest, in RTTY, PSK and JTTY."),
                new Item(HotkeyAction.ChatFocusCwDecoder, "Go to the Decoder box, in CW: the AI decoder or the regular one."),
                new Item(HotkeyAction.ChatMacro1, "Put macro 1 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro2, "Put macro 2 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro3, "Put macro 3 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro4, "Put macro 4 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro5, "Put macro 5 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro6, "Put macro 6 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro7, "Put macro 7 in the message box, filled in for the station you are on."),
                new Item(HotkeyAction.ChatMacro8, "Put macro 8 in the message box, filled in for the station you are on."),
            }, new[]
            {
                "Escape key: Stop sending, a tune and the antenna tuner.",
                "Applications key or Shift+F10 on a station in a list, or in the message box: Log contact, the Add QSO dialog filled in for that station. Enter logs it; uploads go as for FT8.",
                "The same menu has Insert macro and Send macro, each a list of the macros that Right arrow opens: Insert puts one in the message box to hear first, Send sends it at once. Add or edit macros, at the end of the list, changes them for this mode.",
                "Band hotkeys you set on Options, Chat Frequencies: go straight to that band, for the protocol showing.",
                "Ctrl+C on a list line copies its call; your Look up station key looks it up.",
            }, new[]
            {
                "To ask a station for something: type its call in the message box, or go to it in a list, then press the Applications key or Shift+F10 and open Ask with Right arrow. It has SNR?, GRID?, INFO?, STATUS?, HEARING? and QUERY MSGS. The one you pick goes in the message box; Enter sends it. You can also type it all, such as W1ABC INFO?",
                "End conversation, in the same menu, when you are done with a station: send 73 first if you want to. Status says who you are working. A band change, or turning on Heartbeat repeat or CQ repeat, ends every conversation.",
                "Insert quick message and Send quick message, in the same menu, hold Reply, SNR, Info, Status and Call CQ. On a station in a list, the menu ends with the other JS8 commands; in the message box, with the watch words, groups, allow, deny and block lists to edit.",
            }),

            new Section(WsprTitle, new[]
            {
                new Item(HotkeyAction.WsprFocusBand,    "Go to the Band list."),
                new Item(HotkeyAction.WsprFocusFrequency, "Go to the Frequency box: where the radio is. Type a frequency in MHz and press Enter; Up and Down step it."),
                new Item(HotkeyAction.WsprFocusBeacon,  "Go to the Transmit beacon check box. Space turns it on or off."),
                new Item(HotkeyAction.WsprFocusHeard,   "Go to the first list: Heard."),
                new Item(HotkeyAction.WsprFocusHeardMe, "Go to the second list: Heard me, who heard your beacon."),
                new Item(HotkeyAction.WsprCheckNow,     "Check who heard me now."),
                new Item(HotkeyAction.WsprClose,        "Close the WSPR window, back to FT. Alt+F4 also closes it."),
            }, new[]
            {
                "Escape key: Close the WSPR window, back to FT. In a changed Frequency box, it puts the frequency back first.",
                "Band hotkeys you set on Options, WSPR: go straight to that band.",
                "Ctrl+C on a list line copies its call; your Look up station key looks it up.",
            }),
        };

        // Whether a chat window key does something in this mode, so Alt+K lists only those: the
        // boxes and buttons ChatWindow.LayoutFor shows. No mode given: every key.
        internal static bool ChatKeyWorksIn(HotkeyAction a, ChatMode m, Func<string, string> read = null)
        {
            if (m == null) return true;
            bool js8 = m == ChatModes.Js8;
            switch (a)
            {
                case HotkeyAction.ChatFocusTone: return ChatModes.HasTone(m, read ?? (k => null));
                case HotkeyAction.ChatFocusReading: return !js8;
                case HotkeyAction.ChatFocusMacroSet: return !js8 && ChatMacros.SetCount(m) > 1;
                case HotkeyAction.ChatFocusCwDecoder: return m == ChatModes.Cw;
                case HotkeyAction.ChatList2: return m.HasHeardList;
                case HotkeyAction.ChatList3:
                case HotkeyAction.ChatList4:
                case HotkeyAction.ChatFocusSpeed:
                case HotkeyAction.ChatCallCq:
                case HotkeyAction.ChatHeartbeat:
                case HotkeyAction.ChatInbox:
                case HotkeyAction.ChatSavedMessages:
                case HotkeyAction.ChatReplyYes:
                case HotkeyAction.ChatReplyNo:
                case HotkeyAction.ChatEndConversation: return js8;
                default: return true;
            }
        }

        internal const string ChatTitle = "Chat window (RTTY, PSK31, JTTY, JS8 and CW)";
        internal const string WsprTitle = "WSPR window";
    }
}
