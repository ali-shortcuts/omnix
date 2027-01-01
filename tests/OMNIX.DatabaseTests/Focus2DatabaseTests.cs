using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Diagnostics;

// Focus2 hardening: AFN/USD display, purchase returns, wildcard-exact
// matching, average-on-empty guard, design-contract totals, duplicate keys.
internal static class Focus2DatabaseTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    private static CompiledStage Stage(CompiledDatabasePlan plan, string id)
    {
        return plan.Stages.FirstOrDefault(s => s.Id == id);
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0, at = 0;
        while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
        { count++; at += needle.Length; }
        return count;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        MixedCurrencyTests();
        PurchaseReturnTests();
        WildcardTests();
        AverageGuardTests();
        DuplicateKeyTests();
    }

    private static void MixedCurrencyTests()
    {
        var spec = Parse(
            "{\"title\":\"دیتابیس کرایه\",\"language\":\"fa\"," +
            "\"compose\":[\"customer\",\"rental\",\"payment\"]}",
            "focus2 currency: compose parses");
        if (spec == null) return;
        var payment = spec.Entity("payment");
        // The compose sample is one افغانی row, so the دالر balance
        // metric's expected value is exactly zero — and zero-filler
        // summary metrics are dropped from the dashboard (v0.4 gap
        // fix). Add a دالر sample row so both currency balances are
        // real, nonzero dashboard rows.
        if (payment.Rows.Count > 0)
        {
            var usdRow = (JObject)payment.Rows[0].DeepClone();
            usdRow["currency"] = "دالر";
            usdRow["amount_due"] = 100;
            usdRow["paid"] = 40;
            payment.Rows.Add(usdRow);
        }
        Check(payment.Fields.Where(f => f.Total && f.IsNumeric)
                  .All(f => f.Label.Contains("افغانی/دالر")),
            "focus2 currency: payment headings name both currencies",
            string.Join(",", payment.Fields.Select(f => f.Label)));
        var plan = DatabaseCompiler.Compile(spec);

        // Amount columns: plain decimal, never the افغانی suffix that
        // would mislabel دالر rows.
        var format = StageLookup.FormatItem(plan, spec, "payment", "amount_due");
        _eq(DesignSystem.DecimalFormat,
            format != null ? (string)format["numberFormat"] : null,
            "focus2 currency: mixed amount column has no AFN suffix");
        var balanceFormat = StageLookup.FormatItem(plan, spec, "payment", "balance");
        _eq(DesignSystem.DecimalFormat,
            balanceFormat != null ? (string)balanceFormat["numberFormat"] : null,
            "focus2 currency: mixed balance column has no AFN suffix");

        // Summary: one row per currency, each wearing its own format.
        var summary = Stage(plan, "db-summary");
        var rows = (JArray)summary.Args["rows"];
        var usd = rows.FirstOrDefault(r =>
            ((string)r[0]).Contains("باقی‌مانده") && ((string)r[0]).Contains("[دالر]"));
        var afn = rows.FirstOrDefault(r =>
            ((string)r[0]).Contains("باقی‌مانده") && ((string)r[0]).Contains("[افغانی]"));
        Check(usd != null && afn != null,
            "focus2 currency: summary splits balance per currency");
        if (usd != null)
        {
            _eq(DesignSystem.MoneyFormatUsdFa, (string)usd[1]["numberFormat"],
                "focus2 currency: دالر summary row wears دالر format");
            Check(((string)usd[1]["formula"]).Contains("\"دالر\""),
                "focus2 currency: دالر summary formula criteria");
        }
        if (afn != null)
            _eq(DesignSystem.MoneyFormatFa, (string)afn[1]["numberFormat"],
                "focus2 currency: افغانی summary row wears افغانی format");

        // Totals rows on the payment sheet itself, per currency.
        var labels = plan.Stages
            .Where(s => s.Id.StartsWith("ds-totals-") &&
                        (string)s.Args["sheet"] == payment.Sheet &&
                        s.Args["cells"] is JArray)
            .SelectMany(s => ((JArray)s.Args["cells"])
                .OfType<JObject>())
            .Select(c => (string)c["value"])
            .Where(v => v != null).ToList();
        Check(labels.Contains("مجموع افغانی") && labels.Contains("مجموع دالر"),
            "focus2 currency: totals rows per currency", string.Join(",", labels));

        // Design contract agrees with the applied stages (was plain SUM).
        var create = Stage(plan, "db-create-payment");
        var design = (JObject)create.Args["design"];
        var totals = (JArray)design["totalsRow"]["cells"];
        Check(totals.Count == 9,
            "focus2 design: 3 money totals x 2 currencies", totals.Count + " cells");
        Check(totals.All(t => ((string)t["formula"]).StartsWith("=SUMIFS(")),
            "focus2 design: totals contract is SUMIFS, not plain SUM");
        Check(totals.Any(t => ((string)t["formula"]).Contains("\"دالر\"") &&
                              (string)t["numberFormat"] == DesignSystem.MoneyFormatUsdFa),
            "focus2 design: دالر totals cell formula+format");
        int totalsRow = (int)design["totalsRow"]["row"];
        _eq(totalsRow + 4, (int)design["notes"]["row"],
            "focus2 design: notes below both totals rows");
        var cols = (JArray)design["columns"];
        Check(cols.Any(c => (string)c["key"] == "amount_due" &&
                            (string)c["numberFormat"] == DesignSystem.DecimalFormat),
            "focus2 design: column format has no AFN suffix");

        // Preview diff names the totals rows that will actually be
        // written (per currency), derived from the plan stages.
        var diff = BuildPreviewDiff.Build(spec, plan);
        Check(diff.Entries.Any(e => e.Kind == PreviewDiffKind.TotalsRow &&
                                    e.TextFa.Contains("مجموع دالر") &&
                                    e.Sheet == payment.Sheet),
            "focus2 preview: دالر totals row in exact changes");
        Check(diff.Entries.All(e => !string.IsNullOrEmpty(e.TextFa) &&
                                    !string.IsNullOrEmpty(e.TextEn)),
            "focus2 preview: totals entries bilingual");

        // A weak model heading mixed money "(افغانی)" alone gets a repair
        // hint naming the fix; "(افغانی/دالر)" parses.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"قرض\",\"language\":\"fa\",\"entities\":[{\"key\":\"payments\"," +
            "\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}],\"rows\":[{\"amount\":100,\"currency\":\"دالر\"}]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("افغانی/دالر")),
            "focus2 currency: single-currency heading rejected with hint",
            string.Join("; ", errors));
    }

    private static void PurchaseReturnTests()
    {
        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"compose\":" +
            "[\"customer\",\"supplier\",\"product\",\"sale\",\"purchase\",\"payment\"]}",
            "focus2 purchase: compose parses");
        if (spec != null)
        {
            var purchase = spec.Entity("purchase");
            var status = purchase.Field("status");
            Check(status != null && status.Choices.Contains("برگشتی") &&
                  status.Choices.Contains("لغو"),
                "focus2 purchase: primitive has حالت خرید برگشتی/لغو");
            var plan = DatabaseCompiler.Compile(spec);
            string formula = StageLookup.CellFormula(plan, "stock", "db-aggregate-") ?? "";
            Check(CountOccurrences(formula, "<>برگشتی") >= 2 &&
                  CountOccurrences(formula, "<>لغو") >= 2,
                "focus2 purchase: stock excludes returned sale AND purchase",
                formula);
            var summary = Stage(plan, "db-summary");
            string summaryText = summary.Args.ToString();
            Check(summaryText.Contains("SUMIFS(") &&
                  summaryText.Contains("<>برگشتی"),
                "focus2 purchase: summary totals exclude returns");
        }

        // Every Afghan template purchase entity carries the status, and
        // the sale-side entities that lacked it now do too.
        foreach (string name in new[]
                 { "fuel_station", "gold_shop", "grocery", "pharmacy",
                   "mobile_shop", "restaurant" })
        {
            List<string> errors;
            var template = DatabaseTemplates.Load(
                name, new JObject(), out errors);
            Check(template != null, "focus2 template loads: " + name,
                string.Join("; ", errors));
            if (template == null) continue;
            var purchases = template.Entity("purchases");
            Check(purchases != null && purchases.Field("status") != null &&
                  purchases.Field("status").Choices.Contains("برگشتی"),
                "focus2 template " + name + ": purchases حالت خرید");
            var plan = DatabaseCompiler.Compile(template);
            Check(plan.Stages.Count <= DatabaseCompiler.MaxCompiledStages,
                "focus2 template " + name + ": within stage bound",
                plan.Stages.Count + " stages");
            var summary = Stage(plan, "db-summary");
            Check(summary != null &&
                  summary.Args.ToString().Contains("<>برگشتی"),
                "focus2 template " + name +
                ": summary excludes برگشتی/لغو rows");
        }
        List<string> groceryErrors;
        var grocery = DatabaseTemplates.Load(
            "grocery", new JObject(), out groceryErrors);
        if (grocery != null)
        {
            var groceryPlan = DatabaseCompiler.Compile(grocery);
            var groceryDiff = BuildPreviewDiff.Build(grocery, groceryPlan);
            Check(groceryDiff.Entries.Any(e =>
                      e.Kind == PreviewDiffKind.TableWritten &&
                      e.Sheet == "فهرست‌ها"),
                "focus2 preview: reference-lists table in exact changes");
            Check(groceryDiff.CountOf(PreviewDiffKind.TotalsRow) > 0,
                "focus2 preview: template totals rows in exact changes");
        }
        List<string> goldErrors;
        var gold = DatabaseTemplates.Load("gold_shop", new JObject(), out goldErrors);
        if (gold != null)
            Check(gold.Entity("sales").Field("status") != null,
                "focus2 template gold_shop: sales حالت فروش");
        List<string> fuelErrors;
        var fuel = DatabaseTemplates.Load("fuel_station", new JObject(), out fuelErrors);
        if (fuel != null)
            Check(fuel.Entity("credit_sales").Field("status") != null,
                "focus2 template fuel_station: credit sales حالت فروش");
        List<string> restErrors;
        var restaurant = DatabaseTemplates.Load(
            "restaurant", new JObject(), out restErrors);
        if (restaurant != null)
            Check(restaurant.Entity("orders").Field("status") != null &&
                  restaurant.Entity("orders").Field("status")
                      .Choices.Contains("لغو"),
                "focus2 template restaurant: orders حالت سفارش لغو");
    }

    private static void WildcardTests()
    {
        // autoFrom pull and stock aggregate must match names literally:
        // Excel MATCH/SUMIFS treat * ? in criteria as wildcards.
        string lookup = FormulaCatalog.LookupValue(
            "$C5", "اجناس", "B", "E", 5, 204);
        Check(lookup.Contains("MATCH(IF(ISTEXT($C5),SUBSTITUTE(SUBSTITUTE(SUBSTITUTE($C5," +
                              "\"~\",\"~~\"),\"*\",\"~*\"),\"?\",\"~?\"),"),
            "focus2 wildcard: MATCH criteria escaped", lookup);
        Check(FormulaCatalog.IsCompatibleWith(lookup, 15),
            "focus2 wildcard: SUBSTITUTE known to compatibility matrix");

        var spec = Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\"," +
            "\"sign\":-1,\"excludeField\":\"status\",\"excludeValues\":[\"لغو\",\"برگشتی\"]}]}}]," +
            "\"rows\":[{\"name\":\"روغن 10*40 (نمونه)\",\"sell_price\":500,\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"unit_price\",\"label\":\"قیمت فی واحد (افغانی)\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"روغن 10*40 (نمونه)\",\"qty\":3,\"status\":\"تکمیل\"}]}]}",
            "focus2 wildcard: spec with * in item name parses");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        string formula = StageLookup.CellFormula(plan, "stock", "db-aggregate-") ?? "";
        Check(formula.Contains("SUMIFS(") && formula.Contains("SUBSTITUTE("),
            "focus2 wildcard: stock SUMIFS criteria escaped", formula);
        double expected;
        Check(DatabaseCompiler.TryEvaluateFormula(
                  spec, spec.Entity("goods"), spec.Entity("goods").Field("stock"),
                  spec.Entity("goods").Rows[0], out expected) && expected == 7,
            "focus2 wildcard: expected stock 10-3 reconciles");
    }

    private static void AverageGuardTests()
    {
        // Average over an entity with a لغو status: the guard must count
        // numeric cells, not blank capacity rows, or an emptied table
        // shows #DIV/0! in گزارش.
        string formula = FormulaCatalog.AverageIfs("فروش", "F", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("K", FormulaCatalog.Exclude("لغو")),
                new KeyValuePair<string, string>("K", FormulaCatalog.Exclude("برگشتی"))
            });
        Check(formula.Contains("SUMPRODUCT(ISNUMBER('فروش'!$F$5:$F$204)") &&
              formula.Contains("('فروش'!$K$5:$K$204<>\"لغو\")") &&
              formula.Contains("AVERAGEIFS("),
            "focus2 average: guard counts numeric non-cancelled cells", formula);
        Check(!formula.Contains("COUNTIFS("),
            "focus2 average: no COUNTIFS row-count guard");
        Check(FormulaCatalog.IsCompatibleWith(formula, 15),
            "focus2 average: SUMPRODUCT/ISNUMBER in compatibility matrix");
    }

    private static void DuplicateKeyTests()
    {
        // Two sample goods with the same name: autoFrom/stock matching by
        // name is ambiguous and totals double-count — repair hint, no build.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"برنج (نمونه)\",\"sell_price\":100}," +
            "{\"name\":\"برنج (نمونه)\",\"sell_price\":200}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit_price\",\"label\":\"قیمت (افغانی)\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"good\":\"برنج (نمونه)\"}]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("duplicate sample")),
            "focus2 duplicate: ambiguous sample key rejected",
            string.Join("; ", errors));

        // Duplicate values in a plain lookup list (no autoFrom/stock key)
        // stay legal: the drop-down value itself is unambiguous.
        var ok = Parse(
            "{\"title\":\"مکتب\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"classes\",\"sheet\":\"صنف‌ها\",\"title\":\"صنف‌ها\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام صنف\",\"type\":\"text\"}," +
            "{\"key\":\"shift\",\"label\":\"تایم\",\"type\":\"choice\",\"choices\":[\"صبح\",\"بعد از ظهر\"]}]," +
            "\"rows\":[{\"name\":\"صنف اول\",\"shift\":\"صبح\"}," +
            "{\"name\":\"صنف دوم\",\"shift\":\"صبح\"}]}," +
            "{\"key\":\"students\",\"sheet\":\"شاگردان\",\"title\":\"شاگردان\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"shift\",\"label\":\"تایم\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"classes\",\"field\":\"shift\"}}]," +
            "\"rows\":[{\"name\":\"احمد (نمونه)\",\"shift\":\"صبح\"}]}]}",
            "focus2 duplicate: plain lookup duplicates still parse");
        Check(ok != null, "focus2 duplicate: plain lookup spec kept");
    }
}
