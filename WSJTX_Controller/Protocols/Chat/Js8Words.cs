using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WSJTX_Controller
{
    // JS8Call's message words, such as <MYCALL> and <SNR>, filled in when a JS8 macro is used
    // (2026-12-27, Jim: "we try and do what nexus does"). A line-for-line copy of Nexus's
    // ui/src/js8Macros.ts (js8MacroValues and replaceJs8Macros), the desktop half of
    // crates/js8/src/proto/macros.rs; both are held to Nexus's table of cases,
    // crates/js8/tests/fixtures/js8-macros.json, and so is this (JimmyTests, Js8WordsTests).
    // A macro is filled as Nexus fills a saved message: every word it has no value for removed.
    internal static class Js8Words
    {
        // What the values are made from: the settings and the station the macro is for.
        internal sealed class Input
        {
            internal string MyCall = "", Grid = "", Info = "", Status = "", Cq = "", Reply = "";
            internal int IdleMinutes;
            // The call the macro is for, when it has been heard; null for none.
            internal string SelectedCall;
            internal int SelectedSnrDb;
            internal int? SelectedTdeltaMs;
        }

        // The words the fill-in menu offers, in JS8Call's order, with what each stands for.
        // <TDELTA> (their time offset) is left out: Jimmy Next is not given it, so it would always
        // be removed. A <TDELTA> typed by hand is removed the same way Nexus removes one it has no
        // value for.
        internal static readonly (string Word, string Meaning)[] Menu =
        {
            ("<CALL>", "their call, once heard"),
            ("<MYCALL>", "your call"),
            ("<MYCQ>", "your CQ text"),
            ("<MYGRID12>", "your full grid"),
            ("<MYGRID4>", "your grid square"),
            ("<MYHB>", "your heartbeat"),
            ("<MYIDLE>", "how long you have been idle"),
            ("<MYINFO>", "your info"),
            ("<MYREPLY>", "your reply text"),
            ("<MYSTATUS>", "your status"),
            ("<MYVERSION>", "the program"),
            ("<SNR>", "their report, once heard"),
        };

        // JS8Call's STATUS (MyStatus): what an empty STATUS stands for.
        internal const string DefaultStatus = "IDLE <MYIDLE> VERSION <MYVERSION>";
        // JS8Call's heartbeat text; its editor is compiled out upstream, so <MYHB> is always this.
        private const string HbText = "HB <MYGRID4>";
        // What <MYVERSION> names: the application, as the station's STATUS reply says it.
        private const string Version = "Nexus";

        // JS8Call's Varicode::formatSNR: a sign and two digits, and nothing past ±60.
        internal static string FormatSnr(int snr)
        {
            if (snr < -60 || snr > 60) return "";
            return (snr < 0 ? "-" : "+") + Math.Abs(snr).ToString("00");
        }

        // since() of the last activity for a whole-minute idle count, upper-cased, "NOW" as "0M".
        internal static string IdleSince(int minutes)
        {
            long secs = Math.Max(0, minutes) * 60L;
            if (secs >= 86400) return $"{secs / 86400}D";
            if (secs >= 3600) return $"{secs / 3600}H";
            if (secs >= 60) return $"{secs / 60}M";
            return "0M";
        }

        // buildMacroValues: the pairs in word order, the five texts run once through them.
        internal static List<KeyValuePair<string, string>> Values(Input input)
        {
            string grid = input.Grid ?? "";
            string Grid(int n) => grid.Length <= n ? grid : grid.Substring(0, n);
            string status = (input.Status ?? "").Trim();
            if (status.Length == 0) status = DefaultStatus;
            var pairs = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("<MYCALL>", input.MyCall ?? ""),
                new KeyValuePair<string, string>("<MYCQ>", (input.Cq ?? "").Trim().Replace("CQCQCQ", "CQ CQ CQ")),
                new KeyValuePair<string, string>("<MYGRID12>", Grid(12)),
                new KeyValuePair<string, string>("<MYGRID4>", Grid(4)),
                new KeyValuePair<string, string>("<MYHB>", HbText),
                new KeyValuePair<string, string>("<MYIDLE>", IdleSince(input.IdleMinutes)),
                new KeyValuePair<string, string>("<MYINFO>", (input.Info ?? "").Trim()),
                new KeyValuePair<string, string>("<MYREPLY>", (input.Reply ?? "").Trim()),
                new KeyValuePair<string, string>("<MYSTATUS>", status),
                new KeyValuePair<string, string>("<MYVERSION>", Version),
            };
            if (input.SelectedCall != null)
            {
                pairs.Add(new KeyValuePair<string, string>("<CALL>", input.SelectedCall));
                if (input.SelectedTdeltaMs.HasValue) pairs.Add(new KeyValuePair<string, string>("<TDELTA>", $"{input.SelectedTdeltaMs.Value} ms"));
                if (input.SelectedSnrDb > -31) pairs.Add(new KeyValuePair<string, string>("<SNR>", FormatSnr(input.SelectedSnrDb)));
            }
            pairs.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            foreach (var token in new[] { "<MYINFO>", "<MYSTATUS>", "<MYCQ>", "<MYHB>", "<MYREPLY>" })
            {
                int i = pairs.FindIndex(p => p.Key == token);
                if (i >= 0) pairs[i] = new KeyValuePair<string, string>(token, Replace(pairs[i].Value, pairs, false));
            }
            return pairs;
        }

        // JS8's quick messages (2026-12-27, Jim): JS8Call's and Nexus's REPLY, SNR, INFO, STATUS and
        // CQ buttons, made as Nexus's Js8Cockpit makes them, each a name and the text it sends, or
        // a null text and why it cannot be made yet. call: the station (null: none); snr: its report
        // as heard (null: not heard); values: the words for that call; cqValues: for no call, as
        // the CQ is made.
        internal const string QuickCq = "Call CQ";
        internal static List<(string Name, string Text, string Why)> QuickMessages(string call, int? snr,
            Func<string, string> read, List<KeyValuePair<string, string>> values, List<KeyValuePair<string, string>> cqValues)
        {
            string c = string.IsNullOrWhiteSpace(call) ? null : call.Trim().ToUpperInvariant();
            string to = c == null ? "" : c + " ";
            var list = new List<(string, string, string)>();
            // REPLY: the call and the reply text.
            string reply = Js8.Text(read, Js8.ReplyTextKey, Js8.DefaultReplyText).Trim();
            list.Add(("Reply", c == null || reply.Length == 0 ? null : to + Replace(reply, values, true),
                c == null ? "needs a call" : "no reply text set in Options"));
            // SNR: the call and the report heard from it, once it has been heard.
            list.Add(("SNR", c == null || snr == null ? null : $"{c} SNR {FormatSnr(snr.Value)}", c == null ? "needs a call" : "not heard yet"));
            // INFO and STATUS: to the call, or to everyone. An empty STATUS is JS8Call's default.
            string info = Js8.Text(read, Js8.InfoKey, "").Trim();
            list.Add(("Info", info.Length == 0 ? null : to + "INFO " + Replace(info, values, true), "no info text set in Options"));
            string status = Js8.Text(read, Js8.StatusKey, "").Trim();
            list.Add(("Status", to + "STATUS " + Replace(status.Length == 0 ? DefaultStatus : status, values, true), null));
            // CQ: never to a call. An empty CQ text is JS8Call's own, as the engine sends it.
            string cq = Js8.Text(read, Js8.CqTextKey, Js8.DefaultCqText).Trim().Replace("CQCQCQ", "CQ CQ CQ");
            list.Add((QuickCq, Replace(cq.Length == 0 ? Js8.DefaultCqText : cq, cqValues, true).Trim(), null));
            return list;
        }

        // Every token in text, found left to right whatever its ASCII case, replaced by value.
        // Folding only ASCII letters keeps every offset, so a match in the folded copy is one in text.
        private static string ReplaceIgnoringAsciiCase(string text, string token, string value)
        {
            var folded = new string(text.Select(c => c >= 'a' && c <= 'z' ? (char)(c - 32) : c).ToArray());
            var sb = new System.Text.StringBuilder();
            int last = 0;
            for (int at = folded.IndexOf(token, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(token, at + token.Length, StringComparison.Ordinal))
            {
                sb.Append(text, last, at - last).Append(value);
                last = at + token.Length;
            }
            return sb.Append(text, last, text.Length - last).ToString();
        }

        private static readonly Regex Leftover = new Regex("<[^>]+>", RegexOptions.CultureInvariant);

        // replaceMacros: each word in turn, its value upper-cased; then with prune every <…> left removed.
        internal static string Replace(string text, IEnumerable<KeyValuePair<string, string>> values, bool prune)
        {
            string output = text ?? "";
            foreach (var kv in values) output = ReplaceIgnoringAsciiCase(output, kv.Key, (kv.Value ?? "").ToUpperInvariant());
            return prune ? Leftover.Replace(output, "") : output;
        }
    }
}
