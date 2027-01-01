using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Batch lane (312s build): batch per-column COM, verify once per
// sheet, page setup once at the end guarded, ScreenUpdating /
// Calculation / Events batch mode, compose-not-template-bypass,
// top navigation tabs, no zero/incomplete filler, Persian note
// wrap/height.
internal static class BatchLaneTests
{
    private sealed class CountingHost : IPlanVerificationHost
    {
        public int Checks;
        public string CheckPostcondition(JObject check)
        {
            Checks++;
            return null;
        }
    }

    private static string Source(params string[] parts)
    {
        return File.ReadAllText(Path.Combine(
            Directory.GetCurrentDirectory(),
            Path.Combine(parts)));
    }

    private static DatabaseSpec Parse(string json)
    {
        var errors = new List<string>();
        return DatabaseSpecParser.Parse(JObject.Parse(json), errors);
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- compiled shop plan shape ----
        List<string> loadErrors;
        var shop = DatabaseTemplates.Load("shop", new JObject(),
            out loadErrors);
        check(shop != null, "batch: shop template loads");
        var plan = DatabaseCompiler.Compile(shop);
        check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
            "batch: shop plan inside stage cap (" +
            plan.Stages.Count + ")");

        // Page setup once per sheet at the end band, deferred from
        // create, guarded capability. Cycle9: one batched
        // ds-print stage, one item per sheet.
        var printStages = plan.Stages.Where(s =>
            s.Id.StartsWith("ds-print-", StringComparison.Ordinal))
            .ToList();
        var printItems = printStages
            .SelectMany(s => ((JArray)s.Args["args"]["items"])
                .OfType<JObject>()).ToList();
        check(printStages.Count ==
                  (plan.Sheets.Count + 11) / 12 &&
              printItems.Count == plan.Sheets.Count,
            "batch: ds-print batched, item per sheet (" +
            printStages.Count + " stage(s), " +
            printItems.Count + "/" + plan.Sheets.Count + " items)");
        check(printStages.All(s => s.Cosmetic &&
              (string)s.Args["capability"] == "page.setup") &&
              printItems.All(item =>
                  (int)item["fitWide"] == 1 &&
                  (int)item["fitTall"] == 0),
            "batch: ds-print is cosmetic page.setup fit 1x0");
        int lastCreate = plan.Stages.FindLastIndex(s =>
            s.Tool == "create_data_table");
        int firstPrint = plan.Stages.FindIndex(s =>
            s.Id.StartsWith("ds-print-", StringComparison.Ordinal));
        check(firstPrint > lastCreate,
            "batch: print setup after every create (end, not create)");
        var creates = plan.Stages.Where(s =>
            s.Tool == "create_data_table").ToList();
        check(creates.All(s =>
              s.Args["design"]["deferPrint"] != null &&
              (bool)s.Args["design"]["deferPrint"]),
            "batch: create stages defer print setup");

        // Top navigation tabs in every sheet design.
        check(creates.All(s =>
              s.Args["design"]["nav"] != null &&
              ((JArray)s.Args["design"]["nav"]["tabs"]).Count ==
                  plan.Sheets.Count &&
              (int)s.Args["design"]["nav"]["row"] == 3),
            "batch: nav tabs row 3 on every sheet, all sections");
        check(creates.All(s =>
              ((JArray)s.Args["design"]["nav"]["tabs"])
                  .OfType<JObject>()
                  .Count(t => (bool)t["current"]) == 1),
            "batch: exactly one current nav tab per sheet");
        var navPlan = DesignSystem.ResolveExcelRows(
            (JObject)creates[0].Args["design"], 4, 3,
            new DateTime(2026, 12, 31));
        check(navPlan.NavSheets.Count == plan.Sheets.Count &&
              navPlan.NavRowHeightPt >= 16,
            "batch: nav resolves validated for the builder");
        var hostileNav = (JObject)creates[0].Args["design"].DeepClone();
        hostileNav["nav"]["tabs"] = new JArray(
            new JObject { ["sheet"] = "Bad/Name" },
            new JObject { ["sheet"] = "Ok" });
        check(DesignSystem.ResolveExcelRows(hostileNav, 4, 3,
              new DateTime(2026, 12, 31)).NavSheets.Count == 0,
            "batch: hostile nav sheet name drops whole nav");
        var manySheets = Enumerable.Range(1, 15)
            .Select(i => "Sheet" + i).ToList();
        var wideDesign = DesignSystem.SheetDesign(shop, "data",
            "t", shop.Entities[0].Fields, 20, manySheets, "Sheet13");
        var wideTabs = ((JArray)wideDesign["nav"]["tabs"])
            .OfType<JObject>()
            .Select(t => (string)t["sheet"]).ToList();
        check(wideTabs.Count == 15 &&
              wideTabs[0] == "Sheet1" &&
              wideTabs.Contains("Sheet11") &&
              wideTabs.Contains("Sheet12") &&
              wideTabs.Contains("Sheet15") &&
              wideTabs.Contains("Sheet13"),
            "batch: nav shows EVERY section past 12 sheets, none omitted");
        check(DesignSystem.ResolveExcelRows(wideDesign, 4, 3,
                  new DateTime(2026, 12, 31)).NavSheets.Count == 15,
            "batch: >12 nav tabs resolve validated for the builder");

        // Format batching: one ranges stage per entity chunk,
        // body item first, column items slim (differing props).
        var formatStages = plan.Stages.Where(s =>
            s.Id.StartsWith("db-format-", StringComparison.Ordinal))
            .ToList();
        check(formatStages.Count >= shop.Entities.Count &&
              formatStages.All(s =>
                  s.Args["ranges"] is JArray &&
                  (string)((JObject)((JArray)s.Args["ranges"])[0])
                      ["border"] == "thin" &&
                  ((JObject)((JArray)s.Args["ranges"])[0])
                      ["fontName"] != null),
            "batch: one batched format stage per entity (" +
            formatStages.Count + ")");
        check(formatStages.All(s =>
              ((JArray)s.Args["ranges"]).OfType<JObject>().Skip(1)
                  .All(item => item["border"] == null &&
                      item["fontName"] == null &&
                      item["fontSize"] == null)),
            "batch: per-column format carries only differing props");

        // Verify-once policy.
        check(plan.Stages.Where(s => s.Cosmetic)
              .All(StageRunner.CanDeferVerification),
            "batch: cosmetic stages defer verification");
        check(plan.Stages.Where(s =>
                  s.Id.StartsWith("db-validate-",
                      StringComparison.Ordinal))
              .All(StageRunner.CanDeferVerification),
            "batch: validation stages defer verification");
        check(plan.Stages.Where(s =>
                  s.Tool == "create_data_table" ||
                  s.Id.StartsWith("ds-totals-",
                      StringComparison.Ordinal) &&
                  !s.Id.StartsWith("ds-totals-style-",
                      StringComparison.Ordinal))
              .All(s => !StageRunner.CanDeferVerification(s)),
            "batch: create/totals verify immediately");
        check(StageRunner.IsReplaySafe(printStages[0]),
            "batch: page.setup replay-safe");

        // StageRunner deferred verdict: completed, not verified,
        // no warning, no repair.
        {
            var stages = new List<CompiledStage>
            {
                new CompiledStage
                {
                    Id = "db-format-x", Tool = "format_range",
                    Cosmetic = true, Args = new JObject(),
                    Checks = new JArray()
                },
                new CompiledStage
                {
                    Id = "db-create-x", Tool = "create_data_table",
                    Args = new JObject(), Checks = new JArray()
                }
            };
            int applies = 0;
            var runner = new StageRunner
            {
                Apply = s => applies++,
                Verify = s => Task.FromResult(
                    StageRunner.CanDeferVerification(s)
                        ? "POSTCONDITIONS DEFERRED: " + s.Id
                        : "POSTCONDITIONS PASSED: " + s.Id)
            };
            var run = runner.RunAsync(stages)
                .GetAwaiter().GetResult();
            check(run.Outcome == StageRunOutcome.Completed &&
                  run.Completed == 2 && run.Verified == 1 &&
                  run.Deferred == 1 && run.Warnings.Count == 0 &&
                  applies == 2,
                "batch: deferred stage completes once, unverified");
        }

        // ExecutionPlan: deferred + functional verify exactly once.
        {
            var steps = new JArray
            {
                new JObject
                {
                    ["id"] = "fmt", ["tool"] = "format_range",
                    ["cosmetic"] = true,
                    ["args"] = new JObject
                    {
                        ["sheet"] = "S", ["address"] = "A5:A9",
                        ["bold"] = true
                    },
                    ["checks"] = new JArray(new JObject
                    {
                        ["kind"] = "heading", ["sheet"] = "S",
                        ["address"] = "A1:B1", ["text"] = "T"
                    })
                },
                new JObject
                {
                    ["id"] = "tot", ["tool"] = "insert_formula",
                    ["args"] = new JObject
                    {
                        ["sheet"] = "S", ["address"] = "B10",
                        ["formula"] = "=SUM(B5:B9)"
                    },
                    ["checks"] = new JArray(new JObject
                    {
                        ["kind"] = "heading", ["sheet"] = "S",
                        ["address"] = "A1:B1", ["text"] = "T"
                    })
                }
            };
            var exec = new ExecutionPlan();
            exec.Begin("build", true);
            exec.SubmitCompiled(steps, HostType.Excel, null);
            var host = new CountingHost();
            check(exec.BeforeWrite(new ToolCall
                  {
                      Name = "format_range",
                      ArgumentsJson =
                          "{\"sheet\":\"S\",\"address\":\"A5:A9\",\"bold\":true}"
                  }) == null &&
                  exec.DeferStep("fmt").StartsWith(
                      "POSTCONDITIONS DEFERRED", StringComparison.Ordinal) &&
                  !exec.Complete && exec.DeferredStepCount == 1,
                "batch: defer marks applied, plan not complete");
            check(exec.BeforeWrite(new ToolCall
                  {
                      Name = "insert_formula",
                      ArgumentsJson =
                          "{\"sheet\":\"S\",\"address\":\"B10\",\"formula\":\"=SUM(B5:B9)\"}"
                  }) == null,
                "batch: next stage not rejected after deferred");
            exec.MarkApplying();
            string verdict = exec.AfterWriteAsync(host,
                CancellationToken.None, null)
                .GetAwaiter().GetResult();
            check(verdict.StartsWith("POSTCONDITIONS PASSED",
                      StringComparison.Ordinal) && host.Checks == 1,
                "batch: functional stage verified once as it lands");
            exec.VerifyAllAsync(host, CancellationToken.None, null,
                    onlyUnpassed: true)
                .GetAwaiter().GetResult();
            check(host.Checks == 2 && exec.Complete &&
                  exec.DeferredStepCount == 0 &&
                  exec.VerifiedStepCount == 2,
                "batch: final pass checks only deferred (verify once)");
        }

        // page.setup capability validation.
        check(ExcelCapabilityPlan.Find("page.setup") != null &&
              ExcelCapabilityPlan.Find("page.setup").HighRisk,
            "batch: page.setup registered high-risk");
        bool pageSetupOk = true;
        try
        {
            ExcelCapabilityPlan.Validate("page.setup", new JObject
            {
                ["sheet"] = "فروش", ["orientation"] = "landscape",
                ["fitWide"] = 1, ["fitTall"] = 0,
                ["repeatRows"] = "$4:$4",
                ["footer"] = "&A — صفحه &P از &N",
                ["gridlines"] = false
            });
        }
        catch { pageSetupOk = false; }
        check(pageSetupOk, "batch: page.setup args validate");
        bool pageSetupEmptyRefused = false;
        try
        {
            ExcelCapabilityPlan.Validate("page.setup",
                new JObject { ["sheet"] = "S" });
        }
        catch (ArgumentException) { pageSetupEmptyRefused = true; }
        check(pageSetupEmptyRefused,
            "batch: empty page.setup refused, no silent reset");

        // No zero/incomplete filler: incomplete counters are not
        // dashboard rows at all (Ali 2026-12-31), complete or not;
        // the required-field highlight flags the row in place.
        var complete = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام مشتری\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"احمد\",\"amount\":100}]}]}");
        var completePlan = DatabaseCompiler.Compile(complete);
        check(!completePlan.Stages.Any(s =>
              s.Args.ToString().Contains("ردیف ناقص")),
            "batch: no zero incomplete-counter filler row");
        var incomplete = Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام مشتری\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}]," +
            "\"rows\":[{\"amount\":100}]}]}");
        var incompletePlan = DatabaseCompiler.Compile(incomplete);
        check(!incompletePlan.Stages.Any(s =>
              s.Args.ToString().Contains("ردیف ناقص")),
            "batch: incomplete rows get no dashboard counter either");
        // Unique-label zero metric (per-currency variant) is
        // filler too: مبلغ [دالر] with only افغانی samples must
        // not show as a 0.00 dashboard row.
        Func<string, DatabaseSpec> zeroSpec = rows => Parse(
            "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ\",\"type\":\"money\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}]," +
            "\"rows\":" + rows + "}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"مبلغ [افغانی]\",\"entity\":\"sales\",\"field\":\"currency\"," +
            "\"criteria\":\"افغانی\",\"sumField\":\"amount\",\"aggregate\":\"sumif\"}," +
            "{\"label\":\"مبلغ [دالر]\",\"entity\":\"sales\",\"field\":\"currency\"," +
            "\"criteria\":\"دالر\",\"sumField\":\"amount\",\"aggregate\":\"sumif\"}]}}");
        var zeroPlan = DatabaseCompiler.Compile(zeroSpec(
            "[{\"amount\":100,\"currency\":\"افغانی\"}]"));
        var zeroSummary = zeroPlan.Stages.FirstOrDefault(
            s => s.Id == "db-summary");
        check(zeroSummary != null &&
              zeroSummary.Args["rows"].ToString()
                  .Contains("مبلغ [افغانی]") &&
              !zeroSummary.Args["rows"].ToString()
                  .Contains("مبلغ [دالر]"),
            "batch: unique zero metric row dropped, nonzero kept");
        // No sample rows: zero is the empty start, dashboard stays.
        var emptyPlan = DatabaseCompiler.Compile(zeroSpec("[]"));
        var emptySummary = emptyPlan.Stages.FirstOrDefault(
            s => s.Id == "db-summary");
        check(emptySummary != null &&
              emptySummary.Args["rows"].ToString()
                  .Contains("مبلغ [دالر]"),
            "batch: zero metric kept when no samples (empty start)");
        // Every metric zero filler: no empty summary sheet/tab.
        var allZero = zeroSpec(
            "[{\"amount\":100,\"currency\":\"افغانی\"}]");
        allZero.Summary.Metrics.RemoveAt(0);
        var allZeroPlan = DatabaseCompiler.Compile(allZero);
        check(!allZeroPlan.Stages.Any(s => s.Id == "db-summary") &&
              !allZeroPlan.Sheets.Contains("گزارش"),
            "batch: all-zero summary omitted, no empty گزارش sheet");

        // Persian note wrap/height.
        double narrow = DesignSystem.WrappedRowHeight(
            DesignSystem.NotesText(shop), 36, 10, true);
        double wide = DesignSystem.WrappedRowHeight(
            DesignSystem.NotesText(shop), 160, 10, true);
        check(narrow > wide && narrow > DesignSystem.NotesRowHeight,
            "batch: Persian note height grows on narrow sheets (" +
            narrow + ">" + wide + ")");
        var summaryDesign = creates.First(s =>
            (string)s.Args["design"]["role"] == "summary")
            .Args["design"];
        check((double)summaryDesign["notes"]["rowHeight"] >= 30 &&
              (bool)summaryDesign["notes"]["wrapText"],
            "batch: summary design note wraps with real height");
        // Cycle8: note styling merged into the summary
        // sheet's ds-hdr ranges stage; item must still
        // autofit the wrapped row.
        var noteItem = plan.Stages
            .Where(s => s.Id.StartsWith("ds-hdr-",
                StringComparison.Ordinal))
            .SelectMany(s => ((JArray)s.Args["ranges"])
                .OfType<JObject>())
            .FirstOrDefault(item =>
                item["autofitRows"] != null);
        check(noteItem != null &&
              (bool)noteItem["autofitRows"] &&
              (bool)noteItem["wrapText"],
            "batch: summary note row autofits wrapped height");

        // Compose from primitives, not template bypass.
        check(!DeterministicFallback.ShouldBuildFirst(
              "دیتابیس دکان بساز با بخش ترمیم موبایل", null),
            "batch: extra section yields to compose/spec");
        check(!DeterministicFallback.ShouldBuildFirst(
              "دیتابیس دکان بساز شامل اجناس و قرض و ترمیم", null),
            "batch: inclusion list yields to compose/spec");
        check(!DeterministicFallback.ShouldBuildFirst(
              "دیتابیس دکان بساز: نام، قیمت، موجودی", null),
            "batch: colon column list yields to compose/spec");
        check(DeterministicFallback.ShouldBuildFirst(
              "برای دکانم دیتابیس فروش و انبار بساز", null),
            "batch: simple shop request still builds first");

        // Lane C: full-workbook calc only where checks read
        // computed state (was: before every functional stage).
        Func<string, string, CompiledStage> stageWith =
            (tool, kind) => new CompiledStage
            {
                Id = "x", Tool = tool,
                Args = new JObject { ["value"] = "مجموع" },
                Checks = new JArray(new JObject
                    { ["kind"] = kind })
            };
        check(!StageRunner.NeedsFullCalculation(
                  stageWith("insert_formula", "formula")) &&
              !StageRunner.NeedsFullCalculation(
                  stageWith("write_to_cell", "cell_value")) &&
              !StageRunner.NeedsFullCalculation(
                  stageWith("create_data_table", "heading")),
            "batch C: formula/label/structural need no full calc");
        check(StageRunner.NeedsFullCalculation(
                  stageWith("execute_office_capability",
                      "no_errors")) &&
              StageRunner.NeedsFullCalculation(
                  stageWith("insert_formula", "cell_value")) &&
              StageRunner.NeedsFullCalculation(
                  stageWith("write_to_cell", "mystery_kind")),
            "batch C: no_errors/computed/unknown still calculate");
        int nonDeferred = plan.Stages.Count(s =>
            !StageRunner.CanDeferVerification(s));
        int calcStages = plan.Stages.Count(s =>
            !StageRunner.CanDeferVerification(s) &&
            StageRunner.NeedsFullCalculation(s));
        check(calcStages > 0 && calcStages < nonDeferred,
            "batch C: shop full calcs cut (" + calcStages +
            "/" + nonDeferred + " functional stages)");

        // COM-side wiring (source contracts; real Excel unproven
        // on Linux).
        string adapter = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        check(adapter.Contains("BeginDatabaseBatch") &&
              adapter.Contains("xlCalculationManual") &&
              adapter.Contains("_app.ScreenUpdating = false") &&
              adapter.Contains("_app.EnableEvents = false") &&
              adapter.Contains("CalculateNow"),
            "batch: adapter batch mode switches all three");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        check(executor.Contains("BeginDatabaseBatch()") &&
              executor.Contains("CanDeferVerification") &&
              executor.Contains("onlyUnpassed: true") &&
              executor.Contains("NeedsFullCalculation(stage)") &&
              adapter.Contains("leak batch mode"),
            "batch: executor batches, defers, calculates, verifies once");
        string builder = Source("src", "OMNIX.Core", "Tools",
            "ExcelTableBuilder.cs");
        check(builder.Contains("HYPERLINK") &&
              builder.Contains("deferPrint") &&
              builder.Contains("ApplyPrintSetup") &&
              builder.Contains("designWidths"),
            "batch: builder nav tabs, deferred print, no AutoFit waste");
        // Nav formulas are content with a read-back postcondition,
        // NOT inside TryCosmetic (which warns and continues).
        int navWriteAt = builder.IndexOf(
            "navRange.Formula = navFormulas;",
            StringComparison.Ordinal);
        int navStyleAt = builder.IndexOf(
            "\"NavTabsStyle\"", StringComparison.Ordinal);
        check(navWriteAt >= 0 && navStyleAt > navWriteAt &&
              builder.Contains(
                  "Navigation tab verification failed") &&
              !builder.Contains("\"NavTabs\", () =>"),
            "batch: nav write verified outside TryCosmetic");
        int fitWideAt = builder.IndexOf("\"FitToPagesWide\"",
            StringComparison.Ordinal);
        int fitTallAt = builder.IndexOf("\"FitToPagesTall\"",
            StringComparison.Ordinal);
        int zoomAt = builder.IndexOf("\"Zoom\"",
            StringComparison.Ordinal);
        check(fitWideAt >= 0 && fitWideAt < fitTallAt &&
              fitTallAt < zoomAt,
            "batch: fit wide/tall before Zoom=false (FitToPage guard)");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        check(engine.Contains("ExecuteCosmeticBatched") &&
              engine.Contains("FitToPagesTall\")"),
            "batch: page.fit guarded, tall failure isolated");
    }
}
