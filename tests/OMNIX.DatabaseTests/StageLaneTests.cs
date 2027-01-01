using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;

// Stage lane: audit compiled-stage explosion per domain and guard
// the batching that keeps builds short (Ali's real builds ran
// 133/240 stages and stopped before formulas/totals landed).
// OMNIX_STAGE_AUDIT=1 prints the per-template stage census.
internal static class StageLaneTests
{
    private static string Prefix(string id)
    {
        // db-formatbody-goods -> db-formatbody ; ds-totals-3-total -> ds-totals
        string[] parts = (id ?? "").Split('-');
        return parts.Length >= 2 ? parts[0] + "-" + parts[1] : id;
    }

    private static CompiledDatabasePlan CompileTemplate(string name)
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load(name, new JObject(), out errors);
        if (spec == null)
            throw new InvalidOperationException(name + ": " +
                string.Join("; ", errors));
        return DatabaseCompiler.Compile(spec);
    }

    private static DatabaseSpec Parse(string json)
    {
        var errors = new List<string>();
        var spec = DatabaseSpecParser.Parse(JObject.Parse(json), errors);
        if (spec == null)
            throw new InvalidOperationException(string.Join("; ", errors));
        return spec;
    }

    // Composed (non-template) library: the "any database" path.
    private const string LibraryJson = @"{
      ""title"": ""کتابخانه"", ""language"": ""fa"", ""capacity"": 200,
      ""sampleData"": true,
      ""entities"": [
        { ""key"": ""books"", ""sheet"": ""کتاب‌ها"", ""title"": ""کتاب‌ها"",
          ""fields"": [
            { ""key"": ""id"", ""label"": ""شماره"", ""type"": ""id"" },
            { ""key"": ""title"", ""label"": ""عنوان"", ""type"": ""text"", ""required"": true },
            { ""key"": ""author"", ""label"": ""نویسنده"", ""type"": ""text"", ""required"": true },
            { ""key"": ""isbn"", ""label"": ""ISBN"", ""type"": ""text"", ""unique"": true },
            { ""key"": ""copies"", ""label"": ""تعداد نسخه"", ""type"": ""number"", ""required"": true, ""total"": true },
            { ""key"": ""price"", ""label"": ""قیمت"", ""type"": ""money"", ""total"": true },
            { ""key"": ""borrowed"", ""label"": ""امانت رفته"", ""type"": ""number"" },
            { ""key"": ""available"", ""label"": ""موجود"", ""type"": ""formula"", ""formula"": ""{copies}-{borrowed}"" }
          ],
          ""rows"": [ { ""title"": ""الف"", ""author"": ""ب"", ""isbn"": ""978-1"", ""copies"": 5, ""price"": 300, ""borrowed"": 2 } ] },
        { ""key"": ""members"", ""sheet"": ""اعضا"", ""title"": ""اعضا"",
          ""fields"": [
            { ""key"": ""id"", ""label"": ""شماره"", ""type"": ""id"" },
            { ""key"": ""name"", ""label"": ""نام"", ""type"": ""text"", ""required"": true },
            { ""key"": ""phone"", ""label"": ""تلفن"", ""type"": ""phone"" },
            { ""key"": ""joined"", ""label"": ""تاریخ عضویت"", ""type"": ""jalali-date"", ""required"": true }
          ],
          ""rows"": [ { ""name"": ""احمد"", ""phone"": ""0700 123 456"", ""joined"": ""1403/01/01"" } ] },
        { ""key"": ""loans"", ""sheet"": ""امانت‌ها"", ""title"": ""امانت‌ها"",
          ""fields"": [
            { ""key"": ""id"", ""label"": ""شماره"", ""type"": ""id"" },
            { ""key"": ""book"", ""label"": ""کتاب"", ""type"": ""lookup"", ""lookup"": { ""entity"": ""books"", ""field"": ""title"" }, ""required"": true },
            { ""key"": ""member"", ""label"": ""عضو"", ""type"": ""lookup"", ""lookup"": { ""entity"": ""members"", ""field"": ""name"" }, ""required"": true },
            { ""key"": ""loan_date"", ""label"": ""تاریخ امانت"", ""type"": ""jalali-date"", ""required"": true },
            { ""key"": ""return_date"", ""label"": ""تاریخ برگشت"", ""type"": ""jalali-date"" },
            { ""key"": ""fine"", ""label"": ""جریمه"", ""type"": ""money"", ""total"": true }
          ],
          ""rows"": [ { ""book"": ""الف"", ""member"": ""احمد"", ""loan_date"": ""1403/02/01"", ""fine"": 0 } ] }
      ],
      ""summary"": { ""sheet"": ""گزارش"", ""title"": ""گزارش"",
        ""metrics"": [
          { ""label"": ""مجموع کتاب‌ها"", ""entity"": ""books"", ""aggregate"": ""count"" },
          { ""label"": ""مجموع جریمه"", ""entity"": ""loans"", ""field"": ""fine"", ""aggregate"": ""sum"" }
        ] }
    }";

    public static void Run(Action<bool, string> check)
    {
        bool audit = Environment.GetEnvironmentVariable(
            "OMNIX_STAGE_AUDIT") == "1";
        var plans = new Dictionary<string, CompiledDatabasePlan>();
        var specs = new Dictionary<string, DatabaseSpec>();
        foreach (string name in DatabaseTemplates.Names)
        {
            try
            {
                List<string> errors;
                var spec = DatabaseTemplates.Load(name,
                    new JObject(), out errors);
                if (spec == null)
                    throw new InvalidOperationException(
                        string.Join("; ", errors));
                specs[name] = spec;
                plans[name] = DatabaseCompiler.Compile(spec);
            }
            catch (Exception ex)
            {
                check(false, "stage: template compiles " + name +
                    " :: " + ex.Message);
            }
        }
        var library = Parse(LibraryJson);
        specs["library(composed)"] = library;
        plans["library(composed)"] =
            DatabaseCompiler.Compile(library);

        // Stage ceilings after batching (before: fuel 240 at the
        // cap with design tiers dropped, gold 232, shop 137,
        // clinic 150, pharmacy 205, grocery 193, library 90).
        // Cycle8 design-format merge (header+title+totals
        // style+summary styling in one ranges stage/sheet):
        // fuel 148->128, gold 112->95, shop 78->65,
        // clinic 83->70, pharmacy 106->90, grocery 103->87,
        // library 53->44.
        // Cycle9 sheet-batch finishers (tab/print/band/freeze
        // items across sheets): fuel 128->93, gold 95->68,
        // shop 65->46, clinic 70->47, pharmacy 90->63,
        // grocery 87->60, library 44->32.
        // Cycle10 guard-CF batching across sheets by kind
        // (req/uniq/jalali/leave + design guards + ds-neg):
        // fuel 93->76, gold 68->57, shop 46->44,
        // clinic 47->42, pharmacy 63->55, grocery 60->53,
        // library 32->28.
        var ceilings = new Dictionary<string, int>
        {
            { "fuel_station", 82 }, { "gold_shop", 62 },
            { "shop", 48 }, { "clinic", 46 },
            { "pharmacy", 59 }, { "grocery", 57 },
            { "library(composed)", 31 }
        };
        foreach (var pair in plans.OrderByDescending(
                     p => p.Value.Stages.Count))
        {
            var plan = pair.Value;
            var spec = specs[pair.Key];
            if (audit)
            {
                Console.WriteLine("AUDIT " + pair.Key + " stages=" +
                    plan.Stages.Count + " sheets=" + plan.Sheets.Count +
                    " warnings=" + plan.Warnings.Count);
                foreach (var group in plan.Stages
                             .GroupBy(s => Prefix(s.Id))
                             .OrderByDescending(g => g.Count()))
                    Console.WriteLine("  " + group.Key + " " +
                        group.Count());
            }
            check(plan.Stages.Count <=
                    DatabaseCompiler.MaxCompiledStages,
                "stage: " + pair.Key + " inside cap (" +
                plan.Stages.Count + ")");
            int ceiling;
            if (ceilings.TryGetValue(pair.Key, out ceiling))
                check(plan.Stages.Count <= ceiling,
                    "stage: " + pair.Key + " batched ceiling " +
                    ceiling + " (" + plan.Stages.Count + ")");
            check(plan.Warnings.Count == 0,
                "stage: " + pair.Key +
                " no design tier dropped at cap");
            check(plan.Stages.All(s => s.Checks != null &&
                    s.Checks.Count >= 1 && s.Checks.Count <= 12),
                "stage: " + pair.Key + " every stage 1..12 checks");
            check(plan.Stages.Select(s => s.Id).Distinct().Count() ==
                    plan.Stages.Count,
                "stage: " + pair.Key + " stage ids unique");
            // Cycle8/13 design-format merge: title/totals-
            // style/summary styling ride ds-hdr ranges
            // stages batched across sheets, never their own
            // stage round trip; every sheet's header+title
            // items are present exactly via item sheet.
            var hdrStages = plan.Stages.Where(s =>
                s.Id.StartsWith("ds-hdr-",
                    StringComparison.Ordinal)).ToList();
            var hdrSheets = hdrStages
                .SelectMany(s => ((JArray)s.Args["ranges"])
                    .OfType<JObject>()
                    .Select(item => (string)item["sheet"] ??
                        (string)s.Args["sheet"]))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            check(hdrStages.Count >= 1 &&
                  hdrStages.Count <= plan.Sheets.Count &&
                  hdrSheets == plan.Sheets.Count &&
                  hdrStages.All(s =>
                      s.Args["ranges"] is JArray &&
                      ((JArray)s.Args["ranges"]).Count >= 2 &&
                      s.Checks.Count >= 2 &&
                      s.Checks.Count <= 12),
                "stage: " + pair.Key +
                " design-format batched, every sheet covered (" +
                hdrStages.Count + " stages/" +
                plan.Sheets.Count + " sheets)");
            check(!plan.Stages.Any(s =>
                    s.Id.StartsWith("ds-title-",
                        StringComparison.Ordinal) ||
                    s.Id.StartsWith("ds-summary-",
                        StringComparison.Ordinal) ||
                    s.Id.StartsWith("ds-totals-style-",
                        StringComparison.Ordinal)),
                "stage: " + pair.Key +
                " no separate title/summary/totals-style stage");
            // Cycle9 sheet-batch finishers: tab/print/band
            // cover every sheet exactly once via items (one
            // stage per 12-sheet chunk, one check per sheet),
            // freeze covers its sheets the same way, and every
            // batch passes feature-arg validation before apply.
            foreach (var batch in new[]
            {
                new { Prefix = "ds-tab-",
                      Capability = "worksheet.tab_color" },
                new { Prefix = "ds-print-",
                      Capability = "page.setup" },
                new { Prefix = "ds-band-",
                      Capability = "conditional.formula" }
            })
            {
                var batchStages = plan.Stages.Where(s =>
                    s.Id.StartsWith(batch.Prefix,
                        StringComparison.Ordinal)).ToList();
                int batchItems = batchStages.Sum(s =>
                    ((JArray)s.Args["args"]["items"]).Count);
                check(batchStages.Count ==
                          (plan.Sheets.Count + 11) / 12 &&
                      batchItems == plan.Sheets.Count &&
                      batchStages.All(s => s.Cosmetic &&
                          (string)s.Args["capability"] ==
                              batch.Capability &&
                          ((JArray)s.Args["args"]["items"]).Count ==
                              s.Checks.Count &&
                          (string)s.Args["args"]["sheet"] ==
                              (string)((JArray)s.Args["args"]
                                  ["items"])[0]["sheet"]),
                    "stage: " + pair.Key + " " + batch.Prefix +
                    " batched across sheets (" +
                    batchStages.Count + " stage(s), " +
                    batchItems + " items)");
                foreach (var batchStage in batchStages)
                {
                    bool validBatch = true;
                    try
                    {
                        ExcelCapabilityPlan.ValidateFeatureArgs(
                            batch.Capability,
                            (JObject)batchStage.Args["args"]);
                    }
                    catch { validBatch = false; }
                    check(validBatch,
                        "stage: " + pair.Key + " " +
                        batchStage.Id +
                        " items pass feature-arg validation");
                }
            }
            {
                var freezeStages = plan.Stages.Where(s =>
                    s.Id.StartsWith("db-freeze-",
                        StringComparison.Ordinal)).ToList();
                int freezeItems = freezeStages.Sum(s =>
                    ((JArray)s.Args["args"]["items"]).Count);
                check(freezeStages.Count ==
                          (freezeItems + 11) / 12 &&
                      freezeItems >= 1 &&
                      freezeStages.All(s => s.Cosmetic &&
                          (string)s.Args["capability"] ==
                              "window.freeze_panes" &&
                          ((JArray)s.Args["args"]["items"]).Count ==
                              s.Checks.Count),
                    "stage: " + pair.Key +
                    " freeze batched across sheets (" +
                    freezeStages.Count + " stage(s), " +
                    freezeItems + " items)");
            }
            // No duplicate guard rules.
            check(!plan.Stages.Any(s => s.Id.StartsWith(
                    "ds-required-", StringComparison.Ordinal)),
                "stage: " + pair.Key +
                " no duplicate ds-required guard");
            // Freeze batch waits until every sheet exists:
            // after the last create and the summary create.
            {
                int freezeAt = plan.Stages.FindIndex(s =>
                    s.Id.StartsWith("db-freeze-",
                        StringComparison.Ordinal));
                int lastCreateAt = plan.Stages.FindLastIndex(s =>
                    s.Tool == "create_data_table");
                int summaryAt = plan.Stages.FindIndex(s =>
                    s.Id == "db-summary");
                check(freezeAt > lastCreateAt &&
                      (summaryAt < 0 || freezeAt > summaryAt),
                    "stage: " + pair.Key +
                    " freeze batch after creates/summary");
            }
            check(!plan.Stages.Any(s =>
                    s.Id.StartsWith("ds-neg-", StringComparison.Ordinal) &&
                    (s.Id.EndsWith("-stock", StringComparison.Ordinal) ||
                     s.Id.EndsWith("-remaining",
                         StringComparison.Ordinal) ||
                     s.Id.EndsWith("-book_stock",
                         StringComparison.Ordinal))),
                "stage: " + pair.Key +
                " no duplicate ds-neg stock guard");
            // Format: batched ranges, body first, one check per
            // column preserved.
            var formatStages = plan.Stages.Where(s =>
                s.Id.StartsWith("db-format-",
                    StringComparison.Ordinal)).ToList();
            check(formatStages.Count > 0 &&
                  formatStages.All(s =>
                      s.Args["ranges"] is JArray &&
                      ((JArray)s.Args["ranges"]).Count >= 2 &&
                      (string)((JObject)((JArray)s.Args["ranges"])[0])
                          ["border"] == "thin"),
                "stage: " + pair.Key +
                " format batched per sheet, body first");
            int formatChecks = formatStages.Sum(s => s.Checks.Count);
            int fieldCount = spec.Entities.Sum(e => e.Fields.Count);
            check(formatChecks >= fieldCount,
                "stage: " + pair.Key +
                " per-column format checks preserved (" +
                formatChecks + ">=" + fieldCount + ")");
            // Validation: one batch stage per entity chunk, items
            // pass the same feature-arg validation apply runs.
            var validationStages = plan.Stages.Where(s =>
                s.Id.StartsWith("db-validate-",
                    StringComparison.Ordinal)).ToList();
            check(validationStages.All(s =>
                    (string)s.Args["capability"] ==
                        "validation.batch" &&
                    StageRunner.IsReplaySafe(s) &&
                    StageRunner.CanDeferVerification(s)),
                "stage: " + pair.Key +
                " validation.batch replay-safe + deferred verify");
            foreach (var stage in validationStages)
            {
                bool valid = true;
                try
                {
                    ExcelCapabilityPlan.ValidateFeatureArgs(
                        "validation.batch",
                        (JObject)stage.Args["args"]);
                }
                catch { valid = false; }
                check(valid, "stage: " + pair.Key + " " + stage.Id +
                    " items pass feature-arg validation");
            }
            // Totals: label + SUMs in cells, exact checks kept,
            // no full-calc needed for the literal label.
            var totalsStages = plan.Stages.Where(s =>
                s.Id.StartsWith("ds-totals-",
                    StringComparison.Ordinal) &&
                !s.Id.StartsWith("ds-totals-style-",
                    StringComparison.Ordinal)).ToList();
            check(totalsStages.All(s =>
                    s.Args["cells"] is JArray &&
                    ((JArray)s.Args["cells"]).Count ==
                        s.Checks.Count),
                "stage: " + pair.Key +
                " totals cells match exact checks 1:1");
            // Formulas early: every fill/totals stage sits before
            // the summary create (or build end), aggregate seeds
            // after the last entity create.
            int summaryIndex = plan.Stages.FindIndex(
                s => s.Id == "db-summary");
            if (summaryIndex >= 0)
                check(plan.Stages
                        .Select((s, idx) => new { s, idx })
                        .Where(x => x.s.Id.StartsWith("db-fill-",
                                        StringComparison.Ordinal) ||
                                    x.s.Id.StartsWith("db-aggregate",
                                        StringComparison.Ordinal))
                        .All(x => x.idx < summaryIndex),
                    "stage: " + pair.Key +
                    " fill/aggregate formulas before summary");
        }

        // ---- synthetic merges / dedupes ----
        var mergeSpec = Parse(@"{
          ""title"": ""t"", ""language"": ""fa"", ""capacity"": 100,
          ""entities"": [{ ""key"": ""e"", ""sheet"": ""برگ"",
            ""title"": ""برگ"",
            ""fields"": [
              { ""key"": ""id"", ""label"": ""شماره"", ""type"": ""id"" },
              { ""key"": ""a"", ""label"": ""الف"", ""type"": ""text"", ""required"": true, ""unique"": true },
              { ""key"": ""b"", ""label"": ""ب"", ""type"": ""text"", ""required"": true, ""unique"": true },
              { ""key"": ""d1"", ""label"": ""تاریخ۱"", ""type"": ""jalali-date"", ""required"": true },
              { ""key"": ""d2"", ""label"": ""تاریخ۲"", ""type"": ""jalali-date"" },
              { ""key"": ""imei"", ""label"": ""IMEI"", ""type"": ""text"", ""unique"": true },
              { ""key"": ""x"", ""label"": ""x"", ""type"": ""number"" },
              { ""key"": ""f1"", ""label"": ""f1"", ""type"": ""formula"", ""formula"": ""{x}-1"" },
              { ""key"": ""f2"", ""label"": ""f2"", ""type"": ""formula"", ""formula"": ""{x}-2"" }
            ],
            ""rows"": [{ ""a"": ""1"", ""b"": ""2"",
              ""d1"": ""1403/01/01"", ""d2"": ""1403/01/02"",
              ""imei"": ""35"", ""x"": 5 }] }]
        }");
        var mergePlan = DatabaseCompiler.Compile(mergeSpec);
        var reqStages = mergePlan.Stages.Where(s =>
            s.Id.StartsWith("db-req-", StringComparison.Ordinal))
            .ToList();
        check(reqStages.Count == 1 &&
              (string)reqStages[0].Args["args"]["address"] ==
                  "B5:D104" && reqStages[0].Checks.Count == 3,
            "stage: contiguous required columns share one db-req rule");
        var jalaliStages = mergePlan.Stages.Where(s =>
            s.Id.StartsWith("db-jalali-", StringComparison.Ordinal))
            .ToList();
        check(jalaliStages.Count == 1 &&
              (string)jalaliStages[0].Args["args"]["address"] ==
                  "D5:E104" &&
              jalaliStages[0].Checks.Count == 2,
            "stage: contiguous jalali columns share one highlight");
        var uniqueStages = mergePlan.Stages.Where(s =>
            s.Id.StartsWith("ds-unique-", StringComparison.Ordinal))
            .ToList();
        check(uniqueStages.Count == 1 &&
              (string)uniqueStages[0].Args["args"]["address"] ==
                  "B5:C104",
            "stage: contiguous unique columns share one rule, " +
            "imei not duplicated");
        check(mergePlan.Stages.Count(s =>
                s.Id.StartsWith("db-uniq-",
                    StringComparison.Ordinal)) == 1,
            "stage: imei duplicate guard exactly once");
        var negStages = mergePlan.Stages.Where(s =>
            s.Id.StartsWith("ds-neg-", StringComparison.Ordinal))
            .ToList();
        check(negStages.Count == 1 &&
              (string)negStages[0].Args["args"]["address"] ==
                  "H5:I104" && negStages[0].Checks.Count == 2,
            "stage: contiguous formula columns share one ds-neg");
        var fillStages = mergePlan.Stages.Where(s =>
            s.Id.StartsWith("db-fill-", StringComparison.Ordinal))
            .ToList();
        check(fillStages.Count == 1 &&
              fillStages[0].Checks.Count == 3,
            "stage: fill batched per sheet with per-column checks");

        // No-sample seeds batch into one cells stage.
        var seedSpec = Parse(@"{
          ""title"": ""t"", ""language"": ""en"", ""capacity"": 50,
          ""sampleData"": false,
          ""entities"": [{ ""key"": ""e"", ""sheet"": ""S"",
            ""title"": ""S"",
            ""fields"": [
              { ""key"": ""id"", ""label"": ""Id"", ""type"": ""id"" },
              { ""key"": ""x"", ""label"": ""X"", ""type"": ""number"" },
              { ""key"": ""f1"", ""label"": ""F1"", ""type"": ""formula"", ""formula"": ""{x}-1"" },
              { ""key"": ""f2"", ""label"": ""F2"", ""type"": ""formula"", ""formula"": ""{x}-2"" }
            ], ""rows"": [] }]
        }");
        var seedPlan = DatabaseCompiler.Compile(seedSpec);
        var seedStages = seedPlan.Stages.Where(s =>
            s.Id.StartsWith("db-seed-", StringComparison.Ordinal))
            .ToList();
        check(seedStages.Count == 1 &&
              ((JArray)seedStages[0].Args["cells"]).Count == 3 &&
              seedStages[0].Checks.Count == 3,
            "stage: no-sample seeds batched into one cells stage");

        // validation.batch feature-arg gate fails closed.
        bool rejected = false;
        try
        {
            ExcelCapabilityPlan.ValidateFeatureArgs(
                "validation.batch", new JObject
                {
                    ["sheet"] = "S", ["address"] = "A5:A10",
                    ["items"] = new JArray(new JObject
                    {
                        ["capability"] = "range.clear_contents",
                        ["sheet"] = "S", ["address"] = "A5:A10"
                    })
                });
        }
        catch (ArgumentException) { rejected = true; }
        check(rejected,
            "stage: validation.batch refuses non-validation item");

        // Preview diff still promises totals rows from batched cells,
        // and the batch safety preview validates every item source.
        var shopSpecErrors = new List<string>();
        var shopSpec = DatabaseTemplates.Load("shop", new JObject(),
            out shopSpecErrors);
        var shopDiff = BuildPreviewDiff.Build(shopSpec,
            DatabaseCompiler.Compile(shopSpec));
        check(shopDiff.Entries.Any(e =>
                  e.Kind == PreviewDiffKind.TotalsRow &&
                  e.FormulaCells >= 1),
            "stage: preview diff totals rows survive cells batching");
        bool validBatchAccepted = true;
        try
        {
            ExcelCapabilityPlan.ValidateFeatureArgs(
                "validation.batch", new JObject
                {
                    ["sheet"] = "S", ["address"] = "A5:A10",
                    ["items"] = new JArray(
                        new JObject
                        {
                            ["capability"] = "validation.list",
                            ["sheet"] = "S", ["address"] = "A5:A10",
                            ["source"] = "\"الف,ب\""
                        },
                        new JObject
                        {
                            ["capability"] = "validation.decimal",
                            ["sheet"] = "S", ["address"] = "B5:B10",
                            ["min"] = "0", ["max"] = "10"
                        })
                });
        }
        catch (ArgumentException) { validBatchAccepted = false; }
        check(validBatchAccepted,
            "stage: validation.batch accepts typed items");
        bool badSourceRejected = false;
        try
        {
            ExcelCapabilityPlan.ValidateFeatureArgs(
                "validation.batch", new JObject
                {
                    ["sheet"] = "S", ["address"] = "A5:A10",
                    ["items"] = new JArray(new JObject
                    {
                        ["capability"] = "validation.list",
                        ["sheet"] = "S", ["address"] = "A5:A10",
                        ["source"] = "=SUM(A1:A2)"
                    })
                });
        }
        catch (ArgumentException) { badSourceRejected = true; }
        check(badSourceRejected,
            "stage: validation.batch refuses bad list source before apply");
    }
}
