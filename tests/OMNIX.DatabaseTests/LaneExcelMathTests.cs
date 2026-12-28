using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Diagnostics;
using Newtonsoft.Json.Linq;

// Lane 2/13 Excel formulas/math/data: whitelist analysis planner
// (pivot/chart/table/sort/filter/conditional/validation/lookup/
// aggregation) with fa preview + confirm + readback, Office-2013
// formula goldens, currency-separated money math properties, and
// Jalali month grouping. Deterministic seeds; invariants over examples.
internal static class LaneExcelMathTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static void Throws(Action action, string name)
    {
        try { action(); Check(false, name, "no exception"); }
        catch (ArgumentException) { Check(true, name); }
        catch (InvalidOperationException) { Check(true, name); }
    }

    // Afghan Dari headings, as inspected from a real sheet header row.
    private static readonly string[] Headers =
        { "تاریخ", "مشتری", "ولایت", "جنس", "تعداد", "مبلغ", "واحد پول" };

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        PlannerHappyPaths();
        PlannerRejects();
        AggregationGoldens();
        CatalogueCompatibility();
        MoneyProperties();
        CurrencySeparation();
        JalaliGroupingTests();
        ReadbackVerifiers();
        CapabilityAdapterTests();
        FormulaBughunt2107();
    }

    private static void PlannerHappyPaths()
    {
        var pivot = ExcelAnalysisPlanner.Pivot("فروش", "A4:G204", Headers,
            new[] { "ولایت" }, "مبلغ", "sum", "گزارش", "A1", "PivotSales");
        _eq("pivot.create", pivot.CapabilityId, "excel pivot capability id");
        Check(pivot.RequiresConfirmation, "excel pivot requires confirmation");
        Check(pivot.PreviewFa.Contains("«ولایت»") && pivot.PreviewFa.Contains("«مبلغ»"),
            "excel pivot fa preview names Dari headings", pivot.PreviewFa);
        Check(pivot.ReadbackChecksFa.Count >= 2 && pivot.ReadbackChecksEn.Count >= 2,
            "excel pivot readback checks fa+en");
        _eq("[\"ولایت\"]", pivot.Arg("rowFields"), "excel pivot row field arg (JSON list)");

        var chart = ExcelAnalysisPlanner.Chart("فروش", "A4:G204", Headers,
            "ولایت", new[] { "مبلغ" }, "column", "فروش ولایت‌ها", "SalesChart");
        _eq("chart.create", chart.CapabilityId, "excel chart capability id");
        Check(chart.PreviewFa.Contains("ستونی"), "excel chart fa preview type", chart.PreviewFa);

        var pie = ExcelAnalysisPlanner.Chart("فروش", "A4:G204", Headers,
            "جنس", new[] { "تعداد" }, "pie", "", "ShareChart");
        _eq("pie", pie.Arg("type"), "excel pie single series ok");

        var table = ExcelAnalysisPlanner.Table("فروش", "A4:G204", Headers,
            "SalesTable", null);
        _eq("table.create", table.CapabilityId, "excel table capability id");
        _eq("TableStyleMedium2", table.Arg("style"), "excel table default style");

        var sort = ExcelAnalysisPlanner.Sort("فروش", "A4:G204", Headers, "مبلغ", true);
        _eq("sort.range", sort.CapabilityId, "excel sort capability id");
        _eq("6", sort.Arg("keyColumn"), "excel sort key column from header position");
        Check(sort.PreviewFa.Contains("ترتیب سطرها عوض می‌شود"),
            "excel sort preview warns rows reorder", sort.PreviewFa);

        var filter = ExcelAnalysisPlanner.Filter("فروش", "A4:G204", Headers,
            "ولایت", "کابل");
        _eq("filter.apply", filter.CapabilityId, "excel filter capability id");
        _eq("3", filter.Arg("field"), "excel filter field index");
        Check(filter.PreviewFa.Contains("حذف نمی‌شود"),
            "excel filter preview says nothing deleted", filter.PreviewFa);

        var cond = ExcelAnalysisPlanner.ConditionalFormat("فروش", "A4:G204",
            Headers, "مبلغ", "greaterThan", 100000m, "#FCE4E4");
        _eq("conditional.cell_value", cond.CapabilityId, "excel conditional capability id");
        _eq("F5:F204", cond.Address, "excel conditional skips header row");

        var list = ExcelAnalysisPlanner.DataValidationList("فروش", "G5:G204",
            new[] { "افغانی", "دالر" });
        _eq("validation.list", list.CapabilityId, "excel validation list capability id");
        _eq("افغانی,دالر", list.Arg("source"), "excel validation currency choices");

        var whole = ExcelAnalysisPlanner.DataValidationNumber("فروش", "E5:E204",
            true, 1m, 10000m);
        _eq("validation.whole_number", whole.CapabilityId, "excel validation whole id");

        var lookup = ExcelAnalysisPlanner.Lookup("$D5", "اجناس", "B", "E", 5, 204,
            "قیمت فی واحد");
        _eq("formula.write", lookup.CapabilityId, "excel lookup capability id");
        Check(lookup.Formula.Contains("INDEX(") && lookup.Formula.Contains("MATCH("),
            "excel lookup is INDEX/MATCH", lookup.Formula);
        Check(!lookup.Formula.Contains("XLOOKUP"),
            "excel lookup never XLOOKUP", lookup.Formula);
        Check(FormulaCatalog.IsCompatibleWith(lookup.Formula, 15),
            "excel lookup Office 2013 compatible", lookup.Formula);

        var agg = ExcelAnalysisPlanner.Aggregation("sum", "فروش", "F", 5, 204,
            "G", "افغانی", "مبلغ");
        Check(agg.PreviewFa.Contains("فقط برای «افغانی»"),
            "excel aggregation preview states currency separation", agg.PreviewFa);
    }

    private static void PlannerRejects()
    {
        Throws(() => ExcelAnalysisPlanner.Pivot("فروش", "A4:G204", Headers,
            new[] { "شهر" }, "مبلغ", "sum", "گزارش", "A1", "P"),
            "excel pivot rejects unknown field");
        Throws(() => ExcelAnalysisPlanner.Pivot("فروش", "A4:G204", Headers,
            new[] { "ولایت" }, "مبلغ", "stdev", "گزارش", "A1", "P"),
            "excel pivot rejects non-whitelist function");
        Throws(() => ExcelAnalysisPlanner.Pivot("فروش", "A4:G204", Headers,
            new[] { "ولایت" }, "مبلغ", "sum", "فروش", "C10", "P"),
            "excel pivot rejects destination inside source");
        Throws(() => ExcelAnalysisPlanner.Pivot("فروش", "A4:G204", Headers,
            new[] { "ولایت" }, "مبلغ", "sum", "گزارش", "A1:C3", "P"),
            "excel pivot rejects multi-cell destination");
        Throws(() => ExcelAnalysisPlanner.Chart("فروش", "A4:G204", Headers,
            "ولایت", new[] { "مبلغ", "تعداد" }, "pie", "", "C"),
            "excel pie rejects multiple series");
        Throws(() => ExcelAnalysisPlanner.Chart("فروش", "A4:G204", Headers,
            "ولایت", new[] { "مبلغ" }, "radar", "", "C"),
            "excel chart rejects non-whitelist type");
        Throws(() => ExcelAnalysisPlanner.Table("فروش", "A4:G204", Headers,
            "جدول فروش", null),
            "excel table rejects spaced/Dari table name");
        Throws(() => ExcelAnalysisPlanner.Table("فروش", "A4:G204", Headers,
            "A1", null),
            "excel table rejects address-like name");
        Throws(() => ExcelAnalysisPlanner.Table("فروش", "A4:G204", Headers,
            "T", "MyStyle"),
            "excel table rejects non-built-in style");
        Throws(() => ExcelAnalysisPlanner.Sort("فروش", "A4:G204", Headers,
            "ناموجود", false),
            "excel sort rejects unknown key field");
        Throws(() => ExcelAnalysisPlanner.Filter("فروش", "A4:G204", Headers,
            "ولایت", "=SUM(A1:A9)"),
            "excel filter rejects formula criteria");
        Throws(() => ExcelAnalysisPlanner.ConditionalFormat("فروش", "A4:G204",
            Headers, "مبلغ", "between", 5m, "#FFF2CC"),
            "excel conditional rejects unsupported operator");
        Throws(() => ExcelAnalysisPlanner.ConditionalFormat("فروش", "A4:G204",
            Headers, "مبلغ", "equal", 5m, "red"),
            "excel conditional rejects non-hex fill");
        Throws(() => ExcelAnalysisPlanner.DataValidationList("فروش", "G5:G204",
            new[] { "افغانی,دالر" }),
            "excel validation rejects comma inside choice");
        Throws(() => ExcelAnalysisPlanner.DataValidationList("فروش", "G5:G204",
            new[] { "افغانی", "افغانی" }),
            "excel validation rejects duplicate choice");
        Throws(() => ExcelAnalysisPlanner.DataValidationNumber("فروش", "E5:E204",
            true, 10m, 1m),
            "excel validation rejects min>max");
        Throws(() => ExcelAnalysisPlanner.DataValidationNumber("فروش", "E5:E204",
            true, 0.5m, 10m),
            "excel validation rejects fractional whole bounds");
        // Range/sheet/header guards shared by every op.
        Throws(() => ExcelAnalysisPlanner.ParseRange("G204:A4", true),
            "excel range rejects reversed address");
        Throws(() => ExcelAnalysisPlanner.ParseRange("A:G", true),
            "excel range rejects whole columns");
        Throws(() => ExcelAnalysisPlanner.ParseRange("[Book2]Sheet1!A1:B2", true),
            "excel range rejects external workbook");
        Throws(() => ExcelAnalysisPlanner.ParseRange("A1:Z100000", true),
            "excel range rejects oversized range");
        Throws(() => ExcelAnalysisPlanner.ParseRange("A4:G4", true),
            "excel range rejects header-only range");
        Throws(() => ExcelAnalysisPlanner.ValidateSheet("فروش/خرید"),
            "excel sheet rejects slash");
        Throws(() => ExcelAnalysisPlanner.ValidateSheet(new string('x', 32)),
            "excel sheet rejects 32 chars");
        Throws(() => ExcelAnalysisPlanner.ValidateHeaders(
            new[] { "مبلغ", "مبلغ" }, 2),
            "excel headers reject duplicates");
        Throws(() => ExcelAnalysisPlanner.ValidateHeaders(Headers, 6),
            "excel headers reject width mismatch");
        Throws(() => ExcelAnalysisPlanner.Lookup("D5;DROP", "اجناس", "B", "E",
            5, 204, "قیمت"),
            "excel lookup rejects malformed key cell");
        Throws(() => ExcelAnalysisPlanner.AggregationFormula("sum", "فروش",
            "F", 5, 204, "G", null),
            "excel aggregation rejects half currency separation");
        Throws(() => ExcelAnalysisPlanner.AggregationFormula("mode", "فروش",
            "F", 5, 204, null, null),
            "excel aggregation rejects non-whitelist function");
    }

    private static void AggregationGoldens()
    {
        _eq("=SUM('فروش'!$F$5:$F$204)",
            ExcelAnalysisPlanner.AggregationFormula("sum", "فروش", "F", 5, 204, null, null),
            "excel agg sum golden");
        _eq("=IF(COUNT('فروش'!$F$5:$F$204)=0,\"\",AVERAGE('فروش'!$F$5:$F$204))",
            ExcelAnalysisPlanner.AggregationFormula("average", "فروش", "F", 5, 204, null, null),
            "excel agg average guarded golden");
        _eq("=IF(COUNT('فروش'!$F$5:$F$204)=0,\"\",MIN('فروش'!$F$5:$F$204))",
            ExcelAnalysisPlanner.AggregationFormula("min", "فروش", "F", 5, 204, null, null),
            "excel agg min guarded golden");
        _eq("=IF(COUNT('فروش'!$F$5:$F$204)=0,\"\",MEDIAN('فروش'!$F$5:$F$204))",
            ExcelAnalysisPlanner.AggregationFormula("median", "فروش", "F", 5, 204, null, null),
            "excel agg median guarded golden");
        _eq("=SUMIFS('فروش'!$F$5:$F$204,'فروش'!$G$5:$G$204,\"افغانی\")",
            ExcelAnalysisPlanner.AggregationFormula("sum", "فروش", "F", 5, 204, "G", "افغانی"),
            "excel agg AFN sum golden");
        _eq("=SUMIFS('فروش'!$F$5:$F$204,'فروش'!$G$5:$G$204,\"دالر\")",
            ExcelAnalysisPlanner.AggregationFormula("sum", "فروش", "F", 5, 204, "G", "دالر"),
            "excel agg USD sum golden");
        _eq("=IF(SUMPRODUCT(ISNUMBER('فروش'!$F$5:$F$204)*(IFERROR(('فروش'!$G$5:$G$204=\"افغانی\"),0)))=0,\"\",AGGREGATE(14,6,'فروش'!$F$5:$F$204/(('فروش'!$G$5:$G$204=\"افغانی\")*ISNUMBER('فروش'!$F$5:$F$204)),1))",
            ExcelAnalysisPlanner.AggregationFormula("max", "فروش", "F", 5, 204, "G", "افغانی"),
            "excel agg AFN max AGGREGATE golden (no MAXIFS)");
        _eq("=IF(SUMPRODUCT(ISNUMBER('فروش'!$F$5:$F$204)*(IFERROR(('فروش'!$G$5:$G$204=\"دالر\"),0)))=0,\"\",AGGREGATE(15,6,'فروش'!$F$5:$F$204/(('فروش'!$G$5:$G$204=\"دالر\")*ISNUMBER('فروش'!$F$5:$F$204)),1))",
            ExcelAnalysisPlanner.AggregationFormula("min", "فروش", "F", 5, 204, "G", "دالر"),
            "excel agg USD min AGGREGATE golden (no MINIFS)");
        string median = ExcelAnalysisPlanner.AggregationFormula(
            "median", "فروش", "F", 5, 204, "G", "افغانی");
        Check(median.Contains("AGGREGATE(16,6,") && median.EndsWith(",0.5))"),
            "excel agg median via percentile 0.5", median);
        foreach (string fn in new[] { "sum", "average", "count", "min", "max", "median" })
        {
            string plain = ExcelAnalysisPlanner.AggregationFormula(
                fn, "فروش", "F", 5, 204, null, null);
            string separated = ExcelAnalysisPlanner.AggregationFormula(
                fn, "فروش", "F", 5, 204, "G", "افغانی");
            Check(FormulaCatalog.IsCompatibleWith(plain, 15) &&
                  FormulaCatalog.IsCompatibleWith(separated, 15),
                "excel agg " + fn + " Office 2013 compatible",
                plain + " | " + separated);
        }
        Check(!OfficeCompatibility.FunctionAvailable("MAXIFS", 15) &&
              !OfficeCompatibility.FunctionAvailable("XLOOKUP", 15) &&
              OfficeCompatibility.FunctionAvailable("AGGREGATE", 15) &&
              OfficeCompatibility.FunctionAvailable("RANK.EQ", 15) &&
              OfficeCompatibility.FunctionAvailable("MEDIAN", 15),
            "excel compatibility table gates new functions, allows 2013 set");
    }

    private static void CatalogueCompatibility()
    {
        var extra = ExcelAnalysisPlanner.ExtraPatterns();
        Check(extra.Count >= 10, "excel extra catalogue patterns count",
            extra.Count.ToString());
        foreach (var pattern in extra)
        {
            Check(FormulaCatalog.IsCompatibleWith(pattern.ExcelExample, 15),
                "excel pattern Office2013: " + pattern.NameEn, pattern.ExcelExample);
            Check(!string.IsNullOrEmpty(pattern.NameFa),
                "excel pattern Dari heading: " + pattern.NameEn);
            Check(!pattern.ExcelExample.Contains("XLOOKUP") &&
                  !pattern.ExcelExample.Contains("MAXIFS") &&
                  !pattern.ExcelExample.Contains("UNIQUE("),
                "excel pattern no new-Office functions: " + pattern.NameEn,
                pattern.ExcelExample);
        }
        // Existing catalogue stays compatible alongside the new patterns.
        foreach (var pattern in FormulaCatalogue.Patterns())
            Check(FormulaCatalog.IsCompatibleWith(pattern.ExcelExample, 15),
                "excel existing pattern Office2013: " + pattern.NameEn,
                pattern.ExcelExample);
    }

    private static void MoneyProperties()
    {
        // Excel ROUND: half away from zero, both signs.
        _eq(3m, MoneyMath.RoundExcel(2.5m, 0), "money round 2.5 up");
        _eq(-3m, MoneyMath.RoundExcel(-2.5m, 0), "money round -2.5 away from zero");
        _eq(2.68m, MoneyMath.RoundExcel(2.675m, 2), "money round cents half up");
        _eq(1500m, MoneyMath.Round(1499.5m, MoneyCurrency.Afn), "money AFN whole");
        _eq(12.35m, MoneyMath.Round(12.345m, MoneyCurrency.Usd), "money USD cents");

        var rng = new Random(14030715);
        bool idempotent = true, bounded = true, allocExact = true, allocFair = true;
        for (int i = 0; i < 2000; i++)
        {
            decimal value = (decimal)(rng.NextDouble() * 2000000 - 1000000);
            foreach (MoneyCurrency currency in new[] { MoneyCurrency.Afn, MoneyCurrency.Usd })
            {
                decimal once = MoneyMath.Round(value, currency);
                if (MoneyMath.Round(once, currency) != once) idempotent = false;
                decimal unit = currency == MoneyCurrency.Afn ? 1m : 0.01m;
                if (Math.Abs(once - value) > unit / 2m + 0.0000001m) bounded = false;
            }
            int n = 1 + rng.Next(8);
            var weights = new decimal[n];
            for (int k = 0; k < n; k++) weights[k] = rng.Next(0, 1000);
            if (weights.All(w => w == 0m)) weights[0] = 1m;
            MoneyCurrency cur = rng.Next(2) == 0 ? MoneyCurrency.Afn : MoneyCurrency.Usd;
            decimal total = (decimal)(rng.NextDouble() * 100000 - 20000);
            decimal[] parts = MoneyMath.Allocate(total, weights, cur);
            if (parts.Sum() != MoneyMath.Round(total, cur)) allocExact = false;
            decimal weightSum = weights.Sum();
            decimal unit2 = cur == MoneyCurrency.Afn ? 1m : 0.01m;
            for (int k = 0; k < n; k++)
            {
                decimal exact = MoneyMath.Round(total, cur) * weights[k] / weightSum;
                if (Math.Abs(parts[k] - exact) > unit2) allocFair = false;
                if (weights[k] == 0m && parts[k] != 0m) allocFair = false;
            }
        }
        Check(idempotent, "money rounding idempotent (2000 fuzz)");
        Check(bounded, "money rounding error <= half unit (2000 fuzz)");
        Check(allocExact, "money allocation parts sum to total exactly (2000 fuzz)");
        Check(allocFair, "money allocation within one unit of exact share (2000 fuzz)");

        // Hand case: 100 AFN across three equal pumps -> 34/33/33.
        var thirds = MoneyMath.Allocate(100m, new[] { 1m, 1m, 1m }, MoneyCurrency.Afn);
        _eq("34,33,33", string.Join(",", thirds), "money allocation thirds");
        Throws(() => MoneyMath.Allocate(100m, new[] { 0m, 0m }, MoneyCurrency.Afn),
            "money allocation rejects all-zero weights");
        Throws(() => MoneyMath.Allocate(100m, new[] { 1m, -1m }, MoneyCurrency.Afn),
            "money allocation rejects negative weight");

        _eq(7000m, MoneyMath.Convert(100m, MoneyCurrency.Usd, MoneyCurrency.Afn, 70m),
            "money convert USD->AFN at explicit rate");
        _eq(100m, MoneyMath.Convert(7000m, MoneyCurrency.Afn, MoneyCurrency.Usd, 70m),
            "money convert AFN->USD at explicit rate");
        Throws(() => MoneyMath.Convert(100m, MoneyCurrency.Usd, MoneyCurrency.Afn, 0m),
            "money convert rejects zero rate");
        Check(MoneyMath.PercentChange(0m, 50m) == null,
            "money percent change blank on zero base");
        _eq(0.25m, MoneyMath.PercentChange(200m, 250m).Value,
            "money percent change value");
        Check(MoneyMath.WeightedAverage(new[] { 10m, 20m }, new[] { 0m, 0m }) == null,
            "money weighted average blank on zero weight");
        _eq(17.5m, MoneyMath.WeightedAverage(
            new[] { 10m, 20m }, new[] { 1m, 3m }).Value,
            "money weighted average value");
    }

    private static void CurrencySeparation()
    {
        MoneyCurrency parsed;
        Check(MoneyMath.TryParseCurrency("افغانی", out parsed) &&
              parsed == MoneyCurrency.Afn, "currency parse افغانی");
        Check(MoneyMath.TryParseCurrency("دالر", out parsed) &&
              parsed == MoneyCurrency.Usd, "currency parse دالر");
        Check(MoneyMath.TryParseCurrency("USD", out parsed) &&
              parsed == MoneyCurrency.Usd, "currency parse USD");
        Check(!MoneyMath.TryParseCurrency("یورو", out parsed),
            "currency parse rejects unknown");

        var rng = new Random(20261221);
        bool separated = true;
        for (int trial = 0; trial < 200; trial++)
        {
            var rows = new List<MoneyMath.MoneyRow>();
            decimal afn = 0m, usd = 0m;
            int count = rng.Next(0, 50);
            for (int i = 0; i < count; i++)
            {
                bool isUsd = rng.Next(2) == 0;
                decimal amount = (decimal)(rng.NextDouble() * 10000);
                rows.Add(new MoneyMath.MoneyRow
                {
                    Currency = isUsd ? MoneyCurrency.Usd : MoneyCurrency.Afn,
                    Amount = amount
                });
                if (isUsd) usd += MoneyMath.Round(amount, MoneyCurrency.Usd);
                else afn += MoneyMath.Round(amount, MoneyCurrency.Afn);
            }
            var totals = MoneyMath.SumByCurrency(rows);
            decimal gotAfn, gotUsd;
            totals.TryGetValue(MoneyCurrency.Afn, out gotAfn);
            totals.TryGetValue(MoneyCurrency.Usd, out gotUsd);
            if (gotAfn != afn || gotUsd != usd) separated = false;
            // A mixed ledger must refuse a single total.
            if (afn != 0m && usd != 0m)
            {
                MoneyCurrency single;
                try
                {
                    MoneyMath.RequireSingleCurrencyTotal(rows, out single);
                    separated = false;
                }
                catch (InvalidOperationException) { }
            }
        }
        Check(separated, "currency AFN/USD never summed together (200 fuzz ledgers)");
    }

    private static void JalaliGroupingTests()
    {
        _eq("1403/07", JalaliGrouping.MonthKey(1403, 7), "jalali month key padded");
        _eq("1403/07", JalaliGrouping.MonthKeyOf("1403/07/15"), "jalali month key of date");
        _eq("میزان 1403", JalaliGrouping.MonthHeadingFa(1403, 7),
            "jalali month Dari heading");
        int y, m;
        Check(JalaliGrouping.TryParseMonthKey("۱۴۰۳/۰۷", out y, out m) && y == 1403 && m == 7,
            "jalali month key Persian digits");
        Check(!JalaliGrouping.TryParseMonthKey("1403/13", out y, out m),
            "jalali month key rejects month 13");

        string first, last;
        JalaliGrouping.MonthRange(1403, 12, out first, out last);
        _eq("1403/12/01", first, "jalali Hut range start leap year");
        _eq("1403/12/30", last, "jalali Hut range end leap year (30)");
        JalaliGrouping.MonthRange(1404, 12, out first, out last);
        _eq("1404/12/29", last, "jalali Hut range end non-leap (29)");
        JalaliGrouping.MonthRange(1403, 6, out first, out last);
        _eq("1403/06/31", last, "jalali Sonbola range end (31)");

        // Day clamping: 31st of a 31-day month +1 month lands on 30th.
        _eq("1403/07/30", JalaliGrouping.AddMonths("1403/06/31", 1),
            "jalali add months clamps 31->30");
        _eq("1404/01/30", JalaliGrouping.AddMonths("1403/12/30", 1),
            "jalali add months across year");
        _eq("1402/12/29", JalaliGrouping.AddMonths("1403/01/31", -1),
            "jalali add months backwards clamps to Hut 29");
        _eq("1405/07/15", JalaliGrouping.AddMonths("1403/07/15", 24),
            "jalali add 24 months");
        Throws(() => JalaliGrouping.AddMonths("1600/12/01", 1),
            "jalali add months rejects leaving supported range");

        // Month keys sort chronologically as plain text across years.
        var keys = new List<string>();
        for (int year = 1402; year <= 1405; year++)
            for (int month = 1; month <= 12; month++)
                keys.Add(JalaliGrouping.MonthKey(year, month));
        var shuffled = keys.OrderBy(k => k.GetHashCode()).ToList();
        shuffled.Sort(StringComparer.Ordinal);
        Check(shuffled.SequenceEqual(keys),
            "jalali month keys text-sort chronologically");
        // AddMonths(+1) then MonthKey advances by exactly one key step.
        bool steps = true;
        string cursor = "1403/01/15";
        for (int i = 0; i < 36; i++)
        {
            string next = JalaliGrouping.AddMonths(cursor, 1);
            if (string.CompareOrdinal(JalaliGrouping.MonthKeyOf(next),
                    JalaliGrouping.MonthKeyOf(cursor)) <= 0) steps = false;
            cursor = next;
        }
        Check(steps, "jalali add-months month keys strictly advance (36 steps)");
    }

    private static void ReadbackVerifiers()
    {
        Check(ExcelAnalysisPlanner.VerifySorted(
            new decimal?[] { 1m, 2m, 2m, 5m, null, null }, false),
            "readback sorted ascending blanks last");
        Check(ExcelAnalysisPlanner.VerifySorted(
            new decimal?[] { 5m, 2m, 1m, null }, true),
            "readback sorted descending blanks last");
        Check(!ExcelAnalysisPlanner.VerifySorted(
            new decimal?[] { 1m, null, 2m }, false),
            "readback sorted rejects blank in middle");
        Check(!ExcelAnalysisPlanner.VerifySorted(
            new decimal?[] { 3m, 1m }, false),
            "readback sorted rejects wrong direction");
        Check(ExcelAnalysisPlanner.VerifyFilterVisible(
            new[] { "کابل", " کابل " }, "کابل"),
            "readback filter visible rows match");
        Check(!ExcelAnalysisPlanner.VerifyFilterVisible(
            new[] { "کابل", "هرات" }, "کابل"),
            "readback filter rejects non-matching visible row");
        Check(ExcelAnalysisPlanner.VerifyTotal(1500.4m, 1500m, MoneyCurrency.Afn),
            "readback total within AFN precision");
        Check(!ExcelAnalysisPlanner.VerifyTotal(1500m, 1501m, MoneyCurrency.Afn),
            "readback total rejects AFN mismatch");
        Check(ExcelAnalysisPlanner.VerifyTotal(10.004m, 10.00m, MoneyCurrency.Usd),
            "readback total within USD cents");
        Check(!ExcelAnalysisPlanner.VerifyTotal(10.00m, 10.01m, MoneyCurrency.Usd),
            "readback total rejects USD cent mismatch");
    }

    private static void CapabilityAdapterTests()
    {
        var pivot = ExcelAnalysisPlanner.Pivot("فروش", "A4:G204", Headers,
            new[] { "ولایت", "جنس" }, "مبلغ", "sum", "گزارش", "A1", "PivotSales");
        var pivotJson = ExcelAnalysisCapabilityAdapter.ToCapabilityJson(pivot);
        _eq("pivot.create", (string)pivotJson["capability"],
            "excel adapter pivot capability");
        var pivotArgs = (JObject)pivotJson["args"];
        Check(pivotArgs["rowFields"] is JArray &&
              ((JArray)pivotArgs["rowFields"]).Count == 2 &&
              (string)((JArray)pivotArgs["rowFields"])[0] == "ولایت",
            "excel adapter pivot rowFields array");
        Check(pivotArgs["valueFields"] is JArray &&
              (string)((JArray)pivotArgs["valueFields"])[0]["field"] == "مبلغ" &&
              (string)((JArray)pivotArgs["valueFields"])[0]["function"] == "sum" &&
              pivotArgs["valueField"] == null && pivotArgs["function"] == null,
            "excel adapter pivot valueFields objects, preview keys dropped");

        var sort = ExcelAnalysisPlanner.Sort("فروش", "A4:G204", Headers, "مبلغ", true);
        var sortArgs = (JObject)ExcelAnalysisCapabilityAdapter
            .ToCapabilityJson(sort)["args"];
        Check(sortArgs["keyColumn"].Type == JTokenType.Integer &&
              sortArgs["descending"].Type == JTokenType.Boolean &&
              sortArgs["keyField"] == null,
            "excel adapter sort typed args, keyField dropped");

        var chart = ExcelAnalysisPlanner.Chart("فروش", "A4:G204", Headers,
            "ولایت", new[] { "مبلغ" }, "column", "عنوان", "SalesChart");
        var chartArgs = (JObject)ExcelAnalysisCapabilityAdapter
            .ToCapabilityJson(chart)["args"];
        Check((string)chartArgs["categoryField"] == "ولایت" &&
              chartArgs["valueFields"] is JArray &&
              (string)((JArray)chartArgs["valueFields"])[0] == "مبلغ" &&
              (string)chartArgs["type"] == "column",
            "excel adapter chart keeps selected category/value fields");

        var lookup = ExcelAnalysisPlanner.Lookup("$D5", "اجناس", "B", "E",
            5, 204, "قیمت فی واحد");
        Throws(() => ExcelAnalysisCapabilityAdapter.ToCapabilityJson(lookup),
            "excel adapter formula.write fails closed (no destination)");
    }

    // Bug-hunt 2107: formula construction/validation particles.
    private static void FormulaBughunt2107()
    {
        // FunctionsUsed must fail closed, never miss a call.
        Check(!FormulaCatalog.IsCompatibleWith(
                "=XLOOKUP      (A1,B:B,C:C)", 15),
            "formula2107 compat: many spaces before ( still a call");
        Check(!FormulaCatalog.IsCompatibleWith("=XLOOKUP\t(A1,B:B,C:C)", 15),
            "formula2107 compat: tab before ( still a call");
        var fns = FormulaCatalog.FunctionsUsed("=MY_SUM(A1)");
        Check(fns.Contains("MY_SUM") && !fns.Contains("SUM") &&
              !FormulaCatalog.IsCompatibleWith("=MY_SUM(A1)", 15),
            "formula2107 compat: defined-name MY_SUM is not SUM",
            string.Join(",", fns));
        Check(FormulaCatalog.FunctionsUsed("=СУММ(A1:A2)").Count == 1 &&
              !FormulaCatalog.IsCompatibleWith("=СУММ(A1:A2)", 15),
            "formula2107 compat: non-Latin function name fails closed");
        Check(!FormulaCatalog.IsCompatibleWith(
                "=Table1[[#All],[O'Brien]]+XLOOKUP(A1,B:B,C:C)", 15),
            "formula2107 compat: apostrophe in structured ref hides nothing");
        fns = FormulaCatalog.FunctionsUsed("=Table1[SUM(]+SUM(A1)");
        Check(fns.Count == 1 && fns[0] == "SUM",
            "formula2107 compat: SUM( as column name is not a call",
            string.Join(",", fns));
        Check(FormulaCatalog.FunctionsUsed("=_xlfn.XLOOKUP(A1)").Contains("XLOOKUP") &&
              FormulaCatalog.FunctionsUsed("=_xlfn._xlws.FILTER(A1)").Contains("FILTER"),
            "formula2107 compat: _xlfn prefixes resolve to the function");
        Check(OfficeCompatibility.TooNewFunction(
                "='XLOOKUP('!A1+SUM(B1)", OfficeRelease.Office2013) == null &&
              OfficeCompatibility.TooNewFunction(
                "=Table1[XLOOKUP(]+SUM(A1)", OfficeRelease.Office2013) == null,
            "formula2107 too-new: sheet/column names are not calls");
        Check(OfficeCompatibility.TooNewFunction(
                "=XLOOKUP\t(A1)", OfficeRelease.Office2013) == "XLOOKUP",
            "formula2107 too-new: tab before ( still a call");

        // Currency-separated extremes: blank matching rows are not 0,
        // and currency rows without a number show blank, not #NUM!.
        string minSep = ExcelAnalysisPlanner.AggregationFormula(
            "min", "فروش", "F", 5, 204, "G", "دالر");
        Check(minSep.Contains("ISNUMBER('فروش'!$F$5:$F$204)") &&
              minSep.Contains("SUMPRODUCT("),
            "formula2107 agg: separated min ignores blank amounts", minSep);
        foreach (string fn in new[] { "max", "median" })
        {
            string sep = ExcelAnalysisPlanner.AggregationFormula(
                fn, "فروش", "F", 5, 204, "G", "افغانی");
            Check(sep.Contains("ISNUMBER(") && sep.Contains("SUMPRODUCT("),
                "formula2107 agg: separated " + fn + " numeric guard", sep);
        }

        // Literal criteria starting with an operator character.
        Check(FormulaCatalog.CountIf("S", "A", 5, 204, ">30 days")
                .Contains("=\">30 days\""),
            "formula2107 criteria: >-leading label is literal");
        Check(FormulaCatalog.CountIf("S", "A", 5, 204, "<>")
                .Contains("=\"<>\""),
            "formula2107 criteria: <> label is literal in CountIf");
        Check(FormulaCatalog.CountIf("S", "A", 5, 204, "=x")
                .Contains("=\"=x\""),
            "formula2107 criteria: =-leading label is literal");
        string sumIfs = FormulaCatalog.SumIfs("S", "B", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A", ">=5"),
                new KeyValuePair<string, string>("C", FormulaCatalog.Exclude("لغو"))
            });
        Check(sumIfs.Contains("SUMPRODUCT") && sumIfs.Contains("=\">=5\"") && sumIfs.Contains("<>\"لغو\""),
            "formula2107 criteria: SumIfs literal vs exclusion", sumIfs);

        // Empty criteria would emit =COUNTIFS() / =SUMIFS(range).
        var none = new List<KeyValuePair<string, string>>();
        Throws(() => FormulaCatalog.SumIfs("S", "B", 5, 204, none),
            "formula2107 ifs: SumIfs empty criteria throws");
        Throws(() => FormulaCatalog.CountIfs("S", 5, 204, none),
            "formula2107 ifs: CountIfs empty criteria throws");
        Throws(() => FormulaCatalog.AverageIfs("S", "B", 5, 204, none),
            "formula2107 ifs: AverageIfs empty criteria throws");
        Throws(() => FormulaCatalog.SumIfsLocal("B", 5, 204, null),
            "formula2107 ifs: SumIfsLocal null criteria throws");

        // Construction API must not emit off-grid/invalid references.
        Throws(() => FormulaCatalog.Range("", "F", 5, 204),
            "formula2107 range: empty sheet throws");
        Throws(() => FormulaCatalog.Range("S", "ZZZ", 5, 204),
            "formula2107 range: column past XFD throws");
        Throws(() => FormulaCatalog.Range("S", "F", 0, 204),
            "formula2107 range: row 0 throws");
        Throws(() => FormulaCatalog.Range("S", "F", 204, 5),
            "formula2107 range: reversed rows throw");
        Throws(() => FormulaCatalog.LocalRange("F", 5, 1048577),
            "formula2107 range: row past grid throws");
        Throws(() => FormulaCatalog.LookupValue("$C0", "اجناس", "B", "E", 5, 204),
            "formula2107 lookup: key row 0 throws");
        Throws(() => FormulaCatalog.LookupValue("$C5+1", "اجناس", "B", "E", 5, 204),
            "formula2107 lookup: key expression throws");
        Throws(() => FormulaCatalog.SequenceId(-1),
            "formula2107 sequence: negative header row throws");
        Throws(() => FormulaCatalog.GuardedArithmetic("", null),
            "formula2107 guard: empty body throws");
        Throws(() => FormulaCatalog.GuardedArithmetic(null, null),
            "formula2107 guard: null body throws");
        Throws(() => FormulaCatalog.GuardedArithmetic("$A5",
                new List<string> { null }),
            "formula2107 guard: null input cell throws");
        _eq("=IF(COUNT($A5,$B5)<2,\"\",IFERROR($A5-$B5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$A5-$B5",
                new List<string> { "$A5", "$B5" }),
            "formula2107 guard: subtraction overflow is blank, not #NUM!");

        // Cell grid bounds + Persian/Arabic digit normalisation.
        Throws(() => FormulaCatalogue.LineTotal("$D0", "$E5"),
            "formula2107 cell: row 0 throws");
        Throws(() => FormulaCatalogue.LineTotal("$ZZZ5", "$E5"),
            "formula2107 cell: column past XFD throws");
        Throws(() => FormulaCatalogue.LineTotal("$D1048577", "$E5"),
            "formula2107 cell: row past grid throws");
        _eq(FormulaCatalogue.LineTotal("$D5", "$E5"),
            FormulaCatalogue.LineTotal("$D۵", "$E٥"),
            "formula2107 cell: Persian/Arabic digits normalise");
        _eq(FormulaCatalogue.GuardedDivision("$P5", "$T5"),
            FormulaCatalogue.GuardedDivision("$P۵", "$T٥"),
            "formula2107 cell: division digits normalise");
        var bounds = ExcelAnalysisPlanner.ParseRange("A۵:G۲۰۴", true);
        Check(bounds.StartRow == 5 && bounds.EndRow == 204,
            "formula2107 range: Persian digits parse");
        bool overflowAsArgument = false;
        try { ExcelAnalysisPlanner.ParseRange("A99999999999999999:G5", true); }
        catch (ArgumentException) { overflowAsArgument = true; }
        catch (Exception) { overflowAsArgument = false; }
        Check(overflowAsArgument,
            "formula2107 range: huge row is ArgumentException, not overflow");
        var lookupFa = ExcelAnalysisPlanner.Lookup("$C۵", "اجناس", "B", "E",
            5, 204, "قیمت");
        Check(lookupFa.Formula.Contains("$C5") &&
              !lookupFa.Formula.Contains("۵"),
            "formula2107 lookup: Persian key digit normalises",
            lookupFa.Formula);
        Throws(() => ExcelAnalysisPlanner.Lookup("$C0", "اجناس", "B", "E",
                5, 204, "قیمت"),
            "formula2107 lookup planner: key row 0 throws");
        Throws(() => ExcelAnalysisPlanner.Lookup("$ZZZ5", "اجناس", "B", "E",
                5, 204, "قیمت"),
            "formula2107 lookup planner: key past XFD throws");
        Throws(() => ExcelAnalysisPlanner.ValidateSheet("History"),
            "formula2107 sheet: reserved History throws");
        Throws(() => ExcelAnalysisPlanner.ValidateSheet("history"),
            "formula2107 sheet: reserved history (lower) throws");
    }
}
