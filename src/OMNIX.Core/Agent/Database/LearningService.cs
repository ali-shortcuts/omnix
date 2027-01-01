using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>Outcome of a user-triggered knowledge-pack update check.</summary>
    public enum KnowledgeUpdateStatus
    {
        Updated,
        UpToDate,
        Offline,
        Rejected
    }

    /// <summary>
    /// In-app wiring for learning (docs/LEARNING.md): the About page calls this
    /// only from explicit user clicks. Fetching is read-only HTTPS of the public
    /// pack in the GitHub repo (no account, no credentials, nothing uploaded);
    /// sharing only builds a prefilled GitHub issue URL / export JSON that the
    /// user reviews and sends themselves. A fetched pack is persisted next to
    /// the recipes in %AppData%\OMNIX\memory\ so it survives restart/update; complete uninstall removes it;
    /// a missing/corrupt/tampered file falls back to the bundled pack.
    /// Pure logic apart from file/HTTP IO; the fetcher is injectable for tests.
    /// </summary>
    public sealed class LearningService
    {
        public const string Repo = "ali-shortcuts/omnix";
        public const string DefaultPackUrl =
            "https://raw.githubusercontent.com/ali-shortcuts/omnix/main/knowledge/knowledge-pack.json";

        private readonly string _packPath;
        private readonly string _recipesPath;

        public LearningService(string packPath, string recipesPath)
        {
            if (string.IsNullOrWhiteSpace(packPath)) throw new ArgumentException("packPath is required", "packPath");
            if (string.IsNullOrWhiteSpace(recipesPath)) throw new ArgumentException("recipesPath is required", "recipesPath");
            _packPath = packPath;
            _recipesPath = recipesPath;
        }

        public static string DefaultPackPath
        {
            get
            {
                return Path.Combine(
                    OMNIX.Core.Logging.OmnixDataPaths.RoamingOmnixDir,
                    "memory", "knowledge-pack.json");
            }
        }

        public static LearningService OpenDefault()
        {
            return new LearningService(DefaultPackPath, RecipeStore.DefaultPath);
        }

        /// <summary>Saved fetched pack when valid + checksum-verified, else the bundled pack.</summary>
        public KnowledgePack LoadCurrentPack()
        {
            try
            {
                if (File.Exists(_packPath))
                {
                    // Bounded stream read (bytes, not chars: a Persian pack
                    // is ~2 bytes/char) so a grown/corrupt file cannot be
                    // read unboundedly into the Office process.
                    string json = ReadBounded(_packPath, KnowledgePack.MaxPackChars * 3L);
                    var saved = json == null ? null : KnowledgePack.Parse(json);
                    if (saved != null && saved.VerifyChecksum() &&
                        KnowledgePack.CompareVersions(saved.Version, KnowledgePack.BundledPack().Version) >= 0)
                        return saved;
                }
            }
            catch { /* corrupt/unreadable saved pack: bundled fallback below */ }
            return KnowledgePack.BundledPack();
        }

        /// <summary>
        /// User-triggered update: fetch, verify checksum, never downgrade
        /// (KnowledgePack.TryUpdate), persist the merged pack on success.
        /// Any failure keeps the current pack and reports Offline/Rejected.
        /// </summary>
        public KnowledgeUpdateStatus UpdatePack(Func<string, string> fetcher, out string version)
        {
            var current = LoadCurrentPack();
            // Two-number display form only (Ali's version rule): the raw
            // three-segment pack version is internal comparison data.
            version = current.DisplayVersion;
            KnowledgePack merged;
            string error;
            bool updated = KnowledgePack.TryUpdate(
                DefaultPackUrl, current, fetcher ?? FetchHttps, out merged, out error);
            if (updated)
            {
                // The merged pack lives only in the saved file; reporting
                // Updated when the save failed would revert on restart.
                if (!SavePack(merged)) return KnowledgeUpdateStatus.Rejected;
                // Same length + same mtime tick would otherwise keep the
                // stamp cache serving the pre-update pack in this process.
                lock (PackCacheLock) { _cachedPack = null; _cachedPackKey = null; }
                version = merged.DisplayVersion;
                return KnowledgeUpdateStatus.Updated;
            }
            if (error == null) return KnowledgeUpdateStatus.UpToDate;
            return error.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0
                ? KnowledgeUpdateStatus.Offline
                : KnowledgeUpdateStatus.Rejected;
        }

        private bool SavePack(KnowledgePack pack)
        {
            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(_packPath));
                Directory.CreateDirectory(dir);
                tmp = _packPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, pack.Serialize(), new UTF8Encoding(false));
                if (File.Exists(_packPath)) File.Replace(tmp, _packPath, null);
                else File.Move(tmp, _packPath);
                tmp = null;
                return true;
            }
            catch { return false; }
            finally
            {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static string ReadBounded(string path, long maxBytes)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[8192];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length + read > maxBytes) return null;
                    ms.Write(buffer, 0, read);
                }
                return Util.TextFileDecoder.Decode(ms.ToArray());
            }
        }

        // --- User control (proven-product pattern: Claude/Copilot/ChatGPT
        // all let the user pause, inspect and delete memory; OMNIX had
        // count/share/export only). Pause = stop recording AND stop using
        // memory, keep what is stored; Delete = forget local recipes.
        // The flag is a file beside the recipes, so it survives restart
        // and is shared by every Office process without settings storage.

        private string PauseFlagPath
        {
            get
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(_recipesPath));
                return Path.Combine(dir, "learning-paused.txt");
            }
        }

        public bool IsPaused
        {
            // Fail closed: File.Exists returns false (not an exception)
            // for a flag it cannot access, which failed open against the
            // user's possible opt-out. Probe attributes instead: present
            // (file or directory) = paused, genuinely absent = active,
            // anything else = paused.
            get
            {
                try { File.GetAttributes(PauseFlagPath); return true; }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
                catch { return true; }
            }
        }

        public bool SetPaused(bool paused)
        {
            try
            {
                // Under the recipe-store lock, so a recording in another
                // Office process cannot slip past a pause (RecordBuild
                // re-checks IsPaused inside the same lock).
                bool done = new RecipeStore(_recipesPath).TryRunExclusive(() =>
                {
                    if (paused)
                    {
                        Directory.CreateDirectory(
                            Path.GetDirectoryName(PauseFlagPath));
                        string tmp = PauseFlagPath + "." +
                            Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(tmp,
                                "OMNIX learning paused by user. Delete this file or " +
                                "resume in About to re-enable.\n",
                                new UTF8Encoding(false));
                            if (File.Exists(PauseFlagPath))
                                File.Replace(tmp, PauseFlagPath, null);
                            else File.Move(tmp, PauseFlagPath);
                        }
                        finally
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); }
                            catch { }
                        }
                    }
                    else if (File.Exists(PauseFlagPath))
                    {
                        File.Delete(PauseFlagPath);
                    }
                });
                return done && IsPaused == paused;
            }
            catch { return false; }
        }

        /// <summary>
        /// Records one build outcome unless learning is paused. The pause
        /// check runs again inside the store write lock, closing the race
        /// where the user pauses between build end and recording. Returns
        /// the recipe, or null when paused / not recorded.
        /// </summary>
        public BuildRecipe RecordBuild(DatabaseSpec spec, string templateName,
            bool verified, int corrections, int stageCount, string appVersion)
        {
            InvalidateHintCache();
            if (IsPaused) return null;
            try
            {
                var store = OpenRecipes();
                return store.Record(spec, templateName, verified, corrections,
                    stageCount, appVersion, null, () => !IsPaused);
            }
            catch { return null; }
        }

        /// <summary>Forget every local recipe. Knowledge pack is untouched.</summary>
        public bool DeleteAllRecipes()
        {
            InvalidateHintCache();
            try { return OpenRecipes().Clear(); }
            catch { return false; }
        }

        /// <summary>
        /// Import an anonymized export (own recipes from another PC).
        /// Bounded, schema-checked, re-sanitized, idempotent (counts take
        /// max). Returns how many recipes were new/changed and persisted,
        /// or -1 on invalid input / failed save.
        /// </summary>
        public int ImportRecipesJson(string json)
        {
            InvalidateHintCache();
            try
            {
                json = Util.TextFileDecoder.StripBom(json);
                if (string.IsNullOrWhiteSpace(json) ||
                    json.Length > RecipeStore.MaxRecipeFileBytes) return -1;
                JObject root;
                using (var reader = new Newtonsoft.Json.JsonTextReader(
                           new StringReader(json)))
                {
                    reader.DateParseHandling =
                        Newtonsoft.Json.DateParseHandling.None;
                    reader.MaxDepth = 32;
                    root = JObject.Load(reader, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling =
                            DuplicatePropertyNameHandling.Error
                    });
                    if (reader.Read()) return -1; // trailing content
                }
                // An export always carries the schema marker; a foreign or
                // hand-edited file without it is not silently half-imported.
                var schema = root["schema"] as JValue;
                if (schema == null || (string)schema != "omnix-recipes/1")
                    return -1;
                var recipes = root["recipes"] as JArray;
                if (recipes == null || recipes.Count > RecipeStore.MaxRecipes)
                    return -1;
                if (recipes.Any(t => !(t is JObject))) return -1;
                var incoming = recipes
                    .Select(t => BuildRecipe.FromJson((JObject)t))
                    .Where(r => r != null)
                    .ToList();
                // Junk shapes (no entities/fields, duplicate keys,
                // over-cap truncation) reject the whole file like every
                // other strict-import violation, never half-import.
                if (incoming.Count != recipes.Count ||
                    incoming.Any(r => !RecipeMemory.HasValidShape(r)) ||
                    recipes.Any(t =>
                    {
                        var entities = ((JObject)t)["entities"] as JArray;
                        return entities == null || entities.Count > 32 ||
                            entities.Any(e => !((e as JObject) != null &&
                                ((JObject)e)["fields"] is JArray &&
                                ((JArray)((JObject)e)["fields"]).Count <= 64));
                    }))
                    return -1;
                return OpenRecipes().Import(incoming);
            }
            catch { return -1; }
        }

        // --- Build-path consumption (RecipeAdvisor): local recipes + the
        // current pack finally feed back into builds, structure only.
        // Advisory/fill-missing only; sharing stays opt-in above. ---

        /// <summary>Structural advice for a spec about to be built, or null.</summary>
        public RecipeAdvice AdviseForSpec(DatabaseSpec spec, string templateName)
        {
            if (IsPaused) return null;
            try { return RecipeAdvisor.AdviseForSpec(spec, templateName, OpenRecipes().Recipes, LoadCurrentPackCached()); }
            catch { return null; }
        }

        /// <summary>Proven-template advice for a failed spec retry, or null.</summary>
        public RecipeAdvice AdviseForRequest(string requestText)
        {
            if (IsPaused) return null;
            try { return RecipeAdvisor.AdviseForRequest(requestText, OpenRecipes().Recipes, LoadCurrentPackCached()); }
            catch { return null; }
        }

        /// <summary>Fills missing capacity/language from pack defaults.</summary>
        public System.Collections.Generic.List<string> ApplyTemplateDefaults(
            JObject args, string templateName)
        {
            if (IsPaused) return new System.Collections.Generic.List<string>();
            try { return RecipeAdvisor.ApplyTemplateDefaults(args, templateName, LoadCurrentPackCached()); }
            catch { return new System.Collections.Generic.List<string>(); }
        }

        /// <summary>Bounded proven-template hint for the system prompt, or null.</summary>
        private static readonly object HintCacheLock = new object();
        private static string _cachedHintKey;
        private static string _cachedHint;

        public string PromptHint()
        {
            if (IsPaused) return null;
            try
            {
                // Round 16: the system prompt is rebuilt every
                // gateway round, and this reloaded/reparsed the
                // recipe store, JSON-cloned the pack and re-merged
                // every recipe each time. Cache against the file
                // stamps (path+length+mtime of recipes and pack);
                // a recorded build, import, delete or pack update
                // changes a stamp and recomputes. Pause is checked
                // above on every call, never cached.
                string key = HintStamp(_recipesPath) + "|" +
                    HintStamp(_packPath);
                lock (HintCacheLock)
                {
                    if (_cachedHintKey == key) return _cachedHint;
                }
                string hint = RecipeAdvisor.PromptHint(
                    OpenRecipes().Recipes, LoadCurrentPackCached());
                lock (HintCacheLock)
                {
                    _cachedHintKey = key;
                    _cachedHint = hint;
                }
                return hint;
            }
            catch { return null; }
        }

        /// <summary>Top-k catalogue structure hint for this
        /// request's words (1,459-type seeds), or null. Cached
        /// against the same file stamps as PromptHint plus the
        /// exact request text: the system prompt is rebuilt every
        /// gateway round and re-merging every recipe per round
        /// was the cost PromptHint's cache removed.</summary>
        private static string _cachedCatalogueKey;
        private static string _cachedCatalogueRequest;
        private static string _cachedCatalogueHint;

        public string CatalogueHint(string requestText)
        {
            if (IsPaused ||
                string.IsNullOrWhiteSpace(requestText))
                return null;
            try
            {
                string key = HintStamp(_recipesPath) + "|" +
                    HintStamp(_packPath);
                lock (HintCacheLock)
                {
                    if (_cachedCatalogueKey == key &&
                        _cachedCatalogueRequest == requestText)
                        return _cachedCatalogueHint;
                }
                string hint = RecipeAdvisor.CatalogueHint(
                    requestText, OpenRecipes().Recipes,
                    LoadCurrentPackCached());
                lock (HintCacheLock)
                {
                    _cachedCatalogueKey = key;
                    _cachedCatalogueRequest = requestText;
                    _cachedCatalogueHint = hint;
                }
                return hint;
            }
            catch { return null; }
        }

        private static void InvalidateHintCache()
        {
            lock (HintCacheLock)
            {
                _cachedHintKey = null;
                _cachedHint = null;
                _cachedCatalogueKey = null;
                _cachedCatalogueRequest = null;
                _cachedCatalogueHint = null;
            }
        }

        private static string HintStamp(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return path + "|" + (info.Exists
                    ? info.Length + "|" +
                      info.LastWriteTimeUtc.Ticks
                    : "absent");
            }
            catch { return path + "|unknown"; }
        }

        private static readonly object PackCacheLock = new object();
        private static string _cachedPackKey;
        private static KnowledgePack _cachedPack;

        /// <summary>
        /// LoadCurrentPack with a file-stamp cache: the build path calls
        /// this per build, and rebuilding the bundled pack parses every
        /// template. The stamp (path+length+mtime) invalidates the cache
        /// when About fetches a newer pack in the same process.
        /// </summary>
        public KnowledgePack LoadCurrentPackCached()
        {
            string key;
            try
            {
                var info = new FileInfo(_packPath);
                key = _packPath + "|" + (info.Exists
                    ? info.Length + "|" + info.LastWriteTimeUtc.Ticks
                    : "bundled");
            }
            catch { return LoadCurrentPack(); }
            lock (PackCacheLock)
            {
                if (_cachedPack == null || _cachedPackKey != key)
                {
                    _cachedPack = LoadCurrentPack();
                    _cachedPackKey = key;
                }
                // Clone on the way out: KnowledgePack fields are mutable,
                // and one caller mutating the shared cached instance must
                // not poison every later build in this process.
                return _cachedPack.Clone();
            }
        }

        public int RecipeCount
        {
            get { return OpenRecipes().Recipes.Count; }
        }

        /// <summary>Most recently seen local recipe, or null when memory is empty.</summary>
        public BuildRecipe LatestRecipe()
        {
            // Timestamp ties (one-second granularity) break toward the
            // most recently recorded entry: Record/Import keep list order
            // as recency order, so sharing offers the recipe just built.
            return OpenRecipes().Recipes
                .Select((recipe, index) => new { Recipe = recipe, Index = index })
                .OrderByDescending(x => x.Recipe.LastSeenUtc, StringComparer.Ordinal)
                .ThenByDescending(x => x.Index)
                .Select(x => x.Recipe)
                .FirstOrDefault();
        }

        /// <summary>
        /// Prefilled GitHub issue URL for the latest recipe (structure only),
        /// or null when there is nothing to share. Opening it uploads nothing;
        /// the user reviews and submits on GitHub themselves.
        /// </summary>
        public string ShareLatestRecipeUrl()
        {
            var latest = LatestRecipe();
            return latest == null ? null : RecipeMemory.GitHubIssueUrl(Repo, latest);
        }

        /// <summary>All local recipes as anonymized JSON for a user-chosen export file.</summary>
        public string ExportRecipesJson()
        {
            int count;
            return ExportRecipesJson(out count);
        }

        /// <summary>Export plus the exact count in that snapshot (no re-read race).</summary>
        public string ExportRecipesJson(out int count)
        {
            var store = OpenRecipes();
            count = store.Recipes.Count;
            return store.ExportAnonymized();
        }

        private RecipeStore OpenRecipes()
        {
            var store = new RecipeStore(_recipesPath);
            store.Load();
            return store;
        }

        /// <summary>
        /// Real HTTPS GET of the public pack. No credentials, redirects refused
        /// (a redirect could bounce the fetch to a different origin), and the
        /// body is streamed with a hard cap instead of buffering unboundedly.
        /// </summary>
        public static string FetchHttps(string url)
        {
            Uri uri;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
                uri.Query.Length > 0)
                throw new ArgumentException("knowledge pack URL must be https", "url");
            // Same TLS 1.2 floor as every provider call: if this fetch is
            // the process's first network call, the protocol floor must not
            // depend on OS/.NET defaults (which may still allow TLS 1.0/1.1).
            HttpClientFactory.EnsureTls();
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using (var client = new HttpClient(handler, disposeHandler: true))
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("OMNIX");
                using (var response = client.GetAsync(url,
                    HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    response.EnsureSuccessStatusCode();
                    long? declared = response.Content.Headers.ContentLength;
                    if (declared.HasValue &&
                        declared.Value > KnowledgePack.MaxPackChars * 3L)
                        throw new InvalidOperationException("knowledge pack too large");
                    using (var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    {
                        // HttpClient.Timeout covers headers and
                        // ReadTimeout each single read: a slow-drip
                        // body (a chunk every 19s up to the byte
                        // cap) hung the update check indefinitely.
                        // One overall deadline bounds the whole body.
                        var overallDeadline =
                            DateTime.UtcNow.AddSeconds(30);
                        try { if (stream.CanTimeout) stream.ReadTimeout = 20000; } catch { }
                    using (var ms = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (DateTime.UtcNow > overallDeadline)
                                throw new InvalidOperationException(
                                    "knowledge pack download timed out");
                            // Byte cap for a char-capped document (UTF-8).
                            if (ms.Length + read > KnowledgePack.MaxPackChars * 3L)
                                throw new InvalidOperationException("knowledge pack too large");
                            ms.Write(buffer, 0, read);
                        }
                        return Util.TextFileDecoder.Decode(ms.ToArray());
                    }
                    }
                }
            }
        }
    }
}
