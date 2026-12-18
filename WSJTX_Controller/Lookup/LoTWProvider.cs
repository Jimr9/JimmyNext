using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace WSJTX_Controller
{
    // The LoTW user list, held by the engine since 2026-12-17: Nexus downloads ARRL's
    // lotw-user-activity.csv into Jimmy Next's LoTW folder (--lotw-dir, NativeEngineClient), parses
    // it, and answers by Nexus's rule -- a LoTW user only when the call uploaded within the last
    // 365 days, as WSJT-X and Nexus mark decodes. Jimmy Next keeps its schedule and its Update Now
    // button; the download, the file and the rule are Nexus's.
    public class LoTWProvider : ILookupProvider
    {
        // Answers per call, cleared whenever the list changes. Asked on the decode path (Smart Mode
        // ranking), so a short engine wait, then quiet for 10 s after a failure.
        private readonly ConcurrentDictionary<string, (bool User, DateTime? Last)> _answers =
            new ConcurrentDictionary<string, (bool, DateTime?)>(StringComparer.OrdinalIgnoreCase);
        private DateTime _engineQuietUntil = DateTime.MinValue;
        private DateTime _statusAskedUtc = DateTime.MinValue;
        private int _userCount;

        public string   SourceName => "LoTW";
        public bool     IsEnabled  { get; private set; }
        public string   LastError  { get; private set; }
        public DateTime LastUpdate { get; private set; }

        // How many calls the engine's list holds (0: not downloaded yet). Asked again at most
        // every 30 s while it is 0 -- the engine may start after this does.
        public int UserCount
        {
            get
            {
                if (_userCount == 0 && (DateTime.UtcNow - _statusAskedUtc).TotalSeconds >= 30) Load();
                return _userCount;
            }
        }

        public LoTWProvider(string dataRoot) { }

        public void Configure(bool enabled)
        {
            IsEnabled = enabled;
        }

        public void Load()
        {
            _statusAskedUtc = DateTime.UtcNow;
            if (!new ExternalDataClient().LotwUsersStatus(out int count, out DateTime fetched)) return;
            if (count != _userCount) _answers.Clear();
            _userCount = count;
            LastUpdate = fetched;
        }

        private (bool User, DateTime? Last)? Answer(string call)
        {
            if (!IsEnabled || string.IsNullOrEmpty(call)) return null;
            call = call.Trim().ToUpperInvariant();
            if (_answers.TryGetValue(call, out var a)) return a;
            if (DateTime.UtcNow < _engineQuietUntil) return null;
            if (!new ExternalDataClient().LotwUser(call, out bool user, out DateTime? last))
            {
                _engineQuietUntil = DateTime.UtcNow.AddSeconds(10);
                return null;   // not kept: asked again once the engine answers
            }
            if (_answers.Count > 50_000) _answers.Clear();
            return _answers[call] = (user, last);
        }

        public bool IsUser(string call) => Answer(call)?.User == true;

        // The last upload date, whatever its age (the lookup window shows it beside "No").
        public DateTime? LastActivity(string call) => Answer(call)?.Last;

        public void Contribute(LookupRecord record, string call)
        {
            var a = Answer(call);
            if (a == null || !a.Value.User) return;
            record.IsLoTWUser       = true;
            record.LoTWLastActivity = a.Value.Last;
            record.Sources.Add(SourceName);
        }

        public bool NeedsRefresh(int days) =>
            UserCount == 0 || (DateTime.UtcNow - LastUpdate).TotalDays >= days;

        public Task<bool> RefreshAsync() => Task.Run(() =>
        {
            LastError = null;
            if (TestModeGuard.IsTestMode)
            {
                LastError = "Blocked: JIMMY_TEST_DB_PATH is set (test mode) -- no real LoTW traffic allowed.";
                return false;
            }
            if (!new ExternalDataClient().RefreshLotwUsers(out int count, out DateTime fetched, out string error))
            {
                LastError = string.IsNullOrWhiteSpace(error) ? "the engine did not answer." : error;
                return false;
            }
            _answers.Clear();
            _userCount = count;
            LastUpdate = fetched;
            _statusAskedUtc = DateTime.UtcNow;
            return true;
        });
    }
}
