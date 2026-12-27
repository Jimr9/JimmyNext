using System;

namespace WsjtxUdpLib.Messages.Out
{
    public class StatusMessage : WsjtxMessage
    {
        // The radio and engine state Jimmy reads each poll. Fields WSJT-X sent that Jimmy
        // Next never reads (Rx/Tx DF, watchdog, fast mode, special operation, config name,
        // ...) were removed 2026-12-26.
        // The classic-UDP byte Parse() was removed with the WSJT-X wire-codec cleanup
        // (2026-08-31). The Direct engine transport constructs a StatusMessage directly
        // from its JSON snapshot (see WsjtxClient.Direct.cs) -- these fields are set via
        // an object initializer there, not decoded off a datagram.

        public int SchemaVersion { get; set; }
        public string Id { get; set; }
        public ulong DialFrequency { get; set; }
        public string Mode { get; set; }
        public string DxCall { get; set; }
        public string Report { get; set; }
        public string TransmitMode { get; set; }
        public bool TxEnabled { get; set; }
        public bool Transmitting { get; set; }
        public bool Decoding { get; set; }
        public string DeCall { get; set; }
        public string DeGrid { get; set; }
        public string Detail { get; set; }
        public string Submode { get; set; }
        public uint? TRPeriod { get; set; }
        public string LastTxMsg { get; set; }
        public bool TxFirst { get; set; }
        public string Check { get; set; }
        public bool TxEnableButton { get; set; }
        public bool TxEnableClk { get; set; }

        public override string ToString()
            => $"Status     {this.ToCompactLine(nameof(Id))}";
    }
}
