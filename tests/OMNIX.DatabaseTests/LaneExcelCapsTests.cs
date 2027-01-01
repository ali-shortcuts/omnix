using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Security;
using OMNIX.Core.Tools;

// Excel capability expansion lane: pure catalog/validation/transform tests
// for ExcelCapabilityPlan plus source contracts pinning the COM wiring
// (registry, preview chain, journal destination snapshot, risk list).
// Real Excel behaviour remains unproven without Windows/Office.
internal static class LaneExcelCapsTests
{
    private static Action<bool, string> _check;

    private static void Check(bool condition, string name)
    {
        _check(condition, name);
    }

    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core", "Tools", "Tools.cs")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static bool Valid(string id, string argsJson)
    {
        try
        {
            ExcelCapabilityPlan.Validate(id, JObject.Parse(argsJson));
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static string Preview(string id, string argsJson)
    {
        return ExcelCapabilityPlan.Validate(id, JObject.Parse(argsJson)).Preview;
    }

    // One valid argument set per catalog capability.
    private static readonly Dictionary<string, string> Examples =
        new Dictionary<string, string>
    {
        { "range.transpose", "{\"sheet\":\"Data\",\"address\":\"A1:B3\",\"destinationAddress\":\"D1:F2\"}" },
        { "range.text_to_columns", "{\"sheet\":\"Data\",\"address\":\"A2:A9\",\"delimiter\":\"comma\"}" },
        { "range.fill_up", "{\"address\":\"A1:B5\"}" },
        { "range.fill_left", "{\"address\":\"A1:C5\"}" },
        { "range.fill_series", "{\"address\":\"A1:A10\",\"type\":\"linear\",\"step\":5}" },
        { "range.trim_text", "{\"address\":\"A1:B5\"}" },
        { "range.change_case", "{\"address\":\"A1:B5\",\"case\":\"title\"}" },
        { "range.normalize_digits", "{\"address\":\"A1:B5\",\"target\":\"latin\"}" },
        { "range.fill_blanks", "{\"address\":\"A1:B5\",\"mode\":\"above\"}" },
        { "range.delete_blank_rows", "{\"address\":\"A1:B9\"}" },
        { "range.subtotal", "{\"address\":\"A1:C9\",\"groupByColumn\":1,\"totalColumns\":[3],\"function\":\"sum\"}" },
        { "range.advanced_filter", "{\"address\":\"A1:C9\",\"criteriaAddress\":\"E1:E2\"}" },
        { "range.locked", "{\"address\":\"A1:B5\",\"locked\":false}" },
        { "sort.multi", "{\"address\":\"A1:C9\",\"keys\":[{\"column\":1},{\"column\":3,\"descending\":true}]}" },
        { "filter.top_items", "{\"address\":\"A1:C9\",\"field\":3,\"count\":5}" },
        { "filter.custom", "{\"address\":\"A1:C9\",\"field\":3,\"operator\":\"greaterThan\",\"value\":100,\"join\":\"and\",\"operator2\":\"lessThan\",\"value2\":500}" },
        { "filter.by_color", "{\"address\":\"A1:C9\",\"field\":3,\"color\":\"#FFC7CE\"}" },
        { "filter.remove", "{\"sheet\":\"Data\"}" },
        { "validation.text_length", "{\"address\":\"A2:A9\",\"min\":1,\"max\":50}" },
        { "validation.time", "{\"address\":\"A2:A9\",\"min\":\"08:00\",\"max\":\"17:30\"}" },
        { "validation.custom_formula", "{\"address\":\"A2:A9\",\"formula\":\"=A2>0\"}" },
        { "validation.alert", "{\"address\":\"A2:A9\",\"style\":\"warning\",\"errorTitle\":\"Bad\",\"errorMessage\":\"Fix it\"}" },
        { "conditional.between", "{\"address\":\"C2:C9\",\"min\":10,\"max\":100}" },
        { "conditional.color_scale", "{\"address\":\"C2:C9\",\"minColor\":\"#F8696B\",\"midColor\":\"#FFEB84\",\"maxColor\":\"#63BE7B\"}" },
        { "conditional.data_bar", "{\"address\":\"C2:C9\",\"color\":\"#638EC6\"}" },
        { "conditional.icon_set", "{\"address\":\"C2:C9\",\"set\":\"arrows\"}" },
        { "conditional.top10", "{\"address\":\"C2:C9\",\"rank\":3}" },
        { "conditional.duplicates", "{\"address\":\"A2:A9\"}" },
        { "table.display", "{\"name\":\"Sales\",\"bandedRows\":true,\"firstColumn\":true}" },
        { "table.rename", "{\"name\":\"Sales\",\"newName\":\"Sales2026\"}" },
        { "table.add_column", "{\"name\":\"Sales\",\"columnName\":\"Note\"}" },
        { "table.delete_column", "{\"name\":\"Sales\",\"column\":\"Note\"}" },
        { "table.total_function", "{\"name\":\"Sales\",\"column\":\"Amount\",\"function\":\"sum\"}" },
        { "table.calculated_column", "{\"name\":\"Sales\",\"column\":\"Tax\",\"formula\":\"=[@Amount]*0.1\"}" },
        { "name.define_sheet", "{\"name\":\"LocalRates\",\"sheet\":\"Data\",\"address\":\"A1:B5\"}" },
        { "name.visible", "{\"name\":\"Rates\",\"visible\":false}" },
        { "protection.allow_edit", "{\"sheet\":\"Data\",\"address\":\"B2:B9\",\"title\":\"Inputs\"}" },
        { "protection.allow_edit_delete", "{\"sheet\":\"Data\",\"title\":\"Inputs\"}" },
        { "workbook.properties", "{\"title\":\"Budget\",\"author\":\"Ali\"}" },
        { "calc.mode", "{\"mode\":\"automatic\"}" },
        { "worksheet.right_to_left", "{\"sheet\":\"Data\",\"enabled\":true}" },
        { "view.split_panes", "{\"sheet\":\"Data\",\"address\":\"B2\"}" },
        { "view.sheet_view", "{\"sheet\":\"Data\",\"view\":\"pageLayout\"}" },
        { "view.formulas", "{\"sheet\":\"Data\",\"visible\":true}" },
        { "outline.show_levels", "{\"sheet\":\"Data\",\"rowLevel\":2}" },
        { "outline.summary_position", "{\"sheet\":\"Data\",\"summaryBelow\":true,\"summaryRight\":false}" },
        { "page.setup", "{\"sheet\":\"Data\",\"orientation\":\"landscape\",\"fitWide\":1,\"fitTall\":0,\"repeatRows\":\"$4:$4\",\"gridlines\":false}" },
        { "page.scale", "{\"sheet\":\"Data\",\"percent\":85}" },
        { "page.header_footer_sides", "{\"sheet\":\"Data\",\"leftHeader\":\"OMNIX\",\"rightFooter\":\"OMNIX\"}" },
        { "page.order", "{\"sheet\":\"Data\",\"order\":\"overThenDown\"}" },
        { "print_titles.clear", "{\"sheet\":\"Data\"}" },
        { "chart.position", "{\"name\":\"Chart1\",\"left\":100,\"top\":50,\"width\":420,\"height\":260}" },
        { "chart.rename", "{\"name\":\"Chart1\",\"newName\":\"SalesChart\"}" },
        { "chart.style", "{\"name\":\"Chart1\",\"style\":10}" },
        { "chart.trendline", "{\"name\":\"Chart1\",\"series\":1,\"type\":\"linear\",\"displayEquation\":true}" },
        { "chart.series_format", "{\"name\":\"Chart1\",\"series\":1,\"fillColor\":\"#4472C4\",\"lineWidth\":2}" },
        { "chart.axis_scale", "{\"name\":\"Chart1\",\"axis\":\"value\",\"min\":0,\"max\":1000,\"majorUnit\":100}" },
        { "chart.data_table", "{\"name\":\"Chart1\",\"visible\":true}" },
        { "chart.gap_overlap", "{\"name\":\"Chart1\",\"gapWidth\":80,\"overlap\":-10}" },
        { "shape.position", "{\"shape\":\"Box1\",\"left\":10,\"top\":10,\"width\":200,\"height\":60}" },
        { "shape.rename", "{\"shape\":\"Box1\",\"newName\":\"TitleBox\"}" },
        { "shape.visible", "{\"shape\":\"Box1\",\"visible\":false}" },
        { "shape.zorder", "{\"shape\":\"Box1\",\"position\":\"front\"}" },
        { "shape.rotate", "{\"shape\":\"Box1\",\"degrees\":45}" },
        { "shape.duplicate", "{\"shape\":\"Box1\",\"newName\":\"Box2\"}" },
        { "hyperlink.delete", "{\"address\":\"A1:B5\"}" },
        { "note.visible", "{\"address\":\"A1\",\"visible\":true}" },
        { "pivot.style", "{\"name\":\"Pivot1\",\"style\":\"PivotStyleMedium9\"}" },
        { "pivot.grand_totals", "{\"name\":\"Pivot1\",\"rows\":true,\"columns\":false}" },
        { "pivot.layout", "{\"name\":\"Pivot1\",\"layout\":\"tabular\"}" },
    };

    public static void Run(Action<bool, string> check)
    {
        _check = check;
        CatalogTests();
        ValidationTests();
        TransformTests();
        RiskTests();
        WiringTests();
    }

    private static void CatalogTests()
    {
        var catalog = ExcelCapabilityPlan.Catalog;
        Check(catalog.Length == 70,
            "excelcaps catalog: 70 new capabilities (Excel 92 -> 162)");
        Check(catalog.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() ==
              catalog.Length,
            "excelcaps catalog: ids unique");
        Check(catalog.All(e => e.Id == e.Id.ToLowerInvariant() && e.Id.Contains(".")),
            "excelcaps catalog: ids lowercase dotted");
        Check(catalog.All(e => !string.IsNullOrWhiteSpace(e.DescriptionEn) &&
                               !string.IsNullOrWhiteSpace(e.DescriptionFa) &&
                               !string.IsNullOrWhiteSpace(e.Arguments) &&
                               !string.IsNullOrWhiteSpace(e.Category)),
            "excelcaps catalog: en/fa/args/category present for every entry");
        Check(catalog.All(e => e.DescriptionFa.Any(c => c >= '؀' && c <= 'ۿ')),
            "excelcaps catalog: every fa description is Persian script");
        Check(catalog.All(e => Examples.ContainsKey(e.Id)),
            "excelcaps catalog: valid example exists for every entry");
        Check(Examples.Keys.All(id => ExcelCapabilityPlan.Find(id) != null),
            "excelcaps catalog: no example for unknown capability");
        foreach (var entry in catalog)
            Check(Valid(entry.Id, Examples[entry.Id]),
                "excelcaps valid example: " + entry.Id);
        foreach (var entry in catalog)
        {
            string preview = Preview(entry.Id, Examples[entry.Id]);
            Check(preview.Contains(" / ") &&
                  preview.Any(c => c >= '؀' && c <= 'ۿ'),
                "excelcaps bilingual preview: " + entry.Id);
        }
        Check(ExcelCapabilityPlan.Find("RANGE.TRANSPOSE") != null,
            "excelcaps catalog: find is case-insensitive");
        Check(ExcelCapabilityPlan.Find("range.nonexistent") == null &&
              ExcelCapabilityPlan.Find("") == null,
            "excelcaps catalog: unknown id not found");
    }

    private static void ValidationTests()
    {
        // Address discipline: qualified / whole-column / named / oversized
        // addresses must never reach COM.
        Check(!Valid("range.trim_text", "{\"address\":\"Other!A1:B2\"}"),
            "excelcaps validate: sheet-qualified address rejected");
        Check(!Valid("range.trim_text", "{\"address\":\"A:A\"}"),
            "excelcaps validate: whole-column address rejected");
        Check(!Valid("range.trim_text", "{\"address\":\"MyRange\"}"),
            "excelcaps validate: defined-name address rejected");
        Check(!Valid("range.trim_text", "{\"address\":\"A1:Z1000\"}"),
            "excelcaps validate: over 10000 cells rejected");
        Check(!Valid("range.trim_text", "{\"address\":\"A1,B2\"}"),
            "excelcaps validate: multi-area address rejected");
        Check(Valid("range.trim_text", "{\"address\":\"$B$2:$D$9\"}"),
            "excelcaps validate: absolute address accepted");
        var parsed = ExcelCapabilityPlan.ParseAddress("D9:B2");
        Check(parsed.Text == "B2:D9" && parsed.Rows == 8 && parsed.Columns == 3,
            "excelcaps validate: reversed address normalized");

        Check(!Valid("range.transpose",
                "{\"address\":\"A1:B3\",\"destinationAddress\":\"D1:E3\"}"),
            "excelcaps validate: transpose destination must be exact swapped size");
        Check(!Valid("range.text_to_columns",
                "{\"address\":\"A1:B9\",\"delimiter\":\"comma\"}"),
            "excelcaps validate: text_to_columns single column only");
        Check(!Valid("range.text_to_columns",
                "{\"address\":\"A1:A9\",\"delimiter\":\"colon\"}"),
            "excelcaps validate: delimiter whitelist");
        Check(!Valid("range.fill_series",
                "{\"address\":\"A1:B5\",\"step\":1}"),
            "excelcaps validate: fill_series single row/column only");
        Check(!Valid("range.fill_series",
                "{\"address\":\"A1:A5\",\"step\":0}"),
            "excelcaps validate: fill_series step non-zero");
        Check(!Valid("range.change_case", "{\"address\":\"A1:B2\",\"case\":\"random\"}"),
            "excelcaps validate: case whitelist");
        Check(!Valid("range.normalize_digits", "{\"address\":\"A1:B2\",\"target\":\"roman\"}"),
            "excelcaps validate: digit target whitelist");
        Check(!Valid("range.fill_blanks", "{\"address\":\"A1:B2\",\"mode\":\"value\"}"),
            "excelcaps validate: fill_blanks value mode needs value");
        // A formula-shaped fill value is legal input: it is written as
        // literal text (NumberFormat="@" first), never as a formula.
        Check(Valid("range.fill_blanks",
                "{\"address\":\"A1:B2\",\"mode\":\"value\",\"value\":\"=SUM(A1)\"}"),
            "excelcaps validate: fill_blanks formula-shaped value stays literal text");
        Check(!Valid("table.add_column",
                "{\"name\":\"Sales\",\"columnName\":\"=WEBSERVICE(A1)\"}"),
            "excelcaps validate: formula-shaped table column name rejected");
        Check(!Valid("table.add_column",
                "{\"name\":\"Sales\",\"columnName\":\"+cmd|'/C calc'!A0\"}"),
            "excelcaps validate: DDE-shaped table column name rejected");
        Check(!Valid("range.subtotal",
                "{\"address\":\"A1:C9\",\"groupByColumn\":1,\"totalColumns\":[1]}"),
            "excelcaps validate: subtotal totals exclude group column");
        Check(!Valid("range.subtotal",
                "{\"address\":\"A1:C9\",\"groupByColumn\":1,\"totalColumns\":[3,3]}"),
            "excelcaps validate: subtotal duplicate total column rejected");
        Check(!Valid("sort.multi",
                "{\"address\":\"A1:C9\",\"keys\":[{\"column\":1},{\"column\":1}]}"),
            "excelcaps validate: sort duplicate key rejected");
        Check(!Valid("sort.multi", "{\"address\":\"A1:C9\",\"keys\":[]}"),
            "excelcaps validate: sort needs at least one key");
        Check(!Valid("filter.top_items",
                "{\"address\":\"A1:C9\",\"field\":9,\"count\":5}"),
            "excelcaps validate: filter field inside range");
        Check(!Valid("filter.by_color",
                "{\"address\":\"A1:C9\",\"field\":1,\"color\":\"red\"}"),
            "excelcaps validate: color must be #RRGGBB");
        Check(!Valid("validation.time",
                "{\"address\":\"A1:A9\",\"min\":\"25:00\",\"max\":\"26:00\"}"),
            "excelcaps validate: time bounds are real times");
        Check(!Valid("validation.time",
                "{\"address\":\"A1:A9\",\"min\":\"17:00\",\"max\":\"08:00\"}"),
            "excelcaps validate: time min before max");
        Check(!Valid("validation.custom_formula",
                "{\"address\":\"A1:A9\",\"formula\":\"=WEBSERVICE(\\\"http://x\\\")\"}"),
            "excelcaps validate: custom validation refuses web functions");
        Check(!Valid("table.calculated_column",
                "{\"name\":\"T\",\"column\":\"C\",\"formula\":\"=[Book.xlsx]Sheet!A1\"}"),
            "excelcaps validate: calculated column refuses external workbook");
        Check(!Valid("conditional.between",
                "{\"address\":\"A1:A9\",\"min\":100,\"max\":10}"),
            "excelcaps validate: between min before max");
        Check(!Valid("table.display", "{\"name\":\"T\"}"),
            "excelcaps validate: table.display needs a toggle");
        Check(!Valid("table.rename", "{\"name\":\"T\",\"newName\":\"A1\"}"),
            "excelcaps validate: table rename refuses cell-address name");
        Check(!Valid("name.define_sheet",
                "{\"name\":\"Print_Area\",\"sheet\":\"Data\",\"address\":\"A1:B2\"}"),
            "excelcaps validate: sheet name refuses reserved print name");
        Check(!Valid("workbook.properties", "{}"),
            "excelcaps validate: workbook.properties needs a property");
        Check(!Valid("calc.mode", "{\"mode\":\"sometimes\"}"),
            "excelcaps validate: calc mode whitelist");
        Check(!Valid("chart.style", "{\"name\":\"C\",\"style\":99}"),
            "excelcaps validate: chart style bounded");
        Check(!Valid("chart.trendline",
                "{\"name\":\"C\",\"type\":\"movingAverage\"}"),
            "excelcaps validate: moving average needs period");
        Check(!Valid("chart.axis_scale",
                "{\"name\":\"C\",\"axis\":\"value\",\"min\":100,\"max\":10}"),
            "excelcaps validate: axis min below max");
        Check(!Valid("pivot.style", "{\"name\":\"P\",\"style\":\"MyStyle\"}"),
            "excelcaps validate: pivot style whitelist");
        Check(!Valid("page.header_footer_sides", "{\"sheet\":\"Data\"}"),
            "excelcaps validate: header/footer sides need a section");
        Check(!Valid("outline.show_levels", "{\"sheet\":\"Data\"}"),
            "excelcaps validate: outline levels need a level");
        Check(!Valid("range.bogus", "{}"),
            "excelcaps validate: unknown capability rejected");

        string preview = Preview("range.transpose", Examples["range.transpose"]);
        Check(preview.Contains("Data!A1:B3") && preview.Contains("Data!D1:F2"),
            "excelcaps preview: transpose names source and destination");
        string calcPreview = Preview("calc.mode", "{\"mode\":\"manual\"}");
        Check(calcPreview.Contains("stale"),
            "excelcaps preview: manual calc warns formulas go stale");
    }

    private static void TransformTests()
    {
        Check(ExcelCapabilityPlan.TrimCellText("  hello   world  ", true) == "hello world",
            "excelcaps transform: trim + collapse");
        Check(ExcelCapabilityPlan.TrimCellText("  hello   world  ", false) == "hello   world",
            "excelcaps transform: trim only");
        Check(ExcelCapabilityPlan.ChangeCase("hello WORLD", "upper") == "HELLO WORLD",
            "excelcaps transform: upper");
        Check(ExcelCapabilityPlan.ChangeCase("HELLO WORLD", "lower") == "hello world",
            "excelcaps transform: lower");
        Check(ExcelCapabilityPlan.ChangeCase("hello world", "title") == "Hello World",
            "excelcaps transform: title");
        Check(ExcelCapabilityPlan.ChangeCase("hello. world", "sentence") == "Hello. World",
            "excelcaps transform: sentence");
        Check(ExcelCapabilityPlan.NormalizeDigits("۱۲۳۴۵", "latin") == "12345",
            "excelcaps transform: Persian digits to Latin");
        Check(ExcelCapabilityPlan.NormalizeDigits("١٢٣", "latin") == "123",
            "excelcaps transform: Arabic-Indic digits to Latin");
        Check(ExcelCapabilityPlan.NormalizeDigits("123", "persian") == "۱۲۳",
            "excelcaps transform: Latin digits to Persian");
        Check(ExcelCapabilityPlan.NormalizeDigits("قیمت 250 افغانی", "persian") ==
              "قیمت ۲۵۰ افغانی",
            "excelcaps transform: digits inside Persian text, words preserved");
        Check(ExcelCapabilityPlan.NormalizeDigits(
                ExcelCapabilityPlan.NormalizeDigits("A۱۲۳", "latin"), "latin") == "A123",
            "excelcaps transform: digit normalization idempotent");

        var linear = ExcelCapabilityPlan.SeriesValues(10, "linear", 5, null, 4);
        Check(linear.SequenceEqual(new[] { 10d, 15d, 20d, 25d }),
            "excelcaps transform: linear series");
        var growth = ExcelCapabilityPlan.SeriesValues(2, "growth", 3, null, 4);
        Check(growth.SequenceEqual(new[] { 2d, 6d, 18d, 54d }),
            "excelcaps transform: growth series");
        var stopped = ExcelCapabilityPlan.SeriesValues(0, "linear", 10, 25, 10);
        Check(stopped.SequenceEqual(new[] { 0d, 10d, 20d }),
            "excelcaps transform: series stops before passing stop");
        bool overflow = false;
        try { ExcelCapabilityPlan.SeriesValues(1e308, "growth", 10, null, 5); }
        catch (ArgumentException) { overflow = true; }
        Check(overflow, "excelcaps transform: series overflow rejected");

        // Formula-injection guard: text a transform produces must stay
        // text when written via Value2 (NumberFormat "@" first).
        Check(ExcelCapabilityPlan.IsFormulaLikeText("=SUM(A1:A9)"),
            "excelcaps injection: =SUM text is formula-like");
        Check(ExcelCapabilityPlan.IsFormulaLikeText(
                ExcelCapabilityPlan.TrimCellText("  =SUM(A1:A9)  ", true)),
            "excelcaps injection: trimmed leading-space formula text caught");
        Check(ExcelCapabilityPlan.IsFormulaLikeText(
                ExcelCapabilityPlan.NormalizeDigits("=SUM(۱۲۳)", "latin")),
            "excelcaps injection: digit-normalized formula text caught");
        Check(ExcelCapabilityPlan.IsFormulaLikeText("+1+1") &&
              ExcelCapabilityPlan.IsFormulaLikeText("-5") &&
              ExcelCapabilityPlan.IsFormulaLikeText("@SUM(A1:A9)") &&
              ExcelCapabilityPlan.IsFormulaLikeText("\t=1+1"),
            "excelcaps injection: +,-,@,tab-prefixed forms caught");
        string comExcel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        string comExt = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        // Integration union: the com2037 planned-literal-write path
        // (snapshot + "@" first + read-back + rollback) supersedes the
        // earlier WriteValueCell helper for the same injection guard.
        Check(comExcel.Contains("ApplyPlannedLiteralWrites(id, planned)") &&
              comExcel.Contains("ExcelLiteralCellWrite.Capture(cell), changed") &&
              comExcel.Contains("ExcelLiteralCellWrite") &&
              !comExcel.Contains("cell.Value2 = changed") &&
              !comExcel.Contains("cell.Value2 = fill") &&
              !comExcel.Contains("cell.Value2 = carry") &&
              comExt.Contains("ExcelLiteralCellWrite.Capture(destCell)") &&
              !comExt.Contains("].Value2=src.Value2"),
            "excelcaps injection: COM writes guarded, no raw Value2 text write");
        Check(!ExcelCapabilityPlan.IsFormulaLikeText("hello") &&
              !ExcelCapabilityPlan.IsFormulaLikeText("قیمت = 250") &&
              !ExcelCapabilityPlan.IsFormulaLikeText("=") &&
              !ExcelCapabilityPlan.IsFormulaLikeText("") &&
              !ExcelCapabilityPlan.IsFormulaLikeText(null),
            "excelcaps injection: ordinary text not flagged");

        var grid = new object[,] { { "a", null }, { null, "x" }, { "b", null } };
        var filled = ExcelCapabilityPlan.FillBlanksAbove(grid);
        Check((string)filled[1, 0] == "a" && (string)filled[2, 1] == "x" &&
              filled[0, 1] == null,
            "excelcaps transform: fill blanks above, leading blank stays blank");
    }

    private static void RiskTests()
    {
        foreach (var entry in ExcelCapabilityPlan.Catalog)
        {
            bool confirms = AgentModePolicy.RequiresConfirmation(
                AgentMode.Edit, "execute_office_capability",
                "{\"capability\":\"" + entry.Id + "\",\"args\":" +
                Examples[entry.Id] + "}");
            Check(confirms == entry.HighRisk,
                "excelcaps risk sync: " + entry.Id +
                (entry.HighRisk ? " confirms in Edit" : " routine in Edit"));
        }
        // Plan mode always confirms, including routine new capabilities.
        Check(AgentModePolicy.RequiresConfirmation(
                AgentMode.Plan, "execute_office_capability",
                "{\"capability\":\"chart.style\",\"args\":{}}"),
            "excelcaps risk: Plan mode confirms routine capability");
    }

    private static void WiringTests()
    {
        string extensions = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        Check(extensions.Contains("OfficeCapabilityExcel.Descriptors()"),
            "excelcaps wiring: registry includes Excel catalog descriptors");
        Check(extensions.Contains("OfficeCapabilityExcel.TryApply(app,id,a)"),
            "excelcaps wiring: apply chain reaches Excel executor");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        Check(engine.Contains("OfficeCapabilityExcel.DescribePreview(id,a)"),
            "excelcaps wiring: preview validates before confirmation");
        Check(engine.Contains("DescriptionFa"),
            "excelcaps wiring: descriptor carries Persian description");
        string adapter = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        // Destination resolution lives in the shared pure
        // ExcelJournalTarget (ChangeJournal.cs); the adapter must
        // snapshot through it, never a divergent re-parse.
        string journal = Source("src", "OMNIX.Core", "Tools",
            "ChangeJournal.cs");
        Check(adapter.Contains("ExcelJournalTarget.Resolve(root)") &&
              journal.Contains("\"destinationAddress\""),
            "excelcaps wiring: journal snapshots destination range");
        string core = Source("src", "OMNIX.Core", "OMNIX.Core.csproj");
        Check(core.Contains("ExcelCapabilityPlan.cs") &&
              core.Contains("OfficeCapabilityExcel.cs"),
            "excelcaps wiring: core project compiles plan + executor");
        string com = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        foreach (var entry in ExcelCapabilityPlan.Catalog)
            Check(com.Contains("case \"" + entry.Id + "\""),
                "excelcaps wiring: COM executor implements " + entry.Id);
        Check(com.Contains("ExcelCapabilityPlan.Validate(id, a)"),
            "excelcaps wiring: executor re-validates at Apply");
        int verifyCount = com.Split(new[] { "Verify(" }, StringSplitOptions.None).Length - 1;
        Check(verifyCount >= 50,
            "excelcaps wiring: read-back verification throughout executor (" +
            verifyCount + " Verify calls)");
        Check(!com.Contains("Run(") && !com.Contains("Process") &&
              !com.Contains("ExecuteMso") && !com.Contains("VBProject"),
            "excelcaps wiring: no VBA/shell/ExecuteMso surface");
        string plan = Source("src", "OMNIX.Core", "Context",
            "ExcelCapabilityPlan.cs");
        Check(!plan.Contains("Microsoft.Office.Interop"),
            "excelcaps wiring: plan layer is COM-free and unit-testable");
        // Formula-injection contract: literal string writes go through
        // ExcelLiteralCellWrite (NumberFormat="@" before Value2, exact
        // read-back incl. not-a-formula, snapshot rollback). The old
        // raw assignments must never come back.
        Check(com.Contains("ExcelLiteralCellWrite") &&
              com.Contains("cell.NumberFormat = \"@\"") &&
              com.Contains("ApplyPlannedLiteralWrites"),
            "excelcaps wiring: literal writes use the @-format guard");
        Check(!com.Contains("cell.Value2 = changed") &&
              !com.Contains("cell.Value2 = fill") &&
              !com.Contains("cell.Value2 = carry"),
            "excelcaps wiring: no raw Value2 text write in transforms/fill");
        Check(com.Contains("RejectFormulaLikeTextToColumnsFields"),
            "excelcaps wiring: text_to_columns refuses formula fields");
        Check(extensions.Contains("ExcelLiteralCellWrite.Verify") &&
              !extensions.Contains("Value2=src.Value2"),
            "excelcaps wiring: copy_values guards + verifies destination");
        Check(engine.Contains("would turn a text cell into a live formula"),
            "excelcaps wiring: find_replace refuses new formulas with rollback");
        Check(OfficeWriteSafety.IsFormulaLikeCellText(
                ExcelCapabilityPlan.TrimCellText("  +cmd|'/C calc'!A0 ", true)),
            "excelcaps wiring: trimmed DDE text is formula-like");
    }
}
