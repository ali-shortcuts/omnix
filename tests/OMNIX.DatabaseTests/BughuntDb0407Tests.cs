using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;

// Database/formula leftovers (04:07 lane, base 02f6796): COUNTIF-family
// criteria over Excel's 255-char limit, distinct-count wildcard/255
// handling, long item-name keys in stock/lookup formulas, amount in
// words (fa/en), and weak-model sample tolerance (Persian-digit
// amounts, Arabic ي/ك choices, phone shapes, folded duplicate headers).
internal static class BughuntDb0407Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool ok, string name, string detail = null)
    {
        _check(ok, name, detail);
    }

    // Every string literal in the formula, unescaped, in order.
    private static List<string> Literals(string formula)
    {
        var literals = new List<string>();
        for (int i = 0; i < formula.Length; i++)
        {
            if (formula[i] != '"') continue;
            var sb = new System.Text.StringBuilder();
            for (i++; i < formula.Length; i++)
            {
                if (formula[i] == '"')
                {
                    if (i + 1 < formula.Length && formula[i + 1] == '"')
                    { sb.Append('"'); i++; continue; }
                    break;
                }
                sb.Append(formula[i]);
            }
            literals.Add(sb.ToString());
        }
        return literals;
    }

    private static bool NoLiteralOver255(string formula)
    {
        return Literals(formula).All(l => l.Length <= 255);
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;
        LongCriteria();
        DistinctCountTests();
        LongKeyTests();
        NumberToWordsTests();
        WeakModelSampleTests();
    }

    private static void LongCriteria()
    {
        string at255 = new string('ا', 255);
        string at256 = new string('ا', 256);
        string long300 = new string('ب', 300);

        Check(FormulaCatalog.CountIf("S", "A", 5, 204, at255)
                  .StartsWith("=COUNTIF("),
            "db0407 criteria: 255 chars stays COUNTIF");
        string over = FormulaCatalog.CountIf("S", "A", 5, 204, at256);
        Check(over.StartsWith("=SUMPRODUCT(--(") && !over.Contains("COUNTIF("),
            "db0407 criteria: 256 chars leaves COUNTIF", over.Substring(0, 60));
        Check(NoLiteralOver255(over) &&
              string.Join("", Literals(over)) == at256,
            "db0407 criteria: long literal chunked and lossless");

        // Escaped length is what Excel limits: 200 stars escape to 400.
        string stars = new string('*', 200);
        string starFormula = FormulaCatalog.CountIf("S", "A", 5, 204, stars);
        Check(starFormula.StartsWith("=SUMPRODUCT(--(") &&
              string.Join("", Literals(starFormula)) == stars,
            "db0407 criteria: escaped-overflow criteria use equality");

        string sumIf = FormulaCatalog.SumIf("S", "A", "B", 5, 204, long300);
        Check(sumIf.StartsWith("=SUMPRODUCT(IF(--(IFERROR((") &&
              sumIf.EndsWith("$B$5:$B$204,0))"),
            "db0407 criteria: long SUMIF -> SUMPRODUCT IF form (error-safe)",
            sumIf.Substring(0, 60));

        var criteria = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("A", long300),
            new KeyValuePair<string, string>("K", "<>لغو")
        };
        string sumIfs = FormulaCatalog.SumIfs("S", "B", 5, 204, criteria);
        Check(sumIfs.StartsWith("=SUMPRODUCT(IF((") && !sumIfs.Contains("SUMIFS(") &&
              sumIfs.Contains("<>\"لغو\"") && NoLiteralOver255(sumIfs),
            "db0407 criteria: long SUMIFS keeps لغو exclusion", sumIfs.Substring(0, 80));
        string countIfs = FormulaCatalog.CountIfs("S", 5, 204, criteria);
        Check(countIfs.StartsWith("=SUMPRODUCT((") && !countIfs.Contains("COUNTIFS("),
            "db0407 criteria: long COUNTIFS -> SUMPRODUCT");
        string local = FormulaCatalog.SumIfsLocal("B", 5, 204, criteria);
        Check(local.StartsWith("=SUMPRODUCT(IF((") && !local.Contains("'S'"),
            "db0407 criteria: long local SUMIFS -> SUMPRODUCT");
        string average = FormulaCatalog.AverageIfs("S", "B", 5, 204, criteria);
        Check(!average.Contains("AVERAGEIFS(") && average.Contains("/SUMPRODUCT(ISNUMBER(") &&
              NoLiteralOver255(average),
            "db0407 criteria: long AVERAGEIFS -> guarded SUMPRODUCT ratio",
            average.Substring(0, 80));

        // Short criteria keep the classic shapes (golden compatibility).
        var shortCriteria = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("K", "<>لغو")
        };
        Check(FormulaCatalog.SumIfs("S", "B", 5, 204, shortCriteria)
                  .StartsWith("=SUMIFS("),
            "db0407 criteria: short SUMIFS unchanged");
        Check(FormulaCatalog.AverageIfs("S", "B", 5, 204, shortCriteria)
                  .Contains("AVERAGEIFS("),
            "db0407 criteria: short AVERAGEIFS unchanged");

        // Quote-heavy criteria: the AverageIfs guard literal doubles
        // past 255 even though the criteria itself is short enough.
        var quotes = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("A", new string('"', 200))
        };
        string quoteAverage = FormulaCatalog.AverageIfs("S", "B", 5, 204, quotes);
        Check(quoteAverage.Contains("AVERAGEIFS(") && NoLiteralOver255(quoteAverage),
            "db0407 criteria: quote-heavy guard literal chunked");

        // Chunking never splits a surrogate pair.
        string emoji = new string('a', 199) + "\U0001F600" + new string('b', 60);
        string literal = FormulaCatalog.TextLiteral(emoji);
        Check(NoLiteralOver255("=" + literal) &&
              string.Join("", Literals("=" + literal)) == emoji,
            "db0407 literal: surrogate pair survives chunking");
        _eq("\"\"", FormulaCatalog.TextLiteral(""),
            "db0407 literal: empty is empty literal");
        _eq("\"a\"\"b\"", FormulaCatalog.TextLiteral("a\"b"),
            "db0407 literal: quotes doubled");

        // Currency-separated aggregation with a long label: AGGREGATE
        // match literal chunked; sum routes through the fallback.
        string longCurrency = new string('ع', 300);
        string max = ExcelAnalysisPlanner.AggregationFormula(
            "max", "فروش", "F", 5, 204, "G", longCurrency);
        Check(max.Contains("AGGREGATE(14,6,") && NoLiteralOver255(max),
            "db0407 criteria: long currency AGGREGATE literal chunked");
        string sum = ExcelAnalysisPlanner.AggregationFormula(
            "sum", "فروش", "F", 5, 204, "G", longCurrency);
        Check(sum.StartsWith("=SUMPRODUCT(") && NoLiteralOver255(sum),
            "db0407 criteria: long currency sum separated via SUMPRODUCT");
        Check(FormulaCatalog.IsCompatibleWith(over, 15) &&
              FormulaCatalog.IsCompatibleWith(average, 15) &&
              FormulaCatalog.IsCompatibleWith(max, 15),
            "db0407 criteria: long forms Office 2013 compatible");
    }

    private static void DistinctCountTests()
    {
        string distinct = FormulaCatalog.DistinctCount("فروش", "B", 5, 204);
        Check(distinct.Contains("MMULT(") && distinct.Contains("TRANSPOSE(") &&
              !distinct.Contains("COUNTIF("),
            "db0407 distinct: equality/MMULT form, no COUNTIF", distinct);
        Check(distinct.Contains("<>\"\"),0)/(MMULT") &&
              distinct.Contains("*(TRANSPOSE("),
            "db0407 distinct: blanks excluded from numerator and denominator");
        Check(FormulaCatalog.IsCompatibleWith(distinct, 15),
            "db0407 distinct: Office 2013 compatible");
        bool threw = false;
        try { FormulaCatalog.DistinctCount("S", "A", 5, 5000); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "db0407 distinct: oversized range refused with reason");
        var pattern = ExcelAnalysisPlanner.ExtraPatterns()
            .FirstOrDefault(p => p.NameEn == "Distinct count");
        Check(pattern != null && pattern.ExcelExample == distinct,
            "db0407 distinct: catalogue pattern uses the fixed form");
    }

    private static void LongKeyTests()
    {
        string lookup = FormulaCatalog.LookupValue("$C5", "اجناس", "B", "E", 5, 204);
        Check(lookup.Contains("AND(ISTEXT($C5),LEN(SUBSTITUTE(") &&
              lookup.Contains(">255)") &&
              lookup.Contains("MATCH(1,INDEX(IFERROR(--("),
            "db0407 long key: lookup branches past 255 chars", lookup);
        Check(lookup.Contains("MATCH(IF(ISTEXT($C5),SUBSTITUTE("),
            "db0407 long key: normal INDEX/MATCH path retained");
        Check(FormulaCatalog.IsCompatibleWith(lookup, 15),
            "db0407 long key: lookup Office 2013 compatible");

        // دوکان stock aggregate carries the same branch.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی فعلی\",\"type\":\"formula\",\"total\":true," +
            "\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\"," +
            "\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\"," +
            "\"sign\":-1,\"excludeField\":\"status\",\"excludeValues\":[\"لغو\"]}]}}]," +
            "\"rows\":[{\"name\":\"برنج\",\"opening_stock\":10}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\",\"total\":true}," +
            "{\"key\":\"status\",\"label\":\"حالت فروش\",\"type\":\"choice\"," +
            "\"choices\":[\"تکمیل\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":3,\"status\":\"تکمیل\"}]}]}",
            out errors);
        Check(spec != null, "db0407 long key: shop spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var stage = plan.Stages.FirstOrDefault(s => s.Id == "db-aggregate-goods-stock");
        string formula = stage != null ? (string)stage.Args["formula"] : "";
        // db0607: "=" exact-match prefix counts toward the 255 cap,
        // so the long-key branch threshold is >254, not >255.
        Check(formula.Contains("LEN(SUBSTITUTE(SUBSTITUTE(SUBSTITUTE($B5") &&
              formula.Contains(">254)") && formula.Contains("SUMPRODUCT(IF(--(") &&
              formula.Contains("<>\"لغو\"") && formula.Contains("SUMIFS("),
            "db0407 long key: stock aggregate branches, لغو excluded both ways",
            formula);
        Check(FormulaCatalog.IsCompatibleWith(formula, 15),
            "db0407 long key: stock formula Office 2013 compatible");
    }

    private static void NumberToWordsTests()
    {
        _eq("صفر", NumberToWords.Persian(0m), "db0407 words fa: zero");
        _eq("نزده", NumberToWords.Persian(19m), "db0407 words fa: nineteen Dari form");
        _eq("بیست و یک", NumberToWords.Persian(21m), "db0407 words fa: twenty-one");
        _eq("یکصد", NumberToWords.Persian(100m), "db0407 words fa: hundred");
        _eq("یک هزار و دوصد و سی و چهار", NumberToWords.Persian(1234m),
            "db0407 words fa: 1234");
        _eq("یک میلیون", NumberToWords.Persian(1000000m), "db0407 words fa: million");
        _eq("منفی پنج", NumberToWords.Persian(-5m), "db0407 words fa: negative");
        _eq("دوازده ممیز پنج", NumberToWords.Persian(12.5m),
            "db0407 words fa: fraction");
        _eq("zero", NumberToWords.English(0m), "db0407 words en: zero");
        _eq("one thousand two hundred thirty-four",
            NumberToWords.English(1234m), "db0407 words en: 1234");
        _eq("twelve point five", NumberToWords.English(12.5m),
            "db0407 words en: fraction");
        _eq("minus five", NumberToWords.English(-5m), "db0407 words en: negative");

        _eq("یک هزار و دوصد و پنجاه افغانی",
            NumberToWords.Money(1250m, true, "افغانی", null),
            "db0407 words money: AFN whole");
        _eq("سه افغانی", NumberToWords.Money(2.5m, true, "افغانی", null),
            "db0407 words money: AFN rounds half away from zero like Excel");
        _eq("twelve dollars and thirty-four cents",
            NumberToWords.Money(12.34m, false, "dollars", "cents"),
            "db0407 words money: USD cents");
        _eq("twelve dollars and thirty-five cents",
            NumberToWords.Money(12.345m, false, "dollars", "cents"),
            "db0407 words money: cents round like Excel ROUND");
        _eq("twelve dollars",
            NumberToWords.Money(12.00m, false, "dollars", "cents"),
            "db0407 words money: zero minor omitted");

        bool threw = false;
        try { NumberToWords.Persian(1000000000000000m); }
        catch (ArgumentOutOfRangeException) { threw = true; }
        Check(threw, "db0407 words: beyond Excel precision refused");
        threw = false;
        try { NumberToWords.Money(10m, true, " ", null); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "db0407 words money: unit required");
    }

    private static void WeakModelSampleTests()
    {
        double amount;
        Check(DatabaseSpecParser.TryCoerceSampleNumber("۱۲۵۰", out amount) &&
              amount == 1250, "db0407 coerce: Persian digits");
        Check(DatabaseSpecParser.TryCoerceSampleNumber("1,250 افغانی", out amount) &&
              amount == 1250, "db0407 coerce: thousands + currency word");
        Check(DatabaseSpecParser.TryCoerceSampleNumber("۱۲٫۵", out amount) &&
              amount == 12.5, "db0407 coerce: Arabic decimal separator");
        Check(DatabaseSpecParser.TryCoerceSampleNumber("$12.50", out amount) &&
              amount == 12.5, "db0407 coerce: dollar prefix");
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("50%", out amount),
            "db0407 coerce: percent refused (ambiguous)");
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("دوازده", out amount),
            "db0407 coerce: words refused");
        Check(!DatabaseSpecParser.TryCoerceSampleNumber("1-2", out amount),
            "db0407 coerce: range refused");

        Check(DatabaseSpecParser.FoldKey("قيمت") ==
              DatabaseSpecParser.FoldKey("قیمت"),
            "db0407 fold: Arabic ي equals Dari ی");
        Check(DatabaseSpecParser.FoldKey("پرداخت‌شده") ==
              DatabaseSpecParser.FoldKey("پرداخت شده"),
            "db0407 fold: ZWNJ equals space");
        Check(DatabaseSpecParser.FoldKey("روغن 10*40") !=
              DatabaseSpecParser.FoldKey("روغن 10 40"),
            "db0407 fold: punctuation kept, distinct goods stay distinct");
        _eq("0700 123 456", DatabaseSpecParser.CanonicalPhone("+93 700 123 456"),
            "db0407 phone: +93 canonicalised");
        _eq("0700 123 456", DatabaseSpecParser.CanonicalPhone("۰۷۰۰۱۲۳۴۵۶"),
            "db0407 phone: Persian digits canonicalised");

        // One weak-model spec: text amounts, Arabic-ي choice, +93 phone,
        // Arabic-ي lookup value — parses, canonicalises, compiles.
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام جنس\",\"type\":\"text\"}," +
            "{\"key\":\"sell_price\",\"label\":\"قیمت فروش\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"قیمت ویژه\",\"sell_price\":\"۱٬۲۵۰ افغانی\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\"," +
            "\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"currency\",\"label\":\"واحد پول\",\"type\":\"choice\"," +
            "\"choices\":[\"افغانی\",\"دالر\"]}," +
            "{\"key\":\"phone\",\"label\":\"شماره تماس\",\"type\":\"phone\"}]," +
            "\"rows\":[{\"good\":\"قيمت ویژه\",\"qty\":\"۱۲\"," +
            "\"currency\":\"افغانى\",\"phone\":\"+93 700 123 456\"}]}]}",
            out errors);
        Check(spec != null, "db0407 weak model: spec parses without repair round",
            string.Join("; ", errors));
        if (spec != null)
        {
            var goods = spec.Entity("goods").Rows[0];
            var sale = spec.Entity("sales").Rows[0];
            Check(goods["sell_price"].Type == JTokenType.Integer &&
                  (long)goods["sell_price"] == 1250,
                "db0407 weak model: amount stored as number");
            Check((string)sale["currency"] == "افغانی",
                "db0407 weak model: choice canonicalised to Dari spelling");
            Check((string)sale["good"] == "قیمت ویژه",
                "db0407 weak model: lookup value canonicalised for MATCH");
            Check((string)sale["phone"] == "0700 123 456",
                "db0407 weak model: phone stored canonical");
            Check((long)sale["qty"] == 12,
                "db0407 weak model: qty coerced");
            var plan = DatabaseCompiler.Compile(spec);
            Check(plan != null && plan.Stages.Count > 0,
                "db0407 weak model: canonicalised spec compiles");
        }

        // Duplicate headers that only differ by Arabic/Dari letters.
        var dup = DatabaseSpecParser.Parse(
            "{\"title\":\"دکان\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"a\",\"label\":\"قیمت\",\"type\":\"money\"}," +
            "{\"key\":\"b\",\"label\":\"قيمت\",\"type\":\"money\"}]}]}",
            out errors);
        Check(dup == null && errors.Any(e => e.Contains("duplicate label")),
            "db0407 duplicate: ي/ی headers rejected as duplicates",
            string.Join("; ", errors));
    }
}
