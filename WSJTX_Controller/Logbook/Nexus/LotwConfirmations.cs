using System;
using System.Globalization;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // The LoTW confirmations download, as the Nexus desktop walks it (src-tauri lib.rs
    // download_lotw_report_on / lotw_since_cursor / lotw_history_by_year, Nexus 1.24 and later).
    // That code is in Nexus's desktop program, not in a crate EngineHost can call, so the walk is
    // kept here; every request, check and merge is still Nexus's own. CHECK IT AT EVERY NEXUS
    // UPGRADE (2027-01-01: Jimmy Next asked for the whole history in one request long after Nexus
    // had stopped doing so).
    //
    // With a high-water: one request for what LoTW matched since. Without one (a first download,
    // another username, or Download everything again): a year of contacts at a time, newest first.
    // Each year is merged before the place is saved, and a year LoTW does not answer stops the
    // download there; the next one goes on from that year. The high-water it leaves is the newest
    // year's, so what LoTW matched during the walk comes with the next download.
    //
    // While older years are still owed, what LoTW matched since the newest year was asked for comes
    // first, and only then the year owed: a year LoTW cannot deliver must not hold back today's
    // confirmations (Nexus 1.27.0-beta.3, #791). One download from LoTW at a time, as there.
    internal sealed class LotwConfirmations
    {
        internal sealed class Outcome
        {
            public string Error;          // why LoTW's answer could not be had; null when it was
            public bool   ImportFailed;   // a part was not merged cleanly (the import says why)
            public int    Parts;          // parts merged
            public bool   Ok => Error == null && !ImportFailed;
        }

        internal const string SinceKey = "lotwLastQsl|", YearKey = "lotwSweepYear|", SweepSinceKey = "lotwSweepSince|";

        // All of these are the live ones in Jimmy Next and stand-ins in the tests.
        internal Func<string, string> Get;
        internal Action<string, string> Set;
        internal Func<(int? year, string error)> OldestContactYear;    // null year: an empty log
        internal Func<string, ExternalDataClient.LotwYear, (ExternalDataClient.LotwDownloadResult report, string error)> Fetch;
        internal Func<string, bool, Task<bool>> Import;                // ADIF, last part -> merged cleanly
        internal Action<string> Status = _ => { };
        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;

        private static int _running;

        internal async Task<Outcome> RunAsync(string user, bool full)
        {
            if (System.Threading.Interlocked.Exchange(ref _running, 1) != 0)
                return new Outcome { Error = "a LoTW download is already running. Try again when it finishes." };
            try { return await WalkAsync(user, full).ConfigureAwait(true); }
            finally { System.Threading.Interlocked.Exchange(ref _running, 0); }
        }

        private async Task<Outcome> WalkAsync(string user, bool full)
        {
            string id = (user ?? "").Trim().ToUpperInvariant();
            string sinceKey = SinceKey + id, yearKey = YearKey + id, sweepSinceKey = SweepSinceKey + id;
            if (full) { Set(sinceKey, ""); Set(yearKey, ""); Set(sweepSinceKey, ""); }

            string since = Get(sinceKey);
            if (!string.IsNullOrWhiteSpace(since))
            {
                Status("Fetching new LoTW confirmations…");
                var (report, error) = await Task.Run(() => Fetch(since, null)).ConfigureAwait(true);
                if (report == null) return new Outcome { Error = error ?? "Unknown error" };
                if (!await Import(report.Adif ?? "", true).ConfigureAwait(true)) return new Outcome { ImportFailed = true };
                // No high-water (an empty answer) keeps the one there is; so does a Download
                // everything again that started over meanwhile.
                if (!string.IsNullOrWhiteSpace(report.HighWater) && Get(sinceKey) == since) Set(sinceKey, report.HighWater.Trim());
                return new Outcome { Parts = 1 };
            }

            string heldYear = Get(yearKey) ?? "", heldSince = Get(sweepSinceKey) ?? "";
            int done = 0;
            if (heldYear.Length > 0 && heldSince.Length > 0)
            {
                Status("Fetching new LoTW confirmations…");
                var (report, error) = await Task.Run(() => Fetch(heldSince, null)).ConfigureAwait(true);
                if (report == null) return new Outcome { Error = error ?? "Unknown error" };
                if (!await Import(report.Adif ?? "", false).ConfigureAwait(true)) return new Outcome { ImportFailed = true };
                done++;
                // Started over meanwhile: the place is no longer this download's to move.
                if (!string.IsNullOrWhiteSpace(Get(sinceKey)) || (Get(yearKey) ?? "") != heldYear || (Get(sweepSinceKey) ?? "") != heldSince)
                    return new Outcome { Parts = done };
                if (!string.IsNullOrWhiteSpace(report.HighWater)) Set(sweepSinceKey, heldSince = report.HighWater.Trim());
            }

            DateTime now = UtcNow();
            int newest = now.Year;
            var (oldestYear, logError) = await Task.Run(OldestContactYear).ConfigureAwait(true);
            if (logError != null) return new Outcome { Parts = done, Error = "the logbook could not be read: " + logError };
            int oldest = Math.Min(oldestYear ?? newest, newest), parts = newest - oldest + 1;
            int year = int.TryParse(heldYear, NumberStyles.None, CultureInfo.InvariantCulture, out int y) ? y : newest;
            while (true)
            {
                int part = Math.Clamp(newest - year + 1, 1, parts);
                bool last = year <= oldest;
                Status($"Fetching LoTW confirmations of your {year} contacts, part {part} of {parts}…");
                var ask = new ExternalDataClient.LotwYear { Year = year, Newest = newest, Oldest = oldest };
                var (report, error) = await Task.Run(() => Fetch(null, ask)).ConfigureAwait(true);
                if (report == null)
                    return new Outcome
                    {
                        Parts = done,
                        Error = $"LoTW did not send the confirmations of your {year} contacts, part {part} of {parts}: " +
                                (error ?? "Unknown error").TrimEnd('.', ' ') + $". The next download continues from {year}." +
                                (heldSince.Length == 0 ? "" : " New confirmations always come first."),
                    };
                if (!await Import(report.Adif ?? "", last).ConfigureAwait(true)) return new Outcome { Parts = done, ImportFailed = true };
                done++;
                // Started over (Download everything again) or finished elsewhere while this year was
                // downloading: the place is no longer this download's to move.
                if (!string.IsNullOrWhiteSpace(Get(sinceKey)) || (Get(yearKey) ?? "") != heldYear || (Get(sweepSinceKey) ?? "") != heldSince)
                    return new Outcome { Parts = done };
                if (heldSince.Length == 0)
                    heldSince = !string.IsNullOrWhiteSpace(report.HighWater) ? report.HighWater.Trim()
                        : now.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (last)
                {
                    Set(sinceKey, heldSince);
                    Set(yearKey, "");
                    Set(sweepSinceKey, "");
                    return new Outcome { Parts = done };
                }
                year--;
                heldYear = year.ToString(CultureInfo.InvariantCulture);
                // The since first: a stop between the two writes repeats a year, never skips one.
                Set(sweepSinceKey, heldSince);
                Set(yearKey, heldYear);
            }
        }
    }
}
