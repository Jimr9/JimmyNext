using System;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // What the Radio window (Ctrl+R, 2026-12-29) needs from the client: Nexus's latest report on
    // the radio, what Hamlib says the model can do, and the way a change goes to the engine.
    public partial class WsjtxClient
    {
        // Nexus asks for one on/off function every 3 seconds, seven in turn, and gives one up
        // after three misses: a little over a minute.
        internal const int RadioSettleSeconds = 75;
        private const int RadioStaleSeconds = 6;

        private DirectRadioStatus _radioNow;
        private DateTime _radioNowUtc, _radioCatUpUtc = DateTime.MaxValue;
        private string _radioCapsModel;
        private HamlibRigCaps _radioCaps;

        // The settings Nexus has no control for, read one at a time while the Radio window is open.
        private readonly System.Collections.Generic.Dictionary<string, string> _hamlibNow = new System.Collections.Generic.Dictionary<string, string>();
        private readonly System.Collections.Generic.HashSet<string> _hamlibUnread = new System.Collections.Generic.HashSet<string>();
        private bool _hamlibReading;
        private readonly TxReadings _lastTx = new TxReadings();
        private string _radioModeWanted;
        // The operator's own mode from the Radio window is in force: nothing sends Nexus's over it or
        // warns about it, until the next move (a band key, a protocol) sets frequency and mode again.
        private bool _radioModeByHand;
        private DateTime? _wantedSeenUtc;
        private bool _wantedSettled;

        // Nexus judges, just after it connects, whether a radio takes USB data: plain USB seen then
        // means it does not, and FT8 would run in plain USB from there on. So plain USB or LSB
        // picked that early waits.
        internal static bool TooEarlyFor(string picked, string wanted, bool settled, double secondsUp) =>
            !settled && secondsUp < 60 && wanted != null && wanted.StartsWith("PKT", StringComparison.OrdinalIgnoreCase)
            && string.Equals(picked, wanted.Substring(3), StringComparison.OrdinalIgnoreCase);

        private void NoteRadioStatus(DirectRadioStatus radio)
        {
            bool up = radio.CatOk == true;
            if (up) LoadRadioCaps();   // so the Radio window opens with the radio's name and settings
            if (up && _radioNow?.CatOk != true) { _hamlibNow.Clear(); _hamlibUnread.Clear(); _wantedSeenUtc = null; _wantedSettled = false; _lastTx.Clear(); }   // maybe another radio
            _lastTx.Note(radio, FreqToBandIdx(radio.DialMhz));
            // Seen in Nexus's mode for a while: Nexus has judged that the radio takes it.
            if (up && !string.IsNullOrEmpty(_radioModeWanted) && string.Equals(radio.RigMode?.Trim(), _radioModeWanted.Trim(), StringComparison.OrdinalIgnoreCase)) _wantedSeenUtc ??= DateTime.UtcNow;
            else _wantedSeenUtc = null;
            if (_wantedSeenUtc.HasValue && (DateTime.UtcNow - _wantedSeenUtc.Value).TotalSeconds >= 8) _wantedSettled = true;
            if (up && (_radioNow?.CatOk != true || _radioCatUpUtc == DateTime.MaxValue)) _radioCatUpUtc = DateTime.UtcNow;
            else if (!up) _radioCatUpUtc = DateTime.MaxValue;
            _radioNow = radio;
            _radioNowUtc = DateTime.UtcNow;
        }

        internal RadioView CurrentRadioView()
        {
            LoadRadioCaps();
            DateTime now = DateTime.UtcNow;
            return new RadioView
            {
                R = _radioNow != null && (now - _radioNowUtc).TotalSeconds < RadioStaleSeconds ? _radioNow : null,
                Caps = _radioCaps,
                Wanted = _radioModeWanted,
                LastTx = _lastTx,
                Band = _radioNow != null && FreqToBandIdx(_radioNow.DialMhz) is int b ? BandLabel(b) : null,
                Bands = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(
                    System.Linq.Enumerable.Range(0, bands.Count), i => bandToFreq(i) != null), BandLabel)),
                Hamlib = _hamlibNow,
                HamlibUnread = _hamlibUnread,
                Settled = _radioCatUpUtc != DateTime.MaxValue && (now - _radioCatUpUtc).TotalSeconds >= RadioSettleSeconds,
            };
        }

        // Once per model, off this thread. A radio served by another program's rigctld is not
        // asked about: the model picked here need not be the one it drives.
        private void LoadRadioCaps()
        {
            var radio = ctrl?.Radio;
            string model = radio == null || radio.UseExternalRigctld ? "" : (radio.RigModel ?? "").Trim();
            if (model == _radioCapsModel) return;
            _radioCapsModel = model;
            _radioCaps = null;
            _lastTx.Clear();
            _hamlibNow.Clear();
            _hamlibUnread.Clear();
            if (!int.TryParse(model, out int id)) return;
            Task.Run(() => HamlibRigCaps.Parse(RigctldClient.DumpModelCaps(id))).ContinueWith(t =>
            {
                try { ctrl.BeginInvoke(new Action(() => { if (_radioCapsModel == model) _radioCaps = t.Result; })); }
                catch (InvalidOperationException) { }   // closing
            }, TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        private string BandLabel(int idx) => $"{bands[idx]} meters";

        // onDone: null when the change was taken, else why not.
        internal void SendRadioChange(RadioChange change, Action<string> onDone)
        {
            var item = change.Item;
            if (item.Id == "band")
            {
                int idx = -1;
                for (int i = 0; i < bands.Count; i++) if (BandLabel(i) == (string)change.Asked) idx = i;
                if (!SelectBand(idx)) onDone?.Invoke($"{change.Asked} is not available in {mode}");
                return;
            }
            if (item.Id == "frequency" && FreqToBandIdx((double)change.Asked) is int to && to != bandIdx)
            {
                // Another band: a band change like any other, to the frequency typed.
                if (!HasBandTable(mode)) { onDone?.Invoke("The band can't be changed now"); return; }
                ClearAudioOffsets();
                AutoFreqChanged(false, true);
                Pause(true, false);
                CancelQso();
                RetuneBand(to, (uint)Math.Round((double)change.Asked * 1e6), "RadioWindow", SidebandForMode(mode, to));
                return;
            }
            if (item.Id == "mode" && TooEarlyFor((string)change.Asked, _radioModeWanted, _wantedSettled,
                    _radioCatUpUtc == DateTime.MaxValue ? 0 : (DateTime.UtcNow - _radioCatUpUtc).TotalSeconds))
            {
                onDone?.Invoke("The radio has just connected, try again in a few seconds");
                return;
            }
            if (item.Id == "mode") KeepRadioMode();
            else if (item.Id == "frequency") _modeWatchUtc = null;
            EnqueueDirectCommand(change.Command, resp =>
            {
                string problem = resp == null ? "No answer from the engine" : resp.StartsWith("ERR ", StringComparison.Ordinal) ? resp.Substring(4).Trim() : null;
                if (problem == null && item.JimmyReads) { _hamlibNow[item.Id] = change.HamlibValue; _hamlibUnread.Remove(item.Id); }
                if (item.HamlibKind != null)
                {
                    DebugOutput($"{Time()} [RADIO] {change.Command}: {resp ?? "<no response>"}");
                    if (problem == null && item.Id == "mode") KeepRadioMode();
                    // A radio can make the change and still not answer OK (the X6100's CW pitch): read it
                    // back before saying anything.
                    if (problem != null && item.JimmyReads && problem.Contains("did not take it"))
                    {
                        EnqueueDirectCommand($"GET_HAMLIB {{\"kind\":\"{item.HamlibKind}\",\"name\":\"{item.HamlibName}\"}}", back =>
                        {
                            DebugOutput($"{Time()} [RADIO] {item.Name} read back: {back ?? "<no response>"}");
                            if (back == null || !back.StartsWith("OK ", StringComparison.Ordinal)) { onDone?.Invoke($"{item.Name}: {problem}"); return; }
                            _hamlibNow[item.Id] = back.Substring(3).Trim();
                            _hamlibUnread.Remove(item.Id);
                            object now = item.Now(CurrentRadioView());
                            onDone?.Invoke(now != null && RadioControls.Took(item, change.Asked, now) ? null : RadioControls.NotTaken(item, change.Asked, now));
                        });
                        return;
                    }
                    if (problem != null) problem = $"{item.Name}: {problem}";
                }
                onDone?.Invoke(problem);
            });
        }

        private void KeepRadioMode()
        {
            _radioModeByHand = true;
            _modeWatchUtc = null;
        }

        // Reads one of Hamlib's settings, only while receiving with calling off: a radio that is slow
        // to answer must never hold up an over. False when it could not be asked now.
        internal bool ReadHamlibSetting(RadioItem item)
        {
            if (_hamlibReading || _radioNow?.CatOk != true || _radioNow.Transmitting || transmitting || txEnabled || TuneOrTunerRunning) return false;
            _hamlibReading = true;
            EnqueueDirectCommand($"GET_HAMLIB {{\"kind\":\"{item.HamlibKind}\",\"name\":\"{item.HamlibName}\"}}", resp =>
            {
                _hamlibReading = false;
                if (resp != null && resp.StartsWith("OK ", StringComparison.Ordinal)) { _hamlibNow[item.Id] = resp.Substring(3).Trim(); _hamlibUnread.Remove(item.Id); }
                else if (!_hamlibNow.ContainsKey(item.Id) && (resp == null || !resp.Contains("transmitting"))) _hamlibUnread.Add(item.Id);
            });
            return true;
        }

        // Jimmy Next moved the radio (another mode, band or frequency): is it in the mode Nexus set?
        // A radio that keeps a mode for each part of a band puts the old one back when the dial
        // follows (Jim's X6100: into CW it stayed in FT8's mode, and back in FT8 it was in CW), and
        // Nexus looks again only on a change of band. So a mode change moves the dial first
        // (MoveDialFirst below), and the mode is sent once more about 2 seconds after the move: any
        // sooner, Hamlib still trusts the mode it last sent and tells the radio nothing. It goes again
        // if the radio's own report, some seconds later, is still wrong. Only for a short time after
        // the move: a mode set at the radio later is the operator's.
        private const double ModeSendAgainSeconds = 1.8, ModeCheckFromSeconds = 5, ModeCheckToSeconds = 12, ModeResentGraceSeconds = 6;
        private DateTime? _modeWatchUtc;
        private DateTime _modeResentGraceUntilUtc;
        private bool _modeSentAgain;

        private void WatchRadioMode()
        {
            _modeWatchUtc = DateTime.UtcNow;
            _radioModeByHand = false;   // a move sets the mode again
            _modeSentAgain = false;
        }

        // The dial a mode change moved ahead of the mode; 0 when none is under way.
        private long _dialMovedFirstHz;

        // Into or out of a chat mode or WSPR: the dial goes to the new mode's place on this band
        // before the mode does, so the radio is already in that part of the band when the mode comes.
        // The commands that follow wait for it in the queue. The dial is set again after the mode
        // (FinishDialMovedFirst, or the retune in OnChatModeApplied), as Nexus may move it.
        private void MoveDialFirst(string toMode)
        {
            _dialMovedFirstHz = 0;
            if (!(bandIdx is int b) || (_pendingBandIdx is int p && p != b)) return;
            if (!NeedsDialFirst(mode, toMode)) return;
            if (!(DialForMode(toMode, b) is long hz) || Math.Abs((long)dialFrequency - hz) < 50) return;
            _dialMovedFirstHz = hz;
            EnqueueDirectCommand("MOVE_DIAL_FIRST " + DialArgs(hz, b, toMode), resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [DIRECT] MOVE_DIAL_FIRST {hz}: {resp ?? "<no response>"}");
            });
        }

        private void FinishDialMovedFirst(string nowMode)
        {
            long hz = _dialMovedFirstHz;
            _dialMovedFirstHz = 0;
            if (hz > 0 && bandIdx is int b) DirectSetFrequency(hz, $"{bands[b]}m", SidebandForMode(nowMode, b), null);
        }

        // Between two FT modes Nexus moves the dial itself, within the same part of the band.
        internal static bool NeedsDialFirst(string from, string to) =>
            from != to && (from == WsprMode || to == WsprMode || ChatModes.IsChat(from) || ChatModes.IsChat(to));

        // Where a mode change will leave the dial on this band; null = where it is now.
        private long? DialForMode(string m, int b)
        {
            if (ChatModes.ByLabel(m) is ChatMode chat)
                return ChatModes.DialHz(chat, b, ReadSetting) is long hz && ChatModes.RetuneOnEntry(chat, (long)dialFrequency, hz) ? hz : (long?)null;
            if (m == WsprMode) return WsprBandPlan.DialHz(b) is long w ? w : (long?)null;
            if (_chatReturnPending && InChat && m == _chatReturnMode && b == _chatReturnBandIdx && _chatReturnDialHz > 0) return (long)_chatReturnDialHz;
            if (_wsprReturnPending && InWspr && m == _wsprReturnMode && b == _wsprReturnBandIdx && _wsprReturnDialHz > 0) return (long)_wsprReturnDialHz;
            return bandToFreq(b, m) is decimal kHz ? (long)(kHz * 1000) : (long?)null;
        }

        private string SidebandForMode(string m, int b) =>
            ChatModes.ByLabel(m) is ChatMode chat ? ChatSideband(chat) : m == WsprMode ? "USB" : bandToSideband(b, m);

        private string DialArgs(long hz, int b, string m) => System.Text.Json.JsonSerializer.Serialize(
            new DirectSetFrequencyArgs { Hz = hz, Band = $"{bands[b]}m", Mode = SidebandForMode(m, b) }, DirectJsonOptions);

        private void CheckRadioMode(string wanted, DirectRadioStatus radio)
        {
            _radioModeWanted = wanted;
            if (_modeWatchUtc == null) return;
            double since = (DateTime.UtcNow - _modeWatchUtc.Value).TotalSeconds;
            if (since > ModeCheckToSeconds) { _modeWatchUtc = null; return; }
            bool first = !_modeSentAgain;
            if (!(first ? SendModeAgain(since, wanted, radio) : ResendRadioMode(since, wanted, radio)) || transmitting || TuneOrTunerRunning) return;
            if (first) _modeSentAgain = true;
            else _modeWatchUtc = null;
            _modeResentGraceUntilUtc = DateTime.UtcNow.AddSeconds(ModeResentGraceSeconds);
            DebugOutput($"{Time()} [DIRECT] {(first ? "after the move" : $"the radio still reports {radio.RigMode}")}: sending the mode again, {wanted}");
            EnqueueDirectCommand("RESEND_MODE", resp =>
            {
                if (resp == null || !resp.StartsWith("OK")) DebugOutput($"{Time()} [DIRECT] RESEND_MODE: {resp ?? "<no response>"}");
            });
        }

        internal static bool SendModeAgain(double secondsSinceMove, string wanted, DirectRadioStatus radio) =>
            secondsSinceMove >= ModeSendAgainSeconds && secondsSinceMove <= ModeCheckToSeconds
            && radio.CatOk == true && !radio.Transmitting && !radio.Tuning && !string.IsNullOrWhiteSpace(wanted);

        internal static bool ResendRadioMode(double secondsSinceMove, string wanted, DirectRadioStatus radio) =>
            secondsSinceMove >= ModeCheckFromSeconds && secondsSinceMove <= ModeCheckToSeconds
            && radio.CatOk == true && !radio.Transmitting && !radio.Tuning
            && !string.IsNullOrWhiteSpace(wanted) && !string.IsNullOrWhiteSpace(radio.RigMode)
            && !string.Equals(wanted.Trim(), radio.RigMode.Trim(), StringComparison.OrdinalIgnoreCase);

        // A tune carrier or a tune-up that may still be transmitting.
        internal bool TuneOrTunerRunning => tuning || _tuningRequestInFlight || _atuRequestInFlight || (_atuWatching && _atuLastTx != "0");

        // Escape or Close in the Radio window ends those first. The halt also drops a start that
        // has not reached the radio yet.
        internal void StopTuneAndTuner()
        {
            if (tuning) ToggleTuningProcess();
            else if (_tuningRequestInFlight || _atuRequestInFlight) DirectSendHaltTx();
            StopAntennaTunerForHalt();
        }
    }
}
