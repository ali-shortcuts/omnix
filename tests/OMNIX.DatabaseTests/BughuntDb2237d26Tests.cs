using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;

// db2237d26: page.numbers firstPage arg, CF font/border/pattern/
// number-format identity for the fill-only kinds, Word/PowerPoint
// catalog defaults vs applied. Page numbers always showed on the
// first page (Add hardcoded FirstPage=true, no way to suppress a
// title page); a between/top10/duplicates rule with the same fill
// but bold red font, borders, a patterned fill or a number format
// was called "already applied"; several Word/PPT defaults (2x2
// table, nextPage section, blank slide appended at end, caption
// below, animation after-previous) were applied but undocumented.
internal static class BughuntDb2237d26Tests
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
        FirstPage(); CfFormatIdentity(); CatalogDefaults();
    }

    private static bool HostOk(string host, string id, JObject args)
    {
        try { return ExcelCapabilityPlan.ValidateHostArgs(host, id, args); }
        catch (ArgumentException) { return false; }
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "Tools", "Tools.cs")))
                break;
            cwd = Path.GetDirectoryName(cwd);
        }
        string path = cwd ?? Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private static void FirstPage()
    {
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["firstPage"] = false }),
            "db2237 numbers: firstPage=false kept");
        Check(HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["firstPage"] = true, ["restart"] = true,
                    ["startAt"] = 1, ["format"] = "romanLower" }),
            "db2237 numbers: firstPage with restart/format kept");
        Check(!HostOk("word", "page.numbers",
                new JObject { ["alignment"] = "center",
                    ["firstPage"] = "no" }),
            "db2237 numbers: non-bool firstPage refused");
        // Footer stories: suppressing the first page must drop the
        // separate first-page footer story, or its number still
        // shows; unnamed/true keeps every story in use.
        Eq("primary,first,even",
            ExcelCapabilityPlan.PageNumberFooterKinds(true, true, null),
            "db2237 numbers: unnamed firstPage keeps all stories");
        Eq("primary,first,even",
            ExcelCapabilityPlan.PageNumberFooterKinds(true, true, true),
            "db2237 numbers: firstPage=true keeps all stories");
        Eq("primary,even",
            ExcelCapabilityPlan.PageNumberFooterKinds(true, true, false),
            "db2237 numbers: firstPage=false drops first story");
        Eq("primary",
            ExcelCapabilityPlan.PageNumberFooterKinds(true, false, false),
            "db2237 numbers: firstPage=false, no even story");
        Eq("primary,even",
            ExcelCapabilityPlan.PageNumberFooterKinds(false, true, false),
            "db2237 numbers: firstPage=false without different-first");
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        Check(ext.Contains("numbers.ShowFirstPageNumber"),
            "db2237 numbers: applier sets ShowFirstPage");
        Check(!ext.Contains("numbers.Add(want,true)"),
            "db2237 numbers: Add no longer hardcodes first page");
    }

    // Wanted plain format: solid pattern, no theme/tint, no font
    // particle, no number format, no border on any of 8 edges.
    private static string Plain()
    {
        return ExcelCapabilityPlan.CfWantedFormatSignature();
    }

    private static string Fmt(int pattern, int iTheme, double iTint,
        string font, double size, int fColor, int fTheme, double fTint,
        bool? bold, bool? italic, int underline, bool? strike,
        bool? sup, bool? sub, string numFmt, int[] borders)
    {
        return ExcelCapabilityPlan.CfFormatSignature(pattern, iTheme,
            iTint, font, size, fColor, fTheme, fTint, bold, italic,
            underline, strike, sup, sub, numFmt, borders);
    }

    private static string PlainLike()
    {
        return Fmt(1, -1, 0, "", 0, -1, -1, 0, null, null, 0, null,
            null, null, "", new int[8]);
    }

    private static void CfFormatIdentity()
    {
        Eq(Plain(), PlainLike(),
            "db2237 cf format: plain rule matches wanted");
        // Visually-plain spellings Excel may read back must not
        // split identity (else every re-apply duplicates).
        Eq(Plain(), Fmt(-4105, -1, 0, null, 0, -1, -1, 0, false,
                false, -4142, false, false, false, "General",
                new[] { -4142, -4142, -4142, -4142, -4142, -4142,
                    -4142, -4142 }),
            "db2237 cf format: automatic/none/General spellings plain");
        Check(Plain() != Fmt(18, -1, 0, "", 0, -1, -1, 0, null, null,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: patterned fill differs");
        Check(Plain() != Fmt(1, 5, 0.4, "", 0, -1, -1, 0, null, null,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: theme/tint fill differs");
        Check(Plain() != Fmt(1, -1, 0, "Calibri", 0, -1, -1, 0, null,
                null, 0, null, null, null, "", new int[8]),
            "db2237 cf format: font name differs");
        Check(Plain() != Fmt(1, -1, 0, "", 14, -1, -1, 0, null, null,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: font size differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, 255, -1, 0, null, null,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: font colour differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, 9, 0, null, null,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: font theme colour differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, true, null,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: bold differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null, true,
                0, null, null, null, "", new int[8]),
            "db2237 cf format: italic differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null, null,
                2, null, null, null, "", new int[8]),
            "db2237 cf format: underline differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null, null,
                0, true, null, null, "", new int[8]),
            "db2237 cf format: strikethrough differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null, null,
                0, null, true, null, "", new int[8]),
            "db2237 cf format: superscript differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null, null,
                0, null, null, true, "", new int[8]),
            "db2237 cf format: subscript differs");
        Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null, null,
                0, null, null, null, "0.00", new int[8]),
            "db2237 cf format: number format differs");
        for (int i = 0; i < 8; i++)
        {
            int[] borders = new int[8];
            borders[i] = 1; // xlContinuous
            Check(Plain() != Fmt(1, -1, 0, "", 0, -1, -1, 0, null,
                    null, 0, null, null, null, "", borders),
                "db2237 cf format: border edge " + i + " differs");
        }
        string excel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        Check(excel.Contains("CfWantedFormatSignature"),
            "db2237 cf format: identity check uses wanted format");
    }

    private static void CatalogDefaults()
    {
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string ext = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExtensions.cs");
        // Applied defaults must be the documented ones.
        Check(engine.Contains("defaults rows=2,columns=2"),
            "db2237 catalog: Word table.insert 2x2 documented");
        Check(engine.Contains("type=nextPage|continuous|evenPage|oddPage (default nextPage)"),
            "db2237 catalog: break.section default documented");
        Check(engine.Contains("position=after|before (default after)"),
            "db2237 catalog: Word table row/column default documented");
        Check(engine.Contains("layout=blank|title|text (defaults: appended at end, blank)"),
            "db2237 catalog: slide.add defaults documented");
        Check(engine.Contains("after-previous"),
            "db2237 catalog: animation.fade trigger documented");
        Check(ext.Contains("firstPage=true|false"),
            "db2237 catalog: page.numbers firstPage documented");
        Check(ext.Contains("restart=true|false,startAt,format=arabic|romanUpper|romanLower|letterUpper|letterLower"),
            "db2237 catalog: page.numbers restart/format documented");
        Check(ext.Contains("below the selection"),
            "db2237 catalog: caption position documented");
        Check(ext.Contains("title(optional),tag(optional)"),
            "db2237 catalog: content control title/tag optional");
        Check(ext.Contains("appended at the end"),
            "db2237 catalog: PPT table row/column append documented");
    }
}
