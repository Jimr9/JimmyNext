using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // WSPR (2026-12-22): its own window, its own lists, its own Options page; the FT station
    // list, Smart Mode and calling never see a WSPR decode. The engine runs one mode at a time:
    // entering WSPR switches the engine's tier (which moves the radio to the band's WSPR dial and
    // halts any transmission); leaving goes back to the FT mode, and the dial, it came from.
    // The beacon keys only with Transmit ticked in the WSPR window, a transmit percent above 0
    // and a power set on the Options WSPR page -- the engine refuses to beacon without a power.
    public partial class WsjtxClient
    {
        internal const string WsprMode = "WSPR";
        internal const string WsprPercentKey = "wsprTxPercent";
        internal const string WsprPowerKey = "wsprPowerDbm";
        internal const string WsprFreqStepKey = "wsprFreqStep";

        // The WSPR window's Frequency box (FrequencyBox, 2026-12-24).
        internal long WsprDialHz => (long)dialFrequency;
        internal int WsprFreqStepHz() => ChatModes.Int(ReadSetting, WsprFreqStepKey, 1, 10000, 10);

        internal string WsprGoToHz(long hz)
        {
            if (!InWspr) return "WSPR is not on.";
            int? b = FreqToBandIdx(hz / 1e6);
            if (b == null) return $"{ChatModes.MHzText(hz)} is not on a band Jimmy Next knows.";
            RetuneBand((int)b, (uint)hz, "WsprGoTo", "USB");
            return null;
        }
        internal bool InWspr => mode == WsprMode;

        internal readonly WsprHeardList WsprHeard = new WsprHeardList();
        internal List<string> WsprHeardMeRows = new List<string>();
        internal string WsprHeardMeStatus = "Not checked yet.";

        private string _wsprReturnMode = "FT8";
        private ulong _wsprReturnDialHz;
        private int? _wsprReturnBandIdx;
        private bool _wsprReturnPending;
        private bool _wsprTxOn;
        private WsprWindow _wsprWindow;
        private System.Windows.Forms.Timer _wsprHeardMeTimer;
        private bool _wsprHeardMeInFlight;
        private readonly HashSet<string> _wsprSeen = new HashSet<string>();
        private ulong _wsprSeenSlot;

        // Options > WSPR. 20 percent is the usual share; 0 dBm means "not set yet".
        internal int WsprTxPercent =>
            int.TryParse(ctrl?.SettingsIni?.Read(WsprPercentKey), out var p) && p >= 0 && p <= 100 ? p : DefaultWsprTxPercent;
        internal const int DefaultWsprTxPercent = 20;
        internal int WsprPowerDbm =>
            int.TryParse(ctrl?.SettingsIni?.Read(WsprPowerKey), out var d) && d >= 0 && d <= 60 ? d : 0;

        internal bool WsprTxOn => _wsprTxOn;

        // The protocol menu and the WSPR window's Close both come here.
        public void EnterWspr()
        {
            if (InWspr) { ShowWsprWindow(); return; }
            if (!_directConnected)
            {
                Notify?.Publish(new ErrorWarningEvent(ErrorSeverity.Warning, "WSPR is not available", "the engine is not connected"));
                return;
            }
            // From the chat window, back to where FT was before it.
            _wsprReturnMode = InChat ? _chatReturnMode : supportedModes.Contains(mode) ? mode : "FT8";
            _wsprReturnDialHz = InChat ? _chatReturnDialHz : dialFrequency;
            _wsprReturnBandIdx = InChat ? _chatReturnBandIdx : bandIdx;
            _wsprTxOn = false;
            DirectSetBeacon(WsprTxPercent, WsprPowerDbm);
            SetOperatingMode(WsprMode);
        }

        // toMode null: back to the FT mode and dial WSPR was entered from.
        public void LeaveWspr(string toMode = null)
        {
            if (!InWspr) return;
            string target = string.IsNullOrEmpty(toMode) ? _wsprReturnMode : toMode;
            if (!supportedModes.Contains(target)) target = "FT8";
            _wsprReturnPending = target == _wsprReturnMode;
            if (_wsprTxOn) { _wsprTxOn = false; DirectSetTxEnabled(false); }
            SetOperatingMode(target);
        }

        // Called by SetOperatingMode once the engine has confirmed a mode change.
        private void OnOperatingModeApplied(string previousMode, string newMode)
        {
            WatchRadioMode();
            OnChatModeApplied(previousMode, newMode);   // the chat window in or out (Protocols\Chat)
            if (newMode == WsprMode && previousMode != WsprMode)
            {
                // Coming back to WSPR in the same session picks up where it left off: the Heard
                // list is kept (each station is still announced only once per band).
                _wsprSeen.Clear();
                // WSPR has no 60 m dial: go to 40 m rather than sit outside every WSPR receiver.
                if (bandIdx is int b && WsprBandPlan.DialHz(b) == null) RetuneBand(3, "WsprNo60m");
                ShowWsprWindow();
                StartWsprHeardMe();
            }
            else if (previousMode == WsprMode && newMode != WsprMode)
            {
                _wsprTxOn = false;
                StopWsprHeardMe();
                CloseWsprWindowQuietly();
                bool retune = _wsprReturnPending && newMode == _wsprReturnMode && bandIdx is int b
                    && b == _wsprReturnBandIdx && _wsprReturnDialHz > 0
                    && bandToFreq(b) is decimal homeKHz && (ulong)(homeKHz * 1000) != _wsprReturnDialHz;
                if (retune)
                {
                    _dialMovedFirstHz = 0;
                    RetuneBand((int)bandIdx, (uint)_wsprReturnDialHz, "WsprReturn", bandToSideband((int)bandIdx));
                }
                if (!ChatModes.IsChat(newMode)) HoldFtDialForReturn(retune ? _wsprReturnDialHz : 0);
                _wsprReturnPending = false;
            }
            FinishDialMovedFirst(newMode);
        }

        // The WSPR window's Transmit box.
        internal string SetWsprTransmit(bool on)
        {
            if (!InWspr) return "Not in WSPR.";
            if (on)
            {
                if (WsprPowerDbm <= 0) return "Set your beacon power on the WSPR page in Options first.";
                if (WsprTxPercent <= 0) return "Transmit percent is 0 on the WSPR page in Options, so the beacon would never send.";
                DirectSetBeacon(WsprTxPercent, WsprPowerDbm);
                _wsprTxOn = true;
                DirectSetTxEnabled(true);
            }
            else
            {
                _wsprTxOn = false;
                DirectSetTxEnabled(false);
            }
            _wsprWindow?.RefreshStatus();
            return null;
        }

        // The Halt key in the WSPR window: the beacon on the air stops now (HALT_TX also turns the
        // engine's transmit off), and Transmit stays off until the operator checks it again.
        internal void WsprHalt()
        {
            if (!InWspr) return;
            if (_directConnected) DirectSendHaltTx();
            _wsprTxOn = false;
            _wsprWindow?.RefreshStatus();
        }

        internal void TestSetWsprTxOn(bool on) => _wsprTxOn = on;

        // Options OK: the new percent and power reach the engine at once.
        internal void ApplyWsprSettings()
        {
            if (_directConnected) DirectSetBeacon(WsprTxPercent, WsprPowerDbm);
            _wsprWindow?.RefreshStatus();
        }

        internal string WsprStatusText()
        {
            string band = CurrentBandStr ?? "band unknown";
            if (!_wsprTxOn) return $"{LinkProblemText()}WSPR, {band}, listening only.";
            return $"{LinkProblemText()}WSPR, {band}, transmitting about {WsprTxPercent} percent of periods at {WsprPowerDbm} dBm.";
        }

        private void DirectSetBeacon(int percent, int dbm)
        {
            EnqueueDirectCommand($"SET_BEACON {percent} {dbm}", resp =>
            {
                if (resp == null || !resp.StartsWith("OK"))
                    DebugOutput($"{Time()} [WSPR] SET_BEACON {percent} {dbm} did not return OK (response: {(resp ?? "<no response>")})");
            });
        }

        // DirectApplyDecodesBody hands every poll's decodes here while in WSPR.
        private void WsprApplyDecodes(DirectSnapshot snap)
        {
            if (snap?.RecentDecodes == null) return;
            if (snap.Radio != null && snap.Radio.Slot != _wsprSeenSlot) { _wsprSeenSlot = snap.Radio.Slot; _wsprSeen.Clear(); }
            string band = CurrentBandStr ?? "";
            DateTime heardAt = WsprPeriodStartUtc(snap.Radio?.Slot ?? 0, DateTime.UtcNow);
            bool changed = false;
            foreach (var row in snap.RecentDecodes)
            {
                if (row.Mine || string.IsNullOrEmpty(row.From) || row.From.Contains("...")) continue;
                if (!_wsprSeen.Add($"{row.From}|{row.Message}|{row.Snr}")) continue;
                changed = true;
                string call = row.From.Trim('<', '>');
                if (WsprHeard.Add(call, row.Grid, row.Snr, band, heardAt))
                {
                    string dist = WsprHeardList.SpokenDistance(myGrid, row.Grid);
                    Notify?.Publish(new WsprHeardEvent(SC(call), dist.Length > 0 ? dist : "distance unknown", row.Snr, band));
                }
            }
            if (changed) _wsprWindow?.RefreshHeard();
        }

        // The start of the 2-minute period a WSPR decode was heard in, as WSPR programs show it.
        // RadioStatus.Slot is the Unix-time period index one past the audio (as the FT clock
        // check reads it); without one, the even minute before now.
        internal static DateTime WsprPeriodStartUtc(ulong slot, DateTime nowUtc)
        {
            if (slot > 0) return DateTimeOffset.FromUnixTimeSeconds((long)(slot - 1) * 120L).UtcDateTime;
            var m = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, nowUtc.Minute, 0, DateTimeKind.Utc);
            return m.AddMinutes(-(m.Minute % 2)).AddMinutes(-2);
        }

        private void StartWsprHeardMe()
        {
            if (_wsprHeardMeTimer == null)
            {
                // wspr.live asks for no more than one query per few minutes; Nexus polls every 5.
                _wsprHeardMeTimer = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
                _wsprHeardMeTimer.Tick += (s, e) => RefreshWsprHeardMe();
            }
            _wsprHeardMeTimer.Start();
            RefreshWsprHeardMe();
        }

        private void StopWsprHeardMe() => _wsprHeardMeTimer?.Stop();

        internal void RefreshWsprHeardMe()
        {
            if (_wsprHeardMeInFlight || !InWspr) return;
            if (string.IsNullOrEmpty(myCall)) { WsprHeardMeStatus = "Set your callsign first."; _wsprWindow?.RefreshHeardMe(); return; }
            _wsprHeardMeInFlight = true;
            WsprHeardMeStatus = "Checking wspr.live.";
            _wsprWindow?.RefreshHeardMe();
            string grid = myGrid;
            Task.Run(() => ExternalDataClient.WsprHeardMe()).ContinueWith(t =>
            {
                string resp = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                var rows = new List<string>();
                string status;
                if (resp != null && resp.StartsWith("OK "))
                {
                    try
                    {
                        using (var doc = JsonDocument.Parse(resp.Substring(3)))
                        {
                            foreach (var r in doc.RootElement.EnumerateArray())
                            {
                                string rx = r.TryGetProperty("rxCall", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                                if (string.IsNullOrEmpty(rx)) continue;
                                string rxGrid = r.TryGetProperty("rxGrid", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null;
                                string band = r.TryGetProperty("band", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
                                int? snr = r.TryGetProperty("snr", out var s) && s.ValueKind == JsonValueKind.Number ? (int?)Math.Round(s.GetDouble()) : null;
                                long time = r.TryGetProperty("time", out var tm) && tm.ValueKind == JsonValueKind.Number ? tm.GetInt64() : 0;
                                rows.Add(WsprHeardList.HeardMeRowText(rx, rxGrid, snr, band, time, grid));
                            }
                        }
                        string at = WsprHeardList.Clock(DateTime.UtcNow);
                        status = rows.Count == 0
                            ? $"No reports in the last hour, checked {at}."
                            : $"{rows.Count} reports in the last hour, checked {at}.";
                    }
                    catch (Exception ex)
                    {
                        DebugOutput($"{Time()} [WSPR] heard-me reply unreadable: {ex.Message}");
                        status = "wspr.live's answer could not be read.";
                    }
                }
                else
                {
                    DebugOutput($"{Time()} [WSPR] WSPR_HEARD_ME: {(resp ?? "<no response>")}");
                    status = "wspr.live could not be reached. Trying again in 5 minutes.";
                }
                try
                {
                    ctrl.BeginInvoke(new Action(() =>
                    {
                        _wsprHeardMeInFlight = false;
                        if (!InWspr) return;
                        WsprHeardMeRows = rows;
                        WsprHeardMeStatus = status;
                        _wsprWindow?.RefreshHeardMe();
                    }));
                }
                catch (InvalidOperationException) { _wsprHeardMeInFlight = false; }
            });
        }

        private bool _wsprFocusHooked;

        private void ShowWsprWindow()
        {
            // One protocol window at a time, and while it runs the main window passes focus to
            // it (Alt+Tab, a closed dialog): the FT lists there cannot be used meanwhile.
            if (!_wsprFocusHooked && ctrl != null)
            {
                _wsprFocusHooked = true;
                ctrl.Activated += (s, e) =>
                {
                    var w = _wsprWindow;
                    if (InWspr && w != null && !w.IsDisposed && w.Visible)
                        ctrl.BeginInvoke(new Action(() => { if (InWspr && !w.IsDisposed) w.Activate(); }));
                };
            }
            if (_wsprWindow == null || _wsprWindow.IsDisposed)
            {
                _wsprWindow = new WsprWindow(this);
                _wsprWindow.Show(ctrl);
            }
            else
            {
                if (_wsprWindow.WindowState == System.Windows.Forms.FormWindowState.Minimized)
                    _wsprWindow.WindowState = System.Windows.Forms.FormWindowState.Normal;
                _wsprWindow.Activate();
            }
            _wsprWindow.RefreshAll();
        }

        private void CloseWsprWindowQuietly()
        {
            if (_wsprWindow == null || _wsprWindow.IsDisposed) { _wsprWindow = null; return; }
            var w = _wsprWindow;
            _wsprWindow = null;
            w.CloseWithoutLeaving();
        }

        internal void WsprWindowClosedByUser()
        {
            _wsprWindow = null;
            LeaveWspr();
        }

        // The WSPR window's band list.
        internal bool WsprSelectBand(int idx) => SelectBand(idx);
        internal int? CurrentBandIndex => bandIdx;
    }
}
