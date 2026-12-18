using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading.Tasks;
using System.Xml;

namespace WSJTX_Controller
{
    public class ClubLogEntity
    {
        public string Name      { get; set; }
        public string Prefix    { get; set; }
        public string Continent { get; set; }
        public int    CqZone    { get; set; }
        public int    Adif      { get; set; }
        public bool   Deleted   { get; set; }
    }

    public class ClubLogProvider : ILookupProvider
    {
        private readonly string _dir;
        private readonly string _dataFile;
        private readonly string _metaFile;
        // AllEntities/EntityCount (RuleUniverse.cs's award-rule DXCC universe lists,
        // Controller.cs's own entity enumeration) stay backed by this flat list --
        // one row per entity, each carrying only its single default prefix. This is
        // NOT used for per-callsign classification (see FindByCallsign: Nexus decides).
        private List<ClubLogEntity> _entities = new List<ClubLogEntity>();
        // Since 2026-12-17 a call's country is Nexus's (FindByCallsign); this file
        // supplies the entity names and the entity list, keyed by Adif.
        private Dictionary<int, ClubLogEntity> _entitiesByAdif = new Dictionary<int, ClubLogEntity>();
        private static readonly HttpClient _http =
            new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        // Must be the cdn subdomain -- clublog.org/cty.php now rejects direct
        // requests ("Unsupported address... requests for this file are made to
        // https://cdn.clublog.org/").
        private const string BaseUrl = "https://cdn.clublog.org/cty.php";

        public string   SourceName  => "Club Log";
        public bool     IsEnabled   { get; private set; }
        public string   LastError   { get; private set; }
        public DateTime LastUpdate  { get; private set; }
        public int      EntityCount => _entities.Count;
        public IReadOnlyList<ClubLogEntity> AllEntities => _entities;
        private string _apiKey = "";

        // ── Big CTY alias/exception data ─────────────────────────────────────────
        // clublog_cty.xml above stores exactly one representative prefix per DXCC
        // entity (e.g. USA = "K"), so FindByCallsign historically could only ever
        // match a callsign whose prefix happened to be that one chosen prefix --
        // every other USA prefix (N, W, ...) silently resolved to nothing, and
        // ambiguous prefixes like "KG4" (shared between Guantanamo Bay and ordinary
        // FCC-sequential USA calls) matched the wrong entity outright. This second,
        // independent file is AD1C's real "Big CTY" country file -- the same one
        // WSJT-X's own User Guide directs users to for updating its bundled cty.dat
        // -- which carries the full alias/exception list per entity. Since 2026-12-17
        // Jimmy only downloads it: the engine loads it as Nexus's country list
        // (--cty-file), and FindByCallsign asks Nexus.
        private readonly string _bigCtyFile;
        private readonly string _bigCtyMetaFile;
        private const string BigCtyUrl = "https://www.country-files.com/bigcty/cty.dat";
        public DateTime BigCtyLastUpdate  { get; private set; }
        // The prefixes and exact calls the file lists (its comma-separated entries), for status.
        public int      BigCtyAliasCount  { get; private set; }

        public ClubLogProvider(string dataRoot)
        {
            _dir      = Path.Combine(dataRoot, "ClubLog");
            _dataFile = Path.Combine(_dir, "clublog_cty.xml");
            _metaFile = Path.Combine(_dir, "metadata.txt");
            _bigCtyFile     = Path.Combine(_dir, "bigcty.dat");
            _bigCtyMetaFile = Path.Combine(_dir, "bigcty_metadata.txt");
            Directory.CreateDirectory(_dir);
        }

        public void Configure(bool enabled, string apiKey)
        {
            IsEnabled = enabled;
            _apiKey   = apiKey ?? "";
        }

        public void Load()
        {
            LastUpdate = ReadMeta(_metaFile);
            if (File.Exists(_dataFile)) ParseFile(_dataFile);
            BigCtyLastUpdate = ReadMeta(_bigCtyMetaFile);
            if (File.Exists(_bigCtyFile)) LoadBigCty();
        }

        public bool NeedsRefresh(int days) =>
            !File.Exists(_dataFile) || (DateTime.UtcNow - LastUpdate).TotalDays >= days;

        public bool NeedsBigCtyRefresh(int days) =>
            !File.Exists(_bigCtyFile) || (DateTime.UtcNow - BigCtyLastUpdate).TotalDays >= days;

        public async Task<bool> RefreshAsync()
        {
            LastError = null;
            if (TestModeGuard.IsTestMode)
            {
                LastError = "Blocked: JIMMY_TEST_DB_PATH is set (test mode) -- no real Club Log traffic allowed.";
                return false;
            }
            var url = string.IsNullOrWhiteSpace(_apiKey)
                ? BaseUrl
                : $"{BaseUrl}?api={Uri.EscapeDataString(_apiKey)}";
            var tmp = Path.Combine(_dir, "clublog_cty.tmp");
            try
            {
                var bytes = await _http.GetByteArrayAsync(url).ConfigureAwait(false);
                var data = DecodeResponse(bytes);
                if (data.TrimStart().StartsWith("Error") || data.Length < 200)
                {
                    LastError = Redact(data.Length < 500 ? data.Trim() : "Club Log returned unexpected response.");
                    return false;
                }
                File.WriteAllText(tmp, data, System.Text.Encoding.UTF8);
                File.Copy(tmp, _dataFile, overwrite: true);
                try { File.Delete(tmp); } catch { }
                LastUpdate = DateTime.UtcNow;
                WriteMeta(_metaFile, LastUpdate);
                ParseFile(_dataFile);
                return _entities.Count > 0;
            }
            catch (Exception ex)
            {
                LastError = Redact(ex.Message);
                try { File.Delete(tmp); } catch { }
                return false;
            }
        }

        // Downloads AD1C's real Big CTY country file (plain text, no auth, no API
        // key/rate-limit concerns unlike Club Log's own API above), which the engine
        // loads as Nexus's country list at its next start. Independent
        // of RefreshAsync()/clublog_cty.xml -- a failure here never touches the
        // existing entity list, and vice versa.
        public async Task<bool> RefreshBigCtyAsync()
        {
            LastError = null;
            if (TestModeGuard.IsTestMode)
            {
                LastError = "Blocked: JIMMY_TEST_DB_PATH is set (test mode) -- no real Big CTY traffic allowed.";
                return false;
            }
            var tmp = Path.Combine(_dir, "bigcty.tmp");
            try
            {
                var text = await _http.GetStringAsync(BigCtyUrl).ConfigureAwait(false);
                if (text.Length < 200)
                {
                    LastError = "Big CTY returned unexpected (too short) response.";
                    return false;
                }
                File.WriteAllText(tmp, text, System.Text.Encoding.UTF8);
                File.Copy(tmp, _bigCtyFile, overwrite: true);
                try { File.Delete(tmp); } catch { }
                BigCtyLastUpdate = DateTime.UtcNow;
                WriteMeta(_bigCtyMetaFile, BigCtyLastUpdate);
                LoadBigCty();
                return BigCtyAliasCount > 0;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                try { File.Delete(tmp); } catch { }
                return false;
            }
        }

        private void LoadBigCty()
        {
            try
            {
                BigCtyAliasCount = CountBigCtyAliases(File.ReadAllText(_bigCtyFile, System.Text.Encoding.UTF8));
            }
            catch (Exception ex)
            {
                LastError = "Big CTY parse error: " + ex.Message;
            }
        }

        // The API key is a Jimmy application secret, not a user credential -- it
        // must never reach the UI or a log file, including inside an error message
        // (e.g. an HttpRequestException that happens to echo the request URI).
        private string Redact(string text) =>
            string.IsNullOrEmpty(text) || string.IsNullOrEmpty(_apiKey)
                ? text
                : text.Replace(_apiKey, "[REDACTED]");

        // cty.php serves the file gzip-compressed (magic bytes 1F 8B) with the
        // original filename ("cty.xml") embedded in the gzip header -- decompress
        // before treating it as text. Falls back to plain UTF-8 decoding in case
        // Club Log ever serves it uncompressed.
        private static string DecodeResponse(byte[] bytes)
        {
            if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                using (var compressed = new MemoryStream(bytes))
                using (var gzip = new GZipStream(compressed, CompressionMode.Decompress))
                using (var reader = new StreamReader(gzip, System.Text.Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        // A call's country by Nexus's list (2026-12-17, EngineHost DXCC_RESOLVE), which the engine
        // builds from the same weekly Big CTY file: its DXCC number, continent and the call's own CQ
        // zone. The entity's name, prefix and deleted flag stay Club Log's, by that number. Answers
        // are kept for the run; while the engine does not answer, nothing is said for 10 seconds,
        // so a stopped engine never slows the decode path. Tests set Resolve.
        internal Func<string, (int Dxcc, string Cont, int CqZone)?> Resolve;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Dxcc, string Cont, int CqZone)?> _resolved =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (int, string, int)?>(StringComparer.Ordinal);
        private DateTime _engineQuietUntil = DateTime.MinValue;

        private bool TryResolve(string call, out (int Dxcc, string Cont, int CqZone)? answer)
        {
            answer = null;
            if (Resolve != null) { answer = Resolve(call); return true; }
            if (DateTime.UtcNow < _engineQuietUntil) return false;
            if (!new ExternalDataClient().ResolveDxcc(call, out int dxcc, out string cont, out int cq))
            {
                _engineQuietUntil = DateTime.UtcNow.AddSeconds(10);
                return false;
            }
            if (dxcc > 0) answer = (dxcc, cont, cq);
            return true;
        }

        public ClubLogEntity FindByCallsign(string call)
        {
            if (!IsEnabled || string.IsNullOrEmpty(call)) return null;
            call = call.Trim().ToUpperInvariant();
            if (!_resolved.TryGetValue(call, out var r))
            {
                if (!TryResolve(call, out r)) return null;   // not kept: asked again once the engine answers
                if (_resolved.Count > 50_000) _resolved.Clear();
                _resolved[call] = r;
            }
            if (r == null || !_entitiesByAdif.TryGetValue(r.Value.Dxcc, out ClubLogEntity e) || e.Deleted) return null;
            return new ClubLogEntity
            {
                Name      = e.Name,
                Prefix    = e.Prefix,
                Continent = string.IsNullOrEmpty(r.Value.Cont) ? e.Continent : r.Value.Cont,
                CqZone    = r.Value.CqZone > 0 ? r.Value.CqZone : e.CqZone,
                Adif      = e.Adif,
                Deleted   = false,
            };
        }

        // Synchronous, offline (FindByCallsign only reads already-downloaded
        // cty.xml data) -- safe for the per-decode hot path.
        public void Contribute(LookupRecord record, string call)
        {
            var entity = FindByCallsign(call);
            if (entity == null) return;

            if (string.IsNullOrEmpty(record.Country))   record.Country   = entity.Name;
            if (record.Dxcc == 0)                       record.Dxcc      = entity.Adif;
            if (string.IsNullOrEmpty(record.Continent)) record.Continent = entity.Continent;
            if (record.CqZone == 0)                     record.CqZone    = entity.CqZone;
            if (string.IsNullOrEmpty(record.Prefix))    record.Prefix    = entity.Prefix;
            // FindByCallsign only ever matches non-deleted entities (see its own
            // filter), so this is always false via this path today -- kept
            // faithful to the data rather than hardcoded, in case that changes.
            record.IsDeletedEntity = entity.Deleted;
            record.Sources.Add(SourceName);
        }

        private void ParseFile(string path)
        {
            try
            {
                var content = File.ReadAllText(path, System.Text.Encoding.UTF8).TrimStart();
                if (content.StartsWith("<"))
                    ParseXml(content);
                else
                    ParseCtyText(content);
            }
            catch (Exception ex)
            {
                LastError = "Parse error: " + ex.Message;
                _entities = new List<ClubLogEntity>();
            }
        }

        private void ParseXml(string xml)
        {
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var result = new List<ClubLogEntity>();

            // SelectNodes returns an empty (non-null) list when nothing matches,
            // never null -- so a plain "?? " fallback here would never trigger.
            // Real Club Log data uses lower-case <entity> tags exclusively.
            var entityNodes = doc.SelectNodes("//*[local-name()='ENTITY']");
            if (entityNodes == null || entityNodes.Count == 0)
                entityNodes = doc.SelectNodes("//*[local-name()='entity']");
            if (entityNodes != null)
            {
                foreach (XmlNode n in entityNodes)
                {
                    var name = Child(n, "NAME") ?? Child(n, "name");
                    if (string.IsNullOrEmpty(name)) continue;
                    var e = new ClubLogEntity
                    {
                        Name      = name,
                        Prefix    = Child(n, "PREFIX")  ?? Child(n, "prefix"),
                        Continent = Child(n, "CONT")    ?? Child(n, "cont"),
                        Deleted   = string.Equals(Child(n, "DELETED") ?? Child(n, "deleted"),
                                                  "TRUE", StringComparison.OrdinalIgnoreCase),
                    };
                    int v;
                    int.TryParse(Child(n, "ADIF") ?? Child(n, "adif"), out v); e.Adif   = v;
                    // Real Club Log XML uses <cqz>, not <cq> -- this previously never
                    // matched, so CqZone silently parsed as 0 for every entity (found
                    // while adding the Big CTY per-callarea zone-override test below).
                    int.TryParse(Child(n, "CQZ")  ?? Child(n, "cqz"),  out v); e.CqZone = v;
                    result.Add(e);
                }
            }

            if (result.Count > 0)
            {
                _entities = result;

                var byAdif = new Dictionary<int, ClubLogEntity>();
                foreach (var e in result)
                    if (e.Adif > 0 && !byAdif.ContainsKey(e.Adif))
                        byAdif[e.Adif] = e;
                _entitiesByAdif = byAdif;
            }
            else
                LastError = "Club Log XML parsed but no entities found; format may have changed.";
        }

        private void ParseCtyText(string text)
        {
            // Standard Big CTY format
            var result = new List<ClubLogEntity>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r').Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith(" ")) continue;
                // Entity header: "Name:  cqz, ituz, cont, cap, prefix, adif, *flag:"
                var colon = line.IndexOf(':');
                if (colon < 1) continue;
                var name   = line.Substring(0, colon).Trim();
                var fields = line.Substring(colon + 1).TrimEnd(':').Split(',');
                var e = new ClubLogEntity { Name = name };
                if (fields.Length >= 3) e.Continent = fields[2].Trim();
                if (fields.Length >= 5) e.Prefix    = fields[4].Trim().TrimStart('*');
                int v;
                if (fields.Length >= 1 && int.TryParse(fields[0].Trim(), out v)) e.CqZone = v;
                if (fields.Length >= 6 && int.TryParse(fields[5].Trim().TrimStart('*'), out v)) e.Adif = v;
                if (!string.IsNullOrEmpty(name)) result.Add(e);
            }

            if (result.Count > 0)
                _entities = result;
            else
                LastError = "Club Log CTY text parsed but no entities found.";
        }

        // The entries of AD1C's Big CTY file: its indented, comma-separated prefix and exact-call
        // lists (each block ends with ';').
        internal static int CountBigCtyAliases(string text)
        {
            int n = 0;
            foreach (var raw in text.Split('\n'))
            {
                if (raw.Length == 0 || !char.IsWhiteSpace(raw[0])) continue;
                foreach (var token in raw.Trim().TrimEnd(';').Split(','))
                    if (token.Trim().Length > 0) n++;
            }
            return n;
        }

        private static string Child(XmlNode parent, string tag)
        {
            var n = parent.SelectSingleNode($"*[local-name()='{tag}']");
            var t = n?.InnerText?.Trim();
            return string.IsNullOrEmpty(t) ? null : t;
        }

        private static DateTime ReadMeta(string metaFile)
        {
            try
            {
                if (!File.Exists(metaFile)) return DateTime.MinValue;
                DateTime dt;
                return DateTime.TryParse(File.ReadAllText(metaFile).Trim(), out dt)
                    ? dt : DateTime.MinValue;
            }
            catch { return DateTime.MinValue; }
        }

        private static void WriteMeta(string metaFile, DateTime dt)
        {
            try { File.WriteAllText(metaFile, dt.ToString("o")); } catch { }
        }
    }
}
