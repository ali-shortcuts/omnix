using System;
using System.IO;
using OMNIX.Core.Tools;

// db0207d27 (2026-12-27 02:07 Kabul, database lane). Backlog:
// row/col dims outside UsedRange, workbook defined names,
// freeze/zoom/view, pivot layout + chart axes, Word/PPT hash
// particles, bulk validation sweep >5000, bulk uniform/mixed
// identity. Fresh: validation-outside prompt particles,
// sparkline groups outside UsedRange, per-cell super/subscript,
// protection/shape/table/comment particles.
internal static class BughuntDb0207d27Tests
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
        Check(hash.Length > 0, "db0207 hash: SheetContentHash found");

        // (1) Row/col dims outside UsedRange: block sweep over
        // every row/column (uniform vs mixed height/hidden/
        // outline), not just used.Rows/Columns.
        foreach (string particle in new[]
        {
            "\"rowblock|\"", "\"colblock|\"", "1048576",
            "16384", "ws.StandardHeight", "ws.StandardWidth"
        })
            Check(hash.Contains(particle),
                "db0207 dims: hashes " + particle);

        // (2) Workbook defined names referring to the sheet
        // (incl. other-sheet-scoped names) + name particles.
        foreach (string particle in new[]
        {
            "\"wbname|\"", "wb.Names", "NameRefersToSheet",
            "name.Comment", "name.Category", "name.MacroType",
            "name.ShortcutKey"
        })
            Check(hash.Contains(particle),
                "db0207 names: hashes " + particle);

        // (3) Freeze/zoom/view of the window showing the sheet.
        foreach (string particle in new[]
        {
            "\"view|\"", "win.FreezePanes", "win.SplitRow",
            "win.SplitColumn", "win.Zoom",
            "win.DisplayGridlines", "win.DisplayHeadings",
            "win.DisplayZeros"
            // win.SelectedSheets removed db0307d27: grouped
            // sheets are transient selection, false-blocking
            // Reject; see BughuntDb0307d27Tests.
        })
            Check(hash.Contains(particle),
                "db0207 view: hashes " + particle);

        // (4) Pivot layout particles + fields/hidden items.
        foreach (string particle in new[]
        {
            "pivot.TableStyle2", "pivot.ShowDrillIndicators",
            "pivot.PreserveFormatting", "pivot.MergeLabels",
            "pivot.DataBodyRange", "pivot.CacheIndex",
            "pivot.PivotFields", "field.Orientation",
            "field.HiddenItems", "field.Subtotals",
            "field.CurrentPage"
        })
            Check(hash.Contains(particle),
                "db0207 pivot: hashes " + particle);

        // (5) Chart axes/legend/data-table/series particles.
        foreach (string particle in new[]
        {
            "\"axis|\"", "axis.MinimumScale",
            "axis.MaximumScale", "axis.MajorUnit",
            "axis.ScaleType", "axis.HasMajorGridlines",
            "axis.TickLabels.NumberFormat", "chart.Chart.PlotBy",
            "chart.Chart.HasDataTable", "chart.Chart.Legend.Position",
            "chart.Chart.DisplayBlanksAs", "chart.Chart.HasHiddenContent",
            "series.MarkerStyle", "series.Smooth",
            "series.HasDataLabels", "series.Trendlines",
            "\"chartgroup|\""
        })
            Check(hash.Contains(particle),
                "db0207 chart: hashes " + particle);

        // (6) Bulk validation sweep >5000: outside-UsedRange
        // validation hashed at every size, with the full
        // operator/prompt particles (not type/formulas only).
        Check(!hash.Contains("if (rows * cols <= 5000)\n" +
                "                {\n                    // Same for validation"),
            "db0207 validation: outside sweep not size-gated");
        int outsideAt = hash.IndexOf("\"validationoutside\"",
            StringComparison.Ordinal);
        string outside = outsideAt < 0 ? "" : hash.Substring(
            Math.Max(0, outsideAt - 200),
            Math.Min(400, hash.Length -
                Math.Max(0, outsideAt - 200)));
        Check(outside.Contains("ValidationHashLine"),
            "db0207 validation: outside uses full particle line");

        // (7) Bulk uniform/mixed identity: chunked subrange
        // style markers, so a single-cell edit flips its block
        // even when the whole range was already mixed.
        foreach (string particle in new[]
        {
            "\"styleblock|\"", "StyleBulkParticles",
            "used.Font.Shadow", "used.Font.OutlineFont",
            "used.Font.TintAndShade",
            "used.Interior.PatternThemeColor",
            "used.Borders.ThemeColor"
        })
            Check(hash.Contains(particle),
                "db0207 stylebulk: hashes " + particle);
        // Per-cell branch missed super/subscript/shadow/outline
        // (bulk had super/subscript, per-cell did not).
        foreach (string particle in new[]
        {
            "font.Superscript", "font.Subscript",
            "font.Shadow", "font.OutlineFont"
        })
            Check(hash.Contains(particle),
                "db0207 stylecell: hashes " + particle);

        // Fresh Excel particles.
        foreach (string particle in new[]
        {
            "ws.Cells.SparklineGroups",
            "group.Points.Firstpoint.Visible",
            "group.Points.Negative.Visible", "group.SeriesColor",
            "ws.Protection.AllowFormattingCells",
            "ws.Protection.AllowUsingPivotTables",
            "ws.EnableAutoFilter", "ws.EnablePivotTable",
            "ws.Tab.ThemeColor", "page.FitToPagesWide",
            "shape.OnAction", "shape.DrawingObject).PrintObject",
            "table.Comment", "comment.Visible",
            "sort.SortMethod"
        })
            Check(hash.Contains(particle),
                "db0207 fresh: hashes " + particle);

        // (8) PowerPoint hash particles.
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        foreach (string particle in new[]
        {
            "shape.Title", "shape).Decorative",
            "shape.LockAspectRatio", "shape.Tags",
            "slide.Tags", "TextFrame.WordWrap",
            "TextFrame.AutoSize", "ParagraphFormat.SpaceBefore",
            ".LineRuleWithin",
            "font.BaselineOffset", "font.NameFarEast",
            "fill.BackColor", "line.Transparency",
            "shape.Shadow.Blur", "shape.Glow.Radius",
            "shape.Reflection.Type", "shape.SoftEdge.Radius",
            "ConnectorFormat.BeginConnectedShape",
            "SlideShowTransition.Speed",
            ".UseFormat", "slide.ColorScheme",
            "\"notesshape|\""
        })
            Check(ppt.Contains(particle),
                "db0207 ppt: hashes " + particle);

        // (9) Word comment pin: anchor scope/date/initials, not
        // author+body only; unrestorable range frames/subdocs.
        string wordLane = Source("src", "OMNIX.Core", "Tools",
            "WordLane.cs");
        Check(wordLane.Contains("CommentPinText"),
            "db0207 word: CommentPinText helper exists");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        Check(engine.Contains("CommentPinText"),
            "db0207 word: preview pin uses scope/date/initials");
        string wordApply = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityWordLane.cs");
        Check(wordApply.Contains("CommentPinText"),
            "db0207 word: apply guard uses scope/date/initials");
        string wordHost = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        Check(wordHost.Contains("range.Frames") &&
              wordHost.Contains("range.Subdocuments"),
            "db0207 word: frames/subdocuments unrestorable");
        // Pure pin behaviour: same author+body, different
        // anchor/date/initials must pin differently; body
        // stays a prefix for the substring guard.
        string pinA = WordLane.CommentPinText(
            "approved", 10, 18, 1, "AH", "2026-12-27 02:00:00");
        Check(pinA.StartsWith("approved"),
            "db0207 word: pin text keeps body prefix");
        Check(WordLane.CommentPinHash("Ali", pinA) !=
              WordLane.CommentPinHash("Ali",
                  WordLane.CommentPinText("approved", 40, 48, 1,
                      "AH", "2026-12-27 02:00:00")),
            "db0207 word: pin distinguishes anchor scope");
        Check(WordLane.CommentPinHash("Ali", pinA) !=
              WordLane.CommentPinHash("Ali",
                  WordLane.CommentPinText("approved", 10, 18, 1,
                      "AH", "2026-12-27 03:00:00")),
            "db0207 word: pin distinguishes comment date");
        Check(WordLane.CommentPinHash("Ali", pinA) ==
              WordLane.CommentPinHash("Ali",
                  WordLane.CommentPinText("approved", 10, 18, 1,
                      "AH", "2026-12-27 02:00:00")),
            "db0207 word: pin stable for same comment");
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
