using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Lane-13 performance guards: the indexed/pruned matching paths must be
// behaviour-identical to the linear scans they replaced. No flaky timing
// asserts — equivalence tables plus one very generous complexity bound.
internal static class PerfLaneTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        NormalizeEquivalence();
        DetectEquivalence();
        LexiconEquivalence();
        TriggerEquivalence();
        TypoEquivalence();
        CompositionEquivalence();
        SliceCacheSafety();
        CompilerPlaceholderEquivalence();
        BugMonitorCacheSafety();
        GenerousComplexityBound();
    }

    private static void NormalizeEquivalence()
    {
        Eq("تانگ تیل", AfghanIntent.Normalize("  تانگ‌تیل!  "),
            "perf-lane: normalize ZWNJ + punctuation + trim");
        Eq("abc 123", AfghanIntent.Normalize("ABC ۱۲۳"),
            "perf-lane: normalize case + Persian digits");
        Eq("مکتوب", AfghanIntent.Normalize("مَکتوب"),
            "perf-lane: normalize drops diacritics");
        Eq("ی ک ه", AfghanIntent.Normalize("ي ك ة"),
            "perf-lane: normalize Arabic keyboard variants");
        Eq("", AfghanIntent.Normalize(" !!! "),
            "perf-lane: normalize punctuation-only to empty");
        Eq("a b", AfghanIntent.Normalize("a...b"),
            "perf-lane: normalize punctuation run collapses");
        Eq("a b c d", AfghanIntent.Normalize("a+b=c|d"),
            "perf-lane: normalize ascii symbols are separators");
        Eq("سلام دنیا", AfghanIntent.Normalize("سلام، دنیا؟"),
            "perf-lane: normalize Arabic punctuation separators");
        Eq("a1 b2", AfghanIntent.Normalize("A1 B2"),
            "perf-lane: normalize ascii alnum fast path");
    }

    private static void DetectEquivalence()
    {
        // Longest alias wins over a shorter generic one in same text.
        Eq("gold_shop",
            AfghanIntent.Detect("دکان طلا فروشی").Template,
            "perf-lane: detect longest alias wins (gold over shop)");
        Eq("fuel_station",
            AfghanIntent.Detect("تانگتیل").Template,
            "perf-lane: detect joined Dari (no space/ZWNJ)");
        Eq("fuel_station",
            AfghanIntent.Detect("a fuel station database").Template,
            "perf-lane: detect ascii phrase");
        // ASCII aliases are word-boundary matched: "gold" inside
        // "golden" must not detect gold_shop.
        Eq(null, AfghanIntent.Detect("golden retriever").Template,
            "perf-lane: detect ascii boundary (golden != gold)");
        Eq(null, AfghanIntent.Detect("please write a poem").Template,
            "perf-lane: detect no-hit");
        Eq(null, AfghanIntent.Detect("").Template,
            "perf-lane: detect empty");
        Eq(null, AfghanIntent.Detect("!!!").Template,
            "perf-lane: detect punctuation-only");
        // Every shipped alias still resolves through the index.
        int unresolved = 0;
        foreach (string alias in AfghanIntent.AllAliases)
        {
            var detected = AfghanIntent.Detect(alias);
            if (detected.MatchedAlias == null) unresolved++;
            string viaIndex = AfghanIntent.TemplateForAlias(alias);
            if (viaIndex != null && detected.Template != viaIndex &&
                AfghanIntent.Detect(alias).Template == null)
                unresolved++;
        }
        Eq(0, unresolved, "perf-lane: every alias detects via index");
        Eq("fuel_station", AfghanIntent.ResolveTemplateName("tang tel"),
            "perf-lane: resolve specific alias via index");
        Eq(null, AfghanIntent.ResolveTemplateName("gold"),
            "perf-lane: resolve generic latin still ambiguous");
        string replacement;
        Eq("رستوران",
            AfghanIntent.ForbiddenTermIn("دیتابیس رستوران", out replacement),
            "perf-lane: forbidden term via pre-normalized table");
        Eq("رستورانت", replacement, "perf-lane: forbidden replacement");
        Eq(null, AfghanIntent.ForbiddenTermIn("رستورانت", out replacement),
            "perf-lane: correct term not flagged");
    }

    private static void LexiconEquivalence()
    {
        Eq("منظوری", DariLexicon.NormalizeHeading("منظوری"),
            "perf-lane: canonical heading wins over variant");
        Eq("تذکره", DariLexicon.NormalizeHeading("شناسنامه"),
            "perf-lane: variant maps to canonical");
        Eq("تانگ تیل", DariLexicon.NormalizeHeading("بنزین فروشی"),
            "perf-lane: forbidden substitute maps to Dari");
        Eq(null, DariLexicon.NormalizeHeading("xyzzy"),
            "perf-lane: unknown heading null");
        Eq(null, DariLexicon.NormalizeHeading(null),
            "perf-lane: null heading null");
        Check(DariLexicon.Find("معاش") != null &&
              DariLexicon.Find("معاش").English == "salary",
            "perf-lane: lexicon Find via index");
        Eq(null, DariLexicon.Find(null), "perf-lane: lexicon Find null");
        Eq(null, DariLexicon.Find("nope"), "perf-lane: lexicon Find miss");
        // Every canonical/variant round-trips through the index.
        int bad = 0;
        foreach (var entry in DariLexicon.Entries)
        {
            if (DariLexicon.NormalizeHeading(entry.Canonical) != entry.Canonical)
                bad++;
        }
        Eq(0, bad, "perf-lane: every canonical heading round-trips");
    }

    private static void TriggerEquivalence()
    {
        Func<string, string, bool> m = (trigger, request) =>
            SkillSelector.TriggerMatches(trigger,
                SkillSelector.NormalizeText(request));
        Check(m("table", "make a table"), "perf-lane: trigger plain");
        Check(m("table", "make tables"), "perf-lane: trigger plural s");
        Check(m("box", "two boxes"), "perf-lane: trigger plural es");
        Check(!m("table", "tableau"), "perf-lane: trigger right boundary");
        Check(!m("table", "atable"), "perf-lane: trigger left boundary");
        Check(!m("sum", "summary"), "perf-lane: trigger sum != summary");
        Check(m("fuel station", "the fuel station db"),
            "perf-lane: trigger ascii phrase");
        Check(!m("fuel station", "fuel stationsx"),
            "perf-lane: trigger phrase boundary");
        Check(m("صورت جلسه", "صورتجلسه بنویس"),
            "perf-lane: trigger Persian joined");
        Check(m("صورتجلسه", "صورت جلسه بنویس"),
            "perf-lane: trigger Persian spaced");
        Check(!m("database", "data base"),
            "perf-lane: trigger ascii joined does not match");
        Check(m("c++", "learn c++ today"),
            "perf-lane: trigger punctuation literal");
        Check(!m("", "anything"), "perf-lane: trigger empty");
        Check(!m("table", ""), "perf-lane: trigger empty request");
    }

    private static SkillPack Pack(string id, params string[] triggers)
    {
        return new SkillPack
        {
            Id = id,
            Version = "0.1",
            Host = SkillHost.Excel,
            TitleEn = id,
            Triggers = triggers,
            TaskTypes = new string[0],
            Instructions = "Do the thing.\nCheck the thing.",
            Checks = new[] { "thing done" },
            Examples = new string[0]
        };
    }

    private static void TypoEquivalence()
    {
        var packs = new List<SkillPack> { Pack("excel-database", "database", "table") };
        Check(SkillSelector.SemanticSelect(packs, SkillHost.Excel, "databse") != null,
            "perf-lane: typo one deletion selects");
        Check(SkillSelector.SemanticSelect(packs, SkillHost.Excel, "databxse") != null,
            "perf-lane: typo one substitution selects");
        Check(SkillSelector.SemanticSelect(packs, SkillHost.Excel, "database") == null,
            "perf-lane: typo exact token is not a typo match");
        Check(SkillSelector.SemanticSelect(packs, SkillHost.Excel, "txxle") == null,
            "perf-lane: typo two substitutions on short trigger rejected");
        Check(SkillSelector.SemanticSelect(packs, SkillHost.Excel, "databxxe") != null,
            "perf-lane: typo two substitutions on long trigger selects");
        Check(SkillSelector.SemanticSelect(packs, SkillHost.Excel, "zzzzzz") == null,
            "perf-lane: typo unrelated token rejected");
    }

    private static void CompositionEquivalence()
    {
        var first = CompositionPrimitives.Select(
            "دکان فروش اجناس با قرض مشتری و موجودی انبار")
            .Select(p => p.Id).ToList();
        var second = CompositionPrimitives.Select(
            "دکان فروش اجناس با قرض مشتری و موجودی انبار")
            .Select(p => p.Id).ToList();
        Check(first.Count > 0 && first.SequenceEqual(second),
            "perf-lane: composition select deterministic via automaton",
            string.Join(",", first));
        Check(CompositionPrimitives.ById("customer") != null &&
              CompositionPrimitives.ById("CUSTOMER") != null &&
              CompositionPrimitives.ById("gov-employee") != null &&
              CompositionPrimitives.ById("nope") == null &&
              CompositionPrimitives.ById(null) == null,
            "perf-lane: composition ById via index");
        // ASCII keyword boundaries survive the automaton path:
        // "sale" inside "salesman" must not score the sale primitive
        // on that word alone.
        var boundary = CompositionPrimitives.Select("salesman")
            .Select(p => p.Id).ToList();
        Check(!boundary.Contains("sale"),
            "perf-lane: composition ascii boundary (salesman != sale)",
            string.Join(",", boundary));
    }

    private static void SliceCacheSafety()
    {
        var pack = Pack("excel-database", "database");
        pack.Instructions = string.Join("\n",
            Enumerable.Range(0, 60).Select(i =>
                "Rule " + i + " database table formula check line with enough text"));
        pack.Examples = new[] { "database example one", "other example" };
        pack.References["ref"] = string.Join("\n",
            Enumerable.Range(0, 30).Select(i =>
                "reference database line number " + i + " with text"));
        string first = SkillGate.RenderSlice(pack, "database", false);
        string second = SkillGate.RenderSlice(pack, "database", false);
        Eq(first, second, "perf-lane: slice render deterministic with caches");
        Check(first.Length <= SkillGate.MaxSliceChars,
            "perf-lane: slice within cap");
        // A truncating render must not corrupt the cached lines: the
        // next full render still equals the first.
        string small = SkillGate.RenderSlice(pack, "database", false, 400);
        Check(small.Length <= 400, "perf-lane: slice small budget cap");
        Eq(first, SkillGate.RenderSlice(pack, "database", false),
            "perf-lane: slice cache uncorrupted by truncation");
    }

    private static void CompilerPlaceholderEquivalence()
    {
        var spec = new DatabaseSpec { Title = "t", Language = "en", Capacity = 200 };
        var entity = new DbEntity { Key = "items", Sheet = "Items", Title = "Items" };
        entity.Fields.Add(new DbField { Key = "id", Label = "Id", Type = "id" });
        entity.Fields.Add(new DbField { Key = "qty", Label = "Qty", Type = "number" });
        entity.Fields.Add(new DbField { Key = "rate", Label = "Rate", Type = "number" });
        var formula = new DbField
        {
            Key = "total", Label = "Total", Type = "formula",
            Formula = "{qty}*{rate}+{qty}"
        };
        entity.Fields.Add(formula);
        spec.Entities.Add(entity);
        string excel = DatabaseCompiler.FormulaFor(spec, entity, formula, 5, 204);
        Check(excel.Contains("$B5") && excel.Contains("$C5"),
            "perf-lane: formula placeholders map to columns", excel);
        // Non-placeholder braces pass through untouched.
        formula.Formula = "{Qty}+{qty}";
        string odd = DatabaseCompiler.FormulaFor(spec, entity, formula, 5, 204);
        Check(odd.Contains("{Qty}") && odd.Contains("$B5"),
            "perf-lane: non-placeholder braces untouched", odd);
        double value;
        var row = new JObject { ["qty"] = 3, ["rate"] = 4 };
        formula.Formula = "{qty}*{rate}+{qty}";
        Check(DatabaseCompiler.TryEvaluateFormula(spec, entity, formula, row, out value) &&
              value == 15,
            "perf-lane: formula evaluation with repeated placeholder");
    }

    private static void BugMonitorCacheSafety()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-perf-bug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Check(BugMonitor.RecordEvent("info", "general", "perf_lane_one",
                    "first event", null, "Excel", "16.0", null, true),
                "perf-lane: bug record one");
            // Info events coalesce (startup lane): flush before reading
            // the file the way shutdown/export would.
            BugMonitor.FlushPending();
            // Simulate another Office host appending to the same file:
            // the stamp-validated cache must not serve the stale doc.
            string path = BugMonitor.BugFilePath;
            var doc = JObject.Parse(File.ReadAllText(path));
            var events = (JArray)doc["events"];
            var external = (JObject)events[0].DeepClone();
            external["id"] = "external-host-event";
            external["operation"] = "external_host_op";
            external["fingerprint"] = "externalfingerprint";
            events.Add(external);
            File.WriteAllText(path, doc.ToString());
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            Check(BugMonitor.RecordEvent("info", "general", "perf_lane_two",
                    "second event", null, "Excel", "16.0", null, true),
                "perf-lane: bug record two after external write");
            BugMonitor.FlushPending();
            var after = JObject.Parse(File.ReadAllText(path));
            var ops = ((JArray)after["events"])
                .Select(e => (string)e["operation"]).ToList();
            Check(ops.Contains("perf_lane_one") &&
                  ops.Contains("external_host_op") &&
                  ops.Contains("perf_lane_two"),
                "perf-lane: external host event preserved (cache stamp)",
                string.Join(",", ops));
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void GenerousComplexityBound()
    {
        // Pathological-regression tripwire only: the indexed paths run
        // this in well under a second on a slow shared CPU; the bound is
        // deliberately ~50x that so it cannot flake.
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(SkillLoader).Assembly), null);
        string request = "یک دیتابیس برای تانگ تیل بساز با فروش و موجودی";
        var sw = Stopwatch.StartNew();
        int sink = 0;
        for (int i = 0; i < 200; i++)
        {
            sink += (AfghanIntent.Detect(request).Template ?? "").Length;
            sink += SkillSelector.Select(packs, SkillHost.Excel, request).Count;
            sink += CompositionPrimitives.Select(request).Count;
            if (packs.Count > 0)
                sink += SkillGate.RenderSlice(packs[0], request, true).Length;
        }
        sw.Stop();
        Check(sink > 0 && sw.ElapsedMilliseconds < 30000,
            "perf-lane: request path complexity bound",
            sw.ElapsedMilliseconds + "ms");
    }
}
