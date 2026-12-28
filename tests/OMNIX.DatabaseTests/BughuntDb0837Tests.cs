using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;
using OMNIX.Core.Util;

// Database/Word/PPT bug-hunt regressions (base 9e6b54d, cycle
// 2026-12-24 08:37 Kabul): negated statuses excluded from totals,
// numeric lookup targets that never MATCH, silent caps splitting
// currency dimensions/totals, planner/capability parity, Word
// revert identity anchors, PPT table revert clobbering later edits.
internal static class BughuntDb0837Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name)
    { _eq(expected, actual, name); }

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

    private static DatabaseSpec Parse(string json, string name)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null, name, string.Join("; ", errors));
        return spec;
    }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        LaneChunkedCriteria();
        NegatedStatusCounts();
        NumericLookupRefused();
        ExcludeValuesStrict();
        CompositeKeySignature();
        UniqueGuardLiteral();
        SheetCollision();
        PlannerParity();
        LiteralCriteriaAndAddress();
        LocalizedNumberMalformed();
        WordAnchorAndHeader();
        WordSourceGuards();
        PptTableRestoreScope();
        PptNoFillAndRename();
        PptRequiredAndGeometry();
    }

    private static DbField ChoiceField(params string[] choices)
    {
        return new DbField { Key = "status", Label = "حالت",
            Type = "choice", Choices = new List<string>(choices) };
    }

    private static void NegatedStatusCounts()
    {
        var excluded = AccountingSemantics.ExcludedValuesFor(
            ChoiceField("تکمیل", "لغو نشده", "حذف نشده", "رد نشده",
                "لغو", "لغو شده توسط مشتری", "تأیید نشده"));
        Check(!excluded.Contains("لغو نشده") &&
              !excluded.Contains("حذف نشده") &&
              !excluded.Contains("رد نشده"),
            "bughunt-db0837: negated لغو/حذف/رد نشده still count",
            string.Join(",", excluded));
        Check(excluded.Contains("لغو") &&
              excluded.Contains("لغو شده توسط مشتری") &&
              excluded.Contains("تأیید نشده"),
            "bughunt-db0837: لغو/qualified/تأیید نشده still excluded",
            string.Join(",", excluded));
    }

    private static string LookupSpec(string codeType, string codeValue)
    {
        return "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"code\",\"label\":\"شماره جنس\",\"type\":\"" + codeType + "\"}," +
            "{\"key\":\"price\",\"label\":\"قیمت (افغانی)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"code\":" + codeValue + ",\"price\":50}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"code\"}}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}]," +
            "\"rows\":[{\"good\":\"123\",\"qty\":1}]}]}";
    }

    private static void NumericLookupRefused()
    {
        List<string> errors;
        var bad = DatabaseSpecParser.Parse(LookupSpec("number", "123"),
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("lookup")),
            "bughunt-db0837: numeric lookup target refused",
            string.Join("; ", errors));
        var ok = Parse(LookupSpec("text", "\"123\""),
            "bughunt-db0837: text code lookup parses");
        Check(ok != null, "bughunt-db0837: text lookup kept");
    }

    private static string StockSpec(string termExtra)
    {
        return "{\"title\":\"T\",\"language\":\"fa\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"اجناس\",\"title\":\"اجناس\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"نام\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"opening_stock\",\"label\":\"موجودی اول دوره\",\"type\":\"number\"}," +
            "{\"key\":\"stock\",\"label\":\"موجودی\",\"type\":\"formula\",\"aggregate\":{\"baseField\":\"opening_stock\",\"selfMatchField\":\"name\",\"terms\":[{\"entity\":\"sales\",\"matchField\":\"good\",\"valueField\":\"qty\",\"sign\":-1" + termExtra + "}]}}]," +
            "\"rows\":[{\"name\":\"برنج\"}]}," +
            "{\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"جنس\",\"type\":\"text\"}," +
            "{\"key\":\"qty\",\"label\":\"مقدار\",\"type\":\"number\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\",\"choices\":[\"تکمیل\",\"لغو\"]}]," +
            "\"rows\":[{\"good\":\"برنج\",\"qty\":10,\"status\":\"لغو\"}]}]}";
    }

    private static void ExcludeValuesStrict()
    {
        List<string> errors;
        string many = string.Join(",", Enumerable.Range(1, 17)
            .Select(i => "\"v" + i + "\""));
        var bad = DatabaseSpecParser.Parse(StockSpec(
            ",\"excludeField\":\"status\",\"excludeValues\":[" + many + "]"),
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("excludeValues")),
            "bughunt-db0837: 17 excludeValues refused, not truncated",
            string.Join("; ", errors));
        bad = DatabaseSpecParser.Parse(StockSpec(
            ",\"excludeField\":\"status\",\"excludeValues\":\"لغو\""),
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("excludeValues")),
            "bughunt-db0837: bare-string excludeValues refused",
            string.Join("; ", errors));
        bad = DatabaseSpecParser.Parse(StockSpec(
            ",\"excludeField\":\"status\",\"excludeValues\":[1]"),
            out errors);
        Check(bad == null && errors.Any(e => e.Contains("excludeValues")),
            "bughunt-db0837: non-string excludeValues refused",
            string.Join("; ", errors));
    }

    private static void CompositeKeySignature()
    {
        // (name="a + b", unit="c") vs (name="a", unit="b + c") used
        // to sign identically and reject a valid catalogue.
        string json =
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[" +
            "{\"key\":\"goods\",\"sheet\":\"Goods\",\"title\":\"Goods\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"unit\",\"label\":\"Unit\",\"type\":\"choice\",\"choices\":[\"c\",\"b + c\"]}," +
            "{\"key\":\"price\",\"label\":\"Price\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"a + b\",\"unit\":\"c\",\"price\":1}," +
            "{\"name\":\"a\",\"unit\":\"b + c\",\"price\":2}]}," +
            "{\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"good\",\"label\":\"Good\",\"type\":\"lookup\",\"lookup\":{\"entity\":\"goods\",\"field\":\"name\"}}," +
            "{\"key\":\"unit\",\"label\":\"Unit\",\"type\":\"choice\",\"choices\":[\"c\",\"b + c\"]}," +
            "{\"key\":\"rate\",\"label\":\"Rate\",\"type\":\"money\",\"snapshotFrom\":{\"entity\":\"goods\",\"matchField\":\"name\",\"alsoMatchField\":\"unit\",\"alsoSelfField\":\"unit\",\"valueField\":\"price\"}}]," +
            "\"rows\":[{\"good\":\"a\",\"unit\":\"b + c\"}]}]}";
        var spec = Parse(json,
            "bughunt-db0837: ambiguous-join composite keys parse");
        if (spec != null)
            Check(Convert.ToDouble(spec.Entity("sales").Rows[0]["rate"]) == 2,
                "bughunt-db0837: composite snapshot picks its own row");
    }

    private static void UniqueGuardLiteral()
    {
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"phones\",\"sheet\":\"Phones\",\"title\":\"Phones\",\"fields\":[" +
            "{\"key\":\"imei\",\"label\":\"IMEI\",\"type\":\"text\",\"unique\":true}," +
            "{\"key\":\"price\",\"label\":\"Price\",\"type\":\"money\",\"total\":true}]," +
            "\"rows\":[{\"imei\":\"35*123\",\"price\":10}]}]}",
            "bughunt-db0837: unique spec parses");
        if (spec == null) return;
        string args = string.Join("\n", DatabaseCompiler.Compile(spec)
            .Stages.Select(s => s.Args.ToString()));
        Check(args.Contains("SUMPRODUCT(--(") &&
              !args.Contains("COUNTIF($"),
            "bughunt-db0837: unique guard is literal SUMPRODUCT",
            args);
    }

    private static void SheetCollision()
    {
        // Entity sheet "Lists 2" + collision-retry suffix " 2" lands
        // the lists sheet on it; Compile must refuse, not emit two
        // create stages for one sheet.
        string choices = string.Join(",", Enumerable.Range(1, 30)
            .Select(i => "\"choice-value-" + i + "\""));
        var spec = Parse(
            "{\"title\":\"T\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"items\",\"sheet\":\"Lists 2\",\"title\":\"Items\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\"}," +
            "{\"key\":\"kind\",\"label\":\"Kind\",\"type\":\"choice\",\"choices\":[" +
            choices + "]}],\"rows\":[{\"name\":\"x\",\"kind\":\"choice-value-1\"}]}]}",
            "bughunt-db0837: Lists 2 spec parses");
        if (spec == null) return;
        Check(Throws(() => DatabaseCompiler.Compile(spec, " 2")),
            "bughunt-db0837: lists suffix collision refused in Compile");
        Check(!Throws(() => DatabaseCompiler.Compile(spec)),
            "bughunt-db0837: no suffix, no collision");
    }

    private static void PlannerParity()
    {
        var headers = new[] { "ولایت", "جنس", "مبلغ", "تعداد",
            "حالت", "تاریخ", "کد" };
        Check(Throws(() => ExcelAnalysisPlanner.Chart("فروش",
                "A4:G5000", headers, "ولایت", new[] { "مبلغ" },
                "column", "", "C1")),
            "bughunt-db0837: chart >10k refused at plan time");
        Check(!Throws(() => ExcelAnalysisPlanner.Chart("فروش",
                "A4:G1000", headers, "ولایت", new[] { "مبلغ" },
                "column", "", "C1")),
            "bughunt-db0837: chart within 10k plans");
        Check(Throws(() => ExcelAnalysisPlanner.Table("فروش",
                "A4:G204", headers, "R1C1", null)),
            "bughunt-db0837: table R1C1 name refused at plan time");
        Check(Throws(() => ExcelAnalysisPlanner.Table("فروش",
                "A4:G204", headers, "Print_Area", null)),
            "bughunt-db0837: table Print_Area refused at plan time");
        Check(Throws(() => ExcelAnalysisPlanner.Pivot("فروش",
                "A4:G204", headers, new[] { "ولایت" }, "مبلغ",
                "sum", "گزارش", "A1", "P[1]")),
            "bughunt-db0837: pivot bracket name refused at plan time");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationNumber(
                "فروش", "A5:A204", false, -10000000000000000m, 0m)),
            "bughunt-db0837: validation bound beyond 1e15 refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "A5:A204",
                new[] { "=Lists!$A$2:$A$9" })),
            "bughunt-db0837: validation range-like choice refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "A5:A204", new[] { "USD", "usd" })),
            "bughunt-db0837: validation case-duplicate choice refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "فروش", "A5:A204", new[] { "a|b" })),
            "bughunt-db0837: validation pipe choice refused");
    }

    private static void LiteralCriteriaAndAddress()
    {
        string formula = ExcelAnalysisPlanner.AggregationFormula(
            "sum", "فروش", "F", 5, 204, "G", "<>افغانی");
        Check(formula.Contains("\"=<>افغانی\""),
            "bughunt-db0837: <> currency stays literal in SUMIFS",
            formula);
        string avg = ExcelAnalysisPlanner.AggregationFormula(
            "average", "فروش", "F", 5, 204, "G", "<>افغانی");
        Check(avg.Contains("\"=<>افغانی\"") &&
              avg.Contains("=\"<>افغانی\""),
            "bughunt-db0837: <> currency literal in average guard too",
            avg);
        Eq("F5:F204", ExcelAnalysisPlanner.Aggregation(
                "sum", "فروش", " f ", 5, 204, null, null, null).Address,
            "bughunt-db0837: aggregation address trimmed");
        Eq("B5:F204", ExcelAnalysisPlanner.Lookup(
                "A5", "فروش", "F", "B", 5, 204, null).Address,
            "bughunt-db0837: lookup address columns ordered");
    }

    private static void LocalizedNumberMalformed()
    {
        foreach (string bad in new[] { "1,.5", "1,2.3", "1 2", "- 5",
                 "_5", ",500", "1,000.5.5" })
            Check(LocalizedNumber.Normalize(bad) == null,
                "bughunt-db0837: malformed number null: " + bad,
                LocalizedNumber.Normalize(bad) ?? "null");
        Eq("12500", LocalizedNumber.Normalize("12,500"),
            "bughunt-db0837: 12,500 still groups");
        Eq("1000.5", LocalizedNumber.Normalize("1.000,5"),
            "bughunt-db0837: 1.000,5 still decimal");
        Eq("1000.5", LocalizedNumber.Normalize("1,000.5"),
            "bughunt-db0837: 1,000.5 still decimal");
        Eq("12500", LocalizedNumber.Normalize("12 500"),
            "bughunt-db0837: space grouping still works");
        Eq("-12500", LocalizedNumber.Normalize("-12 500"),
            "bughunt-db0837: signed space grouping still works");
    }

    private static void WordAnchorAndHeader()
    {
        string doc = "Intro paragraph.\rDone\rClosing paragraph.\r";
        string before, after;
        WordReview.CaptureAnchors(doc, 17, 4, out before, out after);
        Check(WordReview.AnchorMatches(doc, 17, "Done", before, after),
            "bughunt-db0837: anchor matches untouched document");
        string shifted = "Intro paragraph.\rDone\rDone\rClosing.\r";
        Check(!WordReview.AnchorMatches(shifted, 17, "Done",
                before, after),
            "bughunt-db0837: anchor refuses shifted identical text");
        Check(!WordReview.AnchorMatches(doc, 17, "", null, null),
            "bughunt-db0837: empty after-text without anchor refuses");
        Check(WordReview.AnchorMatches(doc, 17, "Done", null, null),
            "bughunt-db0837: legacy non-empty after-text keeps guard");
        Eq("Report", WordReview.AppliedHeaderFooterText(
                "header.set", "  Report  "),
            "bughunt-db0837: primary header trimmed like even-page");
        Check(Throws(() => WordReview.AppliedHeaderFooterText(
                "header.set", "x\u202Ey")),
            "bughunt-db0837: primary header rejects bidi override");
        Check(Throws(() => WordReview.AppliedHeaderFooterText(
                "footer.first_page", new string('x', 2001))),
            "bughunt-db0837: first-page footer length capped");
    }

    private static void WordSourceGuards()
    {
        string adapter = Source(
            "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(adapter.Contains("CaptureWordAnchors") &&
              adapter.Contains("WordAnchorsMatch"),
            "bughunt-db0837: word revert captures+verifies anchor");
        Check(!adapter.Contains("BoolArg"),
            "bughunt-db0837: snapshot uses apply arg parsers");
        Check(adapter.Contains("partially reverted"),
            "bughunt-db0837: partial word revert disclosed");
        Check(adapter.Contains("WordHeaderLinkToPrevious"),
            "bughunt-db0837: header link state guarded");
        string engine = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("range.Hyperlinks.Count") &&
              engine.Contains("range.Bookmarks.Count") &&
              engine.Contains("range.ShapeRange.Count"),
            "bughunt-db0837: header blocker covers links/bookmarks/shapes");
    }

    private static JournalPptTableState Table(double height, double width,
        int flag)
    {
        return new JournalPptTableState
        {
            Rows = 1, Columns = 1,
            CellTexts = new List<string> { "متن" },
            RowHeights = new List<double> { height },
            ColumnWidths = new List<double> { width },
            HorzBanding = flag, VertBanding = flag, FirstRow = flag,
            LastRow = flag, FirstColumn = flag, LastColumn = flag
        };
    }

    private static void PptTableRestoreScope()
    {
        Check(!PowerPointFidelity.TableRestorePlan("table.banding")
                .RestoreWidths &&
              !PowerPointFidelity.TableRestorePlan("table.banding")
                .RestoreHeights &&
              PowerPointFidelity.TableRestorePlan("table.banding")
                .RestoreBanding,
            "bughunt-db0837: banding revert restores no sizes");
        Check(!PowerPointFidelity.TableRestorePlan("table.add_row")
                .RestoreHeights,
            "bughunt-db0837: add-row revert restores no heights");
        Check(PowerPointFidelity.TableRestorePlan("table.row_height")
                .RestoreHeights &&
              !PowerPointFidelity.TableRestorePlan("table.row_height")
                .RestoreWidths,
            "bughunt-db0837: row-height revert restores heights only");
        // Exact verify: auto-grown height is NOT a restored height.
        Check(!PowerPointFidelity.VerifyRestoredTable(
                Table(40, 100, 0), Table(10, 100, 0),
                "table.row_height", 1, 0),
            "bughunt-db0837: verify refuses unrestored row height");
        Check(PowerPointFidelity.VerifyRestoredTable(
                Table(10, 100, 0), Table(10, 100, 0),
                "table.row_height", 1, 0),
            "bughunt-db0837: verify accepts restored row height");
        Check(!PowerPointFidelity.VerifyRestoredTable(
                Table(10, 100, 1), Table(10, 100, -1),
                "table.banding"),
            "bughunt-db0837: verify refuses unknown banding before");
        // Unowned sizes are the user's: banding verify ignores them.
        Check(PowerPointFidelity.VerifyRestoredTable(
                Table(99, 55, 1), Table(10, 100, 1),
                "table.banding"),
            "bughunt-db0837: banding verify ignores user sizes");
        string adapter = Source(
            "src/OMNIX.Core/Context/PowerPointHostAdapter.cs");
        Check(adapter.Contains("VerifyRestoredTable") &&
              adapter.Contains("TableRestorePlan"),
            "bughunt-db0837: table revert scoped + exact verify");
    }

    private static void PptNoFillAndRename()
    {
        var noFill = new JournalPptShapeState
        { Name = "Box", FillColorOle = null, FillType = 5 };
        Check(PowerPointFidelity.ShapeFieldEquals(noFill,
                PowerPointFidelity.CloneShape(noFill), "FillColorOle"),
            "bughunt-db0837: no-fill colour verifies null==null");
        var slide = new JournalPptSlideState
        { BackgroundColorOle = null, FollowMasterBackground = 0 };
        Check(PowerPointFidelity.GuardMatchesSlide(slide, slide,
                new[] { "BackgroundColorOle" }),
            "bughunt-db0837: no-fill slide background verifies");
        var before = new JournalPptShapeState { Name = "Old" };
        var after = PowerPointFidelity.ExpectedShapeAfter(before,
            "shape.rename", JObject.Parse("{\"name\":\"  Foo  \"}"));
        Eq("Foo", after.Name,
            "bughunt-db0837: rename expectation trimmed like apply");
    }

    private static void PptRequiredAndGeometry()
    {
        string engine = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("RequiredText(a, \"altText\")") &&
              engine.Contains("RequiredText(a, \"title\")"),
            "bughunt-db0837: absent alt/title refused, not clear");
        Check(Throws(() => PowerPointFidelity.ValidateShapePositionArgs(
                JObject.Parse("{\"width\":0}"))),
            "bughunt-db0837: shape.position width 0 refused at preview");
        Check(Throws(() => PowerPointFidelity.ValidateShapePositionArgs(
                JObject.Parse("{}"))),
            "bughunt-db0837: shape.position empty refused at preview");
        Check(Throws(() => PowerPointFidelity.ValidateShapePositionArgs(
                JObject.Parse("{\"width\":\"NaN\"}"))),
            "bughunt-db0837: shape.position NaN refused at preview");
        Check(!Throws(() => PowerPointFidelity.ValidateShapePositionArgs(
                JObject.Parse("{\"left\":10,\"width\":200}"))),
            "bughunt-db0837: shape.position valid plans");
        Check(Throws(() => PowerPointFidelity.ValidateTextMarginsArgs(
                JObject.Parse("{\"left\":-1}"))),
            "bughunt-db0837: text.margins negative refused at preview");
        Check(Throws(() => PowerPointFidelity.ValidateTextMarginsArgs(
                JObject.Parse("{}"))),
            "bughunt-db0837: text.margins empty refused at preview");
        Check(engine.Contains("shape.position read-back") &&
              engine.Contains("slide.delete needs an explicit slide"),
            "bughunt-db0837: position read-back + explicit slide delete");
    }

    private static string Source(params string[] parts)
    {
        string root = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && root != null; i++)
        {
            string path = root;
            foreach (string p in parts) path = Path.Combine(path, p);
            if (File.Exists(path)) return File.ReadAllText(path);
            root = Path.GetDirectoryName(root);
        }
        return "";
    }

    // String literals in a formula, unescaped ("" -> ").

    private static List<string> Literals(string formula)
    {
        var list = new List<string>();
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
            list.Add(sb.ToString());
        }
        return list;
    }

    private static bool Chunked(string formula, string literal)
    {
        if (formula == null || !formula.Contains("SUMPRODUCT"))
            return false;
        var parts = Literals(formula);
        foreach (string part in parts)
            if (part.Length > 255) return false;
        return string.Join("", parts.ToArray()).Contains(literal);
    }

    private static string Try(Func<string> make)
    {
        try { return make(); }
        catch (Exception ex) { return "THREW:" + ex.Message; }
    }

    private static void LaneChunkedCriteria()
    {
        string long300 = new string('a', 300);
        string stars = new string('*', 200);
        string quoted = new string('b', 150) + "\"x\"" +
                        new string('c', 150);

        Check(Chunked(Try(() => FormulaCatalog.CountIf(
                  "S", "A", 5, 104, long300)), long300),
            "db0837: countif >255 literal chunked twin");
        Check(Chunked(Try(() => FormulaCatalog.SumIf(
                  "S", "A", "B", 5, 104, long300)), long300),
            "db0837: sumif >255 literal chunked twin");
        Check(Chunked(Try(() => FormulaCatalog.CountIf(
                  "S", "A", 5, 104, stars)), stars),
            "db0837: countif escaped-past-255 literal twin");
        Check(Chunked(Try(() => FormulaCatalog.CountIf(
                  "S", "A", 5, 104, quoted)), quoted),
            "db0837: countif long quoted literal chunked");
        var pairLong = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("A", long300),
            new KeyValuePair<string, string>("B", "x")
        };
        Check(Chunked(Try(() => FormulaCatalog.SumIfs(
                  "S", "C", 5, 104, pairLong)), long300),
            "db0837: sumifs >255 literal chunked twin");
        Check(Chunked(Try(() => FormulaCatalog.CountIfs(
                  "S", 5, 104, pairLong)), long300),
            "db0837: countifs >255 literal chunked twin");
        Check(Chunked(Try(() => FormulaCatalog.AverageIfs(
                  "S", "C", 5, 104, pairLong)), long300),
            "db0837: averageifs >255 literal+guard chunked");
        Check(Chunked(Try(() => FormulaCatalog.SumIfsLocal(
                  "C", 5, 104, pairLong)), long300),
            "db0837: sumifslocal >255 literal chunked twin");
        var pairExclude = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>(
                "A", FormulaCatalog.Exclude(long300))
        };
        string excludeFormula = Try(() => FormulaCatalog.CountIfs(
            "S", 5, 104, pairExclude));
        Check(Chunked(excludeFormula, long300) &&
              excludeFormula.Contains("<>"),
            "db0837: countifs exclude >255 literal twin",
            excludeFormula);
        // Short literal still uses the plain *IF form.
        string shortFormula = Try(() => FormulaCatalog.CountIf(
            "S", "A", 5, 104, "حاضر"));
        Check(shortFormula.Contains("COUNTIF("),
            "db0837: short literal keeps COUNTIF", shortFormula);

        // Word selection pin: preview pins, apply checks, for both
        // selection-target lane capabilities.
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        int pinAt = engine.IndexOf(
            "id == \"selection.direction\"",
            StringComparison.Ordinal);
        string pin = pinAt < 0 ? "" : engine.Substring(pinAt,
            Math.Min(2600, engine.Length - pinAt));
        Check(pin.Contains("hyperlink.bookmark") &&
              pin.Contains("_expectedTargetHash") &&
              pin.Contains("StoryType") &&
              pin.Contains("sel.End"),
            "db0837: word selection pin at preview");
        string lane = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityWordLane.cs");
        int dirAt = lane.IndexOf("case \"selection.direction\":\n                    ApplyDirection",
            StringComparison.Ordinal);
        if (dirAt < 0)
            dirAt = lane.IndexOf("ApplyDirection(sel",
                StringComparison.Ordinal);
        string dir = dirAt < 0 ? "" : lane.Substring(
            Math.Max(0, dirAt - 400),
            Math.Min(800, lane.Length - Math.Max(0, dirAt - 400)));
        Check(dir.Contains("CheckSelectionPin"),
            "db0837: selection.direction checks pin", dir);
        int linkAt = lane.IndexOf("doc.Hyperlinks.Add(sel.Range",
            StringComparison.Ordinal);
        string link = linkAt < 0 ? "" : lane.Substring(
            Math.Max(0, linkAt - 900),
            Math.Min(1000, lane.Length - Math.Max(0, linkAt - 900)));
        Check(link.Contains("CheckSelectionPin"),
            "db0837: hyperlink.bookmark checks pin");

        // PPT cell formatting hash completeness (empty cells too:
        // the loop already visits every row/column cell).
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int cellAt = ppt.IndexOf("\"cellfill|\"",
            StringComparison.Ordinal);
        string cell = cellAt < 0 ? "" : ppt.Substring(cellAt,
            Math.Min(14000, ppt.Length - cellAt));
        Check(cell.Contains("cellFill.Transparency"),
            "db0837: ppt cell fill transparency hashed");
        Check(cell.Contains("NameComplexScript") &&
              cell.Contains("Underline"),
            "db0837: ppt cell complex font/underline hashed");
        // Fresh slices (parallel hunt, verified in code):
        // ^<digit> is literal math text, not a Word code.
        var plan = WordReview.SimulateFindReplace(
            "2^3 + 2^3", "2^3", "8", true, false);
        Check(plan.MatchCount == 2 && plan.MatchCountReliable &&
              plan.Reversible && plan.AfterText == "8 + 8",
            "db0837: caret-digit find reliable+reversible",
            plan.NotReversibleReason);
        var plan2 = WordReview.SimulateFindReplace(
            "x x", "x", "x^2", true, false);
        Check(plan2.Reversible && plan2.AfterText == "x^2 x^2",
            "db0837: caret-digit replace reversible",
            plan2.NotReversibleReason);
        // PPT bidi-spoof set: ALM + soft hyphen (WordLane parity).
        Check(Try(() => PowerPointFidelity.ValidatePlainText(
                  "Budget\u061C2026", "text")).StartsWith("THREW"),
            "db0837: ppt ALM refused");
        Check(Try(() => PowerPointFidelity.ValidateBoundedName(
                  "Q1\u00ADReport", "name", 255)).StartsWith("THREW"),
            "db0837: ppt soft hyphen refused");
        Check(PowerPointFidelity.ValidatePlainText(
                  "Budget 2026", "text") == "Budget 2026",
            "db0837: ppt plain text still passes");
        // Layout choice: text layout beats chart layout.
        var layouts = new List<PowerPointFidelity.LayoutCandidate>
        {
            new PowerPointFidelity.LayoutCandidate
            { Index = 1, Name = "A", HasTitle = true,
              HasBody = true, HasNonTextPlaceholder = false,
              PlaceholderCount = 2 },
            new PowerPointFidelity.LayoutCandidate
            { Index = 2, Name = "B", HasTitle = true,
              HasBody = false, HasNonTextPlaceholder = true,
              PlaceholderCount = 2 }
        };
        Check(PowerPointFidelity.ChooseLayout(layouts, true, false) == 1,
            "db0837: title-only prefers text layout over chart");
        Check(PowerPointFidelity.ChooseLayout(layouts, false, false) == 1,
            "db0837: blank prefers text layout over chart");
        // style.modify unknown keys refuse, not silently drop.
        Check(Try(() => WordLane.PreviewText("style.modify",
                  JObject.Parse(
                      "{\"name\":\"X\",\"bold\":true,\"fontSzie\":14}")))
              .StartsWith("THREW"),
            "db0837: style.modify typo key refused");
        Check(!Try(() => WordLane.PreviewText("style.modify",
                  JObject.Parse(
                      "{\"name\":\"X\",\"bold\":true,\"fontSize\":14}")))
              .StartsWith("THREW"),
            "db0837: style.modify valid keys pass");
        // OneLine keeps manual line/page breaks visible.
        Check(WordReview.OneLine("first\vsecond\fthird", 100) ==
              "first¶second¶third",
            "db0837: oneline breaks not glued",
            WordReview.OneLine("first\vsecond\fthird", 100));

        Check(cell.Contains("MarginLeft") &&
              cell.Contains("MarginRight") &&
              cell.Contains("MarginTop") &&
              cell.Contains("MarginBottom") &&
              cell.Contains("VerticalAnchor"),
            "db0837: ppt cell margins/anchor hashed");
    }

}
