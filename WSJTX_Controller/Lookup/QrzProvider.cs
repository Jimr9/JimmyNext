using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;

namespace WSJTX_Controller
{
    [Serializable]
    [XmlRoot("QrzCache")]
    public class QrzCacheFile
    {
        [XmlElement("Entry")]
        public List<QrzCacheEntry> Entries { get; set; } = new List<QrzCacheEntry>();
    }

    [Serializable]
    public class QrzCacheEntry
    {
        [XmlAttribute] public string Callsign   { get; set; }
        [XmlAttribute] public string Country    { get; set; }
        [XmlAttribute] public string State      { get; set; }
        [XmlAttribute] public string Grid       { get; set; }
        [XmlAttribute] public string Continent  { get; set; }
        [XmlAttribute] public string Name       { get; set; }
        [XmlAttribute] public string LicenseClass { get; set; }
        [XmlAttribute] public string County     { get; set; }
        [XmlAttribute] public string CqZone      { get; set; }
        [XmlAttribute] public string ItuZone     { get; set; }
        [XmlAttribute] public string QslManager { get; set; }
        [XmlAttribute] public string Email       { get; set; }
        [XmlAttribute] public string CachedAt  { get; set; }

        [XmlIgnore]
        public DateTime CachedAtDt
        {
            get { DateTime dt; return DateTime.TryParse(CachedAt, out dt) ? dt : DateTime.MinValue; }
        }
    }

    public class QrzProvider : IOnlineLookupProvider
    {
        private readonly string _cacheFile;
        private Dictionary<string, QrzCacheEntry> _cache =
            new Dictionary<string, QrzCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly object _cacheLock = new object();
        private readonly SemaphoreSlim _rateLimiter = new SemaphoreSlim(1, 1);
        private static readonly XmlSerializer _xmlSer =
            new XmlSerializer(typeof(QrzCacheFile));
        private bool _cacheLoaded;

        public string SourceName   => "QRZ";
        public bool   IsEnabled    { get; private set; }
        public string Username     { get; private set; } = "";
        public string LastError    { get; private set; }
        public string AuthCallsign { get; private set; }  // callsign confirmed by QRZ login
        private string _password  = "";
        private int    _cacheDays = 7;

        public QrzProvider(string dataRoot)
        {
            var dir = Path.Combine(dataRoot, "QRZ");
            Directory.CreateDirectory(dir);
            _cacheFile = Path.Combine(dir, "qrz_cache.xml");
        }

        public void Configure(bool enabled, string username, string password, int cacheDays)
        {
            IsEnabled  = enabled && !string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password);
            Username   = username  ?? "";
            _password  = password  ?? "";
            _cacheDays = Math.Max(1, cacheDays);
            if (!_cacheLoaded) { LoadCache(); _cacheLoaded = true; }
        }

        public LookupRecord GetCached(string call)
        {
            if (!IsEnabled || string.IsNullOrEmpty(call)) return null;
            lock (_cacheLock)
            {
                QrzCacheEntry e;
                if (!_cache.TryGetValue(call, out e)) return null;
                if ((DateTime.UtcNow - e.CachedAtDt).TotalDays >= _cacheDays) return null;
                return ToResult(e);
            }
        }

        // When this specific call was last actually fetched from QRZ (not just
        // displayed) -- lets a caller show how stale a cache hit is, e.g. the
        // Lookup dialog's status line. Null if not cached (or the cache entry has
        // aged out, same freshness rule as GetCached).
        public DateTime? GetCachedAt(string call)
        {
            if (!IsEnabled || string.IsNullOrEmpty(call)) return null;
            lock (_cacheLock)
            {
                QrzCacheEntry e;
                if (!_cache.TryGetValue(call, out e)) return null;
                if ((DateTime.UtcNow - e.CachedAtDt).TotalDays >= _cacheDays) return null;
                return e.CachedAtDt;
            }
        }

        // The most recent CachedAt across every cached entry -- CachedAt is only
        // ever set when a fresh network fetch actually happens (LookupAsync), not
        // on a cache-hit reuse, so this reflects "last time we actually talked to
        // QRZ," not just "last time any callsign was displayed."
        public DateTime? LastSuccessfulLookup
        {
            get
            {
                lock (_cacheLock)
                {
                    DateTime? latest = null;
                    foreach (var e in _cache.Values)
                    {
                        var dt = e.CachedAtDt;
                        if (dt != DateTime.MinValue && (latest == null || dt > latest.Value))
                            latest = dt;
                    }
                    return latest;
                }
            }
        }

        // Cache-only, synchronous -- safe for the per-decode hot path. Fills
        // whatever the cached entry has; leaves everything else on record alone.
        public void Contribute(LookupRecord record, string call)
        {
            var cached = GetCached(call);
            if (cached == null) return;

            if (string.IsNullOrEmpty(record.Name))         record.Name         = cached.Name;
            if (string.IsNullOrEmpty(record.LicenseClass))  record.LicenseClass = cached.LicenseClass;
            if (string.IsNullOrEmpty(record.Grid))       record.Grid       = cached.Grid;
            if (string.IsNullOrEmpty(record.State))      record.State      = cached.State;
            if (string.IsNullOrEmpty(record.Country))    record.Country    = cached.Country;
            if (string.IsNullOrEmpty(record.Continent))  record.Continent  = cached.Continent;
            if (string.IsNullOrEmpty(record.County))     record.County     = cached.County;
            if (record.CqZone == 0)                      record.CqZone     = cached.CqZone;
            if (record.ItuZone == 0)                      record.ItuZone    = cached.ItuZone;
            if (string.IsNullOrEmpty(record.QslManager)) record.QslManager = cached.QslManager;
            if (string.IsNullOrEmpty(record.Email))      record.Email      = cached.Email;
            record.Sources.Add(SourceName);
        }

        public bool NeedsLookup(string call)
        {
            if (!IsEnabled || string.IsNullOrEmpty(call)) return false;
            lock (_cacheLock)
            {
                QrzCacheEntry e;
                if (!_cache.TryGetValue(call, out e)) return true;
                return (DateTime.UtcNow - e.CachedAtDt).TotalDays >= _cacheDays;
            }
        }

        // Through the engine (EngineHost QRZ_LOOKUP, Nexus's tempo_core::qrz, 2026-12-17), as
        // HamQTH already is: the engine logs in, keeps the session key and parses the answer.
        public async Task<LookupRecord> LookupAsync(string call)
        {
            if (!IsEnabled || string.IsNullOrEmpty(call)) return null;
            if (TestModeGuard.IsTestMode)
            {
                LastError = "Blocked: JIMMY_TEST_DB_PATH is set (test mode) -- no real QRZ traffic allowed.";
                return null;
            }
            await _rateLimiter.WaitAsync().ConfigureAwait(false);
            try
            {
                var cached = GetCached(call);
                if (cached != null) return cached;

                QrzLookupResult r = null;
                string error = null;
                await Task.Run(() => { r = new ExternalDataClient().LookupQrz(Username, _password, call, out error); }).ConfigureAwait(false);
                if (r == null) { LastError = error; return null; }

                var entry = r.Found
                    ? new QrzCacheEntry
                    {
                        Callsign   = (r.Call ?? call).ToUpperInvariant(),
                        Country    = r.Country,
                        State      = r.State,
                        Grid       = r.Grid,
                        Continent  = r.Continent,
                        Name       = r.Name,
                        LicenseClass = r.LicenseClass,
                        County     = r.County,
                        CqZone     = r.CqZone?.ToString() ?? "",
                        ItuZone    = r.ItuZone?.ToString() ?? "",
                        QslManager = r.QslVia,
                        Email      = r.Email,
                        CachedAt   = DateTime.UtcNow.ToString("o"),
                    }
                    // Not in QRZ: remembered as empty, so it is not asked again until the cache ages.
                    : new QrzCacheEntry { Callsign = call.ToUpperInvariant(), CachedAt = DateTime.UtcNow.ToString("o") };
                lock (_cacheLock) { _cache[entry.Callsign] = entry; }
                SaveCache();
                LastError = null;
                return ToResult(entry);
            }
            finally
            {
                await Task.Delay(150).ConfigureAwait(false);
                _rateLimiter.Release();
            }
        }

        public async Task<bool> TestAsync()
        {
            LastError    = null;
            AuthCallsign = null;
            if (TestModeGuard.IsTestMode)
            {
                LastError = "Blocked: JIMMY_TEST_DB_PATH is set (test mode) -- no real QRZ traffic allowed.";
                return false;
            }
            bool ok = false; string call = null, error = null;
            await Task.Run(() => { ok = new ExternalDataClient().TestQrz(Username, _password, out call, out error); }).ConfigureAwait(false);
            LastError    = error;
            AuthCallsign = call;
            return ok;
        }

        private static LookupRecord ToResult(QrzCacheEntry e) => new LookupRecord
        {
            Callsign   = e.Callsign,
            Country    = e.Country,
            State      = e.State,
            Grid       = e.Grid,
            Continent  = e.Continent,
            Name       = e.Name,
            LicenseClass = e.LicenseClass,
            County     = e.County,
            CqZone     = ParseZone(e.CqZone),
            ItuZone    = ParseZone(e.ItuZone),
            QslManager = e.QslManager,
            Email      = e.Email,
        };

        private static int ParseZone(string s)
        {
            int z;
            return int.TryParse(s, out z) ? z : 0;
        }

        private void LoadCache()
        {
            try
            {
                if (!File.Exists(_cacheFile)) return;
                QrzCacheFile f;
                using (var r = new StreamReader(_cacheFile))
                    f = (QrzCacheFile)_xmlSer.Deserialize(r);
                lock (_cacheLock)
                    _cache = f.Entries
                        .Where(e => !string.IsNullOrEmpty(e.Callsign))
                        .ToDictionary(e => e.Callsign, e => e, StringComparer.OrdinalIgnoreCase);
            }
            catch { lock (_cacheLock) _cache = new Dictionary<string, QrzCacheEntry>(StringComparer.OrdinalIgnoreCase); }
        }

        public void SaveCache()
        {
            try
            {
                List<QrzCacheEntry> entries;
                lock (_cacheLock) entries = _cache.Values.ToList();
                using (var w = new StreamWriter(_cacheFile, false, System.Text.Encoding.UTF8))
                    _xmlSer.Serialize(w, new QrzCacheFile { Entries = entries });
            }
            catch { }
        }

        public void PurgeOldEntries()
        {
            if (!_cacheLoaded) return;
            var cutoff = DateTime.UtcNow.AddDays(-_cacheDays * 3);
            lock (_cacheLock)
            {
                var old = _cache.Where(kv => kv.Value.CachedAtDt < cutoff)
                                .Select(kv => kv.Key).ToList();
                foreach (var k in old) _cache.Remove(k);
            }
        }
    }
}
