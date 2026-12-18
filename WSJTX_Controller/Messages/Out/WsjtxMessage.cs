using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace WsjtxUdpLib.Messages.Out
{
    // The base of Jimmy's decode and status messages, with the few text helpers they still
    // need (callsign check, decode-text tidying, the /H heuristic). The WSJT-X-style message
    // reader that lived here (ToCall, DeCall, IsReport, Grid, ...) was retired on 2026-12-17:
    // every reading of a message is Nexus's own (Semantic/SemanticDecode.cs).

    public abstract class WsjtxMessage
    {
        public static string UniqueId = "ExtCtl";
        public static string PgmVersion = "1.0.0";
        private static int maxBaseCallsignLength = 10;
        private static int maxCallDigits = 3;

        public enum NegoStates
        {
            WAIT,
            INITIAL,
            FAIL,
            SENT,
            RECD 
        }

        public static int NegotiatedSchemaVersion = 2;
        public static NegoStates NegoState = NegoStates.INITIAL;

        private static string alphaOnly = "[^A-Za-z]";         //match if any numeric
        private static string numericOnly = "[^0-9]";          //match if any alpha

        public static bool IsInvalidCall(string call)
        {
            // Reserved FT8/FT4 protocol control words -- never a real callsign (2026-09-13
            // finding: a decode that arrives with a missing/garbled middle field, e.g. "KP4PW
            // RR73" instead of "<to> <de> RR73", left the trailing control word landing in the
            // callsign position and being read as the sender's call -- "AddSelectedCall,
            // deCall:'RR73' ... Category:NEW_COUNTRY_ON_BAND IsDx:True" put a fake "RR73"
            // station in the calling queue, 6 times in one session's log). RRR (all letters)
            // and 73 (all digits) were already caught by the checks below; RR73 was not -- two
            // letters then a 2-digit run is indistinguishable from a real callsign's shape by
            // those heuristics alone. Exact match only (not a substring/prefix check), so a
            // real compound/portable callsign is never affected -- and a call containing "/"
            // is handled by its own rule immediately below regardless.
            if (call == "RRR" || call == "RR73" || call == "73") return true;
            if (call.Contains("/")) return false;
            if (call.Length > maxBaseCallsignLength) return true;
            if (IsAlphaOnly(call) || IsNumericOnly(call)) return true;

            //count non-consecutive digits (2-4 consecutive digits can be special event call)
            int n = 0;
            bool prevIsNum = false;
            foreach (char c in call)
            {
                if (c >= '0' && c <= '9')
                {
                    if (!prevIsNum) n++;
                    prevIsNum = true;
                }
                else
                {
                    prevIsNum = false;
                }
            }
            return n >= maxCallDigits;
        }

        public static string RemoveAngleBrackets(string s)
        {
            if (s == null) return null;
            s = s.Replace("<", "");
            s = s.Replace(">", "");
            return s;
        }

        // The exact message cleaning the UDP DecodeMessage/EnqueueDecodeMessage byte parsers
        // have always applied before any shared QSO processing sees the text -- extracted here
        // so the Direct-engine decode path (DirectApplyDecodes) and Direct TxNow can apply the
        // identical normalization instead of feeding raw engine text downstream. Three steps,
        // in the parsers' original order:
        //   1. old AP (a priori) format: "W1AW K1JT FN42        ? a2" -- drop " ?" and after.
        //   2. WSJT-X 3.0 AP suffix: "KI4QMB KE9DMW -15 a35" -> "KI4QMB KE9DMW -15".
        //   3. hashed compound/portable/special-event call: "<W1AW/2> KB0UZT 73" ->
        //      "W1AW/2 KB0UZT 73". An UNRESOLVED hash "<...>" becomes "..." and is still
        //      caught by IsInvalid()'s own Contains("...") check, so this never makes an
        //      unresolved or malformed decode look like a valid callsign.
        public static string NormalizeDecodedMessage(string msg)
        {
            if (msg == null) return null;

            int qIdx = msg.IndexOf(" ?");
            if (qIdx != -1)
                msg = msg.Substring(0, qIdx).TrimEnd();

            {
                int i = msg.Length - 1;
                while (i >= 0 && char.IsDigit(msg[i])) i--;
                if (i < msg.Length - 1 && i >= 1 && msg[i] == 'a' && msg[i - 1] == ' ')
                    msg = msg.Substring(0, i - 1).TrimEnd();
            }

            msg = RemoveAngleBrackets(msg);
            return msg;
        }

        private static bool IsAlphaOnly(string s)
        {
            return !Regex.IsMatch(s, alphaOnly);
        }

        private static bool IsNumericOnly(string s)
        {
            return !Regex.IsMatch(s, numericOnly);
        }

        // Heuristic: returns true if any word ends with /H.
        // /H is the Hound callsign suffix in Fox/Hound mode, but may also appear
        // in legitimate portable calls. Use SpecialOperationMode from StatusMessage
        // for authoritative Fox/Hound detection. This method signals only
        // "possible Fox/Hound" — never treat the result as definitive.
        public static bool IsFoxHound(string msg)
        {
            if (msg == null) return false;
            string[] words = msg.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string word in words)
            {
                if (word.EndsWith("/H", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static void Reinit()
        {
            NegotiatedSchemaVersion = 2;
            NegoState = NegoStates.WAIT;
        }

        private static double RoundToSignificantDigits(double d, int digits)
        {
            if (d == 0)
                return 0;

            double scale = Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(d))) + 1);
            return scale * Math.Round(d / scale, digits);
        }
        protected enum Align
        {
            Left, Right
        }

        protected static string Col(object o, int chars, Align alignment)
        {
            if (o == null)
            {
                return new string(' ', chars);
            }

            if (o is double d)
            {
                string str = RoundToSignificantDigits(d, chars - 1).ToString();
                if (!str.Contains("."))
                {
                    str += ".0";
                }
                return Col(str, chars, alignment);
            }

            string output = o.ToString();
            if (o is bool)
            {
                output = output.Substring(0, 1);
            }

            if (output.Length > chars)
            {
                if (alignment == Align.Left)
                {
                    return output.Substring(0, chars);
                }
                else
                {
                    return output.Substring(output.Length - chars, chars);
                }
            }
            else if (output.Length == chars)
            {
                return output;
            }
            else
            {
                if (alignment == Align.Left)
                {
                    return output + new string(' ', chars - output.Length);
                }
                else
                {
                    return new string(' ', chars - output.Length) + output;
                }
            }
        }
    }
}
