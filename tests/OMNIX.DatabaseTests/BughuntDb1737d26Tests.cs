using System;
using System.Collections.Generic;
using OMNIX.Core.Agent.Database;

// db1737d26: ExcelAnalysis planner slice. Pipe sheet names passed
// the analysis/formula validators although the spec parser refuses
// them (formula safety reads 'a|b'!A1 as DDE, so plans died at
// apply); headers/filter criteria/DV choices skipped the unsafe-
// text guard sheet/pivot/chart names get; a DV choice starting
// with "=" turned the inline list source into a formula and
// folded/case duplicate choices slipped; pivot valueField, chart
// categoryField, sort keyField and filter/CF fieldName kept the
// caller's casing instead of the canonical header (rowFields /
// valueFields already canonicalised); lookup Address reversed
// when value column precedes match column, aggregation Address
// kept untrimmed column and allowed currency column == value
// column; WeightedAverage overflowed on huge equal weights
// (Allocate normalises, it did not), TryParseCurrency missed
// Arabic-script variants; ParseRange/ColumnIndex rejected
// fullwidth letters while fullwidth digits were accepted, CF
// operator was case-sensitive unlike every function name, and
// TryParseMonthKey lacked TryParse's bidi/fullwidth-dot paste
// tolerance.
internal static class BughuntDb1737d26Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        PipeSheet(); UnsafeText(); ValidationList(); CanonicalFields();
        LookupAggregationShape(); Money(); PasteShapes();
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static readonly List<string> Headers =
        new List<string> { "Province", "Amount", "Currency" };

    private static void PipeSheet()
    {
        Check(Throws(() => ExcelAnalysisPlanner.ValidateSheet("a|b")),
            "db1737: pipe sheet refused by analysis validator");
        Check(Throws(() => ExcelAnalysisPlanner.AggregationFormula(
                "sum", "a|b", "F", 5, 204, null, null)),
            "db1737: pipe sheet aggregation formula refused");
        Check(Throws(() => ExcelAnalysisPlanner.Lookup(
                "A2", "a|b", "B", "C", 5, 204, "مقدار")),
            "db1737: pipe sheet lookup refused");
        _eq("فروش", ExcelAnalysisPlanner.ValidateSheet("فروش"),
            "db1737: plain sheet still valid");
    }

    private static void UnsafeText()
    {
        Check(Throws(() => ExcelAnalysisPlanner.ValidateHeaders(
                new List<string> { "Name\u202E", "Amount" }, 2)),
            "db1737: bidi-override header refused");
        Check(Throws(() => ExcelAnalysisPlanner.ValidateHeaders(
                new List<string> { "Name\u007F", "Amount" }, 2)),
            "db1737: DEL header refused");
        Check(Throws(() => ExcelAnalysisPlanner.ValidateHeaders(
                new List<string> { "Name\uD800", "Amount" }, 2)),
            "db1737: lone-surrogate header refused");
        Check(Throws(() => ExcelAnalysisPlanner.Filter(
                "فروش", "A4:C204", Headers, "Province", "کابل\u2066")),
            "db1737: bidi-isolate filter criteria refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "G5:G204",
                new List<string> { "افغانی", "دالر\uFEFF" })),
            "db1737: BOM validation choice refused");
        // ZWNJ is legitimate Persian orthography, stays allowed.
        _eq(2, ExcelAnalysisPlanner.ValidateHeaders(
                new List<string> { "نام‌خانوادگی", "مبلغ" }, 2).Count,
            "db1737: ZWNJ header still valid");
    }

    private static void ValidationList()
    {
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "G5:G204",
                new List<string> { "=SUM(A1:A9)", "افغانی" })),
            "db1737: formula-looking first choice refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "G5:G204",
                new List<string> { "افغانی", "=A1" })),
            "db1737: formula-looking later choice refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "G5:G204",
                new List<string> { "Yes", "yes" })),
            "db1737: case-duplicate choices refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "G5:G204",
                new List<string> { "افغانی", "افغاني" })),
            "db1737: folded-duplicate choices refused");
        var plan = ExcelAnalysisPlanner.DataValidationList(
            "فروش", "G5:G204", new List<string> { "افغانی", "دالر" });
        _eq("افغانی,دالر", plan.Arg("source"),
            "db1737: plain choice list unchanged");
    }

    private static void CanonicalFields()
    {
        var pivot = ExcelAnalysisPlanner.Pivot("فروش", "A4:C204",
            Headers, new List<string> { "province" }, "AMOUNT",
            "sum", null, "E4", "Pivot1");
        _eq("Amount", pivot.Arg("valueField"),
            "db1737: pivot valueField canonical header spelling");
        var chart = ExcelAnalysisPlanner.Chart("فروش", "A4:C204",
            Headers, "PROVINCE", new List<string> { "amount" },
            "column", "t", "Chart1");
        _eq("Province", chart.Arg("categoryField"),
            "db1737: chart categoryField canonical header spelling");
        var sort = ExcelAnalysisPlanner.Sort("فروش", "A4:C204",
            Headers, "AMOUNT", false);
        _eq("Amount", sort.Arg("keyField"),
            "db1737: sort keyField canonical header spelling");
        var filter = ExcelAnalysisPlanner.Filter("فروش", "A4:C204",
            Headers, "PROVINCE", "کابل");
        _eq("Province", filter.Arg("fieldName"),
            "db1737: filter fieldName canonical header spelling");
        var cf = ExcelAnalysisPlanner.ConditionalFormat("فروش",
            "A4:C204", Headers, "AMOUNT", "greaterThan", 100m, null);
        _eq("Amount", cf.Arg("fieldName"),
            "db1737: CF fieldName canonical header spelling");
    }

    private static void LookupAggregationShape()
    {
        var lookup = ExcelAnalysisPlanner.Lookup("A2", "فروش",
            "F", "B", 5, 204, "مقدار");
        _eq("B5:F204", lookup.Address,
            "db1737: lookup address ordered when value precedes match");
        var agg = ExcelAnalysisPlanner.Aggregation("sum", "فروش",
            " f ", 5, 204, null, null, "مجموع");
        _eq("F5:F204", agg.Address,
            "db1737: aggregation address trimmed column");
        Check(Throws(() => ExcelAnalysisPlanner.AggregationFormula(
                "sum", "فروش", "F", 5, 204, "f", "افغانی")),
            "db1737: currency column == value column refused");
        Check(ExcelAnalysisPlanner.AggregationFormula(
                "sum", "فروش", "F", 5, 204, "G", "افغانی")
                .Contains("SUMIFS"),
            "db1737: separated aggregation still builds");
    }

    private static void Money()
    {
        decimal huge = 70000000000000000000000000000m;
        _eq(huge, MoneyMath.WeightedAverage(
                new[] { huge, huge }, new[] { 2m, 2m }),
            "db1737: weighted average huge equal weights no overflow");
        _eq(17.5m, MoneyMath.WeightedAverage(
                new[] { 10m, 20m }, new[] { 1m, 3m }),
            "db1737: weighted average ordinary unchanged");
        MoneyCurrency cur;
        Check(MoneyMath.TryParseCurrency("افغانى", out cur) &&
              cur == MoneyCurrency.Afn,
            "db1737: currency افغانى (Arabic yeh) parses");
        Check(MoneyMath.TryParseCurrency("دلار امريكايى", out cur) &&
              cur == MoneyCurrency.Usd,
            "db1737: currency دلار امريكايى parses");
        Check(MoneyMath.TryParseCurrency("دالر‌امریکایی", out cur) &&
              cur == MoneyCurrency.Usd,
            "db1737: currency ZWNJ form parses");
        Check(!MoneyMath.TryParseCurrency("یورو", out cur),
            "db1737: euro still refused");
    }

    private static void PasteShapes()
    {
        var bounds = ExcelAnalysisPlanner.ParseRange("Ａ４：Ｃ２０４", true);
        _eq("A4:C204", bounds.Address,
            "db1737: fullwidth range letters/colon normalise");
        _eq(6, ExcelAnalysisPlanner.ColumnIndex("ｆ"),
            "db1737: fullwidth column letter normalises");
        var cf = ExcelAnalysisPlanner.ConditionalFormat("فروش",
            "A4:C204", Headers, "Amount", "GreaterThan", 100m, null);
        _eq("greaterThan", cf.Arg("operator"),
            "db1737: CF operator case-insensitive canonical");
        int y, m;
        Check(JalaliGrouping.TryParseMonthKey("\u200F1403/07", out y, out m) &&
              y == 1403 && m == 7,
            "db1737: month key bidi paste artefact tolerated");
        Check(JalaliGrouping.TryParseMonthKey("1403．07", out y, out m) &&
              y == 1403 && m == 7,
            "db1737: month key fullwidth dot tolerated");
        Check(!JalaliGrouping.TryParseMonthKey("1403/13", out y, out m),
            "db1737: month key invalid month still refused");
    }
}
