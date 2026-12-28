using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Deep learning round (v0.2): evidence confidence, idempotent merges,
// structural traits, cross-process store merge, corrupt quarantine,
// failure-preserving eviction, user pause/delete/import, prompt hint.
internal static class LearningDeepTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null) { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name) { _eq(expected, actual, name); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        Traits();
        Confidence();
        IdempotentMerges();
        AdvisorDepth();
        DefaultsAndPrompt();
        StoreRobustness();
        ServiceControls();
        Focus2Hardening();
        LaneRound();
    }

    private static DatabaseSpec Spec(bool rich)
    {
        var spec = new DatabaseSpec { Kind = "shop", Title = "t", Language = "fa" };
        var items = new DbEntity { Key = "items", Sheet = "s", Title = "s" };
        items.Fields.Add(new DbField { Key = "id", Label = "id", Type = "id" });
        items.Fields.Add(new DbField
        {
            Key = "name", Label = "نام محرمانه", Type = "text",
            Required = rich
        });
        items.Fields.Add(new DbField
        {
            Key = "status", Label = "وضعیت", Type = "choice",
            Choices = rich ? new List<string> { "گزینه محرمانه الف", "گزینه محرمانه ب" } : null
        });
        items.Fields.Add(new DbField
        {
            Key = "balance", Label = "باقی", Type = "formula",
            Formula = rich ? "{fee}-{paid}" : null, Total = rich
        });
        items.Fields.Add(new DbField
        {
            Key = "owner", Label = "مالک", Type = "lookup",
            LookupEntity = rich ? "customers" : null
        });
        spec.Entities.Add(items);
        return spec;
    }

    private static BuildRecipe Recipe(int success, int failure, int corrections = 0,
        string lastSeen = null, string template = "grocery")
    {
        var recipe = RecipeMemory.FromSpec(Spec(true), template, success > 0,
            corrections, 10, "0.1", lastSeen ?? RecipeMemory.UtcNowStamp());
        recipe.SuccessCount = success;
        recipe.FailureCount = failure;
        recipe.Corrections = corrections;
        return recipe;
    }

    private static void Traits()
    {
        string richHash = RecipeMemory.StructuralHash(Spec(true));
        string plainHash = RecipeMemory.StructuralHash(Spec(false));
        Check(richHash != plainHash,
            "learn-deep: traits separate same keys/types with different semantics");
        var recipe = RecipeMemory.FromSpec(Spec(true), "shop", true, 0);
        string export = RecipeMemory.ExportAnonymized(recipe);
        Check(export.Contains("required") && export.Contains("lookup:customers") &&
              export.Contains("choices:2") && export.Contains("formula"),
            "learn-deep: export carries structural traits", export);
        Check(!export.Contains("محرمانه") && !export.Contains("{fee}"),
            "learn-deep: traits leak no labels, choice values or formula text");

        // Hostile stored traits are whitelist-sanitized on read.
        var hostile = BuildRecipe.FromJson(JObject.Parse(
            "{\"kind\":\"shop\",\"language\":\"fa\",\"entities\":[{\"key\":\"items\"," +
            "\"fields\":[{\"key\":\"name\",\"type\":\"text\"," +
            "\"traits\":\"required,evil-token,lookup:Bad Key!,choices:999,choices:3\"}]}]}"));
        Eq("choices:3,lookup:badkey,required",
            hostile.Entities[0].Fields[0].Traits,
            "learn-deep: hostile traits sanitized to whitelist");

        // Bundled seeds now carry traits (lookup/formula/required shapes).
        var bundled = KnowledgePack.BundledPack();
        Check(bundled.Recipes.Any(r => r.Entities.Any(e =>
                e.Fields.Any(f => f.Traits.Length > 0))),
            "learn-deep: bundled seed recipes carry traits");
        Check(bundled.VerifyChecksum(), "learn-deep: bundled pack checksum verifies");
    }

    private static void Confidence()
    {
        var now = DateTime.UtcNow;
        double strong = RecipeAdvisor.ConfidenceOf(Recipe(20, 1), now);
        double three = RecipeAdvisor.ConfidenceOf(Recipe(3, 0), now);
        double one = RecipeAdvisor.ConfidenceOf(Recipe(1, 0), now);
        double coinFlip = RecipeAdvisor.ConfidenceOf(Recipe(51, 50), now);
        Check(strong > three && three > one,
            "learn-deep: confidence grows with evidence",
            strong + "/" + three + "/" + one);
        Check(three > coinFlip,
            "learn-deep: 3/0 outranks 51/50 (not raw success-minus-failure)",
            three + " vs " + coinFlip);
        string old = now.AddDays(-730).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        Check(RecipeAdvisor.ConfidenceOf(Recipe(3, 0, 0, old), now) <
              RecipeAdvisor.ConfidenceOf(Recipe(3, 0), now),
            "learn-deep: old evidence decays but is not erased");
        Check(RecipeAdvisor.ConfidenceOf(Recipe(3, 0, 5), now) <
              RecipeAdvisor.ConfidenceOf(Recipe(3, 0, 0), now),
            "learn-deep: corrections penalize confidence");
        Check(RecipeAdvisor.IsProven(Recipe(1, 0)) &&
              !RecipeAdvisor.IsProven(Recipe(1, 1)) &&
              !RecipeAdvisor.IsProven(Recipe(0, 0)),
            "learn-deep: proven needs outweighing, real evidence");
    }

    private static void IdempotentMerges()
    {
        var pack = KnowledgePack.BundledPack();
        var mergedTwice = KnowledgePack.Merge(
            KnowledgePack.Merge(pack, pack.Clone()), pack.Clone());
        Check(mergedTwice.Recipes.All(r => r.SuccessCount == 1),
            "learn-deep: merging same pack repeatedly never inflates counts");
        var local = new[] { Recipe(3, 1) };
        var packWithSame = new KnowledgePack();
        packWithSame.Recipes.Add(Recipe(3, 1));
        var merged = RecipeAdvisor.MergeSources(local, packWithSame);
        Eq(1, merged.Count, "learn-deep: local+pack same shape merges to one");
        Eq(3, merged[0].SuccessCount,
            "learn-deep: local+pack counts take max, not sum");
    }

    private static void AdvisorDepth()
    {
        var spec = Spec(true);
        var advice = RecipeAdvisor.AdviseForSpec(spec, "shop",
            new[] { Recipe(3, 0, 0, null, "shop") }, null);
        Check(advice != null && advice.ExactShape && advice.Confidence > 0,
            "learn-deep: exact advice carries confidence");
        Check(advice != null && advice.TextFa.Contains("یادگیری") &&
              !advice.TextFa.Contains("LEARNING"),
            "learn-deep: fa preview advice is Persian only",
            advice == null ? null : advice.TextFa);
        Check(advice != null && advice.Text.Contains("in OMNIX memory"),
            "learn-deep: advice wording does not claim a local build",
            advice == null ? null : advice.Text);

        // Deterministic: same inputs, same advice hash every call.
        var candidates = new[]
        {
            Recipe(2, 0, 0, null, "shop"), Recipe(9, 1, 0, null, "shop")
        };
        string first = RecipeAdvisor.AdviseForSpec(
            Spec(false), "shop", candidates, null).RecipeHash;
        for (int i = 0; i < 5; i++)
            Eq(first, RecipeAdvisor.AdviseForSpec(
                Spec(false), "shop", candidates.Reverse(), null).RecipeHash,
                "learn-deep: advisor ranking deterministic " + i);
    }

    private static void DefaultsAndPrompt()
    {
        var pack = KnowledgePack.BundledPack();
        var args = new JObject { ["capacity"] = "many", ["language"] = "ps" };
        var applied = RecipeAdvisor.ApplyTemplateDefaults(args, "grocery", pack);
        Check(applied.Contains("capacity") && applied.Contains("language") &&
              (int)args["capacity"] >= 20 && (string)args["language"] == "fa",
            "learn-deep: learned defaults replace invalid supplied values");
        args = new JObject { ["capacity"] = "300", ["language"] = "en" };
        applied = RecipeAdvisor.ApplyTemplateDefaults(args, "grocery", pack);
        Check(applied.Count == 0 && (string)args["capacity"] == "300",
            "learn-deep: valid supplied values never overridden");

        string hint = RecipeAdvisor.PromptHint(
            new[] { Recipe(5, 0) }, KnowledgePack.BundledPack());
        Check(hint != null && hint.Contains("grocery (verified 5") &&
              hint.Length <= RecipeAdvisor.MaxAdviceChars,
            "learn-deep: prompt hint lists proven templates bounded", hint);
        Check(RecipeAdvisor.PromptHint(new BuildRecipe[0], null) == null,
            "learn-deep: empty memory injects no prompt hint");
    }

    private static void StoreRobustness()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-learn-deep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Two stores loaded before either writes (two Office processes):
            // the second Record must merge, not overwrite the first.
            string path = Path.Combine(dir, "recipes.json");
            var a = new RecipeStore(path); a.Load();
            var b = new RecipeStore(path); b.Load();
            a.Record(Spec(true), "shop", true, 0, 5, "0.1");
            var other = Spec(true); other.Entities[0].Key = "orders";
            b.Record(other, "shop", true, 0, 5, "0.1");
            var reopened = new RecipeStore(path); reopened.Load();
            Eq(2, reopened.Recipes.Count,
                "learn-deep: concurrent stores merge instead of losing recipes");

            // Corrupt file is quarantined before first overwrite.
            string corruptPath = Path.Combine(dir, "corrupt.json");
            File.WriteAllText(corruptPath, "{broken memory");
            var corrupt = new RecipeStore(corruptPath);
            Check(!corrupt.Load(), "learn-deep: corrupt memory loads empty");
            corrupt.Record(Spec(true), "shop", true, 0, 5, "0.1");
            Check(File.Exists(corruptPath + ".corrupt.bak") &&
                  File.ReadAllText(corruptPath + ".corrupt.bak").Contains("broken"),
                "learn-deep: corrupt memory quarantined, not silently destroyed");

            // Eviction keeps the repeated-failure warning over single wins.
            string trimPath = Path.Combine(dir, "trim.json");
            var entries = new JArray();
            var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < RecipeStore.MaxRecipes - 1; i++)
            {
                var filler = Spec(false);
                filler.Entities[0].Key = "e" + i;
                var r = RecipeMemory.FromSpec(filler, null, true, 0, 1, "0.1",
                    baseTime.AddMinutes(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
                entries.Add(r.ToJson());
            }
            var warning = RecipeMemory.FromSpec(Spec(true), "shop", false, 0, 1,
                "0.1", baseTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
            warning.SuccessCount = 0; warning.FailureCount = 2;
            entries.Add(warning.ToJson());
            var newest = Spec(false); newest.Entities[0].Key = "newest";
            entries.Add(RecipeMemory.FromSpec(newest, null, true, 0, 1, "0.1",
                baseTime.AddDays(30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")).ToJson());
            File.WriteAllText(trimPath, new JObject
            {
                ["schema"] = "omnix-recipes/1", ["recipes"] = entries
            }.ToString());
            var trimmed = new RecipeStore(trimPath); trimmed.Load();
            Eq(RecipeStore.MaxRecipes, trimmed.Recipes.Count,
                "learn-deep: trim still bounds the store");
            Check(trimmed.FindByHash(warning.Hash) != null,
                "learn-deep: repeated-failure warning survives eviction");

            // Delete / clear / import idempotence at store level.
            Check(reopened.Delete(reopened.Recipes[0].Hash) &&
                  reopened.Recipes.Count == 1,
                "learn-deep: delete forgets one recipe");
            string export = reopened.ExportAnonymized();
            Eq(0, reopened.Import(
                    JObject.Parse(export)["recipes"]
                        .Select(t => BuildRecipe.FromJson((JObject)t)).ToList()),
                "learn-deep: re-importing own export changes nothing");
            Check(reopened.Clear() && reopened.Recipes.Count == 0,
                "learn-deep: clear forgets every local recipe");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void ServiceControls()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-learn-svc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string recipes = Path.Combine(dir, "recipes.json");
            var store = new RecipeStore(recipes); store.Load();
            store.Record(Spec(true), "shop", true, 0, 5, "0.1");
            var service = new LearningService(
                Path.Combine(dir, "pack.json"), recipes);
            Check(service.AdviseForSpec(Spec(true), "shop") != null &&
                  service.PromptHint() != null,
                "learn-deep: service advises and hints when active");
            Check(service.SetPaused(true) && service.IsPaused,
                "learn-deep: pause flag persists beside recipes");
            Check(service.AdviseForSpec(Spec(true), "shop") == null &&
                  service.PromptHint() == null &&
                  service.ApplyTemplateDefaults(new JObject(), "grocery").Count == 0,
                "learn-deep: paused memory is neither used nor injected");
            Check(service.SetPaused(false) &&
                  service.AdviseForSpec(Spec(true), "shop") != null,
                "learn-deep: resume restores learning");

            string export = service.ExportRecipesJson();
            var other = new LearningService(
                Path.Combine(dir, "pack2.json"),
                Path.Combine(dir, "other-recipes.json"));
            Eq(1, other.ImportRecipesJson(export),
                "learn-deep: import restores recipes on a new PC");
            Eq(0, other.ImportRecipesJson(export),
                "learn-deep: second import is idempotent");
            Eq(-1, other.ImportRecipesJson("{not json"),
                "learn-deep: invalid import rejected");
            Check(other.DeleteAllRecipes() && other.RecipeCount == 0,
                "learn-deep: delete-all empties local memory");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // Focus-2 hardening: pause race, strict import, sanitized persistence,
    // pack schema/merge trims, cache isolation, repo-health contract.
    private static void Focus2Hardening()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-focus2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string recipes = Path.Combine(dir, "recipes.json");
            var service = new LearningService(
                Path.Combine(dir, "pack.json"), recipes);
            Check(service.SetPaused(true) &&
                  service.RecordBuild(Spec(true), "shop", true, 0, 5, "0.1") == null &&
                  service.RecipeCount == 0,
                "focus2: paused RecordBuild records nothing");
            Check(service.SetPaused(false) &&
                  service.RecordBuild(Spec(true), "shop", true, 0, 5, "0.1") != null &&
                  service.RecipeCount == 1,
                "focus2: resumed RecordBuild records again");

            // Strict import: schema, duplicates, trailing, entry shape, cap.
            string export = service.ExportRecipesJson();
            var other = new LearningService(Path.Combine(dir, "p2.json"),
                Path.Combine(dir, "other.json"));
            Eq(-1, other.ImportRecipesJson(
                    export.Replace("\"omnix-recipes/1\"", "\"foreign/9\"")),
                "focus2: import rejects foreign schema");
            Eq(-1, other.ImportRecipesJson(
                    "{\"schema\":\"omnix-recipes/1\",\"schema\":\"omnix-recipes/1\",\"recipes\":[]}"),
                "focus2: import rejects duplicate keys");
            Eq(-1, other.ImportRecipesJson(export + " garbage"),
                "focus2: import rejects trailing content");
            Eq(-1, other.ImportRecipesJson(
                    "{\"schema\":\"omnix-recipes/1\",\"recipes\":[42]}"),
                "focus2: import rejects non-object recipe entries");
            var many = new System.Text.StringBuilder(
                "{\"schema\":\"omnix-recipes/1\",\"recipes\":[");
            for (int i = 0; i <= RecipeStore.MaxRecipes; i++)
            {
                if (i > 0) many.Append(',');
                many.Append("{}");
            }
            many.Append("]}");
            Eq(-1, other.ImportRecipesJson(many.ToString()),
                "focus2: import rejects over-cap file instead of truncating");
            Eq(1, other.ImportRecipesJson(export),
                "focus2: valid export still imports");

            // Import that cannot persist reports failure, not success.
            string recipesAsDir = Path.Combine(dir, "recipes-dir");
            Directory.CreateDirectory(recipesAsDir);
            var broken = new LearningService(
                Path.Combine(dir, "p3.json"), recipesAsDir);
            Eq(-1, broken.ImportRecipesJson(export),
                "focus2: unpersistable import returns -1");

            // Mutated public fields cannot persist unsanitized.
            var store = new RecipeStore(recipes); store.Load();
            store.Recipes[0].Template = "secret name!";
            store.Recipes[0].Entities[0].Key = "محرمانه";
            Check(store.Save(), "focus2: save after mutation succeeds");
            string saved = File.ReadAllText(recipes);
            Check(!saved.Contains("secret") && !saved.Contains("محرمانه"),
                "focus2: persisted recipes are re-sanitized", saved);
            string hash = store.Recipes[0].Hash;
            Check(store.FindByHash(hash.ToUpperInvariant()) != null,
                "focus2: FindByHash accepts uppercase hash");

            // Latest tie-break: same timestamp, most recently recorded wins.
            string tiePath = Path.Combine(dir, "tie.json");
            var tie = new RecipeStore(tiePath); tie.Load();
            tie.Record(Spec(true), "shop", true, 0, 5, "0.1",
                "2026-12-21T00:00:00Z");
            var second = Spec(true); second.Entities[0].Key = "orders";
            tie.Record(second, "shop", true, 0, 5, "0.1",
                "2026-12-21T00:00:00Z");
            var tieService = new LearningService(
                Path.Combine(dir, "p4.json"), tiePath);
            Eq("orders", tieService.LatestRecipe().Entities[0].Key,
                "focus2: latest recipe breaks timestamp ties by recency");
            tie.Record(Spec(true), "shop", true, 0, 5, "0.1",
                "2026-12-21T00:00:00Z");
            Eq("items", tieService.LatestRecipe().Entities[0].Key,
                "focus2: re-recorded recipe becomes latest again");

            // Pack schema + version display/compare.
            Eq("1.0", new KnowledgePack { Version = "1" }.DisplayVersion,
                "focus2: display version always two numbers");
            Eq("0.0", new KnowledgePack { Version = "" }.DisplayVersion,
                "focus2: empty version displays as 0.0");
            Check(KnowledgePack.CompareVersions("1.2.0", "1.2.0-beta") > 0 &&
                  KnowledgePack.CompareVersions("1.2.0-beta", "1.2.0") < 0,
                "focus2: release pack replaces its prerelease");
            Check(KnowledgePack.Parse(
                    "{\"version\":\"2.0.0\",\"recipes\":[]}") == null,
                "focus2: pack without generatedUtc rejected");
            Check(KnowledgePack.Parse(
                    "{\"version\":\"2.0.0\",\"generatedUtc\":\"2026-12-21T00:00:00Z\"," +
                    "\"recipes\":[],\"templateDefaults\":{\"Default.Language\":\"fa\"}}") == null,
                "focus2: uppercase default key rejected (advisor cannot read it)");

            // Merge never downgrades below bundled, trims keep consumables.
            var older = KnowledgePack.BundledPack();
            older.Version = "0.9.0"; older.StampChecksum();
            var mergedNull = KnowledgePack.Merge(null, older);
            Eq("1.2.0", mergedNull.Version,
                "focus2: Merge(null, old) keeps bundled version");
            var local = KnowledgePack.BundledPack();
            var remote = KnowledgePack.BundledPack();
            for (int i = 0; i < KnowledgePack.MaxTemplateDefaults; i++)
            {
                local.TemplateDefaults["a" + i.ToString("D4")] = "x";
                remote.TemplateDefaults["b" + i.ToString("D4")] = "y";
            }
            var trimmed = KnowledgePack.Merge(local, remote);
            Check(trimmed.TemplateDefaults.ContainsKey("default.language") &&
                  trimmed.TemplateDefaults.ContainsKey("default.capacity") &&
                  trimmed.TemplateDefaults.ContainsKey("school.capacity"),
                "focus2: defaults trim keeps consumable defaults");

            // Mutated pack serializes to a parseable, verifiable pack.
            var mutated = KnowledgePack.BundledPack();
            mutated.Recipes[0].Template = "secret name!";
            mutated.TemplateDefaults["Bad Key"] = "x";
            mutated.StampChecksum();
            var reparsed = KnowledgePack.Parse(mutated.Serialize());
            Check(reparsed != null && reparsed.VerifyChecksum() &&
                  !mutated.Serialize().Contains("secret"),
                "focus2: mutated pack persists sanitized and verifiable");

            // Cache isolation + future-dated confidence.
            var cached = service.LoadCurrentPackCached();
            cached.TemplateDefaults["default.capacity"] = "999";
            Check(service.LoadCurrentPackCached()
                      .TemplateDefaults["default.capacity"] != "999",
                "focus2: mutating cached pack does not poison later builds");
            var now = DateTime.UtcNow;
            string future = now.AddDays(3650)
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            Check(RecipeAdvisor.ConfidenceOf(Recipe(3, 0, 0, future), now) <
                  RecipeAdvisor.ConfidenceOf(Recipe(3, 0), now),
                "focus2: future-dated evidence is discounted");

            Eq("fuel_station",
                RecipeMemory.FromSpec(Spec(true), "تانگ تیل", true, 0).Template,
                "focus2: Dari template name records as canonical template");
            Eq("", RecipeMemory.FromSpec(Spec(true), "secret name!", true, 0).Template,
                "focus2: unknown free-text template is dropped, not stored");

            RepoContract();
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static void RepoContract()
    {
        string root = null;
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && root == null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "knowledge",
                    "knowledge-pack.json")))
                root = dir.FullName;
            dir = dir.Parent;
        }
        if (root == null &&
            File.Exists(Path.Combine(Directory.GetCurrentDirectory(),
                "knowledge", "knowledge-pack.json")))
            root = Directory.GetCurrentDirectory();
        Check(root != null, "focus2: repo root located for contract tests");
        if (root == null) return;

        string form = File.ReadAllText(Path.Combine(root, ".github",
            "ISSUE_TEMPLATE", "recipe.yml"));
        Check(form.Contains("id: recipe") && form.Contains("required: true"),
            "focus2: recipe issue form exists for the share link");
        string packJson = File.ReadAllText(Path.Combine(root, "knowledge",
            "knowledge-pack.json"));
        var repoPack = KnowledgePack.Parse(packJson);
        Check(repoPack != null && repoPack.VerifyChecksum() &&
              repoPack.Checksum == KnowledgePack.BundledPack().Checksum,
            "focus2: repo knowledge pack matches bundled pack");
        string learning = File.ReadAllText(Path.Combine(root, "docs",
            "LEARNING.md"));
        Check(learning.Contains("recipe.yml") &&
              !learning.Contains("would double-count"),
            "focus2: LEARNING.md matches share form and idempotent merge");
    }

    // Lane round: kind/version whitelist, share-URL size, lock/save
    // honesty, strict load, import recency, cumulative outcome merge.
    private static void LaneRound()
    {
        // Kind/appVersion are whitelists: free slugs could carry a
        // transliterated name into exports and the public share issue.
        var named = Spec(true); named.Kind = "zarmina_ahmadi_shop";
        var namedRecipe = RecipeMemory.FromSpec(named, null, true, 0);
        Check(namedRecipe.Kind == "shop" &&
              !RecipeMemory.ExportAnonymized(namedRecipe).Contains("zarmina"),
            "lane: kind slug keeps only domain, never the name");
        var pureName = Spec(true); pureName.Kind = "zarmina_ahmadi";
        Eq("custom", RecipeMemory.FromSpec(pureName, null, true, 0).Kind,
            "lane: pure-name kind slug drops to custom");
        var bakery = Spec(true); bakery.Kind = "نانوایی";
        Eq("bakery", RecipeMemory.FromSpec(bakery, null, true, 0).Kind,
            "lane: Dari no-template domain keeps identity as bakery");
        var clothing = Spec(true); clothing.Kind = "لباس فروشی";
        Eq("clothing_shop",
            RecipeMemory.FromSpec(clothing, null, true, 0).Kind,
            "lane: Dari clothing domain keeps identity");
        Eq("", RecipeMemory.FromSpec(Spec(true), null, true, 0, 0,
                "secretname").AppVersion,
            "lane: free-text app version is dropped");
        Eq("0.1", RecipeMemory.FromSpec(Spec(true), null, true, 0, 0,
                "0.1").AppVersion,
            "lane: real app version survives");

        // Maximum-size recipe: share URL falls back instead of throwing
        // (net48 EscapeDataString limit) and stays within the cap.
        var huge = new BuildRecipe { Kind = "custom", Language = "fa" };
        for (int e = 0; e < 32; e++)
        {
            var entity = new RecipeEntityShape { Key = "entity_" + e };
            for (int f = 0; f < 64; f++)
                entity.Fields.Add(new RecipeFieldShape
                {
                    Key = "field_with_a_long_structural_name_" + f,
                    Type = "text"
                });
            huge.Entities.Add(entity);
        }
        string hugeUrl = RecipeMemory.GitHubIssueUrl(
            "ali-shortcuts/omnix", huge);
        Check(hugeUrl.Length <= 7000 &&
              Uri.UnescapeDataString(hugeUrl).Contains("attach the file"),
            "lane: oversized recipe share falls back within URL cap",
            hugeUrl.Length.ToString());

        // Cumulative outcome merge: newest copy wins outcome fields, a
        // pack seed's corrections=0 must not erase repair history.
        var localNew = Recipe(2, 1, 5, "2026-12-21T10:00:00Z");
        localNew.Verified = false;
        var packOld = Recipe(2, 0, 0, "2026-12-20T10:00:00Z");
        packOld.Verified = true;
        var pack = new KnowledgePack();
        pack.Recipes.Add(packOld);
        var mergedSources = RecipeAdvisor.MergeSources(
            new[] { localNew }, pack);
        Eq(5, mergedSources[0].Corrections,
            "lane: merge keeps newest corrections, not min");
        Check(!mergedSources[0].Verified,
            "lane: merge verified follows latest outcome, not OR");
        Eq(1, mergedSources[0].FailureCount,
            "lane: merge counts still take max");

        // Repeated-failure advice must not suggest its own template.
        var warning = RecipeAdvisor.AdviseForSpec(Spec(true), "grocery",
            new[] { Recipe(0, 2) }, null);
        Check(warning != null && warning.RepeatedFailure &&
              warning.SuggestedTemplate == null,
            "lane: repeated-failure advice suggests no template");

        // Confidence survives hand-mutated extreme counts.
        var extreme = Recipe(0, 0);
        extreme.SuccessCount = int.MaxValue;
        extreme.FailureCount = int.MaxValue;
        double confidence = RecipeAdvisor.ConfidenceOf(extreme);
        Check(confidence >= 0 && confidence <= 1 &&
              !RecipeAdvisor.IsProven(extreme),
            "lane: extreme counts cannot overflow confidence");

        // Version display/compare with build metadata.
        Eq("1.2", new KnowledgePack { Version = "1.2.0+build" }.DisplayVersion,
            "lane: display version strips build metadata");
        Eq(0, KnowledgePack.CompareVersions("1.2.0+build", "1.2.0"),
            "lane: build metadata does not order pack versions");

        // Junk shapes rejected at pack/import boundaries.
        Check(KnowledgePack.Parse(
                "{\"version\":\"2.0.0\",\"generatedUtc\":\"2026-12-21T00:00:00Z\"," +
                "\"recipes\":[{\"kind\":\"custom\",\"language\":\"fa\",\"entities\":[]}]}") == null,
            "lane: pack zero-entity recipe rejected");

        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-lane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var service = new LearningService(
                Path.Combine(dir, "pack.json"),
                Path.Combine(dir, "recipes.json"));
            Eq(-1, service.ImportRecipesJson(
                    "{\"schema\":\"omnix-recipes/1\",\"recipes\":[{\"entities\":[]}]}"),
                "lane: import zero-entity recipe rejected whole");

            // Unloaded store Record merges the file instead of wiping it.
            string path = Path.Combine(dir, "merge.json");
            var first = new RecipeStore(path); first.Load();
            first.Record(Spec(true), "shop", true, 0, 5, "0.1");
            var unloaded = new RecipeStore(path); // never Load()ed
            var other = Spec(true); other.Entities[0].Key = "orders";
            unloaded.Record(other, "shop", true, 0, 5, "0.1");
            var reopened = new RecipeStore(path); reopened.Load();
            Eq(2, reopened.Recipes.Count,
                "lane: unloaded store record does not wipe saved recipes");

            // Stale Save refuses instead of overwriting another process.
            string stalePath = Path.Combine(dir, "stale.json");
            var a = new RecipeStore(stalePath); a.Load();
            var b = new RecipeStore(stalePath); b.Load();
            a.Record(Spec(true), "shop", true, 0, 5, "0.1");
            Check(!b.Save() && b.LastError != null,
                "lane: stale save refused with error");
            var staleReopened = new RecipeStore(stalePath);
            staleReopened.Load();
            Eq(1, staleReopened.Recipes.Count,
                "lane: stale save did not overwrite recorded recipe");

            // Strict load: foreign schema / non-array / duplicate keys /
            // trailing content are corrupt (quarantined), not empty.
            foreach (string bad in new[]
                     {
                         "{\"schema\":\"foreign/9\",\"recipes\":[]}",
                         "{\"schema\":\"omnix-recipes/1\",\"recipes\":\"x\"}",
                         "{\"schema\":\"omnix-recipes/1\",\"schema\":\"omnix-recipes/1\",\"recipes\":[]}",
                         "{\"schema\":\"omnix-recipes/1\",\"recipes\":[]} garbage"
                     })
            {
                string badPath = Path.Combine(dir,
                    "bad-" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(badPath, bad);
                var badStore = new RecipeStore(badPath);
                Check(!badStore.Load() && badStore.Recipes.Count == 0,
                    "lane: non-recipes file loads as corrupt, not empty", bad);
                badStore.Record(Spec(true), "shop", true, 0, 5, "0.1");
                Check(File.Exists(badPath + ".corrupt.bak"),
                    "lane: non-recipes file quarantined before overwrite");
            }

            // Re-importing an unchanged export does not steal "latest".
            string mainPath = Path.Combine(dir, "main.json");
            var main = new RecipeStore(mainPath); main.Load();
            main.Record(Spec(true), "shop", true, 0, 5, "0.1",
                "2026-12-21T00:00:00Z");
            main.Record(other, "shop", true, 0, 5, "0.1",
                "2026-12-21T00:00:00Z");
            string soloPath = Path.Combine(dir, "solo.json");
            var solo = new RecipeStore(soloPath); solo.Load();
            solo.Record(Spec(true), "shop", true, 0, 5, "0.1",
                "2026-12-21T00:00:00Z");
            Eq(0, main.Import(solo.Recipes.ToList()),
                "lane: unchanged import reports zero");
            var mainService = new LearningService(
                Path.Combine(dir, "pack2.json"), mainPath);
            Eq("orders", mainService.LatestRecipe().Entities[0].Key,
                "lane: unchanged import does not steal latest recipe");

            // Import enriches metadata (kind/first-seen/corrections).
            var enriched = Recipe(1, 0, 3, "2026-12-22T00:00:00Z", "grocery");
            enriched.Kind = "bakery";
            enriched.FirstSeenUtc = "2026-12-01T00:00:00Z";
            Eq(1, solo.Import(new[] { enriched }),
                "lane: metadata-enriching import counts as changed");
            var soloRecipe = solo.Recipes[0];
            Check(soloRecipe.Kind == "bakery" &&
                  soloRecipe.Corrections == 3 &&
                  soloRecipe.FirstSeenUtc == "2026-12-01T00:00:00Z",
                "lane: import merges kind, corrections, first-seen");
            Eq(0, solo.Import(new[] { enriched }),
                "lane: enriched re-import is idempotent");

            // Pause flag present as a directory still fails closed.
            string pauseDir = Path.Combine(dir, "pause");
            Directory.CreateDirectory(pauseDir);
            Directory.CreateDirectory(
                Path.Combine(pauseDir, "learning-paused.txt"));
            var pausedService = new LearningService(
                Path.Combine(pauseDir, "pack.json"),
                Path.Combine(pauseDir, "recipes.json"));
            Check(pausedService.IsPaused,
                "lane: pause flag directory fails closed");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
