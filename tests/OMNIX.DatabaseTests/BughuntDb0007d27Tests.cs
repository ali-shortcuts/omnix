using System;
using System.IO;
using OMNIX.Core.Context;

// db0007d27: icon-set per-criterion custom icons, ExcelHostAdapter
// CF hash particles, Engine/Media catalog defaults. A customised
// icon set (xlCustomSet) collided with every other custom set in
// identity and was invisible to the sheet hash; the hash also
// nulled on any colour-scale/data-bar/icon/top10/unique/
// above-average rule and missed most FormatCondition particles
// (text/date operator, font beyond bold/colour, border colour/
// weight, pattern colour, number format), so Reject could delete
// user CF work unguarded; Engine/Media catalog entries hid the
// defaults their appliers actually use.
internal static class BughuntDb0007d27Tests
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
        IconCustom(); CfHashParticles(); CatalogDefaults();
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

    private static string Icons(int setId, int[] icons)
    {
        return ExcelCapabilityPlan.CfIconSetSignature(setId, false,
            false, new[] { 3, 3 }, new[] { 7, 7 },
            new[] { 67.0, 33.0 }, false, icons);
    }

    private static void IconCustom()
    {
        // Wanted defaults per set (XlIcon values, criteria 1..3
        // incl. the else-branch icon).
        Eq("1,2,3", string.Join(",",
                ExcelCapabilityPlan.CfIconSetWantedIcons("arrows")),
            "db0007 icons: arrows wanted icons");
        Eq("10,11,12", string.Join(",",
                ExcelCapabilityPlan.CfIconSetWantedIcons("traffic")),
            "db0007 icons: traffic wanted icons");
        Eq("19,20,21", string.Join(",",
                ExcelCapabilityPlan.CfIconSetWantedIcons("symbols")),
            "db0007 icons: symbols wanted icons");
        Eq("7,8,9", string.Join(",",
                ExcelCapabilityPlan.CfIconSetWantedIcons("flags")),
            "db0007 icons: flags wanted icons");
        // Non-custom set: icons are the set defaults by definition
        // (setting one flips the set to xlCustomSet), so however
        // Excel spells the read-back, identity matches wanted.
        Eq(Icons(1, new[] { 1, 2, 3 }), Icons(1, new[] { -1, -1, -1 }),
            "db0007 icons: plain set read-back spelling matches");
        Eq(Icons(1, new[] { 1, 2, 3 }), Icons(1, null),
            "db0007 icons: plain set without icons matches");
        // Custom sets split per criterion, incl. else-branch and
        // NoCellIcon; a custom set never equals the plain set even
        // with the plain icons.
        Check(Icons(-1, new[] { 1, 2, 3 }) !=
              Icons(-1, new[] { 7, 2, 3 }),
            "db0007 icons: custom first icon differs");
        Check(Icons(-1, new[] { 1, 2, 3 }) !=
              Icons(-1, new[] { 1, 2, -1 }),
            "db0007 icons: custom else icon differs");
        Check(Icons(-1, new[] { 1, 2, 3 }) !=
              Icons(1, new[] { 1, 2, 3 }),
            "db0007 icons: custom set is not the plain set");
        string excel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        Check(excel.Contains("c.Icon") &&
              excel.Contains("CfIconSetWantedIcons"),
            "db0007 icons: live icons read, wanted icons passed");
    }

    private static void CfHashParticles()
    {
        // Border colour/weight/theme split; no-border spellings
        // and invisible stored colours normalize to plain.
        string plain = ExcelCapabilityPlan.CfWantedBorderSignature();
        Eq(plain, ExcelCapabilityPlan.CfBorderSignature(
                new int[8], new int[8], new int[8],
                new double[8], new int[8]),
            "db0007 cf border: plain matches wanted");
        int[] styles = new int[8]; styles[0] = 1;
        int[] colors = new int[8]; colors[0] = 255;
        int[] themes = new int[8];
        for (int i = 0; i < 8; i++) themes[i] = -1;
        int[] weights = new int[8]; weights[0] = 2;
        string red = ExcelCapabilityPlan.CfBorderSignature(styles,
            colors, themes, new double[8], weights);
        Check(red != plain, "db0007 cf border: red border differs");
        colors[0] = 16711680;
        Check(red != ExcelCapabilityPlan.CfBorderSignature(styles,
                colors, themes, new double[8], weights),
            "db0007 cf border: border colour differs");
        colors[0] = 255; weights[0] = 4;
        Check(red != ExcelCapabilityPlan.CfBorderSignature(styles,
                colors, themes, new double[8], weights),
            "db0007 cf border: border weight differs");
        weights[0] = 2; themes[0] = 5;
        Check(red != ExcelCapabilityPlan.CfBorderSignature(styles,
                colors, themes, new double[8], weights),
            "db0007 cf border: border theme differs");
        // Pattern colour splits; solid/automatic pattern colour
        // is invisible and normalizes plain.
        string solid = ExcelCapabilityPlan.CfWantedPatternSignature();
        Eq(solid, ExcelCapabilityPlan.CfPatternSignature(
                1, 255, -1, 0),
            "db0007 cf pattern: solid pattern colour invisible");
        Eq(solid, ExcelCapabilityPlan.CfPatternSignature(
                -4105, 255, 4, 0.5),
            "db0007 cf pattern: automatic pattern is plain");
        Check(solid != ExcelCapabilityPlan.CfPatternSignature(
                -4124, 255, -1, 0),
            "db0007 cf pattern: patterned fill differs");
        Check(ExcelCapabilityPlan.CfPatternSignature(
                -4124, 255, -1, 0) !=
              ExcelCapabilityPlan.CfPatternSignature(
                -4124, 16711680, -1, 0),
            "db0007 cf pattern: pattern colour differs");
        // Hash fingerprints every CF kind + type particles, and
        // identity checks border/pattern too.
        string host = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        Check(host.Contains("Excel.ColorScale") &&
              host.Contains("Excel.Databar") &&
              host.Contains("Excel.IconSetCondition") &&
              host.Contains("Excel.Top10") &&
              host.Contains("Excel.UniqueValues") &&
              host.Contains("Excel.AboveAverage"),
            "db0007 cf hash: every rule kind fingerprinted");
        Check(host.Contains("TextOperator") &&
              host.Contains("DateOperator") &&
              host.Contains("NumStdDev") &&
              host.Contains("CfFormatOf") &&
              host.Contains("CfBorderSignatureOf") &&
              host.Contains("CfPatternSignatureOf"),
            "db0007 cf hash: type/format/border/pattern particles");
        Check(!host.Contains("unfingerprinted conditional format"),
            "db0007 cf hash: known kinds no longer null the hash");
        string excel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        Check(excel.Contains("CfWantedBorderSignature()") &&
              excel.Contains("CfWantedPatternSignature()"),
            "db0007 cf identity: border/pattern checked exact");
    }

    private static void CatalogDefaults()
    {
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        Check(engine.Contains("name(optional, default Sheet)"),
            "db0007 catalog: worksheet.add name default");
        Check(engine.Contains("rows=true,columns=true (defaults: both)"),
            "db0007 catalog: range.autofit defaults");
        Check(engine.Contains("field(default 1),criteria"),
            "db0007 catalog: filter.apply field default");
        Check(engine.Contains("keyColumn(default 1)"),
            "db0007 catalog: sort.range keyColumn default");
        Check(engine.Contains("type=column|bar|line|pie (default column)"),
            "db0007 catalog: chart.create type default");
        Check(engine.Contains("text(optional, defaults to the cell text)"),
            "db0007 catalog: hyperlink.add text default");
        Check(engine.Contains("name(optional),style=TableStyleMedium2"),
            "db0007 catalog: table.create name optional");
        string media = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityMedia.cs");
        Check(media.Contains("style(optional, default PivotStyleMedium9)"),
            "db0007 catalog: pivot.create style default");
        Check(media.Contains("grandTotals(optional, default true)"),
            "db0007 catalog: pivot.create grandTotals default");
        Check(media.Contains("type=line|column|winLoss (default line)"),
            "db0007 catalog: sparkline type default");
        Check(media.Contains("paper=a4|a3|a5|letter|legal|tabloid (default a4)"),
            "db0007 catalog: page.paper default");
        Check(media.Contains("type=column|bar|line|pie|area (default column)"),
            "db0007 catalog: chart.insert type default");
        Check(media.Contains("left(optional, default 50),top(optional, default 50)"),
            "db0007 catalog: ppt picture/chart position defaults");
        Check(media.Contains("width(optional, default 600),height(optional, default 350)"),
            "db0007 catalog: ppt chart size defaults");
        Check(media.Contains("type=none|fade|push|wipe|split|blinds|checkerboard|cover|dissolve (default fade),seconds(optional, duration unchanged when omitted)"),
            "db0007 catalog: transition.set defaults");
    }
}
