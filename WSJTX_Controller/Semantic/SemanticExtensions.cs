using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // The one seam every consumer reads its FT8/FT4 semantic facts through, mirroring
    // EnqueueDecodeMessage.EffectiveClassification(). Nexus's own parse, always: the envelope
    // DirectApplyDecodes attached, else SemanticDecode.ForText -- which, live, is an UNKNOWN
    // identity (the no-fallback contract, Stage 14: the VP5/K5UR bracket bug hid behind a silent
    // re-parse), and under JimmyTests is the real engine's reading of the test text. Jimmy's own
    // WSJT-X-style parser was retired on 2026-12-17.
    internal static class SemanticExtensions
    {
        public static SemanticDecode EffectiveSemantic(this EnqueueDecodeMessage d, string myCall)
        {
            if (d == null) return new SemanticDecode();
            return d.Semantic ?? SemanticDecode.ForText(d.Message, myCall);
        }

        // The same for the QSO's own "now sending" text. `env` is snap.QsoTxSemantics (the
        // EngineHost envelope for qso.txNow, null when listening).
        internal static SemanticDecode EffectiveTxSemantic(string txText, DirectDecodeSemantics env, string myCall)
        {
            if (env != null && env.SchemaVersion > 0)
                return SemanticDecode.FromNexus(new DirectDecodeRow { Message = env.RawMessage }, env, myCall);
            return SemanticDecode.ForText(txText, myCall);
        }
    }
}
