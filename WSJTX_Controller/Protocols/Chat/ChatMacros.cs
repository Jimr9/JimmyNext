using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WSJTX_Controller
{
    // A chat mode's eight macros (2026-12-25, Jim; Nexus's F-key macros): each mode its own,
    // RTTY, PSK and JTTY an everyday and a contest set as Nexus has, CW one. The texts start as
    // Nexus's (rttyMacros.ts, pskMacros.ts; JTTY's WSJT-X templates in our words) and are the
    // operator's once edited. Shift+F1 to Shift+F8 by default; JS8 uses its saved messages.
    internal sealed class ChatMacro
    {
        internal string Name, Text;
        internal ChatMacro(string name, string text) { Name = name ?? ""; Text = text ?? ""; }
    }

    internal static class ChatMacros
    {
        internal const int Count = 8;
        internal const string ExchKey = "chatMacroExch";
        internal static readonly string[] SetNames = { "Everyday", "Contest" };

        private static ChatMacro[] M(params (string, string)[] items)
        {
            var list = items.Select(i => new ChatMacro(i.Item1, i.Item2)).ToList();
            while (list.Count < Count) list.Add(new ChatMacro("", ""));
            return list.ToArray();
        }

        private static readonly Dictionary<string, ChatMacro[][]> Builtins = new Dictionary<string, ChatMacro[][]>
        {
            ["rtty"] = new[]
            {
                M(("CQ", "CQ CQ CQ DE {MYCALL} {MYCALL} K"), ("Answer", "{CALL} DE {MYCALL} {MYCALL} K"),
                  ("Exchange", "{CALL} DE {MYCALL} UR {RST} {RST} K"), ("73", "{CALL} DE {MYCALL} TU 73 SK")),
                M(("CQ", "CQ TEST {MYCALL} {MYCALL} CQ"), ("Exchange", "{CALL} {RST} {EXCH} {EXCH}"), ("TU", "TU {MYCALL} CQ"),
                  ("My call", "{MYCALL} {MYCALL}"), ("Their call", "{CALL}"), ("Search and pounce exchange", "TU {RST} {EXCH} {EXCH}"),
                  ("Worked before", "{CALL} QSO B4 TU {MYCALL}"), ("Again", "AGN? AGN?")),
            },
            ["psk"] = new[]
            {
                M(("CQ", "CQ CQ CQ de {MYCALL} {MYCALL} pse k"), ("Answer", "{CALL} de {MYCALL} {MYCALL} k"),
                  ("Exchange", "{CALL} de {MYCALL} ur {RST} {RST} btu k"), ("73", "{CALL} de {MYCALL} tnx qso 73 sk")),
                M(("CQ", "cq test {MYCALL} {MYCALL} cq"), ("Exchange", "{CALL} {RST} {EXCH} {EXCH}"), ("TU", "tu {MYCALL} cq"),
                  ("My call", "{MYCALL} {MYCALL}"), ("Their call", "{CALL}"), ("Search and pounce exchange", "tu {RST} {EXCH} {EXCH}"),
                  ("Worked before", "{CALL} qso b4 tu {MYCALL}"), ("Again", "agn? agn?")),
            },
            ["jtty"] = new[]
            {
                M(("Answer", "{CALL} {MYCALL} {MYGRID}"), ("Report", "{CALL} {MYCALL} {RST}"), ("Roger report", "{CALL} {MYCALL} R{RST}"),
                  ("RRR", "{CALL} {MYCALL} RRR"), ("73", "{CALL} {MYCALL} 73"), ("CQ", "CQ {MYCALL} {MYGRID}")),
                M(("CQ", "CQ {MYCALL} CQ"), ("Exchange", "{CALL} {EXCH}"), ("TU", "{CALL} TU CQ {MYCALL} CQ"), ("My call", "{MYCALL}"),
                  ("Their call", "{CALL}"), ("TU and exchange", "TU NOW {CALL} {EXCH}"), ("Again", "{CALL} AGN?"), ("Exchange only", "{EXCH}")),
            },
            ["cw"] = new[]
            {
                M(("CQ", "CQ CQ CQ DE {MYCALL} {MYCALL} K"), ("Answer", "{CALL} DE {MYCALL} {MYCALL} K"),
                  ("Exchange", "{CALL} DE {MYCALL} UR {RST} {RST} BK"), ("73", "{CALL} DE {MYCALL} TU 73 SK")),
            },
        };

        internal static bool Has(ChatMode m) => m != null && Builtins.ContainsKey(m.Key);
        internal static int SetCount(ChatMode m) => Has(m) ? Builtins[m.Key].Length : 0;
        internal static string SetKey(ChatMode m) => $"chatMacroSet.{m.Key}";
        internal static string TextsKey(ChatMode m, int set) => $"chatMacros.{m.Key}.{SetNames[set].ToLowerInvariant()}";

        internal static int CurrentSet(ChatMode m, Func<string, string> read)
        {
            if (SetCount(m) < 2) return 0;
            return Array.IndexOf(SetNames, ChatModes.Pick(read, SetKey(m), SetNames, 0)) is int i && i >= 0 ? i : 0;
        }

        // The eight of a set: the operator's, saved as [[name, text], ...], else the built-ins.
        internal static List<ChatMacro> Load(ChatMode m, int set, Func<string, string> read)
        {
            if (!Has(m)) return new List<ChatMacro>();
            set = Math.Max(0, Math.Min(set, SetCount(m) - 1));
            var builtin = Builtins[m.Key][set].Select(x => new ChatMacro(x.Name, x.Text)).ToList();
            string saved = read?.Invoke(TextsKey(m, set));
            if (string.IsNullOrWhiteSpace(saved)) return builtin;
            try
            {
                var rows = JsonSerializer.Deserialize<List<List<string>>>(saved);
                var list = rows.Take(Count).Select(r => new ChatMacro(r.Count > 0 ? r[0] : "", r.Count > 1 ? r[1] : "")).ToList();
                while (list.Count < Count) list.Add(new ChatMacro("", ""));
                return list;
            }
            catch { return builtin; }
        }

        internal static string Save(IEnumerable<ChatMacro> macros) =>
            JsonSerializer.Serialize(macros.Take(Count).Select(x => new List<string> { (x.Name ?? "").Trim(), (x.Text ?? "").Trim() }).ToList());

        // What fills the words in braces.
        internal sealed class Fillers
        {
            internal string MyCall, Call, Rst, MyGrid, Exch;
        }

        // The fill-in words, with what each stands for: the macro boxes' help line and their
        // Insert fill-in word menu (2026-12-27) both come from this one list.
        internal static readonly (string Word, string Meaning)[] FillIns =
        {
            ("{MYCALL}", "your call"), ("{CALL}", "their call"), ("{RST}", "the report"),
            ("{MYGRID}", "your grid"), ("{EXCH}", "the contest exchange"),
        };
        internal static readonly string TokenHelp = string.Join(", ", FillIns.Select(w => w.Word + " " + w.Meaning)) + ".";
        private static readonly Regex Token = new Regex(@"\{(MYCALL|CALL|RST|MYGRID|EXCH)\}", RegexOptions.IgnoreCase);

        // The text ready to send, or null with what is missing ("their call", "the report").
        internal static string Fill(string text, Fillers f, out string missing)
        {
            missing = null;
            string miss = null;
            string result = Token.Replace(text ?? "", t =>
            {
                string v = Value(t.Groups[1].Value.ToUpperInvariant(), f);
                if (string.IsNullOrWhiteSpace(v)) { miss = miss ?? Words(t.Groups[1].Value.ToUpperInvariant()); return t.Value; }
                return v.Trim();
            });
            if (miss != null) { missing = miss; return null; }
            return result.Trim();
        }

        // The text as the menus read it: what is not known yet is said in words.
        internal static string Shown(string text, Fillers f) =>
            Token.Replace(text ?? "", t => Value(t.Groups[1].Value.ToUpperInvariant(), f) is string v && !string.IsNullOrWhiteSpace(v)
                ? v.Trim() : Words(t.Groups[1].Value.ToUpperInvariant())).Trim();

        private static string Value(string token, Fillers f)
        {
            switch (token)
            {
                case "MYCALL": return f?.MyCall;
                case "CALL": return f?.Call;
                case "RST": return f?.Rst;
                case "MYGRID": return f?.MyGrid;
                case "EXCH": return f?.Exch;
            }
            return null;
        }

        private static string Words(string token)
        {
            switch (token)
            {
                case "MYCALL": return "your call";
                case "CALL": return "their call";
                case "RST": return "the report";
                case "MYGRID": return "your grid";
                default: return "the exchange";
            }
        }

        // A menu line: "Answer: K1ABC DE KB0UZT KB0UZT K", or "Macro 5, empty".
        internal static string MenuLine(int i, ChatMacro m, Fillers f)
        {
            string name = string.IsNullOrWhiteSpace(m.Name) ? $"Macro {i + 1}" : m.Name.Trim();
            return string.IsNullOrWhiteSpace(m.Text) ? $"{name}, empty" : $"{name}: {Shown(m.Text, f)}";
        }
    }
}
