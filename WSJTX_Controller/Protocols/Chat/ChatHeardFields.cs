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
                new HeardField("age", "Age", false),
                new HeardField("time", "Time last heard", false),
                new HeardField("distance", "Distance", false),
                new HeardField("bearing", "Bearing", false),
                new HeardField("msg", "Last message", true),
            },
            ["js8"] = new[]
            {
                new HeardField("report", "Signal report", true),
                new HeardField("age", "Age", true),
                new HeardField("grid", "Grid", true),
                new HeardField("distance", "Distance", false),
                new HeardField("bearing", "Bearing", false),
                new HeardField("offset", "Frequency offset", false),
                new HeardField("speed", "Speed", false),
                new HeardField("time", "Time last heard", false),
                new HeardField("kind", "What they last sent", false),
                new HeardField("cq", "Calling CQ", true),
                new HeardField("ack", "Hearing you", true),
                new HeardField("stored", "Messages held", false),
                new HeardField("blocked", "Blocked", true),
                new HeardField("relay", "Heard through a relay", true),
                new HeardField("msg", "Last message", true),
            },
        };

        internal static bool Has(ChatMode m) => m != null && ByMode.ContainsKey(m.Key);
        internal static string FieldsKey(ChatMode m) => $"chatHeardFields.{m.Key}";
        internal static string LengthKey(ChatMode m) => $"chatHeardMsgLen.{m.Key}";
        internal static string SortKey(ChatMode m) => $"chatHeardSort.{m.Key}";
        internal static string AgeOutKey(ChatMode m) => $"chatHeardAgeOut.{m.Key}";

        // The Heard list's order (Nexus's Sort By), newest first unless the operator picks another.
        internal static readonly string[] Sorts = { "Newest first", "Call sign", "Strongest first", "Frequency" };
        internal static string Sort(ChatMode m, Func<string, string> read) => ChatModes.Pick(read, SortKey(m), Sorts, 0);

        // Stations not heard for this many minutes leave the list (Nexus's aging); 0 keeps them all.
        internal static int AgeOutMinutes(ChatMode m, Func<string, string> read) =>
            ChatModes.Int(read, AgeOutKey(m), 0, 1440, 0);

        // What a row can know beyond the station itself: our grid (distance and bearing), the
        // JS8 block list, the stations a relayed message to us named (call to its relay and when),
        // and the calls kept whatever their age (an unread message from them).
        internal sealed class Context
        {
            internal string MyGrid;
            internal List<string> Blocked = new List<string>();
            internal Dictionary<string, (string Through, long AtMs)> Relayed = new Dictionary<string, (string, long)>();
            internal HashSet<string> Keep = new HashSet<string>();
        }

        // A call's base, without a prefix or suffix ("VE3/K1ABC/P" is K1ABC): the longest part.
        internal static string BaseCall(string call)
        {
            string c = (call ?? "").Trim().ToUpperInvariant();
            return c.Split('/').OrderByDescending(x => x.Length).FirstOrDefault() ?? c;
        }

        // Nexus's call-list match: the call itself or its base.
        internal static bool OnList(List<string> list, string call)
        {
            if (list == null || list.Count == 0 || string.IsNullOrEmpty(call)) return false;
            string c = call.Trim().ToUpperInvariant(), b = BaseCall(c);
            return list.Any(x => x == c || x == b);
        }

        // "now", "5 min ago", "2 h 10 min ago", "3 days ago".
        internal static string Age(DateTime nowUtc, DateTime atUtc)
        {
            int min = (int)Math.Floor((nowUtc - atUtc).TotalMinutes);
            if (min < 1) return "now";
            if (min < 60) return $"{min} min ago";
            if (min < 24 * 60) return min % 60 == 0 ? $"{min / 60} h ago" : $"{min / 60} h {min % 60} min ago";
            return min / (24 * 60) == 1 ? "1 day ago" : $"{min / (24 * 60)} days ago";
        }

        // The whole list: aged out by the operator's minutes, in the operator's order, one row each.
        internal static List<string> Rows(ChatMode m, IEnumerable<JsonElement> stations, Func<string, string> lastMessageOf,
            Func<string, string> read, DateTime nowUtc, Context ctx)
        {
            int ageOut = AgeOutMinutes(m, read);
            var list = stations.Where(h => !string.IsNullOrEmpty(Str(h, "call"))).ToList();
            if (ageOut > 0)
                list = list.Where(h => ctx?.Keep.Contains(Str(h, "call")) == true
                    || !(Num(h, "atMs") is long at && at > 0)
                    || (nowUtc - DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime).TotalMinutes < ageOut).ToList();
            long At(JsonElement h) => Num(h, "atMs") ?? 0;
            switch (Sort(m, read))
            {
                case "Call sign": list = list.OrderBy(h => Str(h, "call"), StringComparer.OrdinalIgnoreCase).ToList(); break;
                case "Strongest first": list = list.OrderByDescending(h => Num(h, "snr") ?? long.MinValue).ThenByDescending(At).ToList(); break;
                case "Frequency": list = list.OrderBy(h => Num(h, "offsetHz") ?? Num(h, "freqHz") ?? long.MaxValue).ToList(); break;
                default: list = list.OrderByDescending(At).ToList(); break;
            }
            var rows = new List<string>();
            foreach (var h in list)
            {
                string row = Row(m, h, lastMessageOf?.Invoke(Str(h, "call")), read, nowUtc, ctx);
                if (row != null) rows.Add(row);
            }
            return rows;
        }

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

        // JS8's Activity lines (2026-12-26, Jim): after each message, the station's details from
        // the same chosen fields, in the same order. What the line already says is left out: the
        // message itself, its time (Time on each message), what was sent and Calling CQ.
        private static readonly HashSet<string> NotOnLine = new HashSet<string> { "msg", "age", "time", "kind", "cq" };
        internal static string LineDetails(ChatMode m, JsonElement h, Func<string, string> read, DateTime nowUtc, Context ctx)
        {
            var parts = new List<string>();
            foreach (var (f, on) in Load(m, read))
            {
                if (!on || NotOnLine.Contains(f.Key)) continue;
                string v = Value(m, f.Key, h, null, read, nowUtc, ctx);
                if (!string.IsNullOrEmpty(v)) parts.Add(v);
            }
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        // One row: the call, then each chosen field that has something to say.
        internal static string Row(ChatMode m, JsonElement h, string lastMessage, Func<string, string> read, DateTime nowUtc, Context ctx = null)
        {
            string call = Str(h, "call");
            if (string.IsNullOrEmpty(call)) return null;
            var parts = new List<string> { call };
            foreach (var (f, on) in Load(m, read))
            {
                if (!on) continue;
                string v = Value(m, f.Key, h, lastMessage, read, nowUtc, ctx);
                if (!string.IsNullOrEmpty(v)) parts.Add(v);
            }
            return string.Join(", ", parts);
        }

        private static string Value(ChatMode m, string key, JsonElement h, string lastMessage, Func<string, string> read, DateTime nowUtc, Context ctx)
        {
            DateTime? atUtc = Num(h, "atMs") is long ms && ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : (DateTime?)null;
            string call = Str(h, "call");
            switch (key)
            {
                case "report": return Num(h, "snr")?.ToString(CultureInfo.InvariantCulture);
                case "grid": return Str(h, "grid");
                case "freq": return Num(h, "freqHz") is long hz && hz > 0 ? $"{ChatModes.MHzText(hz)} MHz" : null;
                case "band": return Str(h, "band");
                case "offset": return Num(h, "offsetHz") is long off ? $"{off} Hz" : null;
                case "speed": return Str(h, "speed");
                case "age": return atUtc.HasValue ? Age(nowUtc, atUtc.Value) : null;
                // In the time zone Options shows times in, as the other windows.
                case "time": return atUtc.HasValue ? "heard " + WsprHeardList.Clock(atUtc.Value) : null;
                case "distance":
                case "bearing":
                    {
                        string grid = Str(h, "grid");
                        if (string.IsNullOrEmpty(grid) || string.IsNullOrEmpty(ctx?.MyGrid)) return null;
                        var da = GeoMath.DistanceAndAzimuth(ctx.MyGrid, grid);
                        if (!da.HasValue) return null;
                        if (key == "distance") return $"{DistanceUnits.FromKm(da.Value.distanceKm)} {DistanceUnits.ShortName}";
                        int az = (int)Math.Round(da.Value.azimuthDeg) % 360;
                        return $"bearing {(az < 0 ? az + 360 : az)}";
                    }
                case "blocked": return OnList(ctx?.Blocked, call) ? "blocked" : null;
                case "relay":
                    // Nexus's mark: a relayed message named them after they were last heard directly.
                    return call != null && ctx != null && ctx.Relayed.TryGetValue(BaseCall(call), out var rl)
                        && rl.AtMs > (Num(h, "atMs") ?? 0) ? $"via {rl.Through}" : null;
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
