using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WSJTX_Controller
{
    // Tracks which calls have already been logged for POTA today, backed by a simple
    // "call,date,band,mode[,park]" text file (pota.txt) so repeat-POTA-QSO detection survives
    // a Jimmy restart within the same day. Extracted from WsjtxClient (2026-07-09,
    // technique A of the WsjtxClient.cs modularization) -- its own state (the dict and
    // the file writer) has a small enough footprint outside these methods that it made
    // sense to actually own it here, unlike CallQueueStore/AwardTagger which read back
    // through WsjtxClient instead of owning their own state.
    public class PotaLogTracker
    {
        private readonly WsjtxClient _wc;
        private Dictionary<string, List<string>> potaLogDict = new Dictionary<string, List<string>>();      //calls logged for any mode/band for this day: "call: date,band,mode"
        private StreamWriter potaSw = null;

        public PotaLogTracker(WsjtxClient wc)
        {
            _wc = wc;
        }

        public string DictString()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append($"{WsjtxClient.spacer}potaLogDict");
            if (potaLogDict.Count == 0)
            {
                sb.Append(" []");
            }
            else
            {
                sb.Append(":");
            }
            foreach (var entry in potaLogDict)
            {
                string delim = "";
                sb.Append($"{_wc.nl}{WsjtxClient.spacer}{entry.Key} [");
                foreach (var info in entry.Value)
                {
                    sb.Append($"{delim}{info}");
                    delim = "  ";
                }
                sb.Append("]");
            }

            return sb.ToString();
        }

        public bool TryGetValue(string call, out List<string> list) => potaLogDict.TryGetValue(call, out list);

        // POTA's rule (docs.pota.app, 2026-12-17): a repeat contact counts when the band, the mode,
        // the park or the UTC day differs. Already logged today on this band and mode is a repeat
        // unless BOTH parks are known and differ -- an activator who moved to a second park is
        // worked again. An unknown park on either side is taken as the same park, as before.
        public bool AlreadyLogged(string call, string band, string mode, string parkNow)
        {
            if (!potaLogDict.TryGetValue(call, out var list)) return false;
            return IsRepeat(list, Today, band, mode, parkNow);
        }

        internal static bool IsRepeat(IEnumerable<string> entries, string day, string band, string mode, string parkNow)
        {
            string now = (parkNow ?? "").Trim().ToUpperInvariant();
            foreach (string e in entries)
            {
                string[] f = e.Split(',');
                if (f.Length < 3 || f[0] != day || f[1] != band || f[2] != mode) continue;
                string logged = f.Length > 3 ? f[3] : "";
                if (logged.Length == 0 || now.Length == 0 || logged == now) return true;
            }
            return false;
        }

        // The POTA day, as pota.txt and the repeat check write it (2026-12-16, KF4CCG): POTA days
        // run on UTC, whatever time Jimmy Next shows. It used the local date, so on Eastern time
        // a station worked before 7 PM stayed "already logged" until local midnight, though a
        // new POTA day had begun. One station per band per mode per UTC day.
        public static string PotaDay(DateTime when) =>
            (when.Kind == DateTimeKind.Local ? when.ToUniversalTime() : when).Date.ToShortDateString();

        public static string Today => PotaDay(DateTime.UtcNow);

        public void Read()
        {
            List<string> updList = new List<string>();
            string pathFileNameExt = $"{_wc.path}\\pota.txt";
            StreamReader potaSr = null;
            potaSw = null;
            potaLogDict.Clear();

            try
            {
                if (File.Exists(pathFileNameExt))
                {
                    string line = null;
                    string today = Today;        // UTC: the POTA day
                    potaSr = File.OpenText(pathFileNameExt);
                    _wc.DebugOutput($"{WsjtxClient.spacer}POTA log opened for read");

                    while ((line = potaSr.ReadLine()) != null)
                    {
                        string[] parts = line.Split(new char[] { ',' });   //call,date,band,mode[,park]
                        if ((parts.Length == 4 || parts.Length == 5) && parts[1] == today)
                        {                       //date     band       mode
                            string potaInfo = $"{parts[1]},{parts[2]},{parts[3]}" + (parts.Length == 5 && parts[4].Length > 0 ? $",{parts[4]}" : "");
                            List<string> curList;
                            //                          call
                            if (potaLogDict.TryGetValue(parts[0], out curList))
                            {
                                if (!curList.Contains(potaInfo)) curList.Add(potaInfo);
                            }
                            else
                            {
                                List<string> newList = new List<string>();
                                newList.Add(potaInfo);
                                //              call
                                potaLogDict.Add(parts[0], newList);
                            }

                            updList.Add(line);
                        }
                    }
                    potaSr.Close();
                }
            }
            catch (Exception err)
            {
                _wc.DebugOutput($"{WsjtxClient.spacer}POTA log open/read failed: {err.ToString()}");
                if (potaSr != null) potaSr.Close();
                return;
            }

            //open, re-write updated file; leave file open if no error
            try
            {
                if (File.Exists(pathFileNameExt)) File.Delete(pathFileNameExt);
                if (!Directory.Exists(_wc.path)) Directory.CreateDirectory(_wc.path);
                potaSw = File.AppendText(pathFileNameExt);
                potaSw.AutoFlush = true;
                _wc.DebugOutput($"{WsjtxClient.spacer}POTA log opened for write");

                foreach (string line in updList)
                {
                    potaSw.WriteLine(line);
                }
            }
            catch (Exception err)
            {
                _wc.DebugOutput($"{WsjtxClient.spacer}POTA log open/rewrite failed: {err.ToString()}");
                potaSw = null;
            }
            _wc.DebugOutput($"{DictString()}");
        }

        public void Add(string potaCall, DateTime potaDtUtc, string potaBand, string potaMode, string park = null)     //UTC
        {
            bool updateLog = false;

            string parkKey = (park ?? "").Trim().ToUpperInvariant();
            string potaInfo = $"{PotaDay(potaDtUtc)},{potaBand},{potaMode}" + (parkKey.Length > 0 ? $",{parkKey}" : "");
            _wc.DebugOutput($"{WsjtxClient.spacer}AddPotaLogDict, potaInfo:{potaInfo}");
            _wc.DebugOutput($"{DictString()}");
            List<string> curList;
            if (potaLogDict.TryGetValue(potaCall, out curList))
            {
                if (!curList.Contains(potaInfo))
                {
                    curList.Add(potaInfo);
                    updateLog = true;
                }
            }
            else
            {
                List<string> newList = new List<string>();
                newList.Add(potaInfo);
                potaLogDict.Add(potaCall, newList);
                updateLog = true;
            }

            if (potaSw != null && updateLog)
            {
                potaSw.WriteLine($"{potaCall},{potaInfo}");
                _wc.DebugOutput($"{DictString()}");
            }
        }

        public void Close()
        {
            if (potaSw != null)
            {
                potaSw.Flush();
                potaSw.Close();
                potaSw = null;
            }
        }
    }
}
