using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Excel fix lane 2: behavioral tests against the exact pure logic
// shipping in OMNIX.Core (ExcelPureLogic.cs), plus source contracts
// for the COM-only call sites that cannot compile on Linux.
internal static class BughuntExcelFix2Tests
{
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

    private static string Plan(string extra, string rows)
    {
        return "{\"sheet\":\"Fix2\",\"headers\":[\"A\",\"B\"],\"rows\":[" +
               (rows ?? "[1,\"x\"]") + "]" +
               (extra == null ? "" : "," + extra) + "}";
    }

    private static bool Throws(string json, string messagePart)
    {
        try { ExcelTablePlanValidator.ValidatePlan(json); return false; }
        catch (ArgumentException ex)
        {
            return messagePart == null ||
                   ex.Message.IndexOf(messagePart, StringComparison.Ordinal) >= 0;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Explicit JSON null = absent for optional plan fields.
        var plan = ExcelTablePlanValidator.ValidatePlan(
            Plan("\"uniqueName\":null,\"startRow\":null", null));
        check(!ExcelTablePlanValidator.UniqueNameRequested(plan),
            "excelfix2: uniqueName:null validates and means false");
        check(ExcelTablePlanValidator.HeaderRow(plan) == 1,
            "excelfix2: startRow:null validates and defaults to row 1");
        var titled = ExcelTablePlanValidator.ValidatePlan(
            Plan("\"title\":\"T\",\"startRow\":null", null));
        check(ExcelTablePlanValidator.HeaderRow(titled) == 4,
            "excelfix2: startRow:null with title defaults to row 4");
        var unique = ExcelTablePlanValidator.ValidatePlan(
            Plan("\"uniqueName\":true,\"startRow\":5", null));
        check(ExcelTablePlanValidator.UniqueNameRequested(unique) &&
              ExcelTablePlanValidator.HeaderRow(unique) == 5,
            "excelfix2: uniqueName:true and startRow:5 still honored");
        check(Throws(Plan("\"uniqueName\":\"yes\"", null), "uniqueName"),
            "excelfix2: uniqueName string still rejected");
        check(Throws(Plan("\"startRow\":\"5\"", null), "startRow"),
            "excelfix2: startRow string still rejected");
        ExcelTablePlanValidator.ValidatePlan(Plan(null,
            "[{\"formula\":\"=SUM(A2:A2)\",\"numberFormat\":null}," +
            "{\"date\":\"2026-09-21\",\"numberFormat\":null}]"));
        check(true, "excelfix2: typed-cell numberFormat:null means absent");
        check(Throws(Plan(null,
                "[{\"formula\":\"=SUM(A2:A2)\",\"numberFormat\":\"@\"},1]"),
                "numberFormat"),
            "excelfix2: typed-cell numberFormat @ still rejected");
        check(Throws(Plan(null,
                "[{\"date\":\"2026-09-21\",\"numberFormat\":7},1]"),
                "numberFormat"),
            "excelfix2: typed-cell numeric numberFormat still rejected");

        // 2. Design sub-objects: exact containers only.
        check(Throws(Plan("\"design\":{\"print\":[]}", null),
                "design.print must be an object"),
            "excelfix2: design.print array rejected");
        check(Throws(Plan("\"design\":{\"header\":[]}", null),
                "design.header must be an object"),
            "excelfix2: design.header array rejected");
        check(Throws(Plan("\"design\":{\"columns\":{}}", null),
                "design.columns must be an array"),
            "excelfix2: design.columns object rejected");
        ExcelTablePlanValidator.ValidatePlan(Plan(
            "\"design\":{\"print\":{\"orientation\":\"landscape\"}," +
            "\"header\":{\"rowHeight\":30}," +
            "\"columns\":[{\"width\":20},{\"width\":12}]}", null));
        check(true, "excelfix2: correct design containers accepted");
        ExcelTablePlanValidator.ValidatePlan(Plan(
            "\"design\":{\"print\":null,\"header\":null,\"columns\":null}",
            null));
        check(true, "excelfix2: null design containers mean absent");

        // 4. Shared Excel serial correction (1900 leap-year bug).
        check(ExcelSerialDate.ToSerial(new DateTime(1900, 1, 1)) == 1d,
            "excelfix2: serial 1900-01-01 = 1");
        check(ExcelSerialDate.ToSerial(new DateTime(1900, 2, 28)) == 59d,
            "excelfix2: serial 1900-02-28 = 59");
        check(ExcelSerialDate.ToSerial(new DateTime(1900, 3, 1)) == 61d,
            "excelfix2: serial 1900-03-01 = 61");
        check(ExcelSerialDate.ToSerial(new DateTime(2000, 1, 1)) == 36526d,
            "excelfix2: serial 2000-01-01 = 36526");
        bool preThrew = false;
        try { ExcelSerialDate.ToSerial(new DateTime(1899, 12, 31)); }
        catch (ArgumentOutOfRangeException) { preThrew = true; }
        check(preThrew, "excelfix2: pre-1900 serial throws");
        check(JalaliCalendar.ToExcelSerial(1278, 10, 11) == 1d,
            "excelfix2: Jalali 1278/10/11 serial = 1 via shared helper");
        check(JalaliCalendar.ToExcelSerial(1405, 1, 1) ==
              ExcelSerialDate.ToSerial(JalaliCalendar.ToGregorian(1405, 1, 1)),
            "excelfix2: Jalali serial matches shared helper");

        // 3. Typed writes reset only stale text format.
        check(ExcelCellFormatPolicy.ShouldResetToGeneral("@"),
            "excelfix2: stale text format @ is reset");
        foreach (string keep in new[] { "0.00%", "$#,##0.00", "yyyy-mm-dd",
                                        "General", "", null })
            check(!ExcelCellFormatPolicy.ShouldResetToGeneral(keep),
                "excelfix2: format preserved: " + (keep ?? "<null>"));

        // COM-only call sites: source contracts.
        string adapter = Source("src/OMNIX.Core/Context/ExcelHostAdapter.cs");
        check(adapter.Contains("ResetStaleTextFormat(target)") &&
              adapter.Contains("ExcelCellFormatPolicy.ShouldResetToGeneral") &&
              adapter.Contains("target.NumberFormat as string"),
            "excelfix2: typed writes guarded-read and reset only stale @");
        string builder = Source("src/OMNIX.Core/Tools/ExcelTableBuilder.cs");
        check(builder.Contains("UniqueNameRequested(plan)"),
            "excelfix2: Prepare uses null-safe uniqueName");
        check(builder.Contains("LogCosmeticFailure(\"sheet_activation\"") &&
              builder.Contains("\"display_alerts_restore\""),
            "excelfix2: activation failure journaled, restores guarded");
        check(builder.Contains("\"enable_events_restore\"") &&
              builder.Contains("RuntimeDiagnosticJournal.ExceptionEvent"),
            "excelfix2: EnableEvents restore guarded and journaled");
        string caps = Source(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        check(caps.Contains("ExcelCapabilityPlan.ExcelSerial(") &&
              !caps.Contains("ParseValidationDate(a,\"min\",\"2000-01-01\").ToOADate()"),
            "excelfix2: validation date bounds use Excel serial helper");
        string batch = Source("src/OMNIX.Core/Tools/ExcelCellBatch.cs");
        check(batch.Contains("ExcelSerialDate.ToSerial(date)"),
            "excelfix2: typed date cells use Excel serial helper");
    }
}
