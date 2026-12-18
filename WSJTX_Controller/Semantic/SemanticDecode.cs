using System;
using WsjtxUdpLib.Messages.Out;

namespace WSJTX_Controller
{
    // The canonical set of FT8/FT4 semantic facts about ONE decode, from Nexus's own parser
    // (tempo_core::message::Msg::parse), surfaced on the Direct snapshot as DecodeRow flags plus
    // the decodeSemantics envelope (EngineHost/src/decode_semantics.rs). Since 2026-12-17 the only
    // reading: Jimmy's own WSJT-X-style text parser is retired.
    internal sealed class SemanticDecode
    {
        // Which parser produced this instance -- for the parity log only.
        public string Source { get; set; } = "";

        // Sender ("de"). Null when not identifiable.
        public string From { get; set; }
        // Recipient ("to"). Null for a CQ / free text. (WsjtxMessage.ToCall returns "CQ" for a
        // CQ -- normalized to null here so the two sources line up.)
        public string To { get; set; }

        public bool IsCq { get; set; }
        public bool IsDirectedCq { get; set; }
        // The directed-CQ token ("DX", "NA", "POTA", "TEST", "040" ...). Null unless IsDirectedCq.
        public string CqTarget { get; set; }

        // "to" resolves to my callsign.
        public bool AddressedToMe { get; set; }

        // Maidenhead grid the decode carried (CQ / reply), else null.
        public string Grid { get; set; }

        // Numeric signal report for a Report / RReport, else null.
        public int? ReportDb { get; set; }
        public bool IsReport { get; set; }      // "<to> <de> -NN"
        public bool IsRReport { get; set; }     // "<to> <de> R-NN"
        public bool IsRrr { get; set; }         // "<to> <de> RRR"
        public bool IsRr73 { get; set; }        // "<to> <de> RR73"
        public bool Is73 { get; set; }          // "<to> <de> 73"

        // Canonical single-token kind: cq | directedCq | reply | report | rReport | rrr | rr73 |
        // 73 | fieldDay | other. Lets a consumer switch on one value instead of five booleans.
        public string Kind { get; set; } = "other";

        // Sender call form: standard | compound | nonstandard | unknown. WsjtxMessage has no
        // first-class classifier for this, so the WsjtxMessage source fills it best-effort
        // (a "/" => compound, its own IsInvalidCall heuristic => nonstandard); a disagreement
        // here is an EXPECTED finding -- Nexus (is_std_call / is_compound / is_nonstandard_call)
        // is the authority and this is one of the facts Stage 5 is meant to prove.
        public string CallForm { get; set; } = "unknown";

        // True when the raw Nexus envelope reported From/To wrapped in i3=4 hash notation
        // (`<VP5/K5UR>`) before CanonicalizeIdentity resolved it below -- diagnostic only,
        // never read for any admission/matching/logging decision. False for FromWsjtxMessage
        // (the text-parsed path never carries hash notation; NormalizeDecodedMessage already
        // resolved it upstream of the text FromWsjtxMessage parses).
        public bool FromWasHashed { get; set; }
        // 2026-09-26: (part of) a multi-answer transmission (Nexus/EngineHost fact -- see
        // DirectDecodeSemantics.MultiAnswer). Always false on the WsjtxMessage path.
        public bool MultiAnswer { get; set; }
        // 2026-11-02: the sender's CQ WPX prefix and DARC WAE country, by Nexus's own rules (see
        // DirectDecodeSemantics.WpxPrefix) -- what live award tags match a heard station against.
        // Null on the WsjtxMessage path: Jimmy keeps no copy of either rule.
        public string WpxPrefix { get; set; }
        public string WaeCountry { get; set; }
        // 2026-11-09: the island group a recent DX cluster spot of the sender named (see
        // DirectDecodeSemantics.Iota). Null on the WsjtxMessage path.
        public string Iota { get; set; }

        // 2026-09-26 (parser migration): how far into a standard QSO this message is, from the
        // message KIND -- same scale as the old WsjtxMessage.Progress (CQ 1, reply 2, report 3,
        // R-report 4, RRR 5, RR73/73 6, anything else 0), so CallQueueStore's "keep the more
        // advanced message" rule is unchanged. A grid-less reply (blank g15) is still a reply.
        public int Progress
        {
            get
            {
                switch (Kind)
                {
                    case "cq": case "directedCq": return 1;
                    case "reply": return 2;
                    case "report": return 3;
                    case "rReport": return 4;
                    case "rrr": return 5;
                    case "rr73": case "73": return 6;
                    default: return 0;
                }
            }
        }
        public bool ToWasHashed { get; set; }

        // Stage 13 (2026-09-14, VP5/K5UR live incident): Nexus's own transmit-fidelity rule
        // (tempo-core/src/message.rs's resolve_hashed/Msg::unhashed, Nexus issue #84)
        // deliberately keeps a hashed COMPOUND call bracketed in From/To -- correct for what
        // Nexus TRANSMITS (a compound call cannot ride an ordinary 77-bit frame, so the
        // encoding must survive to the air), wrong for Jimmy's identity/matching layer, which
        // has always used the resolved plain form for a compound call (WsjtxMessage.
        // NormalizeDecodedMessage, 2.0.50). Nexus's own decode_semantics.rs test
        // (s1_hash_resolution_follows_nexus_fine_grained_rules) documents this exact hazard:
        // "a consumer matching this against a bare 'W1AW/2' must compare bracket-insensitively."
        // This is that one seam -- applied once, at ingress, so every consumer of From/To
        // downstream (queue keys, callInProg matching, DXCC lookup, logging) gets the same
        // canonical identity automatically, the same way NormalizeDecodedMessage normalizes
        // the raw text once rather than requiring every reader to remember to.
        // NOT a re-parse of message text -- this only resolves the ONE encoding artifact
        // (a hash wrapper) on a string Nexus already told us is the sender/recipient.
        // An unresolved hash (env's own "<...>") is not a callsign either way (Nexus's own
        // qso.rs test an_unresolved_hash_is_not_turned_into_a_callsign agrees) -- canonicalizes
        // to null, matching WsjtxMessage.IsInvalid's Contains("...") rejection on the text path.
        private static string CanonicalizeIdentity(string raw, out bool wasHashed)
        {
            wasHashed = false;
            if (string.IsNullOrEmpty(raw)) return null;
            if (raw.Length >= 2 && raw[0] == '<' && raw[raw.Length - 1] == '>')
            {
                string inner = raw.Substring(1, raw.Length - 2);
                if (inner == "...") return null;
                wasHashed = true;
                return inner;
            }
            return raw;
        }

        // Nexus's reading of a message that arrived without its envelope (2026-12-17, the old
        // reader's retirement). Live, the engine sends an envelope with every decode and with the
        // QSO's own TX text, so this is only reached by JimmyTests, whose TestEnvelope hook asks a
        // real engine (--decode-semantics) -- the same Nexus parse a live decode gets. With no
        // hook it is an unknown identity, which the admission gates already reject.
        internal static Func<string, string, string, DirectDecodeSemantics> TestEnvelope;

        public static SemanticDecode ForText(string message, string myCall, string partner = null)
        {
            if (string.IsNullOrWhiteSpace(message)) return new SemanticDecode { Source = "nexus" };
            var env = TestEnvelope?.Invoke(message, myCall, partner);
            if (env == null) return new SemanticDecode { Source = "nexus-missing" };
            return FromNexus(new DirectDecodeRow { Message = message }, env, myCall);
        }

        // Nexus's parser via the Direct snapshot: `env` is the decodeSemantics entry for this row,
        // which our EngineHost always emits.
        public static SemanticDecode FromNexus(DirectDecodeRow row, DirectDecodeSemantics env, string myCall)
        {
            if (row == null) return new SemanticDecode { Source = "nexus" };

            if (env == null || env.SchemaVersion <= 0)
            {
                // No envelope: only the row's own flags, and no identity (see ForText).
                return new SemanticDecode
                {
                    Source = "nexus-missing",
                    IsCq = row.IsCq,
                    Grid = string.IsNullOrEmpty(row.Grid) ? null : row.Grid,
                    AddressedToMe = row.DirectedToMe,
                };
            }

            var d = new SemanticDecode { Source = "nexus" };

            // Stage 3 DecodeRow flags (a TX-text envelope passes a bare row -- the envelope's
            // own Kind then supplies IsCq below).
            d.IsCq = row.IsCq || env.Kind == "cq" || env.Kind == "directedCq";
            d.Grid = string.IsNullOrEmpty(row.Grid) ? null : row.Grid;
            bool rowSignoff = row.Signoff; // true for RR73 | 73 (not RRR)

            {
                d.From = CanonicalizeIdentity(env.From, out bool fromHashed);
                d.To = CanonicalizeIdentity(env.To, out bool toHashed);
                d.FromWasHashed = fromHashed;
                d.ToWasHashed = toHashed;
                d.MultiAnswer = env.MultiAnswer;
                d.CqTarget = string.IsNullOrEmpty(env.CqDirection) ? null : env.CqDirection;
                d.IsDirectedCq = string.Equals(env.Kind, "directedCq", StringComparison.Ordinal);
                d.AddressedToMe = env.AddressedToMe;
                if (d.Grid == null && !string.IsNullOrEmpty(env.Grid)) d.Grid = env.Grid;
                d.ReportDb = env.ReportDb;
                d.IsReport = string.Equals(env.Kind, "report", StringComparison.Ordinal);
                d.IsRReport = string.Equals(env.Kind, "rReport", StringComparison.Ordinal);
                d.IsRrr = string.Equals(env.Signoff, "rrr", StringComparison.Ordinal);
                d.IsRr73 = string.Equals(env.Signoff, "rr73", StringComparison.Ordinal);
                d.Is73 = string.Equals(env.Signoff, "sevenThree", StringComparison.Ordinal);
                d.CallForm = string.IsNullOrEmpty(env.CallForm) ? "unknown" : env.CallForm;
                d.WpxPrefix = string.IsNullOrEmpty(env.WpxPrefix) ? null : env.WpxPrefix;
                d.WaeCountry = string.IsNullOrEmpty(env.WaeCountry) ? null : env.WaeCountry;
                d.Iota = string.IsNullOrEmpty(env.Iota) ? null : env.Iota;

                // Prefer the envelope's own canonical kind where it maps 1:1.
                switch (env.Kind)
                {
                    case "cq": d.Kind = "cq"; break;
                    case "directedCq": d.Kind = "directedCq"; break;
                    case "reply": d.Kind = "reply"; break;
                    case "report": d.Kind = "report"; break;
                    case "rReport": d.Kind = "rReport"; break;
                    case "rrr": d.Kind = "rrr"; break;
                    case "rr73": d.Kind = "rr73"; break;
                    case "sevenThree": d.Kind = "73"; break;
                    case "fieldDay": d.Kind = "fieldDay"; break;
                    default: d.Kind = "other"; break;
                }
            }

            // rowSignoff (RR73|73, from the Stage 3 flag) is a cross-check only -- the envelope's
            // Signoff subtype above is authoritative and finer-grained. A disagreement would be
            // surfaced by the parity log via Kind / IsRr73 / Is73.
            _ = rowSignoff;

            return d;
        }
    }
}
