using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;

// db2037d26: CF extremes / print_titles whole-row / page defaults /
// Word+PPT print. Print titles rejected the natural whole-row/column
// forms ($1:$2, A:B) at preview while Apply accepted them, and let a
// 10,000-row title span through. Empty page.* arguments silently
// reset orientation/fit/scale/order (and Word margins/size/columns,
// PPT slide size) to defaults. CF thresholds were formatted with
// default G (15 significant digits), so the applied rule differed
// from the approved value, and sub-Excel-minimum thresholds passed.
// An explicit PageSetup group with zero specs reported success.
internal static class BughuntDb2037d26Tests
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
        PrintTitles(); PageDefaults(); CfExtremes(); GuardEmpty();
        HostPageArgs();
    }

    private static bool FeatureOk(string id, JObject args)
    {
        try { ExcelCapabilityPlan.ValidateFeatureArgs(id, args); return true; }
        catch (ArgumentException) { return false; }
    }

    private static bool CatalogOk(string id, JObject args)
    {
        try { ExcelCapabilityPlan.Validate(id, args); return true; }
        catch (ArgumentException) { return false; }
    }

    private static void PrintTitles()
    {
        Func<string, string, bool> ok = (id, address) => FeatureOk(id,
            new JObject { ["sheet"] = "Data", ["address"] = address });
        // Natural whole-row / whole-column forms (what Excel itself
        // shows in Page Setup) must preview like they apply.
        Check(ok("print_titles.rows", "$1:$2"),
            "db2037 titles: $1:$2 rows kept");
        Check(ok("print_titles.rows", "1:2"),
            "db2037 titles: 1:2 rows kept");
        Check(ok("print_titles.rows", "$4:$4"),
            "db2037 titles: single title row kept");
        Check(ok("print_titles.columns", "$A:$B"),
            "db2037 titles: $A:$B columns kept");
        Check(ok("print_titles.columns", "A:B"),
            "db2037 titles: A:B columns kept");
        Check(ok("print_titles.rows", "A1:C2"),
            "db2037 titles: cell range rows kept");
        Check(ok("print_titles.columns", "A1:B9"),
            "db2037 titles: cell range columns kept");
        // Mismatched axis: rows capability given columns and reverse
        // silently became the other axis via EntireRow/EntireColumn
        // on a 1-row/1-column range, or nonsense spans.
        Check(!ok("print_titles.rows", "$A:$B"),
            "db2037 titles: columns refused for rows");
        Check(!ok("print_titles.columns", "$1:$2"),
            "db2037 titles: rows refused for columns");
        Check(!ok("print_titles.rows", "$2:$1"),
            "db2037 titles: reversed rows refused");
        Check(!ok("print_titles.columns", "$B:$A"),
            "db2037 titles: reversed columns refused");
        Check(!ok("print_titles.rows", "$0:$1"),
            "db2037 titles: row 0 refused");
        Check(!ok("print_titles.rows", "$1048577:$1048577"),
            "db2037 titles: row past grid refused");
        Check(!ok("print_titles.columns", "$XFE:$XFE"),
            "db2037 titles: column past grid refused");
        // Span cap: 10,000 repeated title rows/columns is a broken
        // printout, not a title.
        Check(!ok("print_titles.rows", "A1:A10000"),
            "db2037 titles: 10000 title rows refused");
        Check(!ok("print_titles.rows", "$1:$1000"),
            "db2037 titles: 1000 title rows refused");
        Check(!ok("print_titles.columns", "$A:$ZZ"),
            "db2037 titles: 702 title columns refused");
        Check(ok("print_titles.rows", "$1:$100"),
            "db2037 titles: 100 title rows kept");
        Check(!ok("print_titles.rows", "Sheet2!$1:$2"),
            "db2037 titles: sheet qualifier refused");
        Check(!ok("print_titles.rows", ""),
            "db2037 titles: empty address refused");
        // Design repeatRows: same span class.
        Func<string, bool> designOk = rows =>
        {
            try
            {
                DesignSystem.ValidatePrintDesign(
                    new JObject { ["repeatRows"] = rows });
                return true;
            }
            catch (ArgumentException) { return false; }
        };
        Check(designOk("$4:$4"), "db2037 design: repeat row kept");
        Check(!designOk("$1:$1048576"),
            "db2037 design: whole-sheet repeat rows refused");
        Check(!designOk("$1:$1000"),
            "db2037 design: 1000 repeat rows refused");
        Check(designOk("$1:$100"),
            "db2037 design: 100 repeat rows kept");
    }

    private static void PageDefaults()
    {
        // Empty page.* must not reset existing setup to defaults.
        Check(!FeatureOk("page.orientation", new JObject()),
            "db2037 page: empty orientation refused, no portrait reset");
        Check(FeatureOk("page.orientation",
                new JObject { ["orientation"] = "landscape" }),
            "db2037 page: explicit orientation kept");
        Check(!FeatureOk("page.fit", new JObject()),
            "db2037 page: empty fit refused, no 1x0 reset");
        Check(FeatureOk("page.fit",
                new JObject { ["pagesWide"] = 1, ["pagesTall"] = 0 }),
            "db2037 page: explicit fit kept");
        Check(FeatureOk("page.fit", new JObject { ["pagesWide"] = 2 }),
            "db2037 page: wide-only fit kept (tall untouched)");
        Check(FeatureOk("page.fit", new JObject { ["pagesTall"] = 3 }),
            "db2037 page: tall-only fit kept (wide untouched)");
        Check(!CatalogOk("page.scale", new JObject()),
            "db2037 page: empty scale refused, no 100% reset");
        Check(CatalogOk("page.scale", new JObject { ["percent"] = 85 }),
            "db2037 page: explicit scale kept");
        Check(!CatalogOk("page.order", new JObject()),
            "db2037 page: empty order refused, no downThenOver reset");
        Check(CatalogOk("page.order",
                new JObject { ["order"] = "overThenDown" }),
            "db2037 page: explicit order kept");
        Check(!FeatureOk("page.orientation",
                new JObject { ["orientation"] = null }),
            "db2037 page: null orientation refused");
        Check(!CatalogOk("page.scale",
                new JObject { ["percent"] = null }),
            "db2037 page: null scale refused");
    }

    private static void HostPageArgs()
    {
        // Word/PowerPoint page setup: same no-silent-reset rule,
        // validated by the shared pure helper the appliers use.
        Func<string, string, JObject, bool> ok = (host, id, args) =>
        {
            try
            {
                ExcelCapabilityPlan.ValidateHostPageArgs(host, id, args);
                return true;
            }
            catch (ArgumentException) { return false; }
        };
        Check(!ok("word", "page.margins", new JObject()),
            "db2037 word: empty margins refused, no 72pt reset");
        Check(ok("word", "page.margins", new JObject { ["top"] = 36 }),
            "db2037 word: top-only margin kept");
        Check(!ok("word", "page.margins",
                new JObject { ["top"] = -5 }),
            "db2037 word: negative margin refused");
        Check(!ok("word", "page.size", new JObject()),
            "db2037 word: empty size refused, no Letter reset");
        Check(ok("word", "page.size", new JObject { ["width"] = 595 }),
            "db2037 word: width-only size kept");
        Check(!ok("word", "page.orientation", new JObject()),
            "db2037 word: empty orientation refused");
        Check(ok("word", "page.orientation",
                new JObject { ["orientation"] = "landscape" }),
            "db2037 word: explicit orientation kept");
        Check(!ok("word", "page.columns", new JObject()),
            "db2037 word: empty columns refused, no 1-column reset");
        Check(ok("word", "page.columns", new JObject { ["count"] = 2 }),
            "db2037 word: explicit columns kept");
        Check(!ok("word", "page.first_page_different", new JObject()),
            "db2037 word: empty first-page flag refused");
        Check(ok("word", "page.first_page_different",
                new JObject { ["enabled"] = false }),
            "db2037 word: explicit first-page flag kept");
        Check(!ok("word", "page.odd_even_headers", new JObject()),
            "db2037 word: empty odd/even flag refused");
        Check(!ok("powerpoint", "presentation.size", new JObject()),
            "db2037 ppt: empty size refused, no 960x540 reset");
        Check(ok("powerpoint", "presentation.size",
                new JObject { ["width"] = 1280 }),
            "db2037 ppt: width-only size kept");
        // The helper reports exactly which keys to apply.
        var keys = ExcelCapabilityPlan.ValidateHostPageArgs(
            "word", "page.margins", new JObject { ["left"] = 54 });
        Eq(1, keys.Count, "db2037 word: one margin key to apply");
        Eq("left", keys.Count > 0 ? keys[0] : "(none)",
            "db2037 word: left margin key reported");
    }

    private static void CfExtremes()
    {
        // Threshold text must round-trip the approved double exactly
        // (default G keeps only 15 significant digits).
        double precise = 0.12345678901234567;
        string text = ExcelCapabilityPlan.CfThreshold(precise);
        Eq(precise, double.Parse(text,
                System.Globalization.CultureInfo.InvariantCulture),
            "db2037 cf: threshold round-trips exactly");
        Eq("0", ExcelCapabilityPlan.CfThreshold(-0.0),
            "db2037 cf: -0 canonicalises to 0");
        Eq(ExcelCapabilityPlan.NormRuleFormula("0"),
           ExcelCapabilityPlan.NormRuleFormula("-0"),
            "db2037 cf identity: -0 == 0");
        // Below Excel's smallest positive number the rule formula
        // cannot hold the threshold; refuse instead of silently
        // landing on 0 / a COM error after confirmation.
        Check(!FeatureOk("conditional.cell_value", new JObject
            {
                ["address"] = "A1:B9", ["operator"] = "greaterThan",
                ["minOrValue"] = 1e-320
            }),
            "db2037 cf: sub-Excel-minimum threshold refused");
        Check(FeatureOk("conditional.cell_value", new JObject
            {
                ["address"] = "A1:B9", ["operator"] = "greaterThan",
                ["minOrValue"] = 1e-300
            }),
            "db2037 cf: 1e-300 threshold kept");
        Check(FeatureOk("conditional.cell_value", new JObject
            {
                ["address"] = "A1:B9", ["operator"] = "equal",
                ["minOrValue"] = 0
            }),
            "db2037 cf: zero threshold kept");
        Check(!CatalogOk("conditional.between", new JObject
            {
                ["address"] = "A1:B9", ["min"] = -1e-320, ["max"] = 5
            }),
            "db2037 cf: between sub-minimum bound refused");
        Check(CatalogOk("conditional.between", new JObject
            {
                ["address"] = "A1:B9", ["min"] = 1e15, ["max"] = 1e15
            }),
            "db2037 cf: between at 1e15 kept");
        // Colour scale with every stop the same colour shows
        // nothing; that is a forgotten-argument shape, not a scale.
        Check(!CatalogOk("conditional.color_scale", new JObject
            {
                ["address"] = "A1:B9", ["minColor"] = "#FF0000",
                ["maxColor"] = "#ff0000"
            }),
            "db2037 cf: identical scale ends refused");
        Check(CatalogOk("conditional.color_scale", new JObject
            {
                ["address"] = "A1:B9", ["minColor"] = "#FF0000",
                ["maxColor"] = "#00FF00"
            }),
            "db2037 cf: distinct scale ends kept");
        // Top-10 rank beyond the range highlights everything and
        // previews as a selective rule.
        Check(!CatalogOk("conditional.top10", new JObject
            {
                ["address"] = "A1:A5", ["rank"] = 10
            }),
            "db2037 cf: top10 rank past range refused");
        Check(CatalogOk("conditional.top10", new JObject
            {
                ["address"] = "A1:A5", ["rank"] = 5
            }),
            "db2037 cf: top10 rank == range kept");
        Check(CatalogOk("conditional.top10", new JObject
            {
                ["address"] = "A1:A5", ["rank"] = 50,
                ["percent"] = true
            }),
            "db2037 cf: top10 percent rank kept");
    }

    private static void GuardEmpty()
    {
        bool threw = false;
        try
        {
            PageSetupGuard.Execute("execute_office_capability",
                "page_setup", "Sheet1", "unknown",
                "page.header_footer_sides", true,
                new List<PageSetupSpec>());
        }
        catch (InvalidOperationException) { threw = true; }
        Check(threw,
            "db2037 guard: explicit empty spec group fails, not false success");
        bool cosmetic = PageSetupGuard.Execute("build_database",
            "db-lists", "Sheet1", "unknown", null, false,
            new List<PageSetupSpec>());
        Check(cosmetic,
            "db2037 guard: cosmetic empty group still warning-continues");
    }
}
