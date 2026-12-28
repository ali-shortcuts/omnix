using System;
using System.IO;

// db0407d27 (2026-12-27 04:07 Kabul, database lane). Backlog:
// (1) Word rich-run signing; (2) conditional-formatting
// particles; (3) PPT TextFrame2/3-D; (4) pivot
// AutoShow/AutoSort. Fresh: Word per-paragraph particles
// past paragraph 1, Excel slicer caches on the sheet,
// PPT line cap/join/arrowheads.
internal static class BughuntDb0407d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        int hashAt = excel.IndexOf(
            "public static string SheetContentHash",
            StringComparison.Ordinal);
        string hash = hashAt < 0 ? "" : excel.Substring(hashAt);
        Check(hash.Length > 0, "db0407 hash: SheetContentHash found");

        // (2) CF fill colour: CfFormatOf signs pattern/theme/
        // tint/font/borders but never Interior.Color, and the
        // hash line never added it (identity checks it
        // separately via InteriorOle). Recolouring a rule's
        // solid fill red->blue (both non-theme) kept the sheet
        // hash and Reject deleted the user's recoloured rule.
        int cfAt = excel.IndexOf(
            "private static string CfRuleHashLine",
            StringComparison.Ordinal);
        string cf = cfAt < 0 ? "" : excel.Substring(cfAt,
            Math.Min(12000, excel.Length - cfAt));
        Check(cf.Contains("fc.Interior.Color"),
            "db0407 cf: format-condition fill colour hashed");
        Check(cf.Contains("interior.Color"),
            "db0407 cf: top/unique/above fill colour hashed");

        // (4) Pivot AutoShow/AutoSort: orientation/position/
        // function/sort-type/hidden items were hashed, but a
        // top-10 AutoShow or a sort-by-values AutoSort field
        // was invisible, so Reject deleted the re-filtered
        // pivot. ShowDetail/layout-subtotal/new-items/
        // item-selection are the same class.
        foreach (string particle in new[]
        {
            "field.AutoShowCount", "field.AutoShowField",
            "field.AutoShowRange", "field.AutoShowType",
            "field.AutoSortField", "field.AutoSortOrder",
            "field.ShowDetail",
            "field.LayoutSubtotalLocation",
            "field.IncludeNewItemsInFilter",
            "field.EnableItemSelection"
        })
            Check(hash.Contains(particle),
                "db0407 pivot: hashes " + particle);

        // Fresh Excel: slicers/timelines anchored on the
        // created sheet live in workbook SlicerCaches, off
        // ws.Shapes' fingerprint class: adding/restyling a
        // slicer kept the hash and Reject deleted the sheet
        // (and the slicer) unguarded.
        foreach (string particle in new[]
        {
            "wb.SlicerCaches", "cache.Slicers",
            "slicer.Caption", "slicer.Style",
            "slicer.NumberOfColumns",
            "cache.VisibleSlicerItemsList"
        })
            Check(hash.Contains(particle),
                "db0407 slicer: hashes " + particle);

        // (1) Word rich runs: WordParaStateSignature reads the
        // aggregate range.Font, which reads mixed/undefined
        // when characters differ; moving bold from one word to
        // another stayed mixed-before/mixed-after and revert
        // clobbered the user's rich formatting. Runs must be
        // signed per character (coalesced), with an honest
        // cap that fails closed (null) past it. Paragraphs
        // past the first signed only alignment/reading-order/
        // outline: spacing/indents/keep flags on paragraph 2+
        // were invisible too.
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        int sigAt = word.IndexOf(
            "internal static string WordParaStateSignature",
            StringComparison.Ordinal);
        string sig = sigAt < 0 ? "" : word.Substring(sigAt,
            Math.Min(20000, word.Length - sigAt));
        Check(sig.Contains("WordRichRunSignature"),
            "db0407 word: rich-run helper signed");
        Check(word.Contains("range.Characters"),
            "db0407 word: characters enumerated");
        Check(word.Contains("charCount > 20000"),
            "db0407 word: rich-run cap fails closed");
        foreach (string particle in new[]
        {
            "each.Format.SpaceBefore",
            "each.Format.SpaceAfter",
            "each.Format.LeftIndent",
            "each.Format.RightIndent",
            "each.Format.FirstLineIndent",
            "each.Format.KeepWithNext",
            "each.Format.PageBreakBefore"
        })
            Check(sig.Contains(particle),
                "db0407 word: hashes " + particle);

        // (3) PPT TextFrame2/3-D: the shape fingerprint read
        // TextFrame (wrap/autosize/margins) but not
        // TextFrame2 columns/word-art/three-d text, nor the
        // shape's ThreeD bevel/extrusion/rotation/material:
        // adding a 3-D bevel or text columns kept the slide
        // hash and Reject deleted the edited slide. Line
        // cap/join/arrowhead size/back colour same class.
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        int shapeAt = ppt.IndexOf(
            "private static bool AppendShapeFingerprint",
            StringComparison.Ordinal);
        string shape = shapeAt < 0 ? "" : ppt.Substring(shapeAt,
            Math.Min(30000, ppt.Length - shapeAt));
        foreach (string particle in new[]
        {
            "shape.TextFrame2.Column.Number",
            "shape.TextFrame2.Column.Spacing",
            "shape.TextFrame2.WordWrap",
            "shape.TextFrame2.AutoSize",
            "shape.TextFrame2.ThreeD.BevelTopType",
            "shape.ThreeD.BevelTopType",
            "shape.ThreeD.BevelBottomType",
            "shape.ThreeD.Depth",
            "shape.ThreeD.ExtrusionColor.RGB",
            "shape.ThreeD.ContourColor.RGB",
            "shape.ThreeD.PresetMaterial",
            "shape.ThreeD.PresetCamera",
            "shape.ThreeD.RotationX",
            "shape.ThreeD.RotationY",
            "shape.ThreeD.RotationZ",
            "line).Cap", "line).Join",
            "line.BeginArrowheadLength",
            "line.EndArrowheadWidth",
            "line.BackColor.RGB"
        })
            Check(shape.Contains(particle),
                "db0407 ppt: hashes " + particle);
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
