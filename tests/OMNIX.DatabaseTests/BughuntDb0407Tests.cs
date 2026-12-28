using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using System.IO;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;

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
        EvidenceOnlyPreview();
        ShapeParagraphProbe();
        FreshGuards();
        CurrencyConversionRounding();
        JalaliLookupCanonical();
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
        // Long-key branch: raw key >240, or escaped criteria
        // ("=" prefix + ~ * ? doubling) past the 255 cap.
        Check(formula.Contains("LEN($B5)>240") &&
              formula.Contains("LEN(SUBSTITUTE($B5,\"~\",\"\"))") &&
              formula.Contains("+1>255") &&
              formula.Contains("SUMPRODUCT(IF(--(") &&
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

    private static WritePreview Preview(JournalSnapshot snapshot)
    {
        return new WritePreview
        {
            ToolName = ToolNames.ExecuteOfficeCapability,
            ArgumentsJson = "{\"capability\":\"notes.append\"}",
            Safety = WriteSafety.Routine,
            SummaryEn = "Set shape text",
            SummaryFa = "تنظیم متن شکل",
            DetailsEn = "Before: a\nAfter: b",
            DetailsFa = "قبل: a\nبعد: b",
            JournalSnapshot = snapshot
        };
    }

    // A truncated (evidence-only) snapshot means Reject can never
    // undo this write. The preview must say so visibly (summary, not
    // collapsed details), force the explicit modal, and require
    // confirmation even in Full access — previously a routine
    // evidence-only write auto-applied in Edit with no warning.

    private static void EvidenceOnlyPreview()
    {
        var truncated = Preview(new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointShapeText,
            Truncated = true
        });
        Check(ConfirmationPresentation.IsEvidenceOnly(truncated),
            "bughunt-db0407: truncated snapshot is evidence-only");
        Check(!ConfirmationPresentation.UseInlineComposer(truncated),
            "bughunt-db0407: evidence-only never inline composer");
        Check(ConfirmationPresentation.RequiresConfirmation(
                AgentMode.Edit, truncated),
            "bughunt-db0407: evidence-only confirms in Full access");
        Check(ConfirmationPresentation.ApplyIrreversibleWarning(truncated),
            "bughunt-db0407: warning applied to evidence-only");
        Check(truncated.Safety == WriteSafety.DestructiveExisting,
            "bughunt-db0407: evidence-only escalates safety");
        Check(truncated.SummaryEn.Contains("cannot be undone") &&
              truncated.SummaryFa.Contains("برگردانده"),
            "bughunt-db0407: warning visible in both summaries",
            truncated.SummaryEn);
        string onceEn = truncated.SummaryEn;
        ConfirmationPresentation.ApplyIrreversibleWarning(truncated);
        Check(truncated.SummaryEn == onceEn,
            "bughunt-db0407: warning idempotent");

        var noneKind = Preview(new JournalSnapshot
        {
            Kind = JournalRevertKind.None
        });
        Check(ConfirmationPresentation.IsEvidenceOnly(noneKind),
            "bughunt-db0407: kind-none snapshot is evidence-only");

        var reversible = Preview(new JournalSnapshot
        {
            Kind = JournalRevertKind.PowerPointShapeText,
            Truncated = false
        });
        Check(!ConfirmationPresentation.IsEvidenceOnly(reversible),
            "bughunt-db0407: reversible snapshot not evidence-only");
        Check(!ConfirmationPresentation.ApplyIrreversibleWarning(reversible),
            "bughunt-db0407: no warning on reversible write");
        Check(reversible.Safety == WriteSafety.Routine &&
              !reversible.SummaryEn.Contains("cannot be undone"),
            "bughunt-db0407: reversible preview untouched");
        Check(!ConfirmationPresentation.RequiresConfirmation(
                AgentMode.Edit, reversible),
            "bughunt-db0407: routine reversible still auto in Full access");
        Check(ConfirmationPresentation.RequiresConfirmation(
                AgentMode.Plan, reversible),
            "bughunt-db0407: Plan still confirms reversible");

        var noSnapshot = Preview(null);
        Check(!ConfirmationPresentation.IsEvidenceOnly(noSnapshot),
            "bughunt-db0407: no snapshot is not evidence-only label");

        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        Check(executor.Contains("ApplyIrreversibleWarning(preview)"),
            "bughunt-db0407: executor applies preview warning");
        string controller = Source("src", "OMNIX.Core", "Ui",
            "WorkspaceController.cs");
        Check(controller.Contains(
                "ConfirmationPresentation.RequiresConfirmation("),
            "bughunt-db0407: controller honours evidence-only confirm");
        string en = Source("src", "OMNIX.Core", "Localization",
            "Strings-en.xml");
        string fa = Source("src", "OMNIX.Core", "Localization",
            "Strings-fa.xml");
        Check(en.Contains("S.Journal.EvidenceOnlyWarning") &&
              fa.Contains("S.Journal.EvidenceOnlyWarning"),
            "bughunt-db0407: evidence-only warning localized fa+en");
        string dialogs = Source("src", "OMNIX.Core", "Ui", "Dialogs",
            "OmnixDialogs.cs");
        Check(dialogs.Contains("S.Journal.EvidenceOnlyWarning"),
            "bughunt-db0407: modal shows evidence-only warning");
    }

    // Shape text snapshot stores plain text + whole-range design
    // fields only: mixed paragraph alignment/bullet/indent (and a
    // mixed complex-script font) flattened on Reject while the
    // text read-back passed. Probe signatures must cover them.

    private static void ShapeParagraphProbe()
    {
        Check(!PowerPointFidelity.ParagraphFormatUnrestorable(
                new List<string> { "1|0|1", "1|0|1" }, false),
            "bughunt-db0407: uniform paragraphs reversible");
        Check(PowerPointFidelity.ParagraphFormatUnrestorable(
                new List<string> { "1|0|1", "3|0|1" }, false),
            "bughunt-db0407: mixed alignment unrestorable");
        Check(PowerPointFidelity.ParagraphFormatUnrestorable(
                new List<string> { "1|0|1", "1|1|1" }, false),
            "bughunt-db0407: mixed bullet unrestorable");
        Check(PowerPointFidelity.ParagraphFormatUnrestorable(
                new List<string> { "1|0|1" }, true),
            "bughunt-db0407: failed paragraph probe unrestorable");
        Check(PowerPointFidelity.ParagraphFormatUnrestorable(null, false),
            "bughunt-db0407: missing paragraph probe unrestorable");

        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(ppt.Contains("NameComplexScript") &&
              ppt.Contains("ParagraphFormatUnrestorable(") &&
              ppt.Contains("IndentLevel"),
            "bughunt-db0407: PPT probe covers cs-font/para/indent");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(excel.Contains("ParagraphFormatUnrestorable(") &&
              excel.Contains("ShapeHyperlinkUnrestorable(shape)"),
            "bughunt-db0407: Excel probe covers para + hyperlink");
    }

    // Fresh hunt (parallel read-only hunter, verified in code):
    // legacy ExcelNewSheets without identity markers deleted by
    // name alone; marker stamp deleted another build's marker;
    // Word mixed Bi font name undetected; PPT table cell read
    // failure captured as empty text.

    private static JournalEntry Entry(JournalSnapshot snapshot)
    {
        return new JournalEntry
        {
            Host = "Excel",
            DocumentKey = JournalEntry.DocumentKeyFor(
                "C:\\books\\data.xlsx"),
            Snapshot = snapshot
        };
    }

    private static void FreshGuards()
    {
        Check(!Entry(new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = new List<string> { "Data" }
            }).Reversible,
            "bughunt-db0407: legacy new-sheets no markers not reversible");
        Check(!Entry(new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = new List<string> { "Data", "Sales" },
                SheetMarkers = new List<string> { "only-one" }
            }).Reversible,
            "bughunt-db0407: marker count mismatch not reversible");
        Check(Entry(new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = new List<string> { "Data" },
                SheetMarkers = JournalSnapshot.SheetMarkersFor(
                    new List<string> { "Data" }),
                // db0507: content hash is also required now.
                SheetContentHashes = new List<string> { "abc" }
            }).Reversible,
            "bughunt-db0407: marked new-sheets stays reversible");

        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(excel.Contains("MarkerRefersToSheet(") &&
              excel.Contains("never steal"),
            "bughunt-db0407: marker stamp never steals another build");
        Check(!excel.Contains(
                "if (snapshot.SheetMarkers != null &&"),
            "bughunt-db0407: DeleteSheets marker check unconditional");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(word.Contains("string.IsNullOrEmpty(nameBi)"),
            "bughunt-db0407: Word mixed Bi font name detected");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        Check(ppt.Contains("CellTexts.Exists(t => t == null)"),
            "bughunt-db0407: PPT unread table cell truncates snapshot");
    }

    // AFN/USD conversion inherited the SOURCE currency precision:
    // USD->AFN total stored ROUND(...,2) under a whole-AFN display
    // (lines displayed 72+72 over a 143 total), AFN->USD quotient
    // got no ROUND at all (division guard). Own heading naming
    // exactly one currency decides; unit rates stay unrounded.

    private static void CurrencyConversionRounding()
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(
            @"{""title"":""صرافی"",""language"":""fa"",""entities"":[" +
            @"{""key"":""ex"",""sheet"":""تبادله"",""title"":""تبادله"",""fields"":[" +
            @"{""key"":""amount_usd"",""label"":""مبلغ (دالر)"",""type"":""money""}," +
            @"{""key"":""amount_afn"",""label"":""مبلغ (افغانی)"",""type"":""money""}," +
            @"{""key"":""rate"",""label"":""نرخ دالر (افغانی)"",""type"":""money""}," +
            @"{""key"":""qty"",""label"":""مقدار"",""type"":""number""}," +
            @"{""key"":""total_afn"",""label"":""مجموع (افغانی)"",""type"":""formula""," +
            @"""formula"":""{amount_usd}*{rate}"",""total"":true}," +
            @"{""key"":""total_usd"",""label"":""مجموع (دالر)"",""type"":""formula""," +
            @"""formula"":""{amount_afn}/{rate}"",""total"":true}," +
            @"{""key"":""unit_rate"",""label"":""نرخ فی واحد (افغانی)"",""type"":""formula""," +
            @"""formula"":""{amount_afn}/{qty}""}]," +
            @"""rows"":[{""amount_usd"":1.02,""amount_afn"":99.68,""rate"":70.2,""qty"":3}]}]}",
            out errors);
        Check(spec != null, "bughunt-db0407: conversion spec parses",
            string.Join("; ", errors));
        if (spec == null) return;
        var ex = spec.Entity("ex");
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_afn")) == 0,
            "bughunt-db0407: USD->AFN total rounds whole AFN",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_afn"))));
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_usd")) == 2,
            "bughunt-db0407: AFN->USD total rounds cents",
            Convert.ToString(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("total_usd"))));
        Check(AccountingSemantics.MoneyDecimals(
                ex, ex.Field("unit_rate")) == null,
            "bughunt-db0407: per-unit rate stays unrounded");
    }

    private static void JalaliLookupCanonical()
    {
        int y, m, d;
        Check(JalaliCalendar.TryParse("\uFEFF 1403/07/15",
                out y, out m, out d) && y == 1403 && m == 7 && d == 15,
            "bughunt-db0407: Jalali BOM-then-space parses");
        int my, mm;
        Check(JalaliGrouping.TryParseMonthKey("1403-07",
                out my, out mm) && my == 1403 && mm == 7,
            "bughunt-db0407: Jalali month key dash parses");
        string formula = FormulaCatalog.LookupValueComposite(
            "$B5", "$C5", "قیمت‌ها", "A", "B", "C", 5, 100,
            false, true);
        Check(formula.Contains("SUBSTITUTE"),
            "bughunt-db0407: jalali lookup dimension canonicalised",
            formula);
        string plain = FormulaCatalog.LookupValueComposite(
            "$B5", "$C5", "قیمت‌ها", "A", "B", "C", 5, 100);
        Check(!plain.Contains("SUBSTITUTE"),
            "bughunt-db0407: plain lookup unchanged");
        string compiler = Source("src", "OMNIX.Core", "Agent",
            "Database", "DatabaseCompiler.cs");
        Check(compiler.Contains("LookupValueComposite3(") &&
              compiler.Contains("IsJalaliField(spec, target.Field("),
            "bughunt-db0407: compiler flags jalali lookup dims");
    }

    private static string Source(params string[] parts)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = dir;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Directory.GetParent(dir) == null
                ? null : Directory.GetParent(dir).FullName;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }
}
