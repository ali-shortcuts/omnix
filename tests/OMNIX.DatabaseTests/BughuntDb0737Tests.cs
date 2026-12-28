using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

// Database/Word/PPT bug-hunt regressions (base 34cfcac, cycle
// 2026-12-24 07:37 Kabul): chart adapter discarded the selected
// category/value fields (whole range plotted), pharmacy batch
// dimension missing from the نرخ ثابت snapshot.
internal static class BughuntDb0737Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static string Source(string rel)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = Path.Combine(root, rel);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        ChartSelectedFields();
        PivotCommaHeader();
        PharmacyBatchSnapshot();
        PharmacyTemplateBatch();
        PptRowHeightAutoGrowGuard();
        RequiredTextNotClear();
        EvenPageHeaderTrim();
        ExcelShapeTextJournal();
        AnalysisCaseDuplicatesAndFilterLiteral();
    }

    private static void ChartSelectedFields()
    {
        // Preview promised categories ولایت / values مبلغ only, but the
        // adapter dropped both fields and chart.create plotted the
        // whole A4:G204 range (every column a series).
        var headers = new[] { "ولایت", "جنس", "مبلغ, افغانی", "تعداد" };
        var chart = ExcelAnalysisPlanner.Chart("فروش", "A4:D204", headers,
            "ولایت", new[] { "مبلغ, افغانی" }, "column", "عنوان", "SalesChart");
        var args = (JObject)ExcelAnalysisCapabilityAdapter
            .ToCapabilityJson(chart)["args"];
        Check((string)args["categoryField"] == "ولایت",
            "bughunt-db0737: chart adapter keeps categoryField",
            args.ToString());
        var values = args["valueFields"] as JArray;
        Check(values != null && values.Count == 1 &&
              (string)values[0] == "مبلغ, افغانی",
            "bughunt-db0737: chart adapter keeps valueFields (comma header intact)",
            args.ToString());
        // Preview validation parity: the capability accepts exactly
        // the selected-fields shape and refuses broken selections.
        Check(!Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "chart.create", args)),
            "bughunt-db0737: chart.create selected fields validate");
        var pieArgs = (JObject)args.DeepClone();
        pieArgs["type"] = "pie";
        pieArgs["valueFields"] = new JArray("مبلغ, افغانی", "تعداد");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "chart.create", pieArgs)),
            "bughunt-db0737: pie with two value fields refused at preview");
        var overlap = (JObject)args.DeepClone();
        overlap["valueFields"] = new JArray("ولایت");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "chart.create", overlap)),
            "bughunt-db0737: category repeated as value refused at preview");
        var half = (JObject)args.DeepClone();
        half.Remove("valueFields");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "chart.create", half)),
            "bughunt-db0737: category without values refused at preview");
        // Planner refuses the category as its own value series too.
        Check(Throws(() => ExcelAnalysisPlanner.Chart("فروش", "A4:D204",
                headers, "ولایت", new[] { "ولایت" }, "column", "", "C1")),
            "bughunt-db0737: planner refuses category as value field");
        // Engine honours the selection instead of SetSourceData(range).
        string engine = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("categoryField") &&
              engine.Contains("NewSeries") &&
              // Round 17: CountForHost cache miss must count Items,
              // never call itself with the identical argument
              // (StackOverflowException in workspace-startup
              // Prelude via OfficeReference.Search).
              engine.Contains("count = Items.Count(x => x.Host == host)") &&
              !engine.Contains("count = CountForHost(host)"),
            "bughunt-db0737: chart.create builds series from selected fields");
    }

    private static void PivotCommaHeader()
    {
        // Row fields were comma-joined in the plan and comma-split in
        // the adapter: a header containing a comma became two bogus
        // pivot fields.
        var headers = new[] { "ولایت, مرکز", "جنس", "مبلغ" };
        var pivot = ExcelAnalysisPlanner.Pivot("فروش", "A4:C204", headers,
            new[] { "ولایت, مرکز" }, "مبلغ", "sum", "گزارش", "A1", "PivotSales");
        var args = (JObject)ExcelAnalysisCapabilityAdapter
            .ToCapabilityJson(pivot)["args"];
        var rows = args["rowFields"] as JArray;
        Check(rows != null && rows.Count == 1 &&
              (string)rows[0] == "ولایت, مرکز",
            "bughunt-db0737: pivot rowField comma header intact",
            args.ToString());
    }

    private const string Medicines =
        "\"key\":\"medicines\",\"sheet\":\"دواها\",\"title\":\"دواها\",\"fields\":[" +
        "{\"key\":\"name\",\"label\":\"نام دوا\",\"type\":\"text\",\"required\":true}," +
        "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"پته\",\"بوتل\"]}," +
        "{\"key\":\"batch\",\"label\":\"نمبر بچ\",\"type\":\"text\",\"required\":true}," +
        "{\"key\":\"sell_price\",\"label\":\"قیمت فروش فی واحد (افغانی)\",\"type\":\"money\"}]," +
        "\"rows\":[{\"name\":\"پاراسیتامول\",\"unit\":\"پته\",\"batch\":\"B001\",\"sell_price\":50}," +
        "{\"name\":\"پاراسیتامول\",\"unit\":\"پته\",\"batch\":\"B002\",\"sell_price\":65}]";

    private static string PharmacySpec(string snapshotExtra)
    {
        return "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[{" + Medicines + "}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"medicine\",\"label\":\"دوا\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"medicines\",\"field\":\"name\"}}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"choice\",\"choices\":[\"پته\",\"بوتل\"]}," +
            "{\"key\":\"batch\",\"label\":\"نمبر بچ\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"unit_price\",\"label\":\"نرخ ثابت هر فروش فی واحد (افغانی)\",\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"medicines\",\"matchField\":\"name\",\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\"," +
            snapshotExtra + "\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\",\"formula\":\"{qty}*{unit_price}\",\"total\":true}]," +
            "\"rows\":[{\"medicine\":\"پاراسیتامول\",\"unit\":\"پته\",\"batch\":\"B002\",\"qty\":2}," +
            "{\"medicine\":\"پاراسیتامول\",\"unit\":\"پته\",\"batch\":\"B001\",\"qty\":1}]}]}";
    }

    private static void PharmacyBatchSnapshot()
    {
        // Same medicine+unit in two batches at two prices is two
        // catalogue rows (stock already matched batch); the نرخ ثابت
        // snapshot matched name+unit only, so a B002 sale stored the
        // B001 rate. also2* was silently ignored by the parser.
        var spec = Parse(PharmacySpec(
            "\"also2MatchField\":\"batch\",\"also2SelfField\":\"batch\","),
            "bughunt-db0737: name+unit+batch snapshot spec parses");
        if (spec != null)
        {
            var sales = spec.Entity("sales");
            Check(Convert.ToDouble(sales.Rows[0]["unit_price"]) == 65,
                "bughunt-db0737: B002 sale snapshots B002 rate 65",
                Convert.ToString(sales.Rows[0]["unit_price"]));
            Check(Convert.ToDouble(sales.Rows[1]["unit_price"]) == 50,
                "bughunt-db0737: B001 sale snapshots B001 rate 50",
                Convert.ToString(sales.Rows[1]["unit_price"]));
            string args = string.Join(" ", DatabaseCompiler.Compile(spec)
                .Stages.Select(s => s.Args.ToString(
                    Newtonsoft.Json.Formatting.None)));
            Check(args.Contains("MATCH(1,INDEX((") &&
                  args.Split(new[] { "MATCH(1,INDEX((" },
                      StringSplitOptions.None).Length > 1,
                "bughunt-db0737: نرخ فعلی helper matches name+unit+batch");
            // Three equality factors in the composite MATCH.
            int factors = args.Split(new[] { ")*(" },
                StringSplitOptions.None).Length - 1;
            Check(factors >= 2,
                "bughunt-db0737: helper formula has three key factors",
                factors + " joins");
        }
        // Half a third dimension is a repair hint, never silent.
        List<string> errors;
        var half = DatabaseSpecParser.Parse(
            PharmacySpec("\"also2MatchField\":\"batch\","),
            out errors);
        Check(half == null && errors.Any(e => e.Contains("also2SelfField")),
            "bughunt-db0737: half also2 snapshot key rejected",
            string.Join("; ", errors));
        // Exact name+unit+batch duplicate still rejects.
        var dup = DatabaseSpecParser.Parse(
            PharmacySpec(
                "\"also2MatchField\":\"batch\",\"also2SelfField\":\"batch\",")
                .Replace("\"batch\":\"B002\",\"sell_price\":65",
                         "\"batch\":\"B001\",\"sell_price\":65"),
            out errors);
        Check(dup == null && errors.Any(e => e.Contains("duplicate")),
            "bughunt-db0737: exact name+unit+batch duplicate rejected",
            string.Join("; ", errors));
    }

    private static void PharmacyTemplateBatch()
    {
        List<string> errors;
        var spec = DatabaseTemplates.Load("pharmacy", new JObject(),
            out errors);
        Check(spec != null, "bughunt-db0737: pharmacy template loads",
            string.Join("; ", errors));
        if (spec == null) return;
        var rate = spec.Entity("sales").Field("unit_price");
        Check(rate.SnapshotAlso2MatchField == "batch" &&
              rate.SnapshotAlso2SelfField == "batch",
            "bughunt-db0737: pharmacy snapshot matches name+unit+batch");
        var plan = DatabaseCompiler.Compile(spec);
        Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
            "bughunt-db0737: pharmacy within stage bound",
            plan.Stages.Count + " stages");
    }

    private static JournalPptTableState TableState(double height,
        double width)
    {
        return new JournalPptTableState
        {
            Rows = 1, Columns = 1,
            CellTexts = new List<string> { "متن" },
            RowHeights = new List<double> { height },
            ColumnWidths = new List<double> { width },
            HorzBanding = -1, VertBanding = -1, FirstRow = -1,
            LastRow = -1, FirstColumn = -1, LastColumn = -1
        };
    }

    private static void PptRowHeightAutoGrowGuard()
    {
        // Apply accepts PowerPoint auto-growing a row to fit text
        // (verify >= requested-0.5), but the revert guard demanded
        // the requested height exactly: Reject refused forever on a
        // table nothing had changed.
        Check(PowerPointFidelity.GuardMatchesTable(
                TableState(40, 100), TableState(10, 100)),
            "bughunt-db0737: auto-grown row height still guards");
        Check(!PowerPointFidelity.GuardMatchesTable(
                TableState(5, 100), TableState(10, 100)),
            "bughunt-db0737: shrunk row height refuses revert");
        Check(!PowerPointFidelity.GuardMatchesTable(
                TableState(40, 90), TableState(10, 100)),
            "bughunt-db0737: changed column width refuses revert");
        string adapter = Source(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        int widths = adapter.IndexOf("Restore column widths",
            StringComparison.Ordinal);
        int texts = adapter.IndexOf("Restore cell texts",
            StringComparison.Ordinal);
        int heights = adapter.IndexOf("Restore row heights last",
            StringComparison.Ordinal);
        Check(widths >= 0 && texts > widths && heights > texts,
            "bughunt-db0737: revert order widths, texts, heights last");
        Check(adapter.Contains("size restore failed"),
            "bughunt-db0737: size restore failure is surfaced");
    }

    private static void RequiredTextNotClear()
    {
        // Absent/null/non-string text used to clear shape/cell/notes/
        // header text exactly like an explicit "" — a forgotten
        // argument erased content behind an innocuous preview.
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "shape.text",
                new JObject { ["shape"] = "Title 1" })),
            "bughunt-db0737: excel shape.text absent text refused");
        Check(Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "shape.text",
                new JObject { ["shape"] = "Title 1",
                              ["text"] = new JObject() })),
            "bughunt-db0737: excel shape.text object text refused");
        Check(!Throws(() => ExcelCapabilityPlan.ValidateFeatureArgs(
                "shape.text",
                new JObject { ["shape"] = "Title 1", ["text"] = "" })),
            "bughunt-db0737: excel shape.text explicit clear allowed");
        string engine = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("RequiredText") &&
              engine.Contains("Clear "),
            "bughunt-db0737: required-text preview names explicit clear");
        string extensions = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        Check(extensions.Contains("RequiredText"),
            "bughunt-db0737: excel/word extension text is required");
    }

    private static void EvenPageHeaderTrim()
    {
        // Even-page apply trims via CleanField; preview and journal
        // AfterText kept the raw spaced text, so Reject compared
        // live trimmed vs raw and refused immediately.
        Check(WordLane.CleanField("\tReport  ", "text", 2000, false)
                == "Report",
            "bughunt-db0737: even-page applied text is trimmed");
        string engine = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string adapter = Source(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(engine.Contains("AppliedHeaderFooterText") &&
              adapter.Contains("AppliedHeaderFooterText"),
            "bughunt-db0737: preview+snapshot store applied header text");
    }

    private static void ExcelShapeTextJournal()
    {
        // Excel shape.text had no journal snapshot at all (no address
        // in its args): Reject was silently unavailable.
        var entry = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\docs\book.xlsx"),
            Snapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelShapeText,
                Sheet = "فروش", ShapeName = "Title 1", ShapeId = 7,
                BeforeText = "قدیم", AfterText = "جدید"
            }
        };
        Check(entry.Reversible,
            "bughunt-db0737: excel shape text snapshot reversible");
        entry.Snapshot.ShapeId = 0;
        Check(!entry.Reversible,
            "bughunt-db0737: excel shape text without id not reversible");
        string adapter = Source(
            "src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        Check(adapter.Contains("ExcelShapeText") &&
              adapter.Contains("shape.text"),
            "bughunt-db0737: excel shape text captured and reverted");
        string word = Source(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(word.Contains("\"table.cell_text\""),
            "bughunt-db0737: word table cell text snapshot captured");
    }

    private static void AnalysisCaseDuplicatesAndFilterLiteral()
    {
        // Header matching is case-insensitive, duplicate checks were
        // case-sensitive: Province+province passed as two fields.
        Check(Throws(() => ExcelAnalysisPlanner.Pivot("فروش", "A4:C204",
                new[] { "Province", "جنس", "مبلغ" },
                new[] { "Province", "province" }, "مبلغ", "sum",
                "گزارش", "A1", "P1")),
            "bughunt-db0737: pivot case-variant duplicate refused");
        Check(Throws(() => ExcelAnalysisPlanner.Chart("فروش", "A4:C204",
                new[] { "Province", "Amount", "تعداد" },
                "Province", new[] { "Amount", "amount" },
                "column", "", "C1")),
            "bughunt-db0737: chart case-variant duplicate refused");
        // Filter preview promises a literal match; AutoFilter treats
        // * ? ~ as wildcards and leading > as comparison.
        var filter = ExcelAnalysisPlanner.Filter("فروش", "A4:C204",
            new[] { "مشتری", "جنس", "مبلغ" }, "مشتری", "احمد*");
        Check(filter.Arg("criteria") == "=احمد~*",
            "bughunt-db0737: filter wildcard criteria escaped literal",
            filter.Arg("criteria"));
        var gt = ExcelAnalysisPlanner.Filter("فروش", "A4:C204",
            new[] { "مشتری", "جنس", "مبلغ" }, "مشتری", ">100");
        Check(gt.Arg("criteria") == "=>100",
            "bughunt-db0737: filter operator criteria escaped literal",
            gt.Arg("criteria"));
        Check(filter.PreviewEn.Contains("احمد*"),
            "bughunt-db0737: filter preview shows literal criteria");
    }
}
