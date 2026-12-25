using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Bug hunt 2026-12-23 20:07 (database/Word/PPT lane): 19:37 backlog
// (any-field count, average decimals, create_data_table bidi/;;;,
// engine PPT preview overload, PPT rollback gaps) plus new finds
// (Word template Jalali leap/time seconds, Word rollback gaps,
// NumberToWords unit spoof). COM files are source-pinned; pure logic
// is exercised directly. Real Office remains unproven on Linux.
internal static class BughuntDb2007Tests
{
    private static Action<bool, string> _check;

    private static void Check(bool ok, string name)
    {
        _check(ok, name);
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        AnyFieldCount();
        AverageDecimals();
        CreateDataTableSafety();
        NumberToWordsUnit();
        SourcePins();
    }

    private static DatabaseSpec Parse(string json)
    {
        List<string> errors;
        var spec = DatabaseSpecParser.Parse(json, out errors);
        Check(spec != null,
            "db2007 spec parses (" + string.Join("; ", errors) + ")");
        return spec;
    }

    private static string SummaryJson(DatabaseSpec spec)
    {
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.FirstOrDefault(s => s.Id == "db-summary");
        return summary == null ? "" : summary.Args.ToString();
    }

    private static void AnyFieldCount()
    {
        // No required field, two typed columns: a row with only the
        // second column filled is still a record.
        var spec = Parse(
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"note\",\"label\":\"Note\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"Amount (AFN)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"amount\":100}]}]}");
        if (spec == null) return;
        string json = SummaryJson(spec);
        Check(json.Contains("SUMPRODUCT(--(((ISBLANK('Sales'!$B$5:$B$") &&
              json.Contains("ISBLANK('Sales'!$C$5:$C$"),
            "db2007 count: no-required spec counts any filled typed field");
        Check(!json.Contains("COUNTA('Sales'!$B$5"),
            "db2007 count: no anchor on first optional text column");
        string explanation = FormulaExplainer.ForMetric(
            spec, spec.Summary.Metrics[0]);
        Check(explanation != null && explanation.Contains("B5:") && explanation.Contains("C5:"),
            "db2007 count: explainer cites the typed span");

        // Exclusions still apply on top of the any-field count.
        var withStatus = Parse(
            "{\"title\":\"t\",\"language\":\"fa\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"فروش\",\"title\":\"فروش\",\"fields\":[" +
            "{\"key\":\"note\",\"label\":\"یادداشت\",\"type\":\"text\"}," +
            "{\"key\":\"amount\",\"label\":\"مبلغ (افغانی)\",\"type\":\"money\"}," +
            "{\"key\":\"status\",\"label\":\"حالت\",\"type\":\"choice\"," +
            "\"choices\":[\"فعال\",\"لغو\"]}]," +
            "\"rows\":[{\"amount\":100,\"status\":\"فعال\"}]}]}");
        if (withStatus != null)
        {
            string json2 = SummaryJson(withStatus);
            Check(json2.Contains("SUMPRODUCT(--(((ISBLANK(") &&
                  json2.Contains("<>\\\"لغو\\\""),
                "db2007 count: any-field count still excludes لغو rows");
        }

        // Direct catalog shape, incl. empty-columns refusal.
        string formula = FormulaCatalog.CountAnyField("S",
            new List<string> { "B", "C" }, 5, 204, null);
        Check(formula ==
              "=SUMPRODUCT(--(((ISBLANK('S'!$B$5:$B$204)=FALSE)+" +
              "(ISBLANK('S'!$C$5:$C$204)=FALSE))>0))",
            "db2007 count: CountAnyField golden shape");
        bool threw = false;
        try
        {
            FormulaCatalog.CountAnyField("S", new List<string>(),
                5, 204, null);
        }
        catch (ArgumentException) { threw = true; }
        Check(threw, "db2007 count: CountAnyField refuses no columns");
    }

    private static void AverageDecimals()
    {
        Check(DesignSystem.AverageFormat(DesignSystem.MoneyFormatFa) ==
              "#,##0.00\" افغانی\";[Red](#,##0.00\" افغانی\")",
            "db2007 average: AFN average shows two decimals");
        Check(DesignSystem.AverageFormat(DesignSystem.IntegerFormat) ==
              "#,##0.00;[Red](#,##0.00)",
            "db2007 average: integer average shows two decimals");
        Check(DesignSystem.AverageFormat(DesignSystem.PercentFormat) ==
              "0.00%;[Red](0.00%)",
            "db2007 average: percent average shows two decimals");
        Check(DesignSystem.AverageFormat(DesignSystem.MoneyFormatUsdEn) ==
              DesignSystem.MoneyFormatUsdEn,
            "db2007 average: USD format already decimal, unchanged");
        Check(DesignSystem.AverageFormat(null) ==
              DesignSystem.DecimalFormat,
            "db2007 average: null format falls back to decimal");

        // End to end: average metric carries .00, sum keeps whole AFN.
        var spec = Parse(
            "{\"title\":\"t\",\"language\":\"en\",\"entities\":[{" +
            "\"key\":\"sales\",\"sheet\":\"Sales\",\"title\":\"Sales\",\"fields\":[" +
            "{\"key\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"required\":true}," +
            "{\"key\":\"amount\",\"label\":\"Amount (AFN)\",\"type\":\"money\"}]," +
            "\"rows\":[{\"name\":\"A\",\"amount\":100}]}]," +
            "\"summary\":{\"metrics\":[" +
            "{\"label\":\"Avg\",\"entity\":\"sales\",\"field\":\"amount\",\"aggregate\":\"average\"}," +
            "{\"label\":\"Total\",\"entity\":\"sales\",\"field\":\"amount\",\"aggregate\":\"sum\"}]}}");
        if (spec == null) return;
        var plan = DatabaseCompiler.Compile(spec);
        var summary = plan.Stages.First(s => s.Id == "db-summary");
        var rows = (JArray)summary.Args["rows"];
        string avgFormat = (string)((JObject)rows[0][1])["numberFormat"];
        string sumFormat = (string)((JObject)rows[1][1])["numberFormat"];
        Check(avgFormat != null && avgFormat.Contains("#,##0.00"),
            "db2007 average: compiled average metric wears decimals");
        Check(sumFormat == DesignSystem.MoneyFormatEn,
            "db2007 average: compiled sum keeps whole-AFN format");
    }

    private static bool PlanRefused(string json)
    {
        try { ExcelTablePlanValidator.ValidatePlan(json); return false; }
        catch (ArgumentException) { return true; }
    }

    private static string Plan(string cellJson, string extra = "")
    {
        return "{\"sheet\":\"S\",\"headers\":[\"A\"],\"rows\":[[" +
               cellJson + "]]" + extra + "}";
    }

    private static void CreateDataTableSafety()
    {
        Check(PlanRefused(Plan(
                "{\"formula\":\"=1+1\",\"numberFormat\":\";;;\"}")),
            "db2007 table: ;;; hiding format refused");
        Check(PlanRefused(Plan(
                "{\"formula\":\"=1+1\",\"numberFormat\":\"#,##0;;;\"}")),
            "db2007 table: empty zero/text sections refused");
        Check(PlanRefused(Plan(
                "{\"formula\":\"=1+1\",\"numberFormat\":\"\\\"100\\\"\"}")),
            "db2007 table: constant-label format refused");
        Check(PlanRefused(Plan(
                "{\"formula\":\"=1+1\",\"numberFormat\":\"#,##0;\\\"zero\\\"\"}")),
            "db2007 table: label-only negative section refused");
        Check(!PlanRefused(Plan(
                "{\"formula\":\"=1+1\",\"numberFormat\":\"#,##0\\\" AFN\\\";[Red](#,##0\\\" AFN\\\")\"}")),
            "db2007 table: real AFN format still accepted");
        Check(!PlanRefused(Plan(
                "{\"date\":\"2026-01-01\",\"numberFormat\":\"yyyy-mm-dd\"}")),
            "db2007 table: date format still accepted");
        // Bidi override in header / cell / title / sheet / design.
        Check(PlanRefused(
                "{\"sheet\":\"S\",\"headers\":[\"A\\u202eB\"],\"rows\":[]}"),
            "db2007 table: bidi override header refused");
        Check(PlanRefused(Plan("\"x\\u2066y\"")),
            "db2007 table: bidi isolate cell refused");
        Check(PlanRefused(
                "{\"sheet\":\"S\\u202e\",\"headers\":[\"A\"],\"rows\":[]}"),
            "db2007 table: bidi override sheet name refused");
        Check(PlanRefused(Plan("1",
                ",\"design\":{\"columns\":[{\"numberFormat\":\";;;\"}]}")),
            "db2007 table: ;;; via design.columns refused");
        Check(PlanRefused(Plan("1",
                ",\"design\":{\"print\":{\"footer\":\"x\\u202ey\"}}")),
            "db2007 table: bidi override design footer refused");
        Check(!PlanRefused(Plan("\"خط اول\\nخط دوم\"")),
            "db2007 table: multiline Persian cell still accepted");
    }

    private static void NumberToWordsUnit()
    {
        bool threw = false;
        try { NumberToWords.Money(100m, true, "افغانی\u202E", null); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "db2007 words: bidi override in major unit refused");
        threw = false;
        try { NumberToWords.Money(1.5m, false, "dollars", "cents\nx"); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "db2007 words: newline in minor unit refused");
        Check(NumberToWords.Money(100m, true, "افغانی", null)
                  .Contains("افغانی"),
            "db2007 words: plain AFN unit still spells");
    }

    private static void SourcePins()
    {
        string root = null;
        for (var dir = new DirectoryInfo(
                AppDomain.CurrentDomain.BaseDirectory);
             dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            { root = dir.FullName; break; }
        Check(root != null, "db2007 repo root found for source pins");
        if (root == null) return;
        Func<string, string> read = rel => File.ReadAllText(Path.Combine(
            root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string engine = read(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string ppt = read(
            "src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs");
        string word = read(
            "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs");

        Check(engine.Contains(
                "OfficeCapabilityPowerPoint.DescribePreview(p,id,"),
            "db2007 ppt: engine calls live-target preview overload");
        // Rollback snapshots for the caps that lacked them.
        foreach (string needle in new[]
        {
            "var oldLayout = targetSlide.CustomLayout;",
            "var oldDisplay = targetSlide.DisplayMasterShapes;",
            "var oldVisible = number.Visible;",
            "string oldName = sections.Name(section);",
            "try { group.Ungroup(); } catch { }",
            "var regrouped = range.Group();",
            ".Split(spanRows, spanColumns);",
            "row + rows - 1, column + columns - 1",
            "heightsBefore[i] = targetShape.Table.Rows[i].Height;",
            "widthsBefore[i] = targetShape.Table.Columns[i].Width;",
            "bool oldHasTitle = Convert.ToBoolean(",
            "int oldType = Convert.ToInt32(",
            "var oldAlignment =",
        })
            Check(ppt.Contains(needle),
                "db2007 ppt rollback pin: " + needle);
        // Word new finds.
        Check(word.Contains("JalaliCalendar.IsValid("),
            "db2007 word: template Jalali date validated exactly");
        Check(word.Contains("parts.Length != 2 && parts.Length != 3"),
            "db2007 word: template time seconds validated");
        Check(word.Contains("string oldText = control.Range.Text"),
            "db2007 word: content-control rollback snapshot");
        Check(word.Contains("float oldSpaceAfter"),
            "db2007 word: style-modify rollback snapshot");
        Check(word.Contains("var oldOrders = new List<Word.WdReadingOrder>();"),
            "db2007 word: direction rollback snapshot");
    }
}
