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
        RunPart(check, eq, 0, 1);
    }

    // CI sharding: this group alone is 63,363 checks
    // (21,022 corpus records x3 + catalogue compiles),
    // so modulo-by-group sharding put ~71% of all
    // checks in one shard and it timed out while the other
    // seven passed. RunPart slices the per-record and compile
    // work by index % parts; part 0 also carries the aggregate
    // assertions. Every check still runs exactly once across
    // the parts (full suite = parts 0..7 in sequence), so the
    // total count is unchanged.
    public static void RunPart(Action<bool, string> check,
        Action<object, object, string> eq, int part, int parts)
    {
        bool head = part == 0;
        // Aggregate assertions run in part 0 only; other parts
        // still compute the same values where slicing needs them.
        Action<bool, string> hcheck = head ? check
            : (Action<bool, string>)((ok, name) => { });
        Action<object, object, string> heq = head ? eq
            : (Action<object, object, string>)((a, b, name) => { });
        heq(134, CompositionPrimitives.All.Length, "cap10x: 134 primitives");
        heq(134, CompositionPrimitives.All.Select(p => p.Id).Distinct().Count(),
            "cap10x: primitive ids unique");
        // Triple wave: 30 -> 105 distinct workflows, so compositional
        // operations go 3,990 -> 13,965 (3.5x), and the canonical
        // (deduplicated effective entity set) count alone is 13,298,
        // above the 11,970 triple target even after dedupe.
        var workflows = CompositionCapabilityCatalog.WorkflowDefinitions;
        heq(105, CompositionCapabilityCatalog.WorkflowCount,
            "cap10x: 105 workflows");
        heq(105, workflows.Select(w => w.Id).Distinct().Count(),
            "cap10x: workflow ids unique");
        heq(105, workflows.Select(w => string.Join("+",
                w.Companions.OrderBy(c => c))).Distinct().Count(),
            "cap10x: workflow companion sets unique");
        var entityIds = new System.Collections.Generic.HashSet<string>(
            CompositionPrimitives.All.Where(p => p.IsEntity).Select(p => p.Id));
        hcheck(workflows.All(w => w.Companions.All(entityIds.Contains) &&
                !string.IsNullOrWhiteSpace(w.Purpose) &&
                !string.IsNullOrWhiteSpace(w.Postcondition)),
            "cap10x: every workflow companion is a real entity primitive with purpose+postcondition");
        var ops = CompositionCapabilityCatalog.All();
        heq(13965, ops.Count, "cap10x: 13965 compositional operations");
        hcheck(ops.Count >= 11970, "cap10x: at least triple the 3990 operations");
        hcheck(ops.Count > 3250, "cap10x: >10x native 325 operations");
        heq(ops.Count, ops.Select(o => o.Id).Distinct().Count(),
            "cap10x: operation ids unique");
        heq(0, CompositionCapabilityCatalog.InfeasibleCount,
            "cap10x: no infeasible operations counted");
        // Canonical dedupe metadata: exactly one representative per
        // canonical key, duplicates point at it, canonical total is
        // reported honestly and still triples the old operation count.
        heq(13298, CompositionCapabilityCatalog.CanonicalCount,
            "cap10x: 13298 canonical operations after dedupe");
        hcheck(CompositionCapabilityCatalog.CanonicalCount >= 11970,
            "cap10x: canonical count alone at least triples 3990");
        heq(667, CompositionCapabilityCatalog.DuplicateCount,
            "cap10x: 667 duplicate operation ids named as duplicates");
        heq(CompositionCapabilityCatalog.CanonicalCount,
            ops.Select(o => o.CanonicalKey).Distinct().Count(),
            "cap10x: canonical keys match canonical count");
        var byId = ops.ToDictionary(o => o.Id);
        hcheck(ops.All(o => byId.ContainsKey(o.CanonicalOperationId) &&
                byId[o.CanonicalOperationId].IsCanonicalRepresentative &&
                byId[o.CanonicalOperationId].CanonicalKey == o.CanonicalKey &&
                o.IsCanonicalRepresentative == (o.CanonicalOperationId == o.Id)),
            "cap10x: every duplicate points at its canonical representative");
        hcheck(ops.All(o => o.EffectiveCompose.Length >= 1 &&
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
        var studentOps = ops.Where(o => o.PrimitiveId == "student").ToList();
        for (int i = 0; i < studentOps.Count; i++)
        {
            if (i % parts != part) continue;
            var plan = CompositionCapabilityCatalog.Compile(studentOps[i].Id);
            check(plan.Stages.Count > 0, "cap10x: compiles " + studentOps[i].Id);
        }
        var businessOps = ops.Where(o => o.Workflow == "full_business").ToList();
        for (int i = 0; i < businessOps.Count; i++)
        {
            if (i % parts != part) continue;
            var plan = CompositionCapabilityCatalog.Compile(businessOps[i].Id);
            check(plan.Stages.Count > 0,
                "cap10x: full_business compiles " + businessOps[i].PrimitiveId);
        }
        var schoolOps = ops.Where(o => o.Workflow == "school_workflow").ToList();
        int aggregatedJobs = schoolOps.Count + (ops.Count + 28) / 29;
        int sliceJobs = 0;
        for (int i = 0; i < schoolOps.Count; i++)
            if (i % parts == part) { sliceJobs++; compileOne(schoolOps[i]); }
        int strideIndex = 0;
        for (int i = 0; i < ops.Count; i += 29, strideIndex++)
            if (strideIndex % parts == part) { sliceJobs++; compileOne(ops[i]); }
        // Aggregate checks stay in part 0 (count unchanged);
        // a compile failure in another part throws instead of
        // passing silently.
        if (!head && firstFailure != null)
            throw new InvalidOperationException(
                "cap10x: representative compile failed in part " +
                part + ": " + firstFailure);
        hcheck(firstFailure == null,
            "cap10x: representative compiles all succeed" +
            (firstFailure == null ? "" : " first failure " + firstFailure));
        // compiled - sliceJobs is 0 exactly when every compile
        // in this part produced a plan, so this is the original
        // exact-count assertion, slice-aware.
        heq(133 + (ops.Count + 28) / 29,
            aggregatedJobs + (compiled - sliceJobs),
            "cap10x: aggregated compile count exact");
        // Regression: employee + gov_employee share the کارمندان sheet;
        // composing gov_employee first used to fail duplicate-sheet
        // (17 catalogue operations), employee first already worked.
        var govFirst = CompositionCapabilityCatalog.Compile(
            "gov_employee.register_with_employee");
        var employeeFirst = CompositionCapabilityCatalog.Compile(
            "employee.gov_workflow");
        hcheck(govFirst.Sheets.Contains("کارمندان") &&
              govFirst.Sheets.Contains("کارمندان دولتی") &&
              employeeFirst.Sheets.Contains("کارمندان") &&
              employeeFirst.Sheets.Contains("کارمندان دولتی"),
            "cap10x: employee+gov_employee sheets distinct in either order");
        string search = CompositionCapabilityCatalog.Search("student", 0);
        hcheck(search.Contains("compositionalOperations=13965") &&
              search.Contains("canonicalOperations=13298") &&
              search.Contains("workflows=105"),
            "cap10x: catalog search reports exact totals");
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(Capability10xTests).Assembly), null);
        heq(165, packs.Count, "cap10x: 165 bundled skill packs (55 tripled)");
        heq(165, packs.Select(p => p.Id).Distinct().Count(), "cap10x: skill ids unique");
        // Every pack is a real distinct domain/technique pack: Dari title,
        // fa+en triggers, concrete checks (incl. a FORBIDDEN), examples,
        // and instructions that are not another pack's text.
        hcheck(packs.All(p => !string.IsNullOrWhiteSpace(p.TitleFa) &&
                p.TitleFa.Any(c => c >= 0x600 && c <= 0x6FF)),
            "cap10x: every skill has a Dari title");
        hcheck(packs.All(p => p.Triggers.Any(x => x.Any(c => c >= 0x600 && c <= 0x6FF)) &&
                p.Triggers.Any(x => x.Any(c => c < 128 && char.IsLetter(c)))),
            "cap10x: every skill has fa+en triggers");
        hcheck(packs.All(p => p.Checks.Length >= 3 &&
                p.Checks.Any(c => c.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0)),
            "cap10x: every skill has checks incl FORBIDDEN");
        hcheck(packs.All(p => p.Examples.Length >= 1 && p.Instructions.Length > 400),
            "cap10x: every skill has examples and real instructions");
        heq(165, packs.Select(p => p.Instructions).Distinct().Count(),
            "cap10x: skill instructions all distinct, no padding copies");
        hcheck(packs.GroupBy(p => p.Host).All(g => g.Count() >= 5),
            "cap10x: skills cover excel/word/powerpoint/any hosts");
        heq("model_no_native_tools", MonitorIntelligence.Diagnose("tool","call","runtime_failure","no valid tool call").RootCause, "cap10x: monitor root cause tools");
        heq("provider_slow_or_silent", MonitorIntelligence.Diagnose("provider","round","timeout","first_token").RootCause, "cap10x: monitor root cause timeout");
        var learned = MonitorIntelligence.LearnFromOutcomes(new[]{new[]{"request","complete","success","verified"},new[]{"tool","call","runtime_failure","tool_call"}});
        heq(1, learned["verified_success"], "cap10x: monitor learns success");
        heq(1, learned["model_no_native_tools"], "cap10x: monitor learns failure");
        // Training/knowledge corpus: 1852 base structured
        // records, embedded in the program, each with source +
        // expected skill/tool. No padding: ids/prompts distinct.
        string path = FindRepoFile(
            "knowledge/corpus/excel-training-corpus.part01.jsonl");
        hcheck(path != null, "cap10x: knowledge corpus exists");
        if (path != null)
        {
            string corpusDir = Path.GetDirectoryName(path);
            var lines = Enumerable.Range(1, 8)
                .SelectMany(i => File.ReadAllLines(Path.Combine(corpusDir,
                    "excel-training-corpus.part" + i.ToString("00") +
                    ".jsonl")))
                .Where(l => l.Trim().Length > 0).ToArray();
            heq(21022, lines.Length, "cap10x: corpus 21022 records (1852 + catalogue 1464 + collector 17706)");
            var kinds = new System.Collections.Generic.Dictionary<string,int>();
            var ids = new System.Collections.Generic.HashSet<string>();
            var prompts = new System.Collections.Generic.HashSet<string>();
            int examples = 0;
            var skillIds = new System.Collections.Generic.HashSet<string>(
                packs.Select(p => p.Id));
            for (int li = 0; li < lines.Length; li++)
            {
                bool mine = li % parts == part;
                // Part 0 parses every record for the aggregate
                // counts below; other parts parse only their
                // slice. Per-record checks run exactly once
                // across parts.
                if (!head && !mine) continue;
                var row = JObject.Parse(lines[li]);
                if (head)
                {
                    string kind = (string)row["kind"];
                    kinds[kind] = kinds.ContainsKey(kind) ? kinds[kind] + 1 : 1;
                    if (kind == "function" && row["example"] != null &&
                        row["example"].Type != JTokenType.Null) examples++;
                    ids.Add((string)row["id"]);
                    prompts.Add((string)row["prompt_en"]);
                }
                if (!mine) continue;
                check(!string.IsNullOrWhiteSpace((string)row["source"]) &&
                      !string.IsNullOrWhiteSpace((string)row["prompt_fa"]) &&
                      !string.IsNullOrWhiteSpace((string)row["answer"]),
                    "cap10x: corpus record sourced with fa prompt+answer " + row["id"]);
                check(skillIds.Contains((string)row["expected_skill"]),
                    "cap10x: corpus expected_skill is a bundled pack " + row["id"]);
                check(!string.IsNullOrWhiteSpace((string)row["expected_tool"]),
                    "cap10x: corpus expected_tool present " + row["id"]);
            }
            if (head)
            {
            heq(21022, ids.Count, "cap10x: corpus ids unique");
            heq(21022, prompts.Count, "cap10x: corpus prompts distinct, no padding");
            heq(521, kinds["function"], "cap10x: corpus 521 functions");
            heq(94, examples, "cap10x: corpus 94 worked function examples");
            heq(178, kinds["shortcut"], "cap10x: corpus 178 shortcuts");
            heq(30, kinds["technique"], "cap10x: corpus 30 techniques");
            heq(324, kinds["capability"], "cap10x: corpus 324 capability records (validation.batch is compiled-stage internal, not a corpus record)");
            hcheck(lines.Any(l => l.Contains("\"capability\": \"page.setup\"")),
                "cap10x: corpus teaches page.setup (324th capability)");
            heq(134, kinds["primitive"], "cap10x: corpus 134 primitive records");
            heq(139, kinds["lexicon"], "cap10x: corpus 139 Dari lexicon records");
            heq(165, kinds["skill-routing"], "cap10x: corpus 165 skill-routing records");
            heq(65, kinds["template-entity"], "cap10x: corpus 65 template entities");
            heq(126, kinds["formula-recipe"], "cap10x: corpus 126 formula recipes");
            heq(74, kinds["word-technique"], "cap10x: corpus 74 Word techniques");
            heq(48, kinds["powerpoint-technique"], "cap10x: corpus 48 PowerPoint techniques");
            heq(61, kinds["excel-technique"], "cap10x: corpus 61 Excel techniques");
            heq(34, kinds["province"], "cap10x: corpus 34 provinces");
            heq(12, kinds["jalali-month"], "cap10x: corpus 12 Jalali months");
            heq(22, kinds["file-format"], "cap10x: corpus 22 file formats");
            heq(31, kinds["omnix-tool"], "cap10x: corpus 31 OMNIX tool records");
            hcheck(new FileInfo(path).Length > 1000000, "cap10x: corpus real bytes");
            }
        }
        // Embedded in the program and searchable at runtime.
        // Head only: evaluating Search in every part would build
        // the 21,022-record search index in every shard.
        if (head)
        {
            heq(21022, KnowledgeCorpus.Count, "cap10x: embedded corpus loads 21022");
            hcheck(KnowledgeCorpus.Search("Excel", "SUMIFS", 0)
                    .Contains("expected_skill") == false &&
                  KnowledgeCorpus.Search("Excel", "SUMIFS", 0).Contains("skill="),
                "cap10x: corpus search returns skill/tool guidance");
            hcheck(KnowledgeCorpus.Search("Word", "footnote", 0).Contains("matches="),
                "cap10x: corpus search host-filtered Word");
        }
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
