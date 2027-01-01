using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Lane 11 formula/math engine: deterministic property/fuzz tests with
// fixed seeds. Invariants, not examples: Jalali round-trip/rollover,
// money rounding (displayed lines add to displayed total), AFN/USD
// never summed (incl. derived balances with no currency in the label),
// cancelled/returned excluded from every total shape, derived stock
// and debit-credit balance identities, division/overflow guards,
// Office-2013 catalogue compatibility.
internal static class LaneMathTests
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

    private static List<string> AllFormulas(CompiledDatabasePlan plan)
    {
        var formulas = new List<string>();
        foreach (var stage in plan.Stages) Collect(stage.Args, formulas);
        return formulas;
    }

    private static void Collect(JToken token, List<string> formulas)
    {
        if (token is JObject obj)
            foreach (var prop in obj.Properties())
            {
                if (prop.Name == "formula" && prop.Value.Type == JTokenType.String)
                    formulas.Add((string)prop.Value);
                Collect(prop.Value, formulas);
            }
        else if (token is JArray array)
            foreach (var item in array) Collect(item, formulas);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        JalaliProperties();
        MoneyRounding();
        CurrencySeparation();
        CancelledSemantics();
        StockAndBalanceFuzz();
        OptionalOperandGuards();
        GuardsAndCatalogue();
    }

    // ---------- Jalali ----------

    private static void JalaliProperties()
    {
        // Round-trip every day 1395..1415 through Gregorian and back,
        // consecutive days differ by exactly one Gregorian day.
        int days = 0;
        bool ok = true;
        DateTime previous = DateTime.MinValue;
        for (int y = 1395; y <= 1415 && ok; y++)
        for (int m = 1; m <= 12 && ok; m++)
        {
            int expectedLength = m <= 6 ? 31 : m <= 11 ? 30
                : JalaliCalendar.IsLeapYear(y) ? 30 : 29;
            if (JalaliCalendar.DaysInMonth(y, m) != expectedLength) ok = false;
            for (int d = 1; d <= expectedLength; d++)
            {
                DateTime gregorian = JalaliCalendar.ToGregorian(y, m, d);
                int ry, rm, rd;
                JalaliCalendar.FromGregorian(gregorian, out ry, out rm, out rd);
                if (ry != y || rm != m || rd != d) { ok = false; break; }
                if (previous != DateTime.MinValue &&
                    (gregorian - previous).Days != 1) { ok = false; break; }
                previous = gregorian;
                days++;
            }
        }
        Check(ok && days > 7600,
            "math jalali: round-trip + month lengths + consecutive days (n=" + days + ")");

        Check(JalaliCalendar.IsLeapYear(1403) && !JalaliCalendar.IsLeapYear(1404) &&
              JalaliCalendar.DaysInMonth(1403, 12) == 30 &&
              JalaliCalendar.DaysInMonth(1404, 12) == 29,
            "math jalali: 1403 leap (حوت 30), 1404 not");
        _eq("1404/01/01", JalaliCalendar.AddDays("1403/12/30", 1),
            "math jalali: leap year rollover");
        _eq("1405/01/01", JalaliCalendar.AddDays("1404/12/29", 1),
            "math jalali: non-leap year rollover");
        _eq("1403/07/01", JalaliCalendar.AddDays("1403/06/31", 1),
            "math jalali: 31-day month rollover");
        _eq("1403/08/01", JalaliCalendar.AddDays("1403/07/30", 1),
            "math jalali: 30-day month rollover");
        _eq("1403/12/30", JalaliCalendar.AddDays("1404/01/01", -1),
            "math jalali: negative rollover into leap حوت");

        // AddDays/DaysBetween are inverses for random offsets (seeded).
        var rng = new Random(14030715);
        bool inverse = true;
        for (int i = 0; i < 2000; i++)
        {
            int y = 1380 + rng.Next(60);
            int m = 1 + rng.Next(12);
            int d = 1 + rng.Next(JalaliCalendar.DaysInMonth(y, m));
            int offset = rng.Next(-3000, 3001);
            int ry, rm, rd;
            JalaliCalendar.AddDays(y, m, d, offset, out ry, out rm, out rd);
            if (JalaliCalendar.DaysBetween(y, m, d, ry, rm, rd) != offset ||
                JalaliCalendar.AddDays(JalaliCalendar.Format(ry, rm, rd), -offset) !=
                    JalaliCalendar.Format(y, m, d))
            { inverse = false; break; }
        }
        Check(inverse, "math jalali: AddDays/DaysBetween inverse (n=2000, seeded)");
        Check(JalaliCalendar.DaysBetween(1403, 1, 1, 1404, 1, 1) == 366 &&
              JalaliCalendar.DaysBetween(1404, 1, 1, 1405, 1, 1) == 365,
            "math jalali: leap year has 366 days, next 365");
    }

    // ---------- money rounding ----------

    private static string SalesSpec(string rows, string summary = null)
    {
        return "{\"title\":\"فروش\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"item\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"rate\",\"label\":\"نرخ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{rate}\",\"total\":true}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت‌شده (افغانی)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده\",\"type\":\"formula\"," +
            "\"formula\":\"{total}-{paid}\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}]," +
            "\"rows\":[" + rows + "]}]" +
            (summary == null ? "" : ",\"summary\":" + summary) + "}";
    }

    private static void MoneyRounding()
    {
        var spec = Parse(SalesSpec(
            "{\"item\":\"الف\",\"qty\":2.5,\"rate\":333,\"paid\":800,\"status\":\"تکمیل\"}," +
            "{\"item\":\"ب\",\"qty\":2.5,\"rate\":333,\"paid\":900,\"status\":\"تکمیل\"}"),
            "math round: fractional AFN spec parses");
        if (spec == null) return;
        var entity = spec.Entity("sales");
        double total, balance;
        Check(DatabaseCompiler.TryEvaluateFormula(spec, entity,
                entity.Field("total"), entity.Rows[0], out total) && total == 833,
            "math round: 2.5*333 stored 833 (half away), not 832.5 displayed 833",
            total.ToString(CultureInfo.InvariantCulture));
        Check(DatabaseCompiler.TryEvaluateFormula(spec, entity,
                entity.Field("balance"), entity.Rows[1], out balance) && balance == -67,
            "math round: overpayment balance -67 kept negative (credit)",
            balance.ToString(CultureInfo.InvariantCulture));
        string formula = DatabaseCompiler.FormulaFor(spec, entity,
            entity.Field("total"), 5, 204);
        Check(formula.Contains("ROUND(") && formula.Contains(",0)") &&
              formula.Contains("IFERROR("),
            "math round: AFN formula ROUND(...,0) + IFERROR", formula);
        // Displayed lines add to the displayed total: totals postcondition
        // must be 833+833=1666, never the unrounded 1665.
        var plan = DatabaseCompiler.Compile(spec);
        var totals = plan.Stages.Where(s => s.Id.StartsWith("ds-totals-") &&
            s.Args["cells"] is JArray &&
            ((JArray)s.Args["cells"]).OfType<JObject>()
                .Any(c => (string)c["field"] == "total" &&
                    c["formula"] != null)).ToList();
        Check(totals.Count >= 1 && totals.All(s => s.Checks.OfType<JObject>().Any(c =>
                (string)c["kind"] == "formula" &&
                Convert.ToDouble(c["value"]) == 1666)),
            "math round: totals expected 1666 = sum of rounded lines");

        // USD keeps cents; mixed AFN/USD keeps cents; percent/grams and
        // division-derived rates keep full precision.
        var usd = Parse(
            "{\"title\":\"Sales\",\"language\":\"en\",\"entities\":[{\"key\":\"s\"," +
            "\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"Qty\",\"type\":\"number\"}," +
            "{\"key\":\"price\",\"label\":\"Price (USD)\",\"type\":\"money\"}," +
            "{\"key\":\"total\",\"label\":\"Total (USD)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{price}\",\"total\":true}," +
            "{\"key\":\"share\",\"label\":\"Share percent\",\"type\":\"formula\"," +
            "\"formula\":\"{total}/{price}\"}]," +
            "\"rows\":[{\"qty\":3,\"price\":10.005}]}]}",
            "math round: USD spec parses");
        if (usd != null)
        {
            var e = usd.Entity("s");
            double v;
            Check(DatabaseCompiler.TryEvaluateFormula(usd, e, e.Field("total"),
                    e.Rows[0], out v) && Math.Abs(v - 30.02) < 1e-9,
                "math round: USD 3*10.005 stored 30.02 (cents)",
                v.ToString(CultureInfo.InvariantCulture));
            Check(DatabaseCompiler.FormulaFor(usd, e, e.Field("share"), 5, 204)
                    .IndexOf("ROUND", StringComparison.Ordinal) < 0,
                "math round: percent/division formula not rounded");
        }

        // Red-parentheses negatives on every money/number format surface.
        var formats = new[]
        {
            DesignSystem.MoneyFormatFa, DesignSystem.MoneyFormatEn,
            DesignSystem.MoneyFormatUsdFa, DesignSystem.MoneyFormatUsdEn,
            DesignSystem.MoneyFormatPkrFa, DesignSystem.MoneyFormatPkrEn,
            DesignSystem.IntegerFormat, DesignSystem.DecimalFormat,
            DesignSystem.PercentFormat, AfghanReference.MoneyFormatFa,
            AfghanReference.MoneyFormatEn, AfghanReference.NumberFormat,
            AfghanReference.DecimalFormat
        };
        Check(formats.All(f => f.Contains("[Red](")),
            "math format: red-parentheses negatives on all formats");
        Check(AfghanReference.MoneyFormatFa == DesignSystem.MoneyFormatFa &&
              AfghanReference.DecimalFormat == DesignSystem.DecimalFormat,
            "math format: AfghanReference formats in sync with DesignSystem");
    }

    // ---------- currency separation ----------

    private static void CurrencySeparation()
    {
        // Derived balance whose label names NO currency, in a mixed
        // افغانی/دالر sheet: totals and auto-summary must split per
        // currency, never one combined SUM.
        var spec = Parse(
            "{\"title\":\"پرداخت‌ها\",\"language\":\"fa\",\"entities\":[{\"key\":\"pay\"," +
            "\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"مشتری\",\"type\":\"text\"}," +
            "{\"key\":\"due\",\"label\":\"مبلغ (افغانی/دالر)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"paid\",\"label\":\"پرداخت‌شده (افغانی/دالر)\",\"type\":\"money\",\"total\":true}," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده\",\"type\":\"formula\"," +
            "\"formula\":\"{due}-{paid}\",\"total\":true}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}],\"rows\":[" +
            "{\"customer\":\"الف\",\"due\":1000,\"paid\":400,\"currency\":\"افغانی\",\"status\":\"تکمیل\"}," +
            "{\"customer\":\"ب\",\"due\":50,\"paid\":20,\"currency\":\"دالر\",\"status\":\"تکمیل\"}," +
            "{\"customer\":\"ج\",\"due\":9999,\"paid\":0,\"currency\":\"افغانی\",\"status\":\"لغو\"}]}]}",
            "math currency: mixed spec parses");
        if (spec != null)
        {
            var entity = spec.Entity("pay");
            Check(AccountingSemantics.IsMoneyLike(entity, entity.Field("balance")),
                "math currency: derived balance is money despite bare label");
            Check(spec.Summary.Metrics.Where(m => m.SumField == "balance").Count() == 3 &&
                  spec.Summary.Metrics.All(m => m.Aggregate != "sum" ||
                      m.Field != "balance"),
                "math currency: auto-summary splits balance per currency");
            var formulas = AllFormulas(DatabaseCompiler.Compile(spec));
            Check(formulas.Any(f => f.Contains("SUMIFS(") && f.Contains("\"افغانی\"")) &&
                  formulas.Any(f => f.Contains("SUMIFS(") && f.Contains("\"دالر\"")),
                "math currency: totals SUMIFS per currency");
            // Balance totals: AFN row excludes the لغو 9999, USD
            // separate, plus the blank-واحد پول row (db0107/DB2:
            // blank-currency money must stay visible, never vanish
            // from every total; here no sample row is blank, so its
            // expected mirror is exactly 0). Summary above already
            // splits into the same 3 metrics.
            var plan = DatabaseCompiler.Compile(spec);
            var balanceTotals = plan.Stages
                .Where(s => s.Id.StartsWith("ds-totals-") &&
                    s.Args["cells"] is JArray)
                .SelectMany(s => ((JArray)s.Args["cells"])
                    .OfType<JObject>()
                    .Where(c => (string)c["field"] == "balance" &&
                        c["formula"] != null)
                    .Select(c => s.Checks.OfType<JObject>()
                        .First(ch => (string)ch["address"] ==
                            (string)c["address"])))
                .Select(c => Convert.ToDouble(c["value"])).OrderBy(v => v).ToList();
            Check(balanceTotals.Count == 3 && balanceTotals[0] == 0 &&
                  balanceTotals[1] == 30 && balanceTotals[2] == 600 &&
                  plan.Stages.Any(s => s.Args != null &&
                      s.Args.ToString().Contains("مجموع واحد پول خالی")),
                "math currency: balance totals 600 AFN / 30 USD, لغو excluded",
                string.Join(",", balanceTotals));
        }

        // sumif on status summing money in a mixed sheet: rejected.
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(
            "{\"title\":\"پرداخت‌ها\",\"language\":\"fa\",\"entities\":[{\"key\":\"pay\"," +
            "\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"due\",\"label\":\"مبلغ (افغانی/دالر)\",\"type\":\"money\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}],\"rows\":[]}]," +
            "\"summary\":{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"مجموع تکمیل\",\"entity\":\"pay\",\"field\":\"status\"," +
            "\"criteria\":\"تکمیل\",\"sumField\":\"due\",\"aggregate\":\"sumif\"}]}}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("mixes currencies")),
            "math currency: status sumif over mixed money rejected",
            string.Join("; ", errors));

        // Aggregate summing money movements of a mixed sheet: rejected.
        bad = DatabaseSpecParser.Parse(
            "{\"title\":\"مشتریان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}," +
            "{\"key\":\"balance\",\"label\":\"باقی‌مانده\",\"type\":\"formula\",\"aggregate\":{" +
            "\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"pay\"," +
            "\"matchField\":\"customer\",\"valueField\":\"due\",\"sign\":1}]}}]," +
            "\"rows\":[{\"name\":\"الف\"}]}," +
            "{\"key\":\"pay\",\"sheet\":\"پرداخت‌ها\",\"title\":\"پرداخت‌ها\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"مشتری\",\"type\":\"text\"}," +
            "{\"key\":\"due\",\"label\":\"مبلغ (افغانی/دالر)\",\"type\":\"money\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}],\"rows\":[]}]}",
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("add currencies together")),
            "math currency: aggregate over mixed-currency money rejected",
            string.Join("; ", errors));
    }

    // ---------- cancelled semantics ----------

    private static void CancelledSemantics()
    {
        string summary = "{\"sheet\":\"گزارش\",\"title\":\"گزارش\",\"metrics\":[" +
            "{\"label\":\"تعداد فروش\",\"entity\":\"sales\",\"field\":\"status\"," +
            "\"criteria\":\"تکمیل\",\"aggregate\":\"countif\"}," +
            "{\"label\":\"تعداد لغو\",\"entity\":\"sales\",\"field\":\"status\"," +
            "\"criteria\":\"لغو\",\"aggregate\":\"countif\"}," +
            "{\"label\":\"مجموع لغو\",\"entity\":\"sales\",\"field\":\"status\"," +
            "\"criteria\":\"لغو\",\"sumField\":\"total\",\"aggregate\":\"sumif\"}," +
            "{\"label\":\"میانگین مجموع\",\"entity\":\"sales\",\"field\":\"total\"," +
            "\"aggregate\":\"average\"}]}";
        var spec = Parse(SalesSpec(
            "{\"item\":\"الف\",\"qty\":1,\"rate\":100,\"paid\":100,\"status\":\"تکمیل\"}," +
            "{\"item\":\"ب\",\"qty\":1,\"rate\":200,\"paid\":0,\"status\":\"لغو\"}," +
            "{\"item\":\"ج\",\"qty\":1,\"rate\":300,\"paid\":0,\"status\":\"برگشتی\"}",
            summary), "math cancelled: spec parses");
        if (spec == null) return;
        var formulas = AllFormulas(DatabaseCompiler.Compile(spec));
        Check(formulas.Any(f => f.Contains("COUNTIFS(") && f.Contains("\"تکمیل\"") &&
                f.Contains("\"<>لغو\"") && f.Contains("\"<>برگشتی\"")),
            "math cancelled: countif excludes لغو/برگشتی like sumif");
        Check(formulas.Any(f => f.Contains("COUNTIF") && f.Contains("\"لغو\"") &&
                !f.Contains("\"<>لغو\"")),
            "math cancelled: explicit لغو count not self-cancelled");
        Check(formulas.Any(f => f.Contains("SUMIFS(") && f.Contains("\"لغو\"") &&
                !f.Contains("\"<>لغو\"") && f.Contains("\"<>برگشتی\"")),
            "math cancelled: explicit لغو sum keeps other exclusions only");
        Check(formulas.Any(f => f.Contains("AVERAGEIFS(") &&
                f.Contains("SUMPRODUCT(ISNUMBER(")),
            "math cancelled: average AVERAGEIFS with numeric guard");
    }

    // ---------- stock / balance fuzz ----------

    private static void StockAndBalanceFuzz()
    {
        var rng = new Random(20261221);
        var rows = new List<string>();
        var movements = new List<string>();
        double opening = 50;
        double expectedStock = opening;
        string[] statuses = { "تکمیل", "تکمیل", "تکمیل", "لغو", "برگشتی" };
        for (int i = 0; i < 36; i++)
        {
            int qty = rng.Next(0, 21);
            string status = statuses[rng.Next(statuses.Length)];
            bool purchase = i % 2 == 0; // 18 rows each: sample cap is 20
            string row = "{\"good\":\"جنس\",\"qty\":" + qty +
                ",\"status\":\"" + status + "\"}";
            if (purchase) rows.Add(row); else movements.Add(row);
            if (status == "تکمیل")
                expectedStock += purchase ? qty : -qty;
        }
        string json =
            "{\"title\":\"انبار\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"aggregate\":{" +
            "\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[" +
            "{\"entity\":\"purchases\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":1}," +
            "{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"name\":\"جنس\",\"opening_stock\":" +
            opening.ToString(CultureInfo.InvariantCulture) + "}]}," +
            "{\"key\":\"purchases\",\"sheet\":\"خرید\",\"title\":\"خرید\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}],\"rows\":[" +
            string.Join(",", rows) + "]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"برگشتی\",\"لغو\"]}],\"rows\":[" +
            string.Join(",", movements) + "]}]}";
        var spec = Parse(json, "math stock: fuzz spec parses (36 movements)");
        if (spec != null)
        {
            var goods = spec.Entity("goods");
            double stock;
            Check(DatabaseCompiler.TryEvaluateFormula(spec, goods,
                    goods.Field("stock"), goods.Rows[0], out stock) &&
                  stock == expectedStock,
                "math stock: derived = opening+in-out, لغو/برگشتی excluded (seeded)",
                "expected " + expectedStock + " got " + stock);
            string formula = DatabaseCompiler.FormulaFor(spec, goods,
                goods.Field("stock"), 5, 204);
            Check(formula.Contains("SUMIFS(") && formula.Contains("\"<>لغو\"") &&
                  formula.Contains("\"<>برگشتی\"") && !formula.Contains("MAX("),
                "math stock: SUMIFS exclusions, negative stock never MAX-hidden",
                formula);
        }

        // Debit-credit identity over random money rows: evaluator balance
        // equals ROUND(total-paid) with total itself rounded first.
        bool identity = true;
        for (int i = 0; i < 500; i++)
        {
            double qty = Math.Round(rng.NextDouble() * 20, 2);
            double rate = Math.Round(rng.NextDouble() * 5000, 2);
            double paid = Math.Round(rng.NextDouble() * 60000, 2);
            List<string> rowErrors;
            var rowSpec = DatabaseSpecParser.Parse(SalesSpec(
                "{\"item\":\"الف\",\"qty\":" + qty.ToString(CultureInfo.InvariantCulture) +
                ",\"rate\":" + rate.ToString(CultureInfo.InvariantCulture) +
                ",\"paid\":" + paid.ToString(CultureInfo.InvariantCulture) +
                ",\"status\":\"تکمیل\"}"), out rowErrors);
            if (rowSpec == null) { identity = false; break; }
            var e = rowSpec.Entity("sales");
            double total, balance;
            double expectedTotal = Math.Round(qty * rate, 0,
                MidpointRounding.AwayFromZero);
            double expectedBalance = Math.Round(expectedTotal - paid, 0,
                MidpointRounding.AwayFromZero);
            if (!DatabaseCompiler.TryEvaluateFormula(rowSpec, e, e.Field("total"),
                    e.Rows[0], out total) || total != expectedTotal ||
                !DatabaseCompiler.TryEvaluateFormula(rowSpec, e, e.Field("balance"),
                    e.Rows[0], out balance) || balance != expectedBalance)
            { identity = false; break; }
        }
        Check(identity,
            "math balance: balance=ROUND(ROUND(qty*rate)-paid) (n=500, seeded)");
    }

    // ---------- optional additive operands ----------

    private static void OptionalOperandGuards()
    {
        // Overload shape: only required cells gate the COUNT guard;
        // empty required falls back to every input (capacity rows
        // stay blank); a required cell outside the inputs throws.
        _eq("=IF(COUNT($F5)<1,\"\",IFERROR($F5-$G5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$F5-$G5",
                new List<string> { "$F5", "$G5" },
                new List<string> { "$F5" }),
            "math optional: overload guards required cells only");
        _eq("=IF(COUNT($F5,$G5)<2,\"\",IFERROR($F5-$G5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$F5-$G5",
                new List<string> { "$F5", "$G5" }, new List<string>()),
            "math optional: empty required means all inputs required");
        bool subsetThrows = false;
        try
        {
            FormulaCatalog.GuardedArithmetic("$F5-$G5",
                new List<string> { "$F5", "$G5" },
                new List<string> { "$H5" });
        }
        catch (ArgumentException) { subsetThrows = true; }
        Check(subsetThrows,
            "math optional: required cell outside inputs throws");

        // Full-credit sale: paid blank is 0, balance = total, and the
        // evaluator mirrors Excel so totals postconditions count it.
        var credit = Parse(SalesSpec(
            "{\"item\":\"الف\",\"qty\":2,\"rate\":1000,\"status\":\"تکمیل\"}"),
            "math optional: full-credit spec parses");
        if (credit != null)
        {
            var e = credit.Entity("sales");
            _eq("=IF(COUNT($E5)<1,\"\",IFERROR(ROUND($E5-IF(COUNT($F5)=0,0,$F5),0),\"\"))",
                DatabaseCompiler.FormulaFor(credit, e, e.Field("balance"), 5, 204),
                "math optional: balance guard requires total only, paid blank = 0");
            double balance;
            Check(DatabaseCompiler.TryEvaluateFormula(credit, e,
                    e.Field("balance"), e.Rows[0], out balance) && balance == 2000,
                "math optional: evaluator balance = total when paid omitted",
                balance.ToString(CultureInfo.InvariantCulture));
        }
        // Anchor missing: paid present but no qty/rate -> total blank,
        // balance must stay blank (evaluator refuses).
        var anchorless = Parse(SalesSpec(
            "{\"item\":\"الف\",\"paid\":500,\"status\":\"تکمیل\"}"),
            "math optional: anchorless spec parses");
        if (anchorless != null)
        {
            var e = anchorless.Entity("sales");
            double balance;
            Check(!DatabaseCompiler.TryEvaluateFormula(anchorless, e,
                    e.Field("balance"), e.Rows[0], out balance),
                "math optional: balance blank when total itself is missing");
        }

        // Baselines are not optional: blank meter_start / computed
        // book_stock is an incomplete row, never 0.
        var fuel = Parse(
            "{\"title\":\"تانک\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"pumps\",\"sheet\":\"پمپ‌ها\",\"title\":\"پمپ‌ها\",\"fields\":[" +
            "{\"key\":\"meter_current\",\"label\":\"میتر فعلی\",\"type\":\"number\"}," +
            "{\"key\":\"meter_start\",\"label\":\"میتر شروع\",\"type\":\"number\"}," +
            "{\"key\":\"litres\",\"label\":\"لیتر\",\"type\":\"formula\"," +
            "\"formula\":\"{meter_current}-{meter_start}\"}]," +
            "\"rows\":[{\"meter_current\":123456}]}]}",
            "math optional: fuel spec parses");
        if (fuel != null)
        {
            var e = fuel.Entity("pumps");
            string formula = DatabaseCompiler.FormulaFor(fuel, e,
                e.Field("litres"), 5, 204);
            Check(formula.Contains("COUNT($B5,$C5)<2"),
                "math optional: meter_start stays required", formula);
            double litres;
            Check(!DatabaseCompiler.TryEvaluateFormula(fuel, e,
                    e.Field("litres"), e.Rows[0], out litres),
                "math optional: litres blank when meter_start omitted");
        }

        // Multiplicative context: discount inside qty*(sell-discount)
        // stays required; a typed making_total after a product is
        // optional, its product operands are not.
        var mixed = Parse(
            "{\"title\":\"طلا\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"discount\",\"label\":\"تخفیف (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"profit\",\"label\":\"مفاد (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*({sell_price}-{discount})\"}," +
            "{\"key\":\"making_total\",\"label\":\"اجرت (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"approx_total\",\"label\":\"مجموع (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{qty}*{sell_price}+{making_total}\"}]," +
            "\"rows\":[{\"qty\":2,\"sell_price\":1000}]}]}",
            "math optional: mixed spec parses");
        if (mixed != null)
        {
            var e = mixed.Entity("sales");
            string profit = DatabaseCompiler.FormulaFor(mixed, e,
                e.Field("profit"), 5, 204);
            Check(profit.Contains("COUNT($B5,$C5,$D5)<3"),
                "math optional: discount inside a product stays required", profit);
            string approx = DatabaseCompiler.FormulaFor(mixed, e,
                e.Field("approx_total"), 5, 204);
            Check(approx.Contains("COUNT($B5,$C5)<2"),
                "math optional: typed making_total after product is optional",
                approx);
            double value;
            Check(DatabaseCompiler.TryEvaluateFormula(mixed, e,
                    e.Field("approx_total"), e.Rows[0], out value) && value == 2000,
                "math optional: evaluator approx_total without making_total",
                value.ToString(CultureInfo.InvariantCulture));
            Check(!DatabaseCompiler.TryEvaluateFormula(mixed, e,
                    e.Field("profit"), e.Rows[0], out value),
                "math optional: evaluator profit blank without discount");
        }
    }

    // ---------- guards / catalogue ----------

    private static void GuardsAndCatalogue()
    {
        // Division by zero and multiplication overflow: blank, not error.
        _eq("=IF(COUNT($A5,$B5)<2,\"\",IFERROR($A5/$B5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$A5/$B5",
                new List<string> { "$A5", "$B5" }),
            "math guard: division IFERROR");
        _eq("=IF(COUNT($A5,$B5)<2,\"\",IFERROR($A5*$B5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$A5*$B5",
                new List<string> { "$A5", "$B5" }),
            "math guard: multiplication overflow IFERROR");
        _eq("=IF(COUNT($A5,$B5)<2,\"\",IFERROR($A5-$B5,\"\"))",
            FormulaCatalog.GuardedArithmetic("$A5-$B5",
                new List<string> { "$A5", "$B5" }),
            "math guard: subtraction overflow IFERROR");

        var overflow = Parse(SalesSpec(
            "{\"item\":\"الف\",\"qty\":999999999999999,\"rate\":999999999999999," +
            "\"paid\":0,\"status\":\"تکمیل\"}"), "math guard: overflow spec parses");
        if (overflow != null)
        {
            var e = overflow.Entity("sales");
            double v;
            // 1e15 * 1e15 = 1e30 is finite in Excel; the evaluator must
            // agree rather than refuse a value Excel would show.
            Check(DatabaseCompiler.TryEvaluateFormula(overflow, e,
                    e.Field("total"), e.Rows[0], out v) && v > 1e29,
                "math guard: 1e30 product finite and evaluated");
        }

        // Catalogue shapes: SUM/SUMIF/SUMIFS/COUNTIF/AVERAGE/INDEX-MATCH,
        // wildcard-exact criteria, Office-2013 only, no volatile/dynamic.
        Check(FormulaCatalog.Sum("فروش", "F", 5, 204) ==
              "=SUM('فروش'!$F$5:$F$204)", "math catalog: SUM shape");
        Check(FormulaCatalog.CountIf("حاضری", "D", 5, 204, "حاضر*") ==
              "=COUNTIF('حاضری'!$D$5:$D$204,\"حاضر~*\")",
            "math catalog: COUNTIF wildcard escaped");
        Check(FormulaCatalog.SumIf("فروش", "G", "F", 5, 204, "a?b~c\"d") ==
              "=SUMIF('فروش'!$G$5:$G$204,\"a~?b~~c\"\"d\",'فروش'!$F$5:$F$204)",
            "math catalog: SUMIF criteria fully escaped");
        string lookup = FormulaCatalog.LookupValue("$C5", "اجناس", "B", "E", 5, 204);
        Check(lookup.Contains("INDEX(") && lookup.Contains("MATCH(") &&
              lookup.Contains("SUBSTITUTE(") && !lookup.Contains("XLOOKUP"),
            "math catalog: INDEX/MATCH exact-text lookup, no XLOOKUP");
        var patterns = FormulaCatalogue.Patterns();
        Check(patterns.All(p => FormulaCatalog.IsCompatibleWith(
                p.ExcelExample, FormulaCatalog.MinOfficeMajor)),
            "math catalog: every pattern Office-2013 compatible (n=" +
            patterns.Count + ")");
        string[] banned = { "XLOOKUP", "INDIRECT", "OFFSET", "RAND", "NOW",
            "TODAY", "FILTER", "UNIQUE", "XMATCH" };
        Check(patterns.All(p => !FormulaCatalog.FunctionsUsed(p.ExcelExample)
                .Intersect(banned).Any()),
            "math catalog: no volatile/dynamic/post-2013 functions");

        // Random criteria escaping: no unescaped wildcard survives.
        var rng = new Random(777);
        const string alphabet = "ab*?~\"لغو ";
        bool escaped = true;
        for (int i = 0; i < 500; i++)
        {
            var chars = new char[rng.Next(0, 12)];
            for (int c = 0; c < chars.Length; c++)
                chars[c] = alphabet[rng.Next(alphabet.Length)];
            string criteria = new string(chars);
            string formula = FormulaCatalog.CountIf("S", "A", 5, 204, criteria);
            string literal = formula.Substring(formula.IndexOf(",\"") + 2);
            literal = literal.Substring(0, literal.Length - 2)
                .Replace("\"\"", "\"");
            string expected = criteria.Replace("~", "~~")
                .Replace("*", "~*").Replace("?", "~?");
            if (literal != expected) { escaped = false; break; }
        }
        Check(escaped, "math catalog: criteria escaping property (n=500, seeded)");

        // Case-insensitive key matching in the evaluator (Excel MATCH).
        var caseSpec = Parse(
            "{\"title\":\"Shop\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"Goods\",\"title\":\"Goods\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"Sell price (AFN)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"ABC\",\"sell_price\":250}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"Good\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit_price\",\"label\":\"Unit price (AFN)\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\"," +
            "\"valueField\":\"sell_price\"}}]," +
            "\"rows\":[{\"good\":\"abc\"}]}]}",
            "math keys: case-variant lookup spec parses");
        if (caseSpec != null)
        {
            var sales = caseSpec.Entity("sales");
            double v;
            Check(DatabaseCompiler.TryEvaluateFormula(caseSpec, sales,
                    sales.Field("unit_price"), sales.Rows[0], out v) && v == 250,
                "math keys: autoFrom matches ABC/abc like Excel MATCH");
        }
    }
}
