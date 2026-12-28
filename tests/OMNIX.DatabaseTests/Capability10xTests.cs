using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;

internal static class Capability10xTests
{
    public static void Run(Action<bool, string> check, Action<object, object, string> eq)
    {
        eq(134, CompositionPrimitives.All.Length, "cap10x: 134 primitives");
        eq(134, CompositionPrimitives.All.Select(p => p.Id).Distinct().Count(),
            "cap10x: primitive ids unique");
        // Triple wave: 30 -> 105 distinct workflows, so compositional
        // operations go 3,990 -> 13,965 (3.5x), and the canonical
        // (deduplicated effective entity set) count alone is 13,298,
        // above the 11,970 triple target even after dedupe.
        var workflows = CompositionCapabilityCatalog.WorkflowDefinitions;
        eq(105, CompositionCapabilityCatalog.WorkflowCount,
            "cap10x: 105 workflows");
        eq(105, workflows.Select(w => w.Id).Distinct().Count(),
            "cap10x: workflow ids unique");
        eq(105, workflows.Select(w => string.Join("+",
                w.Companions.OrderBy(c => c))).Distinct().Count(),
            "cap10x: workflow companion sets unique");
        var entityIds = new System.Collections.Generic.HashSet<string>(
            CompositionPrimitives.All.Where(p => p.IsEntity).Select(p => p.Id));
        check(workflows.All(w => w.Companions.All(entityIds.Contains) &&
                !string.IsNullOrWhiteSpace(w.Purpose) &&
                !string.IsNullOrWhiteSpace(w.Postcondition)),
            "cap10x: every workflow companion is a real entity primitive with purpose+postcondition");
        var ops = CompositionCapabilityCatalog.All();
        eq(13965, ops.Count, "cap10x: 13965 compositional operations");
        check(ops.Count >= 11970, "cap10x: at least triple the 3990 operations");
        check(ops.Count > 3230, "cap10x: >10x native 323 operations");
        eq(ops.Count, ops.Select(o => o.Id).Distinct().Count(),
            "cap10x: operation ids unique");
        eq(0, CompositionCapabilityCatalog.InfeasibleCount,
            "cap10x: no infeasible operations counted");
        // Canonical dedupe metadata: exactly one representative per
        // canonical key, duplicates point at it, canonical total is
        // reported honestly and still triples the old operation count.
        eq(13298, CompositionCapabilityCatalog.CanonicalCount,
            "cap10x: 13298 canonical operations after dedupe");
        check(CompositionCapabilityCatalog.CanonicalCount >= 11970,
            "cap10x: canonical count alone at least triples 3990");
        eq(667, CompositionCapabilityCatalog.DuplicateCount,
            "cap10x: 667 duplicate operation ids named as duplicates");
        eq(CompositionCapabilityCatalog.CanonicalCount,
            ops.Select(o => o.CanonicalKey).Distinct().Count(),
            "cap10x: canonical keys match canonical count");
        var byId = ops.ToDictionary(o => o.Id);
        check(ops.All(o => byId.ContainsKey(o.CanonicalOperationId) &&
                byId[o.CanonicalOperationId].IsCanonicalRepresentative &&
                byId[o.CanonicalOperationId].CanonicalKey == o.CanonicalKey &&
                o.IsCanonicalRepresentative == (o.CanonicalOperationId == o.Id)),
            "cap10x: every duplicate points at its canonical representative");
        check(ops.All(o => o.EffectiveCompose.Length >= 1 &&
                o.EffectiveCompose.Length <= 8 &&
                o.EffectiveCompose[0] == o.PrimitiveId &&
                o.CanonicalKey == string.Join("+",
                    o.EffectiveCompose.OrderBy(x => x)) &&
                o.Postconditions.Contains(
                    "main:" + o.PrimitiveId + " is the first entity") &&
                o.EffectiveCompose.All(e => o.Postconditions.Contains(
                    "entity:" + e + " sheet is built"))),
            "cap10x: effective compose, canonical key and postconditions agree for every operation");
        // Compile coverage (new coverage aggregated):
        // every workflow for a representative primitive, every
        // primitive for an old and a new workflow, and a deterministic
        // stride sample across the whole catalogue (stride 29 is
        // coprime with 105 workflows, so it cycles every workflow and
        // hits every primitive). Compile() itself verifies the
        // postconditions against the parsed spec. Compiling all
        // 13,965 was proven once out-of-suite (see
        // docs/CAPABILITY-10X.md); it is too slow for every CI run.
        int compiled = 0;
        string firstFailure = null;
        Action<CompositionCapabilityCatalog.Operation> compileOne = op =>
        {
            try
            {
                var plan = CompositionCapabilityCatalog.Compile(op.Id);
                if (plan.Stages.Count > 0) compiled++;
                else if (firstFailure == null) firstFailure = op.Id + " empty plan";
            }
            catch (Exception ex)
            {
                if (firstFailure == null)
                    firstFailure = op.Id + ": " + ex.Message;
            }
        };
        foreach (var op in ops.Where(o => o.PrimitiveId == "student"))
        {
            var plan = CompositionCapabilityCatalog.Compile(op.Id);
            check(plan.Stages.Count > 0, "cap10x: compiles " + op.Id);
        }
        foreach (var op in ops.Where(o => o.Workflow == "full_business"))
        {
            var plan = CompositionCapabilityCatalog.Compile(op.Id);
            check(plan.Stages.Count > 0,
                "cap10x: full_business compiles " + op.PrimitiveId);
        }
        foreach (var op in ops.Where(o => o.Workflow == "school_workflow"))
            compileOne(op);
        for (int i = 0; i < ops.Count; i += 29) compileOne(ops[i]);
        check(firstFailure == null,
            "cap10x: representative compiles all succeed" +
            (firstFailure == null ? "" : " first failure " + firstFailure));
        eq(133 + (ops.Count + 28) / 29, compiled,
            "cap10x: aggregated compile count exact");
        // Regression: employee + gov_employee share the کارمندان sheet;
        // composing gov_employee first used to fail duplicate-sheet
        // (17 catalogue operations), employee first already worked.
        var govFirst = CompositionCapabilityCatalog.Compile(
            "gov_employee.register_with_employee");
        var employeeFirst = CompositionCapabilityCatalog.Compile(
            "employee.gov_workflow");
        check(govFirst.Sheets.Contains("کارمندان") &&
              govFirst.Sheets.Contains("کارمندان دولتی") &&
              employeeFirst.Sheets.Contains("کارمندان") &&
              employeeFirst.Sheets.Contains("کارمندان دولتی"),
            "cap10x: employee+gov_employee sheets distinct in either order");
        string search = CompositionCapabilityCatalog.Search("student", 0);
        check(search.Contains("compositionalOperations=13965") &&
              search.Contains("canonicalOperations=13298") &&
              search.Contains("workflows=105"),
            "cap10x: catalog search reports exact totals");
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Capability10xTests).Assembly), null);
        eq(165, packs.Count, "cap10x: 165 bundled skill packs (55 tripled)");
        eq(165, packs.Select(p => p.Id).Distinct().Count(), "cap10x: skill ids unique");
        // Every pack is a real distinct domain/technique pack: Dari title,
        // fa+en triggers, concrete checks (incl. a FORBIDDEN), examples,
        // and instructions that are not another pack's text.
        check(packs.All(p => !string.IsNullOrWhiteSpace(p.TitleFa) &&
                p.TitleFa.Any(c => c >= 0x600 && c <= 0x6FF)),
            "cap10x: every skill has a Dari title");
        check(packs.All(p => p.Triggers.Any(x => x.Any(c => c >= 0x600 && c <= 0x6FF)) &&
                p.Triggers.Any(x => x.Any(c => c < 128 && char.IsLetter(c)))),
            "cap10x: every skill has fa+en triggers");
        check(packs.All(p => p.Checks.Length >= 3 &&
                p.Checks.Any(c => c.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0)),
            "cap10x: every skill has checks incl FORBIDDEN");
        check(packs.All(p => p.Examples.Length >= 1 && p.Instructions.Length > 400),
            "cap10x: every skill has examples and real instructions");
        eq(165, packs.Select(p => p.Instructions).Distinct().Count(),
            "cap10x: skill instructions all distinct, no padding copies");
        check(packs.GroupBy(p => p.Host).All(g => g.Count() >= 5),
            "cap10x: skills cover excel/word/powerpoint/any hosts");
        eq("model_no_native_tools", MonitorIntelligence.Diagnose("tool","call","runtime_failure","no valid tool call").RootCause, "cap10x: monitor root cause tools");
        eq("provider_slow_or_silent", MonitorIntelligence.Diagnose("provider","round","timeout","first_token").RootCause, "cap10x: monitor root cause timeout");
        var learned = MonitorIntelligence.LearnFromOutcomes(new[]{new[]{"request","complete","success","verified"},new[]{"tool","call","runtime_failure","tool_call"}});
        eq(1, learned["verified_success"], "cap10x: monitor learns success");
        eq(1, learned["model_no_native_tools"], "cap10x: monitor learns failure");
        // Training/knowledge corpus: 617 tripled to 1851 structured
        // records, embedded in the program, each with source +
        // expected skill/tool. No padding: ids/prompts distinct.
        string path = FindRepoFile("knowledge/excel-training-corpus.jsonl");
        check(path != null, "cap10x: knowledge corpus exists");
        if (path != null)
        {
            var lines = File.ReadAllLines(path).Where(l => l.Trim().Length > 0).ToArray();
            eq(19557, lines.Length, "cap10x: corpus 19557 records (1851 + collector 17706)");
            var kinds = new System.Collections.Generic.Dictionary<string,int>();
            var ids = new System.Collections.Generic.HashSet<string>();
            var prompts = new System.Collections.Generic.HashSet<string>();
            int examples = 0;
            var skillIds = new System.Collections.Generic.HashSet<string>(
                packs.Select(p => p.Id));
            foreach (string line in lines)
            {
                var row = JObject.Parse(line);
                string kind = (string)row["kind"];
                kinds[kind] = kinds.ContainsKey(kind) ? kinds[kind] + 1 : 1;
                if (kind == "function" && row["example"] != null &&
                    row["example"].Type != JTokenType.Null) examples++;
                ids.Add((string)row["id"]);
                prompts.Add((string)row["prompt_en"]);
                check(!string.IsNullOrWhiteSpace((string)row["source"]) &&
                      !string.IsNullOrWhiteSpace((string)row["prompt_fa"]) &&
                      !string.IsNullOrWhiteSpace((string)row["answer"]),
                    "cap10x: corpus record sourced with fa prompt+answer " + row["id"]);
                check(skillIds.Contains((string)row["expected_skill"]),
                    "cap10x: corpus expected_skill is a bundled pack " + row["id"]);
                check(!string.IsNullOrWhiteSpace((string)row["expected_tool"]),
                    "cap10x: corpus expected_tool present " + row["id"]);
            }
            eq(19557, ids.Count, "cap10x: corpus ids unique");
            eq(19557, prompts.Count, "cap10x: corpus prompts distinct, no padding");
            eq(521, kinds["function"], "cap10x: corpus 521 functions");
            eq(94, examples, "cap10x: corpus 94 worked function examples");
            eq(178, kinds["shortcut"], "cap10x: corpus 178 shortcuts");
            eq(30, kinds["technique"], "cap10x: corpus 30 techniques");
            eq(323, kinds["capability"], "cap10x: corpus 323 capability records");
            eq(134, kinds["primitive"], "cap10x: corpus 134 primitive records");
            eq(139, kinds["lexicon"], "cap10x: corpus 139 Dari lexicon records");
            eq(165, kinds["skill-routing"], "cap10x: corpus 165 skill-routing records");
            eq(65, kinds["template-entity"], "cap10x: corpus 65 template entities");
            eq(126, kinds["formula-recipe"], "cap10x: corpus 126 formula recipes");
            eq(74, kinds["word-technique"], "cap10x: corpus 74 Word techniques");
            eq(48, kinds["powerpoint-technique"], "cap10x: corpus 48 PowerPoint techniques");
            eq(61, kinds["excel-technique"], "cap10x: corpus 61 Excel techniques");
            eq(34, kinds["province"], "cap10x: corpus 34 provinces");
            eq(12, kinds["jalali-month"], "cap10x: corpus 12 Jalali months");
            eq(22, kinds["file-format"], "cap10x: corpus 22 file formats");
            eq(31, kinds["omnix-tool"], "cap10x: corpus 31 OMNIX tool records");
            check(new FileInfo(path).Length > 1000000, "cap10x: corpus real bytes");
        }
        // Embedded in the program and searchable at runtime.
        eq(19557, KnowledgeCorpus.Count, "cap10x: embedded corpus loads 19557");
        check(KnowledgeCorpus.Search("Excel", "SUMIFS", 0)
                .Contains("expected_skill") == false &&
              KnowledgeCorpus.Search("Excel", "SUMIFS", 0).Contains("skill="),
            "cap10x: corpus search returns skill/tool guidance");
        check(KnowledgeCorpus.Search("Word", "footnote", 0).Contains("matches="),
            "cap10x: corpus search host-filtered Word");
    }

    private static string FindRepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
