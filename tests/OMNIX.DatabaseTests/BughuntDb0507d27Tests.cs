using System;
using System.IO;
using OMNIX.Core.Tools;

// db0507d27 (2026-12-27 05:07 Kabul, database lane). Backlog
// from db0437d27: (1) PPT Font2 capture/restore blocker +
// notes particles; (2) Word header/footer faithful uniform-
// rich restore; (3) pivot Workbook/ModelConnection +
// DataField captions; (4) PPT table-cell paragraph/bullet
// particles.
internal static class BughuntDb0507d27Tests
{
    private static Action<bool, string, string> _check;
    private static void Check(bool ok, string name,
        string detail = null)
    { _check(ok, name, detail); }

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        string ppt = Source("src", "OMNIX.Core", "Context",
            "PowerPointHostAdapter.cs");
        string excel = Source("src", "OMNIX.Core", "Context",
            "ExcelHostAdapter.cs");
        string engine = Source("src", "OMNIX.Core", "Context",
            "OfficeCapabilityEngine.cs");
        string word = Source("src", "OMNIX.Core", "Context",
            "WordHostAdapter.cs");

        // (1a) PPT Font2 capture/restore: TextRangeUnrestorable
        // signed legacy Font only, so one all-caps/highlighted/
        // struck word in otherwise uniform text was claimed
        // journal-reversible and Reject flattened it. The probe
        // must read Font2 over each run span (needs the shape)
        // plus bullet particles; unreadable Font2 fails closed
        // via the existing catch.
        int probeAt = ppt.IndexOf(
            "private static bool TextRangeUnrestorable",
            StringComparison.Ordinal);
        string probe = probeAt < 0 ? "" : ppt.Substring(probeAt,
            Math.Min(9000, ppt.Length - probeAt));
        Check(probe.Contains("Ppt.Shape shape"),
            "db0507 ppt-font2: probe takes the shape");
        Check(probe.Contains("shape.TextFrame2.TextRange") &&
              probe.Contains(".Characters(run.Start"),
            "db0507 ppt-font2: Font2 read per run span");
        foreach (string particle in new[]
        {
            "font2.Allcaps", "font2.Smallcaps", "font2.Caps",
            "font2.Strike", "font2.DoubleStrikeThrough",
            "font2.Kerning", "font2.Spacing",
            "font2.UnderlineStyle", "font2.UnderlineColor.RGB",
            "font2.Highlight.RGB", "font2.Glow.Radius",
            "font2.Reflection.Type", "font2.WordArtFormat",
            "font2.Equalize", "font.NameEastAsian",
            "font.NameOther", "font.BaselineOffset",
            "Bullet.Type", "Bullet.Character",
            "Bullet.Font.Name", "Bullet.RelativeSize"
        })
            Check(probe.Contains(particle),
                "db0507 ppt-font2: probe signs " + particle);
        Check(ppt.Contains("TextRangeUnrestorable(\n                                    target,") ||
              ppt.Contains("TextRangeUnrestorable(target,"),
            "db0507 ppt-font2: shape-text caller passes shape");
        Check(ppt.Contains("TextRangeUnrestorable(shape, range)"),
            "db0507 ppt-font2: notes caller passes shape");

        // (1b) Notes particles: the created-slide hash signed
        // notes text + other notes shapes' text/geometry only,
        // so bolding/realigning notes (or a notes-page header)
        // after creation kept the hash and Reject deleted the
        // slide. Sign notes runs like shape runs, fail closed
        // on incomplete coverage.
        int slideAt = ppt.IndexOf(
            "private static string CreatedSlideContentHash",
            StringComparison.Ordinal);
        string slide = slideAt < 0 ? "" : ppt.Substring(slideAt,
            Math.Min(30000, ppt.Length - slideAt));
        Check(slide.Contains("AppendTextRunsFingerprint"),
            "db0507 ppt-notes: run fingerprint helper used");
        Check(slide.Contains("\"notesrun|\""),
            "db0507 ppt-notes: notes body runs signed");
        Check(slide.Contains("\"notesshaperun|\""),
            "db0507 ppt-notes: notes-page shape runs signed");
        Check(ppt.Contains(
                "private static bool AppendTextRunsFingerprint"),
            "db0507 ppt-notes: helper exists");

        // (4) Table-cell paragraph/bullet: cell runs signed
        // font/Font2 subset only; changing a cell paragraph's
        // alignment/bullet/spacing/indent (or moving it between
        // paragraphs) kept the slide hash. Cell runs now go
        // through the same full run fingerprint as shape runs.
        int shapeAt = ppt.IndexOf(
            "private static bool AppendShapeFingerprint",
            StringComparison.Ordinal);
        string shape = shapeAt < 0 ? "" : ppt.Substring(shapeAt,
            Math.Min(90000, ppt.Length - shapeAt));
        Check(shape.Contains("\"cellrun|\""),
            "db0507 ppt-cell: cell runs via helper prefix");
        int helperAt = ppt.IndexOf(
            "private static bool AppendTextRunsFingerprint",
            StringComparison.Ordinal);
        string helper = helperAt < 0 ? "" :
            ppt.Substring(helperAt,
                Math.Min(14000, ppt.Length - helperAt));
        foreach (string particle in new[]
        {
            "run.ParagraphFormat.Alignment",
            "run.ParagraphFormat.Bullet.Visible",
            "run.ParagraphFormat.Bullet.Type",
            "run.ParagraphFormat.Bullet.Character",
            "run.ParagraphFormat.Bullet.Font.Name",
            "run.ParagraphFormat.Bullet.Font.Size",
            "run.ParagraphFormat.Bullet.Font.Color.RGB",
            "run.ParagraphFormat.Bullet.RelativeSize",
            "run.ParagraphFormat.Bullet.StartValue",
            "run.IndentLevel",
            "run.ParagraphFormat.SpaceBefore",
            "run.ParagraphFormat.SpaceAfter",
            "run.ParagraphFormat.SpaceWithin",
            "run.ParagraphFormat.LineRuleWithin",
            "run.ParagraphFormat.TextDirection",
            "font2.Smallcaps", "font2.Kerning",
            "font2.UnderlineColor.RGB", "font2.WordArtFormat",
            "font.NameComplexScript", "font.BaselineOffset"
        })
            Check(helper.Contains(particle),
                "db0507 ppt-cell: helper signs " + particle);
        Check(helper.Contains("covered < text.Length"),
            "db0507 ppt-cell: incomplete coverage fails closed");

        // (2) Word header/footer uniform-rich restore (pure
        // encode/decode): a uniform but rich header (all bold
        // red underlined centred) was captured as text only;
        // Reject restored the text in whatever format apply/
        // the user left and claimed success. Capture the
        // uniform format particles, stamp the after-format,
        // guard on it, restore particles, read back.
        string[] parts = new string[WordReview
            .HeaderFooterFormatParticleCount];
        // Realistic particles (db0807d27 encode validates
        // every particle; dummy "pN" values are refused).
        for (int i = 0; i < parts.Length; i++) parts[i] = "0";
        parts[0] = "Header"; parts[1] = "2";
        parts[3] = "6.00"; parts[6] = "12.00";
        parts[14] = "10";
        parts[17] = "Calibri"; parts[18] = "Calibri";
        parts[19] = "Calibri"; parts[20] = "Calibri";
        parts[21] = "Calibri";
        parts[22] = "11.00"; parts[23] = "11.00";
        parts[28] = "-16777216"; parts[30] = "-16777216";
        parts[43] = "12.00"; parts[45] = "100";
        parts[47] = "1033";
        if (parts.Length > 49) parts[49] = "1065";
        string encoded = WordReview.HeaderFooterFormatEncode(parts);
        Check(encoded != null, "db0507 word-hf: encode ok");
        string[] decoded;
        Check(WordReview.TryHeaderFooterFormatDecode(
                encoded, out decoded) &&
              decoded.Length == parts.Length &&
              decoded[0] == "Header" &&
              decoded[parts.Length - 1] ==
                  parts[parts.Length - 1],
            "db0507 word-hf: decode round-trips");
        Check(WordReview.HeaderFooterFormatEncode(
                new string[3]) == null,
            "db0507 word-hf: wrong particle count refused");
        string[] evil = (string[])parts.Clone();
        evil[1] = "a\u001fb";
        Check(WordReview.HeaderFooterFormatEncode(evil) == null,
            "db0507 word-hf: separator injection refused");
        Check(!WordReview.TryHeaderFooterFormatDecode(
                "only|three|parts", out decoded),
            "db0507 word-hf: malformed decode refused");
        Check(!WordReview.TryHeaderFooterFormatDecode(
                null, out decoded),
            "db0507 word-hf: null decode refused");

        // Snapshot plumbing: fields survive partial-failure
        // copy; missing format makes the entry non-reversible.
        var snap = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordHeaderFooterText,
            BeforeText = "before", AfterText = "after",
            WordHeaderFooterFormatVerified = true,
            WordHeaderFooterBeforeFormat = encoded,
            WordHeaderFooterAfterFormat = encoded
        };
        var partial = snap.ForPartialFailure();
        Check(partial.WordHeaderFooterBeforeFormat == encoded &&
              partial.WordHeaderFooterAfterFormat == encoded &&
              !partial.Truncated,
            "db0507 word-hf: partial copy keeps format");
        var noFormat = new JournalSnapshot
        {
            Kind = JournalRevertKind.WordHeaderFooterText,
            BeforeText = "before", AfterText = "after",
            WordHeaderFooterFormatVerified = true
        };
        Check(noFormat.ForPartialFailure().Truncated,
            "db0507 word-hf: formatless partial is evidence-only");
        var entry = new JournalEntry
        {
            DocumentKey = JournalEntry.DocumentKeyFor(
                @"C:\docs\a.docx"),
            Snapshot = noFormat
        };
        Check(!entry.Reversible,
            "db0507 word-hf: formatless entry not reversible");
        entry.Snapshot = snap;
        Check(entry.Reversible,
            "db0507 word-hf: formatted entry reversible");

        // COM side: capture/restore/guard wiring.
        Check(engine.Contains(
                "public static string HeaderFooterUniformFormat"),
            "db0507 word-hf: uniform format capture exists");
        Check(engine.Contains(
                "public static bool RestoreHeaderFooterFormat"),
            "db0507 word-hf: format restore exists");
        foreach (string particle in new[]
        {
            "font.UnderlineColor", "range.HighlightColorIndex",
            "font.AllCaps", "format.Alignment",
            "format.ReadingOrder", "format.SpaceBefore",
            "format.FirstLineIndent", "format.KeepWithNext"
        })
            Check(engine.Contains(particle),
                "db0507 word-hf: capture/restore " + particle);
        Check(word.Contains("WordHeaderFooterBeforeFormat ="),
            "db0507 word-hf: before format captured at preview");
        Check(word.Contains("WordHeaderFooterAfterFormat ="),
            "db0507 word-hf: after format stamped post-apply");
        Check(word.Contains("RestoreHeaderFooterFormat"),
            "db0507 word-hf: revert restores format");

        // (3) Pivot DataField captions + workbook/model
        // connection: PivotFields loop never signed the data
        // fields' own captions/functions, and the cache's
        // WorkbookConnection (name/type, OLEDB/ODBC/model
        // command) was invisible, so renaming "Sum of Sales"
        // or repointing the model connection kept the sheet
        // hash and Reject deleted the pivot.
        int hashAt = excel.IndexOf(
            "public static string SheetContentHash",
            StringComparison.Ordinal);
        string hash = hashAt < 0 ? "" : excel.Substring(hashAt);
        foreach (string particle in new[]
        {
            "pivot.DataFields", "dataField.Caption",
            "dataField.SourceName", "dataField.Function",
            "dataField.NumberFormat", "dataField.BaseField",
            "dataField.BaseItem", "dataField.Calculation",
            "WorkbookConnection", "ModelConnection",
            "OLEDBConnection", "ODBCConnection"
        })
            Check(hash.Contains(particle),
                "db0507 pivot: hashes " + particle);
        Check(hash.Contains("too many data fields"),
            "db0507 pivot: data-field cap fails closed");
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
