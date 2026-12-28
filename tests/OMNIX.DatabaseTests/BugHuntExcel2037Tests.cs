using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// Bug-hunt lane EXCEL-FEATURES (2026-12-22 20:37): regression tests for
// sheet/defined-name rules, Persian-digit arguments, pre-confirmation
// feature validation, sort read-back ordering, and source contracts
// pinning the COM partial-apply rollbacks. Real Excel COM behaviour
// remains unproven without Windows/Office.
internal static class BugHuntExcel2037Tests
{
    private static Action<bool, string> _check;

    private static void Check(bool condition, string name)
    {
        _check(condition, "bughunt-excel2037: " + name);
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

    private static bool FeatureValid(string id, string argsJson)
    {
        try { return ExcelCapabilityPlan.ValidateFeatureArgs(id, JObject.Parse(argsJson)); }
        catch (ArgumentException) { return false; }
    }

    private static bool CatalogValid(string id, string argsJson)
    {
        try { ExcelCapabilityPlan.Validate(id, JObject.Parse(argsJson)); return true; }
        catch (ArgumentException) { return false; }
    }

    public static void Run(Action<bool, string> check)
    {
        _check = check;

        // --- worksheet names (Microsoft Support rules) ---
        Check(!HostGuards.IsValidWorksheetName("'Draft"), "sheet name leading apostrophe rejected");
        Check(!HostGuards.IsValidWorksheetName("Draft'"), "sheet name trailing apostrophe rejected");
        Check(HostGuards.IsValidWorksheetName("Bob's stock"), "sheet name inner apostrophe allowed");
        Check(!HostGuards.IsValidWorksheetName("a\nb"), "sheet name control char rejected");
        Check(HostGuards.IsValidWorksheetName("فروش ۱۴۰۵"), "Persian sheet name allowed");

        // --- defined / table names ---
        Check(HostGuards.IsValidDefinedName("فروش_کل"), "Persian defined name allowed");
        Check(HostGuards.IsValidDefinedName("Sales_Total"), "plain defined name allowed");
        Check(HostGuards.IsValidDefinedName("XFE1"), "name outside grid allowed");
        Check(!HostGuards.IsValidDefinedName("C"), "defined name C rejected");
        Check(!HostGuards.IsValidDefinedName("r"), "defined name r rejected");
        Check(!HostGuards.IsValidDefinedName("R1C1"), "defined name R1C1 rejected");
        Check(!HostGuards.IsValidDefinedName("RC"), "defined name RC rejected");
        Check(!HostGuards.IsValidDefinedName("A1"), "defined name A1 rejected");
        Check(!HostGuards.IsValidDefinedName("XFD1048576"), "defined name last cell rejected");
        Check(!HostGuards.IsValidDefinedName(new string('x', 256)), "defined name 256 chars rejected");
        Check(HostGuards.IsValidDefinedName(new string('x', 255)), "defined name 255 chars allowed");
        Check(!HostGuards.IsValidDefinedName("Print_Area"), "reserved Print_Area rejected");
        Check(!HostGuards.IsValidDefinedName("1Sales"), "defined name leading digit rejected");
        Check(!HostGuards.IsValidDefinedName("Sales Total"), "defined name space rejected");
        Check(CatalogValid("name.define_sheet", "{\"name\":\"فروش\",\"sheet\":\"Data\",\"address\":\"A1:B2\"}"),
            "catalog name.define_sheet accepts Persian name");
        Check(CatalogValid("table.rename", "{\"name\":\"Old\",\"newName\":\"فروش\"}"),
            "catalog table.rename accepts Persian name");

        // --- Persian / Arabic-Indic digit arguments ---
        int iv; double dv;
        Check(HostGuards.TryParseIntArg("۲", out iv) && iv == 2, "Persian digit int parses");
        Check(HostGuards.TryParseIntArg("٣", out iv) && iv == 3, "Arabic-Indic digit int parses");
        Check(HostGuards.TryParseIntArg("2.0", out iv) && iv == 2, "integral float int parses");
        Check(!HostGuards.TryParseIntArg("2.5", out iv), "non-integral float int rejected");
        Check(HostGuards.TryParseDoubleArg("۱٫۵", out dv) && dv == 1.5, "Persian decimal parses");
        Check(HostGuards.TryParseDoubleArg("−۳", out dv) && dv == -3, "Persian negative parses");
        Check(ExcelCapabilityPlan.ParseAddress("A۲:C۵").Text == "A2:C5", "Persian-digit address parses");
        Check(CatalogValid("filter.top_items", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"field\":\"۲\",\"count\":\"۵\"}"),
            "catalog filter accepts Persian-digit field/count");
        Check(CatalogValid("validation.time", "{\"sheet\":\"Data\",\"address\":\"A1\",\"min\":\"۰۸:۰۰\",\"max\":\"۱۷:۳۰\"}"),
            "catalog validation.time accepts Persian-digit times");
        Check(ExcelCapabilityPlan.B(JObject.Parse("{\"x\":1}"), "x"), "bool reader accepts 1");
        Check(!ExcelCapabilityPlan.B(JObject.Parse("{\"x\":0}"), "x", true), "bool reader accepts 0");

        // --- pre-confirmation feature validation ---
        Check(FeatureValid("worksheet.add", "{\"name\":\"فروش\"}"), "feature worksheet.add Persian ok");
        Check(!FeatureValid("worksheet.add", "{\"name\":\"'Draft\"}"), "feature worksheet.add apostrophe rejected pre-confirm");
        Check(!FeatureValid("worksheet.add", "{\"name\":\"" + new string('x', 32) + "\"}"), "feature worksheet.add 32 chars rejected");
        Check(!FeatureValid("worksheet.visibility", "{\"sheet\":\"Data\",\"state\":\"gone\"}"), "feature visibility bad state rejected");
        Check(FeatureValid("worksheet.visibility", "{\"sheet\":\"Data\",\"state\":\" veryHidden \"}"), "feature visibility trims/cases state");
        Check(!FeatureValid("filter.apply", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"field\":1,\"criteria\":\"\"}"), "feature filter.apply empty criteria rejected");
        Check(!FeatureValid("filter.apply", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"field\":3,\"criteria\":\">5\"}"), "feature filter.apply field outside range rejected");
        Check(FeatureValid("filter.apply", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"field\":\"۲\",\"criteria\":\">۵\"}"), "feature filter.apply Persian field ok");
        Check(!FeatureValid("sort.range", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"keyColumn\":9}"), "feature sort.range key outside range rejected");
        Check(!FeatureValid("name.define", "{\"name\":\"R1C1\",\"sheet\":\"Data\",\"address\":\"A1\"}"), "feature name.define R1C1 rejected");
        Check(FeatureValid("name.define", "{\"name\":\"فروش\",\"sheet\":\"Data\",\"address\":\"A1\"}"), "feature name.define Persian ok");
        Check(!FeatureValid("table.create", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"name\":\"C\"}"), "feature table.create name C rejected");
        Check(!FeatureValid("chart.create", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"type\":\"donut\"}"), "feature chart.create bad type rejected");
        Check(!FeatureValid("chart.legend", "{\"sheet\":\"Data\",\"name\":\"Chart1\",\"position\":\"diagonal\"}"), "feature chart.legend bad position rejected (was silent right)");
        Check(!FeatureValid("chart.axis_titles", "{\"sheet\":\"Data\",\"name\":\"Chart1\"}"), "feature chart.axis_titles empty rejected (was no-op success)");
        Check(!FeatureValid("chart.delete", "{\"sheet\":\"Data\",\"name\":\"\"}"), "feature chart.delete empty name rejected");
        Check(!FeatureValid("conditional.cell_value", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"operator\":\"greaterThan\",\"fillColor\":\"red\"}"), "feature conditional bad color rejected before rule added");
        Check(FeatureValid("conditional.cell_value", "{\"sheet\":\"Data\",\"address\":\"A1:B9\",\"operator\":\"GreaterThan\",\"fillColor\":\"#FFF2CC\"}"), "feature conditional operator case-insensitive");
        Check(!FeatureValid("validation.date", "{\"sheet\":\"Data\",\"address\":\"A1\",\"min\":\"1899-01-01\",\"max\":\"2026-01-01\"}"), "feature validation.date pre-1900 rejected");
        Check(!FeatureValid("validation.date", "{\"sheet\":\"Data\",\"address\":\"A1\",\"min\":\"01/02/2026\",\"max\":\"2026-12-31\"}"), "feature validation.date ambiguous format rejected");
        Check(FeatureValid("validation.date", "{\"sheet\":\"Data\",\"address\":\"A1\",\"min\":\"۲۰۲۶-۰۱-۰۱\",\"max\":\"2026-12-31\"}"), "feature validation.date Persian digits ok");
        Check(!FeatureValid("validation.whole_number", "{\"sheet\":\"Data\",\"address\":\"A1\",\"min\":10,\"max\":5}"), "feature validation min>max rejected");
        Check(!FeatureValid("note.add", "{\"sheet\":\"Data\",\"address\":\"A1\",\"text\":\"\"}"), "feature note.add empty text rejected");
        Check(!FeatureValid("shape.format", "{\"sheet\":\"Data\",\"shape\":\"S1\"}"), "feature shape.format empty rejected");
        Check(!FeatureValid("shape.format", "{\"sheet\":\"Data\",\"shape\":\"S1\",\"fillColor\":\"#FF0000\",\"lineColor\":\"bad\"}"), "feature shape.format bad later color rejected pre-mutation");
        Check(!FeatureValid("page.margins", "{\"sheet\":\"Data\",\"top\":10,\"bottom\":-5}"), "feature page.margins bad later margin rejected pre-mutation");
        Check(!ExcelCapabilityPlan.ValidateFeatureArgs("range.transpose", JObject.Parse("{}")), "feature validator leaves catalog ids alone");
        Check(!ExcelCapabilityPlan.ValidateFeatureArgs("pivot.create", JObject.Parse("{}")), "feature validator leaves media ids alone");

        // --- sort read-back ordering (Excel's own order) ---
        Check(ExcelCapabilityPlan.SortOrderOk(new object[] { "10", "2", "9" }, false),
            "sort text numbers compare as text ascending");
        Check(!ExcelCapabilityPlan.SortOrderOk(new object[] { "2", "10" }, false),
            "sort text inversion detected");
        Check(ExcelCapabilityPlan.SortOrderOk(new object[] { 3.0, 2.0, 1.0, null }, true),
            "sort descending blanks last ok");
        Check(!ExcelCapabilityPlan.SortOrderOk(new object[] { null, 1.0 }, true),
            "sort blank before value detected descending");
        Check(ExcelCapabilityPlan.SortOrderOk(new object[] { 1.0, "a", true }, false),
            "sort number<text<logical ascending");
        Check(!ExcelCapabilityPlan.SortOrderOk(new object[] { "a", 1.0 }, false),
            "sort text before number detected ascending");

        // --- COM wiring contracts (partial-apply rollbacks / read-backs) ---
        string engine = Source("src", "OMNIX.Core", "Context", "OfficeCapabilityEngine.cs");
        string extensions = Source("src", "OMNIX.Core", "Context", "OfficeCapabilityExtensions.cs");
        string excel = Source("src", "OMNIX.Core", "Context", "OfficeCapabilityExcel.cs");
        Check(engine.Contains("ExcelCapabilityPlan.ValidateFeatureArgs(id,a)"),
            "engine validates feature args in Prepare/Apply");
        Check(extensions.Contains("ExcelCapabilityPlan.ValidateFeatureArgs(id,a)"),
            "extensions validate feature args at Apply");
        Check(engine.Contains("catch { try { co.Delete(); } catch { } throw; }"),
            "chart.create rolls back partial chart");
        Check(excel.Contains("Check the target name BEFORE duplicating"),
            "shape.duplicate checks name before duplicating");
        Check(excel.Contains("Refuse a duplicate header before adding anything"),
            "table.add_column checks duplicate header first");
        Check(excel.Contains("Cannot delete the only column of a table"),
            "table.delete_column refuses last column");
        Check(excel.Contains("Exact header name first"),
            "table column resolve prefers header name over index");
        Check(extensions.Contains("Cannot delete the last visible worksheet"),
            "worksheet.delete refuses last visible sheet");
        Check(engine.Contains("Cannot hide the last visible worksheet"),
            "worksheet.visibility refuses hiding last visible sheet");
        Check(extensions.Contains("The copy lands last"),
            "worksheet.copy identifies copy by position, not ActiveSheet");
    }
}
