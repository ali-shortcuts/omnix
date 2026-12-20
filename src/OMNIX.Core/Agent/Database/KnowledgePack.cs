using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Security;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Versioned, checksummed bundle of shared structural knowledge: anonymized
    /// build recipes + template defaults (plain string values). The canonical
    /// copy lives in the GitHub repo at knowledge/knowledge-pack.json; the app
    /// may FETCH it read-only (no account or credentials needed for a public
    /// raw file) and falls back to BundledPack() offline. The app never pushes:
    /// contributions arrive only via a user-reviewed GitHub issue/export that a
    /// maintainer merges by hand (see docs/LEARNING.md).
    ///
    /// Checksum = SHA-256 hex of the canonical JSON (see CanonicalJson) of
    /// {version, generatedUtc, recipes, templateDefaults} — recipes sorted by
    /// hash, object keys sorted, no whitespace. The checksum field itself and
    /// any unknown fields are excluded.
    /// Pure logic: network access is injected as a fetcher delegate.
    /// </summary>
    public sealed class KnowledgePack
    {
        // Integrity/size caps: a fetched or on-disk pack is untrusted input.
        // No archive handling exists anywhere in OMNIX (packs are single JSON
        // documents), so there is no zip-slip surface; these caps bound the
        // JSON surface instead. See docs/SECURITY.md.
        public const int MaxPackChars = 2 * 1024 * 1024;
        public const int MaxRecipes = 2000;
        public const int MaxTemplateDefaults = 500;
        public const int MaxDefaultKeyChars = 128;
        public const int MaxDefaultValueChars = 512;

        public string Version = "1.0.0";        // internal pack version, never shown raw

        /// <summary>Two-number display form (Ali's version rule): the
        /// internal pack version keeps its patch segment for no-downgrade
        /// comparison, but users only ever see e.g. "1.0".</summary>
        public string DisplayVersion
        {
            get
            {
                var parts = (Version ?? "").Split('.');
                return parts.Length >= 2 ? parts[0] + "." + parts[1] : Version;
            }
        }
        public string GeneratedUtc = "";        // ISO-8601 UTC stamp
        public List<BuildRecipe> Recipes = new List<BuildRecipe>();
        public Dictionary<string, string> TemplateDefaults =
            new Dictionary<string, string>(StringComparer.Ordinal);
        public string Checksum = "";            // SHA-256 hex, see ComputeChecksum

        public JObject ToJson(bool includeChecksum = true)
        {
            var defaults = new JObject();
            foreach (var pair in TemplateDefaults.OrderBy(p => p.Key, StringComparer.Ordinal))
                defaults[pair.Key] = pair.Value;
            var root = new JObject
            {
                ["version"] = Version,
                ["generatedUtc"] = GeneratedUtc,
                ["recipes"] = new JArray(Recipes
                    .OrderBy(r => r.Hash, StringComparer.Ordinal)
                    .Select(r => (JToken)r.ToJson()).ToArray()),
                ["templateDefaults"] = defaults
            };
            if (includeChecksum) root["checksum"] = Checksum;
            return root;
        }

        public string Serialize()
        {
            return ToJson().ToString(Formatting.Indented);
        }

        public string ComputeChecksum()
        {
            return CanonicalJson.Sha256Hex(CanonicalJson.Write(ToJson(includeChecksum: false)));
        }

        /// <summary>Recomputes and stamps the checksum (after building/merging a pack).</summary>
        public KnowledgePack StampChecksum()
        {
            Checksum = ComputeChecksum();
            return this;
        }

        public bool VerifyChecksum()
        {
            if (Checksum == null || Checksum.Length != 64) return false;
            string expected = ComputeChecksum();
            int diff = 0;
            for (int i = 0; i < 64; i++)
                diff |= char.ToLowerInvariant(Checksum[i]) ^ expected[i];
            return diff == 0;
        }

        public KnowledgePack Clone()
        {
            KnowledgePack copy;
            string error;
            // Round-trip through JSON so no list/dictionary is shared with the source.
            if (!TryParse(Serialize(), out copy, out error))
                throw new InvalidOperationException("pack clone failed: " + error);
            return copy;
        }

        /// <summary>Parses pack JSON; null on any schema error. Checksum is NOT verified here.</summary>
        public static KnowledgePack Parse(string json)
        {
            KnowledgePack pack;
            string error;
            return TryParse(json, out pack, out error) ? pack : null;
        }

        public static bool TryParse(string json, out KnowledgePack pack, out string error)
        {
            pack = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json)) { error = "knowledge pack is empty"; return false; }
            if (json.Length > MaxPackChars) { error = "knowledge pack exceeds size limit"; return false; }
            JObject root;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    reader.MaxDepth = 32;
                    root = JObject.Load(reader, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
                    });
                    // Trailing content after the pack object is not a pack.
                    if (reader.Read())
                        throw new JsonException("trailing content after knowledge pack");
                }
            }
            catch (Exception ex)
            {
                error = "knowledge pack is not valid JSON: " + Short(ex.Message);
                return false;
            }

            string version = Str(root, "version");
            if (version.Length == 0 || ParseVersion(version) == null)
            {
                error = "knowledge pack version missing or not semver-ish";
                return false;
            }
            var recipesToken = root["recipes"] as JArray;
            if (recipesToken == null) { error = "knowledge pack recipes must be an array"; return false; }
            if (recipesToken.Count > MaxRecipes) { error = "knowledge pack has too many recipes"; return false; }
            string checksum = Str(root, "checksum").Trim();
            if (checksum.Length > 0 && !IsHex64(checksum))
            { error = "knowledge pack checksum is not sha-256 hex"; return false; }

            var result = new KnowledgePack
            {
                Version = RecipeMemory.SanitizeVersion(version),
                GeneratedUtc = RecipeMemory.SanitizeTimestamp(Str(root, "generatedUtc")),
                Checksum = Str(root, "checksum").Trim().ToLowerInvariant()
            };
            var seenHashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in recipesToken)
            {
                var recipe = BuildRecipe.FromJson(token as JObject);
                if (recipe == null) { error = "knowledge pack recipe entry is not an object"; return false; }
                if (!seenHashes.Add(recipe.Hash))
                { error = "knowledge pack contains duplicate recipe hashes"; return false; }
                result.Recipes.Add(recipe);
            }
            var defaults = root["templateDefaults"] as JObject;
            if (root["templateDefaults"] != null && defaults == null)
            {
                error = "knowledge pack templateDefaults must be an object";
                return false;
            }
            if (defaults != null && defaults.Count > MaxTemplateDefaults)
            { error = "knowledge pack has too many template defaults"; return false; }
            if (defaults != null)
                foreach (var prop in defaults.Properties())
                {
                    if (prop.Name.Length == 0 || prop.Name.Length > MaxDefaultKeyChars ||
                        prop.Name.Any(c => !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                                            (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-')))
                    { error = "knowledge pack default key is invalid"; return false; }
                    // String values only: keeps canonical form identical across tools.
                    if (prop.Value.Type != JTokenType.String)
                    {
                        error = "knowledge pack default '" + prop.Name + "' must be a string";
                        return false;
                    }
                    if (((string)prop.Value).Length > MaxDefaultValueChars ||
                        ((string)prop.Value).Any(c => c < 0x20 || c == 0x7f ||
                            (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')))
                    { error = "knowledge pack default '" + prop.Name + "' is too long or contains control characters"; return false; }
                    result.TemplateDefaults[prop.Name] = (string)prop.Value;
                }
            pack = result;
            return true;
        }

        public bool IsNewerThan(string localVersion)
        {
            return CompareVersions(Version, localVersion) > 0;
        }

        /// <summary>Numeric dotted comparison ("1.10.0" &gt; "1.9.9"); suffixes after '-' ignored.</summary>
        public static int CompareVersions(string a, string b)
        {
            int[] va = ParseVersion(a) ?? new int[0];
            int[] vb = ParseVersion(b) ?? new int[0];
            for (int i = 0; i < Math.Max(va.Length, vb.Length); i++)
            {
                int x = i < va.Length ? va[i] : 0;
                int y = i < vb.Length ? vb[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        private static int[] ParseVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version) || version.Length > 32) return null;
            string core = version.Trim().Split('-')[0];
            var parts = core.Split('.');
            if (parts.Length == 0 || parts.Length > 4) return null;
            var numbers = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 0 || n > 9999)
                    return null;
                numbers[i] = n;
            }
            return numbers;
        }

        /// <summary>
        /// Union of two packs: recipes merged by hash with counts summed,
        /// template defaults unioned with the remote value winning per key ONLY
        /// when the remote pack is newer, version never downgrades. Inputs are
        /// not mutated. Note: merging the same remote pack twice would sum its
        /// counts twice — callers must merge each fetched pack at most once
        /// (TryUpdate already only merges when the remote is newer).
        /// </summary>
        public static KnowledgePack Merge(KnowledgePack local, KnowledgePack remote)
        {
            if (local == null) return remote == null ? BundledPack() : remote.Clone().StampChecksum();
            if (remote == null) return local.Clone().StampChecksum();

            bool remoteNewer = remote.IsNewerThan(local.Version);
            var merged = new KnowledgePack
            {
                Version = remoteNewer ? remote.Version : local.Version,
                GeneratedUtc = remoteNewer ? remote.GeneratedUtc : local.GeneratedUtc
            };

            var byHash = new Dictionary<string, BuildRecipe>(StringComparer.Ordinal);
            foreach (var recipe in local.Recipes) byHash[recipe.Hash] = recipe.Clone();
            foreach (var recipe in remote.Recipes)
            {
                BuildRecipe existing;
                if (!byHash.TryGetValue(recipe.Hash, out existing))
                {
                    byHash[recipe.Hash] = recipe.Clone();
                    continue;
                }
                existing.SuccessCount = Math.Min(1000000, existing.SuccessCount + recipe.SuccessCount);
                existing.FailureCount = Math.Min(1000000, existing.FailureCount + recipe.FailureCount);
                existing.Verified = existing.Verified || recipe.Verified;
                existing.Corrections = Math.Min(existing.Corrections, recipe.Corrections);
                existing.StageCount = Math.Max(existing.StageCount, recipe.StageCount);
                if (existing.Template.Length == 0) existing.Template = recipe.Template;
                if (existing.Kind == "custom" && recipe.Kind != "custom") existing.Kind = recipe.Kind;
                if (recipe.FirstSeenUtc.Length > 0 &&
                    (existing.FirstSeenUtc.Length == 0 ||
                     string.CompareOrdinal(recipe.FirstSeenUtc, existing.FirstSeenUtc) < 0))
                    existing.FirstSeenUtc = recipe.FirstSeenUtc;
                if (string.CompareOrdinal(recipe.LastSeenUtc, existing.LastSeenUtc) > 0)
                {
                    existing.LastSeenUtc = recipe.LastSeenUtc;
                    if (recipe.AppVersion.Length > 0) existing.AppVersion = recipe.AppVersion;
                }
            }
            // The merged pack must still satisfy the parser caps, or the
            // persisted update would be rejected on next launch. Keep the
            // most-proven, most-recent recipes when over the cap.
            merged.Recipes = byHash.Values
                .OrderByDescending(r => r.SuccessCount - r.FailureCount)
                .ThenByDescending(r => r.LastSeenUtc, StringComparer.Ordinal)
                .ThenBy(r => r.Hash, StringComparer.Ordinal)
                .Take(MaxRecipes)
                .OrderBy(r => r.Hash, StringComparer.Ordinal).ToList();

            foreach (var pair in local.TemplateDefaults) merged.TemplateDefaults[pair.Key] = pair.Value;
            foreach (var pair in remote.TemplateDefaults)
                if (remoteNewer || !merged.TemplateDefaults.ContainsKey(pair.Key))
                    merged.TemplateDefaults[pair.Key] = pair.Value;
            if (merged.TemplateDefaults.Count > MaxTemplateDefaults)
            {
                // Deterministic trim: sorted keys, remote-newer values were
                // already applied above for the keys that survive.
                var keep = new HashSet<string>(merged.TemplateDefaults.Keys
                    .OrderBy(k => k, StringComparer.Ordinal).Take(MaxTemplateDefaults),
                    StringComparer.Ordinal);
                foreach (string key in merged.TemplateDefaults.Keys.ToList())
                    if (!keep.Contains(key)) merged.TemplateDefaults.Remove(key);
            }

            return merged.StampChecksum();
        }

        /// <summary>
        /// Fetches a pack through the injected fetcher (url -> response text;
        /// the caller supplies the real HTTPS GET, tests supply a mock) and
        /// merges it into currentPack only when it parses, its checksum
        /// verifies, and it is newer. Any failure keeps currentPack untouched
        /// (bundled/offline fallback) and reports a short error. Returns true
        /// only when an update was applied; "already up to date" is false with
        /// error == null. URL must be https — packs are read-only public files,
        /// no credentials are sent.
        /// </summary>
        public static bool TryUpdate(string url, KnowledgePack currentPack,
            Func<string, string> fetcher, out KnowledgePack merged, out string error)
        {
            merged = currentPack;
            error = null;
            if (fetcher == null) { error = "no fetcher configured"; return false; }
            Uri packUri;
            EndpointClass packClass;
            EndpointError packError;
            if (!EndpointPolicy.TryValidateCustomEndpoint(url, out packUri, out packClass, out packError) ||
                !string.Equals(packUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "knowledge pack URL must be https";
                return false;
            }
            string json;
            try { json = fetcher(url.Trim()); }
            catch (Exception ex)
            {
                error = "offline or fetch failed: " + Short(ex.Message);
                return false;
            }
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "offline or fetch failed: empty response";
                return false;
            }
            if (json.Length > MaxPackChars)
            {
                error = "knowledge pack exceeds size limit; keeping current pack";
                return false;
            }
            KnowledgePack remote;
            if (!TryParse(json, out remote, out error)) return false;
            if (!remote.VerifyChecksum())
            {
                error = "knowledge pack checksum mismatch; keeping current pack";
                return false;
            }
            // No current pack still means "never downgrade below bundled".
            var baseline = currentPack ?? BundledPack();
            if (!remote.IsNewerThan(baseline.Version))
                return false; // already up to date; not an error
            merged = Merge(baseline, remote);
            return true;
        }

        /// <summary>
        /// Pack shipped inside the app: the four tested Afghan templates as seed
        /// recipes plus their defaults, so learning works fully offline and a
        /// failed fetch changes nothing. Mirrors knowledge/knowledge-pack.json.
        /// </summary>
        public static KnowledgePack BundledPack()
        {
            const string stamp = "2026-12-19T00:00:00Z";
            var pack = new KnowledgePack { Version = "1.0.0", GeneratedUtc = stamp };
            pack.TemplateDefaults["default.language"] = "fa";
            pack.TemplateDefaults["default.capacity"] = "200";
            foreach (string name in DatabaseTemplates.Names)
            {
                List<string> errors;
                var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
                if (spec == null) continue; // a broken template must not break the pack
                pack.Recipes.Add(RecipeMemory.FromSpec(spec, name, verified: true,
                    corrections: 0, stageCount: 0, appVersion: "0.1", utcStamp: stamp));
                pack.TemplateDefaults[name + ".language"] = spec.Language;
                pack.TemplateDefaults[name + ".capacity"] =
                    spec.Capacity.ToString(CultureInfo.InvariantCulture);
            }
            pack.Recipes = pack.Recipes.OrderBy(r => r.Hash, StringComparer.Ordinal).ToList();
            return pack.StampChecksum();
        }

        private static bool IsHex64(string value)
        {
            if (value.Length != 64) return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            return true;
        }

        private static string Str(JObject obj, string key)
        {
            var token = obj[key];
            return token == null || token.Type != JTokenType.String ? "" : (string)token;
        }

        private static string Short(string message)
        {
            message = (message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return message.Length > 160 ? message.Substring(0, 160) : message;
        }
    }
}
