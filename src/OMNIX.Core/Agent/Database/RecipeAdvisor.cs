using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>One structural learning hint for the build path.</summary>
    public sealed class RecipeAdvice
    {
        public string Text = "";          // bounded, structure-only, model facing (en)
        public string TextFa = "";        // same advice for the fa preview (user facing)
        public string RecipeHash = "";
        public string SuggestedTemplate;  // proven template for this domain, or null
        public bool ExactShape;           // recipe hash == spec structural hash
        public bool Proven;               // evidence-backed, see RecipeAdvisor.IsProven
        public bool RepeatedFailure;      // exact shape failed >=2, never succeeded
        public double Score;              // 0..1 structural similarity
        public double Confidence;         // 0..1 evidence strength, see ConfidenceOf
    }

    /// <summary>
    /// Consumption side of learning (docs/LEARNING.md): recipes were
    /// write-only — recorded after every build and fetched in the pack, but
    /// nothing in the build path ever read them. This advisor closes the
    /// loop safely:
    ///  - inputs are re-sanitized clones, so only ASCII entity/field keys,
    ///    field types, template/kind names and counts can ever surface
    ///    (never titles, labels, rows or values — recipes cannot hold them);
    ///  - advice is advisory text for the preview / spec-repair reply; it
    ///    never mutates a spec, never blocks a build, never uploads;
    ///  - pack template defaults only fill parameters the model/user did
    ///    not supply, and only after whitelist validation (capacity range,
    ///    language fa/en), so a fetched pack cannot smuggle behaviour.
    /// Pure logic: callers supply local recipes + the current pack.
    /// </summary>
    public static class RecipeAdvisor
    {
        public const int MaxAdviceChars = 600;

        /// <summary>
        /// Local + pack recipes merged by hash. Counts take the max, not the
        /// sum: a pack recipe may BE this user's shared recipe (or the seed
        /// of the same template they just built), so summing double-counts
        /// one body of evidence and inflates confidence on every fetch.
        /// </summary>
        public static List<BuildRecipe> MergeSources(
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            var byHash = new Dictionary<string, BuildRecipe>(StringComparer.Ordinal);
            // Bounded walk: local store (500) + pack (2000) are the only
            // legitimate sources; a hostile enumerable cannot make the
            // build path clone unboundedly.
            foreach (var source in new[]
                     {
                         (local ?? Enumerable.Empty<BuildRecipe>())
                             .Take(RecipeStore.MaxRecipes),
                         pack != null && pack.Recipes != null
                             ? pack.Recipes.Take(KnowledgePack.MaxRecipes)
                             : Enumerable.Empty<BuildRecipe>()
                     })
                foreach (var recipe in source)
                {
                    if (recipe == null) continue;
                    var clean = recipe.Clone(); // re-sanitize + recompute hash
                    BuildRecipe existing;
                    if (!byHash.TryGetValue(clean.Hash, out existing))
                    {
                        byHash[clean.Hash] = clean;
                        continue;
                    }
                    // One cumulative rule everywhere (counts max, outcome
                    // from the most recent copy): Corrections=min here
                    // let a pack seed's 0 erase local repair history.
                    RecipeMemory.MergeCumulative(existing, clean);
                }
            return byHash.Values.ToList();
        }

        /// <summary>
        /// Evidence strength 0..1, combining three signals proven memory
        /// systems keep separate (ChatGPT/Claude recency, Devin/Cursor
        /// human-approved knowledge, temporal-validity stores):
        ///  - Wilson lower bound (z=1.96) of success/(success+failure), so
        ///    1/0 (~0.21) is weaker than 20/1 (~0.76) and 51/50 (~0.41)
        ///    is not "proven" the way 3/0 (~0.44) is;
        ///  - recency decay with a 365-day half-life floored at 0.5, so old
        ///    evidence fades but a tested Afghan template never expires;
        ///  - a corrections penalty, so a shape that needed many model
        ///    repair rounds ranks below one that verified first try.
        /// </summary>
        public static double ConfidenceOf(BuildRecipe recipe, DateTime utcNow)
        {
            if (recipe == null) return 0;
            // Clamp like the parser does: hand-mutated public fields at
            // Int32 extremes overflowed success+failure into nonsense.
            int success = ClampCount(recipe.SuccessCount);
            int failure = ClampCount(recipe.FailureCount);
            int total = success + failure;
            if (total == 0) return 0;
            double p = (double)success / total;
            const double z = 1.96;
            double denom = 1 + z * z / total;
            double centre = p + z * z / (2 * total);
            double margin = z * Math.Sqrt(
                (p * (1 - p) + z * z / (4 * total)) / total);
            double wilson = Math.Max(0, (centre - margin) / denom);

            double recency = 0.85; // unknown age: slightly discounted
            DateTime lastSeen;
            if (DateTime.TryParseExact(recipe.LastSeenUtc ?? "",
                    "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out lastSeen))
            {
                double ageDays = (utcNow - lastSeen).TotalDays;
                // A future-dated recipe (hostile pack / wrong clock) must
                // not keep full recency until its date arrives.
                recency = ageDays < -1
                    ? 0.5
                    : 0.5 + 0.5 * Math.Pow(0.5, Math.Max(0, ageDays) / 365.0);
            }
            double corrections = 1.0 /
                (1.0 + 0.1 * Math.Min(5, Math.Max(0, recipe.Corrections)));
            return Math.Min(1, wilson * recency * corrections);
        }

        public static double ConfidenceOf(BuildRecipe recipe)
        {
            return ConfidenceOf(recipe, DateTime.UtcNow);
        }

        private static int ClampCount(int count)
        {
            return Math.Max(0, Math.Min(1000000, count));
        }

        /// <summary>Proven = successes outweigh failures AND evidence is real.</summary>
        public static bool IsProven(BuildRecipe recipe)
        {
            return recipe != null &&
                   ClampCount(recipe.SuccessCount) >
                       ClampCount(recipe.FailureCount) &&
                   ConfidenceOf(recipe) >= 0.10;
        }

        /// <summary>
        /// Best structural advice for a spec about to be built, or null when
        /// memory has nothing relevant. Exact-shape history wins; otherwise
        /// the most similar proven shape (entity + field key/type overlap).
        /// </summary>
        public static RecipeAdvice AdviseForSpec(DatabaseSpec spec, string templateName,
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            if (spec == null) return null;
            var recipes = MergeSources(local, pack);
            if (recipes.Count == 0) return null;
            string hash;
            try { hash = RecipeMemory.StructuralHash(spec); }
            catch { return null; }
            var shape = RecipeMemory.FromSpec(spec, templateName, false, 0);

            var exact = recipes.FirstOrDefault(r => r.Hash == hash);
            if (exact != null) return Describe(exact, 1.0, true);

            BuildRecipe best = null;
            double bestRanked = 0;
            double bestScore = 0;
            // Shape tokens once: Similarity rebuilt both token sets per
            // recipe (up to 2500 merged), including the invariant shape.
            var shapeTokens = Tokens(shape);
            foreach (var recipe in recipes
                         .OrderBy(r => r.Hash, StringComparer.Ordinal))
            {
                if (!IsProven(recipe)) continue;
                double score = Similarity(shapeTokens, Tokens(recipe));
                if (score < 0.45) continue;
                // Rank by similarity weighted by evidence strength; a
                // language mismatch (fa shape proven, en spec) and a
                // different domain kind both discount, never exclude.
                double ranked = score * (0.5 + 0.5 * ConfidenceOf(recipe));
                if (recipe.Language != shape.Language) ranked *= 0.9;
                if (shape.Kind != "custom" && recipe.Kind != "custom" &&
                    recipe.Kind != shape.Kind) ranked *= 0.95;
                // Deterministic: hash order + strict > keeps ties stable
                // across processes instead of dictionary-order luck.
                if (ranked > bestRanked)
                {
                    bestRanked = ranked;
                    bestScore = score;
                    best = recipe;
                }
            }
            return best == null ? null : Describe(best, bestScore, false);
        }

        /// <summary>
        /// Advice when the model's spec failed: if the user's words name a
        /// domain whose template shape is proven in memory, name that
        /// template for the retry. Null when nothing proven matches.
        /// </summary>
        public static RecipeAdvice AdviseForRequest(string requestText,
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            var detected = AfghanIntent.Detect(requestText);
            string expected = detected.Template ?? detected.FallbackTemplate;
            if (expected == null) return null;
            var recipes = MergeSources(local, pack)
                .Where(r => (r.Template == expected || r.Kind == expected) &&
                            IsProven(r))
                .OrderByDescending(r => ConfidenceOf(r))
                .ThenByDescending(r => r.SuccessCount - r.FailureCount)
                .ThenByDescending(r => r.LastSeenUtc, StringComparer.Ordinal)
                .ThenBy(r => r.Hash, StringComparer.Ordinal)
                .ToList();
            if (recipes.Count == 0) return null;
            var advice = Describe(recipes[0], 1.0, false);
            advice.SuggestedTemplate = expected;
            advice.Text = Bound(
                "LEARNING: prefer {\"template\":\"" + expected + "\"} over a " +
                "hand-written spec — that shape verified " +
                recipes[0].SuccessCount + " time(s) in OMNIX memory (" +
                ShapeSummary(recipes[0]) + ").");
            advice.TextFa = Bound(
                "یادگیری: قالب «" + expected + "» در حافظهٔ OMNIX " +
                recipes[0].SuccessCount + " بار بررسی و تأیید شده است.");
            return advice;
        }

        /// <summary>
        /// Fills missing-or-invalid build parameters from pack template
        /// defaults (template-specific key wins over default.*). Only
        /// capacity (20..500) and language (fa/en) are consumable; anything
        /// else in the pack is ignored. Returns the keys applied. A valid
        /// supplied value is never overridden; a weak model's garbage
        /// ("capacity":"many", "language":"ps") no longer blocks the
        /// learned default the way a merely-present key used to.
        /// </summary>
        public static List<string> ApplyTemplateDefaults(
            JObject args, string templateName, KnowledgePack pack)
        {
            var applied = new List<string>();
            if (args == null || pack == null || pack.TemplateDefaults == null)
                return applied;
            string template = RecipeMemory.SanitizeKind(templateName, allowEmpty: true);

            if (!ValidCapacity(args["capacity"]))
            {
                string raw = Default(pack, template, "capacity");
                int capacity;
                if (raw != null && int.TryParse(raw.Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out capacity) &&
                    capacity >= 20 && capacity <= 500)
                {
                    args["capacity"] = capacity;
                    applied.Add("capacity");
                }
            }
            if (!ValidLanguage(args["language"]))
            {
                string raw = Default(pack, template, "language");
                string language = (raw ?? "").Trim().ToLowerInvariant();
                if (language == "fa" || language == "en")
                {
                    args["language"] = language;
                    applied.Add("language");
                }
            }
            return applied;
        }

        private static bool ValidCapacity(JToken token)
        {
            if (token == null) return false;
            long value;
            if (token.Type == JTokenType.Integer)
            {
                try { value = (long)token; } catch { return false; }
            }
            else if (token.Type == JTokenType.String)
            {
                int parsed;
                if (!int.TryParse(((string)token ?? "").Trim(),
                        NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
                    return false;
                value = parsed;
            }
            else return false;
            return value >= 20 && value <= 500;
        }

        private static bool ValidLanguage(JToken token)
        {
            if (token == null || token.Type != JTokenType.String) return false;
            string language = ((string)token ?? "").Trim().ToLowerInvariant();
            return language == "fa" || language == "en";
        }

        /// <summary>
        /// Proactive memory for the system prompt (the proven-product
        /// pattern: Claude/ChatGPT/Copilot inject relevant memory BEFORE
        /// the model acts, not only after a failure). Bounded, structure
        /// only: top proven templates by confidence. Null when memory has
        /// no proven template, so a fresh install's prompt is unchanged
        /// apart from the bundled seeds.
        /// </summary>
        public static string PromptHint(
            IEnumerable<BuildRecipe> local, KnowledgePack pack)
        {
            var proven = MergeSources(local, pack)
                .Where(r => r.Template.Length > 0 && IsProven(r))
                .GroupBy(r => r.Template, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(r => ConfidenceOf(r))
                              .ThenBy(r => r.Hash, StringComparer.Ordinal).First())
                .OrderByDescending(r => ConfidenceOf(r))
                .ThenBy(r => r.Template, StringComparer.Ordinal)
                .Take(5)
                .ToList();
            if (proven.Count == 0) return null;
            return Bound(
                "LEARNING (OMNIX memory, structure only): proven database " +
                "templates, strongest first: " +
                string.Join(", ", proven.Select(r =>
                    r.Template + " (verified " + r.SuccessCount +
                    ", failed " + r.FailureCount + ")").ToArray()) +
                ". When the user's domain matches one, prefer " +
                "{\"template\":\"<name>\"} over a hand-written spec; user " +
                "instructions and the intent cross-check still win.");
        }

        private static string Default(KnowledgePack pack, string template, string key)
        {
            string value;
            if (template.Length > 0 &&
                pack.TemplateDefaults.TryGetValue(template + "." + key, out value))
                return value;
            return pack.TemplateDefaults.TryGetValue("default." + key, out value)
                ? value : null;
        }

        private static RecipeAdvice Describe(BuildRecipe recipe, double score, bool exact)
        {
            bool proven = IsProven(recipe);
            bool repeatedFailure = exact && recipe.SuccessCount == 0 &&
                                   recipe.FailureCount >= 2;
            string text;
            string textFa;
            if (repeatedFailure)
            {
                text = "LEARNING WARNING: this exact structure failed verification " +
                       recipe.FailureCount + " time(s) and never succeeded (" +
                       ShapeSummary(recipe) + "). Review the preview carefully; " +
                       "a proven template or a simpler composition may work better.";
                textFa = "هشدار یادگیری: همین ساختار " + recipe.FailureCount +
                         " بار در بررسی ناموفق بوده و هرگز موفق نشده است. " +
                         "پیش‌نمایش را با دقت بررسی کنید؛ قالب اثبات‌شده یا " +
                         "ساختار ساده‌تر شاید بهتر باشد.";
            }
            else if (exact && proven)
            {
                text = "LEARNING: this exact structure verified " +
                       recipe.SuccessCount + " time(s) in OMNIX memory (" +
                       ShapeSummary(recipe) + ").";
                textFa = "یادگیری: همین ساختار در حافظهٔ OMNIX " +
                         recipe.SuccessCount + " بار بررسی و تأیید شده است.";
            }
            else if (exact)
            {
                text = "LEARNING: this exact structure is in OMNIX memory " +
                       "(verified " + recipe.SuccessCount + ", failed " +
                       recipe.FailureCount + "; " + ShapeSummary(recipe) + ").";
                textFa = "یادگیری: همین ساختار در حافظهٔ OMNIX هست (موفق " +
                         recipe.SuccessCount + "، ناموفق " +
                         recipe.FailureCount + ").";
            }
            else
            {
                text = "LEARNING: a similar proven structure verified " +
                       recipe.SuccessCount + " time(s) (" + ShapeSummary(recipe) +
                       (recipe.Template.Length > 0
                           ? ", template " + recipe.Template : "") + ").";
                textFa = "یادگیری: ساختار مشابه اثبات‌شده‌ای " +
                         recipe.SuccessCount + " بار بررسی و تأیید شده است" +
                         (recipe.Template.Length > 0
                             ? " (قالب «" + recipe.Template + "»)" : "") + ".";
            }
            return new RecipeAdvice
            {
                Text = Bound(text),
                TextFa = Bound(textFa),
                RecipeHash = recipe.Hash,
                // Never suggest the template of an unproven/repeatedly
                // failing shape: the warning text and the suggestion
                // must not contradict each other.
                SuggestedTemplate = proven && recipe.Template.Length > 0
                    ? recipe.Template : null,
                ExactShape = exact,
                Proven = proven,
                RepeatedFailure = repeatedFailure,
                Score = score,
                Confidence = ConfidenceOf(recipe)
            };
        }

        private static string ShapeSummary(BuildRecipe recipe)
        {
            var parts = recipe.Entities.Take(6).Select(e =>
                e.Key + "(" + string.Join(",",
                    e.Fields.Take(6).Select(f => f.Key + ":" + f.Type).ToArray()) +
                (e.Fields.Count > 6 ? ",…" : "") + ")");
            return string.Join(" + ", parts.ToArray());
        }

        /// <summary>Jaccard over entity keys, entity.field:type and trait tokens.</summary>
        internal static double Similarity(BuildRecipe a, BuildRecipe b)
        {
            return Similarity(Tokens(a), Tokens(b));
        }

        private static double Similarity(HashSet<string> left,
            HashSet<string> right)
        {
            if (left.Count == 0 || right.Count == 0) return 0;
            int both = left.Count(right.Contains);
            int union = left.Count + right.Count - both;
            return union == 0 ? 0 : (double)both / union;
        }

        private static HashSet<string> Tokens(BuildRecipe recipe)
        {
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in recipe.Entities)
            {
                tokens.Add("e:" + entity.Key);
                foreach (var field in entity.Fields)
                {
                    tokens.Add("f:" + entity.Key + "." + field.Key + ":" + field.Type);
                    if (!string.IsNullOrEmpty(field.Traits))
                        foreach (string trait in field.Traits.Split(','))
                            tokens.Add("t:" + entity.Key + "." + field.Key + ":" + trait);
                }
            }
            return tokens;
        }

        private static string Bound(string text)
        {
            text = text ?? "";
            if (text.Length <= MaxAdviceChars) return text;
            int cut = MaxAdviceChars - 1;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut).TrimEnd() + "…";
        }
    }
}
