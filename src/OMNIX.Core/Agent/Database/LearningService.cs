using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;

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
    /// the recipes in %AppData%\OMNIX\memory\ so it survives restart/uninstall;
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
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "OMNIX", "memory", "knowledge-pack.json");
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
                return Encoding.UTF8.GetString(ms.ToArray());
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
            get { try { return File.Exists(PauseFlagPath); } catch { return false; } }
        }

        public bool SetPaused(bool paused)
        {
            try
            {
                if (paused)
                {
                    Directory.CreateDirectory(
                        Path.GetDirectoryName(PauseFlagPath));
                    File.WriteAllText(PauseFlagPath,
                        "OMNIX learning paused by user. Delete this file or " +
                        "resume in About to re-enable.\n", new UTF8Encoding(false));
                }
                else if (File.Exists(PauseFlagPath))
                {
                    File.Delete(PauseFlagPath);
                }
                return IsPaused == paused;
            }
            catch { return false; }
        }

        /// <summary>Forget every local recipe. Knowledge pack is untouched.</summary>
        public bool DeleteAllRecipes()
        {
            try { return OpenRecipes().Clear(); }
            catch { return false; }
        }

        /// <summary>Forget one local recipe by structural hash.</summary>
        public bool ForgetRecipe(string hash)
        {
            try { return OpenRecipes().Delete(hash); }
            catch { return false; }
        }

        /// <summary>
        /// Import an anonymized export (own recipes from another PC).
        /// Bounded, re-sanitized, idempotent (counts take max). Returns
        /// how many recipes were new/changed, or -1 on invalid input.
        /// </summary>
        public int ImportRecipesJson(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json) ||
                    json.Length > RecipeStore.MaxRecipeFileBytes) return -1;
                JObject root;
                using (var reader = new Newtonsoft.Json.JsonTextReader(
                           new StringReader(json)))
                {
                    reader.DateParseHandling =
                        Newtonsoft.Json.DateParseHandling.None;
                    reader.MaxDepth = 32;
                    root = JObject.Load(reader);
                }
                var recipes = root["recipes"] as JArray;
                if (recipes == null) return -1;
                var incoming = recipes
                    .Take(RecipeStore.MaxRecipes)
                    .Select(t => BuildRecipe.FromJson(t as JObject))
                    .Where(r => r != null)
                    .ToList();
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
        public string PromptHint()
        {
            if (IsPaused) return null;
            try
            {
                return RecipeAdvisor.PromptHint(
                    OpenRecipes().Recipes, LoadCurrentPackCached());
            }
            catch { return null; }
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
                if (_cachedPack != null && _cachedPackKey == key) return _cachedPack;
                _cachedPack = LoadCurrentPack();
                _cachedPackKey = key;
                return _cachedPack;
            }
        }

        public int RecipeCount
        {
            get { return OpenRecipes().Recipes.Count; }
        }

        /// <summary>Most recently seen local recipe, or null when memory is empty.</summary>
        public BuildRecipe LatestRecipe()
        {
            return OpenRecipes().Recipes
                .OrderByDescending(r => r.LastSeenUtc, StringComparer.Ordinal)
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
            return OpenRecipes().ExportAnonymized();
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
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("knowledge pack URL must be https", "url");
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using (var client = new HttpClient(handler))
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("OMNIX");
                using (var response = client.GetAsync(url,
                    HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    response.EnsureSuccessStatusCode();
                    using (var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    {
                        // HttpClient.Timeout covers headers; bound body reads too.
                        try { if (stream.CanTimeout) stream.ReadTimeout = 20000; } catch { }
                    using (var ms = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            // Byte cap for a char-capped document (UTF-8).
                            if (ms.Length + read > KnowledgePack.MaxPackChars * 3L)
                                throw new InvalidOperationException("knowledge pack too large");
                            ms.Write(buffer, 0, read);
                        }
                        return Encoding.UTF8.GetString(ms.ToArray());
                    }
                    }
                }
            }
        }
    }
}
