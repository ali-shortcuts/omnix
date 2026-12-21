using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Deep learning round (v0.1): evidence confidence, idempotent merges,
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
}
