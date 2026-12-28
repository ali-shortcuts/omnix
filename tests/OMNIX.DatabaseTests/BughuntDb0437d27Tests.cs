using System;
using System.IO;
using OMNIX.Core.Context;

// db0437d27 (2026-12-27 04:37 Kabul, database lane). Backlog
// from db0407d27: (1) CF Font.ColorIndex / custom icon-set
// fidelity in hash/journal; (2) PivotCache/CalculatedFields
// fidelity; (3) PPT Font2 runs; (4) Word header/footer
// rich-run signing.
internal static class BughuntDb0437d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;

        // (1a) CF ColorIndex (pure): Font/Interior RGB was
        // signed, but a palette-indexed colour (ColorIndex 3)
        // and the same RGB spelled directly collided; if the
        // workbook palette later changed they would diverge,
        // yet the sheet hash (journal Reject guard) saw no
        // edit. Automatic (-4105) / none (-4142) spellings of
        // "no colour" must normalize plain.
        string plain = ExcelCapabilityPlan.CfColorIndexSignature(
            -4105, -4142, -4142, new int[8]);
        eq(plain, ExcelCapabilityPlan.CfColorIndexSignature(
            -1, -4105, -4105, new[] { -4105, -4142, -1, 0,
                -4105, -4142, -1, 0 }),
            "db0437 cf-index: automatic/none normalize plain");
        Check(plain != ExcelCapabilityPlan.CfColorIndexSignature(
                3, -4142, -4142, new int[8]),
            "db0437 cf-index: font palette index splits");
        Check(plain != ExcelCapabilityPlan.CfColorIndexSignature(
                -4105, 3, -4142, new int[8]),
            "db0437 cf-index: interior palette index splits");
        Check(plain != ExcelCapabilityPlan.CfColorIndexSignature(
                -4105, -4142, 3, new int[8]),
            "db0437 cf-index: pattern palette index splits");
        Check(plain != ExcelCapabilityPlan.CfColorIndexSignature(
                -4105, -4142, -4142,
                new[] { 3, 0, 0, 0, 0, 0, 0, 0 }),
            "db0437 cf-index: border palette index splits");

        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int hashAt = excel.IndexOf(
            "public static string SheetContentHash",
            StringComparison.Ordinal);
        string hash = hashAt < 0 ? "" : excel.Substring(hashAt);
        Check(hash.Length > 0, "db0437 hash: SheetContentHash found");
        int cfAt = excel.IndexOf(
            "private static string CfRuleHashLine",
            StringComparison.Ordinal);
        string cf = cfAt < 0 ? "" : excel.Substring(cfAt,
            Math.Min(16000, excel.Length - cfAt));
        Check(cf.Contains("CfColorIndexHash"),
            "db0437 cf-index: hash line signs colour indexes");
        string capExcel = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityExcel.cs");
        foreach (string particle in new[]
        {
            "font.ColorIndex", "interior.ColorIndex",
            "interior.PatternColorIndex", "edge.ColorIndex"
        })
            Check(capExcel.Contains(particle),
                "db0437 cf-index: reads " + particle);

        // (1b) Custom icon set: per-criterion icons already
        // split a custom set; the criteria/icon counts
        // themselves were not in the hash line, so a set whose
        // enumeration shortened (icon band removed) relied on
        // array length alone. Sign both counts explicitly.
        string customA = ExcelCapabilityPlan.CfIconSetSignature(
            -1, false, false, new[] { 0, 0 }, new[] { 7, 7 },
            new[] { 67.0, 33.0 }, false, new[] { 1, 2, 3 },
            false);
        Check(customA != ExcelCapabilityPlan.CfIconSetSignature(
                -1, false, false, new[] { 0, 0 }, new[] { 7, 7 },
                new[] { 67.0, 33.0 }, false, new[] { 1, 2, -1 },
                false),
            "db0437 cf-icons: custom blanked band splits");
        Check(cf.Contains("ic.IconCriteria.Count"),
            "db0437 cf-icons: hash signs criteria count");
        Check(cf.Contains("ic.IconSet.Count"),
            "db0437 cf-icons: hash signs icon-set count");

        // (2) PivotCache/CalculatedFields: only CacheIndex was
        // hashed. Repointing the cache (source/command/
        // connection), changing refresh/save behaviour, or
        // editing a calculated field/item formula kept the
        // sheet hash and Reject deleted the user's pivot.
        foreach (string particle in new[]
        {
            "pivot.PivotCache()", "pivotCache.SourceType",
            "pivotCache.SourceData", "pivotCache.CommandText",
            "pivotCache.CommandType", "pivotCache.Connection",
            "pivotCache.RefreshPeriod", "pivotCache.SaveData",
            "pivotCache.EnableRefresh", "pivotCache.BackgroundQuery",
            "pivotCache.MissingItemsLimit", "pivotCache.OptimizeMemory",
            "pivotCache.UpgradeOnRefresh", "pivotCache.OLAP",
            "pivot.CalculatedFields()",
            "calcField.Formula", "calcField.StandardFormula",
            "calcField.IsCalculated",
            "field.CalculatedItems()",
            "calcItem.Formula", "calcItem.StandardFormula"
        })
            Check(hash.Contains(particle),
                "db0437 pivot: hashes " + particle);

        // (3) PPT Font2 runs: the run fingerprint read legacy
        // Font only. All-caps/small-caps, strike/double-strike,
        // kerning/spacing, underline style/colour, highlight,
        // glow/reflection and word-art live on Font2
        // (TextFrame2), so applying them kept the slide hash
        // and Reject deleted the edited slide.
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int shapeAt = ppt.IndexOf(
            "private static bool AppendShapeFingerprint",
            StringComparison.Ordinal);
        string shape = shapeAt < 0 ? "" : ppt.Substring(shapeAt,
            Math.Min(70000, ppt.Length - shapeAt));
        Check(shape.Contains("TextFrame2.TextRange.Characters"),
            "db0437 ppt: Font2 read per run span");
        foreach (string particle in new[]
        {
            "font2.Allcaps", "font2.Smallcaps", "font2.Caps",
            "font2.Strike", "font2.DoubleStrikeThrough",
            "font2.Kerning", "font2.Spacing",
            "font2.UnderlineStyle", "font2.UnderlineColor.RGB",
            "font2.Highlight.RGB", "font2.Glow.Radius",
            "font2.Glow.Color.RGB", "font2.Reflection.Type",
            "font2.WordArtFormat", "font2.Equalize"
        })
            Check(shape.Contains(particle),
                "db0437 ppt: hashes " + particle);

        // Fresh PPT: table-cell text signed only the aggregate
        // cell font, so moving bold/colour from one word to
        // another inside a cell (mixed before and after) kept
        // the slide hash. Sign cell runs + Font2 like shape
        // runs, incomplete coverage fails closed.
        // db0507d27: cell runs now share the full
        // AppendTextRunsFingerprint helper with shape runs
        // (stronger: paragraph/bullet particles too), so the
        // particles below name the helper's reads instead of
        // the old inline cell loop.
        foreach (string particle in new[]
        {
            "AppendTextRunsFingerprint", "range.Runs",
            "font2.Allcaps", "font2.Strike",
            "covered < text.Length"
        })
            Check(shape.Contains(particle),
                "db0437 ppt-cell: hashes " + particle);

        // (4) Word header/footer rich runs: the snapshot
        // blocker checked only the aggregate font
        // (size/bold/italic/name/colour/alignment). Underlining
        // or highlighting one word, superscript, all-caps etc.
        // could read uniform in aggregate, so the header was
        // claimed journal-reversible and Reject flattened the
        // user's rich formatting. Sign per-character runs and
        // block on more than one distinct run (cap fail-closed).
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        int blockerAt = engine.IndexOf(
            "public static string HeaderFooterSnapshotBlocker",
            StringComparison.Ordinal);
        string blocker = blockerAt < 0 ? "" :
            engine.Substring(blockerAt,
                Math.Min(12000, engine.Length - blockerAt));
        Check(blocker.Contains("HeaderFooterRichRunBlocker"),
            "db0437 word-hf: rich-run blocker consulted");
        Check(engine.Contains("range.Characters"),
            "db0437 word-hf: characters enumerated");
        foreach (string particle in new[]
        {
            "font.Underline", "character.HighlightColorIndex",
            "font.Superscript", "font.Subscript",
            "font.Strikethrough", "font.AllCaps",
            "font.SmallCaps", "font.Hidden",
            "font.DoubleStrikeThrough", "font.ItalicBi",
            "font.NameAscii", "font.NameFarEast"
        })
            Check(engine.Contains(particle),
                "db0437 word-hf: signs " + particle);
        Check(engine.Contains("charCount > 20000"),
            "db0437 word-hf: rich-run cap fails closed");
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
        foreach (string part in parts)
            path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }
}
