namespace WSJTX_Controller
{
    // Phase 4g of the self-sufficiency plan: settings for Jimmy's native engine, modeled on
    // RadioSettings.cs's LoadFromIni/SaveToIni pattern.
    //
    // MyCall/MyGrid exist here, not in JimmySettings, because they're operationally load-bearing
    // for the native engine specifically: the engine host needs them BEFORE it can send its own
    // first Status message -- it IS the process that reports MyCall/MyGrid, so it needs the
    // answer already, not a circular wait for itself to report it.
    public class NativeEngineSettings
    {
        public string MyCall { get; set; } = "";
        public string MyGrid { get; set; } = "";

        // Empty = system default input device (cpal's own default-device pick). Matches the
        // device-name strings tempo_audio::device::available_devices() returns (see
        // EngineHost/examples/list_devices.rs) -- Options > Radio's audio-device picker
        // sources its choices from the same enumeration.
        public string AudioInputDevice { get; set; } = "";

        // Phase 4 TX Stage 4: where TX audio actually plays. Empty = system default output --
        // before this field existed, TX audio ALWAYS went to the system default regardless of
        // what (if anything) the operator expected, since there was nowhere to configure it.
        // Matters because the radio's own audio interface is very often NOT the Windows default
        // output device.
        public string AudioOutputDevice { get; set; } = "";

        // 2026-09-23 redesign: Options > Decode Engine's "Radio input/output master level
        // percent" controls now drive the Windows ENDPOINT (device) master volume for the
        // devices above (AudioEndpointMasterVolume), not the engine's own per-application
        // Volume Mixer session level. Percent 0-100; null = never set. When null, Controller.
        // ApplyRadioMasterAudioLevels reads the device's own CURRENT Windows master level
        // instead of forcing one, then adopts that reading as the new saved baseline -- so a
        // fresh profile never silently changes a level the operator never touched in Jimmy.
        // Reapplied at startup, on an Engine Host restart, and whenever the selected device
        // changes (all three funnel through Controller.ApplyEngineMode).
        public int? InputMasterLevelPercent { get; set; }
        public int? OutputMasterLevelPercent { get; set; }

        // 2026-09-23 redesign: the Decode Engine tab's Output level control used to drive this
        // PER-APPLICATION Windows render session level for jimmy-engine-host.exe directly
        // (ProcessAudioSessionVolume) -- it now drives the device MASTER level above instead.
        // Kept as a hidden, ini-only setting (no UI control), always 100 unless hand-edited in
        // the ini, applied once the Engine Host's own render session becomes available -- see
        // WsjtxClient.Direct.cs's ApplyEngineOutputAppLevelOnceAvailable.
        //
        // 2026-09-26: the matching hidden INPUT setting (engineAudioInputAppLevel) is removed
        // entirely, and its old ini key deleted on save. Windows ties a shared-mode capture
        // session's volume to the endpoint master volume, so applying it overwrote the saved
        // InputMasterLevelPercent above on every startup. The input master level is the only
        // input control.
        public int EngineAudioOutputAppLevel { get; set; } = 100;
        private const string RetiredInputAppLevelKey = "engineAudioInputAppLevel";

        // 2026-09-28 (operator request): how long an Alt+T tune carrier runs before the engine
        // releases it (Nexus settings.tune_timeout_secs, stock 12 s -- too short to finish a
        // tune-up). Ini only (tuneTimeoutSeconds), no Options control. Nexus itself never holds
        // a tune longer than 60 s whatever this says, so 1-60 is the whole usable range.
        public const int MaxTuneTimeoutSeconds = 60;
        public int TuneTimeoutSeconds { get; set; } = 60;

        // 2026-09-28: Nexus's internet time check (settings.clock_check) -- Options > General.
        // On: the engine measures the PC clock against time servers and corrects TX / decode
        // timing by the offset. Off: no network time queries at all.
        // DEFAULT OFF (operator decision 2026-09-29): with it on, Nexus may run an elevated
        // Windows Time repair (clockdiag run_repair_elevated) and Windows shows an admin (UAC)
        // prompt -- live on a laptop without Dimension 4. Jimmy cannot turn off only the repair
        // without changing Nexus. A saved "clockCheck" setting still wins.
        public bool ClockCheck { get; set; } = false;

        // 2026-11-09: Nexus's Settings.log_space_weather -- the solar flux, K index and (when NOAA
        // has issued it) the day's A index saved with each new contact (ADIF SFI/K_INDEX/A_INDEX).
        // Options > Logbook. Default on (operator decision 2026-11-09).
        public bool LogSpaceWeather { get; set; } = true;

        // 2026-11-22: Nexus's Settings.station_power_w (0 = not set) and, Nexus 1.25 (#534),
        // log_station_power_with_amp. Options > General. Logging only.
        public int StationPowerW { get; set; }
        public bool LogStationPowerWithAmp { get; set; }

        // 2026-12-10: the profile's antenna, as a Nexus station profile holds it -- the description
        // as typed (logged as MY_ANTENNA), the antenna type ("" = not chosen, else one of
        // AntennaKinds), whether the beam can be turned (Nexus reads that from a rotator; Jimmy
        // has none) and the antenna gain in dBi (Nexus's ant_tx_gain_dbi, 0 = not set). Options >
        // General, each profile its own. Sent to the engine as SET_STATION_ANTENNA.
        public string Antenna { get; set; } = "";
        public string AntennaKind { get; set; } = "";
        public bool AntennaRotatable { get; set; }
        public double AntennaGainDbi { get; set; }

        // The seven types the Open Spotting Network takes, spelled as it spells them, with the
        // names Options shows (tempo_app::osn::ANTENNA_KINDS).
        internal static readonly (string Kind, string Name)[] AntennaKinds =
        {
            ("dipole", "Dipole"), ("vertical", "Vertical"), ("yagi", "Yagi or other beam"), ("loop", "Loop"),
            ("endfed", "End-fed"), ("magloop", "Magnetic loop"), ("other", "Other"),
        };

        internal string AntennaCommand() =>
            "SET_STATION_ANTENNA " + System.Text.Json.JsonSerializer.Serialize(new
            {
                antenna = (Antenna ?? "").Trim(),
                kind = AntennaKind ?? "",
                rotatable = AntennaRotatable,
                gainDbi = AntennaGainDbi,
            });

        // UDP-to-Direct parity/cleanup pass, 2026-08-12: the "talk over classic WSJT-X UDP
        // instead of Direct" choice (UseDirectEngine) is retired as a production option -- UDP
        // mode never had a working way to tell jimmy-engine-host.exe to actually enable
        // transmit (EnableTx() there only ever set a local flag, unlike DirectSetTxEnabled's
        // explicit SET_TX_ENABLED command), so it was never a real fallback, only a leftover
        // from when Jimmy spoke to an external, real WSJT-X. ApplyEngineMode() now always uses
        // Direct outside of TestModeGuard.IsTestMode (replay tests still force classic UDP,
        // unchanged -- see that method's own comment). See WsjtxClient.Direct.cs.
        // Preservation contract (2.0.64 audit): every field here is read back ONLY when its key
        // exists, so a missing key preserves whatever is already in memory rather than resetting
        // to the "" default -- an upgrade that adds new keys never disturbs existing ones. Just as
        // important on the other side: nothing anywhere writes a *resolved* or *fallback* audio
        // device name back into these fields. AudioInputDevice/AudioOutputDevice are set only
        // here (from the INI) and in OptionsDlg.SaveRadioTab (from the operator's own combo
        // text). A saved device that Windows has since renamed / unplugged stays exactly as the
        // operator left it; the engine falls back to the system default at runtime, and the saved
        // name resolves again once the device reappears. Do not "helpfully" persist the
        // system-default fallback over a stored name.
        // The station grid in one form everywhere: trimmed, all capitals (EN34RN). A grid saved
        // by an earlier version as EN34rn reads back in capitals, so new contacts and the
        // contact editor agree without the operator saving Options again.
        internal static string NormalizeGrid(string grid) => (grid ?? "").Trim().ToUpperInvariant();

        public void LoadFromIni(IniFile ini)
        {
            if (ini.KeyExists("nativeEngineMyCall")) MyCall = ini.Read("nativeEngineMyCall");
            if (ini.KeyExists("nativeEngineMyGrid")) MyGrid = NormalizeGrid(ini.Read("nativeEngineMyGrid"));
            if (ini.KeyExists("nativeEngineAudioDevice")) AudioInputDevice = ini.Read("nativeEngineAudioDevice");
            if (ini.KeyExists("nativeEngineAudioOutputDevice")) AudioOutputDevice = ini.Read("nativeEngineAudioOutputDevice");
            if (ini.KeyExists("radioInputMasterLevelPercent")
                && int.TryParse(ini.Read("radioInputMasterLevelPercent"), out int inMaster)
                && inMaster >= 0 && inMaster <= 100)
                InputMasterLevelPercent = inMaster;
            if (ini.KeyExists("radioOutputMasterLevelPercent")
                && int.TryParse(ini.Read("radioOutputMasterLevelPercent"), out int outMaster)
                && outMaster >= 0 && outMaster <= 100)
                OutputMasterLevelPercent = outMaster;
            if (int.TryParse(ini.Read("engineAudioOutputAppLevel"), out int outApp) && outApp >= 0 && outApp <= 100)
                EngineAudioOutputAppLevel = outApp;
            if (int.TryParse(ini.Read("tuneTimeoutSeconds"), out int tune) && tune >= 1)
                TuneTimeoutSeconds = System.Math.Min(tune, MaxTuneTimeoutSeconds);
            if (ini.KeyExists("clockCheck")) ClockCheck = ini.Read("clockCheck") != "False";
            if (ini.KeyExists("logSpaceWeather")) LogSpaceWeather = ini.Read("logSpaceWeather") != "False";
            if (ini.KeyExists("stationPowerW") && int.TryParse(ini.Read("stationPowerW"), out int spw)) StationPowerW = System.Math.Max(0, System.Math.Min(2000, spw));
            if (ini.KeyExists("logStationPowerWithAmp")) LogStationPowerWithAmp = ini.Read("logStationPowerWithAmp") == "True";
            if (ini.KeyExists("stationAntenna")) Antenna = ini.Read("stationAntenna") ?? "";
            if (ini.KeyExists("stationAntennaKind"))
            {
                string k = (ini.Read("stationAntennaKind") ?? "").Trim().ToLowerInvariant();
                AntennaKind = System.Array.Exists(AntennaKinds, x => x.Kind == k) ? k : "";
            }
            if (ini.KeyExists("stationAntennaRotatable")) AntennaRotatable = ini.Read("stationAntennaRotatable") == "True";
            if (ini.KeyExists("stationAntennaGainDbi")
                && double.TryParse(ini.Read("stationAntennaGainDbi"), System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out double g)
                && g >= -30 && g <= 40)
                AntennaGainDbi = g;
        }

        public void SaveToIni(IniFile ini)
        {
            ini.Write("nativeEngineMyCall", MyCall);
            ini.Write("nativeEngineMyGrid", MyGrid);
            ini.Write("nativeEngineAudioDevice", AudioInputDevice);
            ini.Write("nativeEngineAudioOutputDevice", AudioOutputDevice);
            if (InputMasterLevelPercent.HasValue)
                ini.Write("radioInputMasterLevelPercent", InputMasterLevelPercent.Value.ToString());
            if (OutputMasterLevelPercent.HasValue)
                ini.Write("radioOutputMasterLevelPercent", OutputMasterLevelPercent.Value.ToString());
            if (ini.KeyExists(RetiredInputAppLevelKey)) ini.DeleteKey(RetiredInputAppLevelKey);
            ini.Write("engineAudioOutputAppLevel", EngineAudioOutputAppLevel.ToString());
            ini.Write("tuneTimeoutSeconds", TuneTimeoutSeconds.ToString());
            ini.Write("clockCheck", ClockCheck ? "True" : "False");
            ini.Write("logSpaceWeather", LogSpaceWeather ? "True" : "False");
            ini.Write("stationPowerW", StationPowerW.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ini.Write("logStationPowerWithAmp", LogStationPowerWithAmp ? "True" : "False");
            ini.Write("stationAntenna", (Antenna ?? "").Trim());
            ini.Write("stationAntennaKind", AntennaKind ?? "");
            ini.Write("stationAntennaRotatable", AntennaRotatable ? "True" : "False");
            ini.Write("stationAntennaGainDbi", AntennaGainDbi.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
