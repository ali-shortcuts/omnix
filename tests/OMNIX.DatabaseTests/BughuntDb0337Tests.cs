using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 4d18c71, cycle
// 2026-12-24 03:37 Kabul). Baseline suite was red and crashing:
// object-typed field "type" crashed the spec parser, the 2013
// function catalogue lacked LEN/MID/LEFT/VALUE the compiler itself
// emits (every template read not-2013-safe), auto summary metrics
// were uncapped (52 rows died in the 50-row stage guard), and the
// bundled knowledge pack had drifted from knowledge/knowledge-pack.json.
// Plus: failing build stages emitted no end particle, gov payroll
// intent lost to attendance, Jalali validation accepted 14e2/+7,
// pharmacy/grocery stock dimensions were not required.
internal static class BughuntDb0337Tests
{
    private static Action<bool, string, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static string TemplateReader(string fileName)
    {
        using (var stream = typeof(BughuntDb0337Tests).Assembly
                   .GetManifestResourceStream("OMNIX.Agent." + fileName))
        {
            if (stream == null) throw new InvalidOperationException("missing " + fileName);
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
    }

    private static DatabaseSpec Load(string name)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, new JObject(), out errors, TemplateReader);
        Check(spec != null, "bughunt-db0337: template loads " + name,
            string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        ParserCrash();
        FunctionCatalogue2013();
        AutoSummaryCap();
        StageFailureParticles();
        AfghanFindings();
        HunterFindings();
    }

    // ---- 1. non-string field type: repair hint, never a crash ----
    private static void ParserCrash()
    {
        foreach (string badType in new[]
                 { "{\"t\":\"text\"}", "[\"text\"]", "42", "true" })
        {
            List<string> errors;
            var spec = DatabaseSpecParser.Parse(
                "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
                "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\",\"fields\":[" +
                "{\"key\":\"name\",\"label\":\"Name\",\"type\":" + badType + "}]}]}",
                out errors);
            Check(spec == null && errors.Count > 0,
                "bughunt-db0337: non-string field type rejected, no crash: " + badType,
                string.Join("; ", errors));
        }
    }

    // ---- 2. 2013 catalogue knows the functions the compiler emits ----
    private static void FunctionCatalogue2013()
    {
        foreach (string fn in new[] { "LEN", "MID", "LEFT", "RIGHT", "VALUE" })
            Check(OfficeCompatibility.FunctionAvailable(fn, 15),
                "bughunt-db0337: " + fn + " available in Office 2013");
        Check(!OfficeCompatibility.FunctionAvailable("XLOOKUP", 15),
            "bughunt-db0337: XLOOKUP still refused for 2013");
        // Every template's compiled formulas are 2013-safe.
        foreach (string name in DatabaseTemplates.Names)
        {
            var spec = Load(name);
            if (spec == null) continue;
            var plan = DatabaseCompiler.Compile(spec);
            bool allOk = true;
            string bad = null;
            foreach (var stage in plan.Stages)
            {
                string args = stage.Args.ToString(Newtonsoft.Json.Formatting.None);
                foreach (System.Text.RegularExpressions.Match m in
                    System.Text.RegularExpressions.Regex.Matches(args,
                        "=([A-Z][A-Z0-9]*(\\([^=]*?\\))?)"))
                    if (!FormulaCatalog.IsCompatibleWith(
                            m.Value, FormulaCatalog.MinOfficeMajor))
                    { allOk = false; bad = m.Value; }
            }
            Check(allOk, "bughunt-db0337: template formulas 2013-safe: " + name, bad);
        }
    }

    // ---- 3. auto summary metrics capped; counts survive ----
    private static void AutoSummaryCap()
    {
        // Eight entities with several totals each: auto metrics used
        // to exceed the 50-row create_data_table bound and Compile
        // threw instead of building.
        var entities = new JArray();
        for (int e = 0; e < 8; e++)
        {
            var fields = new JArray
            {
                new JObject { ["key"] = "name", ["label"] = "Name " + e,
                    ["type"] = "text", ["required"] = true }
            };
            for (int f = 0; f < 6; f++)
                fields.Add(new JObject
                {
                    ["key"] = "amount_" + f, ["label"] = "Amount " + e + "-" + f,
                    ["type"] = "money", ["total"] = true
                });
            entities.Add(new JObject
            {
                ["key"] = "entity_" + e, ["sheet"] = "Sheet " + e,
                ["title"] = "Sheet " + e, ["fields"] = fields
            });
        }
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(new JObject
        {
            ["title"] = "Big", ["language"] = "en", ["entities"] = entities
        }, errors = new List<string>());
        Check(spec != null, "bughunt-db0337: big spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        Check(spec.Summary.Metrics.Count <= DatabaseSpecParser.MaxMetrics,
            "bughunt-db0337: auto summary metrics capped at MaxMetrics",
            spec.Summary.Metrics.Count.ToString());
        Check(spec.Summary.Metrics.Count(m => m.Aggregate == "count") == 8,
            "bughunt-db0337: every entity keeps its count metric");
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        Check(summary != null &&
              ((JArray)summary.Args["rows"]).Count <= 50,
            "bughunt-db0337: summary stage within 50-row bound");
    }

    // ---- 4. failing stages emit an end particle with outcome ----
    private static CompiledStage Stage(string id)
    {
        return new CompiledStage
        {
            Id = id, Tool = "format_range", Description = id,
            Args = new JObject()
        };
    }

    private static void StageFailureParticles()
    {
        // Apply failure.
        var ends = new List<string>();
        var failed = new StageRunner
        {
            Apply = stage => { throw new InvalidOperationException("COM busy"); },
            OnStageEnd = (stage, ms, outcome) =>
                ends.Add(stage.Id + ":" + outcome + ":" + (ms >= 0))
        }.RunAsync(new List<CompiledStage> { Stage("s-apply") })
            .GetAwaiter().GetResult();
        Check(failed.Outcome == StageRunOutcome.ApplyFailed &&
              ends.Count == 1 && ends[0] == "s-apply:apply_failed:True",
            "bughunt-db0337: apply-failed stage emits end particle",
            string.Join(",", ends));
        // Rejection before write.
        ends.Clear();
        var rejected = new StageRunner
        {
            BeforeWrite = stage => "plan mismatch",
            Apply = stage => { },
            OnStageEnd = (stage, ms, outcome) => ends.Add(outcome)
        }.RunAsync(new List<CompiledStage> { Stage("s-rej") })
            .GetAwaiter().GetResult();
        Check(rejected.Outcome == StageRunOutcome.Rejected &&
              ends.Count == 1 && ends[0] == "rejected",
            "bughunt-db0337: rejected stage emits end particle",
            string.Join(",", ends));
        // Stop during apply.
        ends.Clear();
        var stopped = new StageRunner
        {
            Apply = stage => { throw new OperationCanceledException(); },
            OnStageEnd = (stage, ms, outcome) => ends.Add(outcome)
        }.RunAsync(new List<CompiledStage> { Stage("s-stop") })
            .GetAwaiter().GetResult();
        Check(stopped.Outcome == StageRunOutcome.Stopped &&
              ends.Count == 1 && ends[0] == "stopped",
            "bughunt-db0337: stopped stage emits end particle",
            string.Join(",", ends));
        // Verify throws after apply.
        ends.Clear();
        var verifyBoom = new StageRunner
        {
            Apply = stage => { },
            Verify = stage => { throw new InvalidOperationException("read-back"); },
            OnStageEnd = (stage, ms, outcome) => ends.Add(outcome)
        }.RunAsync(new List<CompiledStage> { Stage("s-verify") })
            .GetAwaiter().GetResult();
        Check(verifyBoom.Outcome == StageRunOutcome.VerificationFailed &&
              verifyBoom.Applied == 1 &&
              ends.Count == 1 && ends[0] == "verification_failed",
            "bughunt-db0337: verification-failed stage emits end particle",
            string.Join(",", ends));
        // A throwing monitor particle never fails a verified build,
        // and never double-fires.
        int calls = 0;
        var ok = new StageRunner
        {
            Apply = stage => { },
            Verify = stage => Task.FromResult("POSTCONDITIONS PASSED"),
            OnStageEnd = (stage, ms, outcome) =>
            {
                calls++;
                throw new InvalidOperationException("journal down");
            }
        }.RunAsync(new List<CompiledStage> { Stage("s-ok") })
            .GetAwaiter().GetResult();
        Check(ok.Success && ok.Verified == 1 && calls == 1,
            "bughunt-db0337: throwing stage-end particle cannot fail build");
    }

    // ---- 5. Afghan template/intent/Jalali findings ----
    private static void AfghanFindings()
    {
        // «حاضری و معاش دفتر دولتی» is gov payroll, not attendance.
        var detected = AfghanIntent.Detect("دیتابیس حاضری و معاش دفتر دولتی");
        Check(detected.Template == "gov_payroll",
            "bughunt-db0337: gov office payroll intent wins",
            detected.Template ?? "(null)");
        Check(AfghanIntent.TemplateMismatch(
                  "دیتابیس حاضری و معاش دفتر دولتی", "gov_payroll") == null,
            "bughunt-db0337: gov_payroll choice not blocked by intent");
        // Jalali validation is digit-only per character.
        var school = Load("school");
        if (school != null)
        {
            var plan = DatabaseCompiler.Compile(school);
            string validation = null;
            foreach (var stage in plan.Stages.Where(s =>
                         s.Id.StartsWith("db-validate-")))
            {
                var capArgs = stage.Args["args"] as Newtonsoft.Json.Linq.JObject;
                var items = capArgs == null ? null
                    : capArgs["items"] as Newtonsoft.Json.Linq.JArray;
                if (items == null) continue;
                foreach (var item in items.OfType<Newtonsoft.Json.Linq.JObject>())
                {
                    string formula = (string)item["formula"];
                    if (formula != null &&
                        formula.Contains("TEXT(--SUBSTITUTE("))
                        validation = formula;
                }
            }
            // e211 compact rule: TEXT round-trip is digit-exact
            // (14e2/+7/space forms never reformat to themselves)
            // and fits Excel's 255-char validation cap.
            Check(validation != null &&
                  validation.Contains("TEXT(--SUBSTITUTE(") &&
                  validation.Length <= 255 &&
                  !validation.Contains("ISNUMBER(VALUE(") &&
                  !validation.Contains("SEARCH("),
                "bughunt-db0337: jalali validation digit-exact (TEXT round-trip, <=255)",
                validation == null ? "(null)" : validation.Length + " " + validation);
        }
        // Stock dimensions are required: blank batch/unit silently
        // froze pharmacy/grocery stock while money still counted.
        var pharmacy = Load("pharmacy");
        if (pharmacy != null)
        {
            foreach (string entityKey in new[] { "medicines", "sales", "purchases" })
            {
                var entity = pharmacy.Entity(entityKey);
                Check(entity.Field("unit").Required &&
                      entity.Field("batch").Required,
                    "bughunt-db0337: pharmacy " + entityKey + " unit+batch required");
            }
            var plan = DatabaseCompiler.Compile(pharmacy);
            Check(StageLookup.RequiredHighlightCovers(plan, pharmacy,
                      "medicines", "batch"),
                "bughunt-db0337: blank batch highlights in started row");
        }
        var grocery = Load("grocery");
        if (grocery != null)
            Check(grocery.Entity("goods").Field("unit").Required,
                "bughunt-db0337: grocery goods unit required");
            foreach (string entityKey in new[] { "sales", "purchases" })
                Check(grocery.Entity(entityKey).Field("unit")
                          .AutoFromEntity == "goods",
                    "bughunt-db0337: grocery " + entityKey + " unit helper");
    }

    // ---- 6. parallel-hunter findings (db + word/ppt lanes) ----
    private static DatabaseSpec ParseJson(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static void HunterFindings()
    {
        // Second status field (soft-delete) excludes from stock too.
        var stock = ParseJson(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"opening\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"baseField\":\"opening\",\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"opening\":100}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"sale_status\",\"label\":\"حالت فروش\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\"]}," +
            "{\"key\":\"record_status\",\"label\":\"حالت ثبت\",\"type\":\"choice\",\"choices\":[\"فعال\",\"حذف‌شده\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":10,\"sale_status\":\"تکمیل\",\"record_status\":\"حذف‌شده\"}]}]}",
            "bughunt-db0337: two-status stock spec parses");
        if (stock != null)
        {
            var goods = stock.Entity("goods");
            double value;
            bool ok = DatabaseCompiler.TryEvaluateFormula(stock, goods,
                goods.Field("stock"), goods.Rows[0], out value);
            Check(ok && value == 100,
                "bughunt-db0337: soft-deleted sale does not deduct stock",
                ok ? value.ToString() : "eval failed");
            var plan = DatabaseCompiler.Compile(stock);
            string args = string.Join(" ", plan.Stages.Select(
                st => st.Args.ToString(Newtonsoft.Json.Formatting.None)));
            Check(args.Contains("حذف‌شده") && args.Contains("لغو"),
                "bughunt-db0337: stock SUMIFS excludes both status fields");
        }
        // Mixed-unit aggregate without unit dimension rejected.
        List<string> errors;
        var mixedUnit = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"کیلو\",\"سیر\"]}," +
            "{\"key\":\"opening\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"baseField\":\"opening\",\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"کیلو\",\"سیر\"]}]}]}",
            out errors);
        Check(mixedUnit == null && errors.Any(e => e.Contains("mixes units")),
            "bughunt-db0337: mixed-unit aggregate without dimension rejected",
            string.Join("; ", errors));
        // total on id rejected.
        var idTotal = DatabaseSpecParser.Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Items\",\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"id\",\"label\":\"ID\",\"type\":\"id\",\"total\":true}," +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}]}]}",
            out errors);
        Check(idTotal == null && errors.Any(e => e.Contains("id field")),
            "bughunt-db0337: total:true on id rejected",
            string.Join("; ", errors));
        // Record count uses lookup, not optional notes text.
        var counted = ParseJson(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"Customers\",\"title\":\"Customers\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"required\":true}]," +
            "\"rows\":[{\"name\":\"A\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"Customer\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"customers\",\"field\":\"name\"}}," +
            "{\"key\":\"amount\",\"label\":\"Amount (AFN)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"notes\",\"label\":\"Notes\",\"type\":\"text\"}]," +
            "\"rows\":[{\"customer\":\"A\",\"amount\":10},{\"customer\":\"A\",\"amount\":20}]}]}",
            "bughunt-db0337: count-field spec parses");
        if (counted != null)
        {
            var plan = DatabaseCompiler.Compile(counted);
            var summary = plan.Stages.First(st => st.Id == "db-summary");
            string rows = summary.Args["rows"].ToString(
                Newtonsoft.Json.Formatting.None);
            // e211 CountAnyField is stronger: a row counts when
            // ANY typed field is filled (lookup B included), so a
            // sale with amount but no customer still counts.
            Check(rows.Contains("ISBLANK('Sales'!$B$") &&
                  rows.Contains("ISBLANK('Sales'!$C$"),
                "bughunt-db0337: record count counts any typed field incl. lookup",
                rows);
        }
        // Explicit optionalZero:false honoured.
        var optOut = ParseJson(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"total\",\"label\":\"Total (AFN)\",\"type\":\"money\"}," +
            "{\"key\":\"paid\",\"label\":\"Paid (AFN)\",\"type\":\"money\",\"optionalZero\":false}," +
            "{\"key\":\"balance\",\"label\":\"Balance (AFN)\",\"type\":\"formula\",\"formula\":\"{total}-{paid}\"}]," +
            "\"rows\":[{\"total\":1000}]}]}",
            "bughunt-db0337: optionalZero opt-out spec parses");
        if (optOut != null)
        {
            Check(!optOut.Entity("sales").Field("paid").OptionalZero,
                "bughunt-db0337: explicit optionalZero:false not overridden");
            var plan = DatabaseCompiler.Compile(optOut);
            string args = string.Join(" ", plan.Stages.Select(
                st => st.Args.ToString(Newtonsoft.Json.Formatting.None)));
            Check(args.Contains("COUNT($B5,$C5)<2") ||
                  args.Contains("COUNT($C5,$B5)<2") ||
                  !args.Contains("IF(COUNT($C5)=0,0,$C5)"),
                "bughunt-db0337: balance waits for paid when opt-out");
        }
        // دلار-labelled formula money is money-like.
        Check(AccountingSemantics.IsMoneyLike(new DbField
            {
                Key = "amount", Label = "مجموع (دلار)", Type = "formula"
            }),
            "bughunt-db0337: دلار-labelled formula is money-like");
        Check(AccountingSemantics.IsMoneyLike(new DbField
            {
                Key = "amount", Label = "مجموع (یورو)", Type = "formula"
            }),
            "bughunt-db0337: یورو-labelled formula is money-like");

        // Word find/replace: casing variants not reversible; cap first.
        var casing = WordReview.SimulateFindReplace(
            "cat Cat CAT", "cat", "dog", false, false);
        Check(casing.MatchCount == 3 && !casing.Reversible &&
              (casing.NotReversibleReason ?? "").Contains("casing"),
            "bughunt-db0337: case-variant find/replace not reversible",
            casing.NotReversibleReason);
        var exact = WordReview.SimulateFindReplace(
            "cat cat", "cat", "dog", false, false);
        Check(exact.Reversible && exact.AfterText == "dog dog",
            "bughunt-db0337: exact-case find/replace still reversible");
        var huge = WordReview.SimulateFindReplace(
            new string('a', 100000), "a", new string('x', 20000),
            false, false);
        Check(huge.MatchCount == 100000 && !huge.Reversible &&
              huge.AfterText.Length <= 100000 &&
              huge.AfterPositions.Count == 0,
            "bughunt-db0337: find/replace caps before building after-text");
        // High-risk aliases confirm in Edit.
        foreach (string cap in new[]
                 { "header.even_page", "footer.even_page",
                   "slide.layout_by_name", "transition.apply_all" })
            Check(AgentModePolicy.IsHighRisk(
                    ToolNames.ExecuteOfficeCapability,
                    "{\"capability\":\"" + cap + "\",\"args\":{}}"),
                "bughunt-db0337: high-risk confirms in Edit: " + cap);
        // Negated PowerPoint request never routes.
        Check(IntentRouter.TryRoute("PowerPoint",
                  "Never add a slide titled \"Budget\"", null, null, 1) == null,
            "bughunt-db0337: never-add-slide does not route");
        // Tab is legitimate Word header text.
        Check(WordLane.CleanField("Ministry\tPage", "text", 200, true)
                  .Contains("\t"),
            "bughunt-db0337: tab allowed in Word lane text");
        // Journal AfterCells capped like Cells. (db0537d26:
        // this shape also exceeds the total-cell-chars cap,
        // which drops both lists as evidence-only — the old
        // assertion dereferenced the nulled list. Per-list
        // cap is proven with small values; the huge shape
        // asserts the total cap instead.)
        var entry = new JournalEntry
        {
            Id = "after-cap",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                AfterCells = Enumerable.Range(
                        0, ChangeJournalStore.MaxSnapshotCells + 10)
                    .Select(i => new JournalCellSnapshot
                    {
                        Row = i + 1, Col = 1, Kind = "text",
                        Value = "y"
                    }).ToList()
            }
        };
        ChangeJournalStore.Prepare(entry);
        Check(entry.Snapshot.AfterCells != null &&
              entry.Snapshot.AfterCells.Count ==
                  ChangeJournalStore.MaxSnapshotCells &&
              entry.Snapshot.Truncated,
            "bughunt-db0337: journal AfterCells capped in Prepare");
        var hugeEntry = new JournalEntry
        {
            Id = "after-cap-huge",
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelRange,
                AfterCells = Enumerable.Range(
                        0, ChangeJournalStore.MaxSnapshotCells + 10)
                    .Select(i => new JournalCellSnapshot
                    {
                        Row = i + 1, Col = 1, Kind = "text",
                        Value = new string('y',
                            ChangeJournalStore.MaxCellValueChars + 100)
                    }).ToList()
            }
        };
        ChangeJournalStore.Prepare(hugeEntry);
        Check(hugeEntry.Snapshot.Truncated &&
              hugeEntry.Snapshot.AfterCells == null,
            "bughunt-db0337: journal total cap drops AfterCells");
    }
}
