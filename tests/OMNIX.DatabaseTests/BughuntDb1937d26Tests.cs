using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;

// db1937d26: conditional-formatting / print backlog + adjacent.
// Header/footer text accepted bidi overrides, lone surrogates and
// malformed formatting codes (&0/&99999 font size, empty &"" font,
// trailing &) that spoof or break the printed page. The PageSetup
// monitor normalised a multi-area print area to its LAST area only
// (extra areas verified as absent), rounded fractional read-backs
// into int/enum matches, accepted any nonzero as bool, and recorded
// margins truncated to 3 decimals. Its rollback also rewrote
// properties that were never attempted. The analysis planner
// emitted DV bounds/choices the capability then refused at Apply.
// Partial page.* arguments silently reset the unspecified
// properties (header-only cleared the footer). Design notes rows
// overflowed at int extremes.
internal static class BughuntDb1937d26Tests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }
    private static void Eq(object expected, object actual, string name)
    { _eq(expected, actual, name); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check; _eq = eq;
        HeaderFooter(); PrintDesign(); PageSetupMonitor();
        GuardRollback(); PlannerParity(); PartialPageArgs();
        RuleIdentity(); RowPlanBounds();
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
    }

    private static void HeaderFooter()
    {
        Func<string, bool> ok = text =>
        {
            try
            {
                OfficeWriteSafety.ValidateExcelHeaderFooterText(text);
                return true;
            }
            catch (ArgumentException) { return false; }
        };
        Check(!ok("Page \u202Eevil"), "db1937 footer: bidi override refused");
        Check(!ok("Page \u2066evil\u2069"), "db1937 footer: bidi isolate refused");
        Check(!ok("Page \uD800"), "db1937 footer: lone surrogate refused");
        Check(!ok("\uFEFFPage"), "db1937 footer: BOM refused");
        Check(!ok("&0Page"), "db1937 footer: font size 0 refused");
        Check(!ok("&410Page"), "db1937 footer: font size 410 refused");
        Check(!ok("&99999Page"), "db1937 footer: font size 99999 refused");
        Check(ok("&14Page"), "db1937 footer: font size 14 kept");
        Check(ok("&409Page"), "db1937 footer: font size 409 kept");
        Check(!ok("&\"\"Page"), "db1937 footer: empty font code refused");
        Check(ok("&\"Tahoma\"Page"), "db1937 footer: named font kept");
        Check(!ok("Fish &"), "db1937 footer: trailing & refused (use &&)");
        Check(ok("Fish && Chips"), "db1937 footer: && literal kept");
        Check(ok("line1\nline2"), "db1937 footer: newline kept");
        Check(!ok("&F"), "db1937 footer: &F still refused");
        Check(!ok("&[Path]"), "db1937 footer: &[Path] still refused");
        // Design footer: compiler page codes allowed, literal &&P
        // is text not a page code, path codes still refused.
        Func<string, bool> designOk = text =>
        {
            try
            {
                OfficeWriteSafety.ValidateExcelDesignFooterText(text);
                return true;
            }
            catch (ArgumentException) { return false; }
        };
        Check(designOk("&A — صفحه &P از &N"),
            "db1937 design footer: compiler footer kept");
        Check(designOk("&&P literal"), "db1937 design footer: &&P is literal");
        Check(designOk("&&A literal"), "db1937 design footer: &&A is literal");
        Check(!designOk("&F"), "db1937 design footer: &F refused");
        Check(!designOk("&[Path]"), "db1937 design footer: &[Path] refused");
        Check(!designOk("&D"), "db1937 design footer: &D refused");
        Check(!designOk("x \u202E y"), "db1937 design footer: bidi refused");
    }

    private static void PrintDesign()
    {
        Func<JObject, bool> ok = print =>
        {
            try { DesignSystem.ValidatePrintDesign(print); return true; }
            catch (ArgumentException) { return false; }
        };
        Check(ok(new JObject
        {
            ["orientation"] = "landscape", ["fitToPagesWide"] = 1,
            ["fitToPagesTall"] = 0, ["repeatRows"] = "$4:$4",
            ["footer"] = "&A — Page &P of &N", ["gridlines"] = false
        }), "db1937 print design: compiler shape kept");
        Check(ok(new JObject { ["orientation"] = "Landscape" }),
            "db1937 print design: orientation case-insensitive");
        Eq("landscape", DesignSystem.ValidatePrintDesign(
            new JObject { ["orientation"] = "Landscape" })
            ["orientation"].ToString(),
            "db1937 print design: orientation canonicalised");
        Check(!ok(new JObject { ["orientation"] = "diagonal" }),
            "db1937 print design: bad orientation refused, not dropped");
        Check(!ok(new JObject { ["repeatRows"] = "$5:$3" }),
            "db1937 print design: reversed repeat rows refused");
        Check(!ok(new JObject { ["repeatRows"] = "$0:$0" }),
            "db1937 print design: repeat row 0 refused");
        Check(!ok(new JObject { ["repeatRows"] = "$1048577:$1048577" }),
            "db1937 print design: repeat row past grid refused");
        Check(ok(new JObject { ["repeatRows"] = "$4:$5" }),
            "db1937 print design: two repeat rows kept");
        Check(!ok(new JObject { ["footer"] = "&[Path]" }),
            "db1937 print design: path footer refused, not dropped");
        Check(ok(new JObject { ["footer"] = new string('x', 200) }),
            "db1937 print design: 200-char footer kept (Excel cap 255)");
        Check(!ok(new JObject { ["footer"] = new string('x', 256) }),
            "db1937 print design: 256-char footer refused");
        Check(!ok(new JObject { ["fitToPagesWide"] = 1 }),
            "db1937 print design: fit wide without tall refused");
        Check(!ok(new JObject
            { ["fitToPagesWide"] = 0, ["fitToPagesTall"] = 0 }),
            "db1937 print design: fit 0x0 refused");
        Check(!ok(new JObject
            { ["fitToPagesWide"] = 11, ["fitToPagesTall"] = 0 }),
            "db1937 print design: fit wide 11 refused");
        Check(!ok(new JObject { ["gridlines"] = "yes" }),
            "db1937 print design: non-bool gridlines refused");
        Check(ok(null), "db1937 print design: absent print kept");
        Check(ok(new JObject()), "db1937 print design: empty print kept");
    }

    private static void PageSetupMonitor()
    {
        // Multi-area print area: every area counts, sheet prefix
        // per area is ignored, an extra area is a mismatch.
        Check(PageSetupValue.Matches("A1:B2,D1:E2",
                "'Sheet1'!$A$1:$B$2,'Sheet1'!$D$1:$E$2",
                PageSetupValue.Range, 0),
            "db1937 monitor: multi-area print area matches read-back");
        Check(!PageSetupValue.Matches("A1:B2",
                "'Sheet1'!$X$9:$Y$9,'Sheet1'!$A$1:$B$2",
                PageSetupValue.Range, 0),
            "db1937 monitor: extra print area is not verified away");
        Check(!PageSetupValue.Matches("A1:B2,D1:E2", "A1:B2",
                PageSetupValue.Range, 0),
            "db1937 monitor: missing print area mismatches");
        Check(PageSetupValue.Matches("$4:$4", "'My Sheet'!$4:$4",
                PageSetupValue.Range, 0),
            "db1937 monitor: print titles row matches");
        Check(PageSetupValue.Matches("A1:B2",
                "'a,b'!$A$1:$B$2".Replace("'a,b'", "'Sheet1'"),
                PageSetupValue.Range, 0),
            "db1937 monitor: quoted sheet prefix ignored");
        // Fractional / bool read-backs never round into a match.
        Check(!PageSetupValue.Matches(2, 1.5, PageSetupValue.Int, 0),
            "db1937 monitor: int 2 != read-back 1.5");
        Check(!PageSetupValue.Matches(1, true, PageSetupValue.Int, 0),
            "db1937 monitor: int 1 != read-back true");
        Check(PageSetupValue.Matches(2, 2.0, PageSetupValue.Enum, 0),
            "db1937 monitor: enum 2 == read-back 2.0");
        Check(!PageSetupValue.Matches(true, 2, PageSetupValue.Bool, 0),
            "db1937 monitor: bool true != read-back 2");
        Check(PageSetupValue.Matches(true, -1, PageSetupValue.Bool, 0),
            "db1937 monitor: bool true == Word -1");
        Check(PageSetupValue.Matches(false, 0, PageSetupValue.Bool, 0),
            "db1937 monitor: bool false == 0");
        // Monitor records the exact margin, not a 3-decimal shadow.
        Eq("54.1234", PageSetupValue.Format(54.1234,
                PageSetupValue.Double),
            "db1937 monitor: double particle is exact");
        // A legal 255-char footer postcondition is typed text.
        Check(PageSetupCheck.IsTypedValue(PageSetupValue.Text,
                "string", 255),
            "db1937 monitor: 255-char footer check typed");
        Check(!PageSetupCheck.IsTypedValue(PageSetupValue.Text,
                "string", 256),
            "db1937 monitor: 256-char footer check refused");
    }

    private static void GuardRollback()
    {
        // Apply fails on the second property: rollback rewrites
        // only what was attempted, never the third property.
        var writes = new List<string>();
        Func<string, object, bool, PageSetupSpec> spec =
            (name, value, fail) => new PageSetupSpec(name,
                PageSetupValue.Int, value,
                () => 0,
                v =>
                {
                    writes.Add(name + "=" + v);
                    if (fail && (int)v == 9)
                        throw new InvalidOperationException("boom");
                });
        bool result = PageSetupGuard.Execute("t", "s", "Sheet1",
            "A1", "page.fit", false,
            new List<PageSetupSpec>
            {
                spec("FitToPagesWide", 1, false),
                spec("FitToPagesTall", 9, true),
                spec("Zoom", 50, false)
            });
        Check(!result, "db1937 guard: cosmetic apply failure returns false");
        Check(!writes.Contains("Zoom=50") &&
              writes.FindAll(w => w.StartsWith("Zoom")).Count == 0,
            "db1937 guard: unattempted property never rewritten",
            string.Join(",", writes));
        Check(writes.Contains("FitToPagesWide=0"),
            "db1937 guard: attempted property rolled back",
            string.Join(",", writes));
        // Null spec entry: cosmetic group fails closed, no NRE.
        bool nullResult = true;
        try
        {
            nullResult = PageSetupGuard.Execute("t", "s", "Sheet1",
                "A1", "page.fit", false,
                new List<PageSetupSpec> { null });
        }
        catch (Exception ex)
        {
            Check(false, "db1937 guard: null spec does not throw",
                ex.GetType().Name);
            nullResult = true;
        }
        Check(!nullResult, "db1937 guard: null spec fails closed");
    }

    private static void PlannerParity()
    {
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationNumber(
                "Sheet1", "A5:A204", false, 0m, 10000000000000000m)),
            "db1937 planner: DV max past capability bound refused");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationNumber(
                "Sheet1", "A5:A204", true, -10000000000000000m, 0m)),
            "db1937 planner: DV min past capability bound refused");
        Check(!Throws(() => ExcelAnalysisPlanner.DataValidationNumber(
                "Sheet1", "A5:A204", false, 0m, 1000000000000000m)),
            "db1937 planner: DV bound at capability limit kept");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "Sheet1", "A5:A204",
                new List<string> { "+5", "x" })),
            "db1937 planner: DV first choice + refused like capability");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "Sheet1", "A5:A204",
                new List<string> { "@SUM(A1)", "x" })),
            "db1937 planner: DV first choice @ refused like capability");
        Check(Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "Sheet1", "A5:A204",
                new List<string> { "a|b", "x" })),
            "db1937 planner: DV choice with pipe refused like capability");
        Check(!Throws(() => ExcelAnalysisPlanner.DataValidationList(
                "Sheet1", "A5:A204",
                new List<string> { "افغانی", "دالر" })),
            "db1937 planner: currency choices kept");
        // CF threshold already bounded; colour/op canonical.
        var plan = ExcelAnalysisPlanner.ConditionalFormat(
            "Sheet1", "A4:B204", new List<string> { "نام", "مبلغ" },
            "مبلغ", "GREATERTHAN", 100m, "#ffc7ce");
        Eq("greaterThan", plan.Arg("operator"),
            "db1937 planner: CF operator canonical");
        Eq("#FFC7CE", plan.Arg("fillColor"),
            "db1937 planner: CF colour canonical");
    }

    private static void PartialPageArgs()
    {
        Func<string, JObject, bool> ok = (id, args) =>
        {
            try
            {
                ExcelCapabilityPlan.ValidateFeatureArgs(id, args);
                return true;
            }
            catch (ArgumentException) { return false; }
        };
        Check(!ok("page.header_footer", new JObject()),
            "db1937 page: empty header_footer refused, clears nothing");
        Check(ok("page.header_footer",
                new JObject { ["header"] = "Report" }),
            "db1937 page: header-only kept");
        Check(!ok("page.margins", new JObject()),
            "db1937 page: empty margins refused, resets nothing");
        Check(ok("page.margins", new JObject { ["top"] = 72 }),
            "db1937 page: top-only margin kept");
        Check(!ok("page.center", new JObject()),
            "db1937 page: empty center refused");
        Check(ok("page.center",
                new JObject { ["horizontal"] = true }),
            "db1937 page: horizontal-only center kept");
        Check(!ok("page.header_footer",
                new JObject { ["header"] = null, ["footer"] = null }),
            "db1937 page: null header/footer refused");
    }

    private static void RuleIdentity()
    {
        // String literals keep their spaces/case: "a b" is not "ab".
        Check(ExcelCapabilityPlan.NormRuleFormula("=$A5=\"a b\"") !=
              ExcelCapabilityPlan.NormRuleFormula("=$A5=\"ab\""),
            "db1937 cf identity: literal space matters");
        Check(ExcelCapabilityPlan.NormRuleFormula("= $A5 = \"x\" ") ==
              ExcelCapabilityPlan.NormRuleFormula("=$A5=\"x\""),
            "db1937 cf identity: code spaces ignored");
        // Excel normalises numeric formula1 on read-back.
        Eq(ExcelCapabilityPlan.NormRuleFormula("0.0000001"),
           ExcelCapabilityPlan.NormRuleFormula("1E-07"),
           "db1937 cf identity: 1E-07 == 0.0000001");
        Eq(ExcelCapabilityPlan.NormRuleFormula("1"),
           ExcelCapabilityPlan.NormRuleFormula("1.0"),
           "db1937 cf identity: 1 == 1.0");
        Check(ExcelCapabilityPlan.NormRuleFormula("==1") !=
              ExcelCapabilityPlan.NormRuleFormula("=1"),
            "db1937 cf identity: only one leading = stripped");
        Eq(ExcelCapabilityPlan.NormRuleFormula("=and($A5>0)"),
           ExcelCapabilityPlan.NormRuleFormula("=AND($A5>0)"),
           "db1937 cf identity: function case ignored");
    }

    private static void RowPlanBounds()
    {
        var design = new JObject
        {
            ["language"] = "en",
            ["notes"] = new JObject
            {
                ["text"] = "Note", ["row"] = 1048576
            }
        };
        var plan = DesignSystem.ResolveExcelRows(design,
            int.MaxValue, int.MaxValue, new DateTime(2026, 12, 26));
        Check(plan.NotesText == null,
            "db1937 rows: int-extreme header/data writes no notes");
        var normal = DesignSystem.ResolveExcelRows(new JObject
        {
            ["language"] = "en",
            ["notes"] = new JObject
            {
                ["text"] = "Note", ["row"] = 210
            }
        }, 4, 200, new DateTime(2026, 12, 26));
        Eq("Note", normal.NotesText, "db1937 rows: normal notes kept");
        Eq(210, normal.NotesRowNumber, "db1937 rows: normal notes row");
    }
}
