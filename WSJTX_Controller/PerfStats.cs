using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WSJTX_Controller
{
    // Measuring build, 2026-12-06 (temporary -- remove with the old poll way once the numbers
    // are in). Times the main work Jimmy Next does and writes one summary line to the diagnostic
    // log every 5 minutes (clock-aligned), so testers' support reports show where the processor
    // time goes on their computers. Changes no behaviour.
    //
    // The SNAPSHOT poll takes turns, by the clock: one half hour the old way (a new connection
    // per poll, everything unpacked every time), the next half hour the new way (one kept-open
    // connection, "nothing new" answers, the engine reusing each decode's check). Each summary
    // says which way was in use, so one build compares both on the same computer.
    internal static class PerfStats
    {
        internal enum Part { Wire, Parse, Apply, Queue, Grid, Raw, Status, Log, Speech }
        private static readonly string[] Names = { "wire", "parse", "apply", "queue", "grid", "raw", "status", "log", "speech" };

        private static readonly object _lock = new object();
        private static readonly long[] _total = new long[Names.Length];
        private static readonly long[] _max = new long[Names.Length];
        private static readonly int[] _count = new int[Names.Length];
        private static int _pollsOld, _pollsNew, _same;
        private static long _bytesIn;
        private static long _windowIndex = -1;
        private static TimeSpan _cpuJimmyAt, _cpuEngineAt;
        private static int _cpuEnginePid;

        // Set once the new way failed while the old way worked: the old way for the rest of the
        // session (WsjtxClient.Direct.cs's poll). Written into every summary.
        internal static volatile string NewWayOffReason;

        internal const int WindowMinutes = 5;
        internal const int TurnMinutes = 30;

        // Whose turn by the clock: true in odd half hours (UTC).
        internal static bool NewWayTurn(DateTime utcNow) => (utcNow.Ticks / TimeSpan.FromMinutes(TurnMinutes).Ticks) % 2 == 1;

        internal static long Start() => Stopwatch.GetTimestamp();

        internal static void Add(Part part, long startTimestamp)
        {
            long ticks = Stopwatch.GetTimestamp() - startTimestamp;
            int i = (int)part;
            lock (_lock)
            {
                _total[i] += ticks;
                _count[i]++;
                if (ticks > _max[i]) _max[i] = ticks;
            }
        }

        internal static void CountPoll(bool newWay, bool same, int bytes)
        {
            lock (_lock)
            {
                if (newWay) _pollsNew++; else _pollsOld++;
                if (same) _same++;
                _bytesIn += bytes;
            }
        }

        // The latest snapshot text as it arrived (JSON from jsonStart on). Only a reference is
        // kept; the summary measures its parts once a window.
        private sealed class Noted { internal string Text; internal int JsonStart; }
        private static volatile Noted _last;
        internal static void NoteSnapshot(string text, int jsonStart) =>
            _last = new Noted { Text = text, JsonStart = jsonStart };

        // The biggest top-level parts of a snapshot: "name KB (items)", largest first.
        internal static string BiggestParts(string text, int jsonStart, int howMany)
        {
            if (string.IsNullOrEmpty(text) || jsonStart < 0 || jsonStart >= text.Length) return null;
            try
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(text.AsMemory(jsonStart)))
                {
                    if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
                    var parts = new System.Collections.Generic.List<(string Name, int Bytes, int Items)>();
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        int items = p.Value.ValueKind == System.Text.Json.JsonValueKind.Array ? p.Value.GetArrayLength()
                                  : p.Value.ValueKind == System.Text.Json.JsonValueKind.Object ? CountProps(p.Value) : -1;
                        parts.Add((p.Name, p.Value.GetRawText().Length, items));
                    }
                    parts.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
                    var sb = new StringBuilder($"snapshot {(text.Length - jsonStart) / 1024} KB, biggest:");
                    for (int i = 0; i < parts.Count && i < howMany; i++)
                        sb.Append($" {parts[i].Name} {parts[i].Bytes / 1024.0:0.0} KB{(parts[i].Items >= 0 ? $" ({parts[i].Items})" : "")}{(i + 1 < howMany && i + 1 < parts.Count ? "," : "")}");
                    return sb.ToString();
                }
            }
            catch { return null; }
        }

        private static int CountProps(System.Text.Json.JsonElement e)
        {
            int n = 0;
            foreach (var _ in e.EnumerateObject()) n++;
            return n;
        }

        // The summary line when a 5-minute window has ended, else null. Called on the UI thread
        // after each applied poll. The first call only starts the first window.
        internal static string TakeSummaryIfDue(DateTime utcNow, int enginePid)
        {
            long window = utcNow.Ticks / TimeSpan.FromMinutes(WindowMinutes).Ticks;
            if (window == _windowIndex) return null;
            TimeSpan cpuJimmy = CpuOf(Process.GetCurrentProcess());
            TimeSpan cpuEngine = TimeSpan.Zero;
            if (enginePid > 0)
            {
                try { using (var p = Process.GetProcessById(enginePid)) cpuEngine = CpuOf(p); } catch { }
            }
            bool first = _windowIndex < 0 || enginePid != _cpuEnginePid;
            var sb = new StringBuilder();
            lock (_lock)
            {
                if (!first)
                {
                    string way = _pollsNew > _pollsOld ? "new" : "old";
                    sb.Append($"PERF {WindowMinutes} min, way {way}: polls {_pollsOld + _pollsNew}, nothing new {_same}, KB in {_bytesIn / 1024}");
                    for (int i = 0; i < Names.Length; i++)
                        sb.Append($"; {Names[i]} {_count[i]}x {Ms(_total[i])} ms, max {Ms(_max[i])}");
                    sb.Append($"; CPU Jimmy {(cpuJimmy - _cpuJimmyAt).TotalSeconds:0.0} s, engine {(cpuEngine - _cpuEngineAt).TotalSeconds:0.0} s");
                    sb.Append($"; cores {Environment.ProcessorCount}; free memory {FreeMemoryMb()} MB");
                    var noted = _last;
                    string parts = noted == null ? null : BiggestParts(noted.Text, noted.JsonStart, 6);
                    if (parts != null) sb.Append($"; {parts}");
                    if (NewWayOffReason != null) sb.Append($"; new way off: {NewWayOffReason}");
                }
                Array.Clear(_total, 0, _total.Length);
                Array.Clear(_max, 0, _max.Length);
                Array.Clear(_count, 0, _count.Length);
                _pollsOld = _pollsNew = _same = 0;
                _bytesIn = 0;
            }
            _windowIndex = window;
            _cpuJimmyAt = cpuJimmy;
            _cpuEngineAt = cpuEngine;
            _cpuEnginePid = enginePid;
            return first ? null : sb.ToString();
        }

        private static TimeSpan CpuOf(Process p)
        {
            try { return p.TotalProcessorTime; } catch { return TimeSpan.Zero; }
        }

        private static string Ms(long ticks) => (ticks * 1000.0 / Stopwatch.Frequency).ToString("0");

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        private static long FreeMemoryMb()
        {
            var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
            return GlobalMemoryStatusEx(ref m) ? (long)(m.AvailPhys / (1024 * 1024)) : -1;
        }
    }
}
