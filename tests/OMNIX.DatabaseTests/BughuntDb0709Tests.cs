using System;
using System.IO;
using OMNIX.Core.Agent.Database;

// db0709 (2026-12-25 07:09 Kabul): sheet content hash missed
// filter criteria/sort state, print setup, table style name,
// hyperlink display/screentip, shape text/alt, pattern colour,
// formula-hidden, sheet-scoped names, pivots, sparklines and chart
// series/title/type, and collided text "123"/TRUE with number
// 123/boolean; PPT created-slide hash missed layout/design/
// background/hidden/transition/headers-footers; Word section
// fingerprint missed suppress-endnotes/direction/layout-mode/grid.
internal static class BughuntDb0709Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name, string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string hash = Slice(excel,
            "public static string SheetContentHash",
            "public static void StampSheetContentHashes");
        // G1: value type tag (text vs number vs bool vs error).
        Check(hash.Contains("CellValueTag(v)"),
            "bughunt-db0709: sheet hash tags cell value type");
        Check(excel.Contains("value is bool") &&
              excel.Contains("\"b:\""),
            "bughunt-db0709: bool distinct from text TRUE");
        // G2: filter criteria + sort state.
        Check(hash.Contains("AutoFilter.Filters") &&
              hash.Contains("Criteria1"),
            "bughunt-db0709: sheet hash sees filter criteria");
        Check(hash.Contains("FilterCriteriaText"),
            "bughunt-db0709: multi-value filter criteria joined");
        Check(hash.Contains("sort.SortFields") &&
              hash.Contains("field.Key.Address"),
            "bughunt-db0709: sheet hash sees sort fields");
        // G3: print setup.
        Check(hash.Contains("page.PrintArea") &&
              hash.Contains("PrintTitleRows"),
            "bughunt-db0709: sheet hash sees print area/titles");
        Check(hash.Contains("LeftHeader") &&
              hash.Contains("CenterFooter"),
            "bughunt-db0709: sheet hash sees print header/footer");
        // G4: table style, hyperlink display, shape text/alt,
        // pattern colour, formula-hidden.
        Check(hash.Contains("table.TableStyle"),
            "bughunt-db0709: sheet hash sees table style name");
        Check(hash.Contains("link.TextToDisplay") &&
              hash.Contains("link.ScreenTip"),
            "bughunt-db0709: sheet hash sees hyperlink display/tip");
        Check(hash.Contains("TextFrame2.TextRange.Text") &&
              hash.Contains("shape.AlternativeText"),
            "bughunt-db0709: sheet hash sees shape text/alt");
        Check(hash.Contains("interior.PatternColor") &&
              hash.Contains("cell.FormulaHidden"),
            "bughunt-db0709: sheet hash sees pattern colour/hidden");
        // G5: sheet-scoped names, pivots, sparklines, charts.
        Check(hash.Contains("foreach (Excel.Name") &&
              hash.Contains("ws.Names"),
            "bughunt-db0709: sheet hash sees sheet-scoped names");
        Check(hash.Contains("ws.PivotTables()"),
            "bughunt-db0709: sheet hash sees pivot tables");
        Check(hash.Contains("SparklineGroups"),
            "bughunt-db0709: sheet hash sees sparklines");
        Check(hash.Contains("chart.Chart.ChartType") &&
              hash.Contains("series.Formula"),
            "bughunt-db0709: sheet hash sees chart type/series");
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string slide = Slice(ppt,
            "private static string CreatedSlideContentHash",
            "private static bool AppendShapeFingerprint");
        // G6: created-slide identity beyond shapes/notes.
        Check(slide.Contains("CustomLayout.Name") &&
              slide.Contains("Design.Name"),
            "bughunt-db0709: slide hash sees layout/design");
        Check(slide.Contains("FollowMasterBackground") &&
              slide.Contains("Background.Fill.Type"),
            "bughunt-db0709: slide hash sees background");
        Check(slide.Contains("SlideShowTransition") &&
              slide.Contains(".EntryEffect") &&
              slide.Contains("SlideShowTransition.Hidden"),
            "bughunt-db0709: slide hash sees transition/hidden");
        Check(slide.Contains("HeadersFooters.Footer"),
            "bughunt-db0709: slide hash sees headers/footers");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");
        string engineSrc = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string sec = Slice(engineSrc,
            "public static string SectionFingerprint",
            "public static class WordCapabilityEngine");
        // G7: section direction/endnotes/layout grid.
        Check(sec.Contains("SuppressEndnotes"),
            "bughunt-db0709: section fingerprint sees endnotes");
        Check(sec.Contains("SectionDirection") &&
              sec.Contains("LayoutMode"),
            "bughunt-db0709: section fingerprint sees direction/mode");
        Check(sec.Contains("CharsLine") && sec.Contains("LinesPage"),
            "bughunt-db0709: section fingerprint sees layout grid");
        // G8: unrestorable probe sees equations/floating shapes/
        // tables; header/footer blocker sees equations/shapes.
        string probe = Slice(word,
            "internal static bool WordRangeUnrestorable",
            "public WritePreview PrepareCapability");
        Check(probe.Contains("range.OMaths.Count") &&
              probe.Contains("range.ShapeRange.Count"),
            "bughunt-db0709: probe sees equations/floating shapes");
        Check(probe.Contains("range.Tables.Count"),
            "bughunt-db0709: probe sees tables");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string blocker = Slice(engine,
            "public static string HeaderFooterSnapshotBlocker",
            "public static class WordCapabilityEngine");
        Check(blocker.Contains("range.OMaths.Count") &&
              blocker.Contains("range.ShapeRange.Count"),
            "bughunt-db0709: header blocker sees equation/shape");
        // G9: missing after-format stamp refuses, never passes.
        Check(word.Contains(
                "snapshot.HasWordParaState &&\n                    string.IsNullOrEmpty(snapshot.WordAfterParaState)"),
            "bughunt-db0709: empty para stamp refuses revert");
        // G10: signature covers italic/underline/highlight/
        // indents/keep flags and every paragraph, not just [1].
        string sig = Slice(word,
            "internal static string WordParaStateSignature",
            "private void StampWordAfterParaState");
        Check(sig.Contains("range.Font.Italic") &&
              sig.Contains("HighlightColorIndex"),
            "bughunt-db0709: signature sees italic/highlight");
        Check(sig.Contains("SpaceBefore") &&
              sig.Contains("FirstLineIndent") &&
              sig.Contains("KeepWithNext"),
            "bughunt-db0709: signature sees spacing/indents/keep");
        Check(sig.Contains("foreach (Word.Paragraph"),
            "bughunt-db0709: signature covers all paragraphs");
        // G11: failed style restore is reported, not swallowed.
        Check(word.Contains("styleRestoreFailed"),
            "bughunt-db0709: style restore failure reported");
        // G12: irreversible table/footnote deletes pinned to the
        // previewed target, like comment.delete_one.
        Check(engine.Contains("_expectedTargetHash"),
            "bughunt-db0709: delete target pinned at preview");
        string lane = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityWordLane.cs");
        Check(lane.Contains("CheckTargetPin(a, \"table\""),
            "bughunt-db0709: table delete verifies pin");
        Check(lane.Contains("CheckTargetPin(a, id"),
            "bughunt-db0709: footnote delete verifies pin");
        // G13: blank cells must not equal key 0/FALSE in exact
        // composite/aggregate/unique match conditions.
        string composite = FormulaCatalog.LookupValueComposite(
            "$B5", "$C5", "Items", "A", "B", "C", 5, 100);
        Check(composite.Contains("<>\"\")"),
            "bughunt-db0709: composite lookup excludes blanks",
            composite);
        string compiler = Source("src", "OMNIX.Core", "Agent",
            "Database", "DatabaseCompiler.cs");
        Check(compiler.Contains("rangeExpr + \"<>\\\"\\\")*(\""),
            "bughunt-db0709: aggregate match excludes blanks");
        Check(compiler.Contains("range + \"<>\\\"\\\")*(\" +"),
            "bughunt-db0709: unique CF excludes blanks");
        // G14: text/lookup/choice capacity columns are text
        // formatted, so typed 00123 keeps leading zeros.
        var spec = new DatabaseSpec { Language = "en" };
        foreach (string type in new[] { "text", "lookup", "choice" })
            eq("@", DesignSystem.NumberFormatFor(spec,
                new DbField { Key = "code", Label = "Code",
                    Type = type }),
                "bughunt-db0709: " + type + " column text format");
        // G15: journal formula restore clears text format first.
        string restore = Slice(excel,
            "private static void RestoreCell",
            "try { if (!string.IsNullOrEmpty(item.NumberFormat))");
        Check(restore.Contains("cell.NumberFormat =") &&
              restore.IndexOf("cell.NumberFormat =",
                  StringComparison.Ordinal) <
              restore.IndexOf("cell.Formula =",
                  StringComparison.Ordinal),
            "bughunt-db0709: formula restore format before formula");
        // G16: PPT shape fingerprint sees visible/flip/shadow/
        // transparency/autoshape/arrowheads; slide hash sees
        // comments/animation; cell run formatting hashed.
        string fp = Slice(ppt,
            "private static bool AppendShapeFingerprint",
            "private static string HashFingerprint");
        Check(fp.Contains("shape.Visible") &&
              fp.Contains("shape.HorizontalFlip"),
            "bughunt-db0709: shape hash sees visible/flip");
        Check(fp.Contains("fill.Transparency") &&
              fp.Contains("AutoShapeType"),
            "bughunt-db0709: shape hash sees transparency/type");
        Check(fp.Contains("BeginArrowheadStyle") &&
              fp.Contains("Shadow.Visible"),
            "bughunt-db0709: shape hash sees arrowheads/shadow");
        Check(slide.Contains("slide.Comments.Count") &&
              slide.Contains(".MainSequence.Count"),
            "bughunt-db0709: slide hash sees comments/animation");
        Check(fp.Contains("cellfont|"),
            "bughunt-db0709: table cell run format hashed");
        // G17: text-run signature sees underline/superscript/
        // paragraph spacing (mixed formatting not flattened).
        string probe2 = Slice(ppt,
            "private static bool TextRangeUnrestorable",
            "private static bool LayoutPlaceholderUnrestorable");
        Check(probe2.Contains("font.Underline") &&
              probe2.Contains("font.Superscript"),
            "bughunt-db0709: run signature sees underline/super");
        Check(probe2.Contains("SpaceBefore") &&
              probe2.Contains("SpaceAfter"),
            "bughunt-db0709: paragraph signature sees spacing");
    }

    private static string Slice(string text, string start, string end)
    {
        int at = text.IndexOf(start, StringComparison.Ordinal);
        if (at < 0) return "";
        int stop = text.IndexOf(end, at + start.Length,
            StringComparison.Ordinal);
        return stop > at ? text.Substring(at, stop - at) : "";
    }

    private static string Source(params string[] parts)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = dir;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Directory.GetParent(dir) == null
                ? null : Directory.GetParent(dir).FullName;
        }
        throw new FileNotFoundException(string.Join("/", parts));
    }
}
