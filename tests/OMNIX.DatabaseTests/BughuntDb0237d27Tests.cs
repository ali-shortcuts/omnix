using System;
using System.IO;

// db0237d27 (2026-12-27 02:37 Kabul, database lane). Backlog:
// (1) inactive-sheet freeze/zoom/view invisible to build hash;
// (2) within-block mixed style identity. Fresh: sheet order,
// print scale, comment-shape geometry, shape hyperlink/
// transparency, sparkline axis, validation IME, cell style
// name/reading-order/add-indent, adaptive row/col dim blocks.
internal static class BughuntDb0237d27Tests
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
        int hashEnd = hash.IndexOf(
            "private static string CfRuleHashLine",
            StringComparison.Ordinal);
        if (hashEnd > 0) hash = hash.Substring(0, hashEnd);
        Check(hash.Length > 0, "db0237 hash: SheetContentHash found");

        // (1) Inactive sheet: view must be read by temporarily
        // activating (events off, original sheet/group/selection
        // restored), never an "inactive" marker both stamp and
        // check share; unreadable (hidden) view fails closed.
        Check(!hash.Contains("\"view|inactive\""),
            "db0237 view: no shared inactive marker");
        foreach (string particle in new[]
        {
            "ws.Activate()", "EnableEvents = false",
            "ScreenUpdating = false", "originalSheet",
            "groupedNames", "win.DisplayFormulas", "win.Split",
            "viewLine == null"
        })
            Check(hash.Contains(particle),
                "db0237 view: " + particle);

        // (2) Within-block mixed style: a mixed block subdivides
        // until uniform or single-cell, so an edit inside an
        // already-mixed block flips identity; budget overflow
        // fails closed instead of guessing.
        foreach (string particle in new[]
        {
            "AddStyleBlockLines", "StyleBlockIsMixed",
            "\"styleblock|\"", "style budget",
            "AddDimBlockLines", "\"rowblock|\"", "\"colblock|\""
        })
            Check(hash.Contains(particle),
                "db0237 mixed: " + particle);
        Check(!hash.Contains("500 / Math.Max(1, blockCols)"),
            "db0237 mixed: fixed 500-cell blocks gone");

        // Fresh particles.
        foreach (string particle in new[]
        {
            "ws.Index", "page.Zoom", "page.PrintQuality",
            "comment.Shape", "shape.Hyperlink.Address",
            "shape.Fill.Transparency",
            "shape.Line.Transparency",
            "group.Axes.Horizontal.Axis.Visible", "group.Axes.Vertical.MinScaleType",
            "group.Axes.Vertical.MaxScaleType", "group.Axes.Horizontal.RightToLeftPlotOrder",
            "v.IMEMode", "validation.IMEMode",
            "cell.Style", "cell.ReadingOrder",
            "cell.AddIndent", "used.Style",
            "used.ReadingOrder", "used.AddIndent",
            "table.DisplayName"
        })
            Check(hash.Contains(particle),
                "db0237 fresh: hashes " + particle);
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
