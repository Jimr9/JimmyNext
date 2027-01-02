using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace WSJTX_Controller
{
    // The wording file (operator request, 2026-09-30): the words of the spoken notification pieces
    // -- the receive side names, shared with the list titles, and the station tags in the lists --
    // live in Wording.txt in the
    // settings folder, read once at startup, so the operator changes a word without a code change.
    // A missing entry or unreadable line means the built-in wording. Start writes the file (or
    // fills an empty one) with every entry commented out ("# key = words"); remove the '#' to
    // change one. Not public (operator, 2026-10-01): never in the release notes, website or help. {Name} placeholders are filled in by
    // Jimmy. Never read in test mode.
    internal static class Wording
    {
        internal const string FileName = "Wording.txt";

        // key, built-in words, what it is
        internal static readonly (string Key, string Default, string Note)[] Known =
        {
            ("Summary.Stations.One",  "available station",         "receive summary: after the count, one station"),
            ("Summary.Stations.Many", "available stations",        "receive summary: after the count, several stations"),
            ("Summary.None",          "no",                        "receive summary: the count when there are none (simple layout)"),
            ("Summary.ToYou",         "{Count} to you",            "stations calling you"),
            ("Summary.FirstInLine",   "{Call} first",              "the station that will be worked first"),
            ("Summary.NewDxcc",       "{Count} new DXCC",          "stations from a country never worked"),
            ("Summary.NewDxccOnBand", "{Count} new DXCC on band",  "stations from a country not yet worked on this band"),
            ("Summary.Wanted",        "{Count} wanted",            "wanted stations"),
            ("Summary.Award",         "{Count} {Award}",           "stations an award still needs; {Award} is the award's own name"),
            ("Summary.NewGrid",       "{Count} new grid",          "stations in a grid square never worked"),
            ("Summary.NewGridOnBand", "{Count} new grid on band",  "stations in a grid square not yet worked on this band"),
            ("Summary.AlwaysWanted",  "{Count} on wanted list",    "stations on your wanted-calls list"),
            ("Summary.Pota",          "{Count} POTA",              "POTA activators"),
            ("Fact.NewDxcc",          "new DXCC",                  "QSO started: the station is a new DXCC"),
            ("Fact.NewDxccOnBand",    "new DXCC on band",          "QSO started: a new DXCC on this band"),
            ("Fact.NewGrid",          "new grid",                  "QSO started: a new grid"),
            ("Fact.NewGridOnBand",    "new grid on band",          "QSO started: a new grid on this band"),
            ("Fact.Pota",             "POTA",                      "QSO started: a POTA activator"),
            ("Fact.Sota",             "SOTA",                      "QSO started: a SOTA activator"),
            ("Fact.AlwaysWanted",     "on wanted list",            "QSO started: on your wanted-calls list"),
            ("Summary.Sota",          "{Count} SOTA",              "SOTA activators"),
            ("Side.TX1",              "TX1",                       "advanced layout: the first-period list when you transmit first"),
            ("Side.RX1",              "RX1",                       "advanced layout: the first-period list when you receive first"),
            ("Side.TX2",              "TX2",                       "advanced layout: the second-period list when you transmit second"),
            ("Side.RX2",              "RX2",                       "advanced layout: the second-period list when you receive second"),
            ("List.Title",            "{Side} available stations", "advanced layout: the label shown above each list"),
            ("List.TitleSpoken",      "{Side} available stations, {Count} calls", "advanced layout: what the screen reader says for each list; remove {Count} not to hear the count"),
            ("Tag.NewDxcc",           "New DXCC",                  "station tag: a country never worked"),
            ("Tag.NewDxccOnBand",     "New DXCC on band",          "station tag: a country not yet worked on this band"),
            ("Tag.Wanted",            "Wanted",                    "station tag: a call on your wanted list"),
            ("Tag.Pota",              "POTA",                      "station tag: a POTA activator"),
            ("Tag.Sota",              "SOTA",                      "station tag: a SOTA activator"),
            ("Tag.WasNeeded",         "WAS Needed",                "station tag: a state Worked All States still needs"),
            ("Tag.WasUnconf",         "WAS Unconfirmed", "station tag: a state worked but not confirmed"),
            ("Tag.DxccUnconf",        "DXCC Unconfirmed", "station tag: a country worked but not confirmed"),
            ("Tag.ZoneNeeded",        "Zone Needed",               "station tag: a CQ zone still needed"),
            ("Tag.AwardNeeded",       "{Award} Needed",            "station tag: any other award still needed; {Award} is its name"),
            ("Tag.AwardUnconf",       "{Award} Unconfirmed", "station tag: any other award worked but not confirmed"),
            ("Tag.CallingMe",         "Calling me",                "raw decodes tag: a station calling you"),
            ("Tag.Manual",            "Manual",                    "raw decodes tag: a station you picked"),
            ("Tag.DirCq",             "Dir CQ",                    "raw decodes tag: a directed CQ you want"),
            ("Msg.TxHalted", "Tx halted", "Escape / Alt+H stopped transmitting"),
            ("Msg.RawCleared", "Raw decodes cleared", "Alt+D in the Raw Decodes list emptied that list"),
            ("Msg.SmartModeStopped", "Smart Mode stopped", "Escape / Alt+H stopped Smart Mode"),
            ("Msg.SmartModeStoppedFor", "Smart Mode stopped, {Call}", "Escape / Alt+H stopped Smart Mode for a station"),
            ("Msg.SmartModeOff", "Smart Mode is off.", "Smart Mode status hotkey: the option is off"),
            ("Msg.SmartModeNoTarget", "Smart Mode is on, no target.", "Smart Mode status hotkey: nothing armed"),
            ("Msg.SmartModeStatusUnavailable", "Smart Mode status unavailable.", "Smart Mode status hotkey: no answer"),
            ("Msg.SmartModeNotHeard", "{Call} not heard after {Count} calls; Smart Mode stopped", "Smart Mode gave up: the station was not heard"),
            ("Msg.SmartDroppedNotHeard", "{Call} not heard after {Count} calls, dropped; still waiting for {StillWaiting}.", "Smart Mode dropped a station it did not hear; others still wait"),
            ("Msg.SmartDroppedTimeLimit", "{Call} time limit reached after {Minutes} {MinuteWord}, dropped; still waiting for {StillWaiting}.", "Smart Mode dropped a station on its time limit; others still wait"),
            ("Msg.SmartTryingNext", "{Call} not answering; trying {Next}.", "Smart Mode left a station that did not answer to try a free one on its list"),
            ("Msg.SmartDroppedRepeatLimit", "{Call} repeat limit reached after {Count} calls, dropped; still waiting for {StillWaiting}.", "Smart Mode dropped a station on the repeat limit; others still wait"),
            ("Msg.SmartNotHeard", "{Call} not heard.", "Smart Mode / Station Watch: the station has gone quiet"),
            ("Msg.SmartStillNotHeard", "{Call} still not heard.", "Smart Mode / Station Watch: still quiet (a repeat)"),
            ("Msg.SmartCancelCallingConfirm", "Calling {Call} now. Cancel and stop transmitting?", "Smart Mode stations window: cancelling the station being called"),
            ("Msg.SmartNotHeardFor", "{Call} not heard for {Count} periods.", "Smart Mode status key: how long the station has been quiet"),
            ("Msg.SmartNotHeardForOne", "{Call} not heard for 1 period.", "Smart Mode status key: quiet for one period"),
            ("Msg.SmartWaitingDecode", "Waiting for a current decode from {Call}.", "Smart Mode: heard before, but nothing usable to answer yet"),
            ("Msg.SmartAlsoWaiting", "Also waiting for {Call}, {Count} waiting.", "Smart Mode: another station added to its list"),
            ("Msg.SmartListFull", "Smart Mode is full; {Call} not added.", "Smart Mode: its list is full ({Count} = how many it holds)"),
            ("Msg.SmartAlsoWaitingList", "Also waiting for {Calls}.", "Smart Mode status key: the other stations on its list"),
            ("Msg.SmartWaitingList", "Waiting to work {Calls}.", "Smart Mode status key: stations waiting while a QSO runs"),
            ("Msg.SmartEscapedOne", "{Call} stopped, still waiting for {Calls}.", "Escape stopped one station; Smart Mode keeps the rest"),
            ("Status.SmartWaiting", "Waiting to work {Call}", "status line: Smart Mode is waiting on a station"),
            ("Status.SmartBusy", "Waiting to work {Call}, working {Peer}", "status line: Smart Mode's station is working someone else"),
            ("Status.SmartQuiet", "Waiting to work {Call}, not heard", "status line: Smart Mode's station has gone quiet"),
            ("Status.SmartMore", "{Count} more waiting", "status line: other stations on Smart Mode's list"),
            ("Status.Watching", "Watching {Call}", "status line: Station Watch is watching a station"),
            ("Status.TargetCallingCq", "calling CQ", "the QSO line: the station you are calling was last heard calling CQ"),
            ("Msg.Still", "still", "the word marking a repeated station fact: \"K1ABC still working K2XYZ\""),
            ("Msg.SmartModeTimeLimit", "{Call} time limit reached after {Minutes} {MinuteWord}; Smart Mode stopped", "Smart Mode gave up: its time limit"),
            ("Msg.MinuteOne", "minute", "the word for one minute"),
            ("Msg.MinuteMany", "minutes", "the word for several minutes"),
            ("Msg.RepeatLimit", "Repeat limit reached after {Count} calls to {Call}, no contact completed", "the repeat limit stopped calling"),
            ("Msg.PartnerWorkingOther", "{Call} is working {Other}; stopped calling", "Smart Mode: the station is working someone else"),
            ("Msg.Replying", "Replying to {Call}", "Jimmy is answering a station"),
            ("Msg.ReplyingNext", "Replying next to {Call}", "Jimmy will answer a station next"),
            ("Msg.NoLongerAvailable", "{Call} no longer available", "the chosen station is gone"),
            ("Msg.NoCallSelected", "No call selected", "nothing chosen to answer"),
            ("Msg.NotInQueue", "{Call} not in call queue", "the station is not in the list"),
            ("Msg.NoCallOnLine", "No callsign on that line", "Raw Decodes: Enter on a line with no station to call"),
            ("Msg.NotConnectedCall", "Not connected to the radio; can't call {Call}", "Raw Decodes: Enter while the radio engine is not connected"),
            ("Msg.SelectCallsManually", "Select calls manually (alt/dbl-click)", "automatic calling is off"),
            ("Msg.ManualCallStarted", "Manual call started for {Call}", "a manual call began"),
            ("Msg.ManualCallFailed", "Manual call to {Call} could not be started -- no connection to the radio engine.", "a manual call could not begin"),
            ("Msg.Blocked", "{Call} is now blocked", "a station was blocked"),
            ("Msg.AlreadyBlocked", "{Call} already blocked", "the station was already blocked"),
            ("Msg.BlockingTemporarily", "Blocking {Call} temporarily...", "a station is blocked for a while"),
            ("Msg.IsBlocked", "{Call} is blocked", "the station is blocked"),
            ("Msg.IgnoredNotDx", "{Call} ignored (not DX)", "a station was skipped: not DX"),
            ("Msg.Frequencies", "Receive {Rx} hertz, transmit {Tx} hertz, {Mode}", "the receive/transmit offsets report"),
            ("Msg.BandChanged", "Band changed to {Band}", "the band changed"),
            ("Msg.TuneStarted", "Tune started", "Alt+T tune carrier on"),
            ("Msg.TuneStopped", "Tune stopped", "Alt+T tune carrier off"),
            ("Msg.TuneNeedsEngine", "Tune needs the native engine, which isn't currently reachable.", "Alt+T without the engine"),
            ("Msg.TunerStarted", "Tuner started", "Alt+Shift+T: the radio's tuner started"),
            ("Msg.TunerNotStarted", "Tuner not started", "Alt+Shift+T cancelled before it reached the radio"),
            ("Msg.TunerNeedsEngine", "Antenna tuner needs the native engine, which isn't currently reachable.", "Alt+Shift+T without the engine"),
            ("Msg.TunerStillWorking", "Tuner still working", "the tuner key pressed while the last press is still reaching the radio"),
            ("Msg.TunerStopTuneFirst", "Stop Tune before starting the antenna tuner", "Alt+Shift+T while Alt+T tune is on"),
            ("Msg.TunerCannotStart", "This radio's tuner can't be started from the keyboard, press TUNE on the radio", "the tuner key on a radio whose tuner cannot be started over CAT"),
            ("Msg.TunerStillTransmitting", "Still transmitting, stop first", "the tuner key while Jimmy is transmitting"),
            ("Msg.TunerTxLocked", "TX locked, this frequency is outside your license privileges", "the tuner key on a frequency you may not transmit on"),
            ("Msg.TunerNoAnswer", "No answer from the radio", "the tuner key, but the radio did not answer"),
            ("Msg.TunerUnexpectedAnswer", "Unexpected tuner answer from the radio: {Answer}", "the radio answered the tuner question with something else"),
            ("Msg.TunerLinkDown", "The radio control link is not reachable", "the tuner key, but the radio control link is down"),
            ("Msg.TunerSwrBackToReceive", "SWR {Swr}, radio back to receive", "the tuner key pressed again, Escape, or the tuner backstop ended the radio's transmit: its SWR, then receive"),
            ("Msg.RadioBackToReceive", "Radio back to receive", "the radio returned to receive after a tune-up (no SWR reading)"),
            ("Msg.RadioNotBackToReceive", "Could not return the radio to receive, check the radio", "the radio could not be returned to receive"),
            ("Msg.AudioIn", "Audio in: {Level} dB", "receive audio level report"),
            ("Msg.AudioLevelNoEngine", "Audio level: engine not available.", "audio level without the engine"),
            ("Msg.AudioLevelNotConfirmed", "Audio level change not confirmed -- engine not responding.", "audio level change not confirmed"),
            ("Msg.MeterEngineUnreachable", "Power/SWR: engine host unreachable.", "power/SWR report without the engine"),
            ("Msg.MeterCatDown", "Radio: CAT link is down, no meter data.", "power/SWR report, CAT down"),
            ("Msg.MeterNoData", "Radio: CAT connected, but this rig or backend reported no transmit meter data.", "power/SWR report, no data"),
            ("Msg.HoundNoEngine", "Hound: engine not connected.", "Hound without the engine"),
            ("Msg.HoundFt8Only", "Hound is FT8 only.", "Hound in FT4"),
            ("Msg.HoundNotChanged", "Hound not changed: {Reason}", "Hound change refused"),
            ("Msg.HoundOn", "Hound on", "Hound turned on"),
            ("Msg.HoundOff", "Hound off", "Hound turned off"),
            ("Msg.AnalyzingSlot", "Analyzing transmit slot...", "slot analysis started"),
            ("Msg.StillAnalyzingSlot", "Still analyzing transmit slot... ({Seconds}s)", "slot analysis still running"),
            ("Msg.SlotStartingAnyway", "{Result} Starting CQ anyway.", "slot analysis done, CQ starts"),
            ("Msg.SlotAnalysisComplete", "Transmit slot analysis complete. Even period: {Even} Hz, odd period: {Odd} Hz.", "slot analysis result"),
            ("Msg.SlotAnalysisNone", "No transmit-slot analysis has been done yet. Use Analyze Transmit Slot to run one.", "slot analysis report, none yet"),
            ("Msg.SlotAnalysisSkipped", "Transmit slot analysis skipped.", "slot analysis skipped"),
            ("Msg.CqWhenSlotChecked", "CQ will start when the transmit slot check finishes", "Call CQ pressed while the transmit slot check is running"),
            ("Msg.CqEngineNotReady", "Can't call CQ yet, the engine is not ready", "Call CQ pressed before the engine is running"),
            ("Msg.CqNoCallsign", "Can't call CQ, your callsign is not set", "Call CQ pressed with no callsign set"),
            ("Msg.CqNotReady", "Can't call CQ yet, Jimmy Next is not ready", "Call CQ pressed before Jimmy Next is ready"),
            ("Msg.WatchNoStation", "No station selected to watch", "Station Watch with nothing chosen"),
            ("Msg.WatchNotActive", "Station Watch is not active", "Station Watch status: off"),
            ("Msg.WatchWaiting", "Waiting for another decode from {Call}", "Station Watch waiting"),
            ("Msg.LogbookReady", "Logbook ready", "the logbook finished loading"),
            ("Msg.TxLockedTitle", "Transmit locked", "heading when transmit is refused on this frequency"),
            ("Msg.TxLockedLicense", "This frequency is outside the privileges of your license class, {Class}. Jimmy Next will not transmit here.", "transmit refused by the license class set in Options, Station and Operator"),
            ("Msg.TxLockedSplit", "The radio is in split and its transmit frequency is not known. Jimmy Next will not transmit until it is.", "transmit refused because the radio reports split"),
            ("Msg.TxLockedVfoB", "You chose VFO B, and the radio has not confirmed it. Some radios cannot. Choose VFO A to transmit.", "transmit refused: VFO B chosen and not confirmed by the radio"),
            ("Msg.TxLockedVfoA", "The radio has not confirmed VFO A yet. If this lasts more than ten seconds, select VFO A on the radio itself, then restart Jimmy Next.", "transmit refused: VFO A asked for and not confirmed by the radio"),
            ("Msg.TxLockedSplitUnconfirmed", "The radio has not confirmed split yet. If this lasts more than ten seconds, turn split off, or choose VFO A.", "transmit refused: split asked for and not confirmed by the radio"),
            ("Msg.LogbookLoading", "Logbook loading; new-station alerts paused", "the logbook is loading"),
            ("Msg.LogbookSyncError", "Logbook auto-sync error: {Error}", "logbook auto-sync failed"),
            ("Msg.ProfileSaved", "Profile '{Profile}' saved.", "a profile was saved"),
            ("Msg.ProfileDeleted", "Profile '{Profile}' deleted.", "a profile was deleted"),
            ("Msg.CustomizationsExported", "Exported {Parts}.", "customizations were exported"),
            ("Msg.SharedSettingsNotSaved", "Shared settings could not be saved, see the crash log", "the shared settings move-over failed"),
            ("Msg.EngineRestarting", "Native engine host stopped unexpectedly -- restarting ({Attempt}/{Max})...", "the engine stopped and is restarting"),
            ("Msg.HotkeysUnassigned", "New shortcut(s) left unassigned because your custom keys already use them: {Names}. Set them in Options, Hotkeys.", "new hotkeys clashed with yours"),
            ("Status.Receiving", "Receiving", "status line: receiving"),
            ("Status.Transmitting", "Transmitting", "status line: transmitting"),
            ("Status.TxEnabled", "transmit enabled", "status line: transmit just enabled"),
            ("Status.TxDisabled", "transmit disabled", "status line: transmit disabled"),
            ("Status.Selected", "selected", "after the station just picked"),
            ("Status.Expired", "expired", "after a station that expired"),
            ("Status.TimedOut", "timed out", "after a station that timed out"),
            ("Status.FinalSignoff", "{Call} final 73", "the station's final 73"),
            ("Status.Received", "received {Message}", "what the station just sent"),
            ("Status.Previous", "previous {Message}", "what the station sent before"),
            ("Status.NoResponse", "no response", "the station did not answer"),
            ("Status.TxSideSelected", "{Side} selected", "the transmit period just chosen ({Side} from the Side entries)"),
            ("Status.PskReporterOn", "Enabled PSKReporter spots", "PSKReporter spotting turned on"),
            ("Status.PskReporterOff", "Disabled PSKReporter spots", "PSKReporter spotting turned off"),
            ("Status.ModeName", "{Mode} mode", "the mode just changed to"),
            ("Status.ModeSelected", "{Mode} mode selected.", "starting up: the mode chosen"),
            ("Status.BandSelected", "{Band} meter band selected", "the band just chosen ({Mode} = FT8 / FT4)"),
            ("Status.Heading", "{Band} {Mode}", "the status box's name, read by a screen reader on focus or change (e.g. 20m FT8); silent = no name"),
            ("Status.BandUnknown", "Unknown band selected", "the band just chosen, not known"),
            ("Status.DeletedCalls", "Deleted all waiting calls", "the waiting list was cleared"),
            ("Status.CommandPromptsOn", "Command prompts enabled", "command prompts turned on"),
            ("Status.CommandPromptsOff", "Command prompts disabled", "command prompts turned off"),
            ("Status.Connecting", "Connecting, wait until ready", "starting up, connecting to the engine"),
            ("Status.AnalyzingAudio", "Analyzing audio, calls not queued yet", "starting up, best-frequency analysis"),
            ("Status.ModeNotSupported", "operating mode not supported", "the radio's mode cannot be used"),
            ("Status.UpdatingTxFreq", "Updating best transmit frequency.", "best transmit frequency being worked out"),
            ("Status.CatLost", "Radio CAT link lost, {Mode}.", "the radio control link was lost"),
            ("Status.CqMode", "CQ mode", "operating mode word: calling CQ"),
            ("Status.CqTxDisabled", "CQ, transmit disabled", "operating mode words: CQ with transmit off"),
            ("Status.ListenMode", "Listen mode", "operating mode word: listening"),
            ("Status.HelpHint", "use {Key}, for command key list", "command key list hint; {Key} is your Help hotkey (Options, Hotkeys)"),
            ("Status.EnableTxHint", "{Key} to enable transmit", "enable transmit hint; {Key} is your Enable Transmit hotkey"),
            ("Status.ResumeHint", "use {Key} to resume QSO", "resume hint; {Key} is your Enable Transmit hotkey"),
            ("Status.TransmitOnHint", "{Key} to transmit again", "after a CAT loss turned transmit off; {Key} is your Transmit On hotkey"),
            ("Status.ListHint", "{Key} for list", "list hint; {Key} is your Focus Available Stations List hotkey"),
            ("Status.NextHint", "{Key} for next", "next hint; {Key} is your Skip to Next Call hotkey"),
            ("Status.ListOrNext", "{List} or {Next}", "both hints together"),
            ("Status.KeySeparator", ", ", "between the parts of a key in those hints (Alt, E); in quotes so the spaces count -- \" \" says Alt E"),
            ("Status.SettingUp", "Setting up Jimmy Next.", "starting up while setup is open"),
            ("Status.SetupNeeded", "To begin operating, set in Options: {List}.", "setup not finished; {List} is the parts below still missing"),
            ("Status.SetupCallGrid", "your callsign and grid on the Station & Operator page", "missing part: callsign and grid"),
            ("Status.SetupRadio", "your radio on the Radio page", "missing part: radio"),
            ("Status.SetupAudio", "your radio's audio devices on the Audio page", "missing part: audio devices"),
            ("List.EmptyCalling", "[No stations calling]", "standard layout: nobody waiting, a QSO in progress"),
            ("List.EmptyCallingOrInProgress", "[No stations calling or in progress]", "standard layout: nobody waiting, no QSO"),
            ("List.EmptyAvailable", "No available stations", "advanced layout: a TX/RX list with nobody in it"),
            ("List.EmptyAutoLogged", "[No calls auto-logged]", "the auto-logged list is empty"),
            ("Msg.ClockFast", "{Seconds} seconds fast", "clock report: computer clock ahead"),
            ("Msg.ClockSlow", "{Seconds} seconds slow", "clock report: computer clock behind"),
            ("Msg.ClockTooFar", "Clock {Offset}, too far to correct, set the computer clock", "clock report: too far off for the time server"),
            ("Msg.ClockCorrected", "Clock {Offset}, corrected by time server, {When}", "clock report: time server correcting"),
            ("Msg.ClockOnTime", "Clock on time by time server, {When}", "clock report: time server finds it on time"),
            ("Msg.ClockCheckedNow", "checked under a minute ago", "clock report: when it was checked"),
            ("Msg.ClockCheckedMinute", "checked 1 minute ago", "clock report: when it was checked"),
            ("Msg.ClockCheckedMinutes", "checked {Minutes} minutes ago", "clock report: when it was checked"),
            ("Msg.ClockNotMeasured", "Clock not yet measured", "clock report: nothing to go on yet"),
            ("Msg.ClockSignalsBad", "Clock {Seconds} seconds by signals, out of sync, no time server, check clock time", "clock report: judged from signals, off"),
            ("Msg.ClockSignalsGood", "Clock {Seconds} seconds by signals, good, no time server", "clock report: judged from signals, good"),
            ("Msg.MeterPower", "power {Watts} W", "power/SWR report: output power"),
            ("Msg.MeterSwr", "SWR {Swr}", "power/SWR report: SWR"),
            ("Msg.MeterAlc", "ALC {Alc}", "power/SWR report: ALC"),
            ("Msg.HeardStartFresh", "Who Hears Me: counting from now.", "Who Hears Me Start Fresh hotkey"),
            ("Msg.Path", "{Call}, {Band}: {Route}, beam {Heading} degrees. {Day}.", "Path to Selected Station; {Route} e.g. long path likely, {Day} e.g. Good, best 1400 to 1700 UTC"),
            ("Msg.PathNoGrid", "No grid known for {Call}.", "Path to Selected Station: the station's grid is not known"),
            ("Msg.KeyMainWindowOnly", "{Key} works in the main window", "Radio window: a hotkey that does nothing there"),
            ("Msg.PathNoStation", "Select a station first.", "Path to Selected Station: nothing selected"),
            ("Msg.BestNow", "{Call}: {Band} now, {Word}{Until}.", "Best Times: workable now; {Until} e.g. \", until 0200 UTC\" or \", all day\""),
            ("Msg.BestLongShot", "{Call}: long shot now on {Band}{Until}.", "Best Times: only marginal now"),
            ("Msg.BestNotNow", "{Call}: not now.", "Best Times: no band open now"),
            ("Msg.BestNext", "Next: {Windows}.", "Best Times: the next good windows"),
            ("Msg.BestStorm", "Storm forecast {Days}.", "Best Times: days this week a forecast storm reaches the path"),
            ("Msg.BestNoBand", "{Call}: your license has no {Mode} band to predict.", "Best Times: the license class allows no band in this mode"),
            ("Msg.BestTooClose", "{Call} is too close for a prediction.", "Best Times: under 300 kilometers"),
            ("Msg.TxOffCatKey", "Transmit is off because the radio stopped answering CAT. Press {Key} to transmit again.", "a transmit start refused while transmit is off after a CAT loss"),
            ("Msg.TxOffCatNoKey", "Transmit is off because the radio stopped answering CAT. Use the Transmit on button to transmit again.", "the same, with no Transmit On hotkey assigned"),
            ("Msg.TransmitOn", "Transmit on.", "Transmit On: transmit turned back on"),
            ("Msg.TransmitOnNothing", "Transmit was not stopped by a CAT loss.", "Transmit On pressed when there is nothing to turn back on"),
            ("Msg.AudioInExplained", "Audio in {Level} dB, {Hint}", "receive audio level, Explain meter readings on"),
            ("Msg.SMeter", "S-meter {Reading}", "receive S-meter, Explain meter readings on"),
            ("Msg.SMeterPlus", "S9 plus {Db} dB", "S-meter above S9"),
            ("Msg.SwrGood", "good", "SWR hint"),
            ("Msg.SwrAcceptable", "acceptable", "SWR hint"),
            ("Msg.SwrHigh", "high", "SWR hint"),
            ("Msg.SwrVeryHigh", "very high, check antenna", "SWR hint"),
            ("Msg.AlcClean", "clean", "ALC hint"),
            ("Msg.AlcLittleHigh", "a little high, reduce audio", "ALC hint"),
            ("Msg.AlcHigh", "high, reduce audio", "ALC hint"),
            ("Msg.AudioInLow", "low", "audio-in hint"),
            ("Msg.AudioInGood", "good", "audio-in hint"),
            ("Msg.AudioInHot", "hot", "audio-in hint"),
            ("Msg.AudioInClipping", "too hot, clipping", "audio-in hint"),
            ("Msg.SlotFor", "for {BandMode}", "slot analysis report: the band and mode it was for"),
            ("Msg.SlotResult", "Transmit slot analysis{For}: even period {Even} Hz, odd period {Odd} Hz.", "slot analysis report, both periods"),
            ("Msg.SlotEvenOnly", "Transmit slot analysis{For} incomplete: only the even period had usable data, {Even} Hz.", "slot analysis report, even period only"),
            ("Msg.SlotOddOnly", "Transmit slot analysis{For} incomplete: only the odd period had usable data, {Odd} Hz.", "slot analysis report, odd period only"),
            ("Msg.SlotNotEnough", "Transmit slot analysis{For} incomplete: not enough decodes to analyze the transmit slot.", "slot analysis report, not enough decodes"),
            ("List.RawTitle", "Raw decodes", "the Raw Decodes list: its label and spoken name"),
            ("List.SpotWatchTitle", "Spot Watch", "the Spot Watch list: its label and spoken name"),
            ("List.SmartModeTitle", "Smart Mode stations", "the Smart Mode stations window: its title and its list's spoken name"),
        };

        // The file's sections, by topic (operator, 2026-10-02: "so I can find things faster").
        // Grouping only -- a key means the same in any section. Listed in file order.
        internal static readonly string[] Sections =
        {
            "STATUS LINE", "LIST TITLES AND SIDE NAMES", "RECEIVE SUMMARY", "QSO", "SMART MODE AND STATION WATCH", "STATION TAGS",
            "BLOCKING", "RADIO, TUNING AND METERS", "CLOCK", "TRANSMIT SLOT ANALYSIS", "LOGBOOK, PROFILES AND SETTINGS",
        };

        internal static string SectionOf(string key)
        {
            string k = key ?? "";
            bool Msg(params string[] starts) => starts.Any(x => k.StartsWith("Msg." + x, StringComparison.Ordinal));
            if (k.StartsWith("Status.")) return "STATUS LINE";
            if (k.StartsWith("Side.") || k.StartsWith("List.")) return "LIST TITLES AND SIDE NAMES";
            if (k.StartsWith("Summary.")) return "RECEIVE SUMMARY";
            if (k.StartsWith("Tag.")) return "STATION TAGS";
            if (k.StartsWith("Fact.") || Msg("Replying", "NoLongerAvailable", "NoCallSelected", "NotInQueue", "NoCallOnLine",
                    "NotConnectedCall", "SelectCallsManually", "ManualCall", "PartnerWorkingOther", "RepeatLimit", "TxHalted"))
                return "QSO";
            if (Msg("Smart", "Still", "Watch", "MinuteOne", "MinuteMany")) return "SMART MODE AND STATION WATCH";
            if (Msg("Blocked", "AlreadyBlocked", "BlockingTemporarily", "IsBlocked", "IgnoredNotDx")) return "BLOCKING";
            if (Msg("Clock")) return "CLOCK";
            if (Msg("AnalyzingSlot", "StillAnalyzingSlot", "Slot")) return "TRANSMIT SLOT ANALYSIS";
            if (Msg("Logbook", "Profile", "Customizations", "SharedSettings", "EngineRestarting", "Hotkeys"))
                return "LOGBOOK, PROFILES AND SETTINGS";
            return "RADIO, TUNING AND METERS";
        }

        // Known, in file order: by section, then as listed above.
        internal static IEnumerable<(string Key, string Default, string Note)> InFileOrder() =>
            Known.Select((k, i) => (k, i))
                 .OrderBy(x => Array.IndexOf(Sections, SectionOf(x.k.Key))).ThenBy(x => x.i)
                 .Select(x => x.k);

        private static Dictionary<string, string> _overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // The file in use (set by Load): the shared Wording.txt, or a profile's own file
        // (Profiles\Wording\<profile>.txt) -- the wording editor saves there.
        internal static string FilePath { get; private set; }

        internal static bool IsChanged(string key) => _overrides.ContainsKey(key);

        // Silent (operator, 2026-10-02): an entry set to "" is neither said nor shown -- the
        // file writes it as key = "". The wording editor's Silent box sets it.
        internal static bool IsSilent(string key) => _overrides.TryGetValue(key, out string v) && v.Length == 0;
        internal static void SetSilent(string key, bool silent)
        {
            if (silent) _overrides[key] = "";
            else if (IsSilent(key)) _overrides.Remove(key);
            Changed?.Invoke();
        }
        internal static string DefaultOf(string key) => Known.FirstOrDefault(k => k.Key == key).Default ?? "";
        internal static string NoteOf(string key) => Known.FirstOrDefault(k => k.Key == key).Note ?? "";

        // A short spoken name for the wording editor's list: from the key itself ("Msg.BandChanged"
        // -> "Band changed"), abbreviations kept (DXCC, POTA, TX1, CQ), a few unclear ones named.
        private static readonly Dictionary<string, string> ShortNames = new Dictionary<string, string>
        {
            ["Status.Heading"] = "Status box name",
            ["List.RawTitle"] = "Raw Decodes title",
            ["List.SpotWatchTitle"] = "Spot Watch title",
            ["List.SmartModeTitle"] = "Smart Mode window title",
            ["List.Title"] = "List title",
            ["List.TitleSpoken"] = "List spoken name",
            ["Summary.Stations.One"] = "Stations, one",
            ["Summary.Stations.Many"] = "Stations, several",
            ["Msg.Still"] = "Still (repeat word)",
            ["Msg.HoundFt8Only"] = "Hound FT8 only",
            ["Summary.None"] = "None (no stations)",
        };

        private static readonly HashSet<string> Acronyms = new HashSet<string>
            { "DXCC", "POTA", "SOTA", "CQ", "RX", "TX", "SWR", "ALC", "CAT", "QSO", "QRZ", "LOTW", "FT8", "FT4", "FT2", "WAS", "PSK", "DX" };

        internal static string ShortName(string key)
        {
            if (ShortNames.TryGetValue(key ?? "", out string n)) return n;
            string rest = (key ?? "").Contains('.') ? key.Substring(key.IndexOf('.') + 1) : (key ?? "");
            var words = System.Text.RegularExpressions.Regex.Matches(rest.Replace(".", " "),
                @"[A-Z]+(?=[A-Z][a-z])|[A-Z]?[a-z]+|[A-Z]+[0-9]*|[0-9]+")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).ToList();
            if (words.Count == 0) return key ?? "";
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i];
                bool acronym = w.Length > 1 && w.All(c => char.IsUpper(c) || char.IsDigit(c));
                if (Acronyms.Contains(w.ToUpperInvariant())) words[i] = w.ToUpperInvariant();
                else if (!acronym) words[i] = i == 0 ? char.ToUpperInvariant(w[0]) + w.Substring(1).ToLowerInvariant() : w.ToLowerInvariant();
            }
            return string.Join(" ", words);
        }

        // The wording editor: words for one entry (null/empty = back to the built-in words).
        internal static void Set(string key, string words)
        {
            if (string.IsNullOrEmpty(words) || words == DefaultOf(key)) _overrides.Remove(key);
            else _overrides[key] = words;
            Changed?.Invoke();
        }

        // Raised whenever the words change (the file read at start, an edit in the wording
        // editor) -- what shows words on screen once, like the list titles, refreshes on it.
        internal static event Action Changed;
        // Tests: how many of the listeners belong to this object.
        internal static int ChangedListenersFor(object target) =>
            Changed == null ? 0 : Changed.GetInvocationList().Count(d => ReferenceEquals(d.Target, target));

        // Writes the whole file in section order: changed entries as "key = words", the rest
        // commented out. Returns null, or why it could not be written.
        internal static string Save()
        {
            if (string.IsNullOrEmpty(FilePath)) return "no settings folder";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, Template(), new UTF8Encoding(false));
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        internal static string Get(string key)
        {
            if (_overrides.TryGetValue(key, out string v)) return v;
            foreach (var k in Known) if (k.Key == key) return k.Default;
            return key;
        }

        internal static string Fill(string key, params (string Name, string Value)[] values)
        {
            string s = Get(key);
            foreach (var (name, value) in values) s = s.Replace("{" + name + "}", value ?? "");
            // The live limits and counters (NotificationVariableRegistry) work here too.
            if (s.IndexOf('{') >= 0)
                foreach (var kv in NotificationVariableRegistry.CurrentLiveValues()) s = s.Replace("{" + kv.Key + "}", kv.Value);
            return s;
        }

        // Startup (and the editor's switch between shared and profile wording): read the file at
        // `path`, or write it (all commented out) when there is none or it is empty. Returns a
        // line for the debug log, or null.
        internal static string Load(string path)
        {
            if (TestModeGuard.IsTestMode) return null;
            FilePath = path;
            string name = Path.GetFileName(path);
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    _overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, Template(), new UTF8Encoding(false));
                    Changed?.Invoke();
                    return null;
                }
                string[] lines = File.ReadAllLines(path);
                _overrides = Parse(lines);
                Changed?.Invoke();
                // A file in the old four-section layout is rewritten once, organized by topic, with
                // the operator's own entries kept (a backup copy is made first).
                if (!lines.Any(l => l.StartsWith(LayoutMarker, StringComparison.Ordinal)))
                {
                    File.Copy(path, path + ".before-sections-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak", true);
                    BackupRetention.Prune(Path.GetDirectoryName(path), Path.GetFileName(path) + ".before-*.bak");
                    File.WriteAllText(path, Template(), new UTF8Encoding(false));
                    return $"wording: {name} reorganized by topic ({_overrides.Count} own entr{(_overrides.Count == 1 ? "y" : "ies")} kept)";
                }
                // Kept up to date (operator, 2026-10-05): an entry added in a later version, or a '#'
                // line still showing built-in words that have since changed, rewrites the file in
                // section order -- each entry in its own section, every '#' line showing the words
                // Jimmy Next really uses, the operator's own entries kept, a backup made first.
                if (NeedsRefresh(lines))
                {
                    File.Copy(path, path + ".before-update-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak", true);
                    BackupRetention.Prune(Path.GetDirectoryName(path), Path.GetFileName(path) + ".before-*.bak");
                    File.WriteAllText(path, Template(), new UTF8Encoding(false));
                    return $"wording: {name} brought up to date ({_overrides.Count} own entr{(_overrides.Count == 1 ? "y" : "ies")} kept)";
                }
                return _overrides.Count > 0 ? $"wording: {_overrides.Count} entr{(_overrides.Count == 1 ? "y" : "ies")} from {path}" : null;
            }
            catch (Exception ex)
            {
                _overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Changed?.Invoke();
                return $"wording: {name} not read ({ex.Message}); built-in wording used";
            }
        }

        // True when the file lacks an entry Jimmy Next knows, or a '#' line shows words that are
        // no longer the built-in ones -- Load then rewrites it (see there).
        internal static bool NeedsRefresh(IEnumerable<string> lines)
        {
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in lines ?? Enumerable.Empty<string>())
            {
                string line = raw.Trim();
                string body = line.TrimStart('#', ' ', '	');
                int eq = body.IndexOf('=');
                if (eq <= 0) continue;
                string key = body.Substring(0, eq).Trim();
                var known = Known.FirstOrDefault(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (known.Key == null) continue;
                listed.Add(known.Key);
                if (line.StartsWith("#") && body.Substring(eq + 1).Trim() != Shown(known.Default)) return true;
            }
            return Known.Any(k => !listed.Contains(k.Key));
        }

        // "key = words" lines; '#' starts a comment line; unknown keys and blank words are ignored.
        internal static Dictionary<string, string> Parse(IEnumerable<string> lines)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in lines ?? Enumerable.Empty<string>())
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string words = line.Substring(eq + 1).Trim();
                // "words in quotes" are kept exactly, spaces included (e.g. a separator " ");
                // "" alone means silent -- neither said nor shown.
                bool quoted = words.Length >= 2 && words[0] == '"' && words[words.Length - 1] == '"';
                if (quoted) words = words.Substring(1, words.Length - 2);
                if ((words.Length > 0 || quoted) && Known.Any(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) d[key] = words;
            }
            return d;
        }

        internal static void SetForTest(Dictionary<string, string> overrides) =>
            _overrides = overrides ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Bumped when the sections change, so a file in an older layout is reorganized once.
        private const string LayoutMarker = "# Layout: by topic, v2";

        internal static string Template()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Jimmy Next wording. Remove the '#' in front of a line and change the words after '='.");
            sb.AppendLine("# Read when Jimmy Next starts. A line left with '#' keeps the built-in wording.");
            sb.AppendLine("# Words in {braces} are filled in by Jimmy Next; keep them.");
            sb.AppendLine("# [SECTIONS] only group the lines; an entry means the same in any section.");
            sb.AppendLine(LayoutMarker + " -- " + string.Join(", ", Sections.Select(x => x.ToLowerInvariant())) + ".");
            foreach (var group in InFileOrder().GroupBy(k => SectionOf(k.Key)))
            {
                sb.AppendLine();
                sb.AppendLine("[" + group.Key + "]");
                foreach (var (key, def, note) in group)
                {
                    sb.AppendLine();
                    sb.AppendLine("# " + note);
                    sb.AppendLine(_overrides.TryGetValue(key, out string own)
                        ? key + " = " + Shown(own)
                        : "# " + key + " = " + Shown(def));
                }
            }
            return sb.ToString();
        }

        // Built-in words as the file shows them: in quotes when spaces at either end matter.
        private static string Shown(string def) => def.Length == 0 || def != def.Trim() ? "\"" + def + "\"" : def;
    }
}
