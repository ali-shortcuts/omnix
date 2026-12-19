using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;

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
                if (File.Exists(_packPath) &&
                    new FileInfo(_packPath).Length <= KnowledgePack.MaxPackChars)
                {
                    var saved = KnowledgePack.Parse(File.ReadAllText(_packPath));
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
            version = current.Version;
            KnowledgePack merged;
            string error;
            bool updated = KnowledgePack.TryUpdate(
                DefaultPackUrl, current, fetcher ?? FetchHttps, out merged, out error);
            if (updated)
            {
                version = merged.Version;
                SavePack(merged);
                return KnowledgeUpdateStatus.Updated;
            }
            if (error == null) return KnowledgeUpdateStatus.UpToDate;
            return error.IndexOf("offline", StringComparison.OrdinalIgnoreCase) >= 0
                ? KnowledgeUpdateStatus.Offline
                : KnowledgeUpdateStatus.Rejected;
        }

        private void SavePack(KnowledgePack pack)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(_packPath));
                Directory.CreateDirectory(dir);
                string tmp = _packPath + ".tmp";
                File.WriteAllText(tmp, pack.Serialize(), new UTF8Encoding(false));
                if (File.Exists(_packPath)) File.Replace(tmp, _packPath, null);
                else File.Move(tmp, _packPath);
            }
            catch { /* update still applies this session; next launch re-fetches */ }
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
                    using (var ms = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (ms.Length + read > KnowledgePack.MaxPackChars)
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
