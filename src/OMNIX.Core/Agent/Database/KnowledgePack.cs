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
                // Always exactly two numbers, even for a one-segment or
                // empty internal version a hand-built pack may carry.
                var parts = (Version ?? "").Trim()
                    .Split('+')[0].Split('-')[0].Split('.');
                return DisplayPart(parts, 0) + "." + DisplayPart(parts, 1);
            }
        }
        private static string DisplayPart(string[] parts, int index)
        {
            int value;
            return index < parts.Length &&
                   int.TryParse(parts[index], NumberStyles.None,
                       CultureInfo.InvariantCulture, out value) && value >= 0
                ? value.ToString(CultureInfo.InvariantCulture) : "0";
        }

        public string GeneratedUtc = "";        // ISO-8601 UTC stamp
        public List<BuildRecipe> Recipes = new List<BuildRecipe>();
        public Dictionary<string, string> TemplateDefaults =
            new Dictionary<string, string>(StringComparer.Ordinal);
        public string Checksum = "";            // SHA-256 hex, see ComputeChecksum

        public JObject ToJson(bool includeChecksum = true)
        {
            // Serialize the sanitized form (recipes cloned, defaults
            // whitelist-filtered, version/timestamp sanitized): the public
            // fields are mutable, and a pack persisted from mutated fields
            // must still parse and verify on the next launch instead of
            // silently reverting to the bundled pack.
            var defaults = new JObject();
            foreach (var pair in CleanDefaults(TemplateDefaults)
                         .OrderBy(p => p.Key, StringComparer.Ordinal))
                defaults[pair.Key] = pair.Value;
            string version = RecipeMemory.SanitizeVersion(Version);
            var root = new JObject
            {
                ["version"] = ParseVersion(version) != null ? version : "0.0.0",
                ["generatedUtc"] = RecipeMemory.SanitizeTimestamp(GeneratedUtc),
                ["recipes"] = new JArray(DedupedRecipes()
                    .Select(r => (JToken)r.ToJson()).ToArray()),
                ["templateDefaults"] = defaults
            };
            if (includeChecksum) root["checksum"] = Checksum;
            return root;
        }

        // Hand-built packs may carry duplicate hashes; serializing them
        // verbatim produced a pack the parser itself rejects (so Clone
        // threw). Merge duplicates cumulatively, sorted by hash.
        private List<BuildRecipe> DedupedRecipes()
        {
            var byHash = new Dictionary<string, BuildRecipe>(StringComparer.Ordinal);
            foreach (var raw in Recipes ?? new List<BuildRecipe>())
            {
                if (raw == null) continue;
                var clean = raw.Clone();
                BuildRecipe existing;
                if (byHash.TryGetValue(clean.Hash, out existing))
                    RecipeMemory.MergeCumulative(existing, clean);
                else
                    byHash[clean.Hash] = clean;
            }
            return byHash.Values
                .OrderBy(r => r.Hash, StringComparer.Ordinal).ToList();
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
            if (TryParse(Serialize(), out copy, out error)) return copy;
            // A hand-built pack may carry no generatedUtc yet; stamp the
            // copy (never the source) instead of failing the clone.
            var root = ToJson(includeChecksum: false);
            if (RecipeMemory.SanitizeTimestamp((string)root["generatedUtc"]).Length == 0)
            {
                root["generatedUtc"] = RecipeMemory.UtcNowStamp();
                if (TryParse(root.ToString(), out copy, out error))
                    return copy.StampChecksum();
            }
            throw new InvalidOperationException("pack clone failed: " + error);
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
            json = Util.TextFileDecoder.StripBom(json);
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
            // Schema (docs/LEARNING.md) always carries generatedUtc; a pack
            // without a valid stamp is not a maintainer-published pack.
            if (RecipeMemory.SanitizeTimestamp(Str(root, "generatedUtc")).Length == 0)
            { error = "knowledge pack generatedUtc missing or invalid"; return false; }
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
                // Zero-entity / duplicate-key shapes are junk identity,
                // not knowledge; over-cap shapes would silently truncate
                // in FromJson and change identity under the checksum.
                var rawEntities = ((JObject)token)["entities"] as JArray;
                if (rawEntities == null || rawEntities.Count > 32 ||
                    rawEntities.Any(e => !((e as JObject) != null &&
                        ((JObject)e)["fields"] is JArray &&
                        ((JArray)((JObject)e)["fields"]).Count <= 64)) ||
                    !RecipeMemory.HasValidShape(recipe))
                { error = "knowledge pack recipe shape is invalid"; return false; }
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
                        // Lowercase only: the advisor looks defaults up by
                        // lowercase template key, so an uppercase key would
                        // be dead weight that still passes the checksum.
                        prop.Name.Any(c => !((c >= 'a' && c <= 'z') ||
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

        /// <summary>
        /// Numeric dotted comparison ("1.10.0" &gt; "1.9.9"). A prerelease
        /// suffix sorts below the same core version ("1.2.0-beta" &lt;
        /// "1.2.0"), so a release pack can replace its own prerelease.
        /// Suffix identifiers compare semver-style: numeric runs
        /// numerically ("beta2" &lt; "beta10"; ordinal comparison
        /// offered beta2 as an update over beta10), numeric below
        /// alphanumeric, the rest ordinally.
        /// </summary>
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
            string suffixA = VersionSuffix(a);
            string suffixB = VersionSuffix(b);
            if (suffixA.Length == 0 && suffixB.Length == 0) return 0;
            if (suffixA.Length == 0) return 1;
            if (suffixB.Length == 0) return -1;
            return CompareSuffix(suffixA, suffixB);
        }

        private static int CompareSuffix(string a, string b)
        {
            string[] ia = a.Split('.');
            string[] ib = b.Split('.');
            for (int i = 0; i < Math.Max(ia.Length, ib.Length); i++)
            {
                if (i >= ia.Length) return -1;
                if (i >= ib.Length) return 1;
                int c = CompareSuffixIdentifier(ia[i], ib[i]);
                if (c != 0) return c;
            }
            return 0;
        }

        // One dot-separated prerelease identifier, which may
        // itself mix letters and digits ("beta10"): compare
        // alternating non-digit/digit runs, digit runs by
        // value (length after leading zeros, then ordinal, so
        // no overflow), a digit run below a letter run.
        private static int CompareSuffixIdentifier(string a, string b)
        {
            int x = 0, y = 0;
            while (x < a.Length && y < b.Length)
            {
                bool digitA = a[x] >= '0' && a[x] <= '9';
                bool digitB = b[y] >= '0' && b[y] <= '9';
                if (digitA && digitB)
                {
                    int startA = x, startB = y;
                    while (x < a.Length && a[x] >= '0' && a[x] <= '9') x++;
                    while (y < b.Length && b[y] >= '0' && b[y] <= '9') y++;
                    string numA = a.Substring(startA, x - startA)
                        .TrimStart('0');
                    string numB = b.Substring(startB, y - startB)
                        .TrimStart('0');
                    if (numA.Length != numB.Length)
                        return numA.Length < numB.Length ? -1 : 1;
                    int c = string.CompareOrdinal(numA, numB);
                    if (c != 0) return c < 0 ? -1 : 1;
                }
                else if (digitA != digitB)
                    return digitA ? -1 : 1;
                else
                {
                    if (a[x] != b[y]) return a[x] < b[y] ? -1 : 1;
                    x++; y++;
                }
            }
            if (x < a.Length) return 1;
            if (y < b.Length) return -1;
            return 0;
        }

        private static string VersionSuffix(string version)
        {
            // Prerelease suffix only; "+build" metadata never orders.
            string text = (version ?? "").Trim().Split('+')[0];
            int dash = text.IndexOf('-');
            if (dash < 0) return "";
            string suffix = text.Substring(dash + 1);
            // "1.2.0-" / "1.2.0-+build": a present but empty
            // suffix is still a prerelease, never the release.
            // Case carries no ordering ("BETA2" is beta2):
            // ordinal comparison split them.
            return suffix.Length == 0 ? "0"
                : suffix.ToLowerInvariant();
        }

        private static int[] ParseVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version) || version.Length > 48) return null;
            string core = version.Trim().Split('+')[0].Split('-')[0];
            var parts = core.Split('.');
            // More than four parts is still a version: the
            // old cap read "1.2.3.4.5" as version 0, older
            // than "1.2.3.4", so its update never offered.
            if (parts.Length == 0 || parts.Length > 8) return null;
            var numbers = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 0 || n > 999999)
                    return null;
                numbers[i] = n;
            }
            return numbers;
        }

        /// <summary>
        /// Union of two packs: recipes merged by hash with counts taking the
        /// max (pack counts are cumulative snapshots, so summing would
        /// double-count on every version bump and merging the same pack
        /// twice must be idempotent), template defaults unioned with the
        /// remote value winning per key ONLY when the remote pack is newer,
        /// version never downgrades. Inputs are not mutated.
        /// </summary>
        public static KnowledgePack Merge(KnowledgePack local, KnowledgePack remote)
        {
            // Null means "no pack yet", never "downgrade below bundled":
            // merging only an old remote still keeps the bundled seeds.
            if (local == null && remote == null) return BundledPack();
            if (local == null) local = BundledPack();
            if (remote == null) return local.Clone().StampChecksum();

            bool remoteNewer = remote.IsNewerThan(local.Version);
            string mergedVersion = RecipeMemory.SanitizeVersion(
                remoteNewer ? remote.Version : local.Version);
            var merged = new KnowledgePack
            {
                Version = ParseVersion(mergedVersion) != null ? mergedVersion : "0.0.0",
                GeneratedUtc = RecipeMemory.SanitizeTimestamp(
                    remoteNewer ? remote.GeneratedUtc : local.GeneratedUtc)
            };

            var byHash = new Dictionary<string, BuildRecipe>(StringComparer.Ordinal);
            foreach (var rawRecipe in (local.Recipes ?? new List<BuildRecipe>())
                         .Concat(remote.Recipes ?? new List<BuildRecipe>()))
            {
                if (rawRecipe == null) continue;
                var recipe = rawRecipe.Clone();
                BuildRecipe existing;
                if (byHash.TryGetValue(recipe.Hash, out existing))
                    RecipeMemory.MergeCumulative(existing, recipe);
                else
                    byHash[recipe.Hash] = recipe;
            }
            // The merged pack must still satisfy the parser caps, or the
            // persisted update would be rejected on next launch. Keep the
            // most-proven, most-recent recipes when over the cap.
            // Keep proven shapes and repeated-failure warnings first (both
            // are information), then the most evidence, then most recent.
            merged.Recipes = byHash.Values
                .OrderByDescending(r => (r.SuccessCount > r.FailureCount ? 2 : 0) +
                                        (r.SuccessCount == 0 && r.FailureCount >= 2 ? 1 : 0))
                .ThenByDescending(r => Math.Abs(r.SuccessCount - r.FailureCount))
                .ThenByDescending(r => r.LastSeenUtc, StringComparer.Ordinal)
                .ThenBy(r => r.Hash, StringComparer.Ordinal)
                .Take(MaxRecipes)
                .OrderBy(r => r.Hash, StringComparer.Ordinal).ToList();

            var remoteDefaults = CleanDefaults(remote.TemplateDefaults);
            foreach (var pair in CleanDefaults(local.TemplateDefaults))
                merged.TemplateDefaults[pair.Key] = pair.Value;
            foreach (var pair in remoteDefaults)
                if (remoteNewer || !merged.TemplateDefaults.ContainsKey(pair.Key))
                    merged.TemplateDefaults[pair.Key] = pair.Value;
            if (merged.TemplateDefaults.Count > MaxTemplateDefaults)
            {
                // Deterministic trim that keeps the defaults the advisor
                // can actually consume (default.* and *.capacity/language)
                // and, within a class, remote-newer keys, instead of
                // letting alphabetically-early junk evict default.language.
                var keep = new HashSet<string>(merged.TemplateDefaults.Keys
                    .OrderBy(k => DefaultRank(k))
                    .ThenByDescending(k => remoteNewer && remoteDefaults.ContainsKey(k))
                    .ThenBy(k => k, StringComparer.Ordinal)
                    .Take(MaxTemplateDefaults),
                    StringComparer.Ordinal);
                foreach (string key in merged.TemplateDefaults.Keys.ToList())
                    if (!keep.Contains(key)) merged.TemplateDefaults.Remove(key);
            }
            if (RecipeMemory.SanitizeTimestamp(merged.GeneratedUtc).Length == 0)
                merged.GeneratedUtc = RecipeMemory.UtcNowStamp();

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
            // Public HTTPS only: a pack URL pointing at loopback/LAN
            // (https://127.0.0.1/…, https://192.168.…/…) would turn the
            // update check into an SSRF-shaped fetch of a local service
            // and let a local impostor serve a "newer" pack. The real
            // caller uses the fixed public GitHub raw URL.
            if (!EndpointPolicy.TryValidateCustomEndpoint(url, out packUri, out packClass, out packError) ||
                !string.Equals(packUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                packClass != EndpointClass.Public)
            {
                error = "knowledge pack URL must be public https";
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
            // A future-dated pack is not a maintainer publish; accepting
            // it would also poison the no-downgrade comparison.
            DateTime generated;
            if (DateTime.TryParseExact(remote.GeneratedUtc,
                    "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out generated) &&
                generated > DateTime.UtcNow.AddDays(1))
            {
                error = "knowledge pack generatedUtc is in the future; keeping current pack";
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
        /// Pack shipped inside the app: the thirteen tested Afghan templates as seed
        /// recipes, one catalogue recipe per template category (from the
        /// 1,459-type catalogue), plus their defaults, so learning works fully offline and a
        /// failed fetch changes nothing. Mirrors knowledge/knowledge-pack.json.
        /// </summary>
        public static KnowledgePack BundledPack()
        {
            const string stamp = "2026-12-21T00:00:00Z";
            const string catalogueStamp = "2026-12-31T00:00:00Z";
            var pack = new KnowledgePack { Version = "1.3.0", GeneratedUtc = stamp };
            pack.TemplateDefaults["default.language"] = "fa";
            pack.TemplateDefaults["default.capacity"] = "200";
            foreach (string name in DatabaseTemplates.Names)
            {
                List<string> errors;
                var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
                if (spec == null) continue; // a broken template must not break the pack
                pack.Recipes.Add(RecipeMemory.FromSpec(spec, name, verified: true,
                    corrections: 0, stageCount: 0, appVersion: "0.4", utcStamp: stamp));
                pack.TemplateDefaults[name + ".language"] = spec.Language;
                pack.TemplateDefaults[name + ".capacity"] =
                    spec.Capacity.ToString(CultureInfo.InvariantCulture);
            }
            pack.GeneratedUtc = catalogueStamp;
            pack.Recipes.AddRange(CatalogueRecipes.Seeds());
            pack.Recipes = pack.Recipes.OrderBy(r => r.Hash, StringComparer.Ordinal).ToList();
            return pack.StampChecksum();
        }

        private static int DefaultRank(string key)
        {
            if (key == "default.capacity" || key == "default.language") return 0;
            if (key.EndsWith(".capacity", StringComparison.Ordinal) ||
                key.EndsWith(".language", StringComparison.Ordinal)) return 1;
            return 2;
        }

        /// <summary>Whitelist-filtered defaults (same rules as TryParse).</summary>
        private static Dictionary<string, string> CleanDefaults(
            Dictionary<string, string> defaults)
        {
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            if (defaults == null) return clean;
            foreach (var pair in defaults)
            {
                string key = pair.Key ?? "";
                string value = pair.Value ?? "";
                if (key.Length == 0 || key.Length > MaxDefaultKeyChars ||
                    key.Any(c => !((c >= 'a' && c <= 'z') ||
                                   (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-')))
                    continue;
                if (value.Length > MaxDefaultValueChars ||
                    value.Any(c => c < 0x20 || c == 0x7f ||
                        (c >= '\u202A' && c <= '\u202E') ||
                        (c >= '\u2066' && c <= '\u2069')))
                    continue;
                clean[key] = value;
            }
            return clean;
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
            if (message.Length <= 160) return message;
            int cut = char.IsHighSurrogate(message[159]) ? 159 : 160;
            return message.Substring(0, cut);
        }
    }
}
