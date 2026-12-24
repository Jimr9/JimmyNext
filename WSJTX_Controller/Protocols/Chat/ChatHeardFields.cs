using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace WSJTX_Controller
{
    // The chat window's Heard list rows (2026-12-24, Jim): which fields each row has, in the
    // operator's order, set per protocol on Options > Chat Modes. JTTY and JS8 only: Nexus keeps
    // a station list for those two. The call sign always comes first.
    internal sealed class HeardField
    {
        internal readonly string Key, Name;
        internal readonly bool DefaultOn;
        internal HeardField(string key, string name, bool on) { Key = key; Name = name; DefaultOn = on; }
        public override string ToString() => Name;
    }

    internal static class ChatHeardFields
    {
        private static readonly Dictionary<string, HeardField[]> ByMode = new Dictionary<string, HeardField[]>
        {
            ["jtty"] = new[]
            {
                new HeardField("report", "Signal report", true),
                new HeardField("grid", "Grid", true),
                new HeardField("freq", "Frequency", false),
                new HeardField("band", "Band", false),
                new HeardField("time", "Time last heard", false),
                new HeardField("msg", "Last message", true),
            },
            ["js8"] = new[]
            {
                new HeardField("report", "Signal report", true),
                new HeardField("grid", "Grid", true),
                new HeardField("offset", "Frequency offset", false),
                new HeardField("speed", "Speed", false),
                new HeardField("time", "Time last heard", false),
                new HeardField("kind", "What they last sent", false),
                new HeardField("cq", "Calling CQ", true),
                new HeardField("ack", "Hearing you", true),
                new HeardField("stored", "Messages held", false),
                new HeardField("msg", "Last message", true),
            },
        };

        internal static bool Has(ChatMode m) => m != null && ByMode.ContainsKey(m.Key);
        internal static string FieldsKey(ChatMode m) => $"chatHeardFields.{m.Key}";
        internal static string LengthKey(ChatMode m) => $"chatHeardMsgLen.{m.Key}";

        // The fields in the operator's order, each on or off. Saved as "report:1,grid:0,...";
        // a field missing from what was saved comes after the rest, as it is by default.
        internal static List<(HeardField Field, bool On)> Load(ChatMode m, Func<string, string> read)
        {
            var all = Has(m) ? ByMode[m.Key] : new HeardField[0];
            var list = new List<(HeardField, bool)>();
            string saved = read?.Invoke(FieldsKey(m)) ?? "";
            foreach (var part in saved.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split(':');
                var f = all.FirstOrDefault(x => x.Key == kv[0]);
                if (f == null || list.Any(x => x.Item1 == f)) continue;
                list.Add((f, kv.Length < 2 || kv[1] != "0"));
            }
            foreach (var f in all)
                if (!list.Any(x => x.Item1 == f)) list.Add((f, f.DefaultOn));
            return list;
        }

        internal static string Save(IEnumerable<(HeardField Field, bool On)> fields) =>
            string.Join(",", fields.Select(f => $"{f.Field.Key}:{(f.On ? "1" : "0")}"));

        // 0 means the whole message.
        internal static int MessageLength(ChatMode m, Func<string, string> read) =>
            ChatModes.Int(read, LengthKey(m), 0, 1000, 0);

        // One row: the call, then each chosen field that has something to say.
        internal static string Row(ChatMode m, JsonElement h, string lastMessage, Func<string, string> read, DateTime nowUtc)
        {
            string call = Str(h, "call");
            if (string.IsNullOrEmpty(call)) return null;
            var parts = new List<string> { call };
            foreach (var (f, on) in Load(m, read))
            {
                if (!on) continue;
                string v = Value(m, f.Key, h, lastMessage, read, nowUtc);
                if (!string.IsNullOrEmpty(v)) parts.Add(v);
            }
            return string.Join(", ", parts);
        }

        private static string Value(ChatMode m, string key, JsonElement h, string lastMessage, Func<string, string> read, DateTime nowUtc)
        {
            switch (key)
            {
                case "report": return Num(h, "snr")?.ToString(CultureInfo.InvariantCulture);
                case "grid": return Str(h, "grid");
                case "freq": return Num(h, "freqHz") is long hz && hz > 0 ? $"{ChatModes.MHzText(hz)} MHz" : null;
                case "band": return Str(h, "band");
                case "offset": return Num(h, "offsetHz") is long off ? $"{off} Hz" : null;
                case "speed": return Str(h, "speed");
                case "time":
                    return Num(h, "atMs") is long at && at > 0
                        ? "heard " + DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture) + " UTC"
                        : null;
                case "kind": return Bool(h, "lastHb") ? "heartbeat" : Bool(h, "lastCq") ? "CQ" : "message";
                case "cq":
                    // JS8Call shows "Calling CQ" for five minutes after one.
                    return Num(h, "cqMs") is long cq && (nowUtc - DateTimeOffset.FromUnixTimeMilliseconds(cq).UtcDateTime).TotalMinutes < 5
                        ? "calling CQ" : null;
                case "ack": return Num(h, "ackMs") != null ? "hearing you" : null;
                case "stored":
                    return Num(h, "stored") is long n && n > 0 ? (n == 1 ? "holds 1 message" : $"holds {n} messages") : null;
                case "msg":
                    if (string.IsNullOrWhiteSpace(lastMessage)) return null;
                    string t = lastMessage.Trim();
                    int len = MessageLength(m, read);
                    return len > 0 && t.Length > len ? t.Substring(0, len).TrimEnd() : t;
            }
            return null;
        }

        private static string Str(JsonElement h, string name) =>
            h.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static long? Num(JsonElement h, string name) =>
            h.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? (long?)n : null;

        private static bool Bool(JsonElement h, string name) =>
            h.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }
}
