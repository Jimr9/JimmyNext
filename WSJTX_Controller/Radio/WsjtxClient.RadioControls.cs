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

        private void NoteRadioStatus(DirectRadioStatus radio)
        {
            bool up = radio.CatOk == true;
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
            if (!int.TryParse(model, out int id)) return;
            Task.Run(() => HamlibRigCaps.Parse(RigctldClient.DumpModelCaps(id))).ContinueWith(t =>
            {
                try { ctrl.BeginInvoke(new Action(() => { if (_radioCapsModel == model) _radioCaps = t.Result; })); }
                catch (InvalidOperationException) { }   // closing
            }, TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        // onDone: null when Nexus took the change, else why not.
        internal void SendRadioChange(RadioChange change, Action<string> onDone) =>
            EnqueueDirectCommand(change.Command, resp => onDone?.Invoke(
                resp == null ? "No answer from the engine"
                : resp.StartsWith("ERR ", StringComparison.Ordinal) ? resp.Substring(4).Trim()
                : null));

        // Jimmy Next moved the radio (another mode, band or frequency): is it in the mode Nexus set?
        // A radio that keeps a mode for each part of a band puts the old one back when the dial
        // follows (Jim's X6100: into CW it stayed in FT8's mode, and back in FT8 it was in CW), and
        // Nexus looks again only on a change of band. So the mode is sent once more as soon as the dial
        // is there, without waiting for the radio's report, which takes some seconds; and again if
        // that report is still wrong. Only for a short time after the move: a mode set at the radio
        // later is the operator's.
        private const double ModeSendAgainSeconds = 0.7, ModeCheckFromSeconds = 5, ModeCheckToSeconds = 12, ModeResentGraceSeconds = 6;
        private DateTime? _modeWatchUtc;
        private DateTime _modeResentGraceUntilUtc;
        private bool _modeSentAgain;

        private void WatchRadioMode()
        {
            _modeWatchUtc = DateTime.UtcNow;
            _modeSentAgain = false;
        }

        private void CheckRadioMode(string wanted, DirectRadioStatus radio)
        {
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
