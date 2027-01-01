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
using OMNIX.Core.Logging;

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
        // Structural traits only (whitelist tokens, comma-joined, sorted):
        // required, total, formula, aggregate, provinces, choices:N,
        // lookup:<entityKey>, autofrom:<entityKey>. Never labels, choice
        // values or formula text. Empty for recipes recorded before traits
        // existed, which keeps their hash/checksum byte-identical.
        public string Traits = "";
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
            foreach (var entity in Entities ?? new List<RecipeEntityShape>())
            {
                if (entity == null) continue;
                var fields = new JArray();
                foreach (var field in entity.Fields ?? new List<RecipeFieldShape>())
                {
                    if (field == null) continue;
                    var f = new JObject { ["key"] = field.Key, ["type"] = field.Type };
                    if (!string.IsNullOrEmpty(field.Traits)) f["traits"] = field.Traits;
                    fields.Add(f);
                }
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
                Template = RecipeMemory.SanitizeTemplate(Str(obj, "template")),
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
                                Type = RecipeMemory.SanitizeType(Str(f, "type")),
                                Traits = RecipeMemory.SanitizeTraits(Str(f, "traits"))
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
                Template = SanitizeTemplate(templateName),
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
                        Type = SanitizeType(field.Type),
                        Traits = TraitsOf(field)
                    });
                }
                recipe.Entities.Add(shape);
            }
            recipe.Hash = StructuralHash(recipe.Entities, recipe.Language);
            return recipe;
        }

        /// <summary>Stable hash of shape only: entity keys, field keys+types+traits, language.</summary>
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
                {
                    var f = new JObject { ["key"] = field.Key, ["type"] = field.Type };
                    if (!string.IsNullOrEmpty(field.Traits)) f["traits"] = field.Traits;
                    fields.Add(f);
                }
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
        /// Prefilled GitHub recipe issue-form URL for OPT-IN, user-reviewed
        /// sharing. The app only opens this link when the user asks; the user
        /// sees the exact text on GitHub, ticks the review confirmation in
        /// .github/ISSUE_TEMPLATE/recipe.yml and must press Submit
        /// themselves. A bare title/body URL is not enough: blank issues are
        /// disabled in the template chooser, so the form must be named.
        /// Nothing is uploaded silently and no credentials are used by the
        /// app. repo is "owner/name" and must carry that issue form (OMNIX
        /// does). URL is capped; oversized recipes fall back to "attach the
        /// exported file" instructions instead of truncated JSON.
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
            return "https://github.com/" + repo +
                   "/issues/new?template=recipe.yml&title=" +
                   Escape(title) + "&recipe=" + Escape(body);
        }

        // Uri.EscapeDataString throws UriFormatException above 32766
        // characters on .NET Framework (the shipping VSTO runtime), and a
        // maximum-size recipe export exceeds that before the URL-length
        // fallback below can run. Escape in surrogate-safe chunks.
        private static string Escape(string text)
        {
            text = text ?? "";
            if (text.Length <= 8000) return Uri.EscapeDataString(text);
            var sb = new StringBuilder(text.Length);
            for (int start = 0; start < text.Length;)
            {
                int length = Math.Min(8000, text.Length - start);
                if (start + length < text.Length &&
                    char.IsHighSurrogate(text[start + length - 1]))
                    length--;
                sb.Append(Uri.EscapeDataString(text.Substring(start, length)));
                start += length;
            }
            return sb.ToString();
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
            if (key.Length > 40) key = key.Substring(0, 40);
            // A secret pasted as an entity/field key must not
            // persist lowercased in recipes or their export:
            // secret-shaped or registered-secret keys fall back.
            if (LogRedactor.ContainsSecretShape(key) ||
                LogRedactor.ContainsKnownSecretVerbatim(key))
                return fallback;
            return key;
        }

        /// <summary>
        /// Template identity is a whitelist: a known template name, resolved
        /// from Dari/transliterated aliases the model may send ("تانگ تیل"
        /// records as fuel_station, not ""), or empty for a custom spec.
        /// Unknown/free-text template strings are dropped, never stored or
        /// shared.
        /// </summary>
        internal static string SanitizeTemplate(string value)
        {
            try { return AfghanIntent.ResolveTemplateName(value) ?? ""; }
            catch { return ""; }
        }

        // Kind is a whitelist, like Template: a free ASCII slug could carry
        // a transliterated person/organization name ("zarmina_shop_kabul")
        // into local memory, exports and the public share issue, breaking
        // the structure-only guarantee. Known kinds are the templates,
        // "custom", and the Afghan domains that have no template yet, so
        // Dari identity survives ("نانوایی" -> "bakery") without free text.
        private static readonly string[] KnownKinds =
        {
            "custom", "clothing_shop", "building_materials", "book_shop",
            "carpet_shop", "workshop", "transport", "bakery", "butcher",
            "money_exchange", "barber"
        };

        private static string DariDomainKind(string domainFa)
        {
            switch (domainFa)
            {
                case "لباس فروشی": return "clothing_shop";
                case "مواد تعمیراتی": return "building_materials";
                case "کتاب فروشی": return "book_shop";
                case "قالین فروشی": return "carpet_shop";
                case "ورکشاپ": return "workshop";
                case "ترانسپورت": return "transport";
                case "نانوایی": return "bakery";
                case "قصابی": return "butcher";
                case "صرافی": return "money_exchange";
                case "سلمانی": return "barber";
                default: return null;
            }
        }

        internal static string SanitizeKind(string value, bool allowEmpty = false)
        {
            string resolved = SanitizeTemplate(value);
            if (resolved.Length > 0) return resolved;
            string slug = (value ?? "").Trim().ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_');
            if (KnownKinds.Contains(slug) ||
                CatalogueRecipes.Kinds.Contains(slug) ||
                DatabaseTemplates.Names.Contains(slug))
                return slug;
            try
            {
                var detected = AfghanIntent.Detect(value);
                if (detected.Template != null) return detected.Template;
                string domainKind = DariDomainKind(detected.DomainFa);
                if (domainKind != null) return domainKind;
            }
            catch { }
            return allowEmpty ? "" : "custom";
        }

        internal static string SanitizeType(string value)
        {
            string type = (value ?? "").Trim().ToLowerInvariant();
            return KnownTypes.Contains(type) ? type : "text";
        }

        /// <summary>Whitelist structural traits of a spec field (no values).</summary>
        internal static string TraitsOf(DbField field)
        {
            var traits = new List<string>();
            if (field.Required) traits.Add("required");
            if (field.Total) traits.Add("total");
            if (!string.IsNullOrWhiteSpace(field.Formula)) traits.Add("formula");
            if (field.IsAggregate) traits.Add("aggregate");
            if (field.ChoicesAreProvinces) traits.Add("provinces");
            if (field.Choices != null && field.Choices.Count > 0)
                traits.Add("choices:" + Math.Min(99, field.Choices.Count)
                    .ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(field.LookupEntity))
                traits.Add("lookup:" + SanitizeKey(field.LookupEntity, "entity"));
            if (!string.IsNullOrWhiteSpace(field.AutoFromEntity))
                traits.Add("autofrom:" + SanitizeKey(field.AutoFromEntity, "entity"));
            if (!string.IsNullOrWhiteSpace(field.SnapshotFromEntity))
                traits.Add("snapshotfrom:" + SanitizeKey(field.SnapshotFromEntity, "entity"));
            traits.Sort(StringComparer.Ordinal);
            return string.Join(",", traits.ToArray());
        }

        /// <summary>Only whitelist trait tokens survive a stored/fetched recipe.</summary>
        internal static string SanitizeTraits(string value)
        {
            var kept = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string raw in (value ?? "").Split(','))
            {
                string token = raw.Trim().ToLowerInvariant();
                if (token == "required" || token == "total" || token == "formula" ||
                    token == "aggregate" || token == "provinces")
                    kept.Add(token);
                else if (token.StartsWith("choices:", StringComparison.Ordinal))
                {
                    int n;
                    if (int.TryParse(token.Substring(8), NumberStyles.None,
                            CultureInfo.InvariantCulture, out n) && n >= 1 && n <= 99)
                        kept.Add("choices:" + n.ToString(CultureInfo.InvariantCulture));
                }
                else if (token.StartsWith("lookup:", StringComparison.Ordinal) ||
                         token.StartsWith("autofrom:", StringComparison.Ordinal) ||
                         token.StartsWith("snapshotfrom:", StringComparison.Ordinal))
                {
                    int colon = token.IndexOf(':');
                    string target = SanitizeKey(token.Substring(colon + 1), "");
                    if (target.Length > 0)
                        kept.Add(token.Substring(0, colon + 1) + target);
                }
                if (kept.Count >= 8) break;
            }
            return string.Join(",", kept.ToArray());
        }

        // Versions only ("0.1", "1.2.0", "1.2.0-beta+build"): a free slug
        // here could carry a name into exports/share issues the same way
        // an unwhitelisted kind could.
        internal static string SanitizeVersion(string value)
        {
            string version = (value ?? "").Trim();
            if (version.Length == 0 || version.Length > 48) return "";
            int suffixAt = version.IndexOfAny(new[] { '-', '+' });
            string core = suffixAt < 0 ? version : version.Substring(0, suffixAt);
            string suffix = suffixAt < 0 ? "" : version.Substring(suffixAt + 1);
            var parts = core.Split('.');
            // Aligned with KnowledgePack.ParseVersion: up
            // to eight parts, each up to six digits.
            if (parts.Length > 8) return "";
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 6) return "";
                foreach (char c in part)
                    if (c < '0' || c > '9') return "";
            }
            if (suffixAt >= 0)
            {
                if (suffix.Length == 0) return "";
                foreach (char c in suffix)
                    if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '+'))
                        return "";
            }
            return version;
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

        /// <summary>
        /// One cumulative-merge rule for every place two copies of the same
        /// shape meet (store load duplicates, import, advisor local+pack,
        /// pack merge), which previously diverged field by field. Counts
        /// take the max (cumulative snapshots of one body of evidence;
        /// summing double-counts and breaks idempotence). Outcome fields
        /// (Verified/Corrections/AppVersion) come from the most recent
        /// copy: taking Corrections=min let a bundled seed's 0 erase a
        /// real repair history and inflate confidence, and Verified=OR
        /// kept claiming "verified" after the latest build failed. Ties
        /// keep the more conservative outcome (verified if either did,
        /// more corrections). Both inputs must be sanitized clones.
        /// </summary>
        internal static void MergeCumulative(BuildRecipe existing, BuildRecipe incoming)
        {
            if (existing == null || incoming == null) return;
            existing.SuccessCount = Math.Max(existing.SuccessCount, incoming.SuccessCount);
            existing.FailureCount = Math.Max(existing.FailureCount, incoming.FailureCount);
            existing.StageCount = Math.Max(existing.StageCount, incoming.StageCount);
            // Classification fills gaps, and a strictly newer copy may
            // reclassify (same shape first built as shop, later as
            // bakery); ties keep the existing classification so merge
            // order cannot flip identity.
            bool newer = string.CompareOrdinal(
                incoming.LastSeenUtc, existing.LastSeenUtc) > 0;
            if (incoming.Template.Length > 0 &&
                (existing.Template.Length == 0 || newer))
                existing.Template = incoming.Template;
            if (incoming.Kind != "custom" &&
                (existing.Kind == "custom" || newer))
                existing.Kind = incoming.Kind;
            if (incoming.FirstSeenUtc.Length > 0 &&
                (existing.FirstSeenUtc.Length == 0 ||
                 string.CompareOrdinal(incoming.FirstSeenUtc, existing.FirstSeenUtc) < 0))
                existing.FirstSeenUtc = incoming.FirstSeenUtc;
            int recency = string.CompareOrdinal(
                incoming.LastSeenUtc, existing.LastSeenUtc);
            if (recency > 0)
            {
                existing.LastSeenUtc = incoming.LastSeenUtc;
                existing.Verified = incoming.Verified;
                existing.Corrections = incoming.Corrections;
                if (incoming.AppVersion.Length > 0)
                    existing.AppVersion = incoming.AppVersion;
            }
            else if (recency == 0)
            {
                existing.Verified = existing.Verified || incoming.Verified;
                existing.Corrections = Math.Max(
                    existing.Corrections, incoming.Corrections);
                if (existing.AppVersion.Length == 0)
                    existing.AppVersion = incoming.AppVersion;
            }
        }

        /// <summary>
        /// A recipe worth storing/sharing/advising from: at least one
        /// entity, every entity has fields, entity keys distinct, field
        /// keys distinct per entity (the spec validator's own rules).
        /// Zero-entity junk from a hand-edited import/pack otherwise
        /// becomes a shareable "latest recipe" with no structure.
        /// </summary>
        internal static bool HasValidShape(BuildRecipe recipe)
        {
            if (recipe == null || recipe.Entities == null ||
                recipe.Entities.Count == 0) return false;
            var entityKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in recipe.Entities)
            {
                if (entity == null || entity.Fields == null ||
                    entity.Fields.Count == 0 ||
                    !entityKeys.Add(entity.Key)) return false;
                var fieldKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in entity.Fields)
                    if (field == null || !fieldKeys.Add(field.Key)) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// JSON-file recipe store at a caller-supplied path. DefaultPath lives under
    /// %AppData%\OMNIX\memory\ — outside the program folder, so it survives app
    /// updates; complete uninstall removes it with the Roaming OMNIX tree.
    /// Bounded to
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
        // File stamp at last Load/Save: Record reloads only when another
        // Office process changed the file, so concurrent Excel processes
        // merge instead of overwriting each other's recipes.
        private string _stamp;
        private bool _loadFailed;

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
                    OMNIX.Core.Logging.OmnixDataPaths.RoamingOmnixDir,
                    "memory", "recipes.json");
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
            _loadFailed = false;
            try
            {
                if (!File.Exists(Path)) { _stamp = Stamp(); return true; }
                if (new FileInfo(Path).Length > MaxRecipeFileBytes)
                    throw new InvalidDataException(
                        "recipes file exceeds the " + (MaxRecipeFileBytes / (1024 * 1024)) + " MB safety limit");
                byte[] rawBytes = File.ReadAllBytes(Path);
                if (rawBytes.Length > MaxRecipeFileBytes)
                    throw new InvalidDataException(
                        "recipes file exceeds the " + (MaxRecipeFileBytes / (1024 * 1024)) + " MB safety limit");
                string fileText = Util.TextFileDecoder.Decode(rawBytes);
                if (fileText == null)
                    throw new InvalidDataException("recipes file is not readable text");
                JObject root;
                using (var reader = new JsonTextReader(new StringReader(fileText)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    reader.MaxDepth = 32;
                    root = JObject.Load(reader, new JsonLoadSettings
                    {
                        DuplicatePropertyNameHandling =
                            DuplicatePropertyNameHandling.Error
                    });
                    if (reader.Read())
                        throw new InvalidDataException(
                            "trailing content after recipes file");
                }
                // A valid-JSON file that is not a recipes file (foreign
                // schema, recipes missing/not an array) is corrupt memory,
                // not empty memory: treating it as empty let the next
                // Record overwrite it with no quarantined copy. A missing
                // schema marker stays tolerated (legacy/hand-written).
                var schema = root["schema"] as JValue;
                if (root["schema"] != null &&
                    (schema == null || (string)schema != "omnix-recipes/1"))
                    throw new InvalidDataException("recipes file schema mismatch");
                var recipes = root["recipes"] as JArray;
                if (recipes == null)
                    throw new InvalidDataException("recipes file has no recipes array");
                if (recipes != null)
                {
                    // Bound the walk before materializing: Trim alone would
                    // still parse every entry of a hostile 100k-recipe file.
                    // Duplicate hashes (hand-edited file) merge into one
                    // entry instead of shadowing each other on Record.
                    var byHash = new Dictionary<string, BuildRecipe>(
                        StringComparer.Ordinal);
                    foreach (var token in recipes.Take(MaxRecipes * 2))
                    {
                        var recipe = BuildRecipe.FromJson(token as JObject);
                        if (recipe == null ||
                            !RecipeMemory.HasValidShape(recipe)) continue;
                        BuildRecipe existing;
                        if (!byHash.TryGetValue(recipe.Hash, out existing))
                        {
                            byHash[recipe.Hash] = recipe;
                            _recipes.Add(recipe);
                            continue;
                        }
                        // Duplicates in one file are copies of one cumulative
                        // record, not separate evidence (see MergeCumulative).
                        RecipeMemory.MergeCumulative(existing, recipe);
                    }
                }
                Trim(null);
                _stamp = Stamp();
                return true;
            }
            catch (Exception ex)
            {
                _recipes.Clear();
                _loadFailed = true;
                _stamp = Stamp();
                LastError = "recipe memory unreadable, starting empty: " + ex.Message;
                return false;
            }
        }

        private string Stamp()
        {
            try
            {
                var info = new FileInfo(Path);
                return info.Exists
                    ? info.Length + "|" + info.LastWriteTimeUtc.Ticks
                    : "missing";
            }
            catch { return "unknown"; }
        }

        // Cross-process write lock (Word/Excel/PowerPoint are separate
        // processes sharing this file). Bounded wait; null = proceed
        // without persisting rather than overwrite another process.
        private FileStream AcquireLock()
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(
                    System.IO.Path.GetFullPath(Path));
                Directory.CreateDirectory(dir);
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    try
                    {
                        return new FileStream(Path + ".lock", FileMode.OpenOrCreate,
                            FileAccess.ReadWrite, FileShare.None);
                    }
                    catch (IOException)
                    {
                        System.Threading.Thread.Sleep(50);
                    }
                }
            }
            catch { }
            return null;
        }

        private void ReloadIfChanged()
        {
            if (_stamp != null && Stamp() != _stamp) Load();
        }

        // A store that was never Loaded must read the file before writing:
        // Record/Import on a fresh instance previously overwrote every
        // recipe another process had saved. Caller holds the lock.
        private void EnsureLoadedLocked()
        {
            if (_stamp == null) Load();
            else ReloadIfChanged();
        }

        public bool Save()
        {
            using (var held = AcquireLock())
            {
                if (held == null)
                {
                    LastError = "recipe memory busy in another Office process; not saved";
                    return false;
                }
                // Refuse a stale save instead of overwriting recipes
                // another Office process recorded since this store loaded
                // (or blindly overwriting a file never loaded at all).
                if (_stamp == null ? File.Exists(Path) : Stamp() != _stamp)
                {
                    LastError = "recipe memory changed in another Office process; reload before saving";
                    return false;
                }
                return SaveLocked();
            }
        }

        private bool SaveLocked()
        {
            LastError = null;
            try
            {
                // A corrupt file is evidence, not trash: keep one quarantined
                // copy before the first overwrite replaces it.
                if (_loadFailed && File.Exists(Path))
                {
                    try
                    {
                        string bak = Path + ".corrupt.bak";
                        if (!File.Exists(bak)) File.Copy(Path, bak);
                    }
                    catch { }
                }
                string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
                Directory.CreateDirectory(dir);
                var root = new JObject
                {
                    ["schema"] = "omnix-recipes/1",
                    // Clone = re-sanitize + recompute hash: the public
                    // recipe fields are mutable, so a mutated entry must
                    // not persist unsanitized text or a forged hash.
                    ["recipes"] = new JArray(_recipes
                        .Select(r => (JToken)r.Clone().ToJson()).ToArray())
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
                _loadFailed = false;
                _stamp = Stamp();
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
            int corrections, int stageCount = 0, string appVersion = "", string utcStamp = null,
            Func<bool> mayRecord = null)
        {
            var fresh = RecipeMemory.FromSpec(spec, templateName, verified, corrections,
                stageCount, appVersion, utcStamp);
            using (var held = AcquireLock())
            {
            // No lock = not recorded, honestly: previously the recipe was
            // mutated into this instance and returned as recorded while
            // nothing reached disk, and the pause re-check below ran
            // outside the lock it exists to be inside.
            if (held == null)
            {
                LastError = "recipe memory busy in another Office process; not recorded";
                return null;
            }
            // Pause/opt-out is re-checked inside the write lock (the same
            // lock SetPaused takes), so a pause that landed after the
            // build finished still stops this recording. Null = not recorded.
            if (mayRecord != null && !mayRecord()) return null;
            EnsureLoadedLocked();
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
                if (existing.FirstSeenUtc.Length == 0 ||
                    string.CompareOrdinal(fresh.FirstSeenUtc, existing.FirstSeenUtc) < 0)
                    existing.FirstSeenUtc = fresh.FirstSeenUtc;
                if (string.CompareOrdinal(fresh.LastSeenUtc, existing.LastSeenUtc) > 0)
                    existing.LastSeenUtc = fresh.LastSeenUtc;
                // List order is recency order: LatestRecipe tie-breaks on
                // it when two recordings share a one-second timestamp.
                _recipes.Remove(existing);
                _recipes.Add(existing);
                result = existing;
            }
            Trim(result);
            // A failed persist (disk full, sharing violation) is not a
            // recording; returning the recipe claimed memory that a
            // restart would not have.
            if (!SaveLocked()) return null;
            return result;
            }
        }

        /// <summary>User control: forget one recipe by hash. True when removed+persisted.</summary>
        public bool Delete(string hash)
        {
            using (var held = AcquireLock())
            {
                if (held == null) return false;
                EnsureLoadedLocked();
                string cleanHash = RecipeMemory.SanitizeHash(hash);
                var victim = cleanHash.Length == 0 ? null
                    : _recipes.FirstOrDefault(r => r.Hash == cleanHash);
                if (victim == null) return false;
                _recipes.Remove(victim);
                return SaveLocked();
            }
        }

        /// <summary>User control: forget every local recipe (pack knowledge stays).</summary>
        public bool Clear()
        {
            using (var held = AcquireLock())
            {
                if (held == null) return false;
                _recipes.Clear();
                bool saved = SaveLocked();
                try
                {
                    string bak = Path + ".corrupt.bak";
                    if (File.Exists(bak)) File.Delete(bak);
                }
                catch { }
                return saved;
            }
        }

        /// <summary>
        /// Merge imported recipes (own export from another PC): re-sanitized
        /// clones, counts take max so re-importing the same export is
        /// idempotent. Returns how many hashes were new or changed.
        /// </summary>
        public int Import(IEnumerable<BuildRecipe> incoming)
        {
            using (var held = AcquireLock())
            {
                // -1 (not 0) when nothing could be persisted, so the UI
                // never reports a successful import that a restart loses.
                if (held == null || incoming == null) return -1;
                EnsureLoadedLocked();
                // Full-state snapshot: the old field subset missed kind,
                // corrections, stage and first-seen changes, so an import
                // that only enriched metadata reported "0 changed".
                var before = _recipes.ToDictionary(
                    r => r.Hash,
                    r => CanonicalJson.Write(r.Clone().ToJson()),
                    StringComparer.Ordinal);
                var touched = new HashSet<string>(StringComparer.Ordinal);
                foreach (var raw in incoming.Take(MaxRecipes))
                {
                    if (raw == null) continue;
                    var clean = raw.Clone();
                    if (!RecipeMemory.HasValidShape(clean)) continue;
                    var existing = _recipes.FirstOrDefault(r => r.Hash == clean.Hash);
                    if (existing == null)
                    {
                        _recipes.Add(clean);
                        touched.Add(clean.Hash);
                        continue;
                    }
                    string stateBefore = CanonicalJson.Write(
                        existing.Clone().ToJson());
                    RecipeMemory.MergeCumulative(existing, clean);
                    // List order is recency order (LatestRecipe tie-break):
                    // re-importing an unchanged export must not make its
                    // recipes "latest" again for the share offer.
                    if (CanonicalJson.Write(existing.Clone().ToJson()) != stateBefore)
                    {
                        _recipes.Remove(existing);
                        _recipes.Add(existing);
                    }
                    touched.Add(existing.Hash);
                }
                Trim(null);
                if (!SaveLocked()) return -1;
                // Count only changes that survived trimming: an imported
                // recipe evicted immediately was not really imported.
                int changed = 0;
                foreach (var recipe in _recipes)
                {
                    if (!touched.Contains(recipe.Hash)) continue;
                    string oldState;
                    if (!before.TryGetValue(recipe.Hash, out oldState) ||
                        oldState != CanonicalJson.Write(recipe.Clone().ToJson()))
                        changed++;
                }
                return changed;
            }
        }

        public BuildRecipe FindByHash(string hash)
        {
            string cleanHash = RecipeMemory.SanitizeHash(hash);
            return cleanHash.Length == 0 ? null
                : _recipes.FirstOrDefault(r => r.Hash == cleanHash);
        }

        /// <summary>
        /// Runs an action under the same cross-process lock Record/Delete
        /// take (LearningService pause toggle), so pause and recording
        /// cannot interleave. False when the lock stayed busy.
        /// </summary>
        internal bool TryRunExclusive(Action action)
        {
            if (action == null) return false;
            using (var held = AcquireLock())
            {
                if (held == null) return false;
                action();
                return true;
            }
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
                // Evict the least informative, then oldest (never the one
                // just recorded). A repeated-failure warning is information
                // too: |success-failure| keeps 0/2 over a single 1/0, where
                // the old success-minus-failure order evicted warnings first.
                var victim = _recipes
                    .Where(r => !ReferenceEquals(r, keep))
                    .OrderBy(r => Math.Abs(r.SuccessCount - r.FailureCount) +
                                  Math.Min(10, r.SuccessCount + r.FailureCount) * 0.1)
                    .ThenBy(r => r.LastSeenUtc, StringComparer.Ordinal)
                    .ThenBy(r => r.Hash, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (victim == null) break;
                _recipes.Remove(victim);
            }
        }
    }
}
