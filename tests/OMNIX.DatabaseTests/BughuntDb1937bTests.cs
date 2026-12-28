using System;
using System.Collections.Generic;
using OMNIX.Core.Agent.Database;

// Database lane B 19:37: literal summary criteria in SUMPRODUCT form,
// constant /0, duplicate aggregate terms, lookup/autoFrom key types,
// NumberToWords rounding at 10^15, sample-number coercion, percent
// convention. Average-decimals display lives in the compiler/design
// format (other lane); here only that the value stays unrounded.
internal static class BughuntDb1937bTests
{
    private static Action<bool, string> _check;

    private static void Check(bool ok, string name, string detail = null)
    {
        if (!ok && detail != null) Console.WriteLine("  detail: " + detail);
        _check(ok, name);
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        NumericCriteria();
        ConstantZeroAndPercent();
        DuplicateAggregate();
        LookupKeyTypes();
        MoneyRounding();
        SampleCoercion();
    }

    private static DatabaseSpec Parse(string json, out List<string> errors)
    {
        return DatabaseSpecParser.Parse(json, out errors);
    }

    private static bool Rejected(string json, string fragment)
    {
        List<string> errors;
        var spec = Parse(json, out errors);
        return spec == null &&
               string.Join("; ", errors).Contains(fragment);
    }

    private static void NumericCriteria()
    {
        string longText = new string('ل', 300);
        // Literal-criteria contract (db0807/db2307, superseding
        // the COUNTIFS-coercion reading): FormulaCatalog criteria
        // are literal text — "5" is a code matching text "5"
        // only, even when a long companion criteria forces the
        // SUMPRODUCT twin. Typed numeric summary criteria are
        // routed by the compiler to its ISNUMBER form before
        // reaching this catalogue (db0807 G7), so no numeric
        // column is silently counted as text here.
        string sumIfs = FormulaCatalog.SumIfs("S", "B", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A", "5"),
                new KeyValuePair<string, string>("C", longText)
            });
        Check(sumIfs.Contains("SUMPRODUCT(") &&
              sumIfs.Contains("'S'!$A$5:$A$204=\"5\"") &&
              !sumIfs.Contains("ISNUMBER('S'!$A$5:$A$204)"),
            "db1937b numeric criteria: SUMPRODUCT matches literal text 5",
            sumIfs);
        // Exclusion is spelled Exclude(v) (plain "<>5" is the
        // literal choice "<>5"); the exact complement keeps
        // blanks in, as COUNTIFS "<>5" does.
        string countIfs = FormulaCatalog.CountIfs("S", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A",
                    FormulaCatalog.Exclude("5")),
                new KeyValuePair<string, string>("C", longText)
            });
        Check(countIfs.Contains("'S'!$A$5:$A$204<>\"5\""),
            "db1937b numeric criteria: SUMPRODUCT exclusion drops literal 5",
            countIfs);
        // The AverageIfs guard is always SUMPRODUCT: it must
        // count exactly the rows the exact twin sums (literal
        // exclusion in both), never a numeric-coercion guard
        // over a literal value, and the value stays unrounded.
        string average = FormulaCatalog.AverageIfs("S", "B", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A",
                    FormulaCatalog.Exclude("0"))
            });
        Check(average.Contains("'S'!$A$5:$A$204<>\"0\"") &&
              !average.Contains("ISNUMBER('S'!$A$5:$A$204)") &&
              !average.Contains("ROUND("),
            "db1937b numeric criteria: average guard literal, value unrounded",
            average);
        // Text criteria keep the literal form.
        string text = FormulaCatalog.CountIfs("S", 5, 204,
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("A", "حاضر"),
                new KeyValuePair<string, string>("C", longText)
            });
        Check(text.Contains("('S'!$A$5:$A$204=\"حاضر\")"),
            "db1937b numeric criteria: text criteria unchanged", text);
    }

    private static string FormulaSpec(string extraField, string rows)
    {
        return "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
               "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
               "{\"key\":\"fee\",\"label\":\"فیس (افغانی)\",\"type\":\"money\"}," +
               "{\"key\":\"qty\",\"label\":\"تعداد\",\"type\":\"number\"}," +
               extraField + "],\"rows\":[" + rows + "]}]}";
    }

    private static void ConstantZeroAndPercent()
    {
        Check(Rejected(FormulaSpec(
                "{\"key\":\"bad\",\"label\":\"بد\",\"type\":\"formula\",\"formula\":\"{fee}/0\"}",
                "{\"fee\":100,\"qty\":2}"), "constant zero"),
            "db1937b constant /0: {fee}/0 rejected");
        Check(Rejected(FormulaSpec(
                "{\"key\":\"bad\",\"label\":\"بد\",\"type\":\"formula\",\"formula\":\"{fee}/(2-2)\"}",
                "{\"fee\":100,\"qty\":2}"), "constant zero"),
            "db1937b constant /0: {fee}/(2-2) rejected");
        List<string> errors;
        Check(Parse(FormulaSpec(
                "{\"key\":\"share\",\"label\":\"سهم (افغانی)\",\"type\":\"formula\",\"formula\":\"{fee}/{qty}\"}",
                "{\"fee\":100,\"qty\":2}"), out errors) != null,
            "db1937b constant /0: field divisor still parses",
            string.Join("; ", errors));

        // Percent stays a fraction; *100 would display 6400.0%.
        Check(Rejected(FormulaSpec(
                "{\"key\":\"spent_percent\",\"label\":\"فیصدی مصرف\",\"type\":\"formula\",\"formula\":\"{fee}/{qty}*100\"}",
                "{\"fee\":100,\"qty\":2}"), "percent formula must stay a fraction"),
            "db1937b percent: *100 percent formula rejected");
        Check(Parse(FormulaSpec(
                "{\"key\":\"spent_percent\",\"label\":\"فیصدی مصرف\",\"type\":\"formula\",\"formula\":\"{qty}/{fee}\"}",
                "{\"fee\":100,\"qty\":2}"), out errors) != null,
            "db1937b percent: fraction percent formula parses",
            string.Join("; ", errors));
        // A percent field already holds 0.10; /100 shrinks 100x.
        string discount =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"total\",\"label\":\"مجموع (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"discount_percent\",\"label\":\"فیصدی تخفیف\",\"type\":\"number\"}," +
            "{\"key\":\"discount_amount\",\"label\":\"مبلغ تخفیف (افغانی)\",\"type\":\"formula\"," +
            "\"formula\":\"{total}*{discount_percent}/100\"}]," +
            "\"rows\":[{\"total\":1000,\"discount_percent\":0.1}]}]}";
        Check(Rejected(discount, "already holds a fraction"),
            "db1937b percent: percent field divided by 100 rejected");
        // Sample "10%" stores the fraction 0.10.
        string sample =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"discount_percent\",\"label\":\"فیصدی تخفیف\",\"type\":\"number\"}]," +
            "\"rows\":[{\"discount_percent\":\"10%\"}]}]}";
        var spec = Parse(sample, out errors);
        Check(spec != null &&
              Math.Abs((double)spec.Entities[0].Rows[0]["discount_percent"] - 0.1) < 1e-9,
            "db1937b percent: sample 10% stored as 0.10",
            string.Join("; ", errors));
    }

    private static string StockSpec(string terms)
    {
        return "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
               "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
               "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
               "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
               "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
               "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\"," +
               "\"terms\":[" + terms + "]}}]," +
               "\"rows\":[{\"name\":\"برنج\",\"opening_stock\":10}]}," +
               "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
               "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
               "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
               "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
               "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\"," +
               "\"choices\":[\"تکمیل\",\"لغو\"]}]," +
               "\"rows\":[{\"good\":\"برنج\",\"qty\":3,\"status\":\"تکمیل\"}]}]}";
    }

    private static void DuplicateAggregate()
    {
        string term = "{\"entity\":\"sales\",\"matchField\":\"good\"," +
                      "\"valueField\":\"qty\",\"sign\":-1," +
                      "\"excludeField\":\"status\",\"excludeValues\":[\"لغو\"]}";
        Check(Rejected(StockSpec(term + "," + term), "duplicate aggregate term"),
            "db1937b aggregate: duplicate term rejected");
        List<string> errors;
        Check(Parse(StockSpec(term), out errors) != null,
            "db1937b aggregate: single term still parses",
            string.Join("; ", errors));
    }

    private static void LookupKeyTypes()
    {
        // Lookup offering a numeric code: drop-down text never MATCHes it.
        string numericLookup =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"customers\",\"sheet\":\"مشتریان\",\"title\":\"مشتریان\",\"fields\":[" +
            "{\"key\":\"code\",\"label\":\"کد\",\"type\":\"number\"}," +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\"}]," +
            "\"rows\":[{\"code\":123,\"name\":\"احمد\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"customer\",\"label\":\"مشتری\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"customers\",\"field\":\"code\"}}]," +
            "\"rows\":[{\"customer\":\"123\"}]}]}";
        Check(Rejected(numericLookup, "lookup field \"code\""),
            "db1937b lookup: numeric lookup key rejected");
        // Numeric autoFrom pulling a text value: totals would read 0.
        string textPull =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"unit\",\"label\":\"واحد\",\"type\":\"text\"}]," +
            "\"rows\":[{\"name\":\"برنج\",\"unit\":\"کیلو\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"price\",\"label\":\"نرخ\",\"type\":\"money\"," +
            "\"autoFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"valueField\":\"unit\"}}]," +
            "\"rows\":[{\"good\":\"برنج\"}]}]}";
        Check(Rejected(textPull, "is not numeric"),
            "db1937b lookup: numeric autoFrom from text rejected");
        // Already fixed before this cycle: aggregate key-family check.
        string aggregateMismatch =
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"code\",\"label\":\"کد\",\"type\":\"number\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\"," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"code\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1}]}}]," +
            "\"rows\":[{\"code\":1,\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":3}]}]}";
        Check(Rejected(aggregateMismatch, "cannot match matchField"),
            "db1937b lookup: aggregate key-family mismatch already rejected");
    }

    private static void MoneyRounding()
    {
        // Rounding crosses 10^15: documented range error, not
        // IndexOutOfRange from the scale table.
        bool rangeError = false;
        try { NumberToWords.Money(999999999999999.5m, true, "افغانی", null); }
        catch (ArgumentOutOfRangeException) { rangeError = true; }
        Check(rangeError,
            "db1937b words: AFN rounding to 10^15 is a range error");
        rangeError = false;
        try
        {
            NumberToWords.Money(999999999999999.995m, false, "dollars", "cents");
        }
        catch (ArgumentOutOfRangeException) { rangeError = true; }
        Check(rangeError,
            "db1937b words: USD rounding to 10^15 is a range error");
        Check(NumberToWords.Money(999999999999999.49m, true, "افغانی", null)
                  .Contains("تریلیون"),
            "db1937b words: just below 10^15 still spells");
    }

    private static void SampleCoercion()
    {
        double amount;
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("$1 2,3 AFN", out amount),
            "db1937b coercion: $1 2,3 AFN does not become 123");
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("$12 AFN", out amount),
            "db1937b coercion: conflicting currency units rejected");
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("1 2", out amount),
            "db1937b coercion: two numbers do not join");
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("12,50", out amount),
            "db1937b coercion: decimal comma does not become 1250");
        Check(DatabaseSpecParser.TryCoerceSampleNumber("1,250 افغانی", out amount) &&
              amount == 1250,
            "db1937b coercion: grouped AFN amount still coerces");
        Check(DatabaseSpecParser.TryCoerceSampleNumber("1 250", out amount) &&
              amount == 1250,
            "db1937b coercion: space-grouped amount still coerces");
        Check(DatabaseSpecParser.TryCoerceSampleNumber("$12.50", out amount) &&
              amount == 12.5,
            "db1937b coercion: dollar amount still coerces");
    }
}
