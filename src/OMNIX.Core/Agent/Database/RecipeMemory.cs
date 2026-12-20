using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>
    /// Canonical JSON + SHA-256 helpers shared by recipe hashing and the
    /// knowledge-pack checksum. Canonical form (must match any external tool
    /// that produces a pack, e.g. the Python snippet in docs/LEARNING.md):
    /// object keys sorted ordinal, no whitespace, arrays in order, strings
    /// escaped only for quote/backslash/control characters (other characters,
    /// including Persian, emitted raw as UTF-8), booleans/null lowercase,
    /// integers in invariant decimal. Pack/recipe schemas contain integers
    /// only; non-integer numbers are rejected by the pack parser.
    /// </summary>
    internal static class CanonicalJson
    {
        public static string Write(JToken token)
        {
            var sb = new StringBuilder();
            Write(token, sb);
            return sb.ToString();
        }

        private static void Write(JToken token, StringBuilder sb)
        {
            if (token == null || token.Type == JTokenType.Null) { sb.Append("null"); return; }
            var obj = token as JObject;
            if (obj != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (var prop in obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(prop.Name, sb);
                    sb.Append(':');
                    Write(prop.Value, sb);
                }
                sb.Append('}');
                return;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                sb.Append('[');
                for (int i = 0; i < arr.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Write(arr[i], sb);
                }
                sb.Append(']');
                return;
            }
            var value = token as JValue;
            if (value != null)
            {
                switch (value.Type)
                {
                    case JTokenType.Boolean:
                        sb.Append((bool)value.Value ? "true" : "false");
                        return;
                    case JTokenType.Integer:
                        sb.Append(Convert.ToInt64(value.Value, CultureInfo.InvariantCulture)
                            .ToString(CultureInfo.InvariantCulture));
                        return;
                    case JTokenType.String:
                        WriteString((string)value.Value ?? "", sb);
                        return;
                    default:
                        throw new InvalidOperationException(
                            "canonical JSON supports only object/array/string/integer/boolean/null, got " + value.Type);
                }
            }
            throw new InvalidOperationException("canonical JSON: unsupported token " + token.Type);
        }

        private static void WriteString(string s, StringBuilder sb)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static string Sha256Hex(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }

    public sealed class RecipeFieldShape
    {
        public string Key = "";
        public string Type = "text";
    }

    public sealed class RecipeEntityShape
    {
        public string Key = "";
        public List<RecipeFieldShape> Fields = new List<RecipeFieldShape>();
    }

    /// <summary>
    /// Anonymized structural recipe of one database build: what shape was built
    /// and whether it verified — never what was in it. By construction this type
    /// can only hold sanitized ASCII keys/types, counts, flags and timestamps:
    /// no sheet names, titles, labels, choice values, sample rows, cell values,
    /// person or organization names ever enter it (see FromSpec sanitizers).
    /// </summary>
    public sealed class BuildRecipe
    {
        public string Hash = "";            // structural hash, see RecipeMemory.StructuralHash
        public string Kind = "custom";      // spec kind, sanitized (e.g. "school", "custom")
        public string Template = "";        // template name, or "" for a custom spec
        public string Language = "fa";      // "fa" | "en"
        public List<RecipeEntityShape> Entities = new List<RecipeEntityShape>();
        public int StageCount;              // compiled stage count, 0 = not recorded
        public bool Verified;               // outcome of the most recent recording
        public int Corrections;             // model repair rounds needed, most recent recording
        public int SuccessCount;            // recordings that verified
        public int FailureCount;            // recordings that did not verify
        public string AppVersion = "";      // sanitized, e.g. "0.1"
        public string FirstSeenUtc = "";    // ISO-8601 UTC, "yyyy-MM-ddTHH:mm:ssZ"
        public string LastSeenUtc = "";

        public JObject ToJson()
        {
            var entities = new JArray();
            foreach (var entity in Entities)
            {
                var fields = new JArray();
                foreach (var field in entity.Fields)
                    fields.Add(new JObject { ["key"] = field.Key, ["type"] = field.Type });
                entities.Add(new JObject { ["key"] = entity.Key, ["fields"] = fields });
            }
            return new JObject
            {
                ["hash"] = Hash,
                ["kind"] = Kind,
                ["template"] = Template,
                ["language"] = Language,
                ["entities"] = entities,
                ["stageCount"] = StageCount,
                ["verified"] = Verified,
                ["corrections"] = Corrections,
                ["successCount"] = SuccessCount,
                ["failureCount"] = FailureCount,
                ["appVersion"] = AppVersion,
                ["firstSeenUtc"] = FirstSeenUtc,
                ["lastSeenUtc"] = LastSeenUtc
            };
        }

        /// <summary>Tolerant reader: unknown fields ignored, values re-sanitized.</summary>
        public static BuildRecipe FromJson(JObject obj)
        {
            if (obj == null) return null;
            var recipe = new BuildRecipe
            {
                Hash = RecipeMemory.SanitizeHash(Str(obj, "hash")),
                Kind = RecipeMemory.SanitizeKind(Str(obj, "kind")),
                Template = RecipeMemory.SanitizeKind(Str(obj, "template"), allowEmpty: true),
                Language = Str(obj, "language") == "en" ? "en" : "fa",
                StageCount = Math.Max(0, Int(obj, "stageCount")),
                Verified = Bool(obj, "verified"),
                Corrections = Math.Max(0, Int(obj, "corrections")),
                SuccessCount = Math.Max(0, Int(obj, "successCount")),
                FailureCount = Math.Max(0, Int(obj, "failureCount")),
                AppVersion = RecipeMemory.SanitizeVersion(Str(obj, "appVersion")),
                FirstSeenUtc = RecipeMemory.SanitizeTimestamp(Str(obj, "firstSeenUtc")),
                LastSeenUtc = RecipeMemory.SanitizeTimestamp(Str(obj, "lastSeenUtc"))
            };
            var entities = obj["entities"] as JArray;
            if (entities != null)
                foreach (var token in entities.Take(32))
                {
                    var e = token as JObject;
                    if (e == null) continue;
                    var shape = new RecipeEntityShape { Key = RecipeMemory.SanitizeKey(Str(e, "key"), "entity") };
                    var fields = e["fields"] as JArray;
                    if (fields != null)
                        foreach (var ft in fields.Take(64))
                        {
                            var f = ft as JObject;
                            if (f == null) continue;
                            shape.Fields.Add(new RecipeFieldShape
                            {
                                Key = RecipeMemory.SanitizeKey(Str(f, "key"), "field"),
                                Type = RecipeMemory.SanitizeType(Str(f, "type"))
                            });
                        }
                    recipe.Entities.Add(shape);
                }
            // The hash is derived, never trusted: a stored/fetched recipe
            // claiming another shape's hash would merge/dedupe against the
            // wrong recipe. Recomputing also makes a pack whose checksum
            // was computed over a forged hash fail verification.
            recipe.Hash = RecipeMemory.StructuralHash(recipe.Entities, recipe.Language);
            return recipe;
        }

        public BuildRecipe Clone()
        {
            return FromJson(ToJson());
        }

        private static string Str(JObject obj, string key)
        {
            var token = obj[key];
            return token == null || token.Type != JTokenType.String ? "" : (string)token;
        }

        private static int Int(JObject obj, string key)
        {
            var token = obj[key];
            if (token == null || token.Type != JTokenType.Integer) return 0;
            // Clamp instead of casting: a hostile pack with counts beyond
            // Int32 must not throw out of the parser (malformed-pack fuzz).
            long value;
            try { value = (long)token; }
            catch { return 0; }
            if (value < 0) return 0;
            return value > 1000000 ? 1000000 : (int)value;
        }

        private static bool Bool(JObject obj, string key)
        {
            var token = obj[key];
            return token != null && token.Type == JTokenType.Boolean && (bool)token;
        }
    }

    /// <summary>
    /// Local learning memory: records anonymized build recipes on this machine
    /// only. Nothing here uploads anything; sharing is an explicit, user-reviewed
    /// action (ExportAnonymized / GitHubIssueUrl) taken by the caller/UI.
    /// Pure logic: no Office/WPF/Settings dependency.
    /// </summary>
    public static class RecipeMemory
    {
        private static readonly string[] KnownTypes =
            { "id", "text", "number", "money", "date", "jalali-date", "phone", "choice", "lookup", "formula" };
        private static readonly Regex RepoRegex =
            new Regex(@"^[A-Za-z0-9]([A-Za-z0-9\-]*[A-Za-z0-9])?/[A-Za-z0-9_\-][A-Za-z0-9_.\-]*$",
                RegexOptions.Compiled);

        public static string UtcNowStamp()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Builds the anonymized recipe for a spec + outcome. Only entity/field
        /// keys and field types are copied from the spec, each passed through a
        /// whitelist sanitizer, so titles/labels/rows/values cannot leak even if
        /// the spec was never validated.
        /// </summary>
        public static BuildRecipe FromSpec(DatabaseSpec spec, string templateName, bool verified,
            int corrections, int stageCount = 0, string appVersion = "", string utcStamp = null)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            string stamp = SanitizeTimestamp(utcStamp);
            if (stamp.Length == 0) stamp = UtcNowStamp();
            var recipe = new BuildRecipe
            {
                Kind = SanitizeKind(spec.Kind),
                Template = SanitizeKind(templateName, allowEmpty: true),
                Language = spec.Language == "en" ? "en" : "fa",
                StageCount = Math.Min(1000000, Math.Max(0, stageCount)),
                Verified = verified,
                Corrections = Math.Min(1000000, Math.Max(0, corrections)),
                SuccessCount = verified ? 1 : 0,
                FailureCount = verified ? 0 : 1,
                AppVersion = SanitizeVersion(appVersion),
                FirstSeenUtc = stamp,
                LastSeenUtc = stamp
            };
            // Tolerate an unvalidated spec (null collections/entries) and
            // cap the shape like FromJson does, so one build cannot write
            // an unbounded recipe into local memory/export.
            foreach (var entity in (spec.Entities ?? new List<DbEntity>()).Take(32))
            {
                if (entity == null) continue;
                var shape = new RecipeEntityShape { Key = SanitizeKey(entity.Key, "entity") };
                foreach (var field in (entity.Fields ?? new List<DbField>()).Take(64))
                {
                    if (field == null) continue;
                    shape.Fields.Add(new RecipeFieldShape
                    {
                        Key = SanitizeKey(field.Key, "field"),
                        Type = SanitizeType(field.Type)
                    });
                }
                recipe.Entities.Add(shape);
            }
            recipe.Hash = StructuralHash(recipe.Entities, recipe.Language);
            return recipe;
        }

        /// <summary>Stable hash of shape only: entity keys, field keys+types, language.</summary>
        public static string StructuralHash(DatabaseSpec spec)
        {
            if (spec == null) throw new ArgumentNullException("spec");
            return FromSpec(spec, null, false, 0).Hash;
        }

        internal static string StructuralHash(List<RecipeEntityShape> entities, string language)
        {
            var arr = new JArray();
            foreach (var entity in entities)
            {
                var fields = new JArray();
                foreach (var field in entity.Fields)
                    fields.Add(new JObject { ["key"] = field.Key, ["type"] = field.Type });
                arr.Add(new JObject { ["key"] = entity.Key, ["fields"] = fields });
            }
            var shape = new JObject
            {
                ["entities"] = arr,
                ["language"] = language == "en" ? "en" : "fa"
            };
            return CanonicalJson.Sha256Hex(CanonicalJson.Write(shape));
        }

        /// <summary>Shareable JSON for one recipe (opt-in export / issue body).</summary>
        public static string ExportAnonymized(BuildRecipe recipe)
        {
            if (recipe == null) throw new ArgumentNullException("recipe");
            // Re-sanitize through Clone: the public fields are mutable, so
            // a hand-built recipe must not export unsanitized strings.
            var root = new JObject
            {
                ["schema"] = "omnix-recipes/1",
                ["exportedUtc"] = UtcNowStamp(),
                ["recipes"] = new JArray { recipe.Clone().ToJson() }
            };
            return root.ToString(Formatting.Indented);
        }

        /// <summary>
        /// Prefilled GitHub "new issue" URL for OPT-IN, user-reviewed sharing.
        /// The app only opens this link when the user asks; the user sees the
        /// exact text on GitHub and must press Submit themselves. Nothing is
        /// uploaded silently and no credentials are used by the app.
        /// repo is "owner/name". URL is capped; oversized recipes fall back to
        /// "attach the exported file" instructions instead of truncated JSON.
        /// </summary>
        public static string GitHubIssueUrl(string repo, BuildRecipe recipe)
        {
            if (repo == null || !RepoRegex.IsMatch(repo.Trim()))
                throw new ArgumentException("repo must look like \"owner/name\"", "repo");
            if (recipe == null) throw new ArgumentNullException("recipe");
            recipe = recipe.Clone(); // sanitized fields only in title/body
            string title = "[recipe] " + (recipe.Template.Length > 0 ? recipe.Template : recipe.Kind) +
                           " " + recipe.Language + " " + recipe.Entities.Count + " entities " +
                           (recipe.Verified ? "verified" : "unverified");
            string body =
                "Anonymized OMNIX build recipe (structure only: entity/field keys and types, " +
                "counts, outcome). No names, labels, sheet titles or cell values.\n\n" +
                "```json\n" + ExportAnonymized(recipe) + "\n```\n";
            string url = IssueUrl(repo.Trim(), title, body);
            if (url.Length > 7000)
            {
                body = "Anonymized OMNIX build recipe, hash " + recipe.Hash + " (" +
                       recipe.Entities.Count + " entities). The recipe JSON was too large for a " +
                       "prefilled issue; please attach the file exported from OMNIX instead.\n";
                url = IssueUrl(repo.Trim(), title, body);
            }
            return url;
        }

        private static string IssueUrl(string repo, string title, string body)
        {
            return "https://github.com/" + repo + "/issues/new?title=" +
                   Uri.EscapeDataString(title) + "&body=" + Uri.EscapeDataString(body);
        }

        // --- Whitelist sanitizers: the anonymization guarantee. Anything that
        // is not plain ASCII key/type/version material cannot survive these. ---

        internal static string SanitizeKey(string value, string fallback)
        {
            var sb = new StringBuilder();
            foreach (char c in (value ?? "").ToLowerInvariant())
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_') sb.Append(c);
            string key = sb.ToString().Trim('_');
            if (key.Length == 0 || (key[0] >= '0' && key[0] <= '9')) return fallback;
            return key.Length > 40 ? key.Substring(0, 40) : key;
        }

        internal static string SanitizeKind(string value, bool allowEmpty = false)
        {
            var sb = new StringBuilder();
            foreach (char c in (value ?? "").Trim().ToLowerInvariant())
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-') sb.Append(c);
            string kind = sb.ToString();
            if (kind.Length == 0) return allowEmpty ? "" : "custom";
            return kind.Length > 40 ? kind.Substring(0, 40) : kind;
        }

        internal static string SanitizeType(string value)
        {
            string type = (value ?? "").Trim().ToLowerInvariant();
            return KnownTypes.Contains(type) ? type : "text";
        }

        internal static string SanitizeVersion(string value)
        {
            var sb = new StringBuilder();
            foreach (char c in (value ?? "").Trim())
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '+') sb.Append(c);
            string version = sb.ToString();
            return version.Length > 32 ? version.Substring(0, 32) : version;
        }

        internal static string SanitizeHash(string value)
        {
            var sb = new StringBuilder();
            foreach (char c in (value ?? "").Trim().ToLowerInvariant())
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) sb.Append(c);
            string hash = sb.ToString();
            return hash.Length == 64 ? hash : "";
        }

        internal static string SanitizeTimestamp(string value)
        {
            DateTime parsed;
            if (!string.IsNullOrWhiteSpace(value) &&
                DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return value.Trim();
            return "";
        }
    }

    /// <summary>
    /// JSON-file recipe store at a caller-supplied path. DefaultPath lives under
    /// %AppData%\OMNIX\memory\ — outside the program folder, so it survives app
    /// updates and uninstalling/reinstalling the program files (it is removed
    /// only if the user deletes it or wipes their Windows profile). Bounded to
    /// MaxRecipes, deduplicated by structural hash with success/failure counts.
    /// Load/save failures never throw into the host app; see LastError.
    /// </summary>
    public sealed class RecipeStore
    {
        public const int MaxRecipes = 500;
        // 500 anonymized recipes serialize well under this; a bigger file is
        // corrupt/hostile and must not be read whole into an Office process.
        public const long MaxRecipeFileBytes = 4L * 1024L * 1024L;

        private readonly List<BuildRecipe> _recipes = new List<BuildRecipe>();

        public string Path { get; private set; }
        public string LastError { get; private set; }
        public IReadOnlyList<BuildRecipe> Recipes { get { return _recipes; } }

        public RecipeStore(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required", "path");
            Path = path;
        }

        public static string DefaultPath
        {
            get
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "OMNIX", "memory", "recipes.json");
            }
        }

        public static RecipeStore OpenDefault()
        {
            var store = new RecipeStore(DefaultPath);
            store.Load();
            return store;
        }

        /// <summary>Missing/corrupt file = empty memory, not an error worth crashing over.</summary>
        public bool Load()
        {
            _recipes.Clear();
            LastError = null;
            try
            {
                if (!File.Exists(Path)) return true;
                if (new FileInfo(Path).Length > MaxRecipeFileBytes)
                    throw new InvalidDataException(
                        "recipes file exceeds the " + (MaxRecipeFileBytes / (1024 * 1024)) + " MB safety limit");
                JObject root;
                using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(Path))))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    reader.MaxDepth = 32;
                    root = JObject.Load(reader);
                }
                var recipes = root["recipes"] as JArray;
                if (recipes != null)
                    // Bound the walk before materializing: Trim alone would
                    // still parse every entry of a hostile 100k-recipe file.
                    // Duplicate hashes (hand-edited file) merge into one
                    // entry instead of shadowing each other on Record.
                    foreach (var token in recipes.Take(MaxRecipes * 2))
                    {
                        var recipe = BuildRecipe.FromJson(token as JObject);
                        if (recipe == null) continue;
                        var existing = _recipes.FirstOrDefault(r => r.Hash == recipe.Hash);
                        if (existing == null) { _recipes.Add(recipe); continue; }
                        existing.SuccessCount = Math.Min(1000000,
                            existing.SuccessCount + recipe.SuccessCount);
                        existing.FailureCount = Math.Min(1000000,
                            existing.FailureCount + recipe.FailureCount);
                        existing.Verified = existing.Verified || recipe.Verified;
                        if (string.CompareOrdinal(recipe.LastSeenUtc, existing.LastSeenUtc) > 0)
                            existing.LastSeenUtc = recipe.LastSeenUtc;
                    }
                Trim(null);
                return true;
            }
            catch (Exception ex)
            {
                _recipes.Clear();
                LastError = "recipe memory unreadable, starting empty: " + ex.Message;
                return false;
            }
        }

        public bool Save()
        {
            LastError = null;
            try
            {
                string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
                Directory.CreateDirectory(dir);
                var root = new JObject
                {
                    ["schema"] = "omnix-recipes/1",
                    ["recipes"] = new JArray(_recipes.Select(r => (JToken)r.ToJson()).ToArray())
                };
                // Unique temp + atomic replace: a fixed ".tmp" name races
                // the other Office processes sharing this file, and
                // File.Copy(overwrite) can leave a torn file on crash.
                string tmp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tmp, root.ToString(Formatting.Indented),
                        new UTF8Encoding(false));
                    if (File.Exists(Path)) File.Replace(tmp, Path, null);
                    else File.Move(tmp, Path);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                return true;
            }
            catch (Exception ex)
            {
                LastError = "recipe memory could not be saved: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Records one build outcome locally and persists it. Same shape again =
        /// same recipe with incremented counts, not a duplicate entry.
        /// </summary>
        public BuildRecipe Record(DatabaseSpec spec, string templateName, bool verified,
            int corrections, int stageCount = 0, string appVersion = "", string utcStamp = null)
        {
            var fresh = RecipeMemory.FromSpec(spec, templateName, verified, corrections,
                stageCount, appVersion, utcStamp);
            var existing = _recipes.FirstOrDefault(r => r.Hash == fresh.Hash);
            BuildRecipe result;
            if (existing == null)
            {
                _recipes.Add(fresh);
                result = fresh;
            }
            else
            {
                existing.Verified = fresh.Verified;
                existing.Corrections = fresh.Corrections;
                existing.SuccessCount = Math.Min(1000000, existing.SuccessCount + fresh.SuccessCount);
                existing.FailureCount = Math.Min(1000000, existing.FailureCount + fresh.FailureCount);
                if (fresh.StageCount > 0) existing.StageCount = fresh.StageCount;
                if (existing.Template.Length == 0) existing.Template = fresh.Template;
                if (existing.Kind == "custom" && fresh.Kind != "custom") existing.Kind = fresh.Kind;
                if (fresh.AppVersion.Length > 0) existing.AppVersion = fresh.AppVersion;
                existing.LastSeenUtc = fresh.LastSeenUtc;
                result = existing;
            }
            Trim(result);
            Save();
            return result;
        }

        public BuildRecipe FindByHash(string hash)
        {
            return _recipes.FirstOrDefault(r => r.Hash == hash);
        }

        /// <summary>All local recipes as shareable anonymized JSON (opt-in export).</summary>
        public string ExportAnonymized()
        {
            var root = new JObject
            {
                ["schema"] = "omnix-recipes/1",
                ["exportedUtc"] = RecipeMemory.UtcNowStamp(),
                ["recipes"] = new JArray(_recipes.Select(r => (JToken)r.Clone().ToJson()).ToArray())
            };
            return root.ToString(Formatting.Indented);
        }

        private void Trim(BuildRecipe keep)
        {
            while (_recipes.Count > MaxRecipes)
            {
                // Evict the least proven, then oldest, recipe (never the one just recorded).
                var victim = _recipes
                    .Where(r => !ReferenceEquals(r, keep))
                    .OrderBy(r => r.SuccessCount - r.FailureCount)
                    .ThenBy(r => r.LastSeenUtc, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (victim == null) break;
                _recipes.Remove(victim);
            }
        }
    }
}
